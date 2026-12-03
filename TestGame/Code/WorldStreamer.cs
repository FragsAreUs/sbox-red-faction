using System.Diagnostics;
using System.Threading.Tasks;
using Sandbox.Mounting;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's campaign map round a viewer: zones load and unload as it moves. Files are read and unpacked on other threads; what must be
/// made on the main thread is made a little each frame.
/// </summary>
public sealed class WorldStreamer : Component
{
	public const float ZoneSize = 511f * 39.37f;

	/// <summary>Whose surroundings are loaded; the scene's camera if not set.</summary>
	[Property] public GameObject Viewer { get; set; }
	/// <summary>How far zones are loaded and kept, and how far buildings and rocks are solid, in metres.</summary>
	[Property] public float LoadWithin { get; set; } = 400f;
	[Property] public float KeepWithin { get; set; } = 550f;
	[Property] public float SolidWithin { get; set; } = 90f;
	/// <summary>How much of each frame may go on making things, in milliseconds.</summary>
	[Property] public float Budget { get; set; } = 3f;

	public int ZonesLoaded => _zones.Count( x => x.Value.Ready );
	public int ThingsDrawn { get; private set; }
	public int Solid => _zones.Values.Sum( x => x.Solid.Count );
	public int Waiting => _zones.Values.Sum( x => x.Next < x.Order.Count ? x.Order.Count - x.Next : 0 );
	public int Failed { get; private set; }

	/// <summary>The longest single thing made on the main thread since it was last read, and what it was.</summary>
	public (double Ms, string What) Longest;

	sealed class Zone
	{
		public string Name;
		public ZoneData Data;
		public bool Ready, Loading;
		public PhysicsBody Body;
		public readonly List<SceneObject> Drawn = new();
		public readonly SceneObject[] Ground = new SceneObject[16];
		public readonly int[] GroundSkip = new int[16];
		public List<int> Order = new();
		public int Next;
		public readonly Dictionary<int, PhysicsBody> Solid = new();
		public readonly HashSet<int> Reading = new();
	}

	readonly Dictionary<string, Zone> _zones = new();
	readonly Dictionary<string, Model> _models = new();
	List<(string Name, Vector3 Corner)> _map;
	BaseGameMount _mount;
	int _reading;

	protected override void OnStart() => _ = Start();

	async Task Start()
	{
		_mount = await Sandbox.Mounting.Directory.Mount( "rfg" );
		if ( _mount?.GetByPath( "mount://rfg/zones.txt" ) is not { } loader || await loader.GetOrCreate() is not string text ) return;
		_map = new();
		foreach ( var name in text.Split( '\n' ) )
		{
			var parts = name.Split( '_' );
			if ( parts.Length != 3 || !int.TryParse( parts[1], out int column ) || !int.TryParse( parts[2], out int row ) ) continue;
			// Guerrilla's x (column) is s&box's -y, its z (rows, counted the other way) s&box's x
			_map.Add( (name, new Vector3( (7 - row) * ZoneSize, -(column - 7) * ZoneSize, 0 )) );
		}
	}

	Vector3 Where => Viewer.IsValid() ? Viewer.WorldPosition : Scene.Camera.WorldPosition;

	protected override void OnUpdate()
	{
		if ( _map is null ) return;
		var at = Where;
		var watch = Stopwatch.StartNew();

		foreach ( var (name, corner) in _map )
		{
			float away = DistanceTo( corner, at ) / 39.37f;
			if ( away < LoadWithin && !_zones.ContainsKey( name ) ) _ = Load( _zones[name] = new Zone { Name = name, Loading = true } );
			else if ( away > KeepWithin && _zones.TryGetValue( name, out var zone ) && !zone.Loading ) Unload( zone );
		}

		foreach ( var zone in _zones.Values.Where( x => x.Ready ).OrderBy( x => DistanceTo( x.Data.Corner, at ) ).ToList() )
		{
			if ( !DrawGround( zone, at, watch ) ) break;
			if ( !DrawThings( zone, watch ) ) break;
			if ( !MakeSolid( zone, at, watch ) ) break;
		}
		ThingsDrawn = _zones.Values.Sum( x => x.Drawn.Count );
	}

	static float DistanceTo( Vector3 corner, Vector3 at )
	{
		float x = MathF.Max( 0, MathF.Max( corner.x - at.x, at.x - corner.x - ZoneSize ) ), y = MathF.Max( 0, MathF.Max( corner.y - at.y, at.y - corner.y - ZoneSize ) );
		return MathF.Sqrt( x * x + y * y );
	}

	async Task Load( Zone zone )
	{
		try
		{
			var loader = _mount.GetByPath( $"mount://rfg/zones/{zone.Name}.zone" );
			zone.Data = await GameTask.RunInThreadAsync( async () => new ZoneData( (byte[])await loader.GetOrCreate() ) );
			await GameTask.MainThread();
			if ( !this.IsValid() ) return;
			var at = Where;
			// The nearest first
			zone.Order = Enumerable.Range( 0, zone.Data.Things.Count ).OrderBy( x => zone.Data.Things[x].Place.Position.DistanceSquared( at ) ).ToList();
			zone.Ready = true;
		}
		catch ( Exception e )
		{
			Failed++;
			Log.Warning( $"{zone.Name}: {e.Message}" );
		}
		finally
		{
			zone.Loading = false;
		}
	}

	void Unload( Zone zone )
	{
		foreach ( var drawn in zone.Drawn ) drawn.Delete();
		foreach ( var ground in zone.Ground ) ground?.Delete();
		foreach ( var solid in zone.Solid.Values ) solid.Remove();
		zone.Body?.Remove();
		_zones.Remove( zone.Name );
	}

	/// <summary>The ground's blocks, finer near the viewer, and its collision. False once the frame's time is up.</summary>
	bool DrawGround( Zone zone, Vector3 at, Stopwatch watch )
	{
		if ( zone.Data.Samples == 0 ) return true;
		if ( zone.Body is null )
		{
			Make( zone.Name + " collision", () => zone.Body = GroundBody( zone.Data ) );
			if ( watch.Elapsed.TotalMilliseconds > Budget ) return false;
		}
		float block = ZoneSize / 4;
		for ( int n = 0; n < 16; n++ )
		{
			var middle = zone.Data.Corner + new Vector3( (n % 4 + 0.5f) * block, (n / 4 + 0.5f) * block, 0 );
			float away = (middle - at).WithZ( 0 ).Length / 39.37f;
			int skip = away < 200 ? 1 : away < 400 ? 2 : 4;
			if ( zone.GroundSkip[n] == skip ) continue;
			int index = n;
			Make( $"{zone.Name} ground {skip}", () =>
			{
				var model = Model.Load( $"mount://rfg/zones/{zone.Name}.vmdl/ground_{skip}_{index % 4}_{index / 4}.vmdl" );
				zone.Ground[index]?.Delete();
				zone.Ground[index] = new SceneObject( Scene.SceneWorld, model, new Transform( zone.Data.Corner ) );
				zone.GroundSkip[index] = skip;
			} );
			if ( watch.Elapsed.TotalMilliseconds > Budget ) return false;
		}
		return true;
	}

	bool DrawThings( Zone zone, Stopwatch watch )
	{
		while ( zone.Next < zone.Order.Count )
		{
			var thing = zone.Data.Things[zone.Order[zone.Next]];
			var path = thing.Rock ? $"mount://rfg/rocks/{thing.Name}.vmdl" : $"mount://rfg/buildings/{thing.Name}.vmdl/object_{thing.Uid}.vmdl";
			if ( !_models.ContainsKey( path ) && !Read( thing, path ) ) return true;  // being read on another thread: the rest waits

			Make( thing.Name, () =>
			{
				if ( !_models.TryGetValue( path, out var model ) || model is null ) model = _models[path] = Model.Load( path );
				if ( model is not null && !model.IsError ) zone.Drawn.Add( new SceneObject( Scene.SceneWorld, model, thing.Place ) );
				else Failed++;
			} );
			zone.Next++;
			if ( watch.Elapsed.TotalMilliseconds > Budget ) return false;
		}
		return true;
	}

	readonly HashSet<string> _read = new(), _beingRead = new();

	/// <summary>Has a building's file read and unpacked on another thread first. True once it is.</summary>
	bool Read( ZoneData.Thing thing, string path )
	{
		if ( thing.Rock || _read.Contains( thing.Name ) ) return true;
		if ( _beingRead.Contains( thing.Name ) || _reading >= 4 ) return false;
		_beingRead.Add( thing.Name );
		_reading++;
		_ = ReadAhead( thing.Name, thing.Uid );
		return false;
	}

	async Task ReadAhead( string name, uint uid )
	{
		var loader = _mount.GetByPath( $"mount://rfg/buildings/{name}.vmdl/object_{uid}.pieces" );
		try { if ( loader is not null ) await GameTask.RunInThreadAsync( async () => { await loader.GetOrCreate(); } ); }
		catch ( Exception e ) { Log.Warning( $"{name}: {e.Message}" ); }
		await GameTask.MainThread();
		_reading--;
		_beingRead.Remove( name );
		_read.Add( name );
	}

	/// <summary>Collision for the buildings and rocks near the viewer, and none for those far away again.</summary>
	bool MakeSolid( Zone zone, Vector3 at, Stopwatch watch )
	{
		float near = SolidWithin * 39.37f, far = near * 1.4f;
		foreach ( var (index, body) in zone.Solid.ToList() )
		{
			if ( zone.Data.Things[index].Place.Position.Distance( at ) < far ) continue;
			body.Remove();
			zone.Solid.Remove( index );
		}
		for ( int n = 0; n < zone.Data.Things.Count; n++ )
		{
			var thing = zone.Data.Things[n];
			if ( zone.Solid.ContainsKey( n ) || zone.Reading.Contains( n ) || thing.Place.Position.Distance( at ) > near ) continue;
			if ( thing.Rock )
			{
				if ( !_models.TryGetValue( $"mount://rfg/rocks/{thing.Name}.vmdl", out var model ) || model?.Physics is null ) continue;
				Make( thing.Name + " collision", () =>
				{
					var body = NewBody( thing.Place );
					foreach ( var part in model.Physics.Parts )
						foreach ( var mesh in part.Meshes ) body.AddShape( mesh, global::Transform.Zero, false, false );
					zone.Solid[n] = body;
				} );
			}
			else
			{
				zone.Reading.Add( n );
				_ = Solidify( zone, n, thing );
			}
			if ( watch.Elapsed.TotalMilliseconds > Budget ) return false;
		}
		return true;
	}

	async Task Solidify( Zone zone, int index, ZoneData.Thing thing )
	{
		var loader = _mount.GetByPath( $"mount://rfg/buildings/{thing.Name}.vmdl/object_{thing.Uid}.pieces" );
		PieceFile file = null;
		try { if ( loader is not null ) file = await GameTask.RunInThreadAsync( async () => await loader.GetOrCreate() is byte[] bytes ? new PieceFile( bytes ) : null ); }
		catch ( Exception e ) { Log.Warning( $"{thing.Name}: {e.Message}" ); }
		await GameTask.MainThread();
		if ( !this.IsValid() || !_zones.ContainsValue( zone ) ) return;
		var body = NewBody( thing.Place );
		// A few hundred hulls a frame
		for ( int n = 0; file is not null && n < file.Pieces.Count; n++ )
		{
			var watch = Stopwatch.StartNew();
			for ( ; n < file.Pieces.Count && watch.Elapsed.TotalMilliseconds < Budget / 2; n++ )
				foreach ( var hull in file.Pieces[n].Hulls ) body.AddHullShape( file.Pieces[n].Centre, Rotation.Identity, hull, false );
			n--;
			Note( watch.Elapsed.TotalMilliseconds, thing.Name + " hulls" );
			if ( n + 1 < file.Pieces.Count ) await GameTask.DelaySeconds( 0.005f );
			if ( !this.IsValid() || !_zones.ContainsValue( zone ) ) { body.Remove(); return; }
		}
		zone.Solid[index] = body;
		zone.Reading.Remove( index );
	}

	PhysicsBody NewBody( Transform place ) => new( Scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Static, Transform = place };

	/// <summary>The ground's collision: triangles every second sample (a height field's own layout isn't documented).</summary>
	PhysicsBody GroundBody( ZoneData data )
	{
		const int skip = 2;
		int across = (data.Samples - 1) / skip + 1;
		var vertices = new Vector3[across * across];
		for ( int row = 0; row < across; row++ )
			for ( int column = 0; column < across; column++ )
				vertices[row * across + column] = new Vector3( column * skip * data.Step, row * skip * data.Step, data.Heights[row * skip * data.Samples + column * skip] );
		var indices = new int[(across - 1) * (across - 1) * 6];
		int at = 0;
		for ( int row = 0; row + 1 < across; row++ )
			for ( int column = 0; column + 1 < across; column++ )
			{
				int a = row * across + column;
				indices[at++] = a; indices[at++] = a + 1; indices[at++] = a + across;
				indices[at++] = a + 1; indices[at++] = a + across + 1; indices[at++] = a + across;
			}
		var body = NewBody( new Transform( data.Corner ) );
		body.AddMeshShape( vertices, indices );
		return body;
	}

	void Make( string what, Action make )
	{
		var watch = Stopwatch.StartNew();
		make();
		Note( watch.Elapsed.TotalMilliseconds, what );
	}

	void Note( double ms, string what )
	{
		if ( ms > Longest.Ms ) Longest = (ms, what);
	}

	/// <summary>The ground's height at a place, if its zone is loaded.</summary>
	public float? HeightAt( Vector3 at )
	{
		foreach ( var zone in _zones.Values )
			if ( zone.Ready && zone.Data.HeightAt( at ) is { } height ) return height;
		return null;
	}

	protected override void OnDestroy()
	{
		foreach ( var zone in _zones.Values.ToList() ) Unload( zone );
	}
}
