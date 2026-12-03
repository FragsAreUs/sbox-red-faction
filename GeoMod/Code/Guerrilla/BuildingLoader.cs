using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// A building or rock as a model: its first object, whole. Below it, its groups (group_n.vmdl, at the building's origin) and
/// its pieces (piece_n.vmdl, centred on the piece); and for the object of a uid, object_uid.vmdl, group_uid_n.vmdl,
/// piece_uid_n.vmdl and object_uid.pieces. Its named places are points.txt.
/// </summary>
public class BuildingLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _file;

	public BuildingLoader( string file ) => _file = file;

	protected override object Load()
	{
		var chunk = Host.ReadChunk( _file );
		var building = chunk.ObjectOf( 0 );
		if ( building is null ) return null;
		return Build( Host, Path, chunk, building.Whole, Vector3.Zero, _file.EndsWith( ".cstch_pc" ), PartLoader.HullsOf( Host, _file, chunk, building ) );
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		if ( name == "textures.txt" )
		{
			type = ResourceType.Text;
			return new TexturesLoader( _file );
		}
		if ( name == "points.txt" )
		{
			type = ResourceType.Text;
			return new PointsLoader( _file );
		}
		int dot = name.LastIndexOf( '.' );
		var parts = (dot < 0 ? name : name.Substring( 0, dot )).Split( '_' );
		uint uid = 0;
		if ( parts[0] == "object" && parts.Length == 2 && uint.TryParse( parts[1], out uid ) )
		{
			if ( !name.EndsWith( ".pieces" ) ) return new PartLoader( _file, uid, PartKind.Object, 0 );
			type = ResourceType.Binary;
			return new PiecesLoader( _file, uid );
		}
		if ( parts[0] is not ("piece" or "group") || parts.Length is not (2 or 3) ) return null;
		if ( parts.Length == 3 && !uint.TryParse( parts[1], out uid ) ) return null;
		return int.TryParse( parts[^1], out int number ) ? new PartLoader( _file, uid, parts[0] == "piece" ? PartKind.Piece : PartKind.Group, number ) : null;
	}

	/// <summary>A model of some of a building's submeshes, one mesh for each material.</summary>
	/// <param name="centre">What the model's origin is, in s&amp;box's units.</param>
	/// <param name="solid">Whether its triangles are its collision too, as the rocks' are.</param>
	/// <param name="hulls">Or its collision's hulls.</param>
	public static Model Build( GuerrillaMount mount, string path, ChunkFile chunk, IEnumerable<PlacedSubmesh> submeshes, Vector3 centre, bool solid = false, List<List<Vector3>> hulls = null )
	{
		var meshes = new Dictionary<int, (List<SurfaceVertex> Vertices, List<int> Indices)>();
		foreach ( var placed in submeshes )
		{
			foreach ( var part in chunk.Submeshes[placed.Submesh].Parts )
			{
				if ( !meshes.TryGetValue( part.Material, out var mesh ) )
					meshes[part.Material] = mesh = (new(), new());
				Add( chunk, placed, part, centre, mesh.Vertices, mesh.Indices );
			}
		}

		var builder = Model.Builder.WithName( path );
		foreach ( var (material, (vertices, indices)) in meshes )
		{
			if ( indices.Count == 0 ) continue;
			var mesh = new Mesh( mount.MaterialFor( chunk, material ) );
			mesh.CreateVertexBuffer<SurfaceVertex>( vertices.Count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
			builder.AddMesh( mesh );
			if ( solid ) builder.AddCollisionMesh( vertices.Select( x => x.Position ).ToList(), indices );
		}
		if ( hulls is not null )
			foreach ( var hull in hulls ) builder.AddCollisionHull( hull );
		return builder.Create();
	}

	static void Add( ChunkFile chunk, PlacedSubmesh placed, MeshPart part, Vector3 centre, List<SurfaceVertex> vertices, List<int> indices )
	{
		var numbers = new Dictionary<int, int>();
		foreach ( int from in part.Triangles )
		{
			if ( !numbers.TryGetValue( from, out int to ) )
			{
				numbers[from] = to = vertices.Count;
				var normal = Units.Direction( placed.Turn( chunk.Normals[from] ) );
				var along = Units.Direction( placed.Turn( chunk.Tangents[from] ) );
				if ( along.LengthSquared < 0.01f ) along = Vector3.Cross( normal, MathF.Abs( normal.z ) > 0.9f ? Vector3.Forward : Vector3.Up ).Normal;
				vertices.Add( new SurfaceVertex
				{
					Position = Units.Point( placed.Turn( chunk.Positions[from] ) + placed.Position ) - centre,
					Normal = normal,
					// Guerrilla's axes are left-handed, s&box's right-handed: the other side is V's
					Tangent = new Vector4( along.x, along.y, along.z, -chunk.TangentSigns[from] ),
					Uv0 = new Vector2( chunk.Uvs[from].X, chunk.Uvs[from].Y ),
					Uv1 = new Vector2( chunk.Uvs2[from].X, chunk.Uvs2[from].Y ),
					Uv2 = new Vector2( chunk.Uvs3[from].X, chunk.Uvs3[from].Y ),
				} );
			}
			indices.Add( to );
		}
	}
}

/// <summary>Reads a building's textures on the thread it is loaded on, for its model to be made without waiting for them. Gives nothing but its name.</summary>
public class TexturesLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _file;

	public TexturesLoader( string file ) => _file = file;

	protected override object Load()
	{
		Host.ReadTexturesAhead( Host.ReadChunk( _file ) );
		return _file;
	}
}

/// <summary>A vertex as rfg_surface.shader reads it.</summary>
public struct SurfaceVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord( 0 )] public Vector2 Uv0;
	[VertexLayout.TexCoord( 1 )] public Vector2 Uv1;
	[VertexLayout.TexCoord( 4 )] public Vector2 Uv2;
}

public enum PartKind { Object, Group, Piece }

/// <summary>One object, group or piece of a building as a model.</summary>
public class PartLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _file;
	readonly uint _uid;
	readonly PartKind _kind;
	readonly int _number;

	public PartLoader( string file, uint uid, PartKind kind, int number )
	{
		_file = file;
		_uid = uid;
		_kind = kind;
		_number = number;
	}

	protected override object Load()
	{
		var chunk = Host.ReadChunk( _file );
		var building = chunk.ObjectOf( _uid );
		if ( building is null ) return null;
		if ( _kind == PartKind.Object ) return BuildingLoader.Build( Host, Path, chunk, building.Whole, Vector3.Zero, false, HullsOf( Host, _file, chunk, building ) );
		if ( chunk.PartsOf( building ) is not { } breakable ) return null;

		if ( _kind == PartKind.Group )
			return _number >= 0 && _number < breakable.Groups.Count ? BuildingLoader.Build( Host, Path, chunk, new[] { breakable.Groups[_number].Whole }, Vector3.Zero ) : null;

		var group = breakable.Groups.FirstOrDefault( x => _number >= x.First && _number < x.First + x.Count );
		if ( group is null || breakable.Pieces[_number].Submesh < 0 ) return null;
		var box = BBox.FromPoints( new[] { Units.Point( breakable.Pieces[_number].BoxMin ), Units.Point( breakable.Pieces[_number].BoxMax ) } );
		return BuildingLoader.Build( Host, Path, chunk, new[] { group.Whole with { Submesh = breakable.Pieces[_number].Submesh } }, box.Center );
	}

	/// <summary>A loose prop's collision, null for anything else: it can be a physics object as it is.</summary>
	public static List<List<Vector3>> HullsOf( GuerrillaMount mount, string file, ChunkFile chunk, ChunkObject prop )
	{
		if ( prop.Breakable || prop.Number < 0 ) return null;
		var shapes = CollisionShapes.Read( mount.ReadFile( file ) );
		int shape = chunk.Loose[prop.Number].Pieces[0].Shape;
		return shape < shapes.Count ? shapes[shape].Where( x => x.Length >= 4 ).Select( x => x.Select( Units.Point ).ToList() ).ToList() : null;
	}
}
