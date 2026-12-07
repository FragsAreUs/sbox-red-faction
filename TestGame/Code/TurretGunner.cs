namespace RfgMountTest;

/// <summary>
/// Mason at a standing turret (<see cref="StandingTurret"/>). The use key takes one (player_use_turret RM 0xAC2620; player_is_near_turret 0xACCE20 looks
/// for turrets within 1 m of him, collect_objects, that he faces) and gives it up again. Getting on he puts his weapon away and plays the turret group's
/// "equip" (ANIMATION_ACTION_EQUIP, human_combat_turret_do_frame_pre RM 0xA55880) into his place: HUMAN_TO_TURRET_DISTANCE (0.75 m) behind the turret
/// along its gun's way, facing it (0xA559A6, human_combat_turret_do_frame_post 0xA2FB30). There he plays "player.xtbl"'s Turret Machinegun states,
/// each a blend over how far the gun points up or down: their input is its pitch over 50 degrees one way and 44 the other, at most 1
/// (human_get_turret_state_anim RM 0xAC6777-0xAC67D8; the blend trees have "up" at -1). Getting off plays "unequip".
/// Ours: Guerrilla turns the gun by the stick's speed (turret::set_turret_velocity RM 0xA43150) and its camera follows the gun's muzzle
/// (turret_update_camera_post 0x6DE030); here the mouse turns the view, as far as the turret goes, and the turret turns to where it looks at its own
/// speed, the camera at the muzzle by the row's Default_Offset (or Fine_Aim_Offset while the second trigger is held on a turret without a second
/// weapon), turned by the view's heading. He stands at his place rather than walking around the gun and twisting to it: "turret middle" while it
/// holds still, "walk left" or "walk right" while it turns; facing it is enough to use one 1.5 m from its foot; a vehicle, an ammo crate, a weapon
/// lying about or a locker takes the key first.
/// </summary>
public sealed class TurretGunner : Component
{
	const float M = VehicleShape.M;
	/// <summary>HUMAN_TO_TURRET_DISTANCE: how far behind the turret's foot he stands, in metres.</summary>
	const float Behind = 0.75f;
	/// <summary>How near its foot he has to be, in metres. Ours: Guerrilla's 1 m is to the turret's box.</summary>
	const float Near = 1.5f;
	/// <summary>How much he has to face it: cos 60 degrees (player_is_near_turret RM 0xACCEB8).</summary>
	const float Facing = 0.5f;
	/// <summary>How far the gun points up or down for the whole blend, in radians: 44 and 50 degrees (RM 0xAC6777, 0xAC6791).</summary>
	const float Up = 0.7679449f, Down = 0.87266463f;
	/// <summary>How fast the gun turns, radians a second, for him to walk with it. Ours.</summary>
	const float Walks = 0.35f;
	/// <summary>The size of the camera, in metres: camera_collision_test's 0.2 (RM 0x6DE7BB).</summary>
	const float CameraSize = 0.2f;

	const string Group = "turret machinegun";
	static readonly string[] s_states = { "turret middle", "walk left", "walk right" };
	static readonly string[] s_actions = { "equip", "unequip" };

	enum Steps { None, On, Man, Off }

	GuerrillaPlayer _player;
	GuerrillaCamera _walking;
	MixedAnimation _mixed;
	Steps _doing;
	float _time, _until, _yaw, _pitch, _heading, _free = 1;
	bool _acted;
	Transform _from;

	/// <summary>The turret he is at.</summary>
	public StandingTurret Turret { get; private set; }
	/// <summary>Whether he is at a turret.</summary>
	public bool Busy => _doing != Steps.None;
	/// <summary>Whether the use key is his: he is at a turret, or could use one.</summary>
	public bool Uses => Busy || CanAsk && Free && Nearest() is not null;

	bool CanAsk => _player.IsValid() && _player.Enabled && !_player.Flying && !_player.Waiting && !_player.Down && _player.State == GuerrillaPlayer.States.Standard
		&& GetComponent<PlayerWeapons>() is not { Carrying: true };

	/// <summary>Nothing else takes the use key.</summary>
	bool Free => GetComponent<VehicleDriver>() is not { Uses: true } && GetComponent<CrateOpener>() is not { Uses: true } && GetComponent<WeaponPicker>() is not { Uses: true }
		&& GetComponent<LockerOpener>() is not { Uses: true };

	/// <summary>The nearest turret he can use, that no one mans.</summary>
	StandingTurret Nearest()
	{
		StandingTurret nearest = null;
		float least = Near * M;
		foreach ( var turret in Scene.GetAllComponents<StandingTurret>() )
		{
			if ( turret.Turret is null || turret.Gunner.IsValid() ) continue;
			var to = (turret.WorldPosition - WorldPosition).WithZ( 0 );
			float away = to.Length;
			if ( away >= least || MathF.Abs( turret.WorldPosition.z - WorldPosition.z ) > 2 * M ) continue;
			if ( away > 0.1f * M && WorldRotation.Forward.Dot( to.Normal ) < Facing ) continue;
			(nearest, least) = (turret, away);
		}
		return nearest;
	}

	protected override void OnUpdate()
	{
		_player ??= GetComponent<GuerrillaPlayer>();
		if ( !_player.IsValid() ) return;
		if ( _doing != Steps.None && (!Turret.IsValid() || Turret.Turret is null || _player.Down) )
		{
			Leave();
			return;
		}
		float delta = MathF.Min( Time.Delta, 0.05f );
		switch ( _doing )
		{
			case Steps.None:
				if ( Input.Pressed( "use" ) && CanAsk && Free && Nearest() is { } turret ) Man( turret );
				return;
			case Steps.Man:
				if ( Input.Pressed( "use" ) )
				{
					GetOff();
					break;
				}
				Look();
				Fire();
				break;
			default:
				_time += delta;
				if ( _doing == Steps.On ) Look();
				if ( _time >= _until ) Next();
				break;
		}
		if ( _doing != Steps.None ) Show( delta );
	}

	protected override void OnDestroy()
	{
		if ( Turret.IsValid() && Turret.Gunner == GameObject ) Turret.Gunner = null;
	}

	void Man( StandingTurret turret )
	{
		Turret = turret;
		turret.Gunner = GameObject;
		_walking ??= GetComponent<GuerrillaCamera>();
		// The view starts the way the gun points
		var gun = turret.Turret.Muzzle.Rotation;
		(_yaw, _pitch) = (gun.Yaw(), gun.Pitch());
		_heading = turret.Turret.Heading;
		_player.Stick = null;
		_player.Enabled = false;
		if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, true );
		if ( GetComponent<SkinnedModelRenderer>() is { } body )
		{
			_mixed = AddComponent<MixedAnimation>();
			_ = _mixed.Load( body, $"mount://{Edition.Ident}/characters/{_player.Character}.vmdl", Group );
		}
		foreach ( var mixed in GetComponents<MixedAnimation>( true ) ) mixed.Enabled = mixed == _mixed;
		_from = WorldTransform;
		_acted = false;
		_time = 0;
		// Until "equip" is loaded, at most a second
		_until = 1;
		_doing = Steps.On;
	}

	void GetOff()
	{
		Turret.Turret.Aim = null;
		if ( _walking.IsValid() )
		{
			_walking.Heading = _yaw;
			_walking.Pitch = 0;
		}
		_from = WorldTransform;
		_acted = false;
		_time = 0;
		_until = 0.33f;
		_doing = Steps.Off;
		if ( _mixed?.Mixer is { } mixer && mixer.Load( s_states, s_actions ) && mixer.Act( "unequip" ) is > 0 and var length )
		{
			_acted = true;
			_until = length;
		}
	}

	void Next()
	{
		if ( _doing == Steps.On ) _doing = Steps.Man;
		else Leave();
	}

	/// <summary>He is on his feet again.</summary>
	void Leave()
	{
		if ( _mixed.IsValid() ) _mixed.Destroy();
		_mixed = null;
		foreach ( var mixed in GetComponents<MixedAnimation>( true ) ) mixed.Enabled = true;
		if ( Turret.IsValid() )
		{
			if ( Turret.Turret is { } turret ) turret.Aim = null;
			if ( Turret.Gunner == GameObject ) Turret.Gunner = null;
		}
		if ( _doing != Steps.None )
		{
			WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() );
			_player.Enabled = true;
			if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, false );
		}
		_doing = Steps.None;
		Turret = null;
	}

	/// <summary>The view, as far as the turret turns and looks up and down.</summary>
	void Look()
	{
		var look = Input.AnalogLook;
		_yaw = (_yaw + look.yaw).NormalizeDegrees();
		var row = Turret.Row;
		_pitch = (_pitch + look.pitch).Clamp( -row.Number( "vfovpos", 45 ), -row.Number( "vfovneg", -45 ) );
		float most = Turret.Limit ?? row.Number( "hfovpos", 180 ), least = Turret.Limit is { } limit ? -limit : row.Number( "hfovneg", -180 );
		if ( most - least >= 360 ) return;
		// To the right is less yaw
		float foot = Turret.WorldRotation.Yaw(), right = -MathX.DeltaDegrees( foot, _yaw );
		_yaw = (foot - right.Clamp( least, most )).NormalizeDegrees();
	}

	/// <summary>Aims where the view looks and pulls its triggers.</summary>
	void Fire()
	{
		var turret = Turret.Turret;
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		var view = Rotation.From( _pitch, _yaw, 0 );
		var from = camera.WorldPosition;
		var hit = Scene.Trace.Ray( from, from + view.Forward * 300 * M ).IgnoreGameObjectHierarchy( Turret.GameObject ).IgnoreGameObjectHierarchy( GameObject ).Run();
		turret.Aim = hit.Hit ? hit.HitPosition : hit.EndPosition;
		turret.Pull( Input.Down( "attack1" ), Input.Pressed( "attack1" ), Input.Down( "attack2" ), Input.Pressed( "attack2" ) );
	}

	/// <summary>Where he stands at it: behind its foot the way its gun points, facing that way.</summary>
	Transform Place()
	{
		var way = Turret.Turret.Muzzle.Rotation.Forward.WithZ( 0 );
		if ( way.LengthSquared < 0.0001f ) way = Turret.WorldRotation.Forward.WithZ( 0 );
		way = way.Normal;
		return new Transform( Turret.WorldPosition - way * Behind * M, Rotation.LookAt( way ) );
	}

	void Show( float delta )
	{
		var place = Place();
		if ( _doing is Steps.On or Steps.Off )
		{
			var (from, to) = _doing == Steps.On ? (_from, place) : (place, _from);
			float part = _doing == Steps.On ? (_time / MathF.Max( _until, 0.01f )).Clamp( 0, 1 ) : 0;
			place = new Transform( Vector3.Lerp( from.Position, to.Position, part ), Rotation.Slerp( from.Rotation, to.Rotation, part ) );
		}
		WorldPosition = place.Position;
		WorldRotation = place.Rotation;
		Animate( delta );
		Follow( delta );
	}

	void Animate( float delta )
	{
		var turret = Turret.Turret;
		float turned = MathF.IEEERemainder( turret.Heading - _heading, MathF.Tau ) / MathF.Max( delta, 0.001f );
		_heading = turret.Heading;
		if ( _mixed?.Mixer is not { } mixer || !mixer.Load( s_states, s_actions ) ) return;
		if ( _doing == Steps.On && !_acted )
		{
			_acted = true;
			if ( mixer.Act( "equip" ) is > 0 and var length ) _until = _time + length;
		}
		float pitch = turret.Pitch, input = (pitch > 0 ? -pitch / Up : -pitch / Down).Clamp( -1, 1 );
		var state = MathF.Abs( turned ) < Walks || _doing != Steps.Man ? "turret middle" : turned > 0 ? "walk left" : "walk right";
		mixer.Input = input;
		mixer.Play( state, 0.2f, input );
		mixer.Update( delta );
	}

	/// <summary>The camera at the gun's muzzle, by the row's offset (Guerrilla's right, up and forward, metres), nearer where something is in between.</summary>
	void Follow( float delta )
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		var turret = Turret.Turret;
		var row = Turret.Row;
		bool fine = turret.SecondWeapon is null && Input.Down( "attack2" ) && _doing == Steps.Man;
		var offset = fine ? row.Vector( "fine_aim_offset" ) : row.Vector( "default_offset" );
		var heading = Rotation.FromYaw( _yaw );
		var pivot = turret.Muzzle.Position;
		var away = (heading.Right * offset.X + Vector3.Up * offset.Y + heading.Forward * offset.Z) * M;
		var hit = Scene.Trace.Sphere( CameraSize * M, pivot, pivot + away ).IgnoreGameObjectHierarchy( Turret.GameObject ).IgnoreGameObjectHierarchy( GameObject ).Run();
		float part = hit.Hit && !hit.StartedSolid ? hit.Fraction : 1;
		_free = part < _free ? part : MathF.Min( part, _free + delta );
		camera.WorldPosition = pivot + away * _free;
		camera.WorldRotation = Rotation.From( _pitch, _yaw, 0 );
	}
}
