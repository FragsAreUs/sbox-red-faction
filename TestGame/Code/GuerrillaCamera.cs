namespace RfgMountTest;

/// <summary>Guerrilla's camera over the player's right shoulder. It never turns by itself, and comes nearer when something is in between.</summary>
public sealed class GuerrillaCamera : Component
{
	const float M = GuerrillaPlayer.M;
	const float Size = 0.1f, RateIn = 15, RateOut = 3, Snap = 0.2f;

	/// <summary>How far it may look up and down, in degrees.</summary>
	const float PitchLimit = 71.9f;

	/// <summary>How wide it looks, in degrees from top to bottom: Guerrilla's options have 45 to 85, 45 at first.</summary>
	[ConVar( "rfg_fov", ConVarFlags.Saved, Min = 45, Max = 85 )]
	public static float WideAngle { get; set; } = 45;

	/// <summary>The way it looks, in degrees; down is more.</summary>
	public float Heading { get; set; }
	public float Pitch { get; set; }
	public bool LeftShoulder { get; private set; }
	/// <summary>How far back it is, in metres, and how much of that is free.</summary>
	public float Distance { get; private set; } = 2.6f;
	public float Free { get; private set; } = 1;

	/// <summary>A kind of view: its distance, how much wider than the options' angle (null: not by that), and how long it takes to come and to go.</summary>
	sealed record View( float Distance, float? Wider, float In, float Out )
	{
		public float Angle => Wider is { } wider ? WideAngle.Clamp( 45, 85 ) + wider : 45;
	}

	static readonly View s_normal = new( 2.6f, 0, 0.2f, 0 ), s_aim = new( 1.5f, null, 0.15f, 0 ), s_sprint = new( 1.8f, 11, 0.5f, 0.6f );

	View _view = s_normal;
	float _fromDistance = 2.6f, _angle = 45, _fromAngle = 45, _time, _takes, _offsetTime;
	/// <summary>Right, up and forward of him, in metres.</summary>
	Vector3 _offset = new( 0.58f, 1.6f, 0.3f ), _wanted = new( 0.58f, 1.6f, 0.3f );
	readonly List<Vector3> _near = new();

	public void Follow( GuerrillaPlayer player, float delta )
	{
		Look( player );
		ChangeView( player, delta );
		ChangeOffset( player, delta );

		var turned = Rotation.From( Pitch, Heading, 0 );
		var heading = Rotation.FromYaw( Heading );
		// How far forward it is goes with how far it looks down
		float depth = -turned.Forward.z * _offset.z;
		var aside = (heading.Right * _offset.x + heading.Forward * depth) * M;
		// In cover the pivot is 75 % of the way out to the side, else half (camera_third_person_adjust_for_obstruction RM 0x6DC720)
		var place = Place( player.WorldPosition, aside, Vector3.Up * _offset.y * M, turned.Forward * Distance * M, player.InCover ? 0.75f : 0.5f, delta );

		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		camera.FovAxis = CameraComponent.Axis.Vertical;
		camera.FieldOfView = _angle;
		camera.ZNear = 3;
		camera.ZFar = 300000;
		camera.WorldPosition = place;
		camera.WorldRotation = turned;
	}

	void Look( GuerrillaPlayer player )
	{
		float times = player.Aiming ? 0.4f : 1;
		times *= MathX.Lerp( 1, Input.UsingController ? 0.3f : 0.6f, player.SprintLeft );
		var look = Input.AnalogLook * times;
		Heading = (Heading + look.yaw).NormalizeDegrees();
		Pitch = (Pitch + look.pitch).Clamp( -PitchLimit, PitchLimit );
		if ( Input.Pressed( "view" ) ) LeftShoulder = !LeftShoulder;
	}

	void ChangeView( GuerrillaPlayer player, float delta )
	{
		var view = player.Aiming ? s_aim : player.Sprinting ? s_sprint : s_normal;
		if ( view != _view )
		{
			_takes = _view.Out > 0 ? _view.Out : view.In;
			_view = view;
			_fromDistance = Distance;
			_fromAngle = _angle;
			_time = 0;
		}
		_time += delta;
		float part = _takes > 0 ? (_time / _takes).Clamp( 0, 1 ) : 1;
		Distance = MathX.Lerp( _fromDistance, _view.Distance, part );
		_angle = MathX.Lerp( _fromAngle, _view.Angle, part );
	}

	void ChangeOffset( GuerrillaPlayer player, float delta )
	{
		Vector3 wanted;
		// In cover it is cover's, by its side (camera_third_person_offset RM 0x6CEAF0)
		if ( player.Cover?.CameraOffset( player.Mixer?.InputNow ?? 0 ) is { } covered ) wanted = covered;
		else if ( player.Aiming ) wanted = new( 0.5f, player.Crouching ? 1.2f : 1.57f, 0.3f );
		else if ( player.Crouching ) wanted = new( 0.55f, 1.2f, 0.3f );
		else if ( player.Sprinting ) wanted = new( 0.52f, 1.45f, 0.3f );
		else wanted = new( 0.58f, 1.6f, 0.3f );
		if ( LeftShoulder && !player.InCover ) wanted.x = -wanted.x;

		if ( wanted != _wanted )
		{
			_wanted = wanted;
			_offsetTime = MathF.Min( 0.25f, (_offset - wanted).Length * 0.5f );
		}
		if ( _time < _takes ) _offsetTime = MathF.Max( _takes - _time, 0.001f );
		if ( delta <= _offsetTime )
		{
			_offset += (_wanted - _offset) * (delta / _offsetTime);
			_offsetTime -= delta;
		}
		else _offset = _wanted;
	}

	/// <summary>What is in the way; what is loose and round the camera already isn't.</summary>
	SceneTraceResult Look( Vector3 from, Vector3 to )
	{
		var trace = Scene.Trace.Sphere( Size * M, from, to );
		var hit = trace.Run();
		return hit.StartedSolid ? trace.IgnoreDynamic().Run() : hit;
	}

	/// <summary>Back from part of the way out to his shoulder, as far as nothing is in between or about to be.</summary>
	Vector3 Place( Vector3 feet, Vector3 aside, Vector3 up, Vector3 back, float share, float delta )
	{
		var pivot = feet + aside * share + up;
		var toCamera = aside * (1 - share) - back;
		float full = toCamera.Length;
		if ( full < 0.01f ) return pivot;
		var direction = toCamera / full;

		var hit = Look( feet + up, pivot );
		if ( hit.Hit ) pivot = hit.EndPosition;

		// What is round the way back is kept in mind, so that it comes nearer before that gets in the way
		var side = Vector3.Cross( Vector3.Up, direction ).Normal;
		for ( int n = 0; n < 4; n++ )
		{
			var cast = Rotation.FromAxis( n < 2 ? Vector3.Up : side, n % 2 == 0 ? 63 : -63 ) * direction;
			var found = Scene.Trace.Sphere( Size * M, pivot, pivot + cast * full ).Run();
			if ( found.Hit && !found.StartedSolid ) Remember( found.EndPosition );
		}
		float allowed = full;
		var straight = Look( pivot, pivot + toCamera );
		if ( straight.Hit )
		{
			allowed = straight.Distance;
			if ( !straight.StartedSolid ) Remember( straight.EndPosition );
		}
		for ( int n = _near.Count - 1; n >= 0; n-- )
		{
			var to = _near[n] - pivot;
			float away = to.Length;
			float dot = away > 0.01f ? to.Dot( direction ) / away : 1;
			if ( away > 3 * M || dot < 0.01f ) _near.RemoveAt( n );
			else allowed = MathF.Min( allowed, Allowed( dot, full, away ) );
		}

		float part = (allowed / full).Clamp( 0, 1 );
		if ( part < Free - Snap ) Free = part;
		else if ( part < Free ) Free = MathF.Max( part, Free + (part - Free) * RateIn * delta );
		else Free = MathF.Min( part, Free + (part - Free) * RateOut * delta );
		return pivot + toCamera * Free;
	}

	void Remember( Vector3 place )
	{
		foreach ( var near in _near )
			if ( near.DistanceSquared( place ) < 25 ) return;
		_near.Add( place );
		if ( _near.Count > 12 ) _near.RemoveAt( 0 );
	}

	/// <summary>How far back it may be for something at an angle from the way back: 0.7 radians off it no longer counts.</summary>
	static float Allowed( float dot, float full, float away )
	{
		float angle = MathF.Acos( MathF.Sqrt( dot.Clamp( 0, 1 ) ).Clamp( 0, 1 ) );
		return MathF.Min( full, MathX.Lerp( away, full, (angle / 0.7f).Clamp( 0, 1 ) ) );
	}
}
