using System.Diagnostics;
using System.Threading.Tasks;
using Sandbox.Mounting;

namespace RedFaction;

/// <summary>
/// A game's map round a viewer (Guerrilla's campaign, Armageddon's plan): zones load and unload as it moves. Files are read and unpacked on
/// other threads; what must be made on the main thread is made a little each frame.
/// </summary>
public sealed partial class WorldStreamer : Component
{
	/// <summary>The width of a zone in s&amp;box's units: the game's, see <see cref="Edition"/>.</summary>
	public static float ZoneSize => Edition.ZoneSize;

	/// <summary>Whose surroundings are loaded; the scene's camera if not set.</summary>
	[Property] public GameObject Viewer { get; set; }
	/// <summary>How far zones are loaded and kept, and how far buildings and rocks are solid, in metres.</summary>
	[Property] public float LoadWithin { get; set; } = 400f;
	[Property] public float KeepWithin { get; set; } = 550f;
	[Property] public float SolidWithin { get; set; } = 90f;
	/// <summary>How far loose props move, in metres: less than what they lie on is solid.</summary>
	[Property] public float LooseWithin { get; set; } = 45f;
	/// <summary>How far the ground is drawn in detail, in metres: past 320 it draws itself in the colours it has far off.</summary>
	[Property] public float DetailWithin { get; set; } = 340f;
	/// <summary>How far grass and small rocks are kept, in metres: all of them have faded out by 64.</summary>
	[Property] public float GrowthWithin { get; set; } = 80f;
	/// <summary>How much of each frame may go on making things, in milliseconds.</summary>
	[Property] public float Budget { get; set; } = 3f;
	/// <summary>
	/// The world's gravity, in metres a second each second, set on the scene as it starts; 0 leaves the scene's. Guerrilla's 9.8, as its
	/// player, vehicles and projectiles fall (GuerrillaPlayer.Gravity, VehicleDynamics.Gravity, weapons' gravity); its Havok world's own
	/// value wasn't read. Ours: s&box's is 850 in/s² (21.6 m/s²), and what fell by it, a building's parts, props, crates, fell at twice
	/// that and a blast threw them half as far.
	/// </summary>
	[Property] public float Gravity { get; set; } = 9.8f;
	/// <summary>Whether buildings are only drawn whole and never break (Armageddon's have no pieces yet): they are then solid as rocks are, if their model is.</summary>
	[Property] public bool WholeBuildings { get; set; }

	/// <summary>
	/// What the game adds to a loose prop the world makes, before its body (Guerrilla's people push them); what it gives back is told what the
	/// prop is of, once that is known. Nothing, if it isn't set.
	/// </summary>
	public static Func<GameObject, ZoneData.Thing, IWorldSurface> LooseProp { get; set; }

	/// <summary>
	/// A rock that breaks as buildings do, which the game cuts into pieces itself (Guerrilla's never break): its pieces and what each is drawn with.
	/// No task: the rock is solid as its model is. A task that gives nothing: the same, once it has.
	/// </summary>
	public static Func<ZoneData.Thing, Task<(PieceFile File, Func<string, Model> Models)?>> RockPieces { get; set; }
	/// <summary>Ours (the test game's voxel terrain): whether something else draws a zone's ground and makes it solid, so the world doesn't.</summary>
	public static Func<WorldStreamer, string, bool> GroundReplaced { get; set; }
	/// <summary>Ours: the ground's height at a place in a zone once something else changed it, from the height its file has there.</summary>
	public static Func<WorldStreamer, string, Vector3, float, float> GroundLowered { get; set; }

	public int ZonesLoaded => _zones.Count( x => x.Value.Ready );
	public int ThingsDrawn { get; private set; }
	public int Growths => _zones.Values.Sum( x => x.Growth.Count( g => g is not null ) );
	public int Solid => _zones.Values.Sum( x => x.Solid.Count );
	public int Loose => _zones.Values.Sum( x => x.Loose.Count );
	public int Waiting => _zones.Values.Sum( x => x.Next < x.Order.Count ? x.Order.Count - x.Next : 0 );
	public int Failed { get; private set; }

	/// <summary>The longest single thing made on the main thread since it was last read, and what it was.</summary>
	public (double Ms, string What) Longest;

	sealed class Zone
	{
		public string Name;
		public ZoneData Data;
		public bool Ready, Loading;
		/// <summary>When it failed to load, if it did: it is loaded again after <see cref="RetryAfter"/>.</summary>
		public float? FailedAt;
		public readonly Dictionary<int, SceneObject> Drawn = new();
		public readonly Dictionary<int, GameObject> Loose = new();
		public readonly SceneObject[] Ground = new SceneObject[9];
		/// <summary>When one of its ninths was last drawn anew.</summary>
		public float GroundChanged = float.MinValue;
		public readonly bool[] Detailed = new bool[9];
		public readonly Model[] Detail = new Model[9];
		public readonly bool[] Asked = new bool[9];
		public readonly PhysicsBody[] Bodies = new PhysicsBody[9];
		public readonly SceneObject[] Growth = new SceneObject[9];
		public readonly bool[] GrowthAsked = new bool[9];
		public List<int> Order = new();
		public int Next;
		public readonly Dictionary<int, PhysicsBody> Solid = new();
		public readonly Dictionary<int, WorldBuilding> Buildings = new();
		/// <summary>What holds up its buildings' pieces (ZoneLinks), what each building holds up, and its things' numbers, all by handle (not uid: many share one).</summary>
		public Dictionary<uint, List<ZoneLinks.Link>> Links = new();
		/// <summary>What its buildings are in gameplay_properties.xtbl, by handle.</summary>
		public Dictionary<uint, string> Uses = new();
		/// <summary>The pieces its buildings hold on to the world by (ZoneLinks.Anchors), by handle.</summary>
		public Dictionary<uint, int[]> Anchors = new();
		/// <summary>The shape cutters that reach its buildings (ZoneShapeCutters), by handle: those are in parts from the start.</summary>
		public Dictionary<uint, List<ZoneShapeCutters.Cutter>> Cutters = new();
		/// <summary>Its hinges (ZoneJoints), and the handles of what hangs on them.</summary>
		public List<ZoneJoints.Hinge> Hinges = new();
		public HashSet<uint> Hung = new();
		public readonly Dictionary<uint, List<uint>> Holds = new();
		public readonly Dictionary<uint, int> Index = new();
		public readonly HashSet<int> Reading = new();
		/// <summary>Props that were fixed and were knocked loose; things that are gone. Both while the zone is loaded.</summary>
		public readonly HashSet<int> Freed = new(), Gone = new();
		/// <summary>The piece each fixed prop stands on, once that was looked at; null if nothing of a building holds it (<see cref="StandsOn"/>).</summary>
		public readonly Dictionary<int, (string Zone, int Index, int Piece)?> Under = new();
		/// <summary>The loose props that aren't where the file has them, and where they are.</summary>
		public readonly Dictionary<int, Transform> Moved = new();

		/// <summary>Its things' lod_off_distance (<see cref="LodOffsOf"/>), once worked out.</summary>
		public float[] LodOffs;

		public Transform PlaceOf( int index ) => Moved.TryGetValue( index, out var place ) ? place : Data.Things[index].Place;
	}

	readonly Dictionary<string, Zone> _zones = new();
	readonly Dictionary<string, Model> _models = new();
	/// <summary>The whole map's ground as seen from afar: a zone's is hidden while its own is loaded.</summary>
	readonly Dictionary<string, SceneObject> _far = new();
	/// <summary>The zones' landmarks (8, the tallest things seen from afar), shown and hidden with their zone's far ground.</summary>
	readonly Dictionary<string, SceneObject> _landmarks = new();
	/// <summary>Guerrilla draws its landmarks only from its far clip less 20 m out (455 m), behind all else: never close by.</summary>
	const float LandmarksFrom = 455;
	List<(string Name, Vector3 Corner)> _map;
	BaseGameMount _kept;

	/// <summary>
	/// The mount, asked of s&amp;box again once the one kept is no longer mounted. Ours: the editor can mount it anew during Play;
	/// the one kept then had no files (IsMounted false, no resources) and every zone read after it failed, leaving zones without ground.
	/// </summary>
	BaseGameMount Mount
	{
		get => _kept is null or { IsMounted: true } ? _kept : _kept = Sandbox.Mounting.Directory.Get( Edition.Ident ) ?? _kept;
		set => _kept = value;
	}

	/// <summary>Seconds before a zone that failed to load is loaded again. Ours.</summary>
	const float RetryAfter = 5;
	int _reading;

	protected override void OnStart()
	{
		if ( Gravity > 0 ) Scene.PhysicsWorld.Gravity = Vector3.Down * Gravity * 39.37f;
		_ = Start();
	}

	async Task Start()
	{
		Mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( Mount?.GetByPath( $"mount://{Edition.Ident}/zones.txt" ) is not { } loader || await loader.GetOrCreate() is not string text ) return;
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
		Slow.Tell();
		if ( _map is null ) return;
		var at = Where;
		var watch = Stopwatch.StartNew();

		foreach ( var (name, corner) in _map )
		{
			float away = DistanceTo( corner, at ) / 39.37f;
			if ( away < LoadWithin && !_zones.ContainsKey( name ) ) _ = Load( _zones[name] = new Zone { Name = name, Loading = true } );
			else if ( away > KeepWithin && _zones.TryGetValue( name, out var zone ) && !zone.Loading )
				using ( Slow.Time( "unloading" ) ) Unload( zone );
			else if ( _zones.TryGetValue( name, out var failed ) && failed.FailedAt is { } when && Time.Now - when > RetryAfter )
				Unload( failed );
		}

		foreach ( var zone in _zones.Values.Where( x => x.Ready ).OrderBy( x => DistanceTo( x.Data.Corner, at ) ).ToList() )
		{
			bool on;
			using ( Slow.Time( "ground" ) ) on = DrawGround( zone, at, watch );
			if ( !on ) break;
			using ( Slow.Time( "things" ) ) on = DrawThings( zone, watch );
			if ( !on ) break;
			using ( Slow.Time( "solid" ) ) on = MakeSolid( zone, at, watch );
			if ( !on ) break;
			using ( Slow.Time( "loose" ) ) on = MakeLoose( zone, at, watch );
			if ( !on ) break;
		}
		UpdateBuildings( at );
		using ( Slow.Time( "joints" ) ) UpdateJoints();
		using ( Slow.Time( "far" ) ) DrawFar( at, watch );
		using ( Slow.Time( "far clip" ) ) ClipFar();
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
			var loader = Mount.GetByPath( $"mount://{Edition.Ident}/zones/{zone.Name}.zone" );
			zone.Data = await GameTask.RunInThreadAsync( async () => new ZoneData( (byte[])await loader.GetOrCreate() ) );
			if ( Mount.GetByPath( $"mount://{Edition.Ident}/zones/{zone.Name}.objects" ) is { } listing )
				(zone.Links, zone.Uses, zone.Anchors, zone.Cutters, zone.Hinges) = await GameTask.RunInThreadAsync( async () =>
					await listing.GetOrCreate() is string text
						? (ZoneLinks.Read( text ), ZoneLinks.Uses( text ), ZoneLinks.Anchors( text ), Edition.IsArmageddon ? new() : ZoneShapeCutters.Read( text ),
							Edition.IsArmageddon ? new() : ZoneJoints.Read( text ))
						: (new(), new(), new(), new(), new()) );
			foreach ( var hinge in zone.Hinges )
				if ( !zone.Anchors.ContainsKey( hinge.Child ) ) zone.Hung.Add( hinge.Child );
			await GameTask.MainThread();
			if ( !this.IsValid() ) return;
			for ( int n = 0; n < zone.Data.Things.Count; n++ )
				if ( zone.Data.Things[n].Handle != 0 ) zone.Index.TryAdd( zone.Data.Things[n].Handle, n );
			foreach ( var (held, links) in zone.Links )
				foreach ( var link in links )
				{
					if ( !zone.Holds.TryGetValue( link.By, out var holds ) ) zone.Holds[link.By] = holds = new();
					if ( !holds.Contains( held ) ) holds.Add( held );
				}
			var at = Where;
			using var slow = Slow.Time( "zone order" );
			// The nearest first
			zone.Order = Enumerable.Range( 0, zone.Data.Things.Count ).OrderBy( x => zone.Data.Things[x].Place.Position.DistanceSquared( at ) ).ToList();
			zone.Ready = true;
		}
		catch ( Exception e )
		{
			Failed++;
			zone.FailedAt = Time.Now;
			Log.Warning( $"{zone.Name}: {e.Message}" );
		}
		finally
		{
			zone.Loading = false;
		}
	}

	void Unload( Zone zone )
	{
		RemoveJoints( zone );
		foreach ( var drawn in zone.Drawn.Values ) drawn.Delete();
		foreach ( var loose in zone.Loose.Values ) loose.Destroy();
		foreach ( var ground in zone.Ground ) ground?.Delete();
		foreach ( var growth in zone.Growth ) growth?.Delete();
		foreach ( var body in zone.Bodies ) body?.Remove();
		foreach ( var building in zone.Buildings.Values ) building.Remove();
		foreach ( var solid in zone.Solid.Values )
		{
			if ( solid.IsValid() ) solid.Remove();
			if ( solid is not null ) _rocks.Remove( solid );
		}
		_zones.Remove( zone.Name );
	}

	/// <summary>The zone's ninths, in detail near the viewer, and their collision. False once the frame's time is up.</summary>
	bool DrawGround( Zone zone, Vector3 at, Stopwatch watch )
	{
		float size = ZoneSize / 3;
		bool replaced = GroundReplaced?.Invoke( this, zone.Name ) ?? false;
		for ( int n = 0; n < 9; n++ )
		{
			// A ninth's column is along Guerrilla's x, which is s&box's -y
			var corner = zone.Data.Corner + new Vector3( n / 3 * size, (2 - n % 3) * size, 0 );
			float x = MathF.Max( 0, MathF.Max( corner.x - at.x, at.x - corner.x - size ) ), y = MathF.Max( 0, MathF.Max( corner.y - at.y, at.y - corner.y - size ) );
			float away = MathF.Sqrt( x * x + y * y ) / 39.37f;
			bool detailed = away < DetailWithin;
			if ( detailed && zone.Detail[n] is null )
			{
				if ( !zone.Asked[n] ) _ = ReadGround( zone, n );
				detailed = false;
			}
			if ( (zone.Ground[n] is null || zone.Detailed[n] != detailed) && (detailed || BuiltAhead( FarPath( zone, n ), zone.Name )) )
				MakeGround( zone, n, detailed );
			if ( zone.Ground[n] is not null ) zone.Ground[n].RenderingEnabled = !replaced;
			if ( zone.Bodies[n] is null && (away < SolidWithin || WantedGround( corner, size )) && !replaced && zone.Detail[n]?.Physics is { } physics )
				MakeGroundSolid( zone, n, physics );
			else if ( zone.Bodies[n] is not null && (away > SolidWithin * 1.4f && !WantedGround( corner, size ) || replaced) )
			{
				zone.Bodies[n].Remove();
				zone.Bodies[n] = null;
			}
			if ( away < GrowthWithin && !zone.GrowthAsked[n] ) _ = Grow( zone, n );
			else if ( away > GrowthWithin * 1.4f && zone.Growth[n] is not null )
			{
				zone.Growth[n].Delete();
				zone.Growth[n] = null;
				zone.GrowthAsked[n] = false;
			}
			// What replaces the ground draws the grass on it too
			if ( zone.Growth[n] is not null ) zone.Growth[n].RenderingEnabled = !replaced;
			if ( watch.Elapsed.TotalMilliseconds > Budget ) return false;
		}
		return true;
	}

	static string FarPath( Zone zone, int ninth ) => $"mount://{Edition.Ident}/zones/{zone.Name}.vmdl/far_{ninth}.vmdl";

	/// <summary>A ninth's ground drawn, near or far. Its own method, as the ones below: DrawGround's loop makes no closure each frame.</summary>
	void MakeGround( Zone zone, int index, bool detailed ) => Make( $"{zone.Name} ground {index}", () =>
	{
		var model = detailed ? zone.Detail[index] : Model.Load( FarPath( zone, index ) );
		var old = zone.Ground[index];
		zone.Ground[index] = new SceneObject( Scene.SceneWorld, model, new Transform( zone.Data.Corner ) );
		zone.Detailed[index] = detailed;
		zone.GroundChanged = Time.Now;
		if ( old is not null ) _ = DeleteLater( old );
	} );

	void MakeGroundSolid( Zone zone, int index, PhysicsGroupDescription physics ) => Make( $"{zone.Name} ground {index} collision", () =>
	{
		zone.Bodies[index] = NewBody( new Transform( zone.Data.Corner ) );
		foreach ( var part in physics.Parts )
			foreach ( var mesh in part.Meshes ) zone.Bodies[index].AddShape( mesh, global::Transform.Zero, false, false );
	} );

	/// <summary>A ninth's grass and small rocks. Most have none.</summary>
	async Task Grow( Zone zone, int number )
	{
		zone.GrowthAsked[number] = true;
		var loader = Mount.GetByPath( $"mount://{Edition.Ident}/ground/{zone.Name}_{number}.vmdl/undergrowth.vmdl" );
		if ( loader is null ) return;
		var model = await Model.LoadAsync( loader.Path );
		if ( !this.IsValid() || !_zones.ContainsValue( zone ) || model is null || model.IsError || model.MeshCount == 0 || zone.Growth[number] is not null ) return;
		using var slow = Slow.Time( "undergrowth" );
		Make( $"{zone.Name} undergrowth {number}", () =>
		{
			zone.Growth[number] = new SceneObject( Scene.SceneWorld, model, new Transform( zone.Data.Corner ) );
			zone.Growth[number].Flags.CastShadows = false;
		} );
	}

	async Task ReadGround( Zone zone, int number )
	{
		zone.Asked[number] = true;
		var loader = Mount.GetByPath( $"mount://{Edition.Ident}/ground/{zone.Name}_{number}.vmdl" );
		if ( loader is null ) return;
		try
		{
			if ( loader is GeoMod.Guerrilla.IMadeAhead ahead ) await GameTask.RunInThreadAsync( () => ahead.MakeAhead() );
		}
		catch ( Exception e ) { Log.Warning( $"{loader.Path}: {e.Message}" ); }
		await GameTask.MainThread();
		if ( !this.IsValid() ) return;
		var model = await Model.LoadAsync( loader.Path );
		if ( model is not null && !model.IsError ) zone.Detail[number] = model;
		else Failed++;
	}

	/// <summary>
	/// How long, in seconds, what a new piece of ground takes the place of stays: a model made at run time draws nothing until
	/// its mesh is on the GPU, a few frames after something first draws it, and the sky showed through meanwhile.
	/// </summary>
	const float ShowFor = 1;

	static async Task DeleteLater( SceneObject old )
	{
		await GameTask.DelaySeconds( ShowFor );
		if ( old.IsValid() ) old.Delete();
	}

	readonly HashSet<string> _built = new(), _building = new();

	/// <summary>
	/// Has a far ground's mesh read on another thread and its material made here, so that making its model here after takes
	/// little time: doing all of it here took 35-75 ms a zone. Models and materials can only be made on the main thread. A few
	/// at once. True once it is, or once it failed there: it is then all done here, as before.
	/// </summary>
	bool BuiltAhead( string path, string zone )
	{
		if ( _built.Contains( path ) ) return true;
		if ( _building.Contains( path ) || _building.Count >= 4 ) return false;
		// Its textures first: read here, they took 50-60 ms a zone
		if ( Mount is GeoMod.Guerrilla.GuerrillaMount reads && !_farTexturesRead.Contains( zone ) )
		{
			if ( _farTexturesReading.Count < 4 && _farTexturesReading.Add( zone ) ) _ = ReadFarTextures( reads, zone );
			return false;
		}
		_building.Add( path );
		if ( Mount is GeoMod.Guerrilla.GuerrillaMount guerrilla )
			using ( Slow.Time( "far material" ) ) guerrilla.FarGroundMaterial( zone );
		else if ( Mount is GeoMod.Armageddon.ArmageddonMount armageddon )
			using ( Slow.Time( "far material" ) ) armageddon.FarGroundMaterial( zone );
		_ = BuildAhead( path );
		return false;
	}

	readonly HashSet<string> _farTexturesRead = new(), _farTexturesReading = new();

	async Task ReadFarTextures( GeoMod.Guerrilla.GuerrillaMount mount, string zone )
	{
		try
		{
			await GameTask.RunInThreadAsync( () => mount.ReadFarTexturesAhead( zone ) );
		}
		catch ( Exception e ) { Log.Warning( $"{zone}: {e.Message}" ); }
		await GameTask.MainThread();
		_farTexturesReading.Remove( zone );
		_farTexturesRead.Add( zone );
	}

	async Task BuildAhead( string path )
	{
		var loader = Mount.GetByPath( path );
		try
		{
			if ( loader is GeoMod.Guerrilla.IMadeAhead ahead ) await GameTask.RunInThreadAsync( () => ahead.MakeAhead() );
		}
		catch ( Exception e ) { Log.Warning( $"{path}: {e.Message}" ); }
		await GameTask.MainThread();
		_building.Remove( path );
		_built.Add( path );
	}

	float _hullsAt = float.MinValue;
	double _hullsSpent;

	/// <summary>The rest of the map, nearest first.</summary>
	void DrawFar( Vector3 at, Stopwatch watch )
	{
		// Nearest first, in a list kept from frame to frame
		_byDistance.Clear();
		_byDistance.AddRange( _map );
		_byDistance.Sort( ( a, b ) => DistanceTo( a.Corner, at ).CompareTo( DistanceTo( b.Corner, at ) ) );
		foreach ( var (name, corner) in _byDistance )
		{
			bool hidden = _zones.TryGetValue( name, out var zone ) && zone.Ready && zone.Ground.All( x => x is not null ) && Time.Now - zone.GroundChanged > ShowFor;
			if ( _far.TryGetValue( name, out var far ) )
			{
				if ( far is not null ) far.RenderingEnabled = !hidden;
				if ( _landmarks.GetValueOrDefault( name ) is { } landmark ) landmark.RenderingEnabled = LandmarkShown( landmark, hidden, at );
				continue;
			}
			// A loaded zone's landmark is drawn as well past the far clip (ClipFar), so it is made too
			if ( hidden && !FarClips || watch.Elapsed.TotalMilliseconds > Budget || !BuiltAhead( $"mount://{Edition.Ident}/zones/{name}.vmdl", name ) ) continue;
			MakeFar( name, corner );
		}
	}

	readonly List<(string Name, Vector3 Corner)> _byDistance = new();

	/// <summary>A zone drawn far off, and its landmarks. Its own method, so the loop that asks for it makes no closure for each zone each frame.</summary>
	void MakeFar( string name, Vector3 corner ) => Make( name + " far", () =>
	{
		var model = Model.Load( $"mount://{Edition.Ident}/zones/{name}.vmdl" );
		_far[name] = model is null || model.IsError ? null : new SceneObject( Scene.SceneWorld, model, new Transform( corner ) ) { RenderingEnabled = false };
		if ( Mount.GetByPath( $"mount://{Edition.Ident}/landmarks/{name}.vmdl" ) is not null && Model.Load( $"mount://{Edition.Ident}/landmarks/{name}.vmdl" ) is { IsError: false } landmark )
			_landmarks[name] = new SceneObject( Scene.SceneWorld, landmark, new Transform( corner ) ) { RenderingEnabled = false };
	} );

	/// <summary>Whether all of a box is more than so many metres from a place.</summary>
	static bool FarFrom( BBox box, Vector3 at, float metres )
	{
		var nearest = new Vector3( at.x.Clamp( box.Mins.x, box.Maxs.x ), at.y.Clamp( box.Mins.y, box.Maxs.y ), at.z.Clamp( box.Mins.z, box.Maxs.z ) );
		return nearest.Distance( at ) > metres * 39.37f;
	}

	bool DrawThings( Zone zone, Stopwatch watch )
	{
		while ( zone.Next < zone.Order.Count )
		{
			int index = zone.Order[zone.Next];
			var thing = zone.Data.Things[index];
			var path = PathOf( thing );
			if ( !_models.ContainsKey( path ) && !Read( thing, path ) ) return true;  // being read on another thread: the rest waits
			if ( zone.Buildings.ContainsKey( index ) && zone.Buildings[index].Broken || IsBroken( zone, index ) || IsCut( zone, thing ) )
			{
				if ( !zone.Solid.ContainsKey( index ) && zone.Reading.Add( index ) ) _ = Solidify( zone, index, thing );
				zone.Next++;
				continue;
			}

			using ( Slow.Time( thing.Rock ? "rocks drawn" : "buildings drawn" ) ) DrawWhole( zone, index, thing );
			zone.Next++;
			if ( watch.Elapsed.TotalMilliseconds > Budget ) return false;
		}
		return true;
	}

	/// <summary>A zone's thing drawn whole, with its own model.</summary>
	void DrawWhole( Zone zone, int index, ZoneData.Thing thing )
	{
		var path = PathOf( thing );
		Make( thing.Name, () =>
		{
			if ( !_models.TryGetValue( path, out var model ) || model is null ) model = _models[path] = Model.Load( path );
			if ( model is not null && !model.IsError ) zone.Drawn[index] = new SceneObject( Scene.SceneWorld, model, thing.Place );
			else Failed++;
		} );
	}

	/// <summary>The model a zone's thing is drawn with: a rock's, or a building's whole object.</summary>
	static string PathOf( ZoneData.Thing thing ) => thing.Rock ? $"mount://{Edition.Ident}/rocks/{thing.Name}.vmdl" : $"mount://{Edition.Ident}/buildings/{thing.Name}.vmdl/object_{thing.Uid}.vmdl";

	readonly HashSet<string> _read = new(), _beingRead = new();

	/// <summary>Has a building's file read and unpacked on another thread first. True once it is.</summary>
	bool Read( ZoneData.Thing thing, string path )
	{
		if ( thing.Rock || WholeBuildings || _read.Contains( thing.Name ) ) return true;
		if ( _beingRead.Contains( thing.Name ) || _reading >= 4 ) return false;
		_beingRead.Add( thing.Name );
		_reading++;
		_ = ReadAhead( thing.Name, thing.Uid );
		return false;
	}

	async Task ReadAhead( string name, uint uid )
	{
		var loader = Mount.GetByPath( $"mount://{Edition.Ident}/buildings/{name}.vmdl/object_{uid}.pieces" );
		// Its textures apart: what stands on it waits for its pieces
		var textures = Mount.GetByPath( $"mount://{Edition.Ident}/buildings/{name}.vmdl/textures.txt" );
		try
		{
			if ( loader is not null ) await GameTask.RunInThreadAsync( async () => { await loader.GetOrCreate(); } );
			if ( textures is not null ) await GameTask.RunInThreadAsync( async () => { await textures.GetOrCreate(); } );
		}
		catch ( Exception e ) { Log.Warning( $"{name}: {e.Message}" ); }
		await GameTask.MainThread();
		_reading--;
		_beingRead.Remove( name );
		_read.Add( name );
	}

	/// <summary>Collision for the buildings and rocks near the viewer or a shot (<see cref="Ahead"/>), and none for those far away again.</summary>
	bool MakeSolid( Zone zone, Vector3 at, Stopwatch watch )
	{
		float near = SolidWithin * 39.37f, far = near * 1.4f;
		_unsolid.Clear();
		foreach ( var (index, _) in zone.Solid )
		{
			if ( zone.Data.Things[index].Place.Position.Distance( at ) < far || Wanted( zone, index ) ) continue;
			// What is in parts stays as it is while its zone does
			if ( zone.Buildings.TryGetValue( index, out var building ) && building.Structure.Touched ) continue;
			_unsolid.Add( index );
		}
		foreach ( int index in _unsolid )
		{
			if ( zone.Buildings.Remove( index, out var building ) ) building.Remove();
			if ( zone.Solid.Remove( index, out var body ) && body.IsValid() ) body.Remove();
			if ( body is not null ) _rocks.Remove( body );
		}
		for ( int n = 0; n < zone.Data.Things.Count; n++ )
		{
			var thing = zone.Data.Things[n];
			if ( zone.Solid.ContainsKey( n ) || zone.Reading.Contains( n ) || thing.Prop is { Loose: true } || zone.Freed.Contains( n ) || zone.Gone.Contains( n ) || thing.Place.Position.Distance( at ) > near && !Wanted( zone, n ) ) continue;
			if ( thing.Rock && !WholeBuildings && RockPieces?.Invoke( thing ) is { } pieces )
			{
				zone.Reading.Add( n );
				_ = Solidify( zone, n, thing, pieces );
			}
			// Rocks, and buildings drawn whole, are solid as their model is
			else if ( thing.Rock || WholeBuildings )
			{
				if ( !_models.TryGetValue( PathOf( thing ), out var model ) || model?.Physics is null ) continue;
				MakeWhole( zone, n, thing, model );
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

	readonly List<int> _unsolid = new();

	/// <summary>A rock, or a building drawn whole, solid as its model is. Its own method, so MakeSolid's loop over a zone's things makes no closures.</summary>
	void MakeWhole( Zone zone, int index, ZoneData.Thing thing, Model model ) => Make( thing.Name + " collision", () =>
	{
		var body = NewBody( thing.Place );
		foreach ( var part in model.Physics.Parts )
			foreach ( var mesh in part.Meshes ) body.AddShape( mesh, global::Transform.Zero, false, false );
		zone.Solid[index] = body;
		if ( thing.Rock ) _rocks.Add( body );
	} );

	/// <summary>The bodies of the rocks solid whole, of <see cref="RockMaterial"/>.</summary>
	readonly HashSet<PhysicsBody> _rocks = new();

	/// <summary>
	/// What a rock is of: Guerrilla's rocks (the terrain's stitch pieces) are all Stone-Indestructo, which counts as stone
	/// (terrain_instantiate_stitch_physics RM 0x91B2C3 gives their bodies it and its EffectMaterial, 0x91B2DE). What a shot hits is of
	/// what its body is: obj_zone::get_effect_material (0xA71780) reads the layer map only for the ground's body, and another's own
	/// material (havok_get_property 4, 0xA718BC). Null where the game has none such.
	/// </summary>
	static string RockMaterial => HitEffectLists.Now?.OfPhysical( "Stone-Indestructo" );

	/// <summary>Physics for the loose props near the viewer, once what they lie on is solid; those far away again stay where they are.</summary>
	bool MakeLoose( Zone zone, Vector3 at, Stopwatch watch )
	{
		float near = LooseWithin * 39.37f, far = near * 1.4f;
		foreach ( var (index, prop) in zone.Loose.ToList() )
		{
			if ( prop.IsValid() )
			{
				if ( prop.WorldPosition.Distance( at ) < far ) continue;
				zone.Moved[index] = prop.WorldTransform;
				prop.Destroy();
				if ( zone.Drawn.TryGetValue( index, out var drawn ) )
				{
					drawn.Transform = zone.Moved[index];
					drawn.RenderingEnabled = true;
				}
			}
			zone.Loose.Remove( index );
		}
		for ( int n = 0; n < zone.Data.Things.Count; n++ )
		{
			var thing = zone.Data.Things[n];
			if ( thing.Prop is null || !thing.Prop.Loose && !zone.Freed.Contains( n ) || zone.Gone.Contains( n ) || zone.Loose.ContainsKey( n ) || !zone.Drawn.TryGetValue( n, out var drawn ) ) continue;
			var place = zone.PlaceOf( n );
			if ( place.Position.Distance( at ) > near || drawn.Model.Physics is not { } physics || physics.Parts.Count == 0 || !Settled( place.Position ) ) continue;
			Free( zone, n, drawn );
			if ( watch.Elapsed.TotalMilliseconds > Budget ) return false;
		}
		return true;
	}

	/// <summary>A loose prop is made to move, where it is now.</summary>
	void Free( Zone zone, int index, SceneObject drawn )
	{
		var thing = zone.Data.Things[index];
		Make( thing.Name + " loose", () =>
		{
			zone.Loose[index] = NewProp( thing, zone.PlaceOf( index ), drawn.Model );
			drawn.RenderingEnabled = false;
		} );
	}

	/// <summary>Whether all there is round a place is solid by now.</summary>
	bool Settled( Vector3 place )
	{
		float size = ZoneSize / 3, round = 30 * 39.37f;
		foreach ( var zone in _zones.Values )
		{
			if ( DistanceTo( zone.Data?.Corner ?? CornerOf( zone.Name ), place ) > round ) continue;
			if ( !zone.Ready || zone.Reading.Count > 0 || zone.Next < zone.Order.Count ) return false;
			// Ground drawn and made solid by something else (GroundReplaced) has no bodies of ours to wait for
			if ( GroundReplaced?.Invoke( this, zone.Name ) ?? false ) continue;
			for ( int n = 0; n < 9; n++ )
			{
				float x = place.x - zone.Data.Corner.x - n / 3 * size, y = place.y - zone.Data.Corner.y - (2 - n % 3) * size;
				if ( zone.Bodies[n] is null && x >= 0 && y >= 0 && x < size && y < size ) return false;
			}
		}
		return true;
	}

	Vector3 CornerOf( string name ) => _map.First( x => x.Name == name ).Corner;

	GameObject NewProp( ZoneData.Thing thing, Transform place, Model model )
	{
		var made = new GameObject( true, thing.Name );
		made.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		made.Tags.Add( "rfgtest" );
		made.WorldTransform = place;
		made.AddComponent<ModelRenderer>().Model = model;
		var collider = made.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Friction = thing.Prop.Friction;
		collider.Elasticity = thing.Prop.Bounce;
		if ( LooseProp?.Invoke( made, thing ) is { } surfaced ) _ = FindSurface( surfaced, thing );
		var body = made.AddComponent<Rigidbody>();
		body.MassOverride = thing.Prop.Mass;
		body.LinearDamping = thing.Prop.Damping;
		body.AngularDamping = thing.Prop.TurnDamping;
		return made;
	}

	async Task FindSurface( IWorldSurface prop, ZoneData.Thing thing )
	{
		// Its pieces tell what it is of; one without any, its kind does
		if ( (await HitEffectLists.Read()).ThingOf( thing.Kind )?.Material is { } material && prop.IsValid() ) prop.Surface = (material, null);
		var loader = Mount.GetByPath( $"mount://{Edition.Ident}/buildings/{thing.Name}.vmdl/object_{thing.Uid}.pieces" );
		if ( loader is null ) return;
		var file = await GameTask.RunInThreadAsync( async () => await loader.GetOrCreate() is byte[] bytes ? new PieceFile( bytes ) : null );
		await GameTask.MainThread();
		if ( prop.IsValid() && file?.Pieces.FirstOrDefault() is { } piece ) prop.Surface = (piece.Material, piece.Shape);
	}

	/// <param name="rock">A rock's pieces, from <see cref="RockPieces"/>.</param>
	async Task Solidify( Zone zone, int index, ZoneData.Thing thing, Task<(PieceFile File, Func<string, Model> Models)?> rock = null )
	{
		PieceFile file = null;
		Func<string, Model> models = null;
		try
		{
			if ( thing.Rock ) (file, models) = await (rock ?? RockPieces?.Invoke( thing ) ?? Task.FromResult<(PieceFile, Func<string, Model>)?>( null )) ?? default;
			else if ( Mount.GetByPath( $"mount://{Edition.Ident}/buildings/{thing.Name}.vmdl/object_{thing.Uid}.pieces" ) is { } loader )
				file = await GameTask.RunInThreadAsync( async () => await loader.GetOrCreate() is byte[] bytes ? new PieceFile( bytes ) : null );
		}
		catch ( Exception e ) { Log.Warning( $"{thing.Name}: {e.Message}" ); }
		await GameTask.MainThread();
		if ( !this.IsValid() || !_zones.ContainsValue( zone ) ) return;
		// A rock that isn't cut is solid as its model is, when that is there
		if ( thing.Rock && file is null )
		{
			if ( _models.TryGetValue( PathOf( thing ), out var model ) && model?.Physics is not null )
			{
				var whole = NewBody( thing.Place );
				foreach ( var part in model.Physics.Parts )
					foreach ( var mesh in part.Meshes ) whole.AddShape( mesh, global::Transform.Zero, false, false );
				zone.Solid[index] = whole;
				_rocks.Add( whole );
			}
			zone.Reading.Remove( index );
			return;
		}
		// A building to cut whose pieces couldn't be read is drawn whole, as one that isn't cut
		if ( IsCut( zone, thing ) && file is not { Pieces.Count: > 0 } && !IsBroken( zone, index ) )
		{
			zone.Cutters.Remove( thing.Handle );
			DrawWhole( zone, index, thing );
		}
		var slow = Slow.Time( "solidify" );
		var body = NewBody( thing.Place );
		if ( !_structures.TryGetValue( (zone.Name, index), out var structure ) )
		{
			structure = new Structure( file ?? PieceFile.None, box => OnGround( box.Transform( thing.Place ) ), AnchorsOf( zone, thing, file ) );
			Tie( zone, thing, structure );
			// Guerrilla's pre-made damage: cut once, and kept as what was broken is
			if ( IsCut( zone, thing ) )
			{
				ZoneShapeCutters.Apply( structure, thing.Place, zone.Cutters[thing.Handle] );
				_structures[(zone.Name, index)] = structure;
			}
			else if ( !thing.Rock ) structure.StandsAsLoaded();
		}
		var building = new WorldBuilding( Scene, structure, thing.Name, thing.Uid, thing.Place, body, _held )
		{
			Crowded = () => Crowded,
			Lying = LooseIn,
			Kind = thing.Kind,
			Thing = thing,
			Models = models,
			Sturdy = thing.Rock,
			Use = zone.Uses.GetValueOrDefault( thing.Handle ),
			Hangs = Hangs( zone, thing ),
			CameLoose = Loosened,
			OnJoint = Joined,
			Breaks = () =>
			{
				_structures[(zone.Name, index)] = structure;
				if ( zone.Drawn.Remove( index, out var whole ) ) whole.Delete();
			},
			Fell = () => Shake( zone, thing.Handle )
		};
		slow.Dispose();
		building.Lost = LetGo;
		// A few hundred hulls a frame
		for ( int n = 0; file is not null && n < file.Pieces.Count; n++ )
		{
			// All buildings becoming solid share the frame's time: each of 100 at once had its own before
			if ( _hullsAt != Time.Now ) (_hullsAt, _hullsSpent) = (Time.Now, 0);
			var watch = Stopwatch.StartNew();
			using ( Slow.Time( "hulls" ) )
				for ( ; n < file.Pieces.Count && _hullsSpent + watch.Elapsed.TotalMilliseconds < Budget / 2; n++ )
					building.AddShapes( n );
			_hullsSpent += watch.Elapsed.TotalMilliseconds;
			n--;
			Note( watch.Elapsed.TotalMilliseconds, thing.Name + " hulls" );
			if ( n + 1 < file.Pieces.Count ) await GameTask.DelaySeconds( 0.005f );
			if ( !this.IsValid() || !_zones.ContainsValue( zone ) ) { building.Remove(); return; }
		}
		zone.Solid[index] = body;
		zone.Buildings[index] = building;
		zone.Reading.Remove( index );
		if ( IsBroken( zone, index ) ) _ = building.Restore();
		// What held it up may have fallen before it was solid
		structure.Recheck();
		building.Settle();
	}

	/// <summary>Ties a building's pieces to the pieces of the buildings that hold them up (ZoneLinks).</summary>
	void Tie( Zone zone, ZoneData.Thing thing, Structure structure )
	{
		if ( !zone.Links.TryGetValue( thing.Handle, out var links ) ) return;
		foreach ( var link in links )
		{
			if ( !zone.Index.TryGetValue( link.By, out int by ) ) continue;
			int piece = link.ByPiece;
			var held = link.Piece >= 0 && link.Piece < structure.File.Pieces.Count ? structure.File.Pieces[link.Piece].Box : default;
			var place = thing.Place;
			structure.Tie( link.Piece, link.Area, () => Holds( zone, by, piece, place, held ) );
		}
	}

	/// <summary>How far from a tied piece, in metres, a building tied as a whole must still stand. Ours.</summary>
	const float TieReach = 0.5f;

	/// <summary>
	/// Where a building's standing piece holds a tied one, in the tied one's building, or null once it has fallen. One not yet solid holds
	/// at the tied piece's middle. A tie to a whole building (no piece, -1) holds by its nearest standing piece, while that is within reach
	/// of the tied one (ours: Guerrilla's way of holding by a whole mover wasn't read). Ours: where they come nearest is where it holds.
	/// </summary>
	/// <param name="place">Where the tied piece's building is.</param>
	/// <param name="held">The tied piece's box, in its building.</param>
	Vector3? Holds( Zone zone, int index, int piece, Transform place, BBox held )
	{
		if ( zone.Gone.Contains( index ) ) return null;
		var other = zone.Buildings.TryGetValue( index, out var building ) ? building.Structure : _structures.GetValueOrDefault( (zone.Name, index) );
		if ( other is null ) return held.Center;
		if ( piece >= other.File.Pieces.Count ) return null;
		var there = zone.Data.Things[index].Place;
		var middle = there.PointToLocal( place.PointToWorld( held.Center ) );
		float best = float.MaxValue;
		Vector3 near = default;
		for ( int n = piece >= 0 ? piece : 0; n < (piece >= 0 ? piece + 1 : other.File.Pieces.Count); n++ )
		{
			if ( other.PartOf( n ) != 0 ) continue;
			var point = other.File.Pieces[n].Box.ClosestPoint( middle );
			float away = point.Distance( middle );
			if ( away < best ) (best, near) = (away, point);
		}
		if ( best == float.MaxValue ) return null;
		var local = place.PointToLocal( there.PointToWorld( near ) );
		var contact = held.ClosestPoint( local );
		if ( piece < 0 && contact.Distance( local ) > TieReach * 39.37f ) return null;
		return contact;
	}

	/// <summary>Something of a building fell: what it held up looks again at what stands.</summary>
	void Shake( Zone zone, uint handle )
	{
		if ( !zone.Holds.TryGetValue( handle, out var held ) ) return;
		foreach ( uint each in held )
		{
			if ( !zone.Index.TryGetValue( each, out int n ) || !zone.Buildings.TryGetValue( n, out var building ) ) continue;
			building.Structure.Recheck();
			building.Settle();
		}
	}

	/// <summary>What was broken, by its zone and number: it stays so.</summary>
	readonly Dictionary<(string, int), Structure> _structures = new();

	bool IsBroken( Zone zone, int index ) => _structures.ContainsKey( (zone.Name, index) );

	/// <summary>Whether a zone's shape cutters cut a building of it (ZoneShapeCutters): it is in parts from the start.</summary>
	bool IsCut( Zone zone, ZoneData.Thing thing ) => !WholeBuildings && !thing.Rock && thing.Handle != 0 && zone.Cutters.ContainsKey( thing.Handle );

	/// <summary>A prop held fixed is knocked loose (Guerrilla's dislodging): it is a loose prop from now on, once it is near. Nothing if it is in parts.</summary>
	/// <param name="now">Whether it moves at once, to be pushed by what knocked it loose; otherwise it does in a while, a few a frame.</param>
	public void Loosen( WorldBuilding building, bool now = false )
	{
		if ( building.Broken || building.Thing.Prop is null || Holding( building ) is not { } held ) return;
		var (zone, index) = held;
		zone.Freed.Add( index );
		zone.Buildings.Remove( index );
		zone.Solid.Remove( index );
		building.Remove();
		if ( now && !zone.Loose.ContainsKey( index ) && zone.Drawn.TryGetValue( index, out var drawn ) && drawn.Model.Physics is { Parts.Count: > 0 } ) Free( zone, index, drawn );
	}

	/// <summary>How near a fixed prop has to be to a piece to stand on it, in inches: ours, for Guerrilla's touch.</summary>
	const float Touches = 4;

	/// <summary>
	/// Pieces of a building came off what stands: the fixed props that stood on them go loose. Guerrilla ties a fixed prop to the piece of a
	/// building it touches as it is set up (general_mover::find_anchor_points 0xA37FB0, anchor_collector::addCdBodyPair 0xA37BD0: a dynamic link
	/// to the whole prop, rfg_mover_create_dynamic_link); the tie goes with the piece (rfg_mover_delete_dynamic_link 0x72E940) and the prop
	/// moves (general_mover::do_frame_pre_sim 0xA8A950). Here what each stands on is found the first time a piece near it comes off.
	/// </summary>
	void LetGo( WorldBuilding building, List<int> pieces )
	{
		if ( Holding( building ) is not { } from ) return;
		var lost = pieces.ToHashSet();
		var box = Around( building, pieces );
		var going = new List<WorldBuilding>();
		foreach ( var zone in _zones.Values )
			foreach ( var (index, prop) in zone.Buildings )
			{
				if ( prop.Thing.Prop is null || prop.Broken || !prop.Box.Overlaps( box ) ) continue;
				if ( !zone.Under.TryGetValue( index, out var on ) ) zone.Under[index] = on = StandsOn( prop, building, lost );
				if ( on is { } its && its.Zone == from.Zone.Name && its.Index == from.Index && lost.Contains( its.Piece ) ) going.Add( prop );
			}
		foreach ( var prop in going ) Loosen( prop );
	}

	/// <summary>The box in the world of some of a building's pieces, and as near as touches them.</summary>
	static BBox Around( WorldBuilding building, List<int> pieces )
	{
		var file = building.Structure.File;
		var box = file.Pieces[pieces[0]].Box;
		foreach ( int n in pieces ) box = box.AddBBox( file.Pieces[n].Box );
		box = box.Transform( building.Place );
		return new BBox( box.Mins - Touches, box.Maxs + Touches );
	}

	/// <summary>
	/// The piece of a building a fixed prop stands on: of those it touches, the highest below its middle, or else any (ours: Guerrilla ties it to
	/// the first it touches). Null if it is on the ground, which holds it (anchor_collector: what isn't a building's piece anchors it as the world),
	/// or touches no building. Pieces that just came off still stood.
	/// </summary>
	(string Zone, int Index, int Piece)? StandsOn( WorldBuilding prop, WorldBuilding lostBy, HashSet<int> lost )
	{
		if ( OnGround( prop.Box ) ) return null;
		var corners = Corners( prop.Box ).ToList();
		var near = new BBox( prop.Box.Mins - Touches, prop.Box.Maxs + Touches );
		(string Zone, int Index, int Piece)? best = null;
		float highest = float.MinValue;
		foreach ( var zone in _zones.Values )
			foreach ( var (index, other) in zone.Buildings )
			{
				if ( other.Thing.Prop is not null || !other.Box.Overlaps( near ) ) continue;
				var own = BBox.FromPoints( corners.Select( x => other.Place.PointToLocal( x ) ) );
				own = new BBox( own.Mins - Touches, own.Maxs + Touches );
				float middle = own.Center.z;
				var file = other.Structure.File;
				for ( int n = 0; n < file.Pieces.Count; n++ )
				{
					if ( other.Structure.PartOf( n ) != 0 && !(other == lostBy && lost.Contains( n )) || !file.Pieces[n].Box.Overlaps( own ) ) continue;
					float top = file.Pieces[n].Box.Maxs.z;
					float rank = top <= middle ? top : float.MinValue / 2;
					if ( best is not null && rank <= highest ) continue;
					(best, highest) = ((zone.Name, index, n), rank);
				}
			}
		return best;
	}

	static IEnumerable<Vector3> Corners( BBox box )
	{
		for ( int n = 0; n < 8; n++ ) yield return new Vector3( (n & 1) == 0 ? box.Mins.x : box.Maxs.x, (n & 2) == 0 ? box.Mins.y : box.Maxs.y, (n & 4) == 0 ? box.Mins.z : box.Maxs.z );
	}

	/// <summary>A building or a prop held fixed goes from the world while its zone is loaded.</summary>
	public void Take( WorldBuilding building )
	{
		if ( Holding( building ) is not { } held ) return;
		var (zone, index) = held;
		zone.Gone.Add( index );
		zone.Buildings.Remove( index );
		zone.Solid.Remove( index );
		building.Remove();
		if ( zone.Drawn.Remove( index, out var whole ) ) whole.Delete();
	}

	/// <summary>
	/// Ours (the test game's voxel terrain): a zone's rocks that are drawn, by their index in its things, with their models and places. Not those
	/// cut into pieces (<see cref="RockPieces"/>), nor being cut: they are buildings, and let go of the ground as buildings do.
	/// </summary>
	public List<(int Index, Model Model, Transform Place)> Rocks( string zone ) => _zones.TryGetValue( zone, out var its )
		? its.Drawn.Where( x => its.Data.Things[x.Key].Rock && !its.Buildings.ContainsKey( x.Key ) && !its.Reading.Contains( x.Key ) && x.Value.IsValid() )
			.Select( x => (x.Key, x.Value.Model, x.Value.Transform) ).ToList()
		: new();

	/// <summary>Ours: a rock goes from the world while its zone is loaded, its drawing and its collision, for something else to move instead.</summary>
	public void TakeRock( string zone, int index )
	{
		if ( !_zones.TryGetValue( zone, out var its ) ) return;
		its.Gone.Add( index );
		if ( its.Solid.Remove( index, out var body ) && body.IsValid() ) body.Remove();
		if ( body is not null ) _rocks.Remove( body );
		if ( its.Drawn.Remove( index, out var drawn ) ) drawn.Delete();
	}

	/// <summary>A loose prop goes from the world while its zone is loaded.</summary>
	public void Take( GameObject prop )
	{
		foreach ( var zone in _zones.Values )
		{
			foreach ( var (index, loose) in zone.Loose )
			{
				if ( loose != prop ) continue;
				zone.Gone.Add( index );
				zone.Loose.Remove( index );
				if ( zone.Drawn.Remove( index, out var whole ) ) whole.Delete();
				prop.Destroy();
				return;
			}
		}
		prop.Destroy();
	}

	(Zone Zone, int Index)? Holding( WorldBuilding building )
	{
		foreach ( var zone in _zones.Values )
			foreach ( var (index, its) in zone.Buildings )
				if ( its == building ) return (zone, index);
		return null;
	}

	/// <summary>
	/// The pieces a building holds on to the world by, as Guerrilla's: those its zone lists (ZoneLinks.Anchors). One that lists none finds
	/// them as it loads, where it touches the world (rfg_mover::find_anchor_points 0x726540: subpiece_collector::set_as_anchor 0x73D540 anchors
	/// a piece to the world, or links it to a building it touches): ours, its pieces within <see cref="GroundTouch"/> of the ground. One that
	/// touches no ground and is tied to other buildings stands by its ties alone. Null for its own lowest pieces (Structure): a prop's, Armageddon's,
	/// one that neither touches the ground nor is tied (Guerrilla links it to what it touches as it loads; ours doesn't yet), and a rock cut into
	/// pieces, whose cut flags the pieces that hold it.
	/// </summary>
	List<int> AnchorsOf( Zone zone, ZoneData.Thing thing, PieceFile file )
	{
		if ( Edition.IsArmageddon || thing.Prop is not null || thing.Rock || file is null ) return null;
		if ( Hangs( zone, thing ) ) return new();
		if ( zone.Anchors.TryGetValue( thing.Handle, out var listed ) ) return listed.Where( x => x < file.Pieces.Count ).ToList();
		var touching = Enumerable.Range( 0, file.Pieces.Count ).Where( n => OnGround( file.Pieces[n].Box.Transform( thing.Place ), GroundTouch ) ).ToList();
		return touching.Count > 0 || zone.Links.ContainsKey( thing.Handle ) ? touching : null;
	}

	/// <summary>How near the ground a piece of a building that lists no anchors must be to hold on to it, in inches: ours, half a metre (the ground
	/// here is its height grid, not Guerrilla's mesh).</summary>
	const float GroundTouch = 0.5f * 39.37f;

	/// <summary>Whether a box in the world reaches the ground: its lowest point within reach of it, in inches.</summary>
	bool OnGround( BBox box, float reach = 4 )
	{
		foreach ( var at in new[] { box.Center, box.Mins, box.Maxs, new Vector3( box.Mins.x, box.Maxs.y ), new Vector3( box.Maxs.x, box.Mins.y ) } )
			if ( HeightAt( at ) is { } height && box.Mins.z < height + reach ) return true;
		return false;
	}

	/// <summary>How near a building is for what its parts are drawn with to be read ahead, in metres.</summary>
	const float PrepareWithin = 15;
	/// <summary>How far a building that was made ready is for that to be let go of, in metres. Ours.</summary>
	const float ReleaseBeyond = 45;
	/// <summary>
	/// So many loose parts that aren't large stay; over that the oldest of them that lie still go, but none so near, in metres. A large one
	/// (<see cref="WorldBuilding.Chunk.Large"/>) always stays: Guerrilla keeps those as debris and fades only small ones past its debris budget
	/// (rfg_dyn_shardify_setup RM 0x7380C0). Ours, the number: what lies still costs little, what moves costs, so many are kept (5,476 lying
	/// still took 1.1 ms a frame of ours and 0.25 ms of physics).
	/// </summary>
	[ConVar( "rfg_debris", ConVarFlags.Saved, Min = 100, Max = 100000 )]
	public static int MostLoose { get; set; } = 20000;
	const float KeptWithin = 15;
	/// <summary>So many of them go in a second.</summary>
	const int MostGoing = 30;
	Task _preparing;
	int _loose;
	float _tidyAt;

	/// <summary>Whether there are so many that small parts that come loose are gone at once.</summary>
	bool Crowded => _loose >= MostLoose * 2;

	void UpdateBuildings( Vector3 at )
	{
		using var slow = Slow.Time( "buildings" );
		GlassShards.Update( Time.Delta );
		WorldBuilding next = null;
		float nearest = PrepareWithin * 39.37f, hold = SolidWithin * 1.3f * 39.37f, free = SolidWithin * 0.7f * 39.37f;
		int loose = 0;
		// The buildings as the frame began, in a list kept from frame to frame: updating one may add or remove others
		_updating.Clear();
		_updating.AddRange( Buildings );
		// Which small falling parts cast shadows, picked now and then over all buildings
		using ( Slow.Time( "shadows" ) ) WorldBuilding.BudgetShadows( _updating, Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : at );
		foreach ( var building in _updating )
		{
			using ( Slow.Time( "updating" ) ) building.Update( this, Time.Delta );
			using var holding = Slow.Time( "holding" );
			bool waits = Waits( building );
			foreach ( var chunk in building.Updated )
			{
				// Further away there is no ground it could lie on, but round where a shot went off (Around); what flies goes on till it lands (Flies);
				// what hangs on a joint needs none, and waits for what it hangs on (WorldStreamer.Joints)
				if ( chunk.Going > 0 ) continue;
				if ( Sunk( chunk ) )
				{
					building.LetGo( chunk );
					continue;
				}
				float off = chunk.Middle.Distance( at );
				bool shot = off > hold && Wanted( chunk.Middle );
				bool flies = off > hold && !shot && !waits && Flies( chunk );
				if ( off > hold && !shot && !flies || waits ) chunk.Hold( true );
				else if ( off < free || Joined( chunk ) || shot ) chunk.Hold( false );
				if ( !chunk.Large ) loose++;
			}
			// What lies is held still, and stays so till the viewer or a shot comes near it (WorldBuilding.LyingCount); what a joint holds is woken
			// by it (WorldStreamer.Joints), what waits is held anyway
			loose += building.LyingSmall;
			if ( building.LyingCount > 0 && !waits && (building.LyingAround.ClosestPoint( at ).Distance( at ) < free || Wanted( building.LyingAround )) )
			{
				_lying.Clear();
				building.TakeLying( _lying );
				foreach ( var chunk in _lying )
				{
					float off = chunk.Middle.Distance( at );
					bool shot = off > hold && Wanted( chunk.Middle );
					if ( off > hold && !shot ) continue;
					if ( off < free || Joined( chunk ) || shot ) chunk.Hold( false );
				}
			}
			float away = building.Box.ClosestPoint( at ).Distance( at );
			// Ours: what was made ready for one is let go of once the viewer is far again (WorldBuilding.Release)
			if ( (building.Prepared || building.HasAhead) && away > ReleaseBeyond * 39.37f )
			{
				if ( _preparing is not { IsCompleted: false } ) building.Release();
			}
			else if ( !building.Prepared && away < nearest ) (next, nearest) = (building, away);
		}
		_updating.Clear();
		_updating.AddRange( Buildings );
		using ( Slow.Time( "going on" ) )
			foreach ( var building in _updating ) building.GoOn();
		_loose = loose;
		if ( next is not null && _preparing is not { IsCompleted: false } )
			using ( Slow.Time( "preparing" ) ) _preparing = next.Prepare();
		if ( loose > MostLoose && Time.Now >= _tidyAt )
			using ( Slow.Time( "tidying" ) ) Tidy( loose - MostLoose );
	}

	readonly List<WorldBuilding> _updating = new();
	readonly List<WorldBuilding.Chunk> _lying = new();

	/// <summary>
	/// Ours. Whether a part farther than loose parts move still flies: one that was moving as it went there goes on, as in Guerrilla, whose world
	/// is solid all through (<see cref="Around"/>), where it would have been held still in the air. Over ground that isn't solid it is set on the
	/// ground's height as it comes down to it, and held there; one that lies still is held where it is.
	/// </summary>
	/// <summary>How far below the ground, in metres, what falls faster than so many metres a second has gone through it.</summary>
	const float SunkBelow = 10, SinksFaster = 10;

	/// <summary>
	/// Ours: whether a part went through the ground and falls on under it, where nothing will ever stop it. Of three towers that came down
	/// 209 parts did, small pieces of their lower floors mostly, where the ground's mesh was there under them still (Box3D gives hulls
	/// continuous collision against what is static: how they came through, pressed into it under the heap perhaps, wasn't found). It goes as
	/// one tidied away does (<see cref="WorldBuilding.LetGo(WorldBuilding.Chunk)"/>), out of sight already.
	/// </summary>
	bool Sunk( WorldBuilding.Chunk chunk ) => chunk.Velocity.z < -SinksFaster * 39.37f && HeightAt( chunk.Middle ) is { } height && chunk.Middle.z < height - SunkBelow * 39.37f;

	bool Flies( WorldBuilding.Chunk chunk )
	{
		if ( chunk.Held || !chunk.Body.IsValid() || chunk.Body.Sleeping ) return false;
		// One that has hardly moved for a second (WorldBuilding.CalmDown) lies somewhere and is held, awake or not: in flight gravity alone changes
		// its speed by 9.8 m/s a second. A pile of thousands of parts doesn't fall asleep by itself once a slow frame has shaken it, and they cost
		// physics every frame (8,500 awake past 90 m: 34 ms)
		if ( chunk.Still >= 1 ) return false;
		if ( GroundSolidUnder( chunk.Middle ) ) return true;
		if ( HeightAt( chunk.Middle ) is not { } height ) return false;
		float low = chunk.Body.GetBounds().Mins.z;
		if ( low > height ) return true;
		chunk.Body.Position += Vector3.Up * (height - low);
		return false;
	}

	IEnumerable<(BBox Box, float Mass)> LooseIn( BBox box )
	{
		// Ours: what hangs on a joint (WorldStreamer.Joints) lies on nothing; Guerrilla's turbines' blades don't weigh on their towers
		// Where it is first: of thousands of parts few are in the box
		foreach ( var building in Buildings )
			if ( !Waits( building ) )
				foreach ( var chunk in building.Chunks )
					if ( chunk.Body.IsValid() && chunk.Body.GetBounds() is var its && its.Overlaps( box ) && !Joined( chunk ) ) yield return (its, chunk.Mass);
	}

	/// <summary>Has the oldest loose parts that aren't large go.</summary>
	void Tidy( int count )
	{
		_tidyAt = Time.Now + 1;
		var eye = Scene.Camera.WorldPosition;
		var still = new List<(WorldBuilding Building, WorldBuilding.Chunk Chunk)>();
		foreach ( var building in Buildings )
			foreach ( var chunk in building.Chunks )
				if ( chunk.Going <= 0 && !chunk.Large && (chunk.Held || chunk.Body.Sleeping) && chunk.Middle.Distance( eye ) > KeptWithin * 39.37f && !Joined( chunk ) && !Waits( building ) ) still.Add( (building, chunk) );
		foreach ( var (building, chunk) in still.OrderByDescending( x => x.Chunk.Age ).Take( Math.Min( count, MostGoing ) ) ) building.LetGo( chunk );
	}

	internal IEnumerable<WorldBuilding> Buildings
	{
		get
		{
			foreach ( var zone in _zones.Values )
				foreach ( var building in zone.Buildings.Values ) yield return building;
		}
	}

	/// <summary>The buildings with something within reach of a place.</summary>
	public List<(WorldBuilding Building, List<int> Parts)> BuildingsNear( Vector3 at, float radius )
	{
		var found = new List<(WorldBuilding, List<int>)>();
		foreach ( var zone in _zones.Values )
			foreach ( var building in zone.Buildings.Values )
				if ( building.PartsNear( at, radius ).ToList() is { Count: > 0 } parts ) found.Add( (building, parts) );
		return found;
	}

	/// <summary>The building's piece a shape is of.</summary>
	public WorldBuilding.Held? PieceOf( PhysicsShape shape ) => shape is not null && _held.TryGetValue( shape, out var held ) ? held : null;

	PhysicsBody NewBody( Transform place ) => new( Scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Static, Transform = place };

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

	/// <summary>What is under a place, for sounds: its material ("steel") and its shape ("solid"). Null if nothing is there.</summary>
	public (string Material, string Shape)? SurfaceUnder( Vector3 feet )
	{
		var hit = Scene.Trace.Ray( feet + Vector3.Up * 39.37f, feet - Vector3.Up * 2 * 39.37f ).IgnoreGameObjectHierarchy( Viewer ).Run();
		return hit.Hit ? SurfaceOf( hit ) : null;
	}

	/// <summary>The same of what a trace hit.</summary>
	public (string Material, string Shape) SurfaceOf( SceneTraceResult hit ) => SurfaceOf( hit.Shape, hit.GameObject, hit.EndPosition );

	/// <summary>The same of a shape, at a place.</summary>
	public (string Material, string Shape) SurfaceOf( PhysicsShape shape, GameObject thing, Vector3 place )
	{
		if ( PieceOf( shape ) is { } held )
		{
			var piece = held.Building.Structure.File.Pieces[held.Piece];
			return (piece.Material, piece.Shape);
		}
		if ( thing.IsValid() && thing.GetComponentInParent<IWorldSurface>() is { Surface: not null } prop ) return prop.Surface.Value;
		// A rock is the ground's object as the ground is, so of the same shape (rfg_material_get_shape_type by the object's box, 0x725810)
		if ( shape?.Body is { } body && _rocks.Contains( body ) && RockMaterial is { } rock ) return (rock, "solid");
		return (GroundAt( place ), "solid");
	}

	readonly Dictionary<PhysicsShape, WorldBuilding.Held> _held = new();

	string GroundAt( Vector3 at ) => ZoneAt( at )?.Data.MaterialAt( at ) ?? "terrain";

	Zone ZoneAt( Vector3 at ) => _zones.Values.FirstOrDefault( x => x.Ready && DistanceTo( x.Data.Corner, at ) <= 0 );

	/// <summary>The least and most the wind blows at a place, in miles an hour, if its zone is loaded.</summary>
	public (float Least, float Most)? WindAt( Vector3 at ) => ZoneAt( at ) is { } zone ? (zone.Data.LeastWind, zone.Data.MostWind) : null;

	/// <summary>The zones there are by now.</summary>
	public IEnumerable<(string Name, ZoneData Data)> Zones => _zones.Values.Where( x => x.Ready ).Select( x => (x.Name, x.Data) );

	/// <summary>The same as <see cref="Zones"/>, into a list the caller keeps.</summary>
	public void ZonesInto( List<(string Name, ZoneData Data)> into )
	{
		foreach ( var zone in _zones.Values )
			if ( zone.Ready ) into.Add( (zone.Name, zone.Data) );
	}

	/// <summary>Where a zone's thing is, and what it moves with while it is loose. Null if it is there no more.</summary>
	public (Transform Place, GameObject Loose)? WhereIs( string zone, int thing )
	{
		if ( !_zones.TryGetValue( zone, out var its ) || !its.Ready || its.Gone.Contains( thing ) ) return null;
		if ( !its.Loose.TryGetValue( thing, out var loose ) ) return (its.PlaceOf( thing ), null);
		return loose.IsValid() ? (loose.WorldTransform, loose) : null;
	}

	/// <summary>What is left of a building, if that is known: it is if it was broken.</summary>
	public Structure StructureOf( string zone, int thing ) => _structures.GetValueOrDefault( (zone, thing) ) ?? (_zones.TryGetValue( zone, out var its ) && its.Buildings.TryGetValue( thing, out var building ) ? building.Structure : null);

	/// <summary>The ground's height at a place, if its zone is loaded.</summary>
	public float? HeightAt( Vector3 at )
	{
		foreach ( var zone in _zones.Values )
			if ( zone.Ready && zone.Data.HeightAt( at ) is { } height ) return GroundLowered?.Invoke( this, zone.Name, at, height ) ?? height;
		return null;
	}

	protected override void OnDestroy()
	{
		foreach ( var zone in _zones.Values.ToList() ) Unload( zone );
		foreach ( var far in _far.Values ) far?.Delete();
		foreach ( var landmark in _landmarks.Values ) landmark?.Delete();
		GlassShards.Clear();
	}
}
