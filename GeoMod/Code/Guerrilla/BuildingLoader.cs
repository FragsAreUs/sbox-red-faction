using System.Collections.Concurrent;
using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// A building or rock as a model: its first object, whole. Below it, its groups (group_n.vmdl, at the building's origin) and
/// its pieces (piece_n.vmdl, centred on the piece); and for the object of a uid, object_uid.vmdl, group_uid_n.vmdl,
/// piece_uid_n.vmdl, object_uid.pieces and object_uid.meshes. Its named places are points.txt.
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
			if ( name.EndsWith( ".meshes" ) )
			{
				type = ResourceType.Binary;
				return new PieceMeshesLoader( _file, uid );
			}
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
	public static Model Build( GuerrillaMount mount, string path, ChunkFile chunk, IEnumerable<PlacedSubmesh> submeshes, Vector3 centre, bool solid = false, List<List<Vector3>> hulls = null ) =>
		Build( mount, path, chunk, Meshes( chunk, submeshes, centre ), solid, hulls );

	/// <summary>The same of meshes already read (<see cref="Meshes"/>): only this has to be on the main thread.</summary>
	public static Model Build( GuerrillaMount mount, string path, ChunkFile chunk, List<(int Material, List<SurfaceVertex> Vertices, List<int> Indices)> meshes, bool solid = false, List<List<Vector3>> hulls = null )
	{
		var builder = Model.Builder.WithName( path );
		foreach ( var (material, vertices, indices) in meshes )
		{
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

	/// <summary>Some of a building's submeshes as meshes, one for each material, in the order a model of them has them; none empty.</summary>
	public static List<(int Material, List<SurfaceVertex> Vertices, List<int> Indices)> Meshes( ChunkFile chunk, IEnumerable<PlacedSubmesh> submeshes, Vector3 centre )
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
		return meshes.Where( x => x.Value.Indices.Count > 0 ).Select( x => (x.Key, x.Value.Vertices, x.Value.Indices) ).ToList();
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

/// <summary>
/// One object, group or piece of a building as a model. What it is made of can be read on another thread first (<see cref="IMadeAhead"/>): reading
/// the building's file and its meshes took 25 to 55 ms of a frame when a building broke and its parts were loaded.
/// </summary>
public class PartLoader : ResourceLoader<GuerrillaMount>, IMadeAhead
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

	public void MakeAhead()
	{
		if ( Read() is { } read ) PartsAhead.Keep( Path, read );
	}

	protected override object Load() => PartsAhead.Take( Path, Read ) is { } read ? BuildingLoader.Build( Host, Path, read.Chunk, read.Meshes, false, read.Hulls ) : null;

	/// <summary>Its meshes and a loose prop's hulls, on any thread; null if it has none.</summary>
	PartMeshes Read()
	{
		var chunk = Host.ReadChunk( _file );
		var building = chunk.ObjectOf( _uid );
		if ( building is null ) return null;
		if ( _kind == PartKind.Object ) return new( chunk, BuildingLoader.Meshes( chunk, building.Whole, Vector3.Zero ), HullsOf( Host, _file, chunk, building ) );
		if ( chunk.PartsOf( building ) is not { } breakable ) return null;

		if ( _kind == PartKind.Group )
			return _number >= 0 && _number < breakable.Groups.Count ? new( chunk, BuildingLoader.Meshes( chunk, new[] { breakable.Groups[_number].Whole }, Vector3.Zero ), null ) : null;

		return PieceOf( breakable, _number ) is { } piece ? new( chunk, BuildingLoader.Meshes( chunk, new[] { piece.Placed }, piece.Centre ), null ) : null;
	}

	/// <summary>Where a piece's submesh is, and its centre, the origin of its model. Null if it isn't drawn.</summary>
	public static (PlacedSubmesh Placed, Vector3 Centre)? PieceOf( Breakable breakable, int number )
	{
		var group = breakable.Groups.FirstOrDefault( x => number >= x.First && number < x.First + x.Count );
		if ( group is null || breakable.Pieces[number].Submesh < 0 ) return null;
		var box = BBox.FromPoints( new[] { Units.Point( breakable.Pieces[number].BoxMin ), Units.Point( breakable.Pieces[number].BoxMax ) } );
		return (group.Whole with { Submesh = breakable.Pieces[number].Submesh }, box.Center);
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

/// <summary>What a part's model is made of, read ahead of it.</summary>
sealed record PartMeshes( ChunkFile Chunk, List<(int Material, List<SurfaceVertex> Vertices, List<int> Indices)> Meshes, List<List<Vector3>> Hulls );

/// <summary>Parts read ahead, by the path of the model each is for: taken once its model is made. Only the last ones are kept, should a model not be made.</summary>
static class PartsAhead
{
	const int Most = 400;
	static readonly ConcurrentDictionary<string, PartMeshes> s_parts = new();
	static readonly ConcurrentQueue<string> s_kept = new();

	public static void Keep( string path, PartMeshes part )
	{
		s_parts[path] = part;
		s_kept.Enqueue( path );
		while ( s_kept.Count > Most && s_kept.TryDequeue( out var oldest ) ) s_parts.TryRemove( oldest, out _ );
	}

	/// <summary>The part read ahead for a model, else it read now.</summary>
	public static PartMeshes Take( string path, Func<PartMeshes> read ) => s_parts.TryRemove( path, out var part ) ? part : read();
}

/// <summary>
/// A building's pieces' meshes, for game code to draw many of them as one: object_uid.meshes. Little-endian int32 and float32:
///   "RFGM", version 1, pieces; for each piece its meshes (0 if it isn't drawn); for each mesh its vertices and indices,
///   each vertex position (3), normal (3), tangent (4) and its three UVs (2 each), then the indices.
/// A piece's meshes are those of piece_uid_n.vmdl, in its order (its materials' order) and round the same centre.
/// </summary>
public class PieceMeshesLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _file;
	readonly uint _uid;

	public PieceMeshesLoader( string file, uint uid )
	{
		_file = file;
		_uid = uid;
	}

	protected override object Load()
	{
		var chunk = Host.ReadChunk( _file );
		var building = chunk.ObjectOf( _uid );
		if ( building is null || chunk.PartsOf( building ) is not { } breakable ) return null;
		var ints = new List<int> { 0x4D474652, 1, breakable.Pieces.Count };
		var floats = new List<float>();
		var blocks = new List<(int Ints, int Floats)>();
		for ( int n = 0; n < breakable.Pieces.Count; n++ )
		{
			var meshes = PartLoader.PieceOf( breakable, n ) is { } piece ? BuildingLoader.Meshes( chunk, new[] { piece.Placed }, piece.Centre ) : new();
			ints.Add( meshes.Count );
			foreach ( var (_, vertices, indices) in meshes )
			{
				ints.Add( vertices.Count );
				ints.Add( indices.Count );
				blocks.Add( (ints.Count, floats.Count) );
				foreach ( var v in vertices )
				{
					floats.Add( v.Position.x ); floats.Add( v.Position.y ); floats.Add( v.Position.z );
					floats.Add( v.Normal.x ); floats.Add( v.Normal.y ); floats.Add( v.Normal.z );
					floats.Add( v.Tangent.x ); floats.Add( v.Tangent.y ); floats.Add( v.Tangent.z ); floats.Add( v.Tangent.w );
					floats.Add( v.Uv0.x ); floats.Add( v.Uv0.y ); floats.Add( v.Uv1.x ); floats.Add( v.Uv1.y ); floats.Add( v.Uv2.x ); floats.Add( v.Uv2.y );
				}
				ints.AddRange( indices );
				blocks.Add( (ints.Count, floats.Count) );
			}
		}
		// The ints and floats in the order they come: a mesh's vertices sit between its counts and its indices
		var bytes = new byte[(ints.Count + floats.Count) * 4];
		var intArray = ints.ToArray();
		var floatArray = floats.ToArray();
		int at = 0, fromInt = 0, fromFloat = 0;
		void Ints( int to )
		{
			Buffer.BlockCopy( intArray, fromInt * 4, bytes, at, (to - fromInt) * 4 );
			at += (to - fromInt) * 4;
			fromInt = to;
		}
		void Floats( int to )
		{
			Buffer.BlockCopy( floatArray, fromFloat * 4, bytes, at, (to - fromFloat) * 4 );
			at += (to - fromFloat) * 4;
			fromFloat = to;
		}
		for ( int k = 0; k < blocks.Count; k += 2 )
		{
			Ints( blocks[k].Ints );
			Floats( blocks[k + 1].Floats );
		}
		Ints( ints.Count );
		return bytes;
	}
}
