using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Runs Guerrilla's effects on what is loaded of its world, and has the nearest of each sound heard.</summary>
public sealed class EffectSystem : GameObjectSystem<EffectSystem>
{
	/// <summary>How often it is worked out which are heard, in seconds.</summary>
	const float Each = 0.25f;
	/// <summary>One that is heard already counts as this much nearer.</summary>
	const float Keeps = 0.9f;

	sealed class Zone
	{
		public ZoneData Data;
		public List<EffectHost> Hosts = new();
		public List<GuerrillaEffect> Placed = new();
	}

	readonly Dictionary<string, Zone> _zones = new();
	readonly HashSet<EffectHost> _started = new();
	readonly Kiosks _kiosks = new();
	/// <summary>Lists filled again each frame.</summary>
	readonly List<(string Name, ZoneData Data)> _there = new();
	readonly List<string> _gone = new();
	readonly List<EffectHost> _kioskHosts = new();
	readonly List<(GuerrillaEffect Effect, float Until)> _onceNow = new();
	EffectLists _lists;
	string _edition;
	float _since;

	/// <summary>
	/// Whether it is night, when what only runs at night does: 18:00 to 06:00, Guerrilla's game_clock_get_time_of_day (RM 0x7C15E0) on the hour,
	/// here the world's <see cref="WorldLook.Hour"/>.
	/// </summary>
	public bool Night { get; private set; }

	static bool IsNight( float hour ) => hour >= 18 || hour < 6;

	public EffectSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 5, Update, "Guerrilla's effects" );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		if ( _edition != Edition.Ident ) _ = Read();
		if ( _lists is null ) return;
		// Night-only ones start as night comes and stop as it goes
		if ( IsNight( WorldLook.Hour ) != Night )
		{
			Night = !Night;
			foreach ( var host in _started ) host.SetNight( Night );
		}
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		_there.Clear();
		if ( world.IsValid() ) world.ZonesInto( _there );
		_gone.Clear();
		foreach ( var (name, zone) in _zones )
			if ( !_there.Contains( (name, zone.Data) ) ) _gone.Add( name );
		foreach ( var name in _gone )
		{
			Stop( _zones[name] );
			_zones.Remove( name );
		}
		foreach ( var (name, data) in _there )
			if ( !_zones.ContainsKey( name ) ) _zones[name] = Begin( name, data );

		foreach ( var (name, zone) in _zones )
			foreach ( var host in zone.Hosts )
			{
				if ( !host.Ready ) continue;
				if ( _started.Add( host ) ) host.Start( Night );
				// Only what is loose ever is elsewhere
				if ( host.Thing.Prop is null ) continue;
				if ( world.WhereIs( name, host.Number ) is { } where ) host.Update( where.Place, Time.Delta );
				else if ( !host.Destroyed ) host.Gone();
			}
		_kioskHosts.Clear();
		foreach ( var zone in _zones.Values )
			foreach ( var host in zone.Hosts )
				if ( host.Thing.Kiosk && host.Ready && !host.Destroyed ) _kioskHosts.Add( host );
		_kiosks.Update( _lists, _kioskHosts, Scene );

		MoveFlying();
		_onceNow.Clear();
		_onceNow.AddRange( _once );
		foreach ( var (effect, until) in _onceNow )
		{
			effect.Update();
			if ( !effect.Over && Time.Now < until ) continue;
			effect.Stop();
			_once.Remove( (effect, until) );
		}

		_since += Time.Delta;
		if ( _since < Each ) return;
		_since = 0;
		foreach ( var zone in _zones.Values )
			foreach ( var host in zone.Hosts )
				if ( host.Ready && host.Thing.Prop is null ) host.Check( world.StructureOf( host.Zone, host.Number ), this );
		Hear();
	}

	async Task Read()
	{
		_edition = Edition.Ident;
		_lists = null;
		_lists = await EffectLists.Read();
	}

	Zone Begin( string name, ZoneData data )
	{
		var zone = new Zone { Data = data };
		for ( int n = 0; n < data.Things.Count; n++ )
		{
			var thing = data.Things[n];
			var effects = _lists.Things.GetValueOrDefault( thing.Kind );
			if ( effects is not null || thing.Kiosk ) zone.Hosts.Add( new EffectHost( _lists, name, n, thing, effects ?? new() ) );
		}
		foreach ( var effect in data.Effects )
			zone.Placed.Add( new GuerrillaEffect( new EffectLists.Kind( effect.Visual, effect.Visual, effect.Sound, effect.Loop, true, true, true ), effect.Place, effect.Goes, seen: true ) );
		return zone;
	}

	void Stop( Zone zone )
	{
		foreach ( var host in zone.Hosts )
		{
			host.Stop();
			_started.Remove( host );
		}
		foreach ( var effect in zone.Placed ) effect.Stop();
	}

	/// <summary>How long one that just happens is kept, in seconds.</summary>
	const float Once = 15;

	readonly List<(GuerrillaEffect Effect, float Until)> _once = new();

	const float M = 39.37f;
	/// <summary>
	/// How fast a tracer flies, in metres a second: a guess. Guerrilla's tracers have no speed of their own; it scales what they are given by its
	/// Tracer_velocity_scale, 3.
	/// </summary>
	const float TracerSpeed = 300;

	readonly List<(GuerrillaEffect Effect, Vector3 From, Vector3 To, float Since)> _flying = new();

	/// <summary>Runs one that flies from one place to another, its forward (Guerrilla's z) the way it goes, and stays where it gets to until it ends: a tracer.</summary>
	public GuerrillaEffect Fly( string name, Vector3 from, Vector3 to )
	{
		var effect = Run( name, new Transform( from, Rotation.LookAt( to - from ) ) );
		if ( effect is not null ) _flying.Add( (effect, from, to, Time.Now) );
		return effect;
	}

	/// <summary>Arcs whose looks are still loading, with the curve each goes along.</summary>
	readonly List<(GuerrillaEffect Effect, List<Vector3> Points)> _arcs = new();

	/// <summary>
	/// Runs one along a curve from one place to another at once, as Guerrilla's weapon_create_arc_effect does the arc welder's lightning:
	/// a Catmull-Rom curve between them whose ends lean toward points 8 m beyond each, each moved up to 3 m at random (rand_sphere),
	/// gone along in ten steps of 0.02 s of its time; then it is stopped and what it sent dies out.
	/// </summary>
	public void Arc( string name, Vector3 from, Vector3 to, Random random )
	{
		var effect = Run( name, new Transform( from, Rotation.LookAt( to - from ) ) );
		if ( effect is null ) return;
		var way = (to - from).Normal;
		Vector3 Jitter() => new Vector3( random.Float( -1, 1 ), random.Float( -1, 1 ), random.Float( -1, 1 ) ).ClampLength( 1 ) * 3 * M;
		Vector3 before = from - way * 8 * M + Jitter(), after = to + way * 8 * M + Jitter();
		var points = new List<Vector3>();
		for ( int n = 0; n <= 10; n++ )
		{
			float t = n / 10f, t2 = t * t, t3 = t2 * t;
			points.Add( 0.5f * (2 * from + (to - before) * t + (2 * before - 5 * from + 4 * to - after) * t2 + (3 * from - 3 * to + after - before) * t3) );
		}
		_arcs.Add( (effect, points) );
		DrawArcs();
	}

	/// <summary>Takes those whose looks are there along their curves.</summary>
	void DrawArcs()
	{
		for ( int n = _arcs.Count - 1; n >= 0; n-- )
		{
			var (effect, points) = _arcs[n];
			if ( effect.Visual is null && !effect.Over ) continue;
			_arcs.RemoveAt( n );
			if ( effect.Visual is not { } visual ) continue;
			var turn = Rotation.LookAt( points[^1] - points[0] );
			EffectDrawer.Drag( visual, points, turn, 0.02f );
			effect.Place = new Transform( points[^1], turn );
			effect.Stop();
		}
	}

	void MoveFlying()
	{
		DrawArcs();
		for ( int n = _flying.Count - 1; n >= 0; n-- )
		{
			var (effect, from, to, since) = _flying[n];
			float along = (Time.Now - since) * TracerSpeed * M / MathF.Max( from.Distance( to ), 1 );
			effect.Place = new Transform( Vector3.Lerp( from, to, MathF.Min( along, 1 ) ), effect.Place.Rotation );
			if ( along >= 1 || effect.Over ) _flying.RemoveAt( n );
		}
	}

	/// <summary>Runs one that just happens.</summary>
	/// <param name="volume">How loud, times what it says.</param>
	/// <param name="goes">Whether it goes on until it is stopped.</param>
	/// <param name="lasts">How long it may go on at most, in seconds.</param>
	/// <param name="place">Where, turned as the effect is: its up the effect's up (Guerrilla's y; see <see cref="Upward"/>), its forward the effect's z.</param>
	public GuerrillaEffect Run( string name, Transform place, float volume = 1, bool goes = false, float lasts = Once )
	{
		if ( _lists is null || !_lists.Kinds.TryGetValue( name.ToLowerInvariant(), out var kind ) ) return null;
		var effect = new GuerrillaEffect( kind, place, goes, volume, seen: true );
		_once.Add( (effect, Time.Now + lasts) );
		return effect;
	}

	/// <summary>An effect's visual (its name in vfx.xtbl), by the effect's name in effects.xtbl; null while they aren't read or for one that has none.</summary>
	public string VisualOf( string name ) =>
		_lists is not null && _lists.Kinds.TryGetValue( name.ToLowerInvariant(), out var kind ) && kind.Visual != "" ? kind.Visual : null;

	/// <summary>A turn whose up is a way: an effect's up (Guerrilla's y) along a surface's normal, or along a shot.</summary>
	public static Rotation Upward( Vector3 up )
	{
		up = up.Normal;
		var side = MathF.Abs( up.z ) > 0.99f ? Vector3.Forward : Vector3.Up;
		return Rotation.LookAt( Vector3.Cross( up, side ).Normal, up );
	}

	IEnumerable<GuerrillaEffect> Running()
	{
		foreach ( var (effect, _) in _once )
			if ( !effect.Over ) yield return effect;
		foreach ( var zone in _zones.Values )
		{
			foreach ( var effect in zone.Placed )
				if ( !effect.Over ) yield return effect;
			foreach ( var host in zone.Hosts )
				foreach ( var slot in host.Slots )
					if ( slot.Effect is { Over: false } ) yield return slot.Effect;
		}
	}

	/// <summary>Of each sound that goes on, as many as may play at once: the nearest.</summary>
	void Hear()
	{
		foreach ( var same in Running().Where( x => x.Cue is not null ).GroupBy( x => x.Cue ) )
		{
			int left = same.Key.MostAtOnce > 0 ? same.Key.MostAtOnce : int.MaxValue;
			foreach ( var effect in same.OrderBy( x => x.Sound is { Over: false } ? x.Away * Keeps : x.Away ) )
				effect.Hear( left-- > 0 && (same.Key.Flat || effect.Away < same.Key.Max) );
		}
	}

	/// <summary>"rfg_effects" lists what runs near by and what of it is heard.</summary>
	[ConCmd( "rfg_effects" )]
	public static void List()
	{
		if ( Game.ActiveScene?.GetSystem<EffectSystem>() is not { } system ) return;
		var running = system.Running().ToList();
		Log.Info( $"{running.Count} effects run on {system._started.Count} things, {running.Count( x => x.Sound is { Over: false } )} of them are heard; kiosks: {system._kiosks}" );
		foreach ( var effect in running.OrderBy( x => x.Away ).Take( 20 ) )
			Log.Info( $"{effect.Away:0} m {effect.Kind.Name} sound {effect.Kind.Sound}{(effect.Sound is { Over: false } sound ? $", volume {sound.Level:0.00}" : "")}" );
	}

	public override void Dispose()
	{
		foreach ( var zone in _zones.Values ) Stop( zone );
		_kiosks.Dispose();
		base.Dispose();
	}
}
