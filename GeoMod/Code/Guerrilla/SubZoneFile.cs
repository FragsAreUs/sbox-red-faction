using GeoMod.Formats;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>One of Guerrilla's version 6 mesh blocks, whose vertices and triangle strips are in another file; or one of Armageddon's version 9 (see <see cref="ModelMesh"/>) read the same way.</summary>
/// <remarks>
/// +0x04 a checksum, its size, its buffers' size; +0x10 submeshes, their table, vertices; +0x1C vertex size, format, UV sets; +0x20 where vertices are,
/// indices, where they are; +0x2C index size, topology (0 strips). The submeshes (44 bytes, how many render blocks first), then the render
/// blocks (20 bytes: material, first index, indices). Where things are is as <see cref="MeshBuffers"/> says.
/// </remarks>
public sealed class MeshBlock
{
	const int SubmeshSize = 44, RenderBlockSize = 20;

	readonly byte[] _c, _g;
	readonly int _at, _data;

	/// <summary>Armageddon's, whose vertices are read where they are.</summary>
	readonly ModelMesh _nine;

	public int Size => Bytes.I32( _c, _at + 8 );
	public int DataSize => Bytes.I32( _c, _at + 12 );
	public int Vertices { get; }
	public int VertexSize => _nine?.VertexSize ?? Bytes.U8( _c, _at + 0x1C );
	public int Format => _nine?.Format ?? Bytes.U8( _c, _at + 0x1D );

	/// <param name="data">Where its buffers start in g.</param>
	public MeshBlock( byte[] c, int at, byte[] g, int data )
	{
		(_c, _at, _g, _data) = (c, at, g, data);
		if ( !Is( c, at ) && !ModelMesh.Is( c, at ) ) throw new InvalidDataException( "not a mesh block (version 6 or 9)" );
		if ( Bytes.U32( g, data ) != Bytes.U32( c, at + 4 ) ) throw new InvalidDataException( "the mesh block's buffers aren't its own" );
		if ( Bytes.I32( c, at ) == ModelMesh.Version )
		{
			_nine = new ModelMesh( c, at, g, data, true );
			Vertices = _nine.Vertices;
			return;
		}
		Vertices = Bytes.I32( c, at + 0x18 );
		if ( Vertices is < 0 or > 1_000_000 || Bytes.U8( c, at + 0x2C ) != 2 || Bytes.U8( c, at + 0x2D ) != 0 ) throw new InvalidDataException( "an unexpected mesh block" );
	}

	/// <summary>Whether a mesh block of the game's version starts here (Armageddon's 9, Guerrilla's 6).</summary>
	public static bool Is( byte[] c, int at, bool armageddon ) => armageddon ? ModelMesh.Is( c, at ) : Is( c, at );

	/// <summary>Whether a mesh block starts here: it ends with its checksum.</summary>
	public static bool Is( byte[] c, int at )
	{
		if ( at + 0x30 > c.Length || Bytes.I32( c, at ) != 6 || Bytes.I32( c, at + 4 ) == 0 ) return false;
		int size = Bytes.I32( c, at + 8 );
		return size > 0x30 && size <= c.Length - at && Bytes.U32( c, at + size - 4 ) == Bytes.U32( c, at + 4 );
	}

	/// <summary>Where a vertex is in its buffers.</summary>
	public int VertexAt( int vertex ) => _nine is not null ? _nine.VertexAt( vertex ) : MeshBuffers.VertexAt( _data, 2, Bytes.I32( _c, _at + 0x24 ) ) + vertex * VertexSize;

	/// <summary>Each render block's material and triangles, the other way round from the game's: s&amp;box's front is anticlockwise.</summary>
	public List<(int Material, List<int> Triangles)> Parts()
	{
		if ( _nine is not null )
		{
			var all = new List<(int Material, List<int> Triangles)>();
			foreach ( var submesh in _nine.Submeshes ) all.AddRange( submesh );
			return all;
		}
		int submeshes = Bytes.I32( _c, _at + 0x10 ), table = MeshBuffers.TableAt( _at ), indices = MeshBuffers.IndexAt( _data ), blocks = 0;
		for ( int s = 0; s < submeshes; s++ ) blocks += Bytes.I32( _c, table + s * SubmeshSize );
		var parts = new List<(int, List<int>)>();
		for ( int k = 0; k < blocks; k++ )
		{
			int block = table + submeshes * SubmeshSize + k * RenderBlockSize, first = indices + Bytes.I32( _c, block + 4 ) * 2, many = Bytes.I32( _c, block + 8 );
			var triangles = new List<int>( Math.Max( many, 0 ) );
			for ( int i = 0; i + 2 < many; i++ )
			{
				int a = Bytes.U16( _g, first + i * 2 ), b = Bytes.U16( _g, first + i * 2 + 2 ), c = Bytes.U16( _g, first + i * 2 + 4 );
				if ( a == b || b == c || a == c ) continue;
				if ( a >= Vertices || b >= Vertices || c >= Vertices ) throw new InvalidDataException( $"a vertex past the {Vertices}" );
				triangles.Add( i % 2 != 0 ? a : b );
				triangles.Add( i % 2 != 0 ? b : a );
				triangles.Add( c );
			}
			parts.Add( (Bytes.U16( _c, block ), triangles) );
		}
		return parts;
	}
}

/// <summary>A road laid into a sub-zone's ground, which is cut open under it.</summary>
public sealed class Road
{
	public Vec3[] Positions, Normals, Tangents;
	public Vec2[] Uvs;
	/// <summary>How much of the road shows at each vertex (the rest is ground): none at its ends and joins.</summary>
	public float[] Shown;
	public List<int> Triangles = new();
	public TerrainMaterial Material;
}

/// <summary>
/// The ground of a ninth of one of Guerrilla's zones (.ctmesh_pc with its .gtmesh_pc, "SUBZ" version 31) or of Armageddon's (version 42), in the world,
/// in metres.
/// </summary>
/// <remarks>
/// Armageddon's has a checksum at 0x0C, so its names' size is at 0x14 and they start at 0x18; B has a 1 before it; its mesh blocks are of version 9
/// (the ground's vertices format 24, its roads' 36, laid out as Guerrilla's 14 and 25); its grid steps are 255/511 m, its zones being 255 m wide.
/// 0x08 its number; 0x10 its names' size, the names from 0x14, to 4; then (B) its number, origin x, 0, origin z, patches (0: no ground), +0x58 stitch
/// pieces, +0x60 roads; after the patches the ground's mesh block (a submesh a patch). After it: the stitch pieces, a word and, if it isn't 0, the mesh
/// of the ground round them, then the roads: their records, and for each its mesh, texture names and material. Each mesh's buffers follow the one's before.
/// </remarks>
public sealed class SubZoneFile
{
	/// <summary>The render blocks' material from which they are cliffs: the zone's first cliff material.</summary>
	public const int FirstCliff = 3;

	public Vec3[] Positions { get; } = Array.Empty<Vec3>();
	public Vec3[] Normals { get; } = Array.Empty<Vec3>();
	/// <summary>How much of a cliff shows over the ground at each vertex.</summary>
	public float[] Cliff { get; } = Array.Empty<float>();
	/// <summary>The triangles of the ground (-1) and of each of the zone's cliff materials. A triangle that is both is the cliff's.</summary>
	public Dictionary<int, List<int>> Triangles { get; } = new();
	public List<Road> Roads { get; } = new();

	/// <summary>The ground round the zone's rocks and roads, whose edges aren't on the grid.</summary>
	public Vec3[] SkirtPositions { get; } = Array.Empty<Vec3>();
	public Vec3[] SkirtNormals { get; } = Array.Empty<Vec3>();
	public List<int> SkirtTriangles { get; } = new();

	public SubZoneFile( byte[] c, byte[] g )
	{
		if ( Bytes.U32( c, 0 ) != 0x5A425553 || Bytes.I32( c, 4 ) is not (31 or 42) ) throw new InvalidDataException( "not a sub-zone (version 31 or 42)" );
		bool armageddon = Bytes.I32( c, 4 ) == 42;
		int b = armageddon ? Bytes.Align( 0x18 + Bytes.I32( c, 0x14 ), 4 ) + 4 : Bytes.Align( 0x14 + Bytes.I32( c, 0x10 ), 4 );
		if ( armageddon && Bytes.I32( c, b ) != Bytes.I32( c, 8 ) ) throw new InvalidDataException( "the sub-zone's header isn't laid out as expected" );
		float originX = Bytes.F32( c, b + 4 ), originZ = Bytes.F32( c, b + 12 ), step = armageddon ? ZoneGrid.ArmageddonSize / 511 : 1, size = armageddon ? ZoneGrid.ArmageddonSize : ZoneGrid.Size;
		if ( Bytes.I32( c, b + 16 ) == 0 ) return;

		int at = b + 0x44;
		while ( at + 0x30 <= c.Length && !MeshBlock.Is( c, at, armageddon ) ) at += 4;
		var block = new MeshBlock( c, at, g, 0 );
		if ( block.Format != (armageddon ? 24 : 14) || block.VertexSize != 8 ) throw new InvalidDataException( $"ground of vertex format {block.Format}" );
		Positions = new Vec3[block.Vertices];
		Normals = new Vec3[block.Vertices];
		Cliff = new float[block.Vertices];
		for ( int v = 0; v < block.Vertices; v++ )
		{
			int p = block.VertexAt( v );
			Positions[v] = new Vec3( originX + Bytes.U8( g, p + 2 ) * step, Bytes.I16( g, p ) / 64f, originZ + (Bytes.U8( g, p + 3 ) ^ 0x80) * step );
			Normals[v] = Direction( g, p + 4 );
			Cliff[v] = Math.Clamp( Bytes.U8( g, p + 7 ) / 127.5f - 1, 0, 1 );
		}
		Sort( block );

		// The stitch pieces: 104 bytes each, then for each its name, its skirts and the pieces it is stitched to
		int data = Bytes.Align( block.DataSize, 16 ), pieces = Bytes.Align( at + block.Size, 4 ), count = Bytes.I32( c, b + 0x58 ), roads = Bytes.I32( c, b + 0x60 );
		at = pieces + count * 104;
		for ( int k = 0; k < count; k++ )
		{
			at = Bytes.Align( at + Bytes.Name( c, at ).Length + 1, 4 );
			at += Bytes.I32( c, pieces + k * 104 + 4 ) * 32 + Bytes.I32( c, pieces + k * 104 + 12 ) * 4;
		}
		var centre = new Vec3( Middle( b + 0x20 ), 0, Middle( b + 0x28 ) );
		float Middle( int p ) => (MathF.Floor( (Bytes.F32( c, p ) + Bytes.F32( c, p + 12 )) / 2 / size ) + 0.5f) * size;
		if ( Bytes.I32( c, at ) == 0 ) at += 4;
		else
		{
			at = Bytes.Align( at + 4, 16 );
			block = new MeshBlock( c, at, g, data );
			SkirtPositions = new Vec3[block.Vertices];
			SkirtNormals = new Vec3[block.Vertices];
			for ( int v = 0; v < block.Vertices; v++ )
			{
				int p = block.VertexAt( v );
				SkirtPositions[v] = centre + ZoneFile.V( g, p );
				SkirtNormals[v] = Direction( g, p + 12 );
			}
			foreach ( var (_, triangles) in block.Parts() ) SkirtTriangles.AddRange( triangles );
			data = Bytes.Align( data + block.DataSize, 16 );
			at += block.Size;
		}

		int records = Bytes.Align( at, 4 );
		at = records + roads * 40;
		for ( int k = 0; k < roads; k++ )
		{
			at = Bytes.Align( at, 16 );
			block = new MeshBlock( c, at, g, data );
			int names = Bytes.Align( at + block.Size + Bytes.I32( c, records + k * 40 ) * 4, 4 ) + 4;
			at = Bytes.Align( names + Bytes.I32( c, names - 4 ), 16 ) + 16;
			Roads.Add( ReadRoad( g, block, ZoneFile.V( c, records + k * 40 + 0x1C ), TerrainMaterial.Read( c, at, names, armageddon ) ) );
			at += Bytes.I32( c, at );
			data = Bytes.Align( data + block.DataSize, 16 );
		}
	}

	/// <summary>
	/// Guerrilla draws a cliff's edge over the ground, fading in: the same triangles in both. Here they are drawn once, as the cliff's, whose shader has
	/// the ground too.
	/// </summary>
	void Sort( MeshBlock block )
	{
		static long Key( List<int> t, int i )
		{
			long a = t[i], b = t[i + 1], c = t[i + 2];
			long low = Math.Min( a, Math.Min( b, c ) ), high = Math.Max( a, Math.Max( b, c ) );
			return low << 42 | (a + b + c - low - high) << 21 | high;
		}
		var parts = block.Parts();
		var cliffs = new HashSet<long>();
		foreach ( var (material, triangles) in parts )
		{
			if ( material < FirstCliff ) continue;
			ListOf( material - FirstCliff ).AddRange( triangles );
			for ( int i = 0; i < triangles.Count; i += 3 ) cliffs.Add( Key( triangles, i ) );
		}
		foreach ( var (material, triangles) in parts )
			for ( int i = 0; material < FirstCliff && i < triangles.Count; i += 3 )
				if ( !cliffs.Contains( Key( triangles, i ) ) ) ListOf( -1 ).AddRange( triangles.GetRange( i, 3 ) );
	}

	List<int> ListOf( int kind )
	{
		if ( !Triangles.TryGetValue( kind, out var list ) ) Triangles[kind] = list = new();
		return list;
	}

	static Road ReadRoad( byte[] g, MeshBlock block, Vec3 origin, TerrainMaterial material )
	{
		if ( block.Format is not (25 or 36) || block.VertexSize != 24 ) throw new InvalidDataException( $"a road of vertex format {block.Format}" );
		int many = block.Vertices;
		var road = new Road { Positions = new Vec3[many], Normals = new Vec3[many], Tangents = new Vec3[many], Uvs = new Vec2[many], Shown = new float[many], Material = material };
		for ( int v = 0; v < many; v++ )
		{
			int p = block.VertexAt( v );
			road.Positions[v] = origin + ZoneFile.V( g, p );
			road.Normals[v] = Direction( g, p + 12 );
			road.Shown[v] = Math.Clamp( Bytes.U8( g, p + 15 ) / 127.5f - 1, 0, 1 );
			road.Tangents[v] = Direction( g, p + 16 );
			road.Uvs[v] = new Vec2( Bytes.I16( g, p + 20 ), Bytes.I16( g, p + 22 ) ) / 1024f;
		}
		foreach ( var (_, triangles) in block.Parts() ) road.Triangles.AddRange( triangles );
		return road;
	}

	static Vec3 Direction( byte[] b, int at ) => Vec3.Normalize( new Vec3( Bytes.U8( b, at ), Bytes.U8( b, at + 1 ), Bytes.U8( b, at + 2 ) ) / 127.5f - Vec3.One );
}
