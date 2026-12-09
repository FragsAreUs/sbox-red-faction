using System.Diagnostics;
using System.Threading.Tasks;

namespace RedFaction;

/// <summary>One of the world's buildings while it is solid: its pieces' shapes, and once something broke it, what is drawn of it and its loose parts.</summary>
public sealed partial class WorldBuilding
{
	const float M = 39.37f;
	/// <summary>How fast the drawing it needs is made, in milliseconds a frame.</summary>
	const float Budget = 3;
	/// <summary>How long what comes loose may take of a frame, in milliseconds.</summary>
	const float BreakBudget = 4;

	/// <summary>A shape's piece.</summary>
	public readonly record struct Held( WorldBuilding Building, int Piece );

	/// <summary>Pieces that came loose together.</summary>
	public sealed class Chunk
	{
		public int Part;
		public PhysicsBody Body;
		public List<int> Pieces;
		/// <summary>How long it has been loose, in seconds: kept as when it came loose, as what lies isn't looked at each frame.</summary>
		public float Age { get => Time.Now - _born; set => _born = Time.Now - value; }
		float _born = Time.Now;
		/// <summary>Whether it is held still, too far away for there to be ground under it.</summary>
		public bool Held { get; private set; }
		bool _moved;
		/// <summary>The seconds until it is gone, once it goes.</summary>
		public float Going;
		/// <summary>How it moved and turned a frame ago, and where its middle was: that is how it hits.</summary>
		public Vector3 Velocity, Spin, Middle;
		/// <summary>
		/// Where its pieces were last put, and how many pieces the building had drawn by then (<see cref="_drawings"/>): one that hasn't
		/// moved since, of a building that drew none since, has its pieces where they are.
		/// </summary>
		internal Transform DrawnAt;
		internal int DrawnWith = -1;
		/// <summary>Whether its pieces cast no shadows while it falls (<see cref="BudgetShadows"/>).</summary>
		internal bool Shadowless;
		/// <summary>Whether it is so big that it comes down with a crash.</summary>
		public bool Large;
		/// <summary>In kilograms, and its longest side in metres.</summary>
		public float Mass, Largest;
		/// <summary>1 over fifty tons, 2 over two hundred and fifty, for so many seconds after it hit something; the seconds until it is cut.</summary>
		public int Heavy;
		public float HeavyFor, SliceIn;
		public bool HasHit, Collapsed;
		public int Number;
		/// <summary>For how long it hardly moved, in seconds.</summary>
		public float Still;
		/// <summary>How long it has stayed where it was then, in seconds.</summary>
		public float Resting;
		public Vector3 RestingAt;
		public Rotation RestingAs;
		/// <summary>Whether it was put to sleep there, having rested (WorldBuilding.Rest).</summary>
		internal bool Rested;
		/// <summary>For how long it has moved fast enough to keep those round it awake, in seconds (WorldBuilding.StirsFrom), and where it was a moment ago.</summary>
		internal float Stirring, StirSampled;
		internal Vector3 StirFrom;
		internal List<(int Piece, PhysicsShape Other, Vector3 Place, Vector3 Normal, bool First)> Touches = new();
		/// <summary>Whether it goes on hitting what it touches still, and where it did last.</summary>
		internal bool Ploughs;
		internal Dictionary<(int, PhysicsShape), Vector3> LastHits = new();
		/// <summary>What it hit since the last time, hard enough to break something.</summary>
		internal List<Blow> Blows = new();
		/// <summary>What holds its foot while it leans over, and until when.</summary>
		internal Sandbox.Physics.PhysicsJoint Leans;
		internal Structure.Pivot Pivot;
		internal Rotation Upright;
		internal float LeansTill;
		/// <summary>Where its pieces touch what, since it was last looked whether it is too heavy for that.</summary>
		internal Dictionary<(int Piece, PhysicsShape Other), Vector3> Rests = new();
		internal bool Tells;
		internal float PressIn;
		internal Vector3 WasVelocity, WasSpin, WasMiddle;

		/// <summary>How it moved and turned before what it hit last, at a place.</summary>
		internal (Vector3 Velocity, Vector3 Spin) Before( Vector3 place ) => ((WasVelocity + Vector3.Cross( WasSpin, place - WasMiddle )) * Slowed, WasSpin * Slowed);
		/// <summary>What is left of its speed after what it went through.</summary>
		internal float Slowed = 1, ThroughIn;
		internal int LeansAgain;
		internal Dictionary<(int, int, int), List<int>> Cells;
		internal int CellsOf;
		/// <summary>
		/// Whether it is held still and was looked at since, not leaning nor heavy: it is out of what its building updates (<see cref="WorldBuilding.Updated"/>)
		/// until it is let go, touched, turned or goes. And at which look over its building's heaps (_heapTurn) it began to lie.
		/// </summary>
		public bool Lies { get; private set; }
		internal int LiesFrom;
		/// <summary>Its building, and whether it is in what that updates.</summary>
		internal WorldBuilding Of;
		internal bool Listed;

		internal void Lie( int turn ) => (Lies, LiesFrom) = (true, turn);

		/// <summary>
		/// Whether it slept when last looked at, nothing touching it, not heavy: whether it woke is asked only every so many frames
		/// (WorldBuilding.DozeEvery). What touches, pushes or holds it wakes it (Wake).
		/// </summary>
		internal bool Dozes;

		/// <summary>Has its building update it again.</summary>
		internal void Wake()
		{
			(Lies, Dozes) = (false, false);
			if ( !Listed ) Of?.Relist( this );
		}

		/// <summary>Holds it still or lets it go again.</summary>
		public void Hold( bool held )
		{
			if ( held == Held || !Body.IsValid() ) return;
			Held = held;
			Wake();
			if ( held )
			{
				_moved = !Body.Sleeping;
				(Body.Velocity, Body.AngularVelocity) = (Vector3.Zero, Vector3.Zero);
			}
			Body.MotionEnabled = !held;
			// What lay still goes on lying
			if ( !held ) Body.Sleeping = !_moved;
		}

		/// <summary>How fast it was at a place, in metres a second.</summary>
		public Vector3 SpeedAt( Vector3 place ) => (Velocity + Vector3.Cross( Spin, place - Middle )) / M;
	}

	/// <summary>One of a part's pieces hit something; what that was of.</summary>
	internal readonly record struct Blow( int Piece, WorldBuilding Other, int Struck, int StruckPart, float Weight );

	public Scene Scene { get; }
	public Structure Structure { get; }
	public Transform Place { get; }
	/// <summary>The box it stands in, in the world.</summary>
	public BBox Box { get; }
	public List<Chunk> Chunks { get; } = new();
	/// <summary>The chunks as a frame began, for Update and GoOn to go through while chunks come and go: one list each, kept, not a new one a frame.</summary>
	readonly List<Chunk> _updating = new(), _goingOn = new();
	/// <summary>
	/// The chunks Update goes through: all but those that lie (<see cref="Chunk.Lies"/>). Ours: of 16,500 loose parts in a town's rubble 16,000
	/// were held still far away, and only going through them each frame, asking nothing of them, cost over a millisecond.
	/// </summary>
	List<Chunk> _active;

	/// <summary>
	/// Every how many frames a part that slept when last looked at (Chunk.Dozes) is asked whether it woke (ours): of 10,000 parts lying asleep
	/// round three towers that came down, asking each every frame cost 2.9 ms. One its heap wakes, nothing touching it, moves from rest, and is
	/// drawn so many frames late at most; and the frame they are counted by.
	/// </summary>
	const int DozeEvery = 4;
	int _frame;
	bool _activeMade;

	/// <summary>Made as it is first wanted, of all its chunks: an object hotloaded with old code has none, or chunks that don't know it.</summary>
	List<Chunk> ActiveChunks
	{
		get
		{
			if ( _active is not null && _activeMade ) return _active;
			_activeMade = true;
			_active = new( Chunks );
			foreach ( var chunk in _active ) (chunk.Of, chunk.Listed) = (this, true);
			(LyingCount, LyingSmall) = (0, 0);
			return _active;
		}
	}

	/// <summary>The chunks Update goes through, for the streamer to hold still or let go of (<see cref="WorldStreamer"/>.UpdateBuildings).</summary>
	internal List<Chunk> Updated => ActiveChunks;

	/// <summary>
	/// How many of its chunks lie (out of <see cref="Updated"/>), how many of those aren't large, and a box round their middles, never smaller than
	/// it: what lies is held still, and is looked at only once the viewer or a shot comes that near (ours: going through 16,000 of them each frame
	/// to see whether to let go of them cost 0.7 ms).
	/// </summary>
	public int LyingCount { get; private set; }
	public int LyingSmall { get; private set; }
	public BBox LyingAround { get; private set; }

	/// <summary>One that lay is updated again.</summary>
	void Relist( Chunk chunk )
	{
		ActiveChunks.Add( chunk );
		chunk.Listed = true;
		LyingCount--;
		if ( !chunk.Large ) LyingSmall--;
	}

	/// <summary>Its chunks that lie, into a list; the box round them made anew.</summary>
	internal void TakeLying( List<Chunk> into )
	{
		BBox around = default;
		foreach ( var chunk in Chunks )
		{
			if ( chunk.Listed ) continue;
			around = into.Count == 0 ? new BBox( chunk.Middle, chunk.Middle ) : new BBox( Vector3.Min( around.Mins, chunk.Middle ), Vector3.Max( around.Maxs, chunk.Middle ) );
			into.Add( chunk );
		}
		if ( into.Count > 0 ) LyingAround = around;
	}

	/// <summary>The chunk a piece is in, if any, is updated again: what a joint holds (<see cref="WorldStreamer"/>.UpdateJoint).</summary>
	internal void Wake( int piece )
	{
		if ( piece >= 0 && piece < File.Pieces.Count && ChunkOf( Structure.PartOf( piece ) ) is { } chunk ) chunk.Wake();
	}
	readonly Dictionary<int, Chunk> _byPart = new();
	/// <summary>Whether it is drawn in its parts.</summary>
	public bool Broken { get; private set; }
	/// <summary>Whether there are so many loose parts that small ones just go.</summary>
	public Func<bool> Crowded { get; init; }
	/// <summary>The loose parts of buildings in a box, and what they weigh.</summary>
	public Func<BBox, IEnumerable<(BBox Box, float Mass)>> Lying { get; init; }
	/// <summary>What it is in level_objects.xtbl.</summary>
	public string Kind { get; init; }
	/// <summary>What the zone has it as; its Prop is set for a prop held fixed (Guerrilla's general_mover), null for what is built (rfg_mover).</summary>
	public ZoneData.Thing Thing { get; init; }
	/// <summary>What it is in gameplay_properties.xtbl (its gameplay_props); null if nothing.</summary>
	public string Use { get; init; }
	/// <summary>Called for each part that comes off what of a building stands, with where its middle is: Guerrilla's salvage may come of it.</summary>
	public static Action<WorldBuilding, Vector3> CameOff { get; set; }
	/// <summary>
	/// Called with the pieces that came off what stands, each part that does, as Guerrilla's rfg_destruction_event: what the game knows of the
	/// world (people's ways along it) changes with it. Any number may listen.
	/// </summary>
	public static event Action<WorldBuilding, List<int>> PiecesOff;
	/// <summary>
	/// Called for each piece a nano swarm took as it fades, with what draws it, where it was hit in the world and for how long it fades, in
	/// seconds: the game draws its effect on it. It is deleted after.
	/// </summary>
	public static Action<SceneObject, Vector3, float> Dissolves { get; set; }
	/// <summary>Called when it no longer is drawn whole.</summary>
	public Action Breaks { get; init; }
	/// <summary>What its groups and pieces are drawn with by their names ("piece_0_3"), for one that isn't the mount's: a rock cut up by game code.</summary>
	public Func<string, Model> Models { get; init; }
	/// <summary>
	/// What stands of it isn't broken by loose parts, its own or another's, which hit it as they would the ground and don't go through it,
	/// nor by vehicles, nor weighed on by what lies on it, nor tested for its own weight: a rock cut up by game code, which only explosions
	/// break, and of which what is cut off falls. Its pieces are many tonnes, and rocks lie in each other and in buildings, so one piece that
	/// came loose would knock the rocks round it apart, and those the next (what lies on a piece is found by boxes, and a rock's pieces' boxes
	/// overlap). Guerrilla's rocks don't break at all.
	/// </summary>
	public bool Sturdy { get; init; }
	/// <summary>Some of what stands came off: what it holds up of other buildings looks again (WorldStreamer.Shake).</summary>
	public Action Fell { get; init; }
	/// <summary>Called with pieces that came off what stands, as they begin to fall: what stood on them may go too.</summary>
	public Action<WorldBuilding, List<int>> Lost { get; set; }

	readonly Dictionary<PhysicsShape, Held> _held;
	readonly string _path;
	readonly uint _uid;
	readonly PhysicsBody _body;
	readonly Dictionary<int, List<PhysicsShape>> _shapes = new();
	readonly Dictionary<int, SceneObject> _groups = new(), _pieces = new();
	readonly Dictionary<int, Model> _groupModels = new(), _pieceModels = new();
	/// <summary>What is loaded but not drawn yet, out of sight: s&box makes a model's mesh over some frames once something is drawn with it, and nothing is there till then.</summary>
	readonly Dictionary<Model, SceneObject> _ahead = new();
	/// <summary>Those still drawn out of sight, and until when: once their meshes are made they are only switched on again when they are used.</summary>
	readonly List<(SceneObject Drawn, float Until)> _warming = new();
	readonly List<(int Part, int Was)> _waiting = new();
	/// <summary>Pieces a swarm took: once loose they are gone, they don't fall.</summary>
	readonly HashSet<int> _dissolving = new();
	/// <summary>
	/// What drew pieces and draws nothing now, kept a little while (ours): what draws them now is made from models nothing drew for a while,
	/// whose meshes are made again a frame or more after they are drawn, and till then the building showed holes, flickering as a nano
	/// swarm broke it frame after frame. Those a swarm took, fading till then.
	/// </summary>
	readonly List<(SceneObject Drawn, float Until, int Frames)> _handing = new(), _fading = new();
	/// <summary>How long and for how many frames at least what drew pieces is kept, in seconds.</summary>
	const float HandOverFor = 0.1f;
	const int HandOverFrames = 2;
	bool _making, _removed;
	public bool Prepared { get; private set; }

	/// <summary>How far below the world it is out of sight; how long what was just loaded takes to be drawn, in seconds.</summary>
	const float OutOfSight = 200000, MadeIn = 0.1f;
	/// <summary>How long one out of sight is drawn before it is switched off, in seconds: each still costs its draws every frame.</summary>
	const float SwitchOffAfter = 1;

	PieceFile File => Structure.File;

	/// <param name="held">Whose each shape is.</param>
	public WorldBuilding( Scene scene, Structure structure, string name, uint uid, Transform place, PhysicsBody body, Dictionary<PhysicsShape, Held> held )
	{
		(Scene, Structure, _path, _uid, Place, _body, _held) = (scene, structure, $"mount://{Edition.Ident}/buildings/{name}.vmdl", uid, place, body, held);
		var box = File.Pieces.Count == 0 ? default : File.Pieces[0].Box;
		foreach ( var piece in File.Pieces ) box = box.AddBBox( piece.Box );
		Box = box.Transform( place );
	}

	/// <summary>Adds the shapes of a piece that stands.</summary>
	public void AddShapes( int piece )
	{
		if ( Structure.IsLoose( piece ) ) return;
		_shapes[piece] = AddShapes( _body, piece );
	}

	List<PhysicsShape> AddShapes( PhysicsBody body, int piece )
	{
		var list = new List<PhysicsShape>();
		foreach ( var hull in File.Pieces[piece].Hulls )
			if ( body.AddHullShape( File.Pieces[piece].Centre, Rotation.Identity, hull, false ) is { } shape )
			{
				_held[shape] = new Held( this, piece );
				list.Add( shape );
			}
		return list;
	}

	/// <summary>
	/// What of a part is within reach comes away, what the ground holds too, and is gone as it comes loose instead of falling:
	/// Guerrilla's nano rifle's swarm (its explosion's "nano dissolve"). Settle after.
	/// </summary>
	/// <param name="at">Where, in the part's space.</param>
	public void Dissolve( int part, Vector3 at, float radius ) => _dissolving.UnionWith( Structure.CutOut( part, at, radius ) );

	/// <summary>One that was broken before is drawn so again, with what lay round it.</summary>
	public async Task Restore()
	{
		foreach ( int part in Enumerable.Range( 0, File.Pieces.Count ).Select( Structure.PartOf ).Distinct().ToList() )
			if ( part > 0 && !Structure.Lay.ContainsKey( part ) ) Structure.Remove( part );
		await LoadModels( Enumerable.Range( 0, File.Pieces.Count ).Where( Structure.IsLoose ).Select( x => File.Pieces[x].Group ) );
		if ( _removed ) return;
		DrawBroken();
		foreach ( var (part, (place, age)) in Structure.Lay.ToList() )
		{
			Structure.Lay.Remove( part );
			var pieces = Structure.PiecesOf( part ).ToList();
			if ( pieces.Count == 0 ) continue;
			var body = new PhysicsBody( Scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Dynamic, Transform = place };
			var chunk = NewChunk( part, body, pieces );
			chunk.Age = age;
			chunk.Body.Sleeping = true;
			chunk.Hold( true );
			chunk.Middle = chunk.Body.MassCenter;
			foreach ( int n in pieces )
				if ( _pieces.TryGetValue( n, out var drawn ) ) drawn.Transform = place.ToWorld( new Transform( File.Pieces[n].Centre ) );
			Watch( chunk );
		}
	}

	/// <summary>A loose part, with its pieces' shapes and weight.</summary>
	/// <summary>
	/// The tag of what lies loose in the world: pieces broken off, props, items. What a walker stands and walks on passes through them (Guerrilla's
	/// WALKER_HULL layer meets no props, items or loose pieces, havok_system_init RM; its legs and chassis push them).
	/// </summary>
	public const string LooseTag = "loose";

	/// <summary>
	/// The tag of small debris, a loose part under 10 pieces that isn't large: Guerrilla puts it on its ULTRA_LITE layer, which vehicles don't meet
	/// (havok_system_init RM; props-vs-vehicles-re.md). Ours: a part broken smaller gets it as it is made.
	/// </summary>
	public const string SmallDebrisTag = "smalldebris";

	Chunk NewChunk( int part, PhysicsBody body, List<int> pieces )
	{
		var size = Size( pieces );
		float longest = MathF.Max( size.x, MathF.Max( size.y, size.z ) ), mass = MathF.Max( 1, pieces.Sum( x => File.Pieces[x].Mass ) );
		foreach ( int n in pieces ) _shapes[n] = AddShapes( body, n );
		foreach ( var shape in body.Shapes ) shape.Tags.Add( LooseTag );
		body.RebuildMass();
		body.Mass = mass;
		(body.LinearDamping, body.AngularDamping, body.SleepThreshold) = (Drag, SpinDrag, 0.25f * M);
		var chunk = new Chunk { Part = part, Body = body, Pieces = pieces, Large = longest > 3 || size.x * size.y * size.z > 10, Mass = mass, Largest = longest };
		if ( !chunk.Large && pieces.Count < DebrisUnder )
			foreach ( var shape in body.Shapes ) shape.Tags.Add( SmallDebrisTag );
		var active = ActiveChunks;
		Stir( body.MassCenter );
		Chunks.Add( chunk );
		(chunk.Of, chunk.Listed) = (this, true);
		active.Add( chunk );
		_byPart[part] = chunk;
		return chunk;
	}

	/// <summary>How long a part takes to go, in seconds, and how far it sinks, in its own heights.</summary>
	const float GoesFor = 3, Sinks = 0.6f;

	/// <summary>A part fades: it sinks away and gets smaller, and nothing touches it any more.</summary>
	public void LetGo( Chunk chunk )
	{
		chunk.Going = GoesFor;
		chunk.Wake();
		chunk.Hold( true );
		chunk.Body.EnableSolidCollisions = false;
	}

	void Goes( Chunk chunk, float delta )
	{
		chunk.Going -= delta;
		if ( chunk.Going <= 0 )
		{
			Remove( chunk );
			return;
		}
		float gone = 1 - chunk.Going / GoesFor;
		var place = chunk.Body.Transform;
		float scale = 1 - gone * gone;
		var down = Vector3.Down * gone * Sinks * chunk.Body.GetBounds().Size.z;
		foreach ( int n in chunk.Pieces )
			if ( _pieces.TryGetValue( n, out var drawn ) ) drawn.Transform = place.ToWorld( new Transform( File.Pieces[n].Centre, Rotation.Identity, scale ) ).WithPosition( place.PointToWorld( File.Pieces[n].Centre ) + down );
	}

	/// <summary>Has all it may be drawn with ready before it breaks.</summary>
	public async Task Prepare()
	{
		Prepared = true;
		await LoadModels( Enumerable.Range( 0, File.Groups.Count ) );
		await WarmAgain();
	}

	/// <summary>
	/// Ours. Lets go of what was drawn out of sight for it (<see cref="_ahead"/>), once the viewer is far again: each switched off still
	/// costs the renderer every frame (about 50 ns: 40,000 of them, from the buildings walked past in a town, took 2 ms a frame), and
	/// didn't keep its mesh made either (s&amp;box lets a model nothing draws go after 10 s, ModelGraceSeconds, hidden or not). Its models
	/// stay; <see cref="Prepare"/> draws them out of sight again.
	/// </summary>
	public void Release()
	{
		Prepared = false;
		foreach ( var ahead in _ahead.Values ) ahead.Delete();
		_ahead.Clear();
		_warming.Clear();
	}

	/// <summary>Whether it has anything drawn out of sight.</summary>
	public bool HasAhead => _ahead.Count > 0;

	/// <summary>Draws out of sight again the models it has loaded and doesn't draw, a few at a time: they were let go (<see cref="Release"/>).</summary>
	async Task WarmAgain()
	{
		var watch = Stopwatch.StartNew();
		var models = new List<Model>();
		foreach ( var (n, model) in _groupModels )
			if ( !_groups.ContainsKey( n ) ) models.Add( model );
		foreach ( var (n, model) in _pieceModels )
			if ( !_pieces.ContainsKey( n ) && !_heapOf.ContainsKey( n ) && Structure.PartOf( n ) != Structure.Gone ) models.Add( model );
		foreach ( var model in models )
		{
			if ( _removed || !Prepared ) return;
			Warm( model );
			if ( watch.Elapsed.TotalMilliseconds < Budget ) continue;
			await GameTask.DelaySeconds( 0.005f );
			watch.Restart();
		}
	}

	/// <summary>How many models are read ahead at once.</summary>
	const int AheadAtOnce = 64;

	/// <summary>
	/// Loads what the groups are drawn with whole, all of them, and the pieces of some, a few a frame. What they are made of is read on another
	/// thread first, some at a time: made on this one from the building's file, one took 25 to 55 ms of the frame it broke in.
	/// </summary>
	async Task LoadModels( IEnumerable<int> groups )
	{
		var wanted = groups.Distinct().ToList();
		var parts = new List<(string Name, int Group, int Piece)>();
		for ( int n = 0; n < File.Groups.Count; n++ )
			if ( !_groupModels.ContainsKey( n ) ) parts.Add( ($"group_{_uid}_{n}", n, -1) );
		foreach ( int group in wanted )
		{
			if ( group < 0 ) continue;
			var (first, count) = File.Groups[group];
			for ( int n = first; n < first + count; n++ )
				if ( File.Pieces[n].Drawn && !_pieceModels.ContainsKey( n ) ) parts.Add( ($"piece_{_uid}_{n}", -1, n) );
		}
		var watch = Stopwatch.StartNew();
		async Task Pause()
		{
			if ( watch.Elapsed.TotalMilliseconds < Budget ) return;
			await GameTask.DelaySeconds( 0.005f );
			watch.Restart();
		}
		for ( int at = 0; at < parts.Count && !_removed; at += AheadAtOnce )
		{
			var some = parts.GetRange( at, Math.Min( AheadAtOnce, parts.Count - at ) );
			await MakeAhead( some.Select( x => x.Name ) );
			watch.Restart();
			foreach ( var (name, group, piece) in some )
			{
				if ( _removed ) return;
				if ( group >= 0 && !_groupModels.ContainsKey( group ) )
					using ( Slow.Time( "building models" ) ) _groupModels[group] = Load( name );
				else if ( piece >= 0 && !_pieceModels.ContainsKey( piece ) )
					using ( Slow.Time( "piece models" ) ) _pieceModels[piece] = Load( name );
				await Pause();
			}
		}
	}

	/// <summary>The models whose meshes were read ahead or made already, by their path: once made, the mount keeps them.</summary>
	static readonly HashSet<string> s_ahead = new();

	/// <summary>Has the mount read what parts' models are made of on another thread, if it can.</summary>
	async Task MakeAhead( IEnumerable<string> parts )
	{
		var paths = parts.Select( x => $"{_path}/{x}.vmdl" ).Where( s_ahead.Add ).ToList();
		if ( paths.Count == 0 || await Sandbox.Mounting.Directory.Mount( Edition.Ident ) is not { } mount ) return;
		var ahead = paths.Select( mount.GetByPath ).OfType<GeoMod.Guerrilla.IMadeAhead>().ToList();
		if ( ahead.Count == 0 ) return;
		try
		{
			await GameTask.RunInThreadAsync( () =>
			{
				foreach ( var each in ahead ) each.MakeAhead();
			} );
		}
		catch ( Exception e ) { Log.Warning( $"{_path}: {e.Message}" ); }
		await GameTask.MainThread();
	}

	Model Load( string part )
	{
		if ( (Models is null ? Model.Load( $"{_path}/{part}.vmdl" ) : Models( part )) is not { IsError: false } model ) return null;
		Warm( model );
		return model;
	}

	/// <summary>Draws a model out of sight for a while, so its meshes are made before it is used.</summary>
	void Warm( Model model )
	{
		if ( _removed || _ahead.ContainsKey( model ) ) return;
		var ahead = new SceneObject( Scene.SceneWorld, model, new Transform( Vector3.Down * OutOfSight ) );
		ahead.Flags.CastShadows = false;
		_ahead[model] = ahead;
		_warming.Add( (ahead, Time.Now + SwitchOffAfter) );
	}

	bool HasModels( IEnumerable<int> pieces )
	{
		for ( int n = 0; n < File.Groups.Count; n++ )
			if ( !_groupModels.ContainsKey( n ) ) return false;
		return pieces.All( n => GroupReady( File.Pieces[n].Group ) );
	}

	bool GroupReady( int group )
	{
		if ( group < 0 ) return true;
		var (first, count) = File.Groups[group];
		for ( int n = first; n < first + count; n++ )
			if ( File.Pieces[n].Drawn && !_pieceModels.ContainsKey( n ) ) return false;
		return true;
	}

	/// <summary>How many times a piece was drawn or drawn again: a part's pieces are put where it is again after any (<see cref="Chunk.DrawnAt"/>).</summary>
	int _drawings;

	SceneObject Draw( Model model, Transform place )
	{
		if ( model is null ) return null;
		_drawings++;
		// A new one costs far more than one that is there
		if ( !_ahead.Remove( model, out var drawn ) ) return new SceneObject( Scene.SceneWorld, model, place );
		drawn.Transform = place;
		drawn.Flags.CastShadows = true;
		drawn.RenderingEnabled = true;
		return drawn;
	}

	/// <summary>Keeps what drew pieces a little while before it is deleted (<see cref="_handing"/>).</summary>
	void HandOver( SceneObject drawn )
	{
		if ( drawn is not null && drawn.IsValid() ) _handing.Add( (drawn, Time.Now + HandOverFor, HandOverFrames) );
	}

	/// <summary>Deletes what was kept once its time is up.</summary>
	static void Retire( List<(SceneObject Drawn, float Until, int Frames)> kept )
	{
		for ( int k = kept.Count - 1; k >= 0; k-- )
		{
			var (drawn, until, frames) = kept[k];
			if ( --frames > 0 || Time.Now < until )
			{
				kept[k] = (drawn, until, frames);
				continue;
			}
			if ( drawn.IsValid() ) drawn.Delete();
			kept.RemoveAt( k );
		}
	}

	/// <summary>
	/// A piece a swarm took fades and is gone: rfg_mover::delete_subpieces (Re-Mars-tered 0x72F300) fades each subpiece it deletes over
	/// rand(0.3, 0.6) s (0x1650404, 0x1650408), with the nano rifle's material effect on one it hit (flag 0x8000; weapons_get_nano_material_effect
	/// 0x72F37A, reconstructor_shards). One in a heap, drawn by none of its own, is drawn again for it.
	/// </summary>
	/// <param name="place">Where its part is.</param>
	void Fade( int n, Transform place )
	{
		var at = place.ToWorld( new Transform( File.Pieces[n].Centre ) );
		if ( !_pieces.Remove( n, out var drawn ) ) drawn = _heapOf.ContainsKey( n ) ? Draw( _pieceModels.GetValueOrDefault( n ), at ) : null;
		if ( drawn is null || !drawn.IsValid() ) return;
		float fades = Game.Random.Float( 0.3f, 0.6f );
		drawn.Flags.CastShadows = false;
		_fading.Add( (drawn, Time.Now + fades, 1) );
		Dissolves?.Invoke( drawn, place.PointToWorld( Structure.HitAt( n ) ), fades );
	}

	/// <summary>Switches off what is out of sight once its meshes are made, unless it has been used since.</summary>
	void SwitchOffAhead()
	{
		for ( int k = _warming.Count - 1; k >= 0; k-- )
		{
			var (drawn, until) = _warming[k];
			if ( Time.Now < until ) continue;
			if ( drawn.IsValid() && _ahead.ContainsValue( drawn ) ) drawn.RenderingEnabled = false;
			_warming.RemoveAt( k );
		}
	}

	/// <summary>Draws it in its groups, and those with something missing in their pieces.</summary>
	void DrawBroken()
	{
		if ( Broken ) return;
		Broken = true;
		for ( int n = 0; n < File.Groups.Count; n++ )
		{
			var (first, count) = File.Groups[n];
			bool whole = true;
			for ( int k = first; k < first + count; k++ ) whole &= !Structure.IsLoose( k );
			if ( !whole ) DrawPieces( n );
			else if ( Draw( _groupModels.GetValueOrDefault( n ), Place ) is { } drawn ) _groups[n] = drawn;
		}
		Breaks?.Invoke();
	}

	void DrawPieces( int group )
	{
		var (first, count) = File.Groups[group];
		for ( int n = first; n < first + count; n++ )
			if ( !_pieces.ContainsKey( n ) && !_heapOf.ContainsKey( n ) && Structure.PartOf( n ) != Structure.Gone && Draw( _pieceModels.GetValueOrDefault( n ), Place.ToWorld( new Transform( File.Pieces[n].Centre ) ) ) is { } drawn ) _pieces[n] = drawn;
	}

	/// <summary>Sets loose what no longer leads to the ground.</summary>
	public void Settle()
	{
		using var slow = Slow.Time( "settling" );
		// The biggest first, as they don't all come loose in one frame
		bool fell = false;
		var settled = Structure.Settle();
		Hush( settled );
		if ( settled.Count > 1 ) settled.Sort( ( a, b ) => b.Pieces.Count.CompareTo( a.Pieces.Count ) );
		foreach ( var (part, was, pieces) in settled )
		{
			fell |= was == 0 && !Quiet( part );
			if ( was == 0 && pieces.Count > 0 && CameOff is { } off && !Quiet( part ) )
			{
				var middle = Vector3.Zero;
				foreach ( int n in pieces ) middle += File.Pieces[n].Centre;
				off( this, Place.PointToWorld( middle / pieces.Count ) );
			}
			if ( was == 0 && pieces.Count > 0 ) PiecesOff?.Invoke( this, pieces );
			// What is loose but not there yet stays solid till it is made (MakeChunk takes its shapes): taking each shape out of the
			// collision of what stands went through all that touches it, thousands of parts as a building comes down (Box3D's
			// b3ResetProxy), and the shapes went twice, as MakeChunk takes them anyway: 108 ms in the frame a bridge's foot was blown up (ours)
			_waiting.Add( (part, was) );
		}
		if ( _waiting.Count > 0 && !_making ) _ = MakeLoose();
		if ( fell ) Fell?.Invoke();
	}

	async Task MakeLoose()
	{
		_making = true;
		var watch = Stopwatch.StartNew();
		while ( _waiting.Count > 0 && !_removed )
		{
			var (part, was) = _waiting[0];
			var pieces = Structure.PiecesOf( part ).ToList();
			if ( !HasModels( pieces ) )
			{
				await LoadModels( pieces.Select( x => File.Pieces[x].Group ) );
				await GameTask.DelaySeconds( MadeIn );
				if ( _removed ) return;
				watch.Restart();
				// It may have fallen apart further in the meantime
				pieces = Structure.PiecesOf( part ).ToList();
			}
			_waiting.RemoveAt( 0 );
			using ( Slow.Time( "breaking" ) )
			{
				DrawBroken();
				if ( pieces.Count > 0 ) MakeChunk( part, was == 0 ? null : Lists( pieces[0], ChunkOf( was ) ), pieces, was != 0 );
			}
			if ( watch.Elapsed.TotalMilliseconds < BreakBudget ) continue;
			// What else comes loose does in the frames after
			await GameTask.DelaySeconds( 0.005f );
			if ( _removed ) return;
			watch.Restart();
		}
		_making = false;
	}

	/// <summary>From how many pieces that come off so many what they come off is held still for it.</summary>
	const int ManyOff = 100000;

	/// <param name="loose">Whether its pieces were loose already: they leave whatever part lists them.</param>
	void MakeChunk( int part, Chunk from, List<int> pieces, bool loose )
	{
		bool quiet = _quietParts.Remove( part );
		if ( from is null && !quiet ) Lost?.Invoke( this, pieces );
		// Each shape that goes has what moves weighed anew, all of it
		var moves = from?.Body is { } body0 && body0.IsValid() && body0.BodyType == PhysicsBodyType.Dynamic && (long)pieces.Count * from.Pieces.Count > ManyOff ? body0 : null;
		var (was, turned, asleep) = moves is null ? default : (moves.Velocity, moves.AngularVelocity, moves.Sleeping);
		if ( moves is not null ) moves.BodyType = PhysicsBodyType.Static;
		foreach ( int n in pieces )
		{
			if ( _shapes.Remove( n, out var shapes ) )
				foreach ( var shape in shapes )
				{
					_held.Remove( shape );
					if ( shape.IsValid() ) shape.Remove();
				}
			int group = File.Pieces[n].Group;
			if ( !_groups.Remove( group, out var whole ) ) continue;
			HandOver( whole );
			DrawPieces( group );
		}
		if ( moves is not null )
		{
			moves.BodyType = PhysicsBodyType.Dynamic;
			(moves.Velocity, moves.AngularVelocity) = (was, turned);
			if ( asleep ) moves.Sleeping = true;
		}
		var place = from?.Body is { } old && old.IsValid() ? old.Transform : Place;
		if ( loose )
		{
			var off = pieces.ToHashSet();
			int left = from is null ? 0 : from.Pieces.RemoveAll( off.Contains );
			// Ours: pieces another part lists still are taken out of it too, else that part, once awake, draws them where it is
			if ( left < pieces.Count )
				for ( int k = Chunks.Count - 1; k >= 0; k-- )
				{
					var other = Chunks[k];
					if ( other == from || other.Pieces.RemoveAll( off.Contains ) == 0 ) continue;
					if ( other.Pieces.Count == 0 ) Drop( other );
					else Weigh( other );
				}
			if ( from is not null )
			{
				if ( from.Pieces.Count == 0 ) Drop( from );
				else Weigh( from );
			}
		}
		if ( pieces.All( _dissolving.Contains ) )
		{
			foreach ( int n in pieces )
			{
				_dissolving.Remove( n );
				Structure.TakePush( new[] { n } );
				Fade( n, place );
			}
			Structure.Remove( part );
			return;
		}
		if ( pieces.All( Structure.IsGlass ) )
		{
			Shatter( part, pieces, place );
			return;
		}
		var size = Size( pieces );
		float longest = MathF.Max( size.x, MathF.Max( size.y, size.z ) ), mass = MathF.Max( 1, pieces.Sum( x => File.Pieces[x].Mass ) );
		bool small = longest < 1.5f || size.x * size.y * size.z < 0.1f || mass < 200;
		if ( small && pieces.Count <= 2 && !quiet && Crowded?.Invoke() == true )
		{
			foreach ( int n in pieces )
			{
				Structure.TakePush( new[] { n } );
				Vanishes( n, place.PointToWorld( File.Pieces[n].Centre ) );
				if ( _pieces.Remove( n, out var drawn ) ) drawn.Delete();
			}
			Structure.Remove( part );
			return;
		}
		var body = new PhysicsBody( Scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Dynamic, Transform = place };
		var chunk = NewChunk( part, body, pieces );
		var push = Structure.TakePush( pieces );
		if ( from is not null && from.Body.IsValid() )
		{
			// What it broke off on doesn't slow it
			(body.Velocity, body.AngularVelocity) = (from.Body.GetVelocityAtPoint( body.MassCenter ), from.Body.AngularVelocity);
			if ( GoesThrough && from.Blows.Count > 0 )
			{
				var (velocity, spin) = from.Before( body.MassCenter );
				float keeps = from.Blows.Sum( x => x.Weight * (x.Other is null ? GroundGives : 1) ) / MathF.Max( 0.0001f, from.Blows.Sum( x => x.Weight ) );
				(body.Velocity, body.AngularVelocity) = (Vector3.Lerp( body.Velocity, velocity, keeps ), Vector3.Lerp( body.AngularVelocity, spin, keeps ));
			}
		}
		// A push gives it no more than 20 metres a second
		if ( push.Length > 0.01f ) body.Velocity += place.NormalToWorld( push.Normal ) * MathF.Min( 20, push.Length / body.Mass ) * M;
		if ( from is not null ) (chunk.Heavy, chunk.HeavyFor, chunk.SliceIn, chunk.HasHit) = (from.Heavy, from.HeavyFor, from.SliceIn, from.HasHit);
		if ( from is null && !quiet && Structure.TornAt( pieces ) is { } torn )
		{
			bool pushed = push.LengthSquared > mass;
			bool leans = chunk.Large && Lean( chunk, pieces );
			if ( chunk.Large && !pushed && !leans ) Tip( chunk, torn );
			ComesOff( chunk, torn, pieces, pushed );
		}
		(chunk.Velocity, chunk.Spin, chunk.Middle) = (body.Velocity, body.AngularVelocity, body.MassCenter);
		Watch( chunk );
		if ( quiet ) CameLoose?.Invoke( this );
	}

	/// <summary>How big pieces are together, in metres.</summary>
	Vector3 Size( List<int> pieces )
	{
		var box = File.Pieces[pieces[0]].Box;
		foreach ( int n in pieces ) box = box.AddBBox( File.Pieces[n].Box );
		return box.Size / M;
	}

	/// <summary>A part is lighter by what came off it.</summary>
	void Weigh( Chunk chunk )
	{
		if ( !chunk.Body.IsValid() || chunk.Pieces.Count == 0 ) return;
		var (velocity, spin) = (chunk.Body.GetVelocityAtPoint( chunk.Body.MassCenter ), chunk.Body.AngularVelocity);
		chunk.Mass = MathF.Max( 1, chunk.Pieces.Sum( x => File.Pieces[x].Mass ) );
		var size = Size( chunk.Pieces );
		chunk.Largest = MathF.Max( size.x, MathF.Max( size.y, size.z ) );
		chunk.Large &= chunk.Largest > 3 || size.x * size.y * size.z > 10;
		chunk.Body.RebuildMass();
		chunk.Body.Mass = chunk.Mass;
		(chunk.Body.Velocity, chunk.Body.AngularVelocity) = (velocity, spin);
	}

	/// <summary>The name of a material's colour texture, as the mount has it (textures/(name).vtex); null if it has none.</summary>
	static string TextureName( Material material )
	{
		var path = material?.GetTexture( "g_tColor" )?.ResourcePath;
		if ( string.IsNullOrEmpty( path ) ) return null;
		int start = path.LastIndexOf( '/' ) + 1, end = path.LastIndexOf( '.' );
		return end > start ? path[start..end] : null;
	}

	/// <summary>Glass that comes loose is in shards at once.</summary>
	/// <param name="place">Where the part is.</param>
	void Shatter( int part, List<int> pieces, Transform place )
	{
		using var slow = Slow.Time( "glass" );
		foreach ( int n in pieces )
		{
			var piece = File.Pieces[n];
			var push = place.Rotation * Structure.TakePush( new[] { n } );
			var material = _pieceModels.GetValueOrDefault( n )?.Materials.FirstOrDefault();
			var at = place.PointToWorld( Structure.HitAt( n ) );
			if ( HitEffectLists.Now is { } lists ) Hits?.Happens( piece.Material, "shatter", lists.SizeOf( piece.Material, "shatter", MathF.Max( piece.Box.Size.x, MathF.Max( piece.Box.Size.y, piece.Box.Size.z ) ) / M ), null, at,
					texture: TextureName( material ) );
			foreach ( var hull in piece.Hulls ) GlassShards.Shatter( Scene, place.ToWorld( new Transform( piece.Centre ) ), hull, material, at, push );
			if ( _pieces.Remove( n, out var drawn ) ) drawn.Delete();
		}
		Structure.Remove( part );
	}

	/// <summary>Has the loose parts drawn where they are, breaks those that hit something, and what stands where it can't carry itself.</summary>
	public void Update( WorldStreamer world, float delta )
	{
		using ( Slow.Time( "switching off" ) ) SwitchOffAhead();
		Retire( _handing );
		Retire( _fading );
		using ( Slow.Time( "growing" ) ) Grow( delta );
		_updating.Clear();
		_updating.AddRange( ActiveChunks );
		// Each step's time is added up over the parts and told once (Slow.Add): a timing of its own for each step of each of thousands of
		// loose parts cost milliseconds a frame
		long removing = 0, going = 0, drawing = 0, calming = 0, hits = 0, through = 0, leaning = 0, pressing = 0, lying = 0;
		int removed = 0, gone = 0, drawn = 0, looked = 0, lain = 0;
		_frame++;
		foreach ( var chunk in _updating )
		{
			if ( chunk.Dozes && (chunk.Number + _frame) % DozeEvery != 0 ) continue;
			long at = Stopwatch.GetTimestamp(), now;
			if ( !chunk.Body.IsValid() )
			{
				Remove( chunk );
				removing += Stopwatch.GetTimestamp() - at;
				removed++;
				continue;
			}
			if ( chunk.Going > 0 )
			{
				Goes( chunk, delta );
				going += Stopwatch.GetTimestamp() - at;
				gone++;
				continue;
			}
			bool asleep = chunk.Body.Sleeping;
			var place = default( Transform );
			if ( !asleep )
			{
				at = Stopwatch.GetTimestamp();
				place = chunk.Body.Transform;
				// One that hasn't moved has its pieces where they are (ours): of thousands awake as a building comes down, many lie nearly still
				// a while before they sleep, and each piece put anew cost a microsecond, and its drawing was looked at again
				if ( !Unmoved( chunk, place ) )
				{
					foreach ( int n in chunk.Pieces )
						if ( _pieces.TryGetValue( n, out var piece ) ) piece.Transform = place.ToWorld( new Transform( File.Pieces[n].Centre ) );
					(chunk.DrawnAt, chunk.DrawnWith) = (place, _drawings);
					drawn++;
				}
				drawing += Stopwatch.GetTimestamp() - at;
			}
			// One asleep that nothing touches, not leaning over nor heavy, stays as it is: its physics isn't asked again until it wakes
			if ( asleep && chunk.Touches.Count == 0 && chunk.Leans is null && chunk.Heavy == 0 )
			{
				(chunk.Resting, chunk.Slowed) = (0, 1);
				Press( chunk, delta );
				(chunk.WasVelocity, chunk.WasSpin, chunk.WasMiddle) = (chunk.Velocity, chunk.Spin, chunk.Middle);
				(chunk.Velocity, chunk.Spin) = (Vector3.Zero, Vector3.Zero);
				Plough( chunk );
				// One held still that nothing touched goes nowhere: nothing more is asked of it, its physics least of all, until it is let go,
				// touched, turned or goes (ours: of 16,500 parts 16,000 were held far away, and asking each whether it slept and what held it
				// cost 4 to 6 ms a frame)
				if ( chunk.Held ) chunk.Lie( _heapTurn );
				chunk.Dozes = chunk.Mass < PressesFrom;
				lying += Stopwatch.GetTimestamp() - at;
				lain++;
				continue;
			}
			chunk.Dozes = false;
			looked++;
			at = Stopwatch.GetTimestamp();
			// What its physics has, asked once: each ask goes to the physics, and they were asked a dozen times over
			var moving = asleep ? default : new Moving( chunk.Body.Velocity, chunk.Body.AngularVelocity, place.Rotation, chunk.Body.MassCenter );
			var middle = asleep ? chunk.Body.MassCenter : moving.Middle;
			if ( !asleep )
			{
				CalmDown( chunk, delta, moving );
				Rest( chunk, delta, moving );
			}
			else chunk.Resting = 0;
			// By how far it went, not how fast it is: what jostles in a heap is fast one moment and slow the next, and goes nowhere
			if ( (chunk.StirSampled += delta) >= StirSample )
			{
				bool went = middle.Distance( chunk.StirFrom ) / M / chunk.StirSampled >= StirsFrom;
				chunk.Stirring = went ? chunk.Stirring + chunk.StirSampled : 0;
				(chunk.StirFrom, chunk.StirSampled) = (middle, 0);
			}
			if ( chunk.Stirring > 0 && chunk.Stirring < StirsFor ) Stir( chunk.Middle );
			now = Stopwatch.GetTimestamp();
			calming += now - at;
			Hit( world, chunk );
			at = Stopwatch.GetTimestamp();
			hits += at - now;
			GoThrough( world, chunk, delta );
			now = Stopwatch.GetTimestamp();
			through += now - at;
			UpdateHeavy( chunk, delta );
			UpdateLean( chunk );
			at = Stopwatch.GetTimestamp();
			leaning += at - now;
			Press( chunk, delta );
			pressing += Stopwatch.GetTimestamp() - at;
			(chunk.WasVelocity, chunk.WasSpin, chunk.WasMiddle) = (chunk.Velocity, chunk.Spin, chunk.Middle);
			(chunk.Velocity, chunk.Spin, chunk.Middle) = (chunk.Body.Velocity, chunk.Body.AngularVelocity, chunk.Body.MassCenter);
			Plough( chunk );
			if ( chunk.Held && chunk.Leans is null && chunk.Heavy == 0 ) chunk.Lie( _heapTurn );
		}
		// What lies now is out of what is gone through
		var active = ActiveChunks;
		int kept = 0;
		for ( int k = 0; k < active.Count; k++ )
		{
			var chunk = active[k];
			if ( !chunk.Lies )
			{
				active[kept++] = chunk;
				continue;
			}
			chunk.Listed = false;
			// What lies still casts its shadow again
			if ( chunk.Shadowless ) Shade( chunk, true );
			LyingAround = LyingCount == 0 ? new BBox( chunk.Middle, chunk.Middle ) : new BBox( Vector3.Min( LyingAround.Mins, chunk.Middle ), Vector3.Max( LyingAround.Maxs, chunk.Middle ) );
			LyingCount++;
			if ( !chunk.Large ) LyingSmall++;
		}
		active.RemoveRange( kept, active.Count - kept );
		Slow.Add( "removing", removing, removed );
		Slow.Add( "going", going, gone );
		Slow.Add( "parts drawn", drawing, drawn );
		Slow.Add( "calming", calming, looked );
		Slow.Add( "hits", hits, looked );
		Slow.Add( "going through", through, looked );
		Slow.Add( "leaning", leaning, looked );
		Slow.Add( "pressing", pressing, looked );
		Slow.Add( "lying", lying, lain );
		// Only one with something to test or settle: hundreds stand that nothing happens to
		if ( Structure.StandingBroke || _testAt >= 0 || _under )
			using ( Slow.Time( "carrying" ) ) Test();
		if ( Structure.Unsettled ) Settle();
		UpdateHeaps( delta );
	}

	/// <summary>Slower than this, in metres a second, for so long and a part in a heap is held back until it rests.</summary>
	const float StillUnder = 0.3f, StillFor = 1, Drag = 0.1f, SpinDrag = 0.5f, StillDrag = 4;

	/// <summary>Moved less than this (metres, degrees) for so long (seconds), and a part is put to sleep.</summary>
	const float RestWithin = 0.03f, RestTurnWithin = 3, RestFor = 2;

	/// <summary>
	/// How long nothing within so many metres may have moved (faster than <see cref="StirsFrom"/>), been pushed or come loose, in seconds,
	/// before a part is put to sleep: Box3D's B3_TIME_TO_SLEEP. Putting a body to sleep puts all it touches to sleep with it (b3Body_SetAwake,
	/// b3TrySleepIsland), and parts a rocket threw stopped dead in the air as those still round them, of other buildings too, were put to sleep
	/// again (ours). Looked at in cells of so many metres.
	/// </summary>
	const float CalmFor = 0.5f, CalmReach = 50, StirCell = 25;

	/// <summary>
	/// From how fast, in metres a second, a part keeps those round it awake, and for how long at most, in seconds: by how far it went
	/// in so long (seconds), faster than a heap's parts jostle, and not one that never stops. Of thousands a few always jostle, at up to
	/// 2 m/s going a few centimetres; a long thin one spins where it lies, one rolls on in a hollow; and they held all of it awake. What a
	/// blast throws comes down sooner.
	/// </summary>
	const float StirsFrom = 1, StirsFor = 3, StirSample = 0.25f;

	/// <summary>When something last moved, was pushed or came loose in each cell, of all buildings.</summary>
	static readonly Dictionary<(int, int, int), float> s_stirred = new();

	static (int, int, int) StirCellOf( Vector3 at ) => ((int)MathF.Floor( at.x / (StirCell * M) ), (int)MathF.Floor( at.y / (StirCell * M) ), (int)MathF.Floor( at.z / (StirCell * M) ));

	static void Stir( Vector3 at )
	{
		// What a game long gone stirred, or long ago, is let go of now and then
		if ( s_stirred.Count > 4096 )
		{
			s_stale.Clear();
			foreach ( var (cell, time) in s_stirred )
				if ( Time.Now - time > CalmFor || time > Time.Now ) s_stale.Add( cell );
			foreach ( var cell in s_stale ) s_stirred.Remove( cell );
		}
		s_stirred[StirCellOf( at )] = Time.Now;
	}

	static readonly List<(int, int, int)> s_stale = new();

	/// <summary>Whether nothing near a place moved for a while (<see cref="CalmFor"/>).</summary>
	static bool CalmAt( Vector3 at )
	{
		var (x, y, z) = StirCellOf( at );
		int reach = (int)MathF.Ceiling( CalmReach / StirCell );
		for ( int i = -reach; i <= reach; i++ )
			for ( int j = -reach; j <= reach; j++ )
				for ( int k = -1; k <= 1; k++ )
					if ( s_stirred.TryGetValue( (x + i, y + j, z + k), out float time ) && Time.Now - time < CalmFor && time <= Time.Now ) return false;
		return true;
	}

	/// <summary>
	/// Puts to sleep a part that has stopped, by where it is rather than by its speed: lying among others the physics doesn't always do
	/// it, one caught in something keeps a speed without going anywhere, and an awake one costs its physics and its drawing every frame.
	/// A hit wakes it again. Not one leaning over, nor a heavy one: it may only just have begun to go over.
	/// </summary>
	/// <summary>How an awake part moves this frame, as its physics has it.</summary>
	readonly record struct Moving( Vector3 Velocity, Vector3 Spin, Rotation Rotation, Vector3 Middle );

	/// <summary>Whether a part is where its pieces were last put, nearer than can be seen, and its building drew nothing since.</summary>
	bool Unmoved( Chunk chunk, Transform place ) => chunk.DrawnWith == _drawings
		&& place.Position.DistanceSquared( chunk.DrawnAt.Position ) < DrawnWithin * DrawnWithin
		&& (place.Rotation.Forward - chunk.DrawnAt.Rotation.Forward).LengthSquared < TurnedWithin
		&& (place.Rotation.Up - chunk.DrawnAt.Rotation.Up).LengthSquared < TurnedWithin;

	/// <summary>Nearer than these its pieces aren't put anew: a hundredth of an inch, and 0.006 degrees (squared, of a way's change).</summary>
	const float DrawnWithin = 0.01f, TurnedWithin = 1e-8f;

	/// <summary>Of one awake (<paramref name="now"/>, as its physics has it).</summary>
	static void Rest( Chunk chunk, float delta, Moving now )
	{
		if ( chunk.Held || chunk.Leans is not null || chunk.Mass >= PressesFrom )
		{
			chunk.Resting = 0;
			return;
		}
		bool moved = now.Middle.Distance( chunk.RestingAt ) / M > RestWithin
			|| Vector3.GetAngle( now.Rotation * Vector3.Forward, chunk.RestingAs * Vector3.Forward ) > RestTurnWithin
			|| Vector3.GetAngle( now.Rotation * Vector3.Up, chunk.RestingAs * Vector3.Up ) > RestTurnWithin;
		// One put to sleep that woke where it was and isn't going anywhere sleeps again at once (ours): each sleeps by its own clock, and among
		// others one still awake wakes those it touches, so of a building that came down 3,100 parts were still awake a minute after, each
		// asleep for a frame every 2 s. What hits or pushes it gives it a speed, and it stays awake; while others round it move it waits.
		if ( chunk.Rested )
		{
			if ( !moved && now.Velocity.Length / M + now.Spin.Length * chunk.Largest / 2 < StillUnder )
			{
				if ( CalmAt( chunk.Middle ) ) Sleep( chunk );
				return;
			}
			chunk.Rested = false;
		}
		if ( chunk.Resting == 0 || moved )
		{
			(chunk.Resting, chunk.RestingAt, chunk.RestingAs) = (delta, now.Middle, now.Rotation);
			return;
		}
		chunk.Resting += delta;
		if ( chunk.Resting < RestFor || !CalmAt( chunk.Middle ) ) return;
		Sleep( chunk );
		chunk.Rested = true;
	}

	static void Sleep( Chunk chunk )
	{
		var body = chunk.Body;
		// It falls as it did when it wakes
		(chunk.Resting, chunk.Still) = (0, 0);
		(body.LinearDamping, body.AngularDamping) = (Drag, SpinDrag);
		(body.Velocity, body.AngularVelocity) = (Vector3.Zero, Vector3.Zero);
		body.Sleeping = true;
	}

	/// <summary>A heap of parts that keep nudging each other comes to rest. Of one awake.</summary>
	static void CalmDown( Chunk chunk, float delta, Moving now )
	{
		// A heavy one may only just have begun to go over
		if ( chunk.Held || chunk.Mass >= PressesFrom ) return;
		bool still = now.Velocity.Length / M + now.Spin.Length * chunk.Largest / 2 < StillUnder;
		bool was = chunk.Still >= StillFor;
		chunk.Still = still ? chunk.Still + delta : 0;
		if ( was == chunk.Still >= StillFor ) return;
		(chunk.Body.LinearDamping, chunk.Body.AngularDamping) = was ? (Drag, SpinDrag) : (StillDrag, StillDrag);
	}

	/// <summary>A place in the world, to a part's pieces.</summary>
	public Vector3 ToPart( int part, Vector3 at )
	{
		var body = part == 0 ? null : ChunkOf( part )?.Body;
		return body.IsValid() ? body.Transform.PointToLocal( at ) : Place.PointToLocal( at );
	}

	/// <summary>A way in the world, to a part's pieces.</summary>
	public Vector3 WayToPart( int part, Vector3 way )
	{
		var body = part == 0 ? null : ChunkOf( part )?.Body;
		return body.IsValid() ? body.Transform.NormalToLocal( way ) : Place.NormalToLocal( way );
	}

	/// <summary>The parts there are within reach of a place.</summary>
	public IEnumerable<int> PartsNear( Vector3 at, float radius )
	{
		if ( Box.ClosestPoint( at ).Distance( at ) <= radius ) yield return 0;
		foreach ( var chunk in Chunks )
			if ( chunk.Body.IsValid() && chunk.Body.GetBounds().ClosestPoint( at ).Distance( at ) <= radius ) yield return chunk.Part;
	}

	/// <summary>How much faster a loose part gets from an explosion at most, in metres a second (explosion_modify_impulses 0x6E1E50's limit, from rfg_dyn_apply_point_impulse 0x7124D0).</summary>
	const float PushedAtMost = 20;

	/// <summary>
	/// An explosion pushes the loose parts it reached by what <see cref="Structure.Explode"/> gave each of their pieces: Guerrilla adds those up
	/// and pushes the part with them at the blast, no faster than <see cref="PushedAtMost"/> (rfg_dyn_apply_explosion 0x7330B0). Each piece of
	/// a part counts, so a part of many is pushed as hard as they are together. After Explode, before Settle: what comes off has it as well.
	/// </summary>
	/// <param name="at">Where it went off, in the world.</param>
	public void PushLoose( Vector3 at )
	{
		foreach ( var chunk in Chunks )
		{
			if ( !chunk.Body.IsValid() || chunk.Held || chunk.Going > 0 ) continue;
			var push = chunk.Body.Rotation * Structure.TakePush( chunk.Pieces, true );
			float mass = chunk.Body.Mass;
			if ( push.Length < 0.01f || mass <= 0 ) continue;
			Stir( chunk.Middle );
			chunk.Dozes = false;
			chunk.Body.Sleeping = false;
			chunk.Body.ApplyImpulseAt( at, push.Normal * MathF.Min( push.Length / mass, PushedAtMost ) * mass * M );
			chunk.Velocity = chunk.Body.Velocity;
		}
	}

	/// <summary>Something pushed a piece, in kilogram metres a second: if it is of a loose part, the part moves (what stands doesn't).</summary>
	public void Push( int piece, Vector3 place, Vector3 impulse )
	{
		if ( ChunkOf( Structure.PartOf( piece ) ) is not { Held: false, Going: <= 0 } chunk || !chunk.Body.IsValid() ) return;
		Stir( place );
		chunk.Dozes = false;
		chunk.Body.Sleeping = false;
		chunk.Body.ApplyImpulseAt( place, impulse * M );
	}

	/// <summary>
	/// The loose part that lists a piece: mostly that of the part it was in (<paramref name="likely"/>), but not always (ours). A part that
	/// came loose may fall apart again before it is made, and what comes off it then is listed by the part it came off first; and a piece
	/// that came back to its building was left in that one. Such a part, once awake, drew pieces that were another's where it was, tens to
	/// hundreds of metres off, and its own was gone.
	/// </summary>
	Chunk Lists( int n, Chunk likely )
	{
		if ( likely is not null && likely.Pieces.Contains( n ) ) return likely;
		foreach ( var chunk in Chunks )
			if ( chunk.Pieces.Contains( n ) ) return chunk;
		return likely;
	}

	/// <summary>
	/// A loose part none of whose pieces are left in it: its body goes, but not its part, whose number may be another's by now, nor any
	/// piece's drawing (ours).
	/// </summary>
	void Drop( Chunk chunk )
	{
		Forget( chunk );
		if ( chunk.Body.IsValid() ) chunk.Body.Remove();
	}

	/// <summary>A loose part out of what is gone through.</summary>
	void Forget( Chunk chunk )
	{
		Chunks.Remove( chunk );
		if ( chunk.Listed ) ActiveChunks.Remove( chunk );
		else if ( chunk.Of == this )
		{
			LyingCount--;
			if ( !chunk.Large ) LyingSmall--;
		}
		(chunk.Of, chunk.Listed) = (null, false);
		if ( _byPart.TryGetValue( chunk.Part, out var listed ) && listed == chunk ) _byPart.Remove( chunk.Part );
	}

	public void Remove( Chunk chunk )
	{
		Forget( chunk );
		foreach ( int n in chunk.Pieces )
		{
			if ( _shapes.Remove( n, out var shapes ) )
				foreach ( var shape in shapes ) _held.Remove( shape );
			if ( _pieces.Remove( n, out var drawn ) ) drawn.Delete();
		}
		Structure.Remove( chunk.Part );
		if ( chunk.Body.IsValid() ) chunk.Body.Remove();
	}

	/// <summary>Takes it all away.</summary>
	public void Remove()
	{
		_removed = true;
		// What lies there comes back with it
		foreach ( var chunk in Chunks )
		{
			if ( !chunk.Body.IsValid() ) continue;
			if ( chunk.Going <= 0 ) Structure.Lay[chunk.Part] = (chunk.Body.Transform, chunk.Age);
			chunk.Body.Remove();
		}
		Chunks.Clear();
		_active?.Clear();
		(LyingCount, LyingSmall) = (0, 0);
		foreach ( var shapes in _shapes.Values )
			foreach ( var shape in shapes ) _held.Remove( shape );
		foreach ( var ahead in _ahead.Values ) ahead.Delete();
		_ahead.Clear();
		foreach ( var drawn in _groups.Values ) drawn.Delete();
		RemoveHeaps();
		foreach ( var drawn in _pieces.Values ) drawn.Delete();
		foreach ( var kept in new[] { _handing, _fading } )
		{
			foreach ( var (drawn, _, _) in kept )
				if ( drawn.IsValid() ) drawn.Delete();
			kept.Clear();
		}
		if ( _body.IsValid() ) _body.Remove();
	}
}
