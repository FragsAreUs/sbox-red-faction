using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Formats;

/// <summary>
/// One of Armageddon's mesh blocks (version 9), as its destructible objects, stitch pieces, vehicles and foliage meshes have one: the vertices, and
/// submeshes made of render blocks, each the triangles of one material. Positions are Armageddon's: metres, x right, y up, z forward.
/// </summary>
/// <remarks>
/// +0x04 a checksum, the block's size, its buffers' size; +0x10 detail levels, submeshes, where their table is (from the block), vertices; +0x20 vertex
/// size, format, UV sets; +0x3C where the vertices are, indices, where they are; +0x48 index size (2 or 4), topology (0 strips, 1 lists), render
/// blocks (16 bits; 0 in the ground's skirts and roads, whose submeshes count them). The submeshes, 48 bytes each (how many render blocks first, then its pivot and box), then the render blocks, 20 bytes each
/// (material, first index, indices); its last 4 bytes are the checksum again. A vertex: position, normal (+12), a tangent (+16) when there is room for one, the UV
/// sets last (16 bits each, 1024 a unit). Where the buffers are is from the g-file's start, or, in a foliage mesh, which has no g-file, from the block's.
/// </remarks>
public sealed class ModelMesh
{
	public const int Version = 9;
	const int SubmeshSize = 48, BlockSize = 20;

	/// <summary>Its bytes in the c-file.</summary>
	public int Size { get; }
	public int DetailLevels { get; }
	public int VertexSize { get; }
	public int Format { get; }

	public Vec3[] Positions { get; }
	public Vec3[] Normals { get; }
	/// <summary>Which way a texture's U goes, and which side its V is (1 or -1); 0 and 1 where a vertex has no tangent.</summary>
	public Vec3[] Tangents { get; }
	public float[] TangentSigns { get; }
	/// <summary>Three sets a vertex, those it has; 0 in the others.</summary>
	public Vec2[][] Uvs { get; }
	/// <summary>Each submesh's render blocks: a material and its triangles, the other way round from the game's: s&amp;box's front is anticlockwise.</summary>
	public List<List<(int Material, List<int> Triangles)>> Submeshes { get; } = new();

	/// <summary>Whether a mesh block of version 9 starts here: it ends with its checksum.</summary>
	public static bool Is( byte[] c, int at )
	{
		if ( at < 0 || at + 0x50 > c.Length || Bytes.I32( c, at ) != Version ) return false;
		int size = Bytes.I32( c, at + 8 );
		return size >= 0x50 && size <= c.Length - at && Bytes.U32( c, at + size - 4 ) == Bytes.U32( c, at + 4 );
	}

	/// <summary>How many vertices it has.</summary>
	public int Vertices { get; }

	readonly int _vertexAt;

	/// <summary>Where a vertex is in the buffers: a packed one is for the caller to read.</summary>
	public int VertexAt( int vertex ) => _vertexAt + vertex * VertexSize;

	/// <param name="at">Where it starts in c.</param>
	/// <param name="g">The file its buffers are in.</param>
	/// <param name="data">Where in g the places of the buffers are counted from.</param>
	/// <param name="packed">Whether its vertices are packed in a way of their own (the ground's 8 bytes): they aren't read here, see <see cref="VertexAt"/>.</param>
	public ModelMesh( byte[] c, int at, byte[] g, int data = 0, bool packed = false )
	{
		if ( !Is( c, at ) ) throw new InvalidDataException( $"no mesh block of version {Version} at 0x{at:X}" );
		Size = Bytes.I32( c, at + 8 );
		DetailLevels = Bytes.I32( c, at + 0x10 );
		int submeshes = Count( Bytes.I32( c, at + 0x14 ), 100_000 ), table = at + Bytes.I32( c, at + 0x18 ), vertices = Count( Bytes.I32( c, at + 0x1C ), 10_000_000 );
		VertexSize = Bytes.U8( c, at + 0x20 );
		Format = Bytes.U8( c, at + 0x21 );
		int uvSets = Bytes.U8( c, at + 0x22 );
		int vertexAt = data + Bytes.I32( c, at + 0x3C ), indices = Count( Bytes.I32( c, at + 0x40 ), 30_000_000 ), indexAt = data + Bytes.I32( c, at + 0x44 );
		int indexSize = Bytes.U8( c, at + 0x48 ), topology = Bytes.U8( c, at + 0x49 ), blocks = Bytes.U16( c, at + 0x4A );
		if ( indexSize is not (2 or 4) || topology > 1 ) throw new InvalidDataException( $"{indexSize}-byte indices, topology {topology}" );
		Vertices = vertices;
		_vertexAt = vertexAt;
		if ( packed ) vertices = 0;
		else if ( VertexSize < 16 + uvSets * 4 ) throw new InvalidDataException( $"{VertexSize}-byte vertices with {uvSets} UV sets" );
		int blockAt = table + submeshes * SubmeshSize;
		if ( blocks == 0 )
		{
			// The ground's skirts and roads leave the count at 0: their submeshes say how many render blocks there are.
			for ( int s = 0; s < submeshes; s++ ) blocks += Count( Bytes.I32( c, table + s * SubmeshSize ), 100_000 );
		}
		if ( blockAt + blocks * BlockSize > at + Size - 4 ) throw new InvalidDataException( "the mesh block's render blocks run past its checksum" );

		Positions = new Vec3[vertices];
		Normals = new Vec3[vertices];
		Tangents = new Vec3[vertices];
		TangentSigns = new float[vertices];
		Uvs = new[] { new Vec2[vertices], new Vec2[vertices], new Vec2[vertices] };
		bool tangents = VertexSize >= 20 + uvSets * 4;
		int uvAt = VertexSize - 4 * uvSets;
		Vec3 Direction( int p ) => new Vec3( Bytes.U8( g, p ), Bytes.U8( g, p + 1 ), Bytes.U8( g, p + 2 ) ) / 127.5f - Vec3.One;
		for ( int i = 0; i < vertices; i++ )
		{
			int p = vertexAt + i * VertexSize;
			Positions[i] = new Vec3( Bytes.F32( g, p ), Bytes.F32( g, p + 4 ), Bytes.F32( g, p + 8 ) );
			Normals[i] = Vec3.Normalize( Direction( p + 12 ) );
			if ( tangents ) Tangents[i] = Direction( p + 16 );
			TangentSigns[i] = tangents && Bytes.U8( g, p + 19 ) < 128 ? -1 : 1;
			for ( int k = 0; k < Math.Min( uvSets, 3 ); k++ ) Uvs[k][i] = new Vec2( Bytes.I16( g, p + uvAt + 4 * k ), Bytes.I16( g, p + uvAt + 4 * k + 2 ) ) / 1024f;
		}

		int next = 0;
		for ( int s = 0; s < submeshes; s++ )
		{
			var parts = new List<(int, List<int>)>();
			int count = Bytes.I32( c, table + s * SubmeshSize );
			for ( int b = 0; b < count && next < blocks; b++, next++ )
			{
				int r = blockAt + next * BlockSize, first = Bytes.I32( c, r + 4 ), many = Bytes.I32( c, r + 8 );
				if ( first < 0 || many < 0 || first + many > indices ) throw new InvalidDataException( $"render block {next} has indices {first} + {many} of {indices}" );
				int Index( int i )
				{
					int v = indexSize == 2 ? Bytes.U16( g, indexAt + i * 2 ) : Bytes.I32( g, indexAt + i * 4 );
					return v >= 0 && v < Vertices ? v : throw new InvalidDataException( $"vertex {v} of {Vertices}" );
				}
				var triangles = new List<int>( many );
				for ( int i = 0; i + 2 < many; i += topology == 0 ? 1 : 3 )
				{
					int x = Index( first + i ), y = Index( first + i + 1 ), z = Index( first + i + 2 );
					if ( x == y || y == z || x == z ) continue;
					bool turned = topology == 0 && i % 2 != 0;
					triangles.Add( turned ? x : y );
					triangles.Add( turned ? y : x );
					triangles.Add( z );
				}
				parts.Add( (Bytes.U16( c, r ), triangles) );
			}
			Submeshes.Add( parts );
		}
	}

	static int Count( int value, int most ) => value >= 0 && value <= most ? value : throw new InvalidDataException( $"a count of {value}" );
}
