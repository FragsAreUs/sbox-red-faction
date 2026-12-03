using GeoMod.Formats;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Armageddon;

/// <summary>A character's mesh (.ccmesh_pc, mesh block version 9, with its .gcmesh_pc), each vertex moved by up to four of its skeleton's bones.</summary>
/// <remarks>
/// Header: 0x08 the mesh block, 0x10 a list of materials and 0x14 how many, 0x18 the texture names; 0x1C detail levels, 0x20 each's first submesh,
/// 0x24 how many submeshes it has, 0x28 a byte for each submesh: which part of the character it is. Mesh block: +0x14 submeshes, their
/// table, vertices; +0x20 vertex size, format, UV sets; +0x3C vertices, indices, where they are; +0x48 index size, topology, blocks; +0x4C
/// the bone palettes' size, +0x54 how many, +0x5C the palettes, then each's size and start. A vertex: position, normal (+12), tangent (+16), weights
/// (+20), bones (+24), UVs last.
/// </remarks>
public sealed class CharacterFile
{
	public sealed record Part( int Material, List<int> Triangles );

	public sealed class Material
	{
		public uint Flags;
		public Dictionary<uint, string> Textures = new();
		public Dictionary<uint, Vec3> Constants = new();
		public string Texture( string slot ) => Textures.GetValueOrDefault( Bytes.Hash( slot ) );
		public Vec3 Constant( string name, Vec3 otherwise ) => Constants.TryGetValue( Bytes.Hash( name ), out var value ) ? value : otherwise;
	}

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
	public List<List<Part>> Submeshes { get; } = new();
	public List<Material> Materials { get; } = new();

	public CharacterFile( byte[] c, byte[] g, Rig rig )
	{
		int m = Bytes.I32( c, 0x08 );
		if ( Bytes.I32( c, m ) != 9 ) throw new InvalidDataException( $"mesh block version {Bytes.I32( c, m )}" );
		int blockSize = Bytes.I32( c, m + 8 );
		if ( Bytes.I32( c, m + blockSize - 4 ) != Bytes.I32( c, m + 4 ) ) throw new InvalidDataException( "the mesh block doesn't end with its checksum" );
		int submeshes = Count( Bytes.I32( c, m + 0x14 ), 10_000 ), table = m + Bytes.I32( c, m + 0x18 ), vertices = Count( Bytes.I32( c, m + 0x1C ), 10_000_000 );
		int size = Bytes.U8( c, m + 0x20 ), format = Bytes.U8( c, m + 0x21 ), uvSets = Bytes.U8( c, m + 0x22 );
		int vertexAt = Bytes.I32( c, m + 0x3C ), indices = Count( Bytes.I32( c, m + 0x40 ), 30_000_000 ), indexAt = Bytes.I32( c, m + 0x44 );
		int indexSize = Bytes.U8( c, m + 0x48 ), topology = Bytes.U8( c, m + 0x49 ), blocks = Bytes.U16( c, m + 0x4A );
		if ( format != 3 || size < 28 + uvSets * 4 ) throw new InvalidDataException( $"vertex format {format}, {size} bytes: not a character's" );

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
			Tangents[i] = Direction( p + 16 );
			TangentSigns[i] = Bytes.U8( g, p + 19 ) >= 128 ? 1 : -1;
			if ( uvSets > 0 ) Uvs[i] = new Vec2( Bytes.I16( g, p + uvAt ), Bytes.I16( g, p + uvAt + 2 ) ) / 1024f;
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

		// The bone palettes: the skeleton's bone for each of the mesh's numbers
		int paletteSize = Bytes.I32( c, m + 0x4C ), paletteCount = Bytes.I32( c, m + 0x54 ), palettesAt = m + 0x5C;
		var palettes = new List<byte[]>();
		for ( int i = 0; i < paletteCount; i++ )
		{
			int many = Bytes.U8( c, palettesAt + paletteSize + 2 * i ), first = Bytes.U8( c, palettesAt + paletteSize + 2 * i + 1 );
			if ( first + many > paletteSize ) continue;
			var palette = new byte[many];
			Array.Copy( c, palettesAt + first, palette, 0, many );
			palettes.Add( palette );
		}
		if ( palettes.Count == 0 || palettes.Sum( x => x.Length ) != paletteSize )
		{
			var all = new byte[paletteSize];
			Array.Copy( c, palettesAt, all, 0, paletteSize );
			palettes = new() { all };
		}

		int blockAt = table + submeshes * 48, next = 0;
		var done = new bool[vertices];
		for ( int s = 0; s < submeshes; s++ )
		{
			var parts = new List<Part>();
			int count = Bytes.I32( c, table + s * 48 );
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
				UsePalette( triangles.Distinct().ToList(), palettes, numbers, rig, done );
			}
			Submeshes.Add( parts );
		}
		ReadMaterials( c );
		Parts = ReadParts( c );
	}

	/// <summary>The submeshes of the most detailed level in a .ccmesh_pc, and which part of the character each is.</summary>
	public static List<(int Submesh, int Part)> ReadParts( byte[] c )
	{
		int submeshes = Bytes.I32( c, Bytes.I32( c, 0x08 ) + 0x14 );
		if ( Bytes.I32( c, 0x1C ) < 1 ) throw new InvalidDataException( "no detail levels" );
		int first = Bytes.I32( c, Bytes.I32( c, 0x20 ) ), count = Bytes.I32( c, Bytes.I32( c, 0x24 ) ), ids = Bytes.I32( c, 0x28 );
		if ( first < 0 || count < 0 || first + count > submeshes ) throw new InvalidDataException( $"submeshes {first} and {count} more, of {submeshes}" );
		return Enumerable.Range( first, count ).Select( s => (s, (int)Bytes.U8( c, ids + s )) ).ToList();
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

	void ReadMaterials( byte[] c )
	{
		int list = Bytes.I32( c, 0x10 ), count = Count( Bytes.I32( c, 0x14 ), 1024 ), names = Bytes.I32( c, 0x18 );
		for ( int k = 0; k < count; k++ )
		{
			int at = Bytes.I32( c, list + k * 4 ), textures = Bytes.U16( c, at + 16 ), constants = Bytes.U8( c, at + 18 );
			var material = new Material { Flags = Bytes.U32( c, at + 12 ) };
			for ( int t = 0; t < textures; t++ )
			{
				int e = at + 0x24 + t * 12;
				var name = Bytes.Name( c, names + Bytes.I32( c, e ) );
				if ( name.EndsWith( ".tga", StringComparison.OrdinalIgnoreCase ) ) name = name.Substring( 0, name.Length - 4 );
				material.Textures.TryAdd( Bytes.U32( c, e + 4 ), name );
			}
			int hashes = at + 0x24 + textures * 12, values = Bytes.Align( hashes + constants * 4, 16 );
			for ( int n = 0; n < constants; n++ )
			{
				int v = values + n * 16;
				material.Constants[Bytes.U32( c, hashes + n * 4 )] = new Vec3( Bytes.F32( c, v ), Bytes.F32( c, v + 4 ), Bytes.F32( c, v + 8 ) );
			}
			Materials.Add( material );
		}
	}

	static int Count( int value, int most ) => value >= 0 && value <= most ? value : throw new InvalidDataException( $"a count of {value}" );
}
