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
	public void AskJump() => _askedJump = true;
	public void AskCrouch( bool on ) => _wantCrouch = on;

	GuerrillaCamera _camera;
	SkinnedModelRenderer _body;
	Vector3 _moving;
	Vector2 _stick;
	readonly HashSet<PushedProp> _pushed = new();
	float _sprintFor, _jumpIn = -1, _jumpAgain, _supportedFor, _stepDown, _slidFor, _air, _standAgain, _lastUp, _waited, _speedDown, _stateFor;
	bool _wantCrouch, _noGroundAhead, _flatAhead, _nearStep, _askedJump;

	protected override void OnStart()
	{
		Home = WorldPosition;
		_camera = GetOrAddComponent<GuerrillaCamera>();
		_ = Dress();
	}

	async Task Dress()
	{
		await Sandbox.Mounting.Directory.Mount( "rfg" );
		var model = await Model.LoadAsync( $"mount://rfg/characters/{Character}.vmdl" );
		if ( !this.IsValid() || model is null || model.IsError ) return;
		_body = AddComponent<SkinnedModelRenderer>();
		_body.Model = model;
		_body.UseAnimGraph = false;
	}

	/// <summary>Puts him at a place; he waits there until there is ground.</summary>
	public void PutAt( Vector3 place )
	{
		WorldPosition = place;
		Velocity = _moving = Vector3.Zero;
		State = States.Standard;
		Waiting = true;
		_waited = _sprintFor = 0;
		_jumpIn = -1;
	}

	protected override void OnUpdate()
	{
		if ( Input.Pressed( "reload" ) ) PutAt( Home );
		if ( Input.Pressed( "flashlight" ) ) Fly( !Flying );
		if ( Flying ) return;

		float delta = MathF.Min( Time.Delta, 0.05f );
		if ( Waiting ) WaitForGround( delta );
		else
		{
			Controls( delta );
			Move( delta );
			if ( WorldPosition.z < -300 * M ) PutAt( Home );
		}
		Turn( delta );
		Animate();
		_camera.Follow( this, delta );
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

		if ( Input.Pressed( "duck" ) ) _wantCrouch = !_wantCrouch;
		if ( State == States.Jump ) _wantCrouch = false;
		if ( _wantCrouch && !Crouching && Supported )
		{
			Crouching = true;
			_standAgain = 0;
		}
		else if ( !_wantCrouch && Crouching ) StandUp();

		Aiming = Input.Down( "attack2" );
		Sprinting = (Input.Down( "run" ) || HoldSprint) && State == States.Standard;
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
		if ( jump && _jumpAgain <= 0 && State == States.Standard && Supported && _jumpIn < 0 )
		{
			_jumpAgain = 1.1f;
			_jumpIn = 0.1f;
			_wantCrouch = false;
		}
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
		return State == States.Standard ? top : MathF.Min( 20, MathF.Max( top, Velocity.WithZ( 0 ).Length ) );
	}

	void Move( float delta )
	{
		// Where the keys want him to go, and as near to it as he can speed up in this time
		float speed = _sprintFor > 0 ? 1 : _stick.LengthSquared.Clamp( 0, 1 );
		var wanted = _stick == Vector2.Zero ? Vector3.Zero : Rotation.FromYaw( _camera.Heading ) * new Vector3( _stick.x, _stick.y, 0 ).Normal * speed * TopSpeed();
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
		var velocity = NextVelocity( desired, jump, delta );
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
		var trace = Scene.Trace.Capsule( new Capsule( Vector3.Up * (Radius + Lift) * M, Vector3.Up * (Height - Radius) * M, Radius * M ), from, to );
		var hit = trace.Run();
		// A loose prop he is in doesn't hold him: it is pushed out of his way
		return hit.StartedSolid ? trace.IgnoreDynamic().Run() : hit;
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
			State = States.Standard;
			_stateFor = 0;
			// He lands low and stands up if there is room
			Crouching = true;
			_standAgain = 0;
			StandUp();
		}
		_air = _speedDown = 0;
	}

	void Turn( float delta )
	{
		float? yaw = null;
		if ( Aiming ) yaw = _camera.Heading;
		else if ( !Waiting && _moving.WithZ( 0 ).Length > 0.3f && _stick != Vector2.Zero && State == States.Standard ) yaw = _moving.EulerAngles.yaw;
		if ( yaw is not { } to ) return;
		float now = WorldRotation.Yaw(), by = MathX.DeltaDegrees( now, to );
		WorldRotation = Rotation.FromYaw( now + by.Clamp( -TurnSpeed * delta, TurnSpeed * delta ) );
	}

	/// <summary>The nearest whole clip, for now: no blending between them.</summary>
	void Animate()
	{
		if ( !_body.IsValid() ) return;
		float speed = Velocity.WithZ( 0 ).Length, of = 0;
		string clip;
		if ( State == States.Jump ) clip = "jump";
		else if ( State == States.Fall ) clip = "fall";
		else if ( Crouching ) (clip, of) = speed > 0.2f ? ("crouch walk", 2.5f) : ("crouch", 0f);
		else if ( speed < 0.2f ) clip = "stand";
		else if ( speed < 2.6f ) (clip, of) = ("walk", 1.5f);
		else if ( speed < 6.2f ) (clip, of) = ("run", 5f);
		else (clip, of) = ("sprint", 8f);
		if ( _body.Sequence.Name != clip )
		{
			_body.Sequence.Name = clip;
			_body.Sequence.Looping = clip != "jump";
		}
		_body.PlaybackRate = of > 0 ? (speed / of).Clamp( 0.3f, 2f ) : 1;
	}
}
