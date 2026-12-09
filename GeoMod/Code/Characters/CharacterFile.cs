using GeoMod.Formats;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Characters;

/// <summary>
/// A character's mesh (.ccmesh_pc with its .gcmesh_pc), each vertex moved by up to four of its skeleton's bones. Also a mesh that doesn't bend
/// (.csmesh_pc with its .gsmesh_pc), as the caps and hair Guerrilla's people wear or Armageddon's ammunition and props: all of its first bone.
/// </summary>
/// <remarks>
/// Header: 0x08 the mesh block, 0x10 a list of materials and 0x14 how many, 0x18 the texture names. A vertex: position, normal (+12), tangent (+16),
/// weights (+20), bones (+24), UVs last.
/// Armageddon (mesh block version 9): 0x1C detail levels, 0x20 each's first submesh, 0x24 how many submeshes it has, 0x28 a byte for each submesh: which
/// part of the character it is; a .csmesh_pc (version 6) has its tags at 0x28 instead, as Guerrilla's. Mesh block: +0x14 submeshes, their table, vertices; +0x20 vertex size, format, UV sets; +0x3C vertices, indices,
/// where they are; +0x48 index size, topology, blocks; +0x4C the bone palettes' size, +0x54 how many, +0x5C the palettes, then each's size and start.
/// Guerrilla (4 and 6): 0x1C detail levels, 0x20 each's submesh; 0x24 of a .csmesh_pc: its tags. Mesh block: +0x10 submeshes, their table, vertices;
/// +0x1C vertex size, format, UV sets; +0x20 vertices, indices, where they are; +0x2C index size, topology, blocks. The vertices' bones are the
/// skeleton's own. Re-Mars-tered's header is as <see cref="MeshBuffers.HeaderAt"/> says, its vertex formats are for each number of UV sets.
/// </remarks>
public sealed class CharacterFile
{
	/// <summary>What one of Guerrilla's .csmesh_pc starts with.</summary>
	const uint RigidMagic = 0xC0FFEE11;

	public sealed record Part( int Material, List<int> Triangles );

	public Vec3[] Positions { get; }
	public Vec3[] Normals { get; }
	public Vec3[] Tangents { get; }
	public float[] TangentSigns { get; }
	public Vec2[] Uvs { get; }
	/// <summary>Four a vertex: the skeleton's bones and how much (0-255) each moves it.</summary>
	public byte[] Bones { get; }
	public byte[] Weights { get; }
	/// <summary>The submeshes of the most detailed level, and which part of the character each is.</summary>
	public List<(int Submesh, int Part)> Parts { get; }
	/// <summary>
	/// Each detail level's submesh, the most detailed first: header field 3 how many, field 4 their table (<see cref="MeshBuffers.HeaderAt"/>),
	/// as character_instance::update_render (RM 0x80BD2A) reads them. 233 of Re-Mars-tered's 255 .ccmesh_pc have 3; Armageddon's are read as one.
	/// </summary>
	public List<int> Levels { get; }
	public List<List<Part>> Submeshes { get; } = new();
	public List<GameMaterial> Materials { get; }

	/// <summary>Whether a mesh file is Re-Mars-tered's, whose headers are longer: version 5 of a .csmesh_pc, 4 of a .ccmesh_pc. Armageddon's mesh blocks tell theirs.</summary>
	static bool IsRemastered( byte[] c ) => Bytes.I32( c, Bytes.I32( c, 0x08 ) ) != 9 && Bytes.I32( c, 4 ) == (Bytes.U32( c, 0 ) == RigidMagic ? 5 : 4);

	/// <param name="rig">Its skeleton. Only Armageddon's meshes that bend need one; without it they are as they are at rest, all of their first bone.</param>
	public CharacterFile( byte[] c, byte[] g, Rig rig )
	{
		int m = Bytes.I32( c, 0x08 ), version = Bytes.I32( c, m );
		if ( version is not (9 or 4 or 6) ) throw new InvalidDataException( $"mesh block version {version}" );
		bool guerrilla = version != 9, remastered = IsRemastered( c );
		int counts = m + (guerrilla ? 0x10 : 0x14), layout = m + (guerrilla ? 0x1C : 0x20), buffers = m + (guerrilla ? 0x20 : 0x3C), shape = m + (guerrilla ? 0x2C : 0x48);
		int submeshes = Count( Bytes.I32( c, counts ), 10_000 ), table = m + Bytes.I32( c, counts + 4 ), vertices = Count( Bytes.I32( c, counts + 8 ), 10_000_000 );
		int size = Bytes.U8( c, layout ), format = Bytes.U8( c, layout + 1 ), uvSets = Bytes.U8( c, layout + 2 );
		int vertexAt = Bytes.I32( c, buffers ), indices = Count( Bytes.I32( c, buffers + 4 ), 30_000_000 ), indexAt = Bytes.I32( c, buffers + 8 );
		int indexSize = Bytes.U8( c, shape ), topology = Bytes.U8( c, shape + 1 ), blocks = Bytes.U16( c, shape + 2 );
		int submeshSize = guerrilla ? 44 : 48;
		if ( guerrilla )
		{
			table = MeshBuffers.TableAt( m );
			indexAt = MeshBuffers.IndexAt( 0 );
			vertexAt = MeshBuffers.VertexAt( 0, indexSize, indices );
			// Re-Mars-tered's formats are for each number of UV sets
			if ( format > 30 ) format = (format - 31) & 3;
		}
		int blockAt = table + submeshes * submeshSize;
		// The block ends with its checksum
		if ( Bytes.I32( c, guerrilla ? blockAt + blocks * 20 : m + Bytes.I32( c, m + 8 ) - 4 ) != Bytes.I32( c, m + 4 ) )
			throw new InvalidDataException( "the mesh block doesn't end with its checksum" );
		bool bends = format == 3, tangents = size >= 20 + uvSets * 4;
		if ( !bends && format is not (0 or 2) || size < (bends ? 28 : 16) + uvSets * 4 ) throw new InvalidDataException( $"vertex format {format}, {size} bytes: not a mesh's" );

		Positions = new Vec3[vertices];
		Normals = new Vec3[vertices];
		Tangents = new Vec3[vertices];
		TangentSigns = new float[vertices];
		Uvs = new Vec2[vertices];
		Weights = new byte[vertices * 4];
		Bones = new byte[vertices * 4];
		var numbers = new byte[vertices * 4];
		int uvAt = size - 4 * uvSets;
		Vec3 Direction( int p ) => new Vec3( Bytes.U8( g, p ), Bytes.U8( g, p + 1 ), Bytes.U8( g, p + 2 ) ) / 127.5f - Vec3.One;
		for ( int i = 0; i < vertices; i++ )
		{
			int p = vertexAt + i * size;
			Positions[i] = new Vec3( Bytes.F32( g, p ), Bytes.F32( g, p + 4 ), Bytes.F32( g, p + 8 ) );
			Normals[i] = Vec3.Normalize( Direction( p + 12 ) );
			if ( tangents ) Tangents[i] = Direction( p + 16 );
			TangentSigns[i] = tangents && Bytes.U8( g, p + 19 ) < 128 ? -1 : 1;
			if ( uvSets > 0 ) Uvs[i] = new Vec2( Bytes.I16( g, p + uvAt ), Bytes.I16( g, p + uvAt + 2 ) ) / 1024f;
			if ( !bends )
			{
				Weights[i * 4] = 255;
				continue;
			}
			int total = 0;
			for ( int k = 0; k < 4; k++ ) total += Bytes.U8( g, p + 20 + k );
			int left = 255;
			for ( int k = 3; k >= 0; k-- )
			{
				numbers[i * 4 + k] = Bytes.U8( g, p + 24 + k );
				int weight = k == 0 ? left : total > 0 ? Bytes.U8( g, p + 20 + k ) * 255 / total : 0;
				Weights[i * 4 + k] = (byte)weight;  // the first takes what the others leave of 255
				left -= weight;
			}
		}

		var palettes = guerrilla || !bends || rig is null ? null : ReadPalettes( c, m );
		int next = 0;
		var done = new bool[vertices];
		for ( int s = 0; s < submeshes; s++ )
		{
			var parts = new List<Part>();
			int count = Bytes.I32( c, table + s * submeshSize );
			for ( int b = 0; b < count && next < blocks; b++, next++ )
			{
				int r = blockAt + next * 20, from = Bytes.I32( c, r + 4 ), many = Bytes.I32( c, r + 8 );
				if ( from < 0 || many < 0 || from + many > indices ) throw new InvalidDataException( $"render block {next} runs past the indices" );
				int Index( int i )
				{
					int v = indexSize == 2 ? Bytes.U16( g, indexAt + i * 2 ) : Bytes.I32( g, indexAt + i * 4 );
					return v >= 0 && v < vertices ? v : throw new InvalidDataException( $"vertex {v} of {vertices}" );
				}
				var triangles = new List<int>( many );
				for ( int i = 0; i + 2 < many; i += topology == 0 ? 1 : 3 )
				{
					int x = Index( from + i ), y = Index( from + i + 1 ), z = Index( from + i + 2 );
					if ( x == y || y == z || x == z ) continue;
					bool turned = topology == 0 && i % 2 != 0;
					triangles.Add( turned ? x : y );  // the other way round from the game's: s&box's front is anticlockwise
					triangles.Add( turned ? y : x );
					triangles.Add( z );
				}
				parts.Add( new Part( Bytes.U16( c, r ), triangles ) );
				if ( palettes is not null ) UsePalette( triangles.Distinct().ToList(), palettes, numbers, rig, done );
			}
			Submeshes.Add( parts );
		}
		if ( guerrilla ) Bones = numbers;
		if ( guerrilla && rig is not null && bends && numbers.Where( ( n, i ) => Weights[i] > 0 && n >= rig.Bones.Count ).Any() )
			throw new InvalidDataException( "it is for another skeleton" );

		Materials = GameMaterial.ReadMesh( c, guerrilla ? 0x20 : 0x24, remastered );
		Parts = guerrilla ? new() { (Bytes.I32( c, Bytes.I32( c, MeshBuffers.HeaderAt( 4, remastered ) ) ), 0) } : ReadParts( c );
		if ( Parts.Any( x => x.Submesh < 0 || x.Submesh >= submeshes ) ) throw new InvalidDataException( "a detail level has a submesh there isn't" );
		Levels = new() { Parts[0].Submesh };
		if ( guerrilla )
		{
			int levels = Bytes.I32( c, MeshBuffers.HeaderAt( 3, remastered ) ), levelAt = Bytes.I32( c, MeshBuffers.HeaderAt( 4, remastered ) );
			for ( int l = 1; l < Math.Min( levels, 8 ); l++ )
			{
				int submesh = Bytes.I32( c, levelAt + 4 * l );
				if ( submesh < 0 || submesh >= submeshes ) throw new InvalidDataException( $"detail level {l} has submesh {submesh} of {submeshes}" );
				Levels.Add( submesh );
			}
		}
	}

	/// <summary>The bone palettes: the skeleton's bone for each of the mesh's numbers.</summary>
	static List<byte[]> ReadPalettes( byte[] c, int m )
	{
		int size = Bytes.I32( c, m + 0x4C ), count = Bytes.I32( c, m + 0x54 ), at = m + 0x5C;
		var palettes = new List<byte[]>();
		for ( int i = 0; i < count; i++ )
		{
			int many = Bytes.U8( c, at + size + 2 * i ), first = Bytes.U8( c, at + size + 2 * i + 1 );
			if ( first + many > size ) continue;
			var palette = new byte[many];
			Array.Copy( c, at + first, palette, 0, many );
			palettes.Add( palette );
		}
		if ( palettes.Count > 0 && palettes.Sum( x => x.Length ) == size ) return palettes;
		var all = new byte[size];
		Array.Copy( c, at, all, 0, size );
		return new() { all };
	}

	/// <summary>The places on a mesh that doesn't bend, for where it is worn or something goes on it: by their names' hashes.</summary>
	public static Dictionary<uint, RigTag> ReadTags( byte[] c )
	{
		var tags = new Dictionary<uint, RigTag>();
		bool armageddon = Bytes.I32( c, Bytes.I32( c, 0x08 ) ) == 9;
		int at = Bytes.I32( c, armageddon ? 0x28 : MeshBuffers.HeaderAt( 5, IsRemastered( c ) ) ), count = Count( Bytes.I32( c, at ), 1024 );
		Vec3 V( int o ) => new( Bytes.F32( c, o ), Bytes.F32( c, o + 4 ), Bytes.F32( c, o + 8 ) );
		for ( int i = 0, t = at + 4; i < count; i++, t += 52 )
			tags.TryAdd( Bytes.U32( c, t ), new RigTag( "", 0, V( t + 4 ), V( t + 16 ), V( t + 28 ), V( t + 40 ) ) );
		return tags;
	}

	/// <summary>Gives one of Guerrilla's heads a face: what the first target of its morph (.morph_pc) moves.</summary>
	public void Shape( byte[] morph )
	{
		var file = new MorphFile( morph );
		if ( file.Targets.Count == 0 ) return;
		foreach ( var (v, moved, bent) in file.Targets[0].Moves )
		{
			if ( v >= Positions.Length ) throw new InvalidDataException( $"a morph moves vertex {v} of {Positions.Length}" );
			Positions[v] += moved;
			Normals[v] = Vec3.Normalize( Normals[v] + bent );
			var tangent = Tangents[v] - Normals[v] * Vec3.Dot( Normals[v], Tangents[v] );
			if ( tangent.LengthSquared() > 1e-8f ) Tangents[v] = Vec3.Normalize( tangent );
		}
	}

	/// <summary>The submeshes of the most detailed level in one of Armageddon's mesh files, and which part of the character each is (0 in a .csmesh_pc).</summary>
	public static List<(int Submesh, int Part)> ReadParts( byte[] c )
	{
		int submeshes = Bytes.I32( c, Bytes.I32( c, 0x08 ) + 0x14 );
		if ( Bytes.I32( c, 0x1C ) < 1 ) throw new InvalidDataException( "no detail levels" );
		int first = Bytes.I32( c, Bytes.I32( c, 0x20 ) ), count = Bytes.I32( c, Bytes.I32( c, 0x24 ) ), ids = Bytes.I32( c, 0x28 );
		if ( first < 0 || count < 0 || first + count > submeshes ) throw new InvalidDataException( $"submeshes {first} and {count} more, of {submeshes}" );
		bool rigid = Bytes.U32( c, 0 ) == RigidMagic;
		return Enumerable.Range( first, count ).Select( s => (s, rigid ? 0 : (int)Bytes.U8( c, ids + s )) ).ToList();
	}

	/// <summary>
	/// Nothing says which palette a part uses: it gets the one that puts its vertices nearest the bones moving them most, in the rest pose.
	/// </summary>
	void UsePalette( List<int> vertices, List<byte[]> palettes, byte[] numbers, Rig rig, bool[] done )
	{
		int Heaviest( int v )
		{
			int best = 0;
			for ( int k = 1; k < 4; k++ ) if ( Weights[v * 4 + k] > Weights[v * 4 + best] ) best = k;
			return best;
		}
		var chosen = palettes[0];
		double nearest = double.MaxValue;
		foreach ( var palette in palettes )
		{
			bool fits = true;
			double distance = 0;
			foreach ( int v in vertices )
			{
				for ( int k = 0; k < 4 && fits; k++ )
					if ( Weights[v * 4 + k] > 0 && (numbers[v * 4 + k] >= palette.Length || palette[numbers[v * 4 + k]] >= rig.Bones.Count) ) fits = false;
				if ( !fits ) break;
				distance += Vec3.Distance( Positions[v], rig.Bones[palette[numbers[v * 4 + Heaviest( v )]]].Position );
			}
			if ( fits && distance < nearest ) (chosen, nearest) = (palette, distance);
		}
		foreach ( int v in vertices )
		{
			if ( done[v] ) continue;
			done[v] = true;
			for ( int k = 0; k < 4; k++ )
			{
				int n = numbers[v * 4 + k];
				Bones[v * 4 + k] = n < chosen.Length && chosen[n] < rig.Bones.Count ? chosen[n] : (byte)0;
			}
		}
	}

	static int Count( int value, int most ) => value >= 0 && value <= most ? value : throw new InvalidDataException( $"a count of {value}" );
}

/// <summary>
/// The shapes a head's mesh can be changed to (.morph_pc, version 2, Re-Mars-tered's 3, format 1): base_head's 40 for faces made at random, the
/// named heads' one, their own face.
/// </summary>
/// <remarks>
/// 0x0C targets; 0x14 one each, 36 bytes: its name's hash, how many vertices it moves, the most a position moves, the most a normal bends. Then, from
/// a multiple of 16, each target's moves one after another, 12 bytes each: how far (3 × int16, of 32,767 of the most), which vertex, how its normal
/// bends (3 bytes, 127: not at all).
/// </remarks>
public sealed class MorphFile
{
	public sealed record Target( uint Name, List<(int Vertex, Vec3 Moved, Vec3 Bent)> Moves );

	public List<Target> Targets { get; } = new();

	public MorphFile( byte[] morph )
	{
		const int header = 0x14, targetSize = 0x24, moveSize = 12;
		if ( Bytes.U32( morph, 0 ) != 0x0BADBEEF || Bytes.I32( morph, 4 ) is not (2 or 3) || Bytes.I32( morph, 8 ) != 1 ) throw new InvalidDataException( "not a morph (version 2 or 3, format 1)" );
		int targets = Bytes.I32( morph, 0x0C );
		if ( targets is < 0 or > 1024 ) throw new InvalidDataException( $"{targets} targets" );
		Vec3 V( int o ) => new( Bytes.F32( morph, o ), Bytes.F32( morph, o + 4 ), Bytes.F32( morph, o + 8 ) );
		int at = Bytes.Align( header + targetSize * targets, 16 );
		for ( int t = 0; t < targets; t++ )
		{
			int own = header + t * targetSize, moves = Bytes.I32( morph, own + 4 );
			if ( moves < 0 || at + moves * moveSize > morph.Length ) throw new InvalidDataException( $"target {t} moves {moves} vertices past the file's end" );
			Vec3 most = V( own + 8 ), bend = V( own + 20 );
			var list = new List<(int, Vec3, Vec3)>( moves );
			for ( int i = 0; i < moves; i++, at += moveSize )
				list.Add( (Bytes.U16( morph, at + 6 ), new Vec3( Bytes.I16( morph, at ), Bytes.I16( morph, at + 2 ), Bytes.I16( morph, at + 4 ) ) / 32767f * most,
					new Vec3( Bytes.U8( morph, at + 8 ) - 127, Bytes.U8( morph, at + 9 ) - 127, Bytes.U8( morph, at + 10 ) - 127 ) * bend / 127.5f) );
			Targets.Add( new Target( Bytes.U32( morph, own ), list ) );
		}
	}
}
