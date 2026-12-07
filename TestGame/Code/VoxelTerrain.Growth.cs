using GeoMod;
using GeoMod.Guerrilla;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// The grass and small rocks of the zone that is voxels. The mount draws a ninth's at once, where the file stands it, so over a crater they would
/// float: while our ground is drawn the world's is hidden (WorldStreamer.GroundReplaced), and here they are drawn by our blocks instead, near the
/// camera as the world draws them, each piece as the mount places it (UndergrowthLoader) but those whose ground a cut took away: blown away.
/// </summary>
public sealed partial class VoxelTerrain
{
	/// <summary>How far a piece's ground may have sunk before it is gone with it, in inches.</summary>
	const float Blown = 0.15f * M;

	sealed class Growths
	{
		public string Zone;
		public UndergrowthFile File;
		public ZoneHeights Heights;
		/// <summary>The undergrowth file's cells in each block.</summary>
		public List<(int Column, int Row)>[] Cells;
		/// <summary>The blocks done, with what they draw: null for a block with nothing to draw, so it isn't made again each frame.</summary>
		public readonly Dictionary<int, SceneObject> Drawn = new();
		/// <summary>Blocks drawn that a cut reached since.</summary>
		public readonly HashSet<int> Stale = new();
	}

	Growths _growths;

	/// <summary>Draws the blocks' undergrowth near the camera, and none further off; those a cut reached again at once.</summary>
	void Grow( WorldStreamer world, GuerrillaMount mount )
	{
		var zone = _zone;
		if ( zone is null || !Scene.Camera.IsValid() || !Replaces( world, zone.Name ) )
		{
			FreeGrowth();
			return;
		}
		if ( _growths?.Zone != zone.Name )
		{
			FreeGrowth();
			_growths = NewGrowths( zone, mount );
		}
		var growths = _growths;
		if ( growths.File is null ) return;

		var watch = System.Diagnostics.Stopwatch.StartNew();
		var at = Scene.Camera.WorldPosition - zone.Data.Corner;
		float size = zone.Ground.BlockSize, near = world.GrowthWithin * M;
		for ( int n = 0; n < growths.Cells.Length; n++ )
		{
			float bx = n % zone.Ground.Blocks * size, by = n / zone.Ground.Blocks * size;
			float dx = MathF.Max( 0, MathF.Max( bx - at.x, at.x - bx - size ) ), dy = MathF.Max( 0, MathF.Max( by - at.y, at.y - by - size ) );
			float away = MathF.Sqrt( dx * dx + dy * dy );
			bool drawn = growths.Drawn.TryGetValue( n, out var old );
			if ( away > near * 1.4f )
			{
				if ( drawn ) old?.Delete();
				growths.Drawn.Remove( n );
				growths.Stale.Remove( n );
				continue;
			}
			bool stale = growths.Stale.Remove( n );
			if ( drawn && !stale || !drawn && (away > near || watch.Elapsed.TotalMilliseconds > Budget) ) continue;
			if ( drawn ) old?.Delete();
			growths.Drawn[n] = GrowthOf( zone, growths, mount, n ) is { } model
				? new SceneObject( Scene.SceneWorld, model, new Transform( zone.Data.Corner ) ) { Flags = { CastShadows = false } }
				: null;
		}
	}

	static Growths NewGrowths( Zone zone, GuerrillaMount mount )
	{
		var growths = new Growths { Zone = zone.Name, File = mount.UndergrowthOf( zone.Name ), Heights = mount.HeightsOf( zone.Name ) };
		int blocks = zone.Ground.Blocks;
		growths.Cells = new List<(int, int)>[blocks * blocks];
		for ( int n = 0; n < growths.Cells.Length; n++ ) growths.Cells[n] = new();
		float half = UndergrowthFile.CellSize / 2;
		for ( int row = 0; row < UndergrowthFile.CellsAcross; row++ )
			for ( int column = 0; column < UndergrowthFile.CellsAcross; column++ )
			{
				// Its middle, as the mount places a piece in it
				var middle = Units.Point( new Vec3( column * UndergrowthFile.CellSize + half - ZoneGrid.Size, 0, row * UndergrowthFile.CellSize + half ) );
				growths.Cells[zone.Ground.BlockAt( middle )].Add( (column, row) );
			}
		return growths;
	}

	/// <summary>Has the undergrowth a cut reaches made again, where it is drawn.</summary>
	void MarkGrowth( VoxelGround.Cut cut )
	{
		if ( _growths is null || _zone is null || _growths.Zone != _zone.Name ) return;
		float size = _zone.Ground.BlockSize, reach = cut.Radius + VoxelGround.Counted;
		foreach ( int n in _growths.Drawn.Keys )
		{
			float bx = n % _zone.Ground.Blocks * size, by = n / _zone.Ground.Blocks * size;
			float dx = MathF.Max( 0, MathF.Max( bx - cut.Center.x, cut.Center.x - bx - size ) ), dy = MathF.Max( 0, MathF.Max( by - cut.Center.y, cut.Center.y - by - size ) );
			if ( dx * dx + dy * dy < reach * reach ) _growths.Stale.Add( n );
		}
	}

	void FreeGrowth()
	{
		if ( _growths is null ) return;
		foreach ( var drawn in _growths.Drawn.Values ) drawn?.Delete();
		_growths = null;
	}

	/// <summary>A block's undergrowth as the mount makes a ninth's (UndergrowthLoader), less what stood where the ground was cut away. Null if none.</summary>
	Model GrowthOf( Zone zone, Growths growths, GuerrillaMount mount, int block )
	{
		var pieces = new List<UndergrowthFile.Piece>();
		foreach ( var (column, row) in growths.Cells[block] ) growths.File.Scatter( column, row, growths.Heights.At, pieces );
		if ( pieces.Count == 0 ) return null;
		var cuts = _cuts.GetValueOrDefault( zone.Name );
		var corner = new Vec3( ZoneGrid.Size, 0, 0 );
		var all = new Dictionary<(string Mesh, int Material), (List<UndergrowthVertex> Vertices, List<int> Indices)>();
		foreach ( var piece in pieces )
		{
			var stands = Units.Point( piece.Position - corner );
			if ( cuts is { Count: > 0 } && VoxelGround.Lowered( cuts, stands, stands.z ) < stands.z - Blown ) continue;
			if ( mount.FoliageOf( piece.Model.Mesh ) is not { } mesh ) continue;
			foreach ( var part in mesh.Parts )
			{
				if ( !all.TryGetValue( (piece.Model.Mesh, part.Material), out var growth ) ) all[(piece.Model.Mesh, part.Material)] = growth = (new(), new());
				Add( growth.Vertices, growth.Indices, piece, mesh, part, corner );
			}
		}
		if ( all.Count == 0 ) return null;
		var builder = Model.Builder;
		foreach ( var (key, growth) in all )
		{
			var made = new Mesh( mount.FoliageMaterial( key.Mesh, key.Material ) );
			made.CreateVertexBuffer( growth.Vertices.Count, growth.Vertices );
			made.CreateIndexBuffer( growth.Indices.Count, growth.Indices );
			made.Bounds = BBox.FromPoints( growth.Vertices.Select( x => x.Position ) );
			builder.AddMesh( made );
		}
		return builder.Create();
	}

	/// <summary>Each of a part's vertices to its number in the block's: one, kept, as Add is asked for each piece.</summary>
	static readonly Dictionary<int, int> s_numbers = new();

	/// <summary>A piece's part, as UndergrowthLoader adds it.</summary>
	static void Add( List<UndergrowthVertex> vertices, List<int> indices, UndergrowthFile.Piece piece, FoliageMesh mesh, FoliageMesh.Part part, Vec3 corner )
	{
		var numbers = s_numbers;
		numbers.Clear();
		Vec3 Turned( Vec3 v ) => piece.Right * v.X + piece.Up * v.Y + piece.Forward * v.Z;
		float end = MathF.Min( part.FadeTo, piece.Layer.FadeTo ), start = MathF.Min( MathF.Min( part.FadeFrom, piece.Layer.FadeFrom ), end );
		foreach ( int from in part.Triangles )
		{
			if ( !numbers.TryGetValue( from, out int number ) )
			{
				numbers[from] = number = vertices.Count;
				vertices.Add( new UndergrowthVertex
				{
					Position = Units.Point( piece.Position + Turned( mesh.Positions[from] ) - corner ),
					Normal = Units.Direction( Vec3.Normalize( Turned( mesh.Normals[from] ) ) ),
					Tangent = new Vector4( 1, 0, 0, 1 ),
					Uv = new Vector2( mesh.Uvs[from].X, mesh.Uvs[from].Y ),
					Fade = new Vector2( start, end ),
					Color = new Vector3( piece.Color.X, piece.Color.Y, piece.Color.Z ),
				} );
			}
			indices.Add( number );
		}
	}
}
