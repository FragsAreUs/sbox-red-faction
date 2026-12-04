using GeoMod.Formats;
using GeoMod.Guerrilla;

namespace GeoMod.Armageddon;

/// <summary>
/// Armageddon's models, as Guerrilla's are served: every mesh file as it is (mount://rfa/meshes/..., those that bend at rest), its destructible
/// objects (mount://rfa/buildings/...), stitch pieces (mount://rfa/rocks/...), foliage meshes (mount://rfa/foliage/...) and vehicles
/// (mount://rfa/vehicles/...). Their materials are as its characters' are.
/// </summary>
public partial class ArmageddonMount
{
	readonly List<string> _meshes = new();
	readonly List<string> _buildings = new();
	readonly List<string> _rocks = new();
	readonly List<string> _foliage = new();
	readonly List<string> _vehicles = new();

	void ClearModels()
	{
		foreach ( var list in new[] { _meshes, _buildings, _rocks, _foliage, _vehicles } ) list.Clear();
	}

	void FoundModel( string name )
	{
		if ( name.EndsWith( ".csmesh_pc" ) ) _meshes.Add( name );
		else if ( name.EndsWith( ".cchk_pc" ) ) _buildings.Add( name );
		else if ( name.EndsWith( ".cstch_pc" ) ) _rocks.Add( name );
		else if ( name.EndsWith( ".cfmesh_pc" ) ) _foliage.Add( name );
		else if ( name.EndsWith( ".ccar_pc" ) ) _vehicles.Add( name );
	}

	/// <returns>How many of each kind there are.</returns>
	(int Meshes, int Buildings, int Rocks, int Foliage, int Vehicles) AddModels( MountContext context )
	{
		foreach ( var file in _meshes )
			context.Add( ResourceType.Model, $"meshes/{BaseName( file )}", new MeshLoader( BaseName( file ), null, null, true ) );
		foreach ( var file in _characters )
			context.Add( ResourceType.Model, $"meshes/{BaseName( file )}", new MeshLoader( BaseName( file ), null, null, false ) );
		foreach ( var file in _buildings )
			context.Add( ResourceType.Model, $"buildings/{BaseName( file )}", new ArmageddonChunkLoader( file ) );
		foreach ( var file in _rocks )
			context.Add( ResourceType.Model, $"rocks/{BaseName( file )}", new ArmageddonChunkLoader( file ) );
		foreach ( var file in _foliage )
			context.Add( ResourceType.Model, $"foliage/{BaseName( file )}", new ArmageddonFoliageLoader( file ) );
		foreach ( var file in _vehicles )
			context.Add( ResourceType.Model, $"vehicles/{BaseName( file )}", new ArmageddonVehicleLoader( file ) );
		return (_meshes.Count + _characters.Count, _buildings.Count, _rocks.Count, _foliage.Count, _vehicles.Count);
	}

	/// <summary>A destructible object's or stitch piece's file with its buffers.</summary>
	public ChunkFile ReadChunk( string file ) =>
		new( ReadFile( file ), ReadFile( file.Replace( ".cchk_pc", ".gchk_pc" ).Replace( ".cstch_pc", ".gstch_pc" ) ) ?? throw new InvalidDataException( $"{file} has no buffers" ) );

	/// <summary>A model of meshes as rfg_surface.shader draws them, one for each of the materials of a file. On the main thread only: materials can't
	/// be made on another (the editor makes its thumbnails on others), so a loader reads and makes its meshes where it is, then goes there.</summary>
	/// <param name="solid">Whether its triangles are its collision too.</param>
	public Model BuildModel( string path, string file, IEnumerable<(GameMaterial Material, List<SurfaceVertex> Vertices, List<int> Indices)> meshes, bool solid = false )
	{
		var builder = Model.Builder.WithName( path );
		foreach ( var (material, vertices, indices) in meshes )
		{
			if ( indices.Count == 0 ) continue;
			var mesh = new Mesh( CharacterMaterial( file, material ) );
			mesh.CreateVertexBuffer<SurfaceVertex>( vertices.Count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
			builder.AddMesh( mesh );
			if ( solid ) builder.AddCollisionMesh( vertices.Select( x => x.Position ).ToList(), indices );
		}
		return builder.Create();
	}
}

/// <summary>
/// One of Armageddon's destructible objects (.cchk_pc) or stitch pieces (.cstch_pc, whose triangles are their collision too) as a model: its first
/// object, whole. Below it, as below Guerrilla's buildings: its groups (group_n.vmdl, at the object's origin) and pieces (piece_n.vmdl, centred on the
/// piece), and for the object of a uid object_uid.vmdl, group_uid_n.vmdl and piece_uid_n.vmdl.
/// </summary>
public class ArmageddonChunkLoader : ResourceLoader<ArmageddonMount>
{
	readonly string _file;
	readonly uint _uid;
	readonly PartKind _kind;
	readonly int _number;

	public ArmageddonChunkLoader( string file, uint uid = 0, PartKind kind = PartKind.Object, int number = 0 )
	{
		_file = file;
		_uid = uid;
		_kind = kind;
		_number = number;
	}

	protected override object Load() => Meshes() is { } meshes ? Host.BuildModel( Path, _file, meshes, Solid ) : null;

	protected override async Task<object> LoadAsync()
	{
		var meshes = Meshes();
		if ( meshes is null ) return null;
		await GameTask.MainThread();
		return Host.BuildModel( Path, _file, meshes, Solid );
	}

	/// <summary>A stitch piece's triangles are its collision.</summary>
	bool Solid => _kind == PartKind.Object && _file.EndsWith( ".cstch_pc" );

	/// <summary>Its meshes, one for each material; null if there is no such object, group or piece.</summary>
	List<(GameMaterial, List<SurfaceVertex>, List<int>)> Meshes()
	{
		var chunk = Host.ReadChunk( _file );
		if ( chunk.ObjectOf( _uid ) is not { } whole ) return null;
		if ( _kind == PartKind.Object ) return Meshes( chunk, whole.Whole, Vector3.Zero );
		if ( chunk.PartsOf( whole ) is not { } breakable ) return null;
		if ( _kind == PartKind.Group )
			return _number >= 0 && _number < breakable.Groups.Count ? Meshes( chunk, new[] { breakable.Groups[_number].Whole }, Vector3.Zero ) : null;
		return _number >= 0 && _number < breakable.Pieces.Count && PartLoader.PieceOf( breakable, _number ) is { } piece ? Meshes( chunk, new[] { piece.Placed }, piece.Centre ) : null;
	}

	static List<(GameMaterial, List<SurfaceVertex>, List<int>)> Meshes( ChunkFile chunk, IEnumerable<PlacedSubmesh> submeshes, Vector3 centre ) =>
		BuildingLoader.Meshes( chunk, submeshes, centre ).Select( x => (chunk.MaterialOf( x.Material ), x.Vertices, x.Indices) ).ToList();

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		if ( _kind != PartKind.Object || _uid != 0 ) return null;
		int dot = name.LastIndexOf( '.' );
		var parts = (dot < 0 ? name : name.Substring( 0, dot )).Split( '_' );
		uint uid = 0;
		if ( parts[0] == "object" && parts.Length == 2 && uint.TryParse( parts[1], out uid ) ) return new ArmageddonChunkLoader( _file, uid );
		if ( parts[0] is not ("piece" or "group") || parts.Length is not (2 or 3) ) return null;
		if ( parts.Length == 3 && !uint.TryParse( parts[1], out uid ) ) return null;
		return int.TryParse( parts[^1], out int number ) ? new ArmageddonChunkLoader( _file, uid, parts[0] == "piece" ? PartKind.Piece : PartKind.Group, number ) : null;
	}
}

/// <summary>One of Armageddon's foliage meshes (.cfmesh_pc: rubble and litter its ground is strewn with), all its parts.</summary>
public class ArmageddonFoliageLoader : ResourceLoader<ArmageddonMount>
{
	readonly string _file;

	public ArmageddonFoliageLoader( string file ) => _file = file;

	protected override object Load() => Host.BuildModel( Path, _file, Meshes() );

	protected override async Task<object> LoadAsync()
	{
		var meshes = Meshes();
		await GameTask.MainThread();
		return Host.BuildModel( Path, _file, meshes );
	}

	/// <summary>Its meshes, one for each of its parts.</summary>
	List<(GameMaterial, List<SurfaceVertex>, List<int>)> Meshes()
	{
		var file = new FoliageMesh( Host.ReadFile( _file ) );
		var meshes = new List<(GameMaterial, List<SurfaceVertex>, List<int>)>();
		foreach ( var part in file.Parts )
		{
			var vertices = new List<SurfaceVertex>();
			var indices = new List<int>();
			var numbers = new Dictionary<int, int>();
			foreach ( int v in part.Triangles )
			{
				if ( !numbers.TryGetValue( v, out int to ) )
				{
					numbers[v] = to = vertices.Count;
					var normal = Units.Direction( file.Normals[v] );
					var along = Vector3.Cross( normal, MathF.Abs( normal.z ) > 0.9f ? Vector3.Forward : Vector3.Up ).Normal;
					vertices.Add( new SurfaceVertex
					{
						Position = Units.Point( file.Positions[v] ),
						Normal = normal,
						Tangent = new Vector4( along.x, along.y, along.z, 1 ),
						Uv0 = new Vector2( file.Uvs[v].X, file.Uvs[v].Y ),
					} );
				}
				indices.Add( to );
			}
			meshes.Add( (part.Material < file.Materials.Count ? file.Materials[part.Material] : new GameMaterial(), vertices, indices) );
		}
		return meshes;
	}
}

/// <summary>
/// One of Armageddon's vehicles (.ccar_pc) as a model that doesn't move: its chassis, and each of its parts where the part table puts it at rest. Not
/// drawn: suspension pistons (their place at rest is far out to the side: the game sets them from the suspension), what is there for collision only,
/// and a tank's one link of its tracks.
/// </summary>
public class ArmageddonVehicleLoader : ResourceLoader<ArmageddonMount>
{
	readonly string _file;

	public ArmageddonVehicleLoader( string file ) => _file = file;

	protected override object Load() => Host.BuildModel( Path, _file, Meshes() );

	protected override async Task<object> LoadAsync()
	{
		var meshes = Meshes();
		await GameTask.MainThread();
		return Host.BuildModel( Path, _file, meshes );
	}

	/// <summary>Its meshes, one for each material.</summary>
	List<(GameMaterial, List<SurfaceVertex>, List<int>)> Meshes()
	{
		var file = new VehicleFile( Host.ReadFile( _file ), Host.ReadFile( _file.Replace( ".ccar_pc", ".gcar_pc" ) ) ?? throw new InvalidDataException( $"{_file} has no buffers" ) );
		var meshes = new Dictionary<int, (List<SurfaceVertex> Vertices, List<int> Indices)>();
		if ( file.Chassis >= 0 ) Add( file, file.Chassis, PartPlace.None, meshes );
		for ( int k = 0; k < file.Parts.Count; k++ )
			if ( IsDrawn( file.Parts[k] ) ) Add( file, file.Parts[k].Submesh, file.Places[k], meshes );
		return meshes.Select( x => (x.Key < file.Materials.Count ? file.Materials[x.Key] : new GameMaterial(), x.Value.Vertices, x.Value.Indices) ).ToList();
	}

	static bool IsDrawn( VehiclePart part ) => part.Submesh >= 0 && part.Type is not (VehiclePartType.Piston or VehiclePartType.WheelCollision or VehiclePartType.WheelBumpers
		or VehiclePartType.ChassisCollision or VehiclePartType.TreadSegment or VehiclePartType.TrackSpline);

	static void Add( VehicleFile file, int submesh, PartPlace place, Dictionary<int, (List<SurfaceVertex> Vertices, List<int> Indices)> meshes )
	{
		foreach ( var part in file.Submeshes[submesh] )
		{
			if ( !meshes.TryGetValue( part.Material, out var mesh ) ) meshes[part.Material] = mesh = (new(), new());
			var numbers = new Dictionary<int, int>();
			foreach ( int from in part.Triangles )
			{
				if ( !numbers.TryGetValue( from, out int to ) )
				{
					numbers[from] = to = mesh.Vertices.Count;
					var normal = Units.Direction( place.Direction( file.Normals[from] ) );
					var along = Units.Direction( place.Direction( file.Tangents[from] ) );
					if ( along.LengthSquared < 0.01f ) along = Vector3.Cross( normal, MathF.Abs( normal.z ) > 0.9f ? Vector3.Forward : Vector3.Up ).Normal;
					Vector2 Uv( int set ) => new( file.Uvs[set][from].X, file.Uvs[set][from].Y );
					mesh.Vertices.Add( new SurfaceVertex
					{
						Position = Units.Point( place.Point( file.Positions[from] ) ),
						Normal = normal,
						// Its axes are left-handed, s&box's right-handed: the other side is V's
						Tangent = new Vector4( along.x, along.y, along.z, -file.TangentSigns[from] ),
						Uv0 = Uv( 0 ),
						Uv1 = Uv( 1 ),
						Uv2 = Uv( 2 ),
					} );
				}
				mesh.Indices.Add( to );
			}
		}
	}
}
