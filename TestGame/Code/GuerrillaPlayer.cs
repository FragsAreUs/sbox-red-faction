using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's player on foot: its size, speeds, slopes, steps, jump and fall, in its own numbers. Speeds are in metres a second, places in
/// s&amp;box's units.
/// </summary>
public sealed class GuerrillaPlayer : Component
{
	public const float M = 39.37f;

	/// <summary>What Guerrilla does a little of each frame is done as if a frame took this long.</summary>
	const float FramesASecond = 60;

	const float Radius = 0.4f, Standing = 1.8f, CrouchedHeight = 1.2f, InTheAir = 1.5f;
	/// <summary>How far the capsule starts above the feet, and how far it keeps off the ground.</summary>
	const float Lift = 0.06f, Keep = 0.05f;

	[Property] public float RunSpeed { get; set; } = 5;
	[Property] public float SprintSpeed { get; set; } = 8;
	[Property] public float Acceleration { get; set; } = 10;
	[Property] public float CrouchTimes { get; set; } = 0.5f;
	[Property] public float AimTimes { get; set; } = 0.35f;
	[Property] public float JumpHeight { get; set; } = 1.2f;
	[Property] public float Gravity { get; set; } = 9.8f;
	/// <summary>How fast he turns to where he goes, in degrees a second.</summary>
	[Property] public float TurnSpeed { get; set; } = 300;
	/// <summary>How much of the stick the walk key leaves. The speed goes with its square.</summary>
	[Property] public float WalkStick { get; set; } = 0.5f;
	[Property] public string Character { get; set; } = "rfg_pc";

	public enum States { Standard, Jump, Fall }

	public States State { get; private set; }
	public Vector3 Velocity { get; private set; }
	public bool Supported { get; private set; }
	public bool Sliding { get; private set; }
	public bool Stepping { get; private set; }
	public bool Crouching { get; private set; }
	public bool Sprinting { get; private set; }
	public bool Aiming { get; private set; }
	/// <summary>How much of a sprint is left: 1 while sprinting, down to 0.</summary>
	public float SprintLeft => (_sprintFor / 0.3f).Clamp( 0, 1 );
	/// <summary>Whether he is about to jump or jumps.</summary>
	public bool Jumping => _jumpIn >= 0 || State == States.Jump;
	/// <summary>His cover (PlayerCover): whether he is in it, for those who look for him (perception halves its reach, aim drift adds Player_in_cover).</summary>
	public PlayerCover Cover { get; private set; }
	public bool InCover => Cover?.InCover ?? false;
	/// <summary>His weapons, null until they are there.</summary>
	public PlayerWeapons Weapons => _weapons;
	/// <summary>His animations, null until they are there.</summary>
	public AnimationMixer Mixer => _mixed?.Mixer;
	/// <summary>How fast he last came down.</summary>
	public float Impact { get; private set; }
	/// <summary>Where he starts.</summary>
	public Vector3 Home { get; set; }
	/// <summary>Whether he waits for the ground to be there.</summary>
	public bool Waiting { get; private set; } = true;
	/// <summary>Whether the camera flies on its own.</summary>
	public bool Flying { get; private set; }
	public Vector3 GroundNormal { get; private set; } = Vector3.Up;

	/// <summary>Set to walk him without keys: forward and left, at most 1.</summary>
	public Vector2? Stick { get; set; }
	public bool HoldSprint { get; set; }
	/// <summary>Set while something else moves and animates him, as a ladder does (LadderClimber); his camera still follows him.</summary>
	public Component HeldBy { get; set; }

	/// <summary>
	/// Let go by what held him, at a velocity in metres a second; jumping, he jumps from there as from the ground (after human_ladder_jump, human_jump
	/// goes on as a standing jump: Re-Mars-tered 0xAC4470, 0xAC773D).
	/// </summary>
	public void LetGo( Vector3 velocity, bool jump )
	{
		HeldBy = null;
		Velocity = velocity;
		_moving = velocity.WithZ( 0 );
		_lastUp = velocity.z;
		Supported = false;
		State = States.Standard;
		_air = _speedDown = _fallingFor = _stateFor = 0;
		_wasJumping = _wasFalling = false;
		_jumpIn = jump ? 0 : -1;
		if ( jump ) _jumpAgain = 1.1f;
	}

	public void AskJump() => _askedJump = true;
	public void AskCrouch( bool on ) => _wantCrouch = on;

	/// <summary>How he moves on foot, in metres a second, and how the keys want him to; nothing without any.</summary>
	public Vector3 Moving => _moving;
	public Vector3 Wanted { get; private set; }
	/// <summary>Whether the stick is far enough out for a run: how far that is in Guerrilla isn't known, this is a guess.</summary>
	public bool RunsByStick => _stick.LengthSquared > 0.5f;
	/// <summary>How long he has been off the ground.</summary>
	public float InAir => _air;

	GuerrillaCamera _camera;
	SkinnedModelRenderer _body;
	/// <summary>His drawn body.</summary>
	public SkinnedModelRenderer Drawn => _body;
	MixedAnimation _mixed;
	PlayerWeapons _weapons;
	Vector3 _moving;
	Vector2 _stick;
	readonly HashSet<PushedProp> _pushed = new();
	float _sprintFor, _jumpIn = -1, _jumpAgain, _supportedFor, _stepDown, _slidFor, _air, _standAgain, _lastUp, _waited, _speedDown, _stateFor, _landed = 1;
	bool _wantCrouch, _noGroundAhead, _flatAhead, _nearStep, _askedJump, _loaded, _wasJumping, _wasFalling, _runningJump;

	protected override void OnStart()
	{
		Home = WorldPosition;
		_camera = GetOrAddComponent<GuerrillaCamera>();
		Cover = GetOrAddComponent<PlayerCover>();
		Cover.Begin( this, _camera );
		Thing = GetOrAddComponent<WorldThing>();
		Thing.Kind = ThingKind.Player;
		Thing.Team = "Guerilla";
		Thing.Died += ( _, hurt ) => Die( hurt );
		Thing.Hurted += ( _, _ ) => Cry( "voc_pain_pc" );
		// What hit him shakes the camera by its weapon's Player_Hit_Camera_Shake (npc_* or no_shake)
		Thing.Hurted += ( _, hurt ) => CameraShakes.Start( Scene, hurt.Weapon?.Values.Text( "visuals/player_hit_camera_shake" ), 1, hurt.Place );
		GuerrillaHud.Health ??= player => (player.Thing?.Share ?? 1, null);
		_ = Dress();
	}

	/// <summary>His hit points and what hurts him.</summary>
	public WorldThing Thing { get; private set; }
	/// <summary>Whether he lies limp: knocked down or dead.</summary>
	public bool Down => GetComponent<BodyRagdoll>()?.Limp ?? false;
	/// <summary>When he comes back after dying (Time.Now).</summary>
	float _backAt = -1;
	/// <summary>How long after dying he comes back at a safehouse, in seconds. Ours: Guerrilla's death screen is still to come.</summary>
	const float DeadFor = 6;

	async Task Dress()
	{
		await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		// His hit points are character.xtbl's for him
		if ( (await PeopleTables.Get()).Characters.GetValueOrDefault( Character ) is { } him && Thing.IsValid() )
		{
			Thing.MostHealth = Thing.Health = him.Health;
			_persona = him.Personas.FirstOrDefault();
		}
		var model = await Model.LoadAsync( $"mount://{Edition.Ident}/characters/{Character}.vmdl" );
		if ( !this.IsValid() || model is null || model.IsError ) return;
		_body = AddComponent<SkinnedModelRenderer>();
		_body.Model = model;
		_body.UseAnimGraph = false;
		// Until the rest is loaded
		_body.Sequence.Name = "stand";
		AddComponent<PersonSounds>().Character = Character;
		_mixed = AddComponent<MixedAnimation>();
		await _mixed.Load( _body, $"mount://{Edition.Ident}/characters/{Character}.vmdl", Holding );
		var tags = await ModelTags.Load( $"mount://{Edition.Ident}/characters/{Character}.vmdl" );
		if ( !this.IsValid() || _mixed.Mixer is null ) return;
		_weapons = GetOrAddComponent<PlayerWeapons>();
		_weapons.Begin( this, _camera, _mixed, tags, x => model.Bones.GetBone( x )?.Index ?? -1, model.Bones.AllBones.Select( x => x.Parent?.Index ?? -1 ).ToArray() );
		GetOrAddComponent<WeaponHud>().Weapons = _weapons;
	}

	/// <summary>Puts him back where he started.</summary>
	[ConCmd( "rfg_home" )]
	public static void GoHome()
	{
		foreach ( var player in Game.ActiveScene?.GetAllComponents<GuerrillaPlayer>() ?? Array.Empty<GuerrillaPlayer>() ) player.PutAt( player.Home );
	}

	/// <summary>Puts him at a place, upright, facing a heading (in degrees; his own if none); he waits there until there is ground.</summary>
	public void PutAt( Vector3 place, float? heading = null )
	{
		// Knocked down or falling limp he is himself again there
		if ( Thing.IsValid() && !Thing.Dead && GetComponent<BodyRagdoll>() is { Limp: true } ragdoll )
		{
			ragdoll.Stop();
			if ( _weapons.IsValid() ) _weapons.PutAway( this, false );
		}
		_fallingLimp = false;
		_fallingFor = 0;
		HeldBy = null;
		WorldPosition = place;
		// Upright, about his heading: a ragdoll left him rolled off his axis, and only turning put him right again
		WorldRotation = Rotation.FromYaw( heading ?? WorldRotation.Yaw() );
		Velocity = _moving = Vector3.Zero;
		State = States.Standard;
		Waiting = true;
		_waited = _sprintFor = 0;
		_jumpIn = -1;
	}

	protected override void OnUpdate()
	{
		if ( Input.Pressed( "flashlight" ) ) Fly( !Flying );
		if ( Flying ) return;

		float delta = MathF.Min( Time.Delta, 0.05f );
		Cover.Tick( delta );
		// Knocked down, dead, on a ladder: out of cover (human_ragdoll_start RM 0xAC9C77, human ladder RM 0xAB8BD6)
		if ( Thing.Dead || Down || HeldBy.IsValid() ) Cover.Exit( false );
		if ( Thing.Dead || Down )
		{
			if ( Choosing ) Choose();
			else if ( Thing.Dead && _backAt >= 0 && Time.Now >= _backAt )
			{
				if ( _continued ) ComeBack();
				else OpenDeathMenu();
			}
			else if ( _fallingLimp ) ComeDownLimp( delta );
			_camera.Follow( this, delta );
			return;
		}
		if ( HeldBy.IsValid() )
		{
			_camera.Follow( this, delta );
			return;
		}
		if ( Waiting ) WaitForGround( delta );
		else
		{
			Controls( delta );
			_weapons?.Control( delta );
			Cover.DoFrame();
			if ( Cover.Diving ) Dive();
			else Move( delta );
			if ( WorldPosition.z < -300 * M ) PutAt( Home );
		}
		Turn( delta );
		Animate( delta );
		_camera.Follow( this, delta );
	}

	/// <summary>In a vehicle or at a turret he is out of cover (vehicle_interaction_request_enter_internal RM 0xBB8047).</summary>
	protected override void OnDisabled() => Cover?.Exit( false );

	/// <summary>Diving out of cover the clip moves him; then he goes on from where it left him.</summary>
	void Dive()
	{
		Cover.Dived();
		Velocity = _moving = Vector3.Zero;
		if ( !Cover.Diving ) Supported = false;
	}

	/// <summary>Not looking along the weapon any more, as cover ends it.</summary>
	public void StopAiming() => Aiming = false;

	/// <summary>Behind low cover he crouches (cur_stance HST_CROUCH, RM 0xAA0D84), and stays down while in it.</summary>
	public void CrouchForCover()
	{
		Crouching = true;
		_standAgain = 0;
	}

	void Fly( bool on )
	{
		Flying = on;
		foreach ( var world in Scene.GetAllComponents<WorldStreamer>() ) world.Viewer = on ? null : GameObject;
		if ( !on ) PutAt( Scene.Camera.WorldPosition - Vector3.Up * 1.6f * M );
	}

	/// <summary>Holds him while the world there isn't loaded yet.</summary>
	void WaitForGround( float delta )
	{
		_waited += delta;
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		if ( world.IsValid() && (world.HeightAt( WorldPosition ) is null || world.Waiting > 0 || _waited < 1.5f) && _waited < 30 ) return;
		var hit = Scene.Trace.Ray( WorldPosition + Vector3.Up * M, WorldPosition + Vector3.Down * 300 * M ).Run();
		if ( !hit.Hit && _waited < 60 ) return;
		Waiting = false;
		if ( hit.Hit && !hit.StartedSolid && hit.Distance < 6 * M ) WorldPosition = hit.EndPosition + Vector3.Up * 0.1f * M;
	}

	void Controls( float delta )
	{
		_sprintFor -= delta;
		_jumpAgain -= delta;
		_standAgain -= delta;

		var stick = Stick ?? new Vector2( Input.AnalogMove.x, Input.AnalogMove.y );
		if ( stick.Length > 1 ) stick = stick.Normal;
		if ( Stick is null && Input.Down( "walk" ) ) stick *= WalkStick;
		if ( stick.LengthSquared < 0.0001f ) stick = Vector2.Zero;

		// The cover key, Left Shift (CBA_OFC_COVER; ours, the user's): see PlayerCover.MaySprint
		bool coverKey = Stick is null && Input.Pressed( "run" );
		if ( coverKey ) Cover.Pressed();

		if ( Input.Pressed( "duck" ) ) _wantCrouch = !_wantCrouch;
		if ( State == States.Jump ) _wantCrouch = false;
		if ( _wantCrouch && !Crouching && Supported )
		{
			Crouching = true;
			_standAgain = 0;
		}
		// Behind low cover he stays down (human_move_stop_crouching RM 0xA809E0)
		else if ( !_wantCrouch && Crouching && !(InCover && Cover.Low) ) StandUp();

		Aiming = Input.Down( "attack2" ) && (_weapons?.MayAim ?? true) && (!InCover || Cover.MayZoom);
		Sprinting = (Input.Down( "run" ) || HoldSprint) && State == States.Standard && Cover.MaySprint( Input.Down( "run" ), coverKey ) && !Cover.Diving;
		// Sprinting in cover leaves it diving (RM 0x701860)
		if ( Sprinting ) Cover.Dive();
		if ( Sprinting && Crouching )
		{
			_wantCrouch = false;
			StandUp();
			Sprinting = !Crouching;
		}
		if ( Sprinting )
		{
			_sprintFor = 0.3f;
			Aiming = false;
			// Sprinting with no direction goes on the way he faces
			if ( stick == Vector2.Zero )
			{
				var ahead = Rotation.FromYaw( -_camera.Heading ) * WorldRotation.Forward;
				stick = new Vector2( ahead.x, ahead.y ).Normal;
			}
		}
		_stick = stick;

		bool jump = Input.Pressed( "jump" ) || _askedJump;
		_askedJump = false;
		// Jumping in cover vaults low cover or rolls out at an edge instead (RM 0x701624)
		if ( jump && Cover.Dive() ) jump = false;
		if ( jump && _jumpAgain <= 0 && State == States.Standard && Supported && _jumpIn < 0 )
		{
			_jumpAgain = 1.1f;
			_jumpIn = 0.1f;
			_wantCrouch = false;
		}
		Cover.Movement( _stick );
	}

	/// <summary>Up again, unless something is over him.</summary>
	void StandUp()
	{
		if ( _standAgain > 0 || !Crouching ) return;
		_standAgain = 0.6f;
		var from = WorldPosition + Vector3.Up * M;
		if ( Scene.Trace.Sphere( 0.36f * M, from, from + Vector3.Up * 0.3f * M ).Run().Hit ) return;
		Crouching = false;
	}

	/// <summary>The fastest he may go now.</summary>
	float TopSpeed()
	{
		float top = _sprintFor > 0 ? MathX.Lerp( RunSpeed, SprintSpeed, _sprintFor / 0.3f ) : RunSpeed;
		if ( Aiming ) top *= AimTimes;
		else if ( Crouching ) top *= CrouchTimes;
		top *= _weapons?.SpeedTimes ?? 1;
		return State == States.Standard ? top : MathF.Min( 20, MathF.Max( top, Velocity.WithZ( 0 ).Length ) );
	}

	void Move( float delta )
	{
		// Where the keys want him to go, and as near to it as he can speed up in this time
		float speed = _sprintFor > 0 ? 1 : _stick.LengthSquared.Clamp( 0, 1 );
		var wanted = _stick == Vector2.Zero ? Vector3.Zero : Rotation.FromYaw( _camera.Heading ) * new Vector3( _stick.x, _stick.y, 0 ).Normal * speed * TopSpeed();
		// In cover he goes along the wall as cover has him
		if ( InCover ) wanted = _moving = Cover.Wanted;
		Wanted = wanted;
		if ( _weapons?.Carry is { } carried ) wanted = _moving = carried;
		float change = (wanted - _moving).Length;
		float step = (Acceleration * 0.5f * change + Acceleration) * delta * (Supported ? 1 : 0.5f);
		_moving = change <= step ? wanted : _moving + (wanted - _moving) / change * step;

		float jump = 0;
		if ( _jumpIn >= 0 && (_jumpIn -= delta) < 0 )
		{
			jump = JumpHeight;
			State = States.Jump;
			_stateFor = 0;
			_jumpIn = -1;
		}

		var desired = Supported ? _moving : _moving * (MathF.Abs( _stick.x ) + MathF.Abs( _stick.y )).Clamp( 0, 1 );
		WorldPosition = GetOut( WorldPosition, delta );
		var velocity = NextVelocity( desired, jump, delta );
		if ( _isIn ) velocity.z = MathF.Max( 0, velocity.z );
		var place = WorldPosition;
		Velocity = Slide( ref place, velocity, delta );
		if ( Supported && !Stepping && Velocity.z <= 1.5f ) place = KeepOffGround( place );
		WorldPosition = place;
		Fall( delta );
	}

	/// <summary>What of a frame's share of something there is in this time.</summary>
	static float Share( float aFrame, float delta ) => 1 - MathF.Pow( 1 - aFrame, delta * FramesASecond );

	/// <summary>The velocity of this frame, from what he stands on, the last one and the one he wants.</summary>
	Vector3 NextVelocity( Vector3 desired, float jump, float delta )
	{
		var velocity = Velocity;
		bool wasSupported = Supported, wasSliding = Sliding, wasStepping = Stepping, steep = !(_flatAhead || _nearStep);

		var ground = Body( WorldPosition, WorldPosition + Vector3.Down * (Keep + 0.05f) * M );
		bool supported = ground.Hit;
		var normal = ground.Hit && !ground.StartedSolid ? ground.Normal : Vector3.Up;
		float up = normal.z;
		if ( supported && up < 0.7f && steep )
		{
			// Too steep to stand on: he can't push up it, and below about 57 degrees it isn't ground at all
			if ( up < 0.55f ) supported = false;
			var away = normal.WithZ( 0 ).Normal;
			float into = desired.Dot( away );
			if ( into < 0 ) desired -= away * into;
		}
		if ( steep && velocity.z > _lastUp && !wasSupported && jump == 0 && _lastUp + 5 > velocity.z ) velocity.z = _lastUp;
		_lastUp = velocity.z;
		if ( velocity.z > 1.5f && supported && (MathF.Abs( velocity.Normal.Dot( normal ) ) > 0.05f || (up < 0.7f && _lastUp > 0)) ) supported = false;
		if ( !supported )
		{
			normal = Vector3.Up;
			up = 1;
		}
		GroundNormal = normal;
		Supported = supported;

		float gain = 1;
		if ( !supported && !wasStepping )
		{
			gain = Share( 0.05f, delta );
			wasSliding = false;
		}
		else if ( !wasSupported ) _supportedFor = 0.2f;

		float lift = 0;
		bool climbing = StepUp( desired, supported, wasStepping, delta, ref lift );
		if ( !climbing && up < 0.8f && desired.Dot( normal ) < 0 ) gain = Share( (1 - (0.8f - up) * 10).Clamp( 0, 1 ), delta );
		bool sliding = wasSliding || (!wasSupported && supported && up < 0.8f);
		if ( sliding && _slidFor > 0.5f ) gain = Share( 0.05f, delta );

		// Along the ground, at the speed he would have on the level
		var along = desired;
		if ( supported && desired.LengthSquared > 0 ) along = (desired - Vector3.Up * (desired.Dot( normal ) / MathF.Max( up, 0.2f ))).Normal * desired.Length;
		along.z += lift;
		var next = velocity + (along - velocity) * gain;

		Sliding = false;
		if ( !climbing && supported && (up < 0.72f || (up < 0.8f && desired.LengthSquared > 0)) )
		{
			float share = ((0.8f - up) * 10).Clamp( 0, 1 );
			var kept = velocity;
			if ( share >= 1 ) kept -= normal * kept.Dot( normal );
			// The way down the slope, the longer the steeper
			var down = normal * up - Vector3.Up;
			next = next * (1 - share) + kept * share + down * delta * Gravity * share;
			Sliding = up < 0.7f || (sliding && next.Length > 3 && next.z < -1);
		}
		else if ( sliding )
		{
			float fast = velocity.Length;
			Sliding = fast > MathF.Min( 1, desired.Length + 0.5f ) && (fast > 1 && velocity.Normal.Dot( desired.Normal ) < 0.8f || fast > desired.Length + 0.5f);
		}
		_slidFor = Sliding ? _slidFor + delta : 0;

		if ( !supported && !Stepping ) next.z = velocity.z;
		// Just off the ground going up, not from a jump: he doesn't fly off
		if ( !Stepping && ((wasSupported && !supported && !wasSliding) || wasStepping) && velocity.z > 0 && velocity.z < 9 && State != States.Jump ) next.z -= velocity.z;
		if ( State == States.Standard && !Stepping )
		{
			if ( wasSupported && !supported && _supportedFor <= 0 && !_noGroundAhead ) _stepDown = 0.2f;
			if ( next.z > 0 && next.z < 9 ) next.z *= 0.5f;
			if ( _stepDown > 0 )
			{
				next.z -= delta * 9;
				if ( supported ) _supportedFor = _stepDown;
			}
		}
		_stepDown -= delta;
		_supportedFor -= delta;
		if ( !supported ) _supportedFor = 0;
		if ( !supported && !Stepping ) next.z -= Gravity * delta;
		if ( supported && !Stepping && next.Dot( normal ) < 0 ) next -= normal * next.Dot( normal );
		if ( jump > 0 )
		{
			next.z = _lastUp = MathF.Sqrt( 2 * Gravity * jump );
			Supported = false;
		}
		return next;
	}

	/// <summary>A step ahead that he can climb, up to about 0.7 m: while there is one, he is lifted as he pushes against it.</summary>
	bool StepUp( Vector3 desired, bool supported, bool wasStepping, float delta, ref float lift )
	{
		_flatAhead = _nearStep = false;
		if ( desired.IsNearZeroLength || (!supported && !wasStepping) )
		{
			Stepping = false;
			if ( !supported ) _noGroundAhead = false;
			return false;
		}
		var ahead = desired.Normal;
		var start = WorldPosition + desired * M * delta + ahead * 0.56f * M + Vector3.Up * 0.7f * M;
		var hit = Scene.Trace.Ray( start, start + Vector3.Down * 2.2f * M ).Run();
		_noGroundAhead = !hit.Hit;
		if ( !hit.Hit )
		{
			Stepping = false;
			return false;
		}
		if ( hit.Normal.z <= 0.72f && !Stepping ) return false;
		_nearStep = true;
		// Only from the ground, slowed down by the step and not rising
		if ( !Stepping && (desired.WithZ( 0 ).LengthSquared <= 1.2f || !supported || Velocity.z >= 0.3f || Velocity.WithZ( 0 ).LengthSquared >= 12) ) return false;

		float? top = null;
		if ( hit.HitPosition.z > WorldPosition.z && hit.Normal.z > 0.7f && !hit.StartedSolid ) top = hit.HitPosition.z;
		else
		{
			start += Vector3.Up * 0.4f * M;
			var ball = Scene.Trace.Sphere( 0.25f * M, start, start + Vector3.Down * 2.6f * M ).Run();
			if ( ball.Hit && !ball.StartedSolid && ball.HitPosition.z > WorldPosition.z && ball.Normal.z > 0.6f && start.z - 0.1f * M > ball.EndPosition.z ) top = ball.HitPosition.z;
		}
		if ( top is null || Scene.Trace.Ray( start - ahead * 0.5f * M, start ).Run().Hit )
		{
			Stepping = false;
			return false;
		}
		_flatAhead = true;
		if ( Stepping || start.z - top.Value < 0.52f * M )
		{
			lift = desired.Length * 10 / FramesASecond;
			Stepping = true;
		}
		return true;
	}

	float Height => State != States.Standard && !Supported ? InTheAir : Crouching ? CrouchedHeight : Standing;

	SceneTraceResult Body( Vector3 from, Vector3 to )
	{
		var trace = Scene.Trace.Capsule( new Capsule( Vector3.Up * (Radius + Lift) * M, Vector3.Up * (Height - Radius) * M, Radius * M ), from, to ).WithoutTags( BodyRagdoll.Tag, WalkerBody.HullTag );
		var hit = trace.Run();
		if ( !hit.StartedSolid ) return hit;
		// He doesn't fall through what came down on him
		if ( _isIn && to.z < from.z && (to - from).WithZ( 0 ).Length < 0.01f ) return hit;
		// What is loose and what he is in don't hold him, the rest does
		var best = trace.IgnoreDynamic().Run();
		if ( best.StartedSolid ) return best;
		var all = trace.RunAll().ToList();
		var isIn = all.Where( x => x.StartedSolid ).Select( x => x.Body ).ToHashSet();
		foreach ( var one in all )
			if ( one.Hit && !one.StartedSolid && one.Body.IsValid() && one.Body.BodyType == PhysicsBodyType.Dynamic && !isIn.Contains( one.Body ) && one.Fraction < best.Fraction ) best = one;
		return best;
	}

	/// <summary>Lighter parts of buildings (in kilograms) give way to him; how fast he gets out of them, in metres a second.</summary>
	const float GivesWay = 500, OutSpeed = 2.5f;
	/// <summary>Whether a loose part of a building is where he is.</summary>
	bool _isIn;

	/// <summary>Out of the loose parts of buildings that came down on him, as far as there is room.</summary>
	Vector3 GetOut( Vector3 place, float delta )
	{
		var from = place + Vector3.Up * (Radius + Lift) * M;
		var middle = place + Vector3.Up * Height / 2 * M;
		var away = Vector3.Zero;
		var seen = new HashSet<PhysicsBody>();
		foreach ( var hit in Scene.Trace.Capsule( new Capsule( Vector3.Zero, Vector3.Up * (Height - 2 * Radius - Lift) * M, Radius * M ), from, from + Vector3.Up * 0.01f ).WithoutTags( BodyRagdoll.Tag, WalkerBody.HullTag ).RunAll() )
		{
			var body = hit.Body;
			if ( !hit.StartedSolid || !body.IsValid() || body.BodyType != PhysicsBodyType.Dynamic || !seen.Add( body ) ) continue;
			if ( hit.GameObject.IsValid() && hit.GameObject.GetComponent<PushedProp>().IsValid() ) continue;
			var near = body.FindClosestPoint( middle );
			var way = middle - near;
			way = way.Length < 1 ? Vector3.Up : way.Normal;
			float into = body.GetVelocityAtPoint( near ).Dot( way );
			if ( body.Mass < GivesWay && into > -M ) body.ApplyImpulseAt( near, -way * (into + M) * body.Mass );
			away += way;
		}
		_isIn = seen.Count > 0;
		if ( !_isIn ) return place;
		away.z = MathF.Max( 0, away.z );
		away = away.Length < 0.1f ? Vector3.Up : away.Normal;
		return Body( place, place + away * OutSpeed * M * delta ).EndPosition;
	}

	/// <summary>Pushes the loose props he is in or that he walks into.</summary>
	void Push( GameObject thing, Vector3 place, Vector3 normal, Vector3 velocity, float delta )
	{
		if ( !thing.IsValid() || thing.GetComponent<PushedProp>() is not { } prop || !_pushed.Add( prop ) ) return;
		prop.Push( velocity, WorldRotation.Right, place, normal, delta * FramesASecond );
	}

	void PushWhatHeIsIn( Vector3 velocity, float delta )
	{
		var from = WorldPosition + Vector3.Up * (Radius + Lift) * M;
		foreach ( var hit in Scene.Trace.Capsule( new Capsule( Vector3.Zero, Vector3.Up * (Height - 2 * Radius - Lift) * M, Radius * M ), from, from + Vector3.Up * 0.01f ).RunAll() )
		{
			if ( !hit.StartedSolid || !hit.GameObject.IsValid() || hit.GameObject.GetComponent<PushedProp>() is null ) continue;
			var away = (WorldPosition - hit.GameObject.WorldPosition).WithZ( 0 ).Normal;
			Push( hit.GameObject, hit.GameObject.WorldPosition, away, velocity, delta );
		}
	}

	/// <summary>Moves him, along whatever he meets. What is left of the velocity comes back.</summary>
	Vector3 Slide( ref Vector3 place, Vector3 velocity, float delta )
	{
		_pushed.Clear();
		PushWhatHeIsIn( velocity, delta );
		var planes = new List<Vector3>();
		float left = delta;
		for ( int n = 0; n < 5 && left > 0.0001f && velocity.Length > 0.001f; n++ )
		{
			var hit = Body( place, place + velocity * M * left );
			if ( hit.StartedSolid )
			{
				place = Unstick( place );
				break;
			}
			place = hit.EndPosition;
			if ( !hit.Hit ) break;
			left *= 1 - hit.Fraction;
			var normal = hit.Normal;
			Push( hit.GameObject, hit.HitPosition, normal, velocity, delta );
			place += normal * 0.05f;
			// On the ground a wall that leans is still a wall
			if ( Supported && !Stepping && normal.z > 0 && normal.z < 0.64f && normal.WithZ( 0 ).Length > 0.01f ) normal = normal.WithZ( 0 ).Normal;
			// What he pushes only holds him back to its own speed
			if ( hit.GameObject.IsValid() && hit.GameObject.GetComponent<PushedProp>() is { } prop )
			{
				velocity -= normal * MathF.Min( 0, velocity.Dot( normal ) - prop.SpeedAway( normal ) );
				velocity = Along( velocity, planes );
				continue;
			}
			planes.Add( normal );
			velocity = Along( velocity, planes );
		}
		return velocity;
	}

	static Vector3 Along( Vector3 velocity, List<Vector3> planes )
	{
		if ( Fits( velocity, planes ) ) return velocity;
		foreach ( var plane in planes )
		{
			if ( velocity.Dot( plane ) >= 0 ) continue;
			var clipped = velocity - plane * velocity.Dot( plane );
			if ( Fits( clipped, planes ) ) return clipped;
		}
		if ( planes.Count != 2 ) return Vector3.Zero;
		var crease = Vector3.Cross( planes[0], planes[1] ).Normal;
		return crease * crease.Dot( velocity );
	}

	static bool Fits( Vector3 velocity, List<Vector3> planes )
	{
		foreach ( var plane in planes )
			if ( velocity.Dot( plane ) < -0.001f ) return false;
		return true;
	}

	Vector3 Unstick( Vector3 place )
	{
		for ( float up = 0.02f; up < 0.6f; up += 0.04f )
			if ( Free( place + Vector3.Up * up * M ) ) return place + Vector3.Up * up * M;
		for ( int n = 0; n < 16; n++ )
		{
			var aside = place + Rotation.FromYaw( n * 45 ).Forward * (n < 8 ? 0.2f : 0.5f) * M + Vector3.Up * 0.1f * M;
			if ( Free( aside ) ) return aside;
		}
		return place;
	}

	bool Free( Vector3 place ) => !Body( place, place + Vector3.Up * 0.01f ).StartedSolid;

	Vector3 KeepOffGround( Vector3 place )
	{
		var ground = Body( place, place + Vector3.Down * (Keep + 0.05f) * M );
		if ( !ground.Hit || ground.StartedSolid ) return place;
		float off = Keep * M - ground.Distance;
		if ( MathF.Abs( off ) < 0.01f ) return place;
		return off < 0 ? place + Vector3.Up * off : Body( place, place + Vector3.Up * off ).EndPosition;
	}

	/// <summary>When he is falling and when he is down again.</summary>
	void Fall( float delta )
	{
		_stateFor += delta;
		if ( !Supported )
		{
			_air += delta;
			_speedDown = MathF.Max( _speedDown, -Velocity.z );
			if ( Velocity.z < 0 ) _fallingFor += delta;
			if ( FallLimpAfter > 0 && _fallingFor >= FallLimpAfter )
			{
				FallLimp();
				return;
			}
			bool wait = State == States.Standard && _air < 0.2f && !_noGroundAhead;
			if ( State == States.Fall || wait || (State == States.Jump && _stateFor < 0.6f) ) return;
			if ( Scene.Trace.Ray( WorldPosition + Vector3.Up * 0.5f * M, WorldPosition + Vector3.Down * 0.6f * M ).Run().Hit ) return;
			State = States.Fall;
			_stateFor = 0;
			return;
		}
		if ( State == States.Fall || (State == States.Jump && _stateFor > 0.1f) )
		{
			Impact = _speedDown;
			Landed( Impact );
			State = States.Standard;
			_stateFor = 0;
			// He lands low and stands up if there is room
			Crouching = true;
			_standAgain = 0;
			StandUp();
		}
		_air = _speedDown = _fallingFor = 0;
	}

	/// <summary>
	/// Ours: after coming down this many seconds off the ground he goes limp, as he does knocked down, and gets up once he has come down and lies
	/// still; 0 keeps him in his fall animation. Guerrilla doesn't: its fall goes from normal to worried past Player_safe_fall_speed and to panic
	/// past Player_fatal_fall_speed (human_move_fall, Re-Mars-tered 0xAC0F50: HMSM_FALL_NORMAL, _WORRY, _PANIC), all of it animations, and only
	/// the landing hurts. Only a human thrown off a vehicle falls free (HMSM_FALL_FREE, set by process_shared_transition 0xBBF176), with a
	/// ragdoll kept ready that goes limp when it strikes something (human_ragdoll_on_impact 0xA0BC50, HUMAN_RAGDOLL_STATE_ACTIVE_ON_IMPACT,
	/// at least 1 s more whenever less than 0.133 s is left, 0xAC124B). 1.5 s from still is 11 m and 14.7 m/s: past the safe speed of 12.
	/// </summary>
	[ConVar( "rfg_fall_ragdoll", ConVarFlags.Saved )]
	public static float FallLimpAfter { get; set; } = 1.5f;

	/// <summary>How long he has come down in this fall, in seconds; whether he went limp in it and hasn't come down yet, and since when.</summary>
	float _fallingFor, _limpFor;
	bool _fallingLimp;

	/// <summary>Goes limp falling, as fast as he fell.</summary>
	void FallLimp()
	{
		_fallingFor = 0;
		var ragdoll = BodyRagdoll.Start( _body, false, 0 );
		if ( ragdoll is null ) return;
		if ( _weapons.IsValid() ) _weapons.PutAway( this, true );
		ragdoll.Rise = null;
		// Its parts start from his bones as they were animated: he isn't a body, and his own speed is added
		ragdoll.Throw( Velocity - ragdoll.HipsVelocity, Vector3.Zero );
		// It falls on as he did, by his Gravity rather than the scene's should they differ (WorldStreamer.Gravity), until it comes down
		ragdoll.PullTimes( Gravity * M / MathF.Max( 1, -Scene.PhysicsWorld.Gravity.z ) );
		_fallingLimp = true;
		_limpFor = 0;
	}

	/// <summary>
	/// Limp from a fall, he has come down once his hips lost half the speed they fell at: that hurts as a landing does (Landed), and he gets up as
	/// from a knock-down. Below the world he is put back where he started.
	/// </summary>
	void ComeDownLimp( float delta )
	{
		if ( GetComponent<BodyRagdoll>() is not { Limp: true } ragdoll )
		{
			_fallingLimp = false;
			return;
		}
		if ( WorldPosition.z < -300 * M )
		{
			PutAt( Home );
			return;
		}
		_limpFor += delta;
		float down = -ragdoll.HipsVelocity.z;
		_speedDown = MathF.Max( _speedDown, down );
		if ( _limpFor < 0.2f || down > _speedDown * 0.5f ) return;
		_fallingLimp = false;
		ragdoll.PullTimes( 1 );
		Impact = _speedDown;
		_air = _speedDown = 0;
		Landed( Impact );
		if ( Thing.Dead ) return;
		// Down as long as knocked down (KnockDown)
		ragdoll.Restart();
		ragdoll.DownUntil = Time.Now + 1.5f;
		ragdoll.Rise = GetUp;
	}

	string _persona;
	float _painAgain;

	/// <summary>
	/// Falling faster than Player_safe_fall_speed hurts him, in a straight line up to all his hit points at Player_fatal_fall_speed, times the
	/// difficulty's (human_move_fall_do_landing_damage, Re-Mars-tered 0xAD4D90).
	/// </summary>
	void Landed( float speed )
	{
		if ( PeopleTables.Now is not { } tables || speed <= tables.PlayerSafeFall ) return;
		float share = ((speed - tables.PlayerSafeFall) / MathF.Max( 0.01f, tables.PlayerFatalFall - tables.PlayerSafeFall )).Clamp( 0, 1 );
		Thing.Take( new Hurt( share * Thing.MostHealth * tables.Hard( PeopleTables.Falling ), DamagedBy.None, null, WorldPosition, Vector3.Down ) );
	}

	/// <summary>Knocks him down: he goes limp 1.5 s (human_ragdoll_set_knockdown_timer) and gets up. Null if he can't.</summary>
	public BodyRagdoll KnockDown( Hurt hurt )
	{
		if ( Flying || Thing.Dead ) return null;
		var ragdoll = BodyRagdoll.Start( _body, false, 1.5f );
		if ( ragdoll is null ) return null;
		if ( _weapons.IsValid() ) _weapons.PutAway( this, true );
		// Limp in a fall he gets up once he has come down
		ragdoll.Rise = _fallingLimp ? null : GetUp;
		if ( hurt is { Push: > 0 } ) ragdoll.Push( hurt.Place, hurt.Way * hurt.Push );
		return ragdoll;
	}

	void GetUp( Vector3 at, float heading, bool onBack )
	{
		WorldPosition = at;
		WorldRotation = Rotation.FromYaw( heading );
		Velocity = _moving = Vector3.Zero;
		State = States.Standard;
		_air = _speedDown = _fallingFor = 0;
		// Not a landing: he gets up instead
		_wasJumping = _wasFalling = false;
		_jumpIn = -1;
		if ( _weapons.IsValid() ) _weapons.PutAway( this, false );
		Mixer?.Act( onBack ? "back getup" : "fwd getup" );
	}

	void Die( Hurt hurt )
	{
		Cry( "voc_death_pc" );
		if ( _weapons.IsValid() ) _weapons.PutAway( this, true );
		var ragdoll = BodyRagdoll.Start( _body, true, 0 );
		if ( ragdoll is not null && hurt.Push > 0 ) ragdoll.Push( hurt.Place, hurt.Way * hurt.Push );
		_backAt = Time.Now + DeadFor;
		_ = Safehouses.Read();
	}

	/// <summary>
	/// Whether the death menu is open (player_death_options, RM 0x904370 makes it: MENU_YOU_DIED over MENU_CONTINUE, MENU_LOAD_GAME and MENU_QUIT_GAME;
	/// entering it pauses the game, player_death_options_enter RM 0x90FD3E). Continue (player_death_options_continue_cb RM 0x892FF0) brings him back.
	/// Ours: it opens when he has lain dead DeadFor; loading and quitting aren't there yet, so only Continue may be chosen.
	/// </summary>
	public bool Choosing { get; private set; }
	bool _continued;
	float _timeScaleWas = 1;

	/// <summary>Real seconds since the death menu opened, and since Continue was chosen (null till then): its document's animations go by them (<see cref="IngameOptions"/>).</summary>
	public float DeathMenuSince => RealTime.Now - _menuOpenedAt;
	public float? DeathMenuChosen => _menuChosenAt < 0 ? null : RealTime.Now - _menuChosenAt;
	float _menuOpenedAt, _menuChosenAt = -1;

	void OpenDeathMenu()
	{
		Choosing = true;
		_backAt = -1;
		_menuOpenedAt = RealTime.Now;
		_menuChosenAt = -1;
		_timeScaleWas = Scene.TimeScale;
		Scene.TimeScale = 1e-6f;
	}

	/// <summary>
	/// Continue: Enter, the use key, jump or a click, once the items have come in (the script's ig_io_fade_in_end); the menu acts on it when the items
	/// have slid out (ig_io_tween_on_select_end).
	/// </summary>
	void Choose()
	{
		if ( _menuChosenAt < 0 )
		{
			if ( DeathMenuSince < IngameOptions.FadedIn ) return;
			if ( Input.Keyboard.Pressed( "enter" ) || Input.Pressed( "use" ) || Input.Pressed( "jump" ) || Input.Pressed( "attack1" ) ) _menuChosenAt = RealTime.Now;
			return;
		}
		if ( DeathMenuChosen < IngameOptions.SlideOut ) return;
		_menuChosenAt = -1;
		Choosing = false;
		Scene.TimeScale = _timeScaleWas;
		_continued = true;
		_backAt = Time.Now;
	}

	/// <summary>Back at the nearest safehouse, whole; where he started if there is none.</summary>
	void ComeBack()
	{
		// The safehouses are read from every zone the first time he dies
		if ( !Safehouses.Read().IsCompleted )
		{
			_backAt = Time.Now + 0.5f;
			return;
		}
		_backAt = -1;
		_continued = false;
		if ( GetComponent<BodyRagdoll>() is { } ragdoll )
		{
			ragdoll.Stop();
			ragdoll.Destroy();
		}
		Thing.Heal();
		if ( _weapons.IsValid() ) _weapons.PutAway( this, false );
		var spot = Safehouses.SpotFor( WorldPosition );
		PutAt( spot?.Position ?? Home, spot?.Rotation.Yaw() );
		if ( spot is { } at && _camera.IsValid() ) _camera.Heading = at.Rotation.Yaw();
	}

	/// <summary>His voice, pain at most every 2 s (human_play_pain_sound).</summary>
	void Cry( string line )
	{
		if ( line.StartsWith( "voc_pain" ) )
		{
			if ( Time.Now < _painAgain ) return;
			_painAgain = Time.Now + 2;
		}
		_ = GuerrillaSounds.Say( _persona, line, WorldPosition + Vector3.Up * 1.6f * M, GameObject );
	}

	void Turn( float delta )
	{
		if ( Cover.Diving ) return;
		if ( !Waiting && (_weapons?.Turn( delta ) ?? false) ) return;
		float? yaw = null;
		if ( InCover ) yaw = Cover.Facing();
		else if ( Aiming ) yaw = _camera.Heading;
		else if ( !Waiting && _moving.WithZ( 0 ).Length > 0.3f && _stick != Vector2.Zero && State == States.Standard ) yaw = _moving.EulerAngles.yaw;
		if ( yaw is not { } to ) return;
		float now = WorldRotation.Yaw(), by = MathX.DeltaDegrees( now, to );
		WorldRotation = Rotation.FromYaw( now + by.Clamp( -TurnSpeed * delta, TurnSpeed * delta ) );
	}

	/// <summary>The kind of weapon whose animations he has: Guerrilla has hardly any without one.</summary>
	const string Holding = "ak";

	/// <summary>What he may play soon, to have it loaded.</summary>
	static readonly string[] s_states = { "stand", "run", "crouch", "crouch walk", "stand jump start", "run jump start", "calm fall state", "calm fall run state" };
	static readonly string[] s_landings = { "land normal", "land normal stop", "land run", "land run stop", "land hard", "land light" };
	/// <summary>What he does getting up after he was knocked down: loaded before, as an action not loaded when it is asked for isn't done.</summary>
	static readonly string[] s_getUps = { "back getup", "fwd getup" };

	/// <summary>Fades between what he does, by Guerrilla's rules.</summary>
	void Animate( float delta )
	{
		if ( _mixed?.Mixer is not { } mixer ) return;
		if ( !_loaded ) _loaded = mixer.Load( s_states, s_landings ) & mixer.Load( Array.Empty<string>(), s_getUps );
		if ( InCover ) PlayerCover.Preload( mixer );
		float speed = Velocity.WithZ( 0 ).Length;

		bool jumping = _jumpIn >= 0 || State == States.Jump, falling = State == States.Fall;
		if ( jumping && !_wasJumping ) _runningJump = _stick.LengthSquared > 0.5f && speed > 1;
		if ( falling && !_wasJumping && !_wasFalling ) _runningJump = speed > 1;
		if ( _wasFalling && !falling || _wasJumping && !jumping && !falling ) Land( mixer );
		_wasJumping = jumping;
		_wasFalling = falling;
		_landed += delta;

		// How fast the run goes: 0 to 1 standing to running, then up to 1.5 sprinting
		float input = speed <= RunSpeed ? speed / RunSpeed : 1 + 0.5f * ((speed - RunSpeed) / (SprintSpeed - RunSpeed)).Clamp( 0, 1 );
		if ( _sprintFor <= 0 ) input = MathF.Min( input, 1 );
		mixer.Input = input;
		mixer.Speed = jumping || falling ? -1 : speed * M;

		var (state, fade) = ("stand", 0.4f);
		if ( jumping ) (state, fade) = (_runningJump ? "run jump start" : "stand jump start", 0.035f);
		else if ( falling ) state = _runningJump ? "calm fall run state" : "calm fall state";
		else if ( InCover && Cover.State( mixer, out var covered, out float coverFade ) )
		{
			(state, fade) = (covered, coverFade);
			input = mixer.Input = Cover.Blend;
		}
		else if ( _weapons is not null && _weapons.State( mixer, out var held, out float into ) ) (state, fade) = (held, into);
		else if ( Crouching ) (state, fade) = (_moving.LengthSquared > 0.04f ? "crouch walk" : "crouch", mixer.State == "stand" ? 0.2f : 0.3f);
		// The run's slowest is standing: it goes there before he stands
		else if ( _moving.LengthSquared > 0.04f || mixer.State == "run" && mixer.InputNow > 0 ) state = "run";
		else if ( mixer.State == "crouch" ) fade = 0.2f;
		if ( _landed < 0.15f ) fade = MathF.Min( fade, 0.15f );
		mixer.Play( state, fade, mixer.State == "stand" ? 0 : input, jumping );
		if ( _landed == 0 ) mixer.SetPhase( 0.5f );
		mixer.Update( delta );
		_weapons?.Look();
	}

	/// <summary>What he does as he comes down, by how fast that was and whether he goes on.</summary>
	void Land( AnimationMixer mixer )
	{
		_landed = 0;
		bool going = _stick.LengthSquared > 0.5f, running = Velocity.WithZ( 0 ).Length > 1;
		bool ahead = _stick == Vector2.Zero || (Rotation.FromYaw( _camera.Heading ) * new Vector3( _stick.x, _stick.y, 0 ).Normal).Dot( WorldRotation.Forward ) > 0.8f;
		if ( Impact > 12 ) mixer.Act( "land hard" );
		else if ( Impact < 2 ) mixer.Act( "land light" );
		else if ( ahead && running ) mixer.Act( going ? "land run" : "land run stop" );
		else mixer.Act( going ? "land normal" : "land normal stop" );
	}
}
