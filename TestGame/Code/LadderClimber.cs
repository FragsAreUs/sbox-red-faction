using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// Mason on Guerrilla's ladders: walking into one gets him on it, at its foot, its top or from the air (player_use_ladder, Re-Mars-tered 0xABE560,
/// called every frame: there is no use key); the stick forward and back climbs, slides and gets off (ladder_process_human 0xAC4520, its stick
/// process_player_ladder_movement 0x7009C0); jump lets go (human_ladder_jump 0xAC4470). He is played by Guerrilla's clips of player.xtbl's Default
/// group, which move him up (Ladder_move_speed is read by nothing); his weapon is put away meanwhile. Game axes in the comments: x right, y up, z forward.
/// </summary>
public sealed class LadderClimber : Component
{
	const float M = 39.37f;

	/// <summary>The ladder's box around its foot, in its own axes (s&amp;box's: forward, left, up) in metres (ladder::get_local_bbox 0xA12870).</summary>
	public static (Vector3 Low, Vector3 High) Box( Ladders.Ladder ladder ) => (new Vector3( -0.85f, -0.85f, 0 ), new Vector3( 0.85f, 0.85f, ladder.Height ));

	static readonly string[] s_states = { "stand", "ladder idle left", "ladder idle right", "ladder slide" };
	static readonly string[] s_actions =
	{
		"ladder enter a", "ladder enter b", "ladder enter c", "ladder enter top", "ladder grab air front", "ladder grab air left", "ladder grab air right",
		"ladder grab air front left", "ladder grab air front right", "ladder exit bottom", "ladder exit top left", "ladder exit top right", "ladder climb left",
		"ladder climb right", "ladder slide stop", "ladder slide start left", "ladder slide start right", "ladder jump left", "ladder jump right",
	};

	/// <summary>Ladder_rc_offset (0, -0.125, -0.555): where he is from the rung his hands are on (RM 0x169563C).</summary>
	static readonly Vector3 s_rest = new( 0, -0.125f, -0.555f );
	/// <summary>Ladder_rc_slide_offset (0.005, -0.037, -0.35): where he is sliding (RM 0x1695648).</summary>
	static readonly Vector3 s_slide = new( 0.005f, -0.037f, -0.35f );
	const float SlideFastest = 5, SlideSpeedUp = 20;

	GuerrillaPlayer _player;
	MixedAnimation _mixed;
	bool _loaded;
	Ladders.Ladder _ladder;
	AnimationMixer.Acting _acting, _jumped;
	float _rootTime, _slideSpeed, _upSpeed, _alignLeft, _passed;
	int _grabRung = -1;
	bool _forceSlide, _forceExit;
	/// <summary>Where the ladder code has him, before the 0.2 s that bring him there from where he got on.</summary>
	Vector3 _at;
	Rotation _facing;
	/// <summary>Which way he faced as the clip playing began: its root track is from there, in those axes.</summary>
	Rotation _rootFacing;
	Vector3 _alignBy;
	Rotation _alignTurn;
	GuerrillaSound _loop;

	/// <summary>Whether he is on a ladder.</summary>
	public bool Climbing => _ladder is not null;

	AnimationMixer Mixer => _mixed?.Mixer;

	protected override void OnUpdate()
	{
		_player ??= GetComponent<GuerrillaPlayer>();
		if ( !_player.IsValid() ) return;
		float delta = MathF.Min( Time.Delta, 0.05f );
		Prepare();
		if ( _ladder is not null )
		{
			if ( _player.HeldBy != this || _player.Down || _player.Thing is { Dead: true } || !_player.Enabled ) Off( false );
			else Climb( delta );
			return;
		}
		if ( _jumped is not null )
		{
			Mixer.Update( delta );
			if ( Mixer.IsDoing( _jumped ) && !_player.Down && _player.HeldBy is null ) return;
			_jumped = null;
			Show( false );
			return;
		}
		if ( Near() is { } ladder ) Mount( ladder );
	}

	/// <summary>His animations without a weapon (player.xtbl's Default group), in a mixer of their own, loaded before he needs them.</summary>
	void Prepare()
	{
		if ( _mixed is null && _player.Mixer is not null && GetComponent<SkinnedModelRenderer>() is { } body )
		{
			_mixed = AddComponent<MixedAnimation>();
			_mixed.Enabled = false;
			_ = _mixed.Load( body, $"mount://{Edition.Ident}/characters/{_player.Character}.vmdl", "default" );
		}
		if ( !_loaded && Mixer is { } mixer ) _loaded = mixer.Load( s_states, s_actions );
	}

	/// <summary>Only his own animations, or only those of the ladder, pose him.</summary>
	void Show( bool ladder )
	{
		foreach ( var mixed in GetComponents<MixedAnimation>( true ) ) mixed.Enabled = ladder == (mixed == _mixed);
	}

	/// <summary>
	/// The ladder he would get on now, if any (player_is_near_ladder 0xA5B5C0, player_use_ladder 0xABE560): he is on foot, not sprinting, equipping, reloading,
	/// throwing or swinging, carrying nothing, and pushes the stick (his wanted speed at least 1 m/s); a sphere 0.06 m ahead of his feet, 0.2 m round
	/// standing on something or 0.1 in the air, touches the ladder's box (made upright around it); nobody stands within 0.5 m of its foot; he goes within
	/// 45° of the way to its foot and within 30° of its forward, one way or the other; from its back (the roof) only within 1.9 m below its top; the camera
	/// looks toward it; it is switched on and nobody is on it. Ours: Guerrilla takes the first ladder it finds, here the nearest.
	/// </summary>
	Ladders.Ladder Near()
	{
		if ( !_loaded || _player.HeldBy is not null || _player.Flying || _player.Waiting || _player.Down || _player.Sprinting || !_player.Enabled ) return null;
		if ( GetComponent<PlayerWeapons>() is { } weapons && (weapons.Equipping || weapons.Reloading || weapons.Throwing || weapons.Striking || weapons.Carrying) ) return null;
		if ( GetComponent<CrateOpener>() is { Busy: true } ) return null;
		var steering = _player.Wanted.WithZ( 0 );
		if ( steering.Length < 1 ) return null;
		steering = steering.Normal;
		var feet = WorldPosition;
		var centre = feet + WorldRotation.Forward * 0.06f * M;
		float radius = (_player.Supported ? 0.2f : 0.1f) * M;
		var camera = Scene.Camera.IsValid() ? Scene.Camera.WorldRotation.Forward.WithZ( 0 ) : WorldRotation.Forward;
		Ladders.Ladder best = null;
		float nearest = float.MaxValue;
		foreach ( var ladder in Scene.GetSystem<Ladders>()?.All ?? Enumerable.Empty<Ladders.Ladder>() )
		{
			if ( !ladder.Enabled || ladder.User is not null || !Touches( ladder, centre, radius ) ) continue;
			var to = (ladder.Foot - feet).WithZ( 0 );
			var way = to.Normal;
			var forward = ladder.Place.Rotation.Forward;
			if ( steering.Dot( way ) < 0.7071f || MathF.Abs( steering.Dot( forward ) ) < 0.866f ) continue;
			if ( way.Dot( forward ) < 0 && ladder.Top.z > feet.z + 1.9f * M ) continue;
			if ( camera.Dot( to ) < 0 ) continue;
			if ( Scene.GetAllComponents<Person>().Any( x => x.WorldPosition.Distance( ladder.Foot ) < 0.5f * M && !(x.GetComponent<BodyRagdoll>()?.Limp ?? false) ) ) continue;
			float away = to.Length;
			if ( away < nearest ) (best, nearest) = (ladder, away);
		}
		return best;
	}

	/// <summary>Whether a sphere touches the box around a ladder's own box, upright (ladder::get_bbox 0xA12820, ix_sphere_in_box).</summary>
	static bool Touches( Ladders.Ladder ladder, Vector3 centre, float radius )
	{
		var (low, high) = Box( ladder );
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( float x in new[] { low.x, high.x } )
			foreach ( float y in new[] { low.y, high.y } )
				foreach ( float z in new[] { low.z, high.z } )
				{
					var corner = ladder.Place.PointToWorld( new Vector3( x, y, z ) * M );
					min = Vector3.Min( min, corner );
					max = Vector3.Max( max, corner );
				}
		var closest = new Vector3( centre.x.Clamp( min.x, max.x ), centre.y.Clamp( min.y, max.y ), centre.z.Clamp( min.z, max.z ) );
		return closest.DistanceSquared( centre ) <= radius * radius;
	}

	/// <summary>A place on a ladder by its own axes (right, up, forward), in metres from its foot ("unrotate").</summary>
	static Vector3 On( Ladders.Ladder ladder, Vector3 local ) =>
		ladder.Foot + (ladder.Place.Rotation.Right * local.x + ladder.Place.Rotation.Up * local.y + ladder.Place.Rotation.Forward * local.z) * M;

	/// <summary>How high his feet are above its foot, in metres (the game's y, the world's).</summary>
	float Above => (_at.z - _ladder.Foot.z) / M;

	/// <summary>The rung his hands are on (ladder_compute_current_rung 0xA36A70): 7 with his feet at its foot.</summary>
	int Rung => Math.Max( 6 - (int)((Above + 0.3f) * -4), 0 );

	/// <summary>Where he rests with his hands on a rung (0xAC50EC).</summary>
	Vector3 RestAt( int rung ) => On( _ladder, new Vector3( 0, (rung - 6) * 0.25f, 0 ) + s_rest );

	/// <summary>
	/// What of the way to somewhere he goes in this time, when Guerrilla's code gives him a speed to go a share of it each frame (velocity = gap * share / dt).
	/// Ours: as at 30 frames a second, whatever the frame rate.
	/// </summary>
	static float Share( float aFrame, float delta ) => 1 - MathF.Pow( 1 - aFrame, delta * 30 );

	/// <summary>
	/// Gets him on (human_mount_ladder 0xAB8AE0): weapon put away, held by the ladder. At its foot, below its middle on the ground: he stands 0.59 m out
	/// from it, his feet on the nearest rung, and enters by "ladder enter a", "b" or "c" as the rungs left above are 0, 1 or 2 past a multiple of 3; within
	/// 0.4 m of its top: over it, 0.48 m in, facing back out, he goes down it by "ladder enter top" and slides; else he grabs it from the air. Ours: the people
	/// at its foot aren't asked to step aside.
	/// </summary>
	void Mount( Ladders.Ladder ladder )
	{
		_ladder = ladder;
		ladder.User = _player;
		_player.HeldBy = this;
		if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, true );
		Show( true );
		var mixer = Mixer;
		mixer.StopActing();
		_forceSlide = _forceExit = false;
		_grabRung = -1;
		_slideSpeed = _upSpeed = 0;

		var forward = ladder.Place.Rotation.Forward;
		var faces = Rotation.LookAt( forward.WithZ( 0 ), Vector3.Up );
		float above = (WorldPosition.z - ladder.Foot.z) / M, height = ladder.Height;
		Vector3 to;
		Rotation turned;
		string action, state;
		if ( ladder.Foot.z + height * 0.5f * M > WorldPosition.z && _player.Supported )
		{
			int feet = (int)(4 * (above + 0.125f));
			int left = (ladder.Rungs - feet - 6) % 3;
			action = left switch { 0 => "ladder enter a", 1 => "ladder enter b", 2 => "ladder enter c", _ => null };
			to = ladder.Foot - forward * 0.59f * M + Vector3.Up * 0.25f * feet * M;
			turned = faces;
			state = "ladder idle left";
		}
		else if ( MathF.Abs( height - above ) < 0.4f )
		{
			action = "ladder enter top";
			to = On( ladder, new Vector3( -0.05f, 0, 0.48f ) ).WithZ( ladder.Foot.z + height * M );
			turned = Rotation.FromYaw( faces.Yaw() + 180 );
			state = "ladder slide";
			_ = Loop();
		}
		else (action, to, turned, state) = Grab( ladder, faces );

		mixer.Play( state, 0 );
		_acting = action is null ? null : mixer.Do( action );
		_rootTime = _passed = 0;
		// set_action_starting_orient(.., 0.2): played from where it should be, he is brought there from where he is over 0.2 s
		_at = to;
		_facing = _rootFacing = turned;
		_alignBy = WorldPosition - to;
		_alignTurn = WorldRotation * turned.Inverse;
		_alignLeft = 0.2f;
	}

	/// <summary>
	/// Grabbing it from the air (human_mount_ladder 0xAB9150): his hands on the rung 6 above his feet, kept a multiple of 3 below its top; the grab by where
	/// he is across it (past 0.3 m right or left) or, in front of it, by which way he faces across it. The two front-diagonal grabs are chosen by how far
	/// he is below its foot, as Guerrilla's code has it, so they never are.
	/// </summary>
	(string Action, Vector3 To, Rotation Turned, string State) Grab( Ladders.Ladder ladder, Rotation faces )
	{
		float above = (WorldPosition.z - ladder.Foot.z) / M;
		int rung = (int)(4 * (above + 0.125f) + 6 + 0.001f);
		rung -= (rung - ladder.Rungs + 3000) % 3;
		if ( rung > ladder.Rungs ) rung = ladder.Rungs;
		else if ( rung < 6 ) rung += 3;
		var hands = On( ladder, new Vector3( 0, 0.25f * (rung - 6), 0 ) + s_rest ) + Vector3.Up * 0.15f * M;
		var rotation = ladder.Place.Rotation;
		var local = WorldPosition - ladder.Foot;
		float across = local.Dot( rotation.Right ) / M, up = local.Dot( rotation.Up ) / M, side = WorldRotation.Forward.Dot( rotation.Right );
		var right = rotation.Right * M;
		var forward = rotation.Forward * M;
		var below = Vector3.Up * 0.15f * M;
		const string State = "ladder idle left";
		if ( across > 0.3f && up < -0.3f ) return ("ladder grab air front right", hands + right * 0.458f - forward * 0.056f, Rotation.FromYaw( faces.Yaw() - 45 ), State);
		if ( across < -0.3f && up < -0.3f ) return ("ladder grab air front left", hands - right * 0.437f - forward * 0.056f, Rotation.FromYaw( faces.Yaw() + 45 ), State);
		if ( across > 0.3f || across >= -0.3f && side > 0.707f ) return ("ladder grab air left", hands + right * 0.5f - below, faces, State);
		if ( across < -0.3f || side < -0.707f ) return ("ladder grab air right", hands - right * 0.5f - below, faces, State);
		return ("ladder grab air front", hands - forward * 0.153f, faces, State);
	}

	/// <summary>A frame on the ladder (ladder_process_human 0xAC4520), by the stick forward (up) and back (down).</summary>
	void Climb( float delta )
	{
		var mixer = Mixer;
		var ladder = _ladder;
		// Forward on the stick, his or what walks him without keys
		float stick = _player.Stick?.x ?? Input.AnalogMove.x;
		bool acting = mixer.IsDoing( _acting );
		if ( !ladder.Enabled || !acting && _forceExit )
		{
			Off( false );
			return;
		}
		if ( Input.Pressed( "jump" ) && !acting )
		{
			Jump();
			return;
		}
		float was = _at.z;
		mixer.Update( delta );
		Root( acting );
		var face = Rotation.LookAt( ladder.Place.Rotation.Forward.WithZ( 0 ), Vector3.Up );
		// He turns to the ladder at 360° a second. Ours: not while a ladder clip plays, which turns him itself (Guerrilla's adjusting_orient)
		if ( _acting is null )
		{
			float now = _facing.Yaw(), by = MathX.DeltaDegrees( now, face.Yaw() );
			_facing = Rotation.FromYaw( now + by.Clamp( -360 * delta, 360 * delta ) );
		}

		if ( _acting is not null )
		{
			if ( _acting.Id == "ladder slide stop" )
			{
				float feet = _ladder.Foot.z + ((Math.Max( Rung, 0 ) - 6) * 0.25f - 0.125f) * M;
				_at.z += (feet - _at.z) * Share( 0.25f, delta );
			}
			_slideSpeed = -_upSpeed;
			if ( _acting.Id is "ladder climb left" or "ladder climb right" )
			{
				var line = RestAt( 0 );
				_at += (line - _at).WithZ( 0 ) * Share( 0.2f, delta );
			}
		}
		else if ( mixer.State == "ladder slide" ) Slide( stick, delta );
		else Idle( stick, delta );

		_upSpeed = (_at.z - was) / MathF.Max( delta, 0.001f ) / M;
		Place( delta );
	}

	/// <summary>Where the clip playing moves him, as its root track goes (human_controller_process_pre 0xA7C3F7 adds it), from where it began, in the axes he had then.</summary>
	void Root( bool acting )
	{
		if ( _acting is null ) return;
		var clip = _acting.Clip;
		float time = acting ? MathF.Min( _acting.Time, clip.Length ) : clip.Length;
		// The track is from its first frame, which may be turned ("ladder enter top" starts turned 180°)
		var (_, first) = RootOf( clip, 0 );
		var frame = _rootFacing * first.Inverse;
		var (from, _) = RootOf( clip, _rootTime );
		var (to, turn) = RootOf( clip, time );
		_at += frame * (to - from);
		_facing = frame * turn;
		_rootTime = time;
		// Its sounds: his steps on the rungs, which PersonSounds plays only from his own animations
		float phase = time / clip.Length;
		foreach ( var (at, sound, _) in clip.Sounds )
			if ( at > _passed && at <= phase ) _ = GuerrillaSounds.Play( sound, WorldPosition, GameObject, true );
		_passed = phase;
		if ( acting ) return;
		_acting = null;
		_rootTime = _passed = 0;
	}

	static (Vector3, Rotation) RootOf( AnimationClip clip, float time )
	{
		if ( !clip.HasRoot ) return (clip.Movement * (time / MathF.Max( clip.Length, 0.001f )), Rotation.Identity);
		clip.RootAt( time, out var place, out var turn );
		return (place, turn);
	}

	/// <summary>
	/// On the ladder, no clip playing (0xAC50EC): he is pulled to the rung his hands are on (a fifth of the way a frame). Up: past the top rung he gets off
	/// it by "ladder exit top left" or "right" (by the hand he last climbed with) and stands; else he climbs a hand ("ladder climb left" from idle left, to
	/// idle right, and the other way). Down: at the foot (rung 7 or less) he steps off, by "ladder exit bottom" only if coming down faster than 0.5 m/s;
	/// above it he starts sliding ("ladder slide start left" or "right").
	/// </summary>
	void Idle( float stick, float delta )
	{
		var mixer = Mixer;
		int rung = Rung;
		_at += (RestAt( rung ) - _at) * Share( 0.2f, delta );
		bool left = mixer.State == "ladder idle left";
		if ( stick > 0.05f )
		{
			if ( rung >= _ladder.Rungs )
			{
				Do( left ? "ladder exit top left" : "ladder exit top right" );
				mixer.Play( "stand", 0.3f );
				_forceExit = true;
			}
			else
			{
				Do( left ? "ladder climb left" : "ladder climb right" );
				mixer.Play( left ? "ladder idle right" : "ladder idle left", 0.3f );
			}
		}
		else if ( stick < -0.05f )
		{
			if ( rung <= 7 )
			{
				if ( _upSpeed < -0.5f ) Do( "ladder exit bottom" );
				mixer.Play( "stand", 0.3f );
				_forceExit = true;
			}
			else
			{
				Do( left ? "ladder slide start left" : "ladder slide start right" );
				mixer.Play( "ladder slide", 0.3f );
				_slideSpeed = 0;
				_forceSlide = true;
				_grabRung = -1;
				_ = Loop();
			}
		}
	}

	/// <summary>
	/// Sliding, no clip playing (0xAC49D5): held back, he goes on toward 5 m/s; let go, he brakes to a rung a multiple of 3 below the top (3 lower if he
	/// couldn't stop before it at 20 m/s²), by 2.5, 1.25 and 0.625 m/s as he comes within 0.25, 0.125 and 0.05 m, and there stops ("ladder slide stop",
	/// idle left). His speed changes by at most 20 m/s a second; the loop's loudness goes with it. At the foot or on the ground: with ground within 1 m below
	/// him he gets off ("ladder exit bottom", the release sound), else he lets go. Guerrilla's braking speeds are times 1/30 s over the frame's time; ours as
	/// at 30 frames a second.
	/// </summary>
	void Slide( float stick, float delta )
	{
		var mixer = Mixer;
		_slideSpeed = _slideSpeed.Clamp( 0, SlideFastest );
		float target;
		if ( _forceSlide || stick < -0.05f )
		{
			target = SlideFastest;
			_grabRung = -1;
		}
		else
		{
			float exact = (Above + 0.125f) * 4 + 6;
			if ( _grabRung == -1 )
			{
				int rung = (int)(exact + 0.001f);
				rung -= (rung - _ladder.Rungs + 3000) % 3;
				rung = Math.Min( rung, _ladder.Rungs );
				float stop = _slideSpeed > 0.625f ? (_slideSpeed * _slideSpeed - 0.390625f) / 40 : 0;
				if ( stop > (exact - rung) * 0.25f ) rung -= 3;
				_grabRung = rung;
			}
			float gap = (exact - _grabRung) * 0.25f;
			target = gap > 0.25f ? 2.5f : gap > 0.125f ? 1.25f : gap > 0.05f ? 0.625f : -1;
			if ( target < 0 )
			{
				Do( "ladder slide stop" );
				mixer.Play( "ladder idle left", 0.3f );
				_slideSpeed = target = 0;
				StopLoop();
			}
		}
		_forceSlide = false;
		_slideSpeed += (target - _slideSpeed).Clamp( -SlideSpeedUp * delta, SlideSpeedUp * delta );
		if ( _loop is not null ) _loop.Volume = _slideSpeed / SlideFastest;

		var ground = Scene.Trace.Ray( _at + Vector3.Up * 0.2f * M, _at + Vector3.Down * 0.05f * M ).WithoutTags( BodyRagdoll.Tag ).Run();
		if ( Above < 0.05f || ground.Hit )
		{
			if ( Scene.Trace.Ray( _at + Vector3.Up * 0.2f * M, _at + Vector3.Down * M ).WithoutTags( BodyRagdoll.Tag ).Run().Hit )
			{
				Do( "ladder exit bottom" );
				mixer.Play( "stand", 0.3f );
				_forceExit = true;
				_slideSpeed = 0;
				StopLoop();
				_ = GuerrillaSounds.Play( "MOV_FOLEY_LADDER_RELEASE_01", WorldPosition, GameObject, true );
			}
			else
			{
				Off( false );
				return;
			}
		}
		_at.z -= _slideSpeed * delta * M;
		var line = On( _ladder, s_slide );
		_at += (line - _at).WithZ( 0 ) * Share( 0.2f, delta );
	}

	void Do( string action )
	{
		_acting = Mixer.Do( action );
		_rootFacing = _facing;
		_rootTime = _passed = 0;
	}

	/// <summary>Puts him where the ladder code has him, brought there over the 0.2 s after he got on.</summary>
	void Place( float delta )
	{
		_alignLeft = MathF.Max( 0, _alignLeft - delta );
		float share = _alignLeft / 0.2f;
		WorldPosition = _at + _alignBy * share;
		WorldRotation = Rotation.Slerp( Rotation.Identity, _alignTurn, share ) * _facing;
	}

	/// <summary>
	/// Jump (human_ladder_jump 0xAC4470, then human_jump): from a hand's idle he jumps off by "ladder jump left" or "right" and on as from the ground;
	/// sliding he only lets go. Ours: the clip plays on as he jumps, and what it moves him by is given to him as a speed over its length.
	/// </summary>
	void Jump()
	{
		var mixer = Mixer;
		string state = mixer.State;
		if ( state is not ("ladder idle left" or "ladder idle right") )
		{
			Off( false );
			return;
		}
		var jumped = mixer.Do( state == "ladder idle left" ? "ladder jump left" : "ladder jump right" );
		var push = jumped is null ? Vector3.Zero : _facing * jumped.Clip.Movement / M / MathF.Max( jumped.Clip.Length, 0.1f );
		Off( true, push.WithZ( 0 ) );
		_jumped = jumped;
		if ( jumped is not null ) Show( true );
	}

	/// <summary>
	/// Gets him off (human_dismount_ladder 0xAC4300) where he is: the ladder is free, his weapon back, the slide's loop stopped; he goes on by himself,
	/// falling if there is nothing under him.
	/// </summary>
	void Off( bool jump, Vector3 velocity = default )
	{
		if ( _ladder is not null ) _ladder.User = null;
		_ladder = null;
		_acting = null;
		StopLoop();
		Show( false );
		if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, false );
		if ( _player.HeldBy == this ) _player.LetGo( velocity, jump );
	}

	/// <summary>The slide's loop (ladder_start_slide_sound 0xA369F0, Ladder_slide_loop_cue): flat, his own.</summary>
	async Task Loop()
	{
		StopLoop();
		var loop = await GuerrillaSounds.Play( "MOV_FOLEY_LADDER_LOOP_01", WorldPosition, GameObject, true );
		if ( loop is null ) return;
		if ( _ladder is null || Mixer?.State != "ladder slide" ) loop.Stop( 0 );
		else _loop = loop;
	}

	void StopLoop()
	{
		_loop?.Stop( 0.1f );
		_loop = null;
	}

	protected override void OnDestroy()
	{
		if ( _ladder is not null ) Off( false );
	}
}
