using System.Globalization;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's camera shakes (camera_shake.xtbl, in the mount's weapons list as "shake" rows). A row has its motions, each with an amount for
/// pitch, yaw and roll: Wobble (and how much that varies), Destabilization and Wander (and how fast), Direct, Wander_Direct, Jitter, and two
/// Oscillations; and a Strength_Graph, the strength of each motion at times from its start, which it ends at its last.
/// What the table gives is Guerrilla's; how each motion moves the camera is ours, as Guerrilla's code for it isn't decoded: the amounts are
/// taken as degrees; wobble and the oscillations are waves (wobble at WobbleSpeed a second, the others at their frequency), destabilization
/// and wander smooth noise at their frequency, jitter new noise each frame, direct a kick up and away from where it comes from, and
/// wander-direct a slow kick the same way. Blur and the pad's vibration are left out.
/// </summary>
public sealed class CameraShakes : GameObjectSystem
{
	const float M = 39.37f, WobbleSpeed = 2;

	/// <summary>How much the camera shakes: 0 not at all. Ours.</summary>
	[ConVar( "rfg_camera_shake", ConVarFlags.Saved, Min = 0, Max = 3 )]
	public static float Amount { get; set; } = 1;

	sealed class Running
	{
		public WeaponData.Row Row;
		public float Started, Strength, Seed, Wobble;
		/// <summary>Which way it pushes the camera: +1 or -1 to the side, from where it comes from.</summary>
		public float Side;
	}

	readonly List<Running> _running = new();

	public CameraShakes( Scene scene ) : base( scene )
	{
		// After the camera is placed (the player's and the vehicle's, in their OnUpdate), before effects are turned to face it
		Listen( Stage.FinishUpdate, 15, Update, "Guerrilla's camera shakes" );
	}

	/// <summary>Shakes the camera by one of Guerrilla's ways.</summary>
	/// <param name="strength">How much: 1 as the table has it.</param>
	/// <param name="from">Where it comes from, for its direct kick; none: straight up.</param>
	public static async void Start( Scene scene, string name, float strength = 1, Vector3? from = null )
	{
		if ( string.IsNullOrEmpty( name ) || name == "no_shake" || strength <= 0 || Amount <= 0 ) return;
		if ( await WeaponData.Load() is not { } list || !list.Shakes.TryGetValue( name.ToLowerInvariant(), out var row ) ) return;
		if ( !scene.IsValid() || scene.GetSystem<CameraShakes>() is not { } shakes || !scene.Camera.IsValid() ) return;
		float side = 0;
		if ( from is { } at ) side = (at - scene.Camera.WorldPosition).Dot( scene.Camera.WorldRotation.Right ) > 0 ? -1 : 1;
		float variation = row.Number( "wobble/variation" );
		shakes._running.Add( new Running
		{
			Row = row,
			Started = Time.Now,
			Strength = strength,
			Seed = Game.Random.Float( 0, 1000 ),
			Wobble = 1 + Game.Random.Float( -variation, variation ),
			Side = side
		} );
	}

	/// <summary>
	/// Shakes it by one that happens at a place: its multiplier, less the further it is, to nothing at its falloff in metres (explosions.xtbl's
	/// camera_shake_multiplier and camera_shake_falloff; that it falls off in a straight line is ours).
	/// </summary>
	public static void Near( Scene scene, string name, Vector3 at, float times, float falloff )
	{
		if ( !scene.IsValid() || !scene.Camera.IsValid() ) return;
		float away = at.Distance( scene.Camera.WorldPosition ) / M;
		float strength = falloff > 0 ? times * (1 - away / falloff) : times;
		if ( strength > 0 ) Start( scene, name, strength, at );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying || !Scene.Camera.IsValid() )
		{
			_running.Clear();
			return;
		}
		Angles turn = default;
		foreach ( var shake in _running.ToList() )
		{
			float time = Time.Now - shake.Started;
			var times = shake.Row.Numbers( "strength_graph/strength_element/time" );
			if ( times.Count == 0 || time > times[^1] )
			{
				_running.Remove( shake );
				continue;
			}
			turn += Turn( shake, time ) * shake.Strength * Amount;
		}
		if ( turn.pitch != 0 || turn.yaw != 0 || turn.roll != 0 ) Scene.Camera.WorldRotation *= turn.ToRotation();
	}

	/// <summary>How a shake turns the camera at a time from its start, in degrees.</summary>
	static Angles Turn( Running shake, float time )
	{
		var row = shake.Row;
		float At( string motion ) => Graph( row, motion, time );
		Angles Amounts( string motion ) => new( row.Number( $"{motion}/pitch" ), row.Number( $"{motion}/yaw" ), row.Number( $"{motion}/roll" ) );
		float t = time + shake.Seed;
		var turn = Amounts( "wobble" ) * (At( "wobble" ) * shake.Wobble * MathF.Sin( t * WobbleSpeed * MathF.Tau ));
		turn += Noise( Amounts( "destabilization" ), t * row.Number( "destabilization/frequency", 1 ), 0 ) * At( "destable" );
		turn += Noise( Amounts( "wander" ), t * row.Number( "wander/frequency", 1 ), 50 ) * At( "wander" );
		turn += Random( Amounts( "jitter" ) ) * At( "jitter" );
		// Up, and away from where it comes from
		var direct = Amounts( "direct" );
		turn += new Angles( -direct.pitch, direct.yaw * shake.Side, direct.roll * shake.Side ) * At( "direct" );
		var wandered = Amounts( "wander_direct" );
		float slow = 0.5f + 0.5f * Noise1( t * row.Number( "wander/frequency", 1 ), 100 );
		turn += new Angles( -wandered.pitch, wandered.yaw * shake.Side, 0 ) * (At( "wander_direct" ) * slow);
		for ( int n = 1; n <= 2; n++ )
		{
			float wave = MathF.Sin( t * row.Number( $"oscillation{n}/frequency" ) * MathF.Tau );
			turn += Amounts( $"oscillation{n}" ) * (At( $"oscillation{n}" ) * wave);
		}
		return turn;
	}

	/// <summary>A motion's strength at a time: its graph's points, a straight line between them.</summary>
	static float Graph( WeaponData.Row row, string motion, float time )
	{
		var times = row.Numbers( "strength_graph/strength_element/time" );
		var values = row.Numbers( $"strength_graph/strength_element/{motion}" );
		if ( values.Count != times.Count || times.Count == 0 ) return 0;
		for ( int n = 1; n < times.Count; n++ )
		{
			if ( time > times[n] ) continue;
			float span = times[n] - times[n - 1];
			return span <= 0 ? values[n] : MathX.Lerp( values[n - 1], values[n], (time - times[n - 1]) / span );
		}
		return values[^1];
	}

	static Angles Noise( Angles amounts, float at, float seed ) =>
		new( amounts.pitch * Noise1( at, seed ), amounts.yaw * Noise1( at, seed + 10 ), amounts.roll * Noise1( at, seed + 20 ) );

	static Angles Random( Angles amounts ) =>
		new( amounts.pitch * Game.Random.Float( -1, 1 ), amounts.yaw * Game.Random.Float( -1, 1 ), amounts.roll * Game.Random.Float( -1, 1 ) );

	/// <summary>Smooth noise from -1 to 1.</summary>
	static float Noise1( float at, float seed ) => Sandbox.Utility.Noise.Perlin( at, seed ) * 2 - 1;
}
