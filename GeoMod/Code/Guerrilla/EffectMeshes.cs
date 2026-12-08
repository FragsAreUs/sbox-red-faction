using GeoMod.Formats;
using Quat = System.Numerics.Quaternion;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;
using Vec4 = System.Numerics.Vector4;

namespace GeoMod.Guerrilla;

/// <summary>
/// One of the meshes of one of Guerrilla's effects (a force field's sheet, a lamp's light cone, a comm tower's light rings), in Guerrilla's metres
/// and axes: its keys, its one material and its vertices and triangles (<see cref="EffectMeshes.Read"/>).
/// </summary>
/// <remarks>
/// Its keys are taken evenly over the effect's run, from its start to its duration, whatever time each says: vfx_interpolate_float (RM 0xC9B890)
/// looks up t × (count − 1) and blends the two keys round it, as vfx_interpolate_vector (0xC9BC40) and vfx_interpolate_quaternion (0xC9BE50) do;
/// vfx_effect::update_render (RM 0xCB1F10) gives them the effect's time over its duration, from 0 to 1. Its place is the position key turned by the
/// effect; it is scaled, then turned by its turn key, then by the effect (0xCB2DC1 to 0xCB3435). One that faces (type 2) turns its forward to
/// the eye, keeping its up as near as it can; a rod (4) turns about its up so that its forward is as near the eye as it can be (0xCB2F3D, 0xCB3157).
/// Its opacity key is its Tint_color's w, which the effect shaders read as their fade or as their clock (<see cref="Opacity"/>).
/// </remarks>
public sealed class EffectMesh
{
	public string Name { get; init; } = "";
	/// <summary>Its type (the PDB's mesh_type flags): 1 normal, 2 facing, 4 rod, 8 added to what is behind, 0x10 volume fog.</summary>
	public int Type { get; init; }
	public Vec3[] Places { get; init; } = [];
	/// <summary>Its turns, as the file has them: the conjugate of System.Numerics' for the same turn in Guerrilla's left-handed axes.</summary>
	public Quat[] Turns { get; init; } = [];
	public Vec3[] Scales { get; init; } = [];
	public float[] Opacities { get; init; } = [];

	/// <summary>Its material's shader (the hash of its name, as <see cref="Bytes.Hash"/>) and flags (1 see-through, 2 cut out).</summary>
	public uint Shader { get; init; }
	public uint Flags { get; init; }
	/// <summary>Its textures by their slots' hashes (Diffuse_Map, Diffuse_Map2), without .tga.</summary>
	public Dictionary<uint, string> Textures { get; init; } = new();
	/// <summary>Its material's constants by their names' hashes, all four numbers.</summary>
	public Dictionary<uint, Vec4> Constants { get; init; } = new();

	public Vec3[] Positions { get; init; } = [];
	public Vec3[] Normals { get; init; } = [];
	/// <summary>Three sets a vertex; 0 in those it hasn't.</summary>
	public Vec2[][] Uvs { get; init; } = [[], [], []];
	/// <summary>Its triangles, the other way round from the game's: s&amp;box's front is anticlockwise.</summary>
	public int[] Triangles { get; init; } = [];

	public bool Faces => (Type & 2) != 0;
	public bool IsRod => (Type & 4) != 0;
	public bool Added => (Type & 8) != 0;

	public string Texture( string slot ) => Textures.GetValueOrDefault( Bytes.Hash( slot ) );
	public Vec4 Constant( string name, Vec4 otherwise ) => Constants.TryGetValue( Bytes.Hash( name ), out var value ) ? value : otherwise;

	/// <summary>Its keys at a time of the effect from 0 (its start) to 1 (its duration).</summary>
	public Vec3 Place( float t ) => Places.Length == 0 ? Vec3.Zero : Vec3.Lerp( Places[Low( Places.Length, t )], Places[High( Places.Length, t )], Between( Places.Length, t ) );
	public Quat Turn( float t ) => Turns.Length == 0 ? Quat.Identity : Quat.Slerp( Turns[Low( Turns.Length, t )], Turns[High( Turns.Length, t )], Between( Turns.Length, t ) );
	public Vec3 Scale( float t ) => Scales.Length == 0 ? Vec3.One : Vec3.Lerp( Scales[Low( Scales.Length, t )], Scales[High( Scales.Length, t )], Between( Scales.Length, t ) );

	public float Opacity( float t )
	{
		if ( Opacities.Length == 0 ) return 1;
		float low = Opacities[Low( Opacities.Length, t )];
		return low + (Opacities[High( Opacities.Length, t )] - low) * Between( Opacities.Length, t );
	}

	/// <summary>The keys either side of a time, and how far it is from the first to the second.</summary>
	static float At( int keys, float t ) => Math.Clamp( t, 0, 1 ) * (keys - 1);
	static int Low( int keys, float t ) => (int)MathF.Floor( At( keys, t ) );
	static int High( int keys, float t ) => Math.Min( (int)MathF.Ceiling( At( keys, t ) ), keys - 1 );
	static float Between( int keys, float t ) => At( keys, t ) - Low( keys, t );
}

/// <summary>
/// The meshes of one of Guerrilla's effects (.cefct_pc, see <see cref="Effect"/>), their vertices and indices in its .gefct_pc: each mesh's part
/// from a multiple of 16, one after another.
/// </summary>
/// <remarks>
/// A mesh (Guerrilla's 0x78 bytes, Re-Mars-tered's 0xB0): +0x00 its name, +0x04 (+0x08) its type, then its keys' (count, offset) lists, position
/// (16 bytes a key: a time, then x, y, z), turn (20: a time, then x, y, z, w), scale (16) and opacity (8: a time, the value), in Guerrilla's file
/// from +0x08 every 8 bytes, in Re-Mars-tered's counts at +0x0C, +0x18, +0x28, +0x38 and offsets at +0x10, +0x20, +0x30, +0x40; then its mesh block
/// (+0x28, +0x48), its material map (+0x2C, +0x50) and its materials' count (+0x34, +0x60), always 1. The mesh block is a version 4 or 6 one
/// (Guerrilla's 4 is laid out as 6; Re-Mars-tered's are all 6): +0x04 its checksum (its part of the g-file starts with it), +0x0C the bytes of that
/// part, +0x18 vertices, +0x1C their size, format and UV sets, +0x24 indices, +0x2C their size (2) and topology (0 strips); the submeshes'
/// table from the next multiple of 16 (44 bytes each), then the render blocks (20: material, first index, indices); the indices from the
/// next multiple of 16 after the part's checksum, the vertices from the next after them (<see cref="MeshBuffers"/>). A vertex: position,
/// normal (+12), a tangent where there is room, the UV sets last (16 bits each, 1024 a unit). The material map: a run-time word, the count, a
/// word (Guerrilla) or 8 bytes (Re-Mars-tered) each, then from the next multiple of 16 the material as a chunk file's: its size, shader,
/// name, flags; +0x10 textures (12 bytes each from +0x20: the name's offset in the header's +0x24 (+0x38) names, the slot, its number), +0x12
/// constants (their hashes after the textures, the values, 16 bytes each, from the next multiple of 16).
/// Read so, all 290 meshes of Guerrilla's 67 effects that have meshes: every block's checksum where its part starts, every index and texture
/// name inside its file.
/// </remarks>
public static class EffectMeshes
{
	/// <summary>Where a mesh's fields are in one of the two layouts.</summary>
	sealed record Layout( int Size, int Pointer, int Type, int[] Counts, int[] Lists, int Block, int Map, int Materials, int Names );

	static readonly Layout s_guerrilla = new( 0x78, 4, 0x04, [0x08, 0x10, 0x18, 0x20], [0x0C, 0x14, 0x1C, 0x24], 0x28, 0x2C, 0x34, 0x24 );
	static readonly Layout s_remastered = new( 0xB0, 8, 0x08, [0x0C, 0x18, 0x28, 0x38], [0x10, 0x20, 0x30, 0x40], 0x48, 0x50, 0x60, 0x38 );

	/// <summary>How many meshes an effect has, from its c-file alone.</summary>
	public static int Count( byte[] c ) => Bytes.U32( c, 0 ) != Effect.Signature ? 0 : Math.Max( 0, Bytes.I32( c, Effect.IsWide( c ) ? 0x40 : 0x28 ) );

	/// <param name="c">The effect's .cefct_pc.</param>
	/// <param name="g">Its .gefct_pc.</param>
	public static List<EffectMesh> Read( byte[] c, byte[] g )
	{
		if ( Bytes.U32( c, 0 ) != Effect.Signature || Bytes.I32( c, 4 ) is < 21 or > 26 ) throw new InvalidDataException( "not one of Guerrilla's effects" );
		var l = Effect.IsWide( c ) ? s_remastered : s_guerrilla;
		long Offset( int at ) => l.Pointer == 8 ? BitConverter.ToInt64( c, at ) : Bytes.U32( c, at );
		int Inside( long at, long bytes ) => at >= 0 && at + bytes <= c.Length ? (int)at : throw new InvalidDataException( $"0x{at:X} past the end" );
		int count = Count( c ), first = Inside( Offset( l.Pointer == 8 ? 0x48 : 0x2C ), (long)count * l.Size ), names = Inside( Offset( l.Names ), 0 );
		var meshes = new List<EffectMesh>();
		int part = 0;
		for ( int k = 0; k < count; k++ )
		{
			int at = first + k * l.Size;
			// Where a list of keys is, and how many
			(int From, int Count) Keys( int list, int size )
			{
				int many = Bytes.I32( c, at + l.Counts[list] );
				if ( many is < 0 or > 4096 ) throw new InvalidDataException( $"{many} keys" );
				return many == 0 ? (0, 0) : (Inside( Offset( at + l.Lists[list] ), (long)many * size ), many);
			}
			Vec3 V( int p ) => new( Bytes.F32( c, p ), Bytes.F32( c, p + 4 ), Bytes.F32( c, p + 8 ) );
			var (placesAt, places) = Keys( 0, 16 );
			var (turnsAt, turns) = Keys( 1, 20 );
			var (scalesAt, scales) = Keys( 2, 16 );
			var (opacitiesAt, opacities) = Keys( 3, 8 );
			var placeKeys = new Vec3[places];
			var turnKeys = new Quat[turns];
			var scaleKeys = new Vec3[scales];
			var opacityKeys = new float[opacities];
			for ( int n = 0; n < places; n++ ) placeKeys[n] = V( placesAt + n * 16 + 4 );
			for ( int n = 0; n < turns; n++ ) turnKeys[n] = new Quat( V( turnsAt + n * 20 + 4 ), Bytes.F32( c, turnsAt + n * 20 + 16 ) );
			for ( int n = 0; n < scales; n++ ) scaleKeys[n] = V( scalesAt + n * 16 + 4 );
			for ( int n = 0; n < opacities; n++ ) opacityKeys[n] = Bytes.F32( c, opacitiesAt + n * 8 + 4 );
			int block = Inside( Offset( at + l.Block ), 0x30 ), map = Inside( Offset( at + l.Map ), 8 );
			if ( Bytes.I32( c, at + l.Materials ) != 1 ) throw new InvalidDataException( $"a mesh with {Bytes.I32( c, at + l.Materials )} materials" );
			var (positions, normals, uvs, triangles, size) = Geometry( c, block, g, part );
			part = Bytes.Align( part + size, 16 );
			var (shader, flags, textures, constants) = Material( c, map, l.Pointer, names );
			meshes.Add( new EffectMesh
			{
				Name = Bytes.Name( c, Inside( Offset( at ), 1 ), 256 ),
				Type = Bytes.I32( c, at + l.Type ),
				Places = placeKeys,
				Turns = turnKeys,
				Scales = scaleKeys,
				Opacities = opacityKeys,
				Shader = shader,
				Flags = flags,
				Textures = textures,
				Constants = constants,
				Positions = positions,
				Normals = normals,
				Uvs = uvs,
				Triangles = triangles,
			} );
		}
		return meshes;
	}

	const int SubmeshSize = 44, RenderBlockSize = 20;

	/// <summary>A mesh block's vertices and triangles from its part of the g-file, and that part's size.</summary>
	static (Vec3[] Positions, Vec3[] Normals, Vec2[][] Uvs, int[] Triangles, int Size) Geometry( byte[] c, int at, byte[] g, int data )
	{
		int version = Bytes.I32( c, at ), size = Bytes.I32( c, at + 8 );
		if ( version is not (4 or 6) || size < 0x30 || at + size > c.Length || Bytes.U32( c, at + size - 4 ) != Bytes.U32( c, at + 4 ) )
			throw new InvalidDataException( $"no mesh block of version 4 or 6 at 0x{at:X}" );
		if ( Bytes.U32( g, data ) != Bytes.U32( c, at + 4 ) ) throw new InvalidDataException( "the mesh block's part of the g-file isn't its own" );
		int vertices = Bytes.I32( c, at + 0x18 ), vertexSize = Bytes.U8( c, at + 0x1C ), sets = Bytes.U8( c, at + 0x1E ), indices = Bytes.I32( c, at + 0x24 );
		if ( vertices is < 0 or > 1_000_000 || indices is < 0 or > 3_000_000 || Bytes.U8( c, at + 0x2C ) != 2 || Bytes.U8( c, at + 0x2D ) != 0 || vertexSize < 16 + sets * 4 )
			throw new InvalidDataException( "an unexpected mesh block" );
		int indexAt = MeshBuffers.IndexAt( data ), vertexAt = MeshBuffers.VertexAt( data, 2, indices );

		var positions = new Vec3[vertices];
		var normals = new Vec3[vertices];
		Vec2[][] uvs = [new Vec2[vertices], new Vec2[vertices], new Vec2[vertices]];
		int uvAt = vertexSize - 4 * sets;
		for ( int v = 0; v < vertices; v++ )
		{
			int p = vertexAt + v * vertexSize;
			positions[v] = new Vec3( Bytes.F32( g, p ), Bytes.F32( g, p + 4 ), Bytes.F32( g, p + 8 ) );
			var normal = new Vec3( Bytes.U8( g, p + 12 ), Bytes.U8( g, p + 13 ), Bytes.U8( g, p + 14 ) ) / 127.5f - Vec3.One;
			normals[v] = normal.LengthSquared() > 1e-6f ? Vec3.Normalize( normal ) : Vec3.UnitY;
			for ( int s = 0; s < Math.Min( sets, 3 ); s++ ) uvs[s][v] = new Vec2( Bytes.I16( g, p + uvAt + 4 * s ), Bytes.I16( g, p + uvAt + 4 * s + 2 ) ) / 1024f;
		}

		int submeshes = Bytes.I32( c, at + 0x10 ), table = MeshBuffers.TableAt( at ), blocks = 0;
		for ( int s = 0; s < submeshes; s++ ) blocks += Bytes.I32( c, table + s * SubmeshSize );
		var triangles = new List<int>();
		for ( int b = 0; b < blocks; b++ )
		{
			int r = table + submeshes * SubmeshSize + b * RenderBlockSize, from = Bytes.I32( c, r + 4 ), many = Bytes.I32( c, r + 8 );
			if ( from < 0 || many < 0 || from + many > indices ) throw new InvalidDataException( $"render block {b} has indices {from} + {many} of {indices}" );
			for ( int i = 0; i + 2 < many; i++ )
			{
				int x = Bytes.U16( g, indexAt + (from + i) * 2 ), y = Bytes.U16( g, indexAt + (from + i + 1) * 2 ), z = Bytes.U16( g, indexAt + (from + i + 2) * 2 );
				if ( x == y || y == z || x == z ) continue;
				if ( x >= vertices || y >= vertices || z >= vertices ) throw new InvalidDataException( $"a vertex past the {vertices}" );
				bool turned = i % 2 != 0;
				triangles.Add( turned ? x : y );
				triangles.Add( turned ? y : x );
				triangles.Add( z );
			}
		}
		return (positions, normals, uvs, [.. triangles], Bytes.I32( c, at + 0x0C ));
	}

	/// <summary>A mesh's one material, from its material map.</summary>
	static (uint Shader, uint Flags, Dictionary<uint, string> Textures, Dictionary<uint, Vec4> Constants) Material( byte[] c, int map, int pointer, int names )
	{
		const int TexturesAt = 0x20;
		int at = Bytes.Align( map + 8 + Bytes.I32( c, map + 4 ) * pointer, 16 );
		int textures = Bytes.U16( c, at + 0x10 ), constants = Bytes.U8( c, at + 0x12 );
		var named = new Dictionary<uint, string>();
		for ( int t = 0; t < textures; t++ )
		{
			int e = at + TexturesAt + t * 12;
			var name = Bytes.Name( c, names + Bytes.I32( c, e ), 256 );
			if ( name.EndsWith( ".tga", StringComparison.OrdinalIgnoreCase ) ) name = name[..^4];
			if ( !name.Equals( "missing", StringComparison.OrdinalIgnoreCase ) ) named.TryAdd( Bytes.U32( c, e + 4 ), name );
		}
		int hashes = at + TexturesAt + textures * 12, values = Bytes.Align( hashes + constants * 4, 16 );
		var numbers = new Dictionary<uint, Vec4>();
		for ( int n = 0; n < constants; n++ )
		{
			int v = values + n * 16;
			numbers[Bytes.U32( c, hashes + n * 4 )] = new Vec4( Bytes.F32( c, v ), Bytes.F32( c, v + 4 ), Bytes.F32( c, v + 8 ), Bytes.F32( c, v + 12 ) );
		}
		return (Bytes.U32( c, at + 4 ), Bytes.U32( c, at + 12 ), named, numbers);
	}
}
