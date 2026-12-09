using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// How a wheeled vehicle drives, as Guerrilla's automobiles do: its engine, gears, steering, brakes, springs, the air, its wheels' hold on the ground and
/// how it is steered in the air. In Guerrilla's metres and axes (x to the right, y up, z forward), as it steps 60 times a second.
/// </summary>
public sealed class VehicleDynamics
{
	public const float Gravity = 9.8f;
	const float MphToMs = 0.44704f, MsToMph = 0.00062138814f * 3600, Degrees = MathF.PI / 180;
	/// <summary>No vehicle goes faster: 90 miles an hour.</summary>
	const float MostSpeed = 40.2336f;

	/// <summary>What a wheel stands on.</summary>
	/// <param name="Share">How far along the ray it is.</param>
	/// <param name="Friction">The ground's own.</param>
	public readonly record struct Ground( float Share, Vec3 Place, Vec3 Normal, float Friction );

	/// <summary>
	/// What a ray from a place along a direction first meets that faces back against it, the ray's normal less than -0.5 along it: what faces
	/// otherwise is passed over (the closest-hit collector, RM 0xB74AB0); null if nothing.
	/// </summary>
	public delegate Ground? Cast( Vec3 from, Vec3 along, float length, float radius, int wheel );

	public sealed class Wheel
	{
		public VehicleShape.Part Part { get; init; }
		public int Axle { get; init; }
		public float Radius { get; init; }
		public float Width { get; init; }
		/// <summary>Where its spring is fixed.</summary>
		public Vec3 Hardpoint { get; init; }
		public float Rest { get; init; }
		public float Length { get; init; }
		public float TorqueShare { get; init; }

		public Ground? Ground { get; internal set; }
		public float SpringLength { get; internal set; }
		public float Force { get; internal set; }
		/// <summary>To the right, in radians.</summary>
		public float Steering { get; internal set; }
		public float Spin { get; internal set; }
		public float SpinAngle { get; internal set; }
		public bool Fixed { get; internal set; }
		public float ForwardSlip { get; internal set; }
		public float SideSlip { get; internal set; }

		internal Vec3 Contact, Normal, SpinAxis;
		internal float Brake;
	}

	sealed class Axle
	{
		public bool Steers, Handbrakes;
		public float Torque, Strength, DampIn, DampOut, In, Out, Power, Friction, Brake, WheelMass;
		public int Wheels;
	}

	readonly VehicleData.Row _v, _tweaks;
	readonly Axle[] _axles = new Axle[2];
	readonly VehicleFriction _friction;
	readonly VehicleFriction.Axle[] _contacts = new VehicleFriction.Axle[2];
	readonly float[] _gears, _upshift, _downshift;
	readonly float _yawInverse;

	public List<Wheel> Wheels { get; } = new();
	public float Mass { get; }
	public Vec3 CentreOfMass { get; }
	/// <summary>About its right, up and forward.</summary>
	public Vec3 Inertia { get; }
	public bool IsTank { get; }
	public bool HasHandbrake => _axles.Any( x => x.Handbrakes );
	public float MaxSpeed { get; }
	public float MaxReverseSpeed { get; }

	// Where it is and how it moves, set before a step and read after
	public Vec3 Position { get; set; }
	public Vec3 Right { get; set; } = Vec3.UnitX;
	public Vec3 Up { get; set; } = Vec3.UnitY;
	public Vec3 Forward { get; set; } = Vec3.UnitZ;
	public Vec3 Velocity { get; set; }
	/// <summary>In the world's axes.</summary>
	public Vec3 Spin { get; set; }

	// What the driver does
	public float Accelerator { get; private set; }
	public float Brake { get; private set; }
	public float Steer { get; private set; }
	public bool Handbrake { get; private set; } = true;
	public bool EngineRuns { get; set; }

	public float Rpm { get; private set; }
	public int Gear { get; private set; }
	public bool Reversing { get; private set; }
	/// <summary>Whether a gear is being changed up, and how often that was.</summary>
	public int Shifts { get; private set; }
	/// <summary>How much of the steering there is, to the right.</summary>
	public float Steering { get; private set; }
	public float ForwardSpeed => Vec3.Dot( Velocity, Forward );
	public float Mph => Velocity.Length() * MsToMph;
	public bool OnGround => Wheels.Any( x => x.Ground is not null );
	/// <summary>How much less its body holds: of Guerrilla's 0.03.</summary>
	public float BodyFriction { get; private set; } = 1;
	/// <summary>How long no wheel has touched anything.</summary>
	public float Airborne { get; private set; }

	bool _tryingToReverse, _delayed, _parked;
	float _transmissionRpm, _clutch, _groundWait, _torque, _turnSpeed, _fixedWait, _forwardToReverse = -1, _reverseToForward = -1, _assist, _powerslide, _slideFriction = 1, _slideTorque = 1, _landing = -1;
	bool _handbrakeBefore, _abandoned;
	float _forwardBefore;
	int _desiredGear;
	Vec3 _lastVelocity, _lastSpin;
	bool _moved;

	public VehicleDynamics( VehicleData data, VehicleShape shape )
	{
		_v = data.Values;
		_tweaks = data.Of.Tweaks;
		IsTank = data.IsTank;
		Mass = data.Mass;
		CentreOfMass = shape.CentreOfMass + new Vec3( 0, _v.Number( "center_of_mass_y" ), _v.Number( "center_of_mass_z" ) );
		Inertia = shape.Inertia * Mass;
		MaxSpeed = _v.Number( "enforcedmaxspeed", 50 );
		float reverse = _v.Number( "enforcedmaxrspeed", -1 );
		MaxReverseSpeed = reverse < 0 ? MaxSpeed : reverse;
		_gears = _v.Numbers( "transmission/gear_ratios/element" ).ToArray();
		_upshift = _v.Numbers( "transmission/upshift_rpms/element" ).ToArray();
		_downshift = _v.Numbers( "transmission/downshift_rpms/element" ).ToArray();

		for ( int a = 0; a < 2; a++ )
		{
			float F( string path, float without = 0 ) => _v.Number( $"axles/{a}/{path}", without );
			_axles[a] = new Axle
			{
				Steers = _v.Yes( $"axles/{a}/wheel_does_steer" ),
				Handbrakes = _v.Yes( $"axles/{a}/wheel_does_handbrake" ),
				Torque = F( "wheel_engine_torque" ),
				Strength = F( "wheel_spring_strength", 20 ),
				DampIn = F( "wheel_damp_comp" ),
				DampOut = F( "wheel_damp_exp" ),
				In = F( "spring_compression_distance" ),
				Out = F( "spring_extension_distance" ),
				Power = F( "wheel_spring_power", 1 ),
				Friction = F( "wheel_friction", 1 ),
				Brake = F( "wheel_braking_torque" ),
				WheelMass = F( "wheel_mass", 40 ),
			};
		}

		var parts = shape.Parts.Where( x => AxleOf( x ) >= 0 ).ToList();
		foreach ( var part in parts ) _axles[AxleOf( part )].Wheels++;
		float bigger = _v.Number( "enlarged_wheel_radius" );
		foreach ( var part in parts )
		{
			int a = AxleOf( part );
			var axle = _axles[a];
			var size = parts.Find( x => AxleOf( x ) == a ).Size.Size / VehicleShape.M;
			float rest = Gravity / parts.Count / axle.Strength + axle.In;
			Wheels.Add( new Wheel
			{
				Part = part,
				Axle = a,
				Radius = size.z / 2 + bigger,
				Width = size.y,
				Hardpoint = part.Position + new Vec3( 0, axle.In, 0 ),
				Rest = rest,
				Length = MathF.Min( rest, axle.Out + axle.In ),
				SpringLength = axle.In,
				// The axle's torque factor over its wheels (RM 0xB9B8A0); every vehicle's factors add up to 1
				TorqueShare = axle.Torque / axle.Wheels,
			} );
		}

		// It turns more easily while its wheels hold the ground than its mass has it
		var unit = new Vec3( _v.Number( "pitch_unit_inertia", 1 ), _v.Number( "yaw_unit_inertia", 1 ), _v.Number( "roll_unit_inertia", 1 ) ) * shape.Inertia;
		var inverse = new Vec3( _v.Number( "pitch_torque_factor", 0.5f ), _v.Number( "yaw_torque_factor", 0.35f ), _v.Number( "roll_torque_factor", 0.25f ) ) / unit / Mass;
		_yawInverse = inverse.Y;
		if ( _axles.All( x => x.Wheels > 0 ) )
		{
			var positions = new Vec3[2];
			var along = new float[2];
			var radii = new float[2];
			var wheels = new float[2];
			foreach ( var wheel in Wheels )
			{
				var at = wheel.Hardpoint - Vec3.UnitY * wheel.Length;
				(positions[wheel.Axle], along[wheel.Axle], radii[wheel.Axle]) = (at - CentreOfMass, at.Z, wheel.Radius);
				wheels[wheel.Axle] += _axles[wheel.Axle].WheelMass * wheel.Radius;
			}
			_friction = new VehicleFriction( Mass, inverse, positions, along, radii, wheels, _v.Number( "static_load_friction" ) );
		}
		Rpm = _v.Number( "engine/min_rpm" );
	}

	static int AxleOf( VehicleShape.Part part ) => part.Type switch { "FrontWheel" => 0, "RearWheel" => 1, _ => -1 };

	/// <summary>Whether it has wheels to drive on.</summary>
	public bool CanDrive => _friction is not null && _gears.Length > 0;

	Vec3 Turned( Vec3 v ) => Right * v.X + Up * v.Y + Forward * v.Z;
	Vec3 Local( Vec3 v ) => new( Vec3.Dot( v, Right ), Vec3.Dot( v, Up ), Vec3.Dot( v, Forward ) );
	public Vec3 Point( Vec3 local ) => Position + Turned( local );
	Vec3 Centre => Point( CentreOfMass );
	Vec3 VelocityAt( Vec3 point ) => Velocity + Vec3.Cross( Spin, point - Centre );

	/// <summary>A push at its centre of mass and a turn about it, in kilogram metres a second and kilogram metres² a second.</summary>
	public void Blast( Vec3 impulse, Vec3 turn )
	{
		Velocity += impulse / Mass;
		Spin += Turned( Local( turn ) / Inertia );
	}

	void Push( Vec3 impulse, Vec3 at )
	{
		Velocity += impulse / Mass;
		Spin += Turned( Local( Vec3.Cross( at - Centre, impulse ) ) / Inertia );
	}

	/// <summary>What the player's controls do.</summary>
	/// <param name="drive">Forwards and, if negative, backwards.</param>
	/// <param name="both">Whether the brake is pressed as well.</param>
	/// <param name="sideways">To the right.</param>
	/// <param name="nose">Pushed forwards, in the air.</param>
	public void Control( float drive, bool both, float sideways, float nose, bool handbrake, float time )
	{
		Steer = Math.Clamp( sideways * MathF.Abs( sideways ), -1, 1 );
		// Less of it going backwards fast
		Steer *= Fade( -ForwardSpeed, 10, 30, 1, 0.5f );
		SteerInAir( sideways, nose, time );
		Handbrake = !IsTank && handbrake;
		_abandoned = false;
		// One whose wheels have no handbrake gets the full brake for it, and no accelerator (control_gameplay_process, RM 0x701EFE-0x701F22)
		if ( Handbrake && !HasHandbrake )
		{
			Accelerator = 0;
			Brake = 1;
			return;
		}
		if ( both && !IsTank )
		{
			SetAccelerator( 0 );
			Brake = MathF.Max( Brake, MathF.Abs( drive ) );
			return;
		}
		if ( Handbrake && Velocity.LengthSquared() < _tweaks.Number( "control_handbrake_min_speed_sq", 25 ) ) drive = 0;
		SetAccelerator( drive * MathF.Abs( drive ) );
	}

	/// <summary>
	/// What nobody driving does, as automobile_set_controls_when_abandoned (RM 0xB88F60) after the player: no steering and no accelerator; while the
	/// engine runs and it moves (|forward speed| over 0.01 m/s now and the step before) it rolls on, handbrake off and no brake; then the handbrake,
	/// the full brake and parking. Decided as it steps (<see cref="Abandoned"/>). Ours: the engine stops then (Guerrilla calls a vtable function there,
	/// +0x90, not read); and every driver here is the player (after anyone else Guerrilla brakes and parks at once).
	/// </summary>
	public void LeaveControls()
	{
		Steer = 0;
		Accelerator = 0;
		_abandoned = true;
	}

	void Abandoned()
	{
		float forward = ForwardSpeed;
		if ( _abandoned )
		{
			if ( EngineRuns && MathF.Abs( forward ) > 0.01f && MathF.Abs( _forwardBefore ) > 0.01f ) (Handbrake, Brake, _parked) = (false, 0, false);
			else
			{
				(Handbrake, Brake, _parked) = (true, 1, true);
				EngineRuns = false;
			}
		}
		_forwardBefore = forward;
	}

	/// <summary>Forwards, or backwards: either brakes first while it still goes the other way.</summary>
	void SetAccelerator( float input )
	{
		if ( _desiredGear != Gear ) input = MathF.Min( input, 0.5f );
		input = Math.Clamp( input, -1, 1 );
		float speed = ForwardSpeed, own = _v.Number( "autobrake_speed", 2 );
		_parked = false;
		if ( input == 0 && IsTank )
		{
			Brake = 0.7f;
			Accelerator = 0;
			Handbrake = true;
			// Forward speed, signed (RM 0xB89FFE): one rolling backwards is parked too
			_parked = speed < 0.1f;
			return;
		}
		if ( speed > own )
		{
			(Brake, Accelerator) = (MathF.Max( 0, -input ), MathF.Max( 0, input ));
			_forwardToReverse = _v.Number( "transmission/forward_to_reverse_delay" ) / 1000;
			_reverseToForward = -1;
			return;
		}
		if ( speed < -own )
		{
			(Brake, Accelerator) = (MathF.Max( 0, input ), MathF.Max( 0, -input ));
			_reverseToForward = _v.Number( "transmission/reverse_to_forward_delay" ) / 1000;
			_forwardToReverse = -1;
			return;
		}
		if ( MathF.Abs( input ) < 0.01f )
		{
			Accelerator = 0;
			Brake = (own - MathF.Abs( speed * 0.95f )) / own * 0.7f;
			_parked = true;
			_tryingToReverse = false;
			_forwardToReverse = _reverseToForward = -1;
			return;
		}
		if ( input > 0 ? _reverseToForward <= 0 : _forwardToReverse <= 0 )
		{
			_tryingToReverse = input < 0;
			(Brake, Accelerator) = (0, MathF.Abs( input ));
			return;
		}
		// Waiting to change direction
		(Brake, Accelerator) = (MathF.Abs( input ), 0);
	}

	/// <summary>From one to the other as something goes from one to the other.</summary>
	static float Fade( float x, float from, float to, float first, float last ) => first + (last - first) * Math.Clamp( (x - from) / (to - from), 0, 1 );

	void SteerInAir( float sideways, float nose, float time )
	{
		if ( Airborne <= 0 || Velocity.LengthSquared() <= 45 ) return;
		float rolling = -Vec3.Dot( Spin, Forward ), pitching = Vec3.Dot( Spin, Right );
		float Axis( float input, float way, float now, string kind )
		{
			float most = _v.Number( $"steering/airsteer{kind}maxvel" ), far = _v.Number( $"steering/airsteer{kind}maxangle" ) * Degrees;
			if ( far <= 0 || MathF.Abs( input ) <= 0.2f ) return 0;
			float angle = -MathF.Asin( Math.Clamp( way, -1, 1 ) );
			if ( Up.Y < 0 ) angle = (angle < 0 ? -1 : 1) * MathF.PI - angle;
			float to = most * input;
			if ( input < 0 == angle < 0 ) to *= 1 - Math.Clamp( MathF.Abs( angle ) / far, 0, 1 );
			float step = time * 6.5f * most;
			return Math.Clamp( to, now - step, now + step );
		}
		float roll = Axis( sideways, Right.Y, rolling, "roll" ), pitch = Axis( nose, Forward.Y, pitching, "pitch" );
		if ( MathF.Abs( roll ) > 0.001f ) Spin -= Forward * (roll - rolling);
		if ( MathF.Abs( pitch ) > 0.001f ) Spin += Right * (pitch - pitching);
	}

	/// <summary>Moves it on by some time: its velocity and spin, not its place.</summary>
	public void Step( float time, Cast cast )
	{
		_forwardToReverse -= time;
		_reverseToForward -= time;
		// What it really moved with since
		_lastVelocity = _moved ? Velocity : Vec3.Zero;
		_lastSpin = _moved ? Spin : Vec3.Zero;
		_moved = true;
		Abandoned();
		if ( Velocity.Length() is var fast && fast > MostSpeed ) Velocity *= MostSpeed / fast;
		// Havok's own damping of it
		Velocity *= 1 - 0.01f * time;
		Spin *= 1 - 0.05f * time;

		AssistForce( time );
		FeelGround( cast );
		ProcessSteering( time );
		ProcessTransmission( time );
		ProcessEngine( time );
		ProcessBrakes( time );
		ProcessSprings( time );
		ProcessAir( time );
		ProcessFriction( time );
		AfterStep( time );
	}

	/// <summary>A push that gets heavy vehicles going.</summary>
	void AssistForce( float time )
	{
		float speed = MathF.Abs( ForwardSpeed );
		float target = Accelerator > 0.9f && speed < 1 ? 1 - speed : -0.35f;
		_assist += Math.Clamp( target - _assist, -2 * time, 2 * time );
		if ( _assist <= 0.05f ) return;
		var ahead = new Vec3( Forward.X, 0, Forward.Z );
		if ( ahead.LengthSquared() > 1e-6f ) Velocity += Vec3.Normalize( ahead ) * (_v.Number( "engine/force_assist" ) * (_tryingToReverse ? -1 : 1) * time * _assist);
	}

	void FeelGround( Cast cast )
	{
		var down = -Up;
		for ( int w = 0; w < Wheels.Count; w++ )
		{
			var wheel = Wheels[w];
			var from = Point( wheel.Hardpoint );
			// hk_custom_vehicle_raycast_wheel_collide::collideWheels (RM 0xB8A390) and castSingleWheel (0xBA7C80): a ray from the hardpoint as long as
			// the spring and the wheel's radius; the contact is on it, the spring that far less the radius (clamped as calculate_suspension_length,
			// 0xB75400, does); without ground at the ray's end, facing up
			float reach = wheel.Length + wheel.Radius;
			wheel.Ground = cast( from, down, reach, wheel.Radius, w );
			float along = wheel.Ground is { } ground ? ground.Share * reach : reach;
			wheel.Contact = from + down * along;
			wheel.Normal = wheel.Ground?.Normal ?? Up;
			wheel.SpringLength = Math.Clamp( along - wheel.Radius, 0, wheel.Length );
			// The axle's line, turned by the steering
			float angle = 2 * MathF.Atan( wheel.Steering / 2 );
			wheel.SpinAxis = Turned( new Vec3( -MathF.Cos( angle ), 0, MathF.Sin( angle ) ) );
		}
	}

	void ProcessSteering( float time )
	{
		float most = _v.Number( "steering/max_steering_angle" ) * Degrees, speed = MathF.Abs( ForwardSpeed );
		float target = Steer * most, full = _v.Number( "steering/max_speed_steering" ) * MphToMs;
		if ( full < speed ) target *= full / speed * (full / speed);

		float back = _v.Number( "steering/steering_wheel_max_return_speed" ) * Degrees, backDamp = _v.Number( "steering/steering_wheel_return_damp_angle" ) * Degrees;
		float turn = back, damp = backDamp;
		if ( MathF.Abs( target ) >= most / 2 )
		{
			float t = Math.Clamp( (MathF.Abs( target ) - most / 2) / MathF.Max( MathF.Abs( target - Steering ), 1e-6f ), 0, 1 );
			turn = _v.Number( "steering/steering_wheel_max_speed" ) * Degrees * t + back * (1 - t);
			damp = _v.Number( "steering/steering_wheel_damp_angle" ) * Degrees * t + backDamp * (1 - t);
		}
		if ( !IsTank ) turn *= Fade( -ForwardSpeed, 5, 15, 1, 0.3f );
		float slowing = (target - Steering) * _turnSpeed < 0 ? back * back / (backDamp * 2) : 0;
		float steering = Steering;
		Ramp( ref steering, ref _turnSpeed, target, turn, damp, time, slowing );
		Steering = steering;

		// The axle behind steers the other way, and less
		float from = _v.Number( "steering/countersteermaxspeed" ) * MphToMs, to = _v.Number( "steering/countersteerminspeed" ) * MphToMs;
		// fl_parameter (RM 0x56C080) gives 0 when the two speeds are the same; no vehicle has them so
		float less = Steering * (from == to ? 0 : Math.Clamp( (speed - from) / (to - from), 0, 1 ));
		bool forwards = ForwardSpeed >= 0;
		foreach ( var wheel in Wheels )
			wheel.Steering = !_axles[wheel.Axle].Steers ? 0 : wheel.Axle == 0 ? (forwards ? Steering : less) : -(forwards ? less : Steering);
	}

	/// <summary>Moves something to a goal, getting faster, keeping a speed and slowing down within a distance of it.</summary>
	static void Ramp( ref float at, ref float speed, float goal, float most, float damp, float time, float slowing )
	{
		const float Near = 1e-6f;
		if ( damp <= 0 || most <= 0 )
		{
			(at, speed) = (goal, 0);
			return;
		}
		float rate = most * most / (damp * 2);
		for ( int part = 0; time > Near && part < 8; part++ )
		{
			float left = goal - at, far = MathF.Abs( left ), way = left < 0 ? -1 : 1, change = way * rate, step;
			if ( far <= Near ) break;
			if ( speed * left < -Near )
			{
				if ( slowing > 0 ) change = way * slowing;
				step = -speed / change;
			}
			else if ( far <= damp + Near )
			{
				float ideal = MathF.Sqrt( MathF.Max( 0, speed * 0.5f * speed + change * left ) ) * way, difference = ideal - speed;
				if ( MathF.Abs( difference ) > Near )
				{
					if ( way != (difference < 0 ? -1 : 1) )
					{
						difference = -speed;
						change = -speed * speed / (left * 2);
					}
					step = difference / change;
				}
				else
				{
					speed = ideal;
					step = ideal == 0 ? time : left * 2 / ideal;
					change = -change;
				}
			}
			else
			{
				float cruise = way * most, difference = cruise - speed, until = left - way * damp;
				if ( MathF.Abs( difference ) <= Near )
				{
					change = 0;
					speed = cruise;
					step = MathF.Abs( until ) < MathF.Abs( cruise * time ) ? until / cruise : time;
				}
				else
				{
					if ( MathF.Abs( speed ) > most ) change = -change;
					if ( MathF.Abs( (cruise * cruise - speed * speed) / (change * 2) ) <= MathF.Abs( until ) ) step = difference / change;
					else
					{
						float root = speed * speed + 2 * change * until;
						if ( root < 0 ) return;
						root = MathF.Sqrt( root );
						float one = (-speed + root) / change, other = (-speed - root) / change;
						step = one < 0 == other < 0 ? MathF.Min( one, other ) : MathF.Max( one, other );
					}
				}
			}
			step = Math.Clamp( step, 0, time );
			at += change * 0.5f * step * step + speed * step;
			speed += step * change;
			time -= step;
		}
		if ( MathF.Abs( goal - at ) > Near ) return;
		(at, speed) = (goal, 0);
	}

	float Ratio => _v.Number( "transmission/diff_gear_ratio", 1 ) * (Reversing ? -_v.Number( "transmission/reverse_gear_ratio", 1 ) : _gears[Gear]);

	float _wheelTorque;

	void ProcessTransmission( float time )
	{
		Reversing = _tryingToReverse && Gear < 1;
		_wheelTorque = _delayed ? 0 : _torque * Ratio;
		_transmissionRpm = Ratio * Wheels.Sum( x => x.Spin * 60 / (2 * MathF.PI) * x.TorqueShare );

		float delay = _v.Number( "transmission/clutch_delay" );
		_clutch -= time;
		_groundWait = MathF.Max( 0, _groundWait - time );
		if ( _delayed )
		{
			if ( _clutch <= delay ) Gear = _desiredGear;
			if ( _clutch <= 0 ) _delayed = false;
		}
		if ( Reversing ) return;
		if ( Gear > 0 && Gear <= _downshift.Length && _transmissionRpm < _downshift[Gear - 1] )
		{
			Gear = _desiredGear = Gear - 1;
			_clutch = delay;
			_delayed = true;
		}
		if ( !OnGround ) _groundWait = 0.3f;
		if ( _groundWait > 0 || _delayed || Wheels.Any( x => x.Ground is not null && MathF.Abs( x.ForwardSlip ) >= _tweaks.Number( "automobile_max_forward_slip_no_shift", 3 ) ) ) return;
		if ( Gear + 1 < _gears.Length && Gear < _upshift.Length && _transmissionRpm > _upshift[Gear] )
		{
			_desiredGear = Gear + 1;
			_clutch = _v.Number( "transmission/clutch_delay_pre_shift" ) + delay;
			_delayed = true;
			Shifts++;
		}
	}

	void ProcessEngine( float time )
	{
		if ( !EngineRuns )
		{
			Rpm = _torque = 0;
			return;
		}
		float min = _v.Number( "engine/min_rpm" ), best = _v.Number( "engine/opt_rpm" ), max = _v.Number( "engine/max_rpm" ), range = _v.Number( "transmission/clutch_slip_rpm" ) - min;
		float mph = Mph, most = _tryingToReverse ? MaxReverseSpeed : MaxSpeed;

		float target = range * Accelerator + min;
		if ( Accelerator <= 0.2f ) target = mph / most * range + min;
		else if ( target <= _transmissionRpm && Gear == _desiredGear ) target = _transmissionRpm;
		float change = target - Rpm;
		Rpm += MathF.Min( 1, MathF.Abs( change ) / 750 ) * Math.Clamp( change / time, -3000, 6000 ) * time;

		float pedal = Accelerator, over = mph - (most - 2);
		if ( over > 0 ) pedal = Math.Clamp( pedal, 0, 1 - Math.Clamp( over / 6, 0, 1 ) );
		if ( over >= 6 || pedal == 0 )
		{
			// The engine brakes
			_torque = -(Math.Clamp( _transmissionRpm / min, -1, 1 ) * (Mass * 0.35f * Rpm / max));
			return;
		}
		float rpm = MathF.Max( Rpm, range * pedal + min ), full = _v.Number( "engine/torque" );
		float torque, resistance, bestResistance = _v.Number( "engine/opt_rpm_resistance" );
		float Curve( string end, float inverse, out float against )
		{
			float from = rpm - best;
			against = ((_v.Number( $"engine/{end}_rpm_resistance" ) - bestResistance) * inverse * from + bestResistance) * full;
			return ((_v.Number( $"engine/{end}_rpm_torque_factor" ) - 1) * inverse * inverse * from * from + 1) * full;
		}
		if ( rpm < best )
		{
			torque = Curve( "min", 1 / (min - best), out resistance );
			// Below the least revolutions the resistance is the share of them, not that share of it (calculate_torque, RM 0xB74273-0xB74288)
			if ( _transmissionRpm < min ) resistance = _transmissionRpm / min;
		}
		else if ( rpm < max ) torque = Curve( "max", 1 / (max - best), out resistance );
		else
		{
			Rpm = max;
			torque = 0;
			resistance = _v.Number( "engine/max_rpm_resistance" ) * full;
		}
		_torque = (torque * pedal - resistance) * (_tryingToReverse ? _v.Number( "engine/reverse_torque_multiplier", 1 ) : 1) * _slideTorque;
	}

	void ProcessBrakes( float time )
	{
		float least = _parked ? 0.1f : _v.Number( "braking/min_pedal_to_block", 1 ), wait = _parked ? 1 : _v.Number( "braking/min_time_to_block", 1000 );
		bool block = Brake > least;
		if ( !block ) _fixedWait = 0;
		else if ( _fixedWait < wait )
		{
			_fixedWait += time;
			block = false;
		}
		foreach ( var wheel in Wheels )
		{
			wheel.Fixed = block || Handbrake && _axles[wheel.Axle].Handbrakes;
			wheel.Brake = 0;
			if ( Brake == 0 || wheel.Ground is null ) continue;
			var ahead = Vec3.Cross( wheel.Normal, wheel.SpinAxis );
			if ( ahead.LengthSquared() < 1e-8f ) continue;
			float speed = Vec3.Dot( VelocityAt( Point( wheel.Hardpoint ) - Up * MathF.Max( wheel.SpringLength, 0 ) ), Vec3.Normalize( ahead ) );
			if ( MathF.Abs( speed ) < 0.001f ) speed = 0;
			float most = _axles[wheel.Axle].Brake * Brake;
			wheel.Brake = Math.Clamp( -(Mass / Wheels.Count) * speed / time * 0.5f * Brake * wheel.Radius, -most, most );
		}
	}

	void ProcessSprings( float time )
	{
		var down = -Up;
		Span<float> forces = stackalloc float[Wheels.Count];
		for ( int w = 0; w < Wheels.Count; w++ )
		{
			var wheel = Wheels[w];
			var axle = _axles[wheel.Axle];
			forces[w] = 0;
			if ( wheel.Ground is not { } ground ) continue;
			var from = Point( wheel.Hardpoint );
			float distance = Vec3.Dot( wheel.Contact - from, ground.Normal ), slope = Vec3.Dot( down, ground.Normal );
			float length = MathF.Abs( slope ) >= 1.1920929e-7f ? Math.Clamp( distance / slope - wheel.Radius, 0, wheel.Length ) : MathF.Abs( distance ) < wheel.Radius ? 0 : wheel.Length;
			float closing = -Vec3.Dot( VelocityAt( wheel.Contact ), down );
			float force = axle.Strength * MathF.Max( 0, wheel.Rest - length );
			if ( axle.Power != 1 ) force = MathF.Pow( force, axle.Power );
			forces[w] = MathF.Max( 0, (force - (closing >= 0 ? axle.DampOut : axle.DampIn) * closing) * Mass );
		}
		for ( int w = 0; w < Wheels.Count; w++ )
		{
			Wheels[w].Force = forces[w];
			if ( forces[w] > 0 ) Push( Wheels[w].Normal * (forces[w] * time), Point( Wheels[w].Hardpoint ) );
		}
	}

	void ProcessAir( float time )
	{
		float speed = ForwardSpeed, air = _v.Number( "aerodynamics/air_density" ) * 0.5f * _v.Number( "aerodynamics/frontal_area" );
		float drag = -air * _v.Number( "aerodynamics/drag_coefficient" ) * MathF.Abs( speed ) * speed, lift = air * _v.Number( "aerodynamics/lift_coefficient" ) * speed * speed;
		Velocity += (Forward * drag + Up * lift) * (time / Mass) - Vec3.UnitY * (Gravity * time);
		if ( Wheels.All( x => x.Ground is not null ) ) Velocity += Vec3.UnitY * (_v.Number( "aerodynamics/extra_gravity" ) * time);

		bool hit = Spin.Length() > _v.Number( "angular_damping/collision_spin_threshold", 1000 ) * Degrees;
		float damping = _v.Number( hit ? "angular_damping/collision_spin_damping" : "angular_damping/normal_spin_damping" );
		if ( IsTank && GuerrillaVehicle.TankTurning && damping > TankYawDamping )
		{
			// Ours (rfg_tank_turning): its turning about its up damped less, its pitch and roll as Guerrilla's
			var yaw = Up * Vec3.Dot( Spin, Up );
			Spin = (Spin - yaw) * MathF.Max( 0, 1 - damping * time ) + yaw * MathF.Max( 0, 1 - TankYawDamping * time );
			return;
		}
		Spin *= MathF.Max( 0, 1 - damping * time );
	}

	/// <summary>How hard a tank's turning is damped with rfg_tank_turning, ours: 1, a pivot of about 40 degrees a second on flat ground (Guerrilla's 5: 12).</summary>
	internal static float TankYawDamping = 1;

	void ProcessFriction( float time )
	{
		if ( _friction is null ) return;
		for ( int a = 0; a < 2; a++ ) _contacts[a] = default;
		float viscosity = _v.Number( "viscosity_friction" );
		foreach ( var wheel in Wheels )
		{
			ref var axle = ref _contacts[wheel.Axle];
			float share = 1f / _axles[wheel.Axle].Wheels;
			var ahead = Vec3.Cross( wheel.Normal, wheel.SpinAxis );
			if ( ahead.LengthSquared() < 1e-8f ) ahead = Vec3.Cross( wheel.SpinAxis, -Up );
			ahead = Vec3.Normalize( ahead );
			axle.Contact += wheel.Contact * share;
			axle.Forward += ahead;
			axle.Side += Vec3.Cross( ahead, wheel.Normal );
			// Steep ground holds less
			float ground = wheel.Ground is { } at ? at.Friction * (MathF.Max( 0, at.Normal.Y ) * 0.75f + 0.25f) * share : 0;
			float amount = _axles[wheel.Axle].Handbrakes ? _slideFriction : 1;
			axle.Friction += _axles[wheel.Axle].Friction * amount * ground;
			axle.Viscosity += viscosity * ground;
			axle.MostFriction += 5 * ground;
			axle.Down += wheel.Force;
			axle.Force += (_wheelTorque * wheel.TorqueShare + wheel.Brake) / wheel.Radius;
			axle.Fixed |= wheel.Fixed;
		}
		for ( int a = 0; a < 2; a++ )
		{
			ref var axle = ref _contacts[a];
			axle.Side = axle.Side.LengthSquared() > 1e-8f ? Vec3.Normalize( axle.Side ) : Right;
			axle.Forward = axle.Forward.LengthSquared() > 1e-8f ? Vec3.Normalize( axle.Forward ) : Forward;
		}

		var inverse = _friction.InverseInertia;
		inverse.Y = _yawInverse * (Handbrake ? _v.Number( "yaw_torque_scalar", 1 ) : 1);
		_friction.InverseInertia = inverse;
		var velocity = Velocity;
		var spin = Local( Spin );
		// A little more turning than the wheels give
		float most = _v.Number( "steering/max_steering_angle" ) * Degrees;
		if ( most > 0 ) spin.Y -= Steering * (_v.Number( "extra_steering_torque" ) * Mass / most) * time * inverse.Y;
		_friction.Solve( time, _contacts, Centre, ref velocity, ref spin, _lastVelocity, Local( _lastSpin ), Local );
		Velocity = velocity;
		Spin = Turned( spin );

		for ( int w = 0; w < Wheels.Count; w++ )
		{
			var wheel = Wheels[w];
			wheel.ForwardSlip = _friction.Axles[wheel.Axle].ForwardSlip;
			wheel.SideSlip = _friction.Axles[wheel.Axle].SideSlip;
			wheel.Spin = wheel.Fixed ? 0 : (ForwardSpeed + wheel.ForwardSlip) / wheel.Radius;
			wheel.SpinAngle = (wheel.SpinAngle + wheel.Spin * time) % (2 * MathF.PI);
		}
		foreach ( var wheel in Wheels )
			if ( wheel.TorqueShare < 0.0001f ) _friction.Axles[wheel.Axle].ForwardSlip = 0;
	}

	void AfterStep( float time )
	{
		// Having landed it holds less for a moment
		float Landing( string name, float without ) => _tweaks.Number( $"automobile_landing_friction_{name}", without );
		float scale = 1, ramp = Landing( "ramp_damp_time", 100 ) / 1000, hold = Landing( "full_damp_ratio", 0.5f );
		if ( OnGround )
		{
			if ( Airborne >= Landing( "min_airborne_time", 250 ) / 1000 ) _landing = Landing( "full_damp_time", 100 ) / 1000 + ramp;
			Airborne = 0;
		}
		else
		{
			Airborne += time;
			_landing = -1;
		}
		if ( _landing > 0 )
		{
			_landing -= time;
			scale = hold + (1 - hold) * Math.Clamp( 1 - _landing / ramp, 0, 1 );
		}
		if ( OnGround ) scale = MathF.Min( scale, Fade( Up.Y, 0.342f, 0.5f, 0.1f, 1 ) );
		// Only the body's own friction takes it (automobile_do_frame_postsim, RM 0xBA6E7B); the wheels hold by the ground's (0xB8A552)
		BodyFriction = scale;

		// The handbrake starts a slide, which lasts as long as it is driven
		float sideways = MathF.Abs( Vec3.Dot( Velocity, Right ) );
		if ( _powerslide > 0.01f )
		{
			if ( Accelerator <= 0 || sideways < 3.5f ) _powerslide -= time * 1.2f;
			if ( _powerslide <= 0.01f ) _powerslide = 0;
		}
		else if ( Handbrake && !_handbrakeBefore && Accelerator > 0 ) _powerslide = 1;
		_handbrakeBefore = Handbrake;
		_slideFriction = (_v.Number( "powerslide_friction", 1 ) - 1) * _powerslide + 1;
		_slideTorque = (_v.Number( "powerslide_power", 1 ) - 1) * _powerslide + 1;
	}
}
