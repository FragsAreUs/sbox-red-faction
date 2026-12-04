using GeoMod.Formats;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// One of Guerrilla's destructible object files (.cchk_pc, version 55, Re-Mars-tered's 56, with its .gchk_pc of vertices and
/// indices): buildings and props; or one of Armageddon's (version 62), whose stitch pieces (.cstch_pc) are the same. Positions are
/// Guerrilla's: metres, x right, y up, z forward.
/// </summary>
/// <remarks>
/// Header: 0x14 + 0x200 where the general objects end, 0x1C and 0x20 where the collision is and its size, 0x28 where the
/// destruction data is, 0x158 general objects, 0x180 script points, 0x18C object ids. At 0x200 the mesh block
/// (version 6); then the texture names and materials; general objects; destruction data; collision; object ids.
/// Version 56 has room for 8 bytes where 55 has for pointers of 4, so the header and the general objects are longer (<see cref="Layout"/>).
/// Armageddon's version 62 is laid out as 55, but its mesh block is version 9 (<see cref="ModelMesh"/>), its materials' textures start at +0x24,
/// its general objects are 100 bytes and its object ids 808. Its stitch pieces are files as a whole, whose second submesh is a copy of the first
/// for far away.
/// </remarks>
public sealed class ChunkFile
{
	const uint Magic = 0xB0CEEFA5;
	const int SubmeshSize = 44, BlockSize = 20, PieceSize = 64, PieceDataSize = 12, LinkSize = 16, GroupSize = 60;
	const int ScriptPointSize = 116;
	const int Unbreakable = 0x20;

	/// <summary>Where things are that aren't at the same place in both versions.</summary>
	/// <param name="Mesh">The mesh block.</param>
	/// <param name="General">How many general objects there are, then script points, then object ids.</param>
	/// <param name="GeneralSize">A general object's bytes, and GeneralBox where its box is in it; the rest follows that.</param>
	/// <param name="Pointer">A pointer's bytes.</param>
	/// <param name="IdSize">An object id's bytes.</param>
	/// <param name="Textures">Where a material's textures start in it.</param>
	readonly record struct Layout( int Mesh, int General, int ScriptPoints, int Ids, int GeneralSize, int GeneralBox, int Pointer, int IdSize, int Textures );

	static readonly Dictionary<int, Layout> s_layouts = new()
	{
		[55] = new( 0x200, 0x158, 0x180, 0x18C, 88, 4, 4, 520, 0x20 ),
		[56] = new( 0x2C0, 0x164, 0x1AC, 0x1C0, 96, 8, 8, 520, 0x20 ),
		[62] = new( 0x200, 0x158, 0x180, 0x18C, 100, 4, 4, 808, 0x24 ),
	};

	/// <summary>Whether it is Armageddon's.</summary>
	public bool IsArmageddon { get; }

	readonly Layout _layout;

	public Vec3[] Positions { get; private set; }
	public Vec3[] Normals { get; private set; }
	public Vec2[] Uvs { get; private set; }
	/// <summary>The second and third sets of texture coordinates; 0 where a file hasn't them.</summary>
	public Vec2[] Uvs2 { get; private set; }
	public Vec2[] Uvs3 { get; private set; }
	/// <summary>Which way a texture's U goes, and which side its V is (1 or -1).</summary>
	public Vec3[] Tangents { get; private set; }
	public float[] TangentSigns { get; private set; }
	public List<Submesh> Submeshes { get; } = new();
	public List<GameMaterial> Materials { get; } = new();

	/// <summary>The breakable objects' groups, pieces and links; an object's Number is its place here.</summary>
	public List<Breakable> Breakables { get; } = new();

	/// <summary>The loose objects, each as one piece; an object's Number is its place here.</summary>
	public List<Breakable> Loose { get; } = new();

	/// <summary>The objects in the file, as what is drawn while they are whole.</summary>
	public List<ChunkObject> Objects { get; } = new();

	/// <summary>Where effects and other things belong on it.</summary>
	public List<ScriptPoint> Points { get; } = new();

	/// <summary>A material, or an empty one for a number the file hasn't.</summary>
	public GameMaterial MaterialOf( int number ) => number < Materials.Count ? Materials[number] : new GameMaterial();

	/// <summary>The object a zone names by its uid; the first that is drawn for 0 or one the file hasn't.</summary>
	public ChunkObject ObjectOf( uint uid ) =>
		(uid != 0 ? Objects.FirstOrDefault( x => x.Uid == uid && x.Whole.Count > 0 ) : null) ?? Objects.FirstOrDefault( x => x.Whole.Count > 0 );

	/// <summary>An object's groups and pieces; null for a file as a whole.</summary>
	public Breakable PartsOf( ChunkObject of ) => of.Number < 0 ? null : (of.Breakable ? Breakables : Loose)[of.Number];

	readonly byte[] _c;
	int _at;  // where the mesh block, then the names, then the materials end

	public ChunkFile( byte[] file, byte[] buffers )
	{
		_c = file;
		if ( I( 0 ) != unchecked((int)Magic) || !s_layouts.TryGetValue( I( 4 ), out _layout ) ) throw new InvalidDataException( $"not a destructible object of version {string.Join( " or ", s_layouts.Keys )}" );
		if ( I( 0x10 ) != _layout.Mesh ) throw new InvalidDataException( $"the mesh block isn't at 0x{_layout.Mesh:X}" );
		IsArmageddon = I( 4 ) == 62;
		if ( IsArmageddon ) ReadArmageddonMesh( buffers );
		else ReadMesh( buffers );
		ReadMaterials();
		ReadObjects();
	}

	int I( int offset ) => Bytes.I32( _c, offset );
	float F( int offset ) => Bytes.F32( _c, offset );
	Vec3 V( int offset ) => new( F( offset ), F( offset + 4 ), F( offset + 8 ) );

	void ReadMesh( byte[] g )
	{
		int m = _layout.Mesh;
		if ( I( m ) is not (6 or 4) ) throw new InvalidDataException( $"mesh block version {I( m )}" );
		int submeshes = Count( I( m + 0x10 ), 100_000 ), table = MeshBuffers.TableAt( m ), vertices = Count( I( m + 0x18 ), 10_000_000 );
		int size = Bytes.U8( _c, m + 0x1C ), uvSets = Bytes.U8( _c, m + 0x1E );
		int indices = Count( I( m + 0x24 ), 30_000_000 ), indexSize = Bytes.U8( _c, m + 0x2C ), topology = Bytes.U8( _c, m + 0x2D ), blocks = Bytes.U16( _c, m + 0x2E );
		if ( indexSize is not (2 or 4) ) throw new InvalidDataException( $"{indexSize}-byte indices" );
		if ( size < 16 + uvSets * 4 ) throw new InvalidDataException( $"{size}-byte vertices with {uvSets} UV sets" );
		int indexAt = MeshBuffers.IndexAt( 0 ), vertexAt = MeshBuffers.VertexAt( 0, indexSize, indices );

		Positions = new Vec3[vertices];
		Normals = new Vec3[vertices];
		Uvs = new Vec2[vertices];
		Uvs2 = new Vec2[vertices];
		Uvs3 = new Vec2[vertices];
		Tangents = new Vec3[vertices];
		TangentSigns = new float[vertices];
		bool tangents = size >= 20 + uvSets * 4;
		int uvAt = size - 4 * uvSets;
		for ( int i = 0; i < vertices; i++ )
		{
			int p = vertexAt + i * size;
			Positions[i] = new Vec3( Bytes.F32( g, p ), Bytes.F32( g, p + 4 ), Bytes.F32( g, p + 8 ) );
			Normals[i] = Vec3.Normalize( new Vec3( Bytes.U8( g, p + 12 ), Bytes.U8( g, p + 13 ), Bytes.U8( g, p + 14 ) ) / 127.5f - Vec3.One );
			if ( tangents )
			{
				Tangents[i] = new Vec3( Bytes.U8( g, p + 16 ), Bytes.U8( g, p + 17 ), Bytes.U8( g, p + 18 ) ) / 127.5f - Vec3.One;
				TangentSigns[i] = Bytes.U8( g, p + 19 ) >= 128 ? 1f : -1f;
			}
			if ( uvSets > 2 ) Uvs3[i] = new Vec2( Bytes.I16( g, p + uvAt + 8 ), Bytes.I16( g, p + uvAt + 10 ) ) / 1024f;
			if ( uvSets > 1 ) Uvs2[i] = new Vec2( Bytes.I16( g, p + uvAt + 4 ), Bytes.I16( g, p + uvAt + 6 ) ) / 1024f;
			if ( uvSets > 0 ) Uvs[i] = new Vec2( Bytes.I16( g, p + uvAt ), Bytes.I16( g, p + uvAt + 2 ) ) / 1024f;
		}

		int blockAt = table + submeshes * SubmeshSize, next = 0;
		for ( int s = 0; s < submeshes; s++ )
		{
			int count = I( table + s * SubmeshSize );
			var parts = new List<MeshPart>();
			for ( int b = 0; b < count && next < blocks; b++, next++ )
			{
				int r = blockAt + next * BlockSize, first = I( r + 4 ), many = I( r + 8 );
				if ( first < 0 || many < 0 || first + many > indices ) throw new InvalidDataException( $"render block {next} has indices {first} + {many} of {indices}" );
				var triangles = new List<int>( many );
				int Index( int i )
				{
					int v = indexSize == 2 ? Bytes.U16( g, indexAt + i * 2 ) : Bytes.I32( g, indexAt + i * 4 );
					return v >= 0 && v < vertices ? v : throw new InvalidDataException( $"vertex {v} of {vertices}" );
				}
				for ( int i = 0; i + 2 < many; i += topology == 0 ? 1 : 3 )
				{
					int x = Index( first + i ), y = Index( first + i + 1 ), z = Index( first + i + 2 );
					if ( x == y || y == z || x == z ) continue;
					bool turned = topology == 0 && i % 2 != 0;
					triangles.Add( turned ? x : y );  // the other way round from Guerrilla's: s&box's front is anticlockwise
					triangles.Add( turned ? y : x );
					triangles.Add( z );
				}
				parts.Add( new MeshPart( Bytes.U16( _c, r ), triangles ) );
			}
			Submeshes.Add( new Submesh( parts ) );
		}

		// The block ends with its checksum: that checks the counts read
		int end = blockAt + blocks * BlockSize;
		if ( I( end ) != I( m + 4 ) ) throw new InvalidDataException( "the mesh block doesn't end with its checksum" );
		_at = m + I( m + 8 );
	}

	/// <summary>Armageddon's mesh block, brought to the shape Guerrilla's is read to.</summary>
	void ReadArmageddonMesh( byte[] g )
	{
		var mesh = new ModelMesh( _c, _layout.Mesh, g );
		Positions = mesh.Positions;
		Normals = mesh.Normals;
		Tangents = mesh.Tangents;
		TangentSigns = mesh.TangentSigns;
		(Uvs, Uvs2, Uvs3) = (mesh.Uvs[0], mesh.Uvs[1], mesh.Uvs[2]);
		foreach ( var parts in mesh.Submeshes ) Submeshes.Add( new Submesh( parts.Select( x => new MeshPart( x.Material, x.Triangles ) ).ToList() ) );
		_at = _layout.Mesh + mesh.Size;
	}

	void ReadMaterials()
	{
		int names = Bytes.Align( _at, 16 ), namesSize = I( names );
		int counts = Bytes.Align( names + 4 + namesSize, 16 ), count = Count( I( counts + 4 ), 1024 );
		int zeros = Bytes.Align( counts + 8 + count * 4, 16 );
		_at = Bytes.Align( zeros + count * _layout.Pointer, 16 );
		for ( int k = 0; k < count; k++ )
		{
			int size = I( _at ), textures = Bytes.U16( _c, _at + 0x10 ), constants = Bytes.U8( _c, _at + 0x12 );
			if ( size <= 0 ) throw new InvalidDataException( $"material {k} is {size} bytes" );
			var material = new GameMaterial { Shader = Bytes.U32( _c, _at + 0x04 ), Flags = Bytes.U32( _c, _at + 0x0C ) };
			for ( int t = 0; t < textures; t++ )
			{
				int e = _at + _layout.Textures + t * 12;
				var name = Bytes.Name( _c, names + 4 + I( e ) );
				if ( name.EndsWith( ".tga", StringComparison.OrdinalIgnoreCase ) ) name = name.Substring( 0, name.Length - 4 );
				if ( !name.Equals( "missing", StringComparison.OrdinalIgnoreCase ) ) material.Textures.TryAdd( Bytes.U32( _c, e + 4 ), name );
			}
			int hashes = _at + _layout.Textures + textures * 12, values = _at + Bytes.Align( _layout.Textures + textures * 12 + constants * 4, 16 );
			for ( int n = 0; n < constants; n++ )
				material.Constants[Bytes.U32( _c, hashes + n * 4 )] = V( values + n * 16 );
			Materials.Add( material );
			_at += size;
		}
	}

	void ReadObjects()
	{
		// Loose objects: one submesh and one shape each, round the object's centre, which is what a zone places. Its box and,
		// for that only, its centre (+24) and turn (+36) among the file's other objects
		var general = new List<List<PlacedSubmesh>>();
		int records = Bytes.Align( _at, 64 ), generalCount = Count( I( _layout.General ), 10_000 );
		for ( int k = 0; k < generalCount; k++ )
		{
			int r = records + k * _layout.GeneralSize + _layout.GeneralBox, submesh = Bytes.I16( _c, r + 78 );
			bool drawn = submesh >= 0 && submesh < Submeshes.Count;
			var whole = new PlacedSubmesh( submesh, Vec3.Zero, Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ );
			general.Add( drawn ? new() { whole } : new() );
			Vec3 Own( Vec3 p ) => new( Vec3.Dot( p - V( r + 24 ), V( r + 36 ) ), Vec3.Dot( p - V( r + 24 ), V( r + 48 ) ), Vec3.Dot( p - V( r + 24 ), V( r + 60 ) ) );
			Vec3 a = Own( V( r ) ), b = Own( V( r + 12 ) );
			Loose.Add( new Breakable( new() { new Group( whole, 0, 1 ) }, new() { new Piece( Vec3.Min( a, b ), Vec3.Max( a, b ), Vec3.Zero, 0, Unbreakable, drawn ? submesh : -1, Bytes.U16( _c, r + 72 ), 0 ) }, new() ) );
		}

		var breakable = ReadBreakable();

		int collision = I( 0x1C ), points = Bytes.Align( collision + I( 0x20 ), 64 ), pointCount = Count( I( _layout.ScriptPoints ), 10_000 );
		for ( int k = 0; k < pointCount; k++ )
		{
			int s = points + k * ScriptPointSize;
			Points.Add( new ScriptPoint( Bytes.Name( _c, s + 48, 32 ), Bytes.Name( _c, s + 80, 32 ), V( s + 36 ), V( s ), V( s + 12 ), V( s + 24 ) ) );
		}
		int ids = Bytes.Align( points + pointCount * ScriptPointSize, 64 );
		int idCount = Count( I( _layout.Ids ), 10_000 );
		for ( int k = 0; k < idCount; k++ )
		{
			int id = ids + k * _layout.IdSize, number = I( id + 28 );
			bool breaks = I( id + 32 ) != 0;
			if ( number < 0 )
			{
				// The file as a whole, as rocks are: all its submeshes (a cap's second one is the rest of it, to the ground's hole); Armageddon's
				// first only, its second being the same for far away
				if ( Submeshes.Count > 0 ) Objects.Add( new ChunkObject( Bytes.U32( _c, id ), Bytes.Name( _c, id + 4, 24 ), false, number, Submeshes.Take( IsArmageddon ? 1 : Submeshes.Count ).Select( ( _, i ) => new PlacedSubmesh( i, Vec3.Zero, Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ ) ).ToList() ) );
				continue;
			}
			var from = breaks ? breakable : general;
			if ( number >= from.Count ) throw new InvalidDataException( $"object id {k} names object {number} of {from.Count}" );
			Objects.Add( new ChunkObject( Bytes.U32( _c, id ), Bytes.Name( _c, id + 4, 24 ), breaks, number, from[number] ) );
		}
	}

	/// <summary>Each breakable object's groups: the submesh drawn while a group is whole, and where.</summary>
	List<List<PlacedSubmesh>> ReadBreakable()
	{
		var list = new List<List<PlacedSubmesh>>();
		int p = Bytes.Align( I( 0x28 ), 128 ), count = Count( I( p ), 10_000 );
		p += 4 + count * _layout.Pointer;
		for ( int d = 0; d < count; d++ )
		{
			p = Bytes.Align( p, 16 );
			int pieces = Count( I( p + 12 ), 100_000 ), links = Count( I( p + 20 ), 1_000_000 ), groups = Count( I( p + 28 ), 100_000 );
			p = Bytes.Align( p + 44, 128 );
			var breakable = new Breakable( new(), new(), new() );
			int numbers = 0, data = p + pieces * PieceSize;
			for ( int k = 0; k < pieces; k++ )
			{
				int r = p + k * PieceSize, e = data + k * PieceDataSize, submesh = Bytes.U16( _c, e + 6 );
				numbers += Bytes.U8( _c, r + 62 );
				breakable.Pieces.Add( new Piece( V( r ), V( r + 12 ), V( r + 24 ), F( r + 48 ), Bytes.U8( _c, r + 63 ), submesh < Submeshes.Count ? submesh : -1, Bytes.U16( _c, e + 4 ), Bytes.U32( _c, e + 8 ) ) );
			}
			p = Bytes.Align( p + pieces * (PieceSize + PieceDataSize) + numbers * 2, 4 );
			for ( int k = 0; k < links; k++ )
			{
				int r = p + k * LinkSize, a = Bytes.U16( _c, r + 8 ), b = Bytes.U16( _c, r + 10 );
				if ( a < pieces && b < pieces && a != b ) breakable.Links.Add( new Link( a, b, F( r + 4 ) ) );
			}
			p = Bytes.Align( p + links * LinkSize, 4 );

			var placed = new List<PlacedSubmesh>();
			for ( int k = 0; k < groups; k++, p += GroupSize )
			{
				int submesh = Bytes.U16( _c, p + 52 );
				if ( submesh >= Submeshes.Count ) throw new InvalidDataException( $"breakable object {d}, group {k}: submesh {submesh} of {Submeshes.Count}" );
				var whole = new PlacedSubmesh( submesh, V( p + 4 ), V( p + 16 ), V( p + 28 ), V( p + 40 ) );
				int first = Bytes.U16( _c, p + 54 ), many = Bytes.U8( _c, p + 56 );
				if ( first + many > pieces ) throw new InvalidDataException( $"breakable object {d}, group {k}: pieces {first} + {many} of {pieces}" );
				placed.Add( whole );
				breakable.Groups.Add( new Group( whole, first, many ) );
			}
			list.Add( placed );
			Breakables.Add( breakable );

			p = Bytes.Align( BoxTreeEnd( Bytes.Align( p, 4 ) ), 4 );
			p = Bytes.Align( p + 20 + I( p + 12 ), 16 );  // run-time data
			p = Bytes.Align( p + I( p ), 16 );            // a buffer that starts with its size
		}
		if ( Bytes.Align( p, 64 ) != I( 0x1C ) ) throw new InvalidDataException( "the destruction data doesn't end where the collision starts" );
		return list;
	}

	/// <summary>Where a tree of boxes ends: 20-byte nodes, depth first. A node of 0 has two children next, one above 0 that many numbers, one below 0 nothing.</summary>
	int BoxTreeEnd( int root )
	{
		int end = root + 20;
		var left = new Stack<int>();
		left.Push( root );
		while ( left.Count > 0 )
		{
			int node = left.Pop(), kind = I( node );
			if ( kind < 0 ) continue;
			if ( kind == 0 )
			{
				left.Push( end + 20 );  // the second child, after the first one's own
				left.Push( end );
				end += 40;
			}
			else end += kind * 4;
		}
		return end;
	}

	static int Count( int value, int most ) => value >= 0 && value <= most ? value : throw new InvalidDataException( $"a count of {value}" );
}

/// <param name="Triangles">Vertex numbers, three a triangle.</param>
public sealed record MeshPart( int Material, List<int> Triangles );
public sealed record Submesh( List<MeshPart> Parts );

/// <summary>A submesh turned and moved: a point p goes to Position + p.x × Right + p.y × Up + p.z × Forward.</summary>
public readonly record struct PlacedSubmesh( int Submesh, Vec3 Position, Vec3 Right, Vec3 Up, Vec3 Forward )
{
	public Vec3 Turn( Vec3 p ) => p.X * Right + p.Y * Up + p.Z * Forward;
}

/// <summary>A named place on an object, from the object's own origin.</summary>
/// <param name="Piece">The name of the piece it goes with.</param>
public readonly record struct ScriptPoint( string Name, string Piece, Vec3 Position, Vec3 Right, Vec3 Up, Vec3 Forward );

/// <param name="Number">For a breakable object, its place in <see cref="ChunkFile.Breakables"/>.</param>
public sealed record ChunkObject( uint Uid, string Name, bool Breakable, int Number, List<PlacedSubmesh> Whole );

/// <summary>
/// A breakable object, or a loose one as one piece without a mass. A piece's mesh is placed as the group it is in; its collision is turned as its group, but placed at the piece's
/// own position.
/// </summary>
public sealed record Breakable( List<Group> Groups, List<Piece> Pieces, List<Link> Links );

/// <param name="Whole">What is drawn while the group is whole, and where the group is.</param>
/// <param name="First">Its first piece; it has Count pieces from there.</param>
public sealed record Group( PlacedSubmesh Whole, int First, int Count );

/// <param name="Mass">As the file has it: cubic metres, which Guerrilla makes kilograms with the material's density.</param>
/// <param name="Submesh">What it is drawn with, or -1.</param>
/// <param name="Shape">Its collision: a number in the file's list of shapes.</param>
/// <param name="Material">Its physical material's name hash.</param>
/// <param name="Flags">0x20: can't be broken; 0x04 and 0x40: never holds on to the ground.</param>
public readonly record struct Piece( Vec3 BoxMin, Vec3 BoxMax, Vec3 Position, float Mass, int Flags, int Submesh, int Shape, uint Material );

/// <param name="Area">In square metres: a link's strength is this times its weaker material's.</param>
public readonly record struct Link( int A, int B, float Area );
