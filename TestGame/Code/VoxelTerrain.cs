using System.Diagnostics;
using System.Threading.Tasks;
using GeoMod.Guerrilla;

namespace RfgMountTest;

/// <summary>
/// Ours, and off unless rfg_terrain_voxels is 1: ground that blasts dig into, in one zone. Guerrilla's own ground never changes (only its
/// buildings break), so none of this is the game's. The zone's ground is drawn and made solid from its height grid, in blocks
/// (<see cref="VoxelGround"/>), in place of the mount's; each blast keeps a sphere cut out of it, and the columns the sphere comes near are
/// made again with voxels. The cuts are all that is kept: when the zone streams in again its ground is made again from them.
/// TestGame/VoxelTerrain.md tells what it costs and what it doesn't do yet.
/// </summary>
public sealed partial class VoxelTerrain : GameObjectSystem<VoxelTerrain>
{
	const float M = 39.37f;

	[ConVar( "rfg_terrain_voxels" )]
	public static bool On { get; set; }

	/// <summary>Which zone (terr01_07_09): when empty, the one the camera is over when it is turned on.</summary>
	[ConVar( "rfg_terrain_voxels_zone" )]
	public static string ZoneWanted { get; set; } = "";

	/// <summary>How wide a blast's crater is, as a share of its radius.</summary>
	[ConVar( "rfg_terrain_voxels_crater" )]
	public static float Crater { get; set; } = 0.5f;

	/// <summary>How long making a zone's ground may take each frame, in milliseconds. What a blast changes is made at once, whatever it takes.</summary>
	const double Budget = 3;
	/// <summary>
	/// How long, in seconds, what a new piece takes the place of stays drawn: a model made at run time draws nothing until its mesh is on the
	/// GPU, a few frames after something first draws it (WorldStreamer.ShowFor).
	/// </summary>
	const float ShowFor = 1;
	/// <summary>
	/// The same for a piece a blast had made again, which is small: long enough for a few frames, as the old piece, uncut, hides the crater
	/// meanwhile. If the sky shows through a new crater for a moment, this is too short.
	/// </summary>
	const float RemadeShowFor = 0.1f;
	/// <summary>The least and most a crater's radius is, in inches.</summary>
	const float Least = 0.5f * M, Most = 12 * M;
	/// <summary>How far into another zone the camera goes before that zone's ground is made voxels in place of this one's, in inches.</summary>
	const float Inside = 32 * M;

	sealed class Piece
	{
		public SceneObject Drawn;
		public PhysicsBody Body;
		public int Vertices, Triangles;
	}

	sealed class Zone
	{
		public string Name;
		public ZoneData Data;
		public VoxelGround Ground;
		public Material Material;
		public GuerrillaMount Mount;
		/// <summary>Whether all of it is made, and since when: the world's own ground is hidden a moment after.</summary>
		public bool Ready;
		public float ReadySince;
		/// <summary>Blocks by bx + by × blocks; columns made apart from their blocks by cx + cy × columns.</summary>
		public readonly Dictionary<int, Piece> Blocks = new(), Columns = new();
		public readonly HashSet<int> Apart = new(), BlocksToMake = new(), ColumnsToMake = new();
	}

	/// <summary>What making some pieces took, in milliseconds: sampling and meshing (<see cref="VoxelGround"/>), the model and its scene object, and the collider.</summary>
	sealed class Timing
	{
		public int Blocks, Columns, Vertices, Triangles, Samples;
		/// <summary>On the main thread: <see cref="All"/>, the model and its scene object, the collider. On a worker after a blast: <see cref="Worker"/> in all, field and mesh.</summary>
		public double Field, Mesh, Draw, Solid, All, Worker;

		public override string ToString() => Worker > 0
			? $"{Columns} columns and {Blocks} blocks in {All:0.0} ms on the main thread (draw {Draw:0.0}, collider {Solid:0.0}), after {Worker:0.0} ms on a worker (field {Field:0.0}, mesh {Mesh:0.0}); {Vertices} vertices, {Triangles} triangles, {Samples} samples"
			: $"{Columns} columns and {Blocks} blocks in {All:0.0} ms (field {Field:0.0}, mesh {Mesh:0.0}, draw {Draw:0.0}, collider {Solid:0.0}); {Vertices} vertices, {Triangles} triangles, {Samples} samples";
	}

	/// <summary>The cuts by zone, from its corner: they outlast the zone while the scene lasts.</summary>
	readonly Dictionary<string, List<VoxelGround.Cut>> _cuts = new();
	Zone _zone;
	string _chosen;
	Timing _making, _first, _last, _slowest;
	/// <summary>What a blast changed, being sampled and meshed on a worker; for which zone, and since when.</summary>
	Task<List<(bool Block, int N, VoxelGround.Made Made)>> _job;
	Zone _jobFor;
	Stopwatch _jobTook;

	public VoxelTerrain( Scene scene ) : base( scene )
	{
		// After Explosions, so that a blast's ground starts to be made again the frame it goes off
		Listen( Stage.FinishUpdate, 5, Update, "Ours: voxel terrain" );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		if ( !On || Edition.IsArmageddon || !world.IsValid() )
		{
			Free();
			FreeRocks();
			_chosen = null;
			return;
		}
		Drop( world );
		var name = Chosen( world );
		var data = name is null ? null : world.Zones.FirstOrDefault( x => x.Name == name ).Data;
		// Gone, loaded again (a new ZoneData), or another wanted
		if ( _zone is not null && (_zone.Name != name || _zone.Data != data) ) Free();
		if ( data is null || data.Samples < 2 ) return;
		if ( _zone is null && !Begin( name, data ) ) return;
		Make( _zone );
		Undermine( world, _zone );
		Grow( world, _zone.Mount );
	}

	/// <summary>The zone wanted, or the one the camera is in: another once the camera is <see cref="Inside"/> it, so that the border isn't crossed to and fro.</summary>
	string Chosen( WorldStreamer world )
	{
		if ( !string.IsNullOrWhiteSpace( ZoneWanted ) ) return ZoneWanted.Trim().ToLowerInvariant();
		if ( !Scene.Camera.IsValid() ) return _chosen;
		var at = Scene.Camera.WorldPosition;
		var (name, data) = ZoneAt( world, at );
		if ( name is null || name == _chosen ) return _chosen;
		if ( _chosen is not null )
		{
			var local = at - data.Corner;
			if ( local.x < Inside || local.y < Inside || local.x > WorldStreamer.ZoneSize - Inside || local.y > WorldStreamer.ZoneSize - Inside ) return _chosen;
		}
		_chosen = name;
		Log.Info( $"voxel terrain: {_chosen}" );
		return _chosen;
	}

	static (string Name, ZoneData Data) ZoneAt( WorldStreamer world, Vector3 at ) => world.Zones.FirstOrDefault( x => x.Data.Samples > 1 && at.x >= x.Data.Corner.x && at.y >= x.Data.Corner.y
		&& at.x < x.Data.Corner.x + WorldStreamer.ZoneSize && at.y < x.Data.Corner.y + WorldStreamer.ZoneSize );

	bool Begin( string name, ZoneData data )
	{
		if ( Sandbox.Mounting.Directory.Get( Edition.Ident ) is not GuerrillaMount mount ) return false;
		var zone = new Zone { Name = name, Data = data, Mount = mount, Ground = new VoxelGround( data.Heights, data.Samples, data.Step ) };
		zone.Material = mount.GroundMaterial( name, "shaders/rfg_voxel_ground.shader" );
		for ( int n = 0; n < zone.Ground.Blocks * zone.Ground.Blocks; n++ ) zone.BlocksToMake.Add( n );
		foreach ( var cut in _cuts.GetValueOrDefault( name ) ?? new() ) Mark( zone, cut );
		_zone = zone;
		_making = new Timing();
		_lookAtRocks = true;
		return true;
	}

	/// <summary>
	/// What is still to be made: columns before their blocks, so that no frame draws neither. Within the budget until all is made; after that,
	/// what blasts changed is sampled and meshed on a worker (<see cref="VoxelGround"/> needs no scene), and drawn and made solid here the frame
	/// it is done, all of it at once. Cuts meanwhile wait for the next.
	/// </summary>
	void Make( Zone zone )
	{
		if ( zone.Ready )
		{
			MakeApart( zone );
			return;
		}
		if ( zone.ColumnsToMake.Count == 0 && zone.BlocksToMake.Count == 0 ) return;
		var watch = Stopwatch.StartNew();
		var timing = zone.Ready ? new Timing() : _making;
		var ground = zone.Ground;
		var cuts = _cuts.GetValueOrDefault( zone.Name ) ?? new();
		foreach ( int n in zone.ColumnsToMake.ToList() )
		{
			if ( !zone.Ready && watch.Elapsed.TotalMilliseconds > Budget ) break;
			zone.ColumnsToMake.Remove( n );
			Replace( zone.Columns, n, ground.Column( n % ground.Columns, n / ground.Columns, cuts ), timing );
			timing.Columns++;
		}
		foreach ( int n in zone.BlocksToMake.ToList() )
		{
			if ( !zone.Ready && watch.Elapsed.TotalMilliseconds > Budget ) break;
			zone.BlocksToMake.Remove( n );
			Replace( zone.Blocks, n, ground.Block( n % ground.Blocks, n / ground.Blocks, ( x, y ) => zone.Apart.Contains( x + y * ground.Columns ) ), timing );
			timing.Blocks++;
		}
		timing.All += watch.Elapsed.TotalMilliseconds;
		if ( zone.ColumnsToMake.Count == 0 && zone.BlocksToMake.Count == 0 )
		{
			zone.Ready = true;
			zone.ReadySince = Time.Now;
			_first = timing;
			Log.Info( $"voxel terrain: {zone.Name} made, {zone.Apart.Count} columns with voxels from {cuts.Count} cuts: {timing}" );
		}
	}

	void MakeApart( Zone zone )
	{
		if ( _job is not null )
		{
			if ( !_job.IsCompleted ) return;
			var job = _job;
			_job = null;
			if ( job.IsFaulted ) Log.Warning( $"voxel terrain: {job.Exception?.InnerException?.Message}" );
			// Freed meanwhile, or made again from the start: what it made is for nothing
			else if ( _jobFor == zone )
			{
				var timing = new Timing { Worker = _jobTook.Elapsed.TotalMilliseconds };
				var watch = Stopwatch.StartNew();
				foreach ( var (block, n, made) in job.Result )
				{
					Replace( block ? zone.Blocks : zone.Columns, n, made, timing );
					if ( block ) timing.Blocks++;
					else timing.Columns++;
				}
				// Only the scene's time is the frame's; the worker's (from its start to the frame that saw it done) is apart
				timing.All = watch.Elapsed.TotalMilliseconds;
				_last = timing;
				if ( _slowest is null || timing.All > _slowest.All ) _slowest = timing;
				Log.Info( $"voxel terrain: {timing}" );
			}
		}
		if ( zone.ColumnsToMake.Count == 0 && zone.BlocksToMake.Count == 0 ) return;
		var ground = zone.Ground;
		var columns = zone.ColumnsToMake.ToList();
		var blocks = zone.BlocksToMake.ToList();
		zone.ColumnsToMake.Clear();
		zone.BlocksToMake.Clear();
		// Copies: the worker mustn't see them change
		var cuts = (_cuts.GetValueOrDefault( zone.Name ) ?? new()).ToList();
		var apart = new HashSet<int>( zone.Apart );
		_jobFor = zone;
		_jobTook = Stopwatch.StartNew();
		_job = GameTask.RunInThreadAsync( () =>
		{
			var made = new List<(bool, int, VoxelGround.Made)>();
			foreach ( int n in columns ) made.Add( (false, n, ground.Column( n % ground.Columns, n / ground.Columns, cuts )) );
			foreach ( int n in blocks ) made.Add( (true, n, ground.Block( n % ground.Blocks, n / ground.Blocks, ( x, y ) => apart.Contains( x + y * ground.Columns ) )) );
			return made;
		} );
	}

	/// <summary>Draws a piece and makes it solid, in place of what was there.</summary>
	void Replace( Dictionary<int, Piece> pieces, int n, VoxelGround.Made made, Timing timing )
	{
		timing.Field += made.FieldMs;
		timing.Mesh += made.MeshMs;
		timing.Samples += made.Samples;
		if ( pieces.Remove( n, out var old ) )
		{
			old.Body?.Remove();
			if ( old.Drawn is not null ) _ = DeleteLater( old.Drawn, _zone.Ready ? RemadeShowFor : ShowFor );
		}
		if ( made.Indices.Count == 0 ) return;

		var watch = Stopwatch.StartNew();
		var place = new Transform( _zone.Data.Corner );
		var vertices = new List<GroundVertex>( made.Positions.Count );
		for ( int v = 0; v < made.Positions.Count; v++ )
		{
			var at = made.Positions[v];
			vertices.Add( new GroundVertex
			{
				Position = at,
				Normal = made.Normals[v],
				// As the mount's ground has them: along Guerrilla's x, where in the zone along its x and z, and the height in metres
				Tangent = new Vector4( 0, -1, 0, -1 ),
				Place = new Vector2( 1 - at.y / WorldStreamer.ZoneSize, at.x / WorldStreamer.ZoneSize ),
				HeightShown = new Vector2( at.z / M, 0 ),
			} );
		}
		var mesh = new Mesh( _zone.Material );
		mesh.CreateVertexBuffer( vertices.Count, vertices );
		mesh.CreateIndexBuffer( made.Indices.Count, made.Indices );
		mesh.Bounds = BBox.FromPoints( made.Positions );
		var piece = new Piece { Vertices = vertices.Count, Triangles = made.Indices.Count / 3 };
		piece.Drawn = new SceneObject( Scene.SceneWorld, Model.Builder.AddMesh( mesh ).Create(), place );
		timing.Draw += watch.Elapsed.TotalMilliseconds;
		watch.Restart();
		piece.Body = new PhysicsBody( Scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Static, Transform = place };
		piece.Body.AddMeshShape( made.Positions, made.Indices );
		timing.Solid += watch.Elapsed.TotalMilliseconds;
		timing.Vertices += piece.Vertices;
		timing.Triangles += piece.Triangles;
		pieces[n] = piece;
	}

	static async Task DeleteLater( SceneObject old, float seconds )
	{
		await GameTask.DelaySeconds( seconds );
		if ( old.IsValid() ) old.Delete();
	}

	void Free()
	{
		FreeGrowth();
		_undermined.Clear();
		if ( _zone is null ) return;
		foreach ( var pieces in new[] { _zone.Blocks, _zone.Columns } )
			foreach ( var piece in pieces.Values )
			{
				piece.Body?.Remove();
				piece.Drawn?.Delete();
			}
		_zone = null;
	}

	/// <summary>Has the columns a cut comes near made again, apart from their blocks.</summary>
	static void Mark( Zone zone, VoxelGround.Cut cut )
	{
		var ground = zone.Ground;
		for ( int cy = 0; cy < ground.Columns; cy++ )
			for ( int cx = 0; cx < ground.Columns; cx++ )
			{
				if ( ground.AcrossTo( cx, cy, cut.Center ) >= cut.Radius + VoxelGround.Reach ) continue;
				int n = cx + cy * ground.Columns;
				zone.ColumnsToMake.Add( n );
				if ( zone.Apart.Add( n ) ) zone.BlocksToMake.Add( cx / VoxelGround.BlockColumns + cy / VoxelGround.BlockColumns * ground.Blocks );
			}
	}

	/// <summary>A blast leaves a crater, by its radius in metres, where the ground is voxels.</summary>
	public static void Blast( Scene scene, Vector3 at, float metres ) => scene?.GetSystem<VoxelTerrain>()?.Cut( at, metres * M * Crater );

	/// <summary>Cuts a sphere out of the ground, if it reaches the ground of the zone that is voxels.</summary>
	public void Cut( Vector3 at, float radius )
	{
		if ( !On || _zone is null || radius < Least ) return;
		radius = MathF.Min( radius, Most );
		var local = at - _zone.Data.Corner;
		var size = WorldStreamer.ZoneSize;
		if ( local.x < 0 || local.y < 0 || local.x >= size || local.y >= size ) return;
		// One in the air, on a roof say, leaves none
		if ( local.z - radius > _zone.Ground.HighestNear( local, radius ) ) return;
		var cut = new VoxelGround.Cut( local, radius );
		if ( !_cuts.TryGetValue( _zone.Name, out var cuts ) ) _cuts[_zone.Name] = cuts = new();
		cuts.Add( cut );
		Mark( _zone, cut );
		MarkGrowth( cut );
		_lookAtRocks = true;
		_undermined.Add( (at, radius) );
	}

	/// <summary>For <see cref="WorldStreamer.GroundReplaced"/>: once all of it is made and has had time to show.</summary>
	public static bool Replaces( WorldStreamer world, string zone ) =>
		world.Scene.GetSystem<VoxelTerrain>()?._zone is { Ready: true } its && its.Name == zone && Time.Now - its.ReadySince > ShowFor;

	/// <summary>For <see cref="WorldStreamer.GroundLowered"/>: the floor of a crater; over a tunnel the ground as it was (<see cref="VoxelGround.Lowered"/>).</summary>
	public static float Lowered( WorldStreamer world, string zone, Vector3 at, float height )
	{
		if ( world.Scene.GetSystem<VoxelTerrain>() is not { _zone: { Ready: true } its } terrain || its.Name != zone || !terrain._cuts.TryGetValue( zone, out var cuts ) ) return height;
		var corner = its.Data.Corner;
		return VoxelGround.Lowered( cuts, at - corner, height - corner.z ) + corner.z;
	}

	/// <summary>Cuts a sphere out where the camera looks, for testing: no blast, no effects.</summary>
	[ConCmd( "rfg_terrain_voxels_cut" )]
	public static void TryCut( float metres = 3 )
	{
		var scene = Game.ActiveScene;
		if ( !Game.IsPlaying || !scene.IsValid() || !scene.Camera.IsValid() ) return;
		var from = scene.Camera.WorldPosition;
		var hit = scene.Trace.Ray( from + scene.Camera.WorldRotation.Forward * 3 * M, from + scene.Camera.WorldRotation.Forward * 300 * M ).Run();
		if ( hit.Hit ) scene.GetSystem<VoxelTerrain>()?.Cut( hit.HitPosition, metres * M );
	}

	/// <summary>Forgets every cut, and makes the ground again.</summary>
	[ConCmd( "rfg_terrain_voxels_clear" )]
	public static void Clear()
	{
		if ( Game.ActiveScene?.GetSystem<VoxelTerrain>() is not { } terrain ) return;
		terrain._cuts.Clear();
		terrain.Free();
		terrain.FreeRocks();
	}

	/// <summary>Tells what the ground is made of and what making it took.</summary>
	[ConCmd( "rfg_terrain_voxels_stats" )]
	public static void Stats()
	{
		if ( Game.ActiveScene?.GetSystem<VoxelTerrain>() is not { } terrain ) return;
		if ( terrain._zone is not { } zone )
		{
			Log.Info( $"voxel terrain: {(On ? "nothing made yet" : "off (rfg_terrain_voxels 1)")}" );
			return;
		}
		string Of( IEnumerable<Piece> pieces )
		{
			var list = pieces.ToList();
			long vertices = list.Sum( x => (long)x.Vertices ), triangles = list.Sum( x => (long)x.Triangles );
			// A GroundVertex is 64 bytes; an index 4; a collider keeps at least the places and the triangles
			return $"{list.Count}: {vertices} vertices, {triangles} triangles, about {(vertices * 64 + triangles * 12) / 1024} KB to draw and {(vertices * 12 + triangles * 12) / 1024} KB in colliders";
		}
		Log.Info( $"voxel terrain: {zone.Name}{(zone.Ready ? "" : " (being made)")}, {terrain._cuts.GetValueOrDefault( zone.Name )?.Count ?? 0} cuts" );
		Log.Info( $"  blocks {Of( zone.Blocks.Values )}" );
		Log.Info( $"  columns with voxels {Of( zone.Columns.Values )}" );
		Log.Info( $"  making it all: {terrain._first}" );
		Log.Info( $"  last blast: {terrain._last}" );
		Log.Info( $"  slowest blast: {terrain._slowest}" );
	}
}
