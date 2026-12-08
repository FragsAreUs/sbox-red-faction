namespace RfgMountTest;

/// <summary>Guerrilla's camera behind a vehicle: swings round behind it as it drives, but not a tank's, and lets the player look round.</summary>
public sealed class VehicleCamera
{
	const float M = VehicleShape.M;
	const float Size = 0.15f, MinElevation = -0.26179498f, MaxElevation = 0.436325f, Hold = 0.25f, BackIn = 1.75f, TopSpeed = 40.2336f;

	readonly GuerrillaVehicle _vehicle;
	readonly float _distance, _basePitch, _steerAngle, _steerSpeed;
	readonly Vector3 _lookat, _onVehicle;

	float _heading, _elevation, _steered, _held = 10, _free = 1, _vehiclePitch, _roll;

	/// <summary>Nearer, or twice as far off.</summary>
	public static bool Far { get; set; }
	public Rotation Turned { get; private set; }

	/// <param name="turret">Whether it is for who fires its turret.</param>
	public VehicleCamera( GuerrillaVehicle vehicle, bool turret, float heading )
	{
		_vehicle = vehicle;
		_heading = heading;
		var v = vehicle.Data.Values;
		var path = "";
		for ( int k = 0; v.Any( $"cameras/{k}/" ); k++ )
			if ( v.Yes( $"cameras/{k}/turret_camera" ) == turret )
			{
				path = $"cameras/{k}/";
				break;
			}
		float distance = v.Number( path + "follow_distance", 10 ), height = v.Number( path + "follow_height", 0.75f );
		_basePitch = MathF.Atan2( height, distance );
		_distance = MathF.Sqrt( distance * distance + height * height );
		Vector3 Offset( string name ) => VehicleShape.FromGame( v.Vector( path + name ) );
		_lookat = Offset( "lookat_offset" );
		_onVehicle = Offset( "lookat_vehicle_offset" );
		_steerAngle = v.Number( path + "camera_steer_angle" );
		_steerSpeed = v.Number( path + "camera_steer_speed" );
		_elevation = _basePitch;
	}

	public void Follow( CameraComponent camera, float delta )
	{
		if ( !camera.IsValid() || _vehicle.Dynamics is not { } dynamics ) return;
		var velocity = _vehicle.Velocity / M;
		float speed = velocity.Length;
		Look( delta );
		// Ours: not behind a walker, which turns to where the camera looks (its camera is unread)
		if ( !_vehicle.Data.IsTank && _vehicle.Walker is null )
		{
			TrackHill( velocity );
			Swing( dynamics, speed, delta );
		}
		Elevate( speed, delta );

		var turned = Rotation.From( _elevation.RadianToDegree(), _heading, 0 );
		var level = Rotation.FromYaw( _heading );
		var offset = _lookat;
		if ( _elevation < 0 ) offset.z += M * (_elevation / MinElevation).Clamp( 0, 1 );
		var place = _vehicle.WorldPosition + _vehicle.WorldRotation * (VehicleShape.FromGame( dynamics.CentreOfMass ) + _onVehicle) + turned * offset.WithZ( 0 ) + Vector3.Up * offset.z;
		var back = -turned.Forward * _distance * (Far ? 2 : 1) * M;
		Nearer( place, back, delta );

		camera.FovAxis = CameraComponent.Axis.Vertical;
		camera.FieldOfView = Angle( speed );
		camera.ZNear = 3;
		camera.ZFar = 300000;
		camera.WorldPosition = place + back * _free;
		Roll( velocity, delta );
		Turned = turned;
		camera.WorldRotation = turned * Rotation.FromRoll( _roll.RadianToDegree() );
	}

	void Look( float delta )
	{
		_held += delta;
		var look = Input.AnalogLook;
		if ( MathF.Abs( look.yaw ) + MathF.Abs( look.pitch ) > 0.001f ) _held = 0;
		_heading = (_heading + look.yaw).NormalizeDegrees();
		_elevation += look.pitch.DegreeToRadian();
	}

	/// <summary>How much it stays where the player has it: 1 while it is held there, then less and less.</summary>
	float Held => 1 - ((_held - Hold) / BackIn).Clamp( 0, 1 );

	/// <summary>Goes behind the vehicle by how far that has come, and a little to the side it steers to.</summary>
	void Swing( VehicleDynamics dynamics, float speed, float delta )
	{
		float goal = dynamics.Steering * _steerAngle;
		if ( MathF.Abs( goal ) < 0.15f ) goal = 0;
		_steered += (goal - _steered).Clamp( -_steerSpeed * delta, _steerSpeed * delta );
		var ahead = _vehicle.WorldRotation.Forward.WithZ( 0 );
		if ( ahead.Length < 0.1f ) return;
		float vehicle = MathF.Atan2( ahead.y, ahead.x ).RadianToDegree();
		float way = MathX.DeltaDegrees( _heading, vehicle ).DegreeToRadian() - _steered;
		float step = (1 - Held) * 0.5f * way * speed * delta * 0.5f;
		if ( MathF.Abs( step ) > MathF.Abs( way ) ) step = way;
		_heading = (_heading + step.RadianToDegree()).NormalizeDegrees();
	}

	/// <summary>How steep the way it goes is, seen from the camera.</summary>
	void TrackHill( Vector3 velocity )
	{
		var way = velocity.LengthSquared < 1 ? _vehicle.WorldRotation.Forward : velocity.Normal;
		float along = way.Dot( Rotation.FromYaw( _heading ).Forward ), up = way.z;
		if ( along < 0 ) (along, up) = (-along, -up);
		_vehiclePitch = MathX.Lerp( MathF.Atan2( up, along ) * along, _vehiclePitch, 0.93f );
	}

	/// <summary>Up is less, as the camera looks down from above.</summary>
	void Elevate( float speed, float delta )
	{
		float free = 1 - Held;
		if ( free > 0 && !_vehicle.Data.IsTank )
		{
			float goal = _basePitch - _vehiclePitch;
			_elevation += (goal - _elevation) * (delta * 0.1f * speed * free).Clamp( 0, 1 );
		}
		_elevation = _elevation.Clamp( MinElevation - _vehiclePitch, MaxElevation - _vehiclePitch );
	}

	/// <summary>Comes nearer where something is in between.</summary>
	void Nearer( Vector3 place, Vector3 back, float delta )
	{
		var hit = _vehicle.Scene.Trace.Sphere( Size * M, place, place + back ).IgnoreGameObjectHierarchy( _vehicle.GameObject ).WithoutTags( WalkerBody.PartTag, "player" ).Run();
		float part = hit.Hit && !hit.StartedSolid ? hit.Fraction : 1;
		if ( part < _free ) _free = hit.Body.IsValid() && hit.Body.BodyType == PhysicsBodyType.Dynamic ? MathF.Max( part, _free - 5 * delta ) : part;
		else _free = MathF.Min( part, _free + delta );
	}

	/// <summary>Leans as the vehicle slides.</summary>
	void Roll( Vector3 velocity, float delta )
	{
		float frames = delta * 30, side = velocity.Dot( _vehicle.WorldRotation.Right );
		if ( velocity.Length > 12 && MathF.Abs( side ) > 0.8f )
		{
			float goal = MathF.Sign( side ) * ((MathF.Abs( side ) - 0.8f) / 8.2f).Clamp( 0, 1 ) * 0.08f;
			_roll += (goal - _roll).Clamp( -0.002f * frames, 0.002f * frames );
		}
		else if ( MathF.Abs( _roll ) < 0.0014f * frames ) _roll = 0;
		else _roll -= MathF.Sign( _roll ) * 0.0014f * frames;
	}

	/// <summary>Wider when it is fast.</summary>
	float Angle( float speed )
	{
		float wide = GuerrillaCamera.WideAngle.Clamp( 45, 85 );
		float from = _vehicle.Data.Values.Number( "speed_effects/camera_fov_min_speed", 90 ) * 0.44704f;
		float part = TopSpeed > from ? ((speed - from) / (TopSpeed - from)).Clamp( 0, 1 ) : 0;
		return wide * (1 + part * (_vehicle.Data.Values.Number( "speed_effects/camera_fov_multiplier", 1 ) - 1));
	}
}
