using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>A vertex as rfg_undergrowth.shader reads it.</summary>
public struct UndergrowthVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord( 0 )] public Vector2 Uv;
	/// <summary>Where it starts fading out and is gone, in metres.</summary>
	[VertexLayout.TexCoord( 1 )] public Vector2 Fade;
	[VertexLayout.TexCoord( 4 )] public Vector3 Color;
}

/// <summary>The grass and small rocks of a ninth of a zone, each where Guerrilla stands it. Its origin is the zone's corner, as its ground's is.</summary>
public class UndergrowthLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _zone;
	readonly int _number;

	public UndergrowthLoader( string zone, int number )
	{
		_zone = zone;
		_number = number;
	}

	sealed class Growth
	{
		public readonly List<UndergrowthVertex> Vertices = new();
		public readonly List<int> Indices = new();
	}

	protected override object Load()
	{
		// Where nothing grows it is a model of nothing: s&box warns about a loader that gives none
		var builder = Model.Builder.WithName( Path );
		if ( Host.UndergrowthOf( _zone ) is not { } file ) return builder.Create();
		var pieces = new List<UndergrowthFile.Piece>();
		var ground = Host.HeightsOf( _zone );
		for ( int row = 0; row < UndergrowthFile.CellsAcross; row++ )
			for ( int column = 0; column < UndergrowthFile.CellsAcross; column++ )
				if ( Ninth( column ) + Ninth( row ) * 3 == _number ) file.Scatter( column, row, ground.At, pieces );

		var all = new Dictionary<(string Mesh, int Material), Growth>();
		foreach ( var piece in pieces )
		{
			if ( Host.FoliageOf( piece.Model.Mesh ) is not { } mesh ) continue;
			foreach ( var part in mesh.Parts )
			{
				if ( !all.TryGetValue( (piece.Model.Mesh, part.Material), out var growth ) ) all[(piece.Model.Mesh, part.Material)] = growth = new();
				Add( growth, piece, mesh, part );
			}
		}

		foreach ( var (key, growth) in all )
		{
			var mesh = new Mesh( Host.FoliageMaterial( key.Mesh, key.Material ) );
			mesh.CreateVertexBuffer<UndergrowthVertex>( growth.Vertices.Count, growth.Vertices );
			mesh.CreateIndexBuffer( growth.Indices.Count, growth.Indices );
			mesh.Bounds = BBox.FromPoints( growth.Vertices.Select( x => x.Position ) );
			builder.AddMesh( mesh );
		}
		return builder.Create();
	}

	/// <summary>Which third of the zone most of a cell is in.</summary>
	static int Ninth( int cell ) => Math.Clamp( (int)((cell + 0.5f) * UndergrowthFile.CellSize * 3 / ZoneGrid.Size), 0, 2 );

	static void Add( Growth to, UndergrowthFile.Piece piece, FoliageMesh mesh, FoliageMesh.Part part )
	{
		var corner = new Vec3( ZoneGrid.Size, 0, 0 );
		var numbers = new Dictionary<int, int>();
		Vec3 Turned( Vec3 v ) => piece.Right * v.X + piece.Up * v.Y + piece.Forward * v.Z;
		// The nearer of where the part and where the layer fades
		float end = MathF.Min( part.FadeTo, piece.Layer.FadeTo ), start = MathF.Min( MathF.Min( part.FadeFrom, piece.Layer.FadeFrom ), end );
		foreach ( int from in part.Triangles )
		{
			if ( !numbers.TryGetValue( from, out int number ) )
			{
				numbers[from] = number = to.Vertices.Count;
				to.Vertices.Add( new UndergrowthVertex
				{
					Position = Units.Point( piece.Position + Turned( mesh.Positions[from] ) - corner ),
					Normal = Units.Direction( Vec3.Normalize( Turned( mesh.Normals[from] ) ) ),
					Tangent = new Vector4( 1, 0, 0, 1 ),
					Uv = new Vector2( mesh.Uvs[from].X, mesh.Uvs[from].Y ),
					Fade = new Vector2( start, end ),
					Color = new Vector3( piece.Color.X, piece.Color.Y, piece.Color.Z ),
				} );
			}
			to.Indices.Add( number );
		}
	}
}

/// <summary>A mesh of Guerrilla's undergrowth by itself, in all its detail.</summary>
public class FoliageLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _mesh;

	public FoliageLoader( string mesh ) => _mesh = mesh;

	protected override object Load()
	{
		if ( Host.FoliageOf( _mesh ) is not { } file ) return null;
		var builder = Model.Builder.WithName( Path );
		foreach ( var part in file.Parts )
		{
			var vertices = new List<UndergrowthVertex>();
			for ( int v = 0; v < file.Positions.Length; v++ )
				vertices.Add( new UndergrowthVertex
				{
					Position = Units.Point( file.Positions[v] ),
					Normal = Units.Direction( file.Normals[v] ),
					Tangent = new Vector4( 1, 0, 0, 1 ),
					Uv = new Vector2( file.Uvs[v].X, file.Uvs[v].Y ),
					Fade = new Vector2( 1000, 2000 ),
					Color = new Vector3( 0.25f ),
				} );
			var mesh = new Mesh( Host.FoliageMaterial( _mesh, part.Material ) );
			mesh.CreateVertexBuffer<UndergrowthVertex>( vertices.Count, vertices );
			mesh.CreateIndexBuffer( part.Triangles.Count, part.Triangles );
			mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
			builder.AddMesh( mesh );
		}
		return builder.Create();
	}
}
