namespace RfgMountTest;

/// <summary>
/// Guerrilla's camera shakes (camera_shake.xtbl, in the mount's weapons list as "shake" rows), moving the camera as Guerrilla's
/// camera_shake_process (RM 0x6CCDF0) does. A row has its motions, each with an amount for Pitch, Roll and Yaw (read in that order into
/// one vector, camera_shake_parse_table RM 0x6E0640): Wobble (and its Variation), Destabilization and Wander (and their Frequency),
/// Jitter, two Oscillations (and their Frequency), Direct and Wander_Direct; and a Strength_Graph, each motion's weight at times from its
/// start, a straight line between them, which ends it at its last time.
/// <para>
/// The amounts are radians: a motion's amount x its weight x 0.1 x the shake's strength is how far it turns the view, wander's and
/// wander-direct's x 0.003 how far they turn the aim each frame. Of the shakes running, each axis of each motion takes the largest
/// (with its sign), and of their frequencies and variations the highest; direct and wander-direct are added up. Jitter heads for new
/// random places every 33 ms, from the last in a straight line; destabilization and wander every 1 / frequency seconds, eased by a
/// half cosine; the oscillations go from one side to the other every 1 / frequency seconds, eased the same way; wobble flips its side
/// every frame, (1 - variation) of it at the full amount and the rest a random part of it; direct is the amount as the graph has it.
/// The random places are shared by all the shakes, as Guerrilla's camera_shake_type_info are.
/// </para>
/// <para>
/// What turns the view (all but wander) is turned in the camera's own frame (matrix(pitch, bank, heading), multiplied before the
/// camera's) and only for that frame: the camera isn't moved. Wander and wander-direct, pitch and yaw only, turn the player's aim
/// itself (camera_lookaround's pitch and heading), so it stays turned. Pitch is down, yaw (heading) to the right, roll (bank) the
/// right side up.
/// </para>
/// <para>
/// Ours: wobble flips 30 times a second and wander's per-frame turns are made per 1/30 s, Guerrilla's frames; the aim turned is the
/// player's on foot only, as turrets and vehicles keep their own; rfg_camera_shake scales it all. The pad's vibration and Guerrilla's
/// blur (the graph's Blur, as an accumulated blur) are left out.
/// </para>
/// </summary>
public sealed class CameraShakes : GameObjectSystem
{
	/// <summary>What a motion's amount is multiplied by: by the view (RM 0x6CCF7D) and by wander and wander-direct each frame (RM 0x6CD47E).</summary>
	const float ViewScale = 0.1f, WanderScale = 0.003f;
	/// <summary>How long jitter takes to each new place (timestamp::set 33, RM 0x6CDB1B).</summary>
	const float JitterTime = 0.033f;
	/// <summary>Frames a second Guerrilla's per-frame steps are taken as: ours.</summary>
	const float Frames = 30;
	/// <summary>How many shakes may run at once (Cur_camera_shake, camera_shake_play RM 0x6C6E00).</summary>
	const int MostAtOnce = 5;

	/// <summary>How much the camera shakes: 0 not at all. Ours.</summary>
	[ConVar( "rfg_camera_shake", ConVarFlags.Saved, Min = 0, Max = 3 )]
	public static float Amount { get; set; } = 1;

	/// <summary>A row's motions: each vector is pitch, roll, yaw, as Guerrilla's.</summary>
	sealed class Shake
	{
		public WeaponData.Row Row;
		public Vector3 Wobble, Destable, Wander, Jitter, Oscillation1, Oscillation2, Direct, WanderDirect;
		public float Variation, DestableFrequency, WanderFrequency, Frequency1, Frequency2;
		public List<float> Times;
		/// <summary>Each motion's weight at each time, in the order of <see cref="Weighted"/>.</summary>
		public List<float>[] Weights;
	}

	static readonly string[] Weighted = { "wobble", "destable", "wander", "jitter", "oscillation1", "oscillation2", "direct", "wander_direct" };
	const int WobbleAt = 0, DestableAt = 1, WanderAt = 2, JitterAt = 3, Oscillation1At = 4, Oscillation2At = 5, DirectAt = 6, WanderDirectAt = 7;

	sealed class Running
	{
		public Shake Shake;
		public float Time, Strength;
	}

	/// <summary>One of Guerrilla's random motions (camera_shake_type_info): where it heads, where it was, and when it is there.</summary>
	sealed class Mover
	{
		public Vector3 Now, Last;
		/// <summary>Negative: not running.</summary>
		public float Until = -1;
	}

	readonly List<Running> _running = new();
	readonly Mover _jitter = new(), _destable = new(), _wander = new(), _wobble = new(), _oscillation1 = new(), _oscillation2 = new();
	readonly float[] _weights = new float[Weighted.Length];

	public CameraShakes( Scene scene ) : base( scene )
	{
		// After the camera is placed (the player's and the vehicle's, in their OnUpdate), before effects are turned to face it
		Listen( Stage.FinishUpdate, 15, Update, "Guerrilla's camera shakes" );
		Stop();
	}

	/// <summary>Shakes the camera by one of Guerrilla's ways. The same way again starts it again; a sixth at once is left out (RM 0x6C6EC0).</summary>
	/// <param name="strength">How much: 1 as the table has it, at most 100 (RM 0x6C6E70).</param>
	/// <param name="from">Where it comes from: Guerrilla's shakes don't go by it.</param>
	public static async void Start( Scene scene, string name, float strength = 1, Vector3? from = null )
	{
		if ( string.IsNullOrEmpty( name ) || name == "no_shake" || strength <= 0 || Amount <= 0 ) return;
		if ( await WeaponData.Load() is not { } list || !list.Shakes.TryGetValue( name.ToLowerInvariant(), out var row ) ) return;
		if ( !scene.IsValid() || scene.GetSystem<CameraShakes>() is not { } shakes ) return;
		Running running = null;
		foreach ( var one in shakes._running )
			if ( one.Shake.Row == row ) running = one;
		if ( running is null )
		{
			if ( shakes._running.Count >= MostAtOnce ) return;
			running = new Running { Shake = Read( row ) };
			shakes._running.Add( running );
		}
		running.Time = 0;
		running.Strength = MathF.Min( strength, 100 );
	}

	/// <summary>
	/// Shakes it by one that happens at a place: its multiplier, less the further it is, to nothing at its falloff in metres, and not at all
	/// below 0.1 (explosions.xtbl's camera_shake_multiplier and camera_shake_falloff, explosion_create_internal RM 0x6EFCC3). With no falloff
	/// it is the multiplier wherever it is: ours.
	/// </summary>
	public static void Near( Scene scene, string name, Vector3 at, float times, float falloff )
	{
		if ( !scene.IsValid() || !scene.Camera.IsValid() ) return;
		float away = at.Distance( scene.Camera.WorldPosition ) / GuerrillaPlayer.M;
		float strength = falloff > 0 ? times * (1 - away / falloff).Clamp( 0, 1 ) : times;
		if ( strength > 0.1f ) Start( scene, name, strength, at );
	}

	static Shake Read( WeaponData.Row row )
	{
		Vector3 Amounts( string motion ) => new( row.Number( $"{motion}/pitch" ), row.Number( $"{motion}/roll" ), row.Number( $"{motion}/yaw" ) );
		return new Shake
		{
			Row = row,
			Wobble = Amounts( "wobble" ),
			Variation = row.Number( "wobble/variation" ),
			Destable = Amounts( "destabilization" ),
			DestableFrequency = row.Number( "destabilization/frequency" ),
			Wander = Amounts( "wander" ).WithY( 0 ),
			WanderFrequency = row.Number( "wander/frequency" ),
			Jitter = Amounts( "jitter" ),
			Oscillation1 = Amounts( "oscillation1" ),
			Frequency1 = row.Number( "oscillation1/frequency" ),
			Oscillation2 = Amounts( "oscillation2" ),
			Frequency2 = row.Number( "oscillation2/frequency" ),
			Direct = Amounts( "direct" ),
			WanderDirect = Amounts( "wander_direct" ).WithY( 0 ),
			Times = row.Numbers( "strength_graph/strength_element/time" ),
			Weights = Array.ConvertAll( Weighted, Graph )
		};
		List<float> Graph( string motion ) => row.Numbers( $"strength_graph/strength_element/{motion}" );
	}

	void Stop()
	{
		_running.Clear();
		foreach ( var mover in new[] { _jitter, _destable, _wander } ) Reset( mover, Vector3.Zero );
		foreach ( var mover in new[] { _wobble, _oscillation1, _oscillation2 } ) Reset( mover, Vector3.One );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying || !Scene.Camera.IsValid() )
		{
			if ( _running.Count > 0 ) Stop();
			return;
		}

		// Pitch, roll and yaw in radians: what turns the view, and what turns the aim
		Vector3 turn = default, drift = default;
		Vector3 jitter = default, destable = default, wander = default, wobble = default, oscillation1 = default, oscillation2 = default;
		float variation = 0, destableFrequency = 0, wanderFrequency = 0, frequency1 = 0, frequency2 = 0;
		float frames = Time.Delta * Frames;
		for ( int n = _running.Count - 1; n >= 0; n-- )
		{
			var running = _running[n];
			var shake = running.Shake;
			if ( !Weigh( shake, running.Time ) )
			{
				_running.RemoveAt( n );
				continue;
			}
			float view = ViewScale * running.Strength, aim = WanderScale * running.Strength;
			Larger( ref jitter, shake.Jitter * (_weights[JitterAt] * view) );
			Larger( ref destable, shake.Destable * (_weights[DestableAt] * view) );
			destableFrequency = MathF.Max( destableFrequency, shake.DestableFrequency );
			Larger( ref oscillation1, shake.Oscillation1 * (_weights[Oscillation1At] * view) );
			frequency1 = MathF.Max( frequency1, shake.Frequency1 );
			Larger( ref oscillation2, shake.Oscillation2 * (_weights[Oscillation2At] * view) );
			frequency2 = MathF.Max( frequency2, shake.Frequency2 );
			Larger( ref wander, shake.Wander * (_weights[WanderAt] * aim) );
			wanderFrequency = MathF.Max( wanderFrequency, shake.WanderFrequency );
			Larger( ref wobble, shake.Wobble * (_weights[WobbleAt] * view) );
			variation = MathF.Max( variation, shake.Variation );
			// Each shake's own, when it is more than next to nothing (RM 0x6CD6EB, 0x6CD7E2)
			float direct = _weights[DirectAt] * view;
			if ( MathF.Abs( direct ) >= 1e-4f ) turn += shake.Direct * direct;
			float directed = _weights[WanderDirectAt] * aim;
			if ( MathF.Abs( directed ) >= 1e-4f ) drift += shake.WanderDirect * (directed * frames);
			running.Time += Time.Delta;
		}

		turn += Jitter( jitter );
		turn += Eased( _destable, destable, destableFrequency, false );
		turn += Wobble( wobble, variation );
		turn += Eased( _oscillation1, oscillation1, frequency1, true );
		turn += Eased( _oscillation2, oscillation2, frequency2, true );
		drift += Eased( _wander, wander, wanderFrequency, false ) * frames;
		if ( _running.Count == 0 ) return;

		float amount = Amount;
		// Guerrilla's matrix(pitch, bank, heading) is s&box's pitch, -yaw, -roll (matrix::set RM 0x5757E0)
		var camera = Scene.Camera;
		camera.WorldRotation *= Rotation.From( turn.x.RadianToDegree() * amount, -turn.z.RadianToDegree() * amount, -turn.y.RadianToDegree() * amount );
		if ( drift != Vector3.Zero ) Aim( drift * amount );
	}

	/// <summary>Every motion's weight at a time from the shake's start; false once it has ended (RM 0x6CCE7F).</summary>
	bool Weigh( Shake shake, float time )
	{
		var times = shake.Times;
		if ( times.Count < 2 || time >= times[^1] ) return false;
		int at = times.Count - 2;
		while ( at >= 0 && times[at] > time ) at--;
		if ( at < 0 ) return false;
		float span = times[at + 1] - times[at];
		float part = span > 0 ? (time - times[at]) / span : 1;
		for ( int n = 0; n < _weights.Length; n++ )
		{
			var weights = shake.Weights[n];
			_weights[n] = weights.Count == times.Count ? MathX.Lerp( weights[at], weights[at + 1], part, false ) : 0;
		}
		return true;
	}

	/// <summary>Keeps, axis by axis, whichever has the larger size (RM 0x6CCF9F).</summary>
	static void Larger( ref Vector3 kept, Vector3 next )
	{
		if ( MathF.Abs( next.x ) > MathF.Abs( kept.x ) ) kept.x = next.x;
		if ( MathF.Abs( next.y ) > MathF.Abs( kept.y ) ) kept.y = next.y;
		if ( MathF.Abs( next.z ) > MathF.Abs( kept.z ) ) kept.z = next.z;
	}

	/// <summary>Stops a mover: wobble starts again from the + side, the oscillations from it too, the rest from nothing.</summary>
	static void Reset( Mover mover, Vector3 now )
	{
		mover.Now = mover.Last = now;
		mover.Until = -1;
	}

	/// <summary>
	/// Whether it is time for a mover to head somewhere new; then the next time is a period on from the last, or from now if more than a
	/// period has passed (timestamp::set as RM 0x6CDB2C has it).
	/// </summary>
	static bool Due( Mover mover, float period )
	{
		float now = Time.Now;
		if ( mover.Until >= 0 && now < mover.Until ) return false;
		float late = mover.Until >= 0 ? now - mover.Until : 0;
		mover.Until = now + (late <= period ? period - late : period);
		return true;
	}

	/// <summary>How much of the way from where it was to where it heads is still to go, 1 to 0.</summary>
	static float Left( Mover mover, float period ) => ((mover.Until - Time.Now) / period).Clamp( 0, 1 );

	static Vector3 Random() => new( Game.Random.Float( -1, 1 ), Game.Random.Float( -1, 1 ), Game.Random.Float( -1, 1 ) );

	/// <summary>New random places every 33 ms, gone to in a straight line (RM 0x6CDA85).</summary>
	Vector3 Jitter( Vector3 amounts )
	{
		if ( amounts == Vector3.Zero )
		{
			Reset( _jitter, Vector3.Zero );
			return default;
		}
		if ( Due( _jitter, JitterTime ) )
		{
			_jitter.Last = _jitter.Now;
			_jitter.Now = Random();
		}
		float left = Left( _jitter, JitterTime );
		return amounts * (_jitter.Now * (1 - left) + _jitter.Last * left);
	}

	/// <summary>
	/// Somewhere new every 1 / frequency seconds (whole milliseconds), gone to eased by a half cosine: destabilization (RM 0x6CDCC8), wander
	/// (RM 0x6CE11F) and the oscillations (RM 0x6CE36B, 0x6CE5FE), which flip from the side they were on, starting on the + side.
	/// </summary>
	static Vector3 Eased( Mover mover, Vector3 amounts, float frequency, bool flips )
	{
		if ( amounts == Vector3.Zero || frequency <= 0 )
		{
			Reset( mover, flips ? Vector3.One : Vector3.Zero );
			return default;
		}
		float period = MathF.Max( (int)(1000 / frequency), 1 ) / 1000f;
		if ( Due( mover, period ) )
		{
			mover.Last = mover.Now;
			mover.Now = flips ? -mover.Now : Random();
		}
		float back = 0.5f * (MathF.Cos( (1 - Left( mover, period )) * MathF.PI ) + 1);
		return amounts * (mover.Now * (1 - back) + mover.Last * back);
	}

	/// <summary>
	/// The side flips each frame: (1 - variation) of the amount on that side, and the rest a random part of it on the same side
	/// (RM 0x6CDF4B). Ours: 30 times a second.
	/// </summary>
	Vector3 Wobble( Vector3 amounts, float variation )
	{
		if ( amounts == Vector3.Zero )
		{
			Reset( _wobble, Vector3.One );
			return default;
		}
		if ( Due( _wobble, 1 / Frames ) )
		{
			_wobble.Last = -_wobble.Last;
			var side = _wobble.Last;
			_wobble.Now = new Vector3( Game.Random.Float( 0, 1 ) * side.x, Game.Random.Float( 0, 1 ) * side.y, Game.Random.Float( 0, 1 ) * side.z );
		}
		return amounts * (_wobble.Now * variation + _wobble.Last * (1 - variation));
	}

	/// <summary>
	/// Turns where the player aims, as Guerrilla adds wander to camera_lookaround's pitch and heading (RM 0x6CE30C, 0x6CD879). On foot
	/// only: ours.
	/// </summary>
	void Aim( Vector3 drift )
	{
		GuerrillaCamera camera = null;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>() )
			if ( player.Enabled ) camera = player.GetComponent<GuerrillaCamera>();
		if ( !camera.IsValid() ) return;
		camera.Pitch += drift.x.RadianToDegree();
		camera.Heading = (camera.Heading - drift.z.RadianToDegree()).NormalizeDegrees();
	}
}
