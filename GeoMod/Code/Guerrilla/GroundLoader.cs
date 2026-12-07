using System.Collections.Concurrent;
using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;
using Vec4 = System.Numerics.Vector4;

namespace GeoMod.Guerrilla;

/// <summary>A vertex as rfg_ground.shader reads it.</summary>
public struct GroundVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	/// <summary>Where in the zone, 0 to 1 along Guerrilla's x and z.</summary>
	[VertexLayout.TexCoord( 0 )] public Vector2 Place;
	/// <summary>A road's own texture's coordinates.</summary>
	[VertexLayout.TexCoord( 1 )] public Vector2 Road;
	/// <summary>The height in metres, and how much of the cliff or road shows.</summary>
	[VertexLayout.TexCoord( 4 )] public Vector2 HeightShown;
}

/// <summary>Makes the vertices of a zone's models, which stand at the zone's corner.</summary>
public sealed class GroundMesh
{
	readonly Vec3 _corner, _low;
	readonly float _size;
	readonly List<GroundVertex> _vertices = new();
	readonly List<int> _indices = new();

	public int Triangles => _indices.Count / 3;

	/// <param name="low">The zone's lowest x and z.</param>
	/// <param name="local">Whether positions are from there, not in the world.</param>
	/// <param name="size">How wide a zone is in metres: Guerrilla's 511 unless given (Armageddon's are 255).</param>
	public GroundMesh( Vec3 low, bool local = false, float size = ZoneGrid.Size )
	{
		_low = local ? Vec3.Zero : low;
		_size = size;
		_corner = new Vec3( size, 0, 0 );
	}

	/// <param name="place">Where on the zone's maps, 0 to 1, when not where the position is.</param>
	public void Add( List<int> triangles, Vec3[] positions, Vec3[] normals, Func<int, float> shown = null, Func<int, (Vec3 Tangent, Vector2 Uv)> road = null, Func<int, Vector2> place = null )
	{
		var numbers = new Dictionary<int, int>();
		foreach ( int from in triangles )
		{
			if ( !numbers.TryGetValue( from, out int to ) )
			{
				numbers[from] = to = _vertices.Count;
				var at = positions[from] - _low;
				var normal = Units.Direction( normals[from] );
				var (tangent, uv) = road is null ? (Vec3.UnitX, Vector2.Zero) : road( from );
				var along = Units.Direction( tangent );
				_vertices.Add( new GroundVertex
				{
					Position = Units.Point( at - _corner ),
					Normal = normal,
					Tangent = new Vector4( along.x, along.y, along.z, -1 ),
					Place = place?.Invoke( from ) ?? new Vector2( at.X, at.Z ) / _size,
					Road = uv,
					HeightShown = new Vector2( at.Y, shown is null ? 0 : shown( from ) ),
				} );
			}
			_indices.Add( to );
		}
	}

	public void AddTo( ModelBuilder builder, Material material, bool solid )
	{
		if ( _indices.Count == 0 ) return;
		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer<GroundVertex>( _vertices.Count, _vertices );
		mesh.CreateIndexBuffer( _indices.Count, _indices );
		mesh.Bounds = BBox.FromPoints( _vertices.Select( x => x.Position ) );
		builder.AddMesh( mesh );
		if ( solid ) builder.AddCollisionMesh( _vertices.Select( x => x.Position ).ToList(), _indices );
	}
}

/// <summary>A ninth of a zone's ground as Guerrilla draws it near by: the ground, its cliffs and its roads; below it, its grass and small rocks (undergrowth.vmdl).</summary>
public class GroundLoader : ResourceLoader<GuerrillaMount>, IMadeAhead
{
	readonly string _name;

	/// <param name="name">The sub-zone's: the zone's and its number.</param>
	public GroundLoader( string name ) => _name = name;

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		int at = _name.LastIndexOf( '_' );
		return name.Split( '.' )[0] == "undergrowth" && int.TryParse( _name.Substring( at + 1 ), out int number ) ? new UndergrowthLoader( _name.Substring( 0, at ), number ) : null;
	}

	/// <summary>Its meshes, read on any thread: the cliffs', the ground's and the roads', each with what it is drawn with.</summary>
	sealed record Meshes( string Zone, ZoneLook Look, List<(GroundMesh Mesh, TerrainMaterial Cliff)> Cliffs, GroundMesh Ground, List<(GroundMesh Mesh, TerrainMaterial Material)> Roads );

	static readonly ConcurrentDictionary<string, Meshes> s_ahead = new();

	/// <summary>Ours: reading them took 25-40 ms of the main thread a ninth of a zone.</summary>
	public void MakeAhead() => s_ahead[Path] = Read();

	protected override object Load()
	{
		var meshes = s_ahead.TryRemove( Path, out var ahead ) ? ahead : Read();
		if ( meshes is null ) return null;
		var builder = Model.Builder.WithName( Path );
		foreach ( var (mesh, cliff) in meshes.Cliffs ) mesh.AddTo( builder, Host.GroundMaterial( meshes.Zone, meshes.Look, cliff ), true );
		meshes.Ground.AddTo( builder, Host.GroundMaterial( meshes.Zone, meshes.Look, null ), true );
		foreach ( var (mesh, material) in meshes.Roads ) mesh.AddTo( builder, Host.RoadMaterial( meshes.Zone, material ), true );
		return builder.Create();
	}

	Meshes Read()
	{
		var zone = _name.Substring( 0, _name.LastIndexOf( '_' ) );
		if ( !ZoneGrid.Corner( zone, out float x, out float z ) ) return null;
		var file = new SubZoneFile( Host.ReadFile( _name + ".ctmesh_pc" ), Host.ReadFile( _name + ".gtmesh_pc" ) );
		var look = Host.LookOf( zone );
		var low = new Vec3( x, 0, z );

		var ground = new GroundMesh( low );
		var cliffs = new List<(GroundMesh, TerrainMaterial)>();
		ground.Add( file.SkirtTriangles, file.SkirtPositions, file.SkirtNormals );
		foreach ( var (kind, triangles) in file.Triangles )
		{
			var cliff = kind >= 0 && kind < look.Cliffs.Count ? look.Cliffs[kind] : null;
			var mesh = cliff is null ? ground : new GroundMesh( low );
			mesh.Add( triangles, file.Positions, file.Normals, v => file.Cliff[v] );
			if ( cliff is not null ) cliffs.Add( (mesh, cliff) );
		}

		var roads = new List<(GroundMesh, TerrainMaterial)>();
		foreach ( var road in file.Roads )
		{
			var mesh = new GroundMesh( low );
			mesh.Add( road.Triangles, road.Positions, road.Normals, v => road.Shown[v], v => (road.Tangents[v], new Vector2( road.Uvs[v].X, road.Uvs[v].Y )) );
			roads.Add( (mesh, road.Material) );
		}
		return new Meshes( zone, look, cliffs, ground, roads );
	}
}

/// <summary>A zone's ground as Guerrilla draws it far off, in one colour map; below it, its ninths (far_n.vmdl).</summary>
/// <summary>A loader whose meshes can be read on another thread ahead of its model being made on the main thread: a far ground's, a building part's.</summary>
public interface IMadeAhead
{
	/// <summary>Reads its meshes, on any thread, for its model to be made from later.</summary>
	void MakeAhead();
}

/// <summary>Far ground meshes read ahead, by the path of the model each is for. Taken once its model is made.</summary>
static class MeshesAhead
{
	static readonly ConcurrentDictionary<string, GroundMesh> _meshes = new();

	public static void Keep( string path, GroundMesh mesh ) => _meshes[path] = mesh;

	/// <summary>The mesh read ahead for a model, else it read now.</summary>
	public static GroundMesh Take( string path, Func<GroundMesh> read ) => _meshes.TryRemove( path, out var mesh ) ? mesh : read();
}

public class FarGroundLoader : ResourceLoader<GuerrillaMount>, IMadeAhead
{
	readonly string _zone;
	readonly int _number;

	public FarGroundLoader( string zone, int number = -1 )
	{
		_zone = zone;
		_number = number;
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		var parts = name.Split( '.' )[0].Split( '_' );
		return parts.Length == 2 && parts[0] == "far" && int.TryParse( parts[1], out int number ) && number is >= 0 and < 9 ? new FarGroundLoader( _zone, number ) : null;
	}

	public void MakeAhead() => MeshesAhead.Keep( Path, Mesh() );

	protected override object Load()
	{
		var mesh = MeshesAhead.Take( Path, Mesh );
		if ( mesh is null ) return null;
		var builder = Model.Builder.WithName( Path );
		mesh.AddTo( builder, Host.FarGroundMaterial( _zone ), false );
		return builder.Create();
	}

	GroundMesh Mesh()
	{
		if ( !ZoneGrid.Corner( _zone, out float x, out float z ) ) return null;
		var meshes = Host.FarMeshesOf( _zone );
		var mesh = new GroundMesh( new Vec3( x, 0, z ), true );
		for ( int n = 0; n < meshes.Count; n++ )
			if ( _number < 0 || n == _number ) mesh.Add( meshes[n].Triangles, meshes[n].Positions, meshes[n].Normals );
		return mesh.Triangles == 0 ? null : mesh;
	}
}
