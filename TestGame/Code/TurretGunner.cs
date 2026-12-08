namespace RfgMountTest;

/// <summary>
/// Mason at a standing turret (<see cref="StandingTurret"/>). The use key takes one (player_use_turret RM 0xAC2620; player_is_near_turret 0xACCE20 looks
/// for turrets within 1 m of him, collect_objects, that he faces) and gives it up again. Getting on he puts his weapon away and plays the turret group's
/// "equip" (ANIMATION_ACTION_EQUIP, human_combat_turret_do_frame_pre RM 0xA55880) into his place: HUMAN_TO_TURRET_DISTANCE (0.75 m) behind the turret
/// along its gun's way, facing it (0xA559A6, human_combat_turret_do_frame_post 0xA2FB30). There he plays the Turret Machinegun group, the
/// animation_group of every standing turret's weapon (weapons.xtbl), as human_get_turret_state_anim (RM 0xAC6510) does:
/// - how far the gun is turned from the way to the turret's foot (to the left, more) picks the two of "turret left", "slight left", "middle",
///   "slight right" and "right" it is between, 25 degrees apart, and blends them (0xAC6E48-0xAC7267); each is a blend over how far the gun points
///   up or down: their input is its pitch over 50 degrees one way and 44 the other, at most 1 (0xAC6777-0xAC67D8; "up" is -1);
/// - turned more than 25 degrees one way he walks the other, as the gun's grips go (to the left: along his right), at the turret's Hrotspeed
///   x 0.75 (human velocity, 0xAC6975-0xAC69E9, 0xAC6C3F-0xAC6C93), "walk left" or "walk right" coming in at 3 a second as far as the turn over
///   25 degrees and going out at 5 (0xAC68D1-0xAC696D, 0xAC6AE0-0xAC6B35); he stops once the gun is turned back past him, or 50 degrees short
///   of how far the turret turns (0xAC6A40-0xAC6A7A; ours: where he stands, see Walk), his twist taking the rest.
/// Getting off plays "unequip".
/// The mouse turns the view, as far as the turret goes, and the gun turns there at once, as Guerrilla's does with the mouse: its movement is the
/// gun's speed, the turret's own not counted (turret::set_turret_velocity RM 0xA43560-0xA437DB; a stick turns it at H/v_rot_speed, held full
/// over up to H/v_rot_max_mul, 0xA431A1-0xA4331E, not done here). See Follow for the camera. The twist counts the gun turned to his left as
/// more (see Walk). Ours: walking, he catches up with the gun (see Walk), kept at his distance from the foot, facing it; the turret's
/// Movement_limit_left/right aren't read (the standing turrets' rows have none); the twist states share what walking leaves. Facing it is
/// enough to use one 1.5 m from its foot; a vehicle, an ammo crate, a weapon lying about or a locker takes the key first.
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
	/// <summary>The size of the camera, in metres: camera_collision_test's 0.2 (RM 0x6DE7BB).</summary>
	const float CameraSize = 0.2f;
	/// <summary>How far apart the twist states are, and how far the gun turns from him before he walks: 25 degrees (RM 0xAC6B97).</summary>
	const float Twist = 0.43633232f;
	/// <summary>Ours: how fast he catches up with the gun once it is turned past the twist from him, a second.</summary>
	const float Catch = 6;

	const string Group = "turret machinegun";
	/// <summary>Twisted to the gun from 50 degrees left to 50 right.</summary>
	static readonly string[] s_twists = { "turret left", "turret slight left", "turret middle", "turret slight right", "turret right" };
	static readonly string[] s_states = { "turret left", "turret slight left", "turret middle", "turret slight right", "turret right", "walk left", "walk right" };
	static readonly string[] s_actions = { "equip", "unequip" };

	enum Steps { None, On, Man, Off }

	GuerrillaPlayer _player;
	GuerrillaCamera _walking;
	MixedAnimation _mixed;
	Steps _doing;
	float _time, _until, _yaw, _pitch, _free = 1, _seen;
	/// <summary>How far the gun is turned from the way he faces the turret, in radians, to the left more; how far each walk is played; which way he walks.</summary>
	float _twist, _walkLeft, _walkRight;
	int _side;
	/// <summary>How strongly his hands hold the gun's grips.</summary>
	float _hold;
	/// <summary>Where he stands while he mans it.</summary>
	Transform _stand;
	readonly List<(string, float)> _shares = new();
	/// <summary>Where the view's way from the gun meets something, or 300 m along it.</summary>
	Vector3 _aim;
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
		(_seen, _free) = (0, 1);
		(_twist, _walkLeft, _walkRight, _side) = (0, 0, 0, 0);
		_player.Stick = null;
		_player.Enabled = false;
		var weapons = GetComponent<PlayerWeapons>();
		if ( weapons is not null )
		{
			weapons.PutAway( this, true );
			weapons.Grips = Grip;
		}
		_hold = 0;
		if ( GetComponent<SkinnedModelRenderer>() is { } body )
		{
			_mixed = AddComponent<MixedAnimation>();
			_ = _mixed.Load( body, $"mount://{Edition.Ident}/characters/{_player.Character}.vmdl", Group );
			if ( weapons is not null ) _mixed.Posed = weapons.HoldGrips;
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
		Turret.Turret.AtOnce = false;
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
		if ( _doing == Steps.On ) (_doing, _stand) = (Steps.Man, Place());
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
			if ( Turret.Turret is { } turret ) (turret.Aim, turret.AtOnce) = (null, false);
			if ( Turret.Gunner == GameObject ) Turret.Gunner = null;
		}
		if ( _doing != Steps.None )
		{
			WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() );
			_player.Enabled = true;
			if ( GetComponent<PlayerWeapons>() is { } weapons )
			{
				weapons.Grips = null;
				weapons.PutAway( this, false );
			}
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

	/// <summary>Aims where the view looks from the gun (see Follow) and pulls its triggers.</summary>
	void Fire()
	{
		var turret = Turret.Turret;
		turret.Aim = _aim;
		turret.AtOnce = true;
		turret.Pull( Input.Down( "attack1" ), Input.Pressed( "attack1" ), Input.Down( "attack2" ), Input.Pressed( "attack2" ) );
	}

	/// <summary>Whether he aims finely: the second trigger held on a turret without a second weapon (player_is_fine_aimed, asked by turret_update_camera_post at RM 0x6DE0A1).</summary>
	bool Fine => Turret.Turret.SecondWeapon is null && Input.Down( "attack2" ) && _doing == Steps.Man;

	/// <summary>
	/// The turret's weapon's reticle while he mans it: its reticule_name, or fine_aim_reticule while he aims finely (turret_weapons.txt, from
	/// weapons.xtbl). Ours: no ammunition, as turrets' rounds aren't counted.
	/// </summary>
	public void Draw( ref Painter painter )
	{
		if ( _doing != Steps.Man || VehicleGuns.Data( Turret.Turret.Weapon ) is not { } data || string.IsNullOrEmpty( data.Reticle ) ) return;
		var reticle = Fine ? data.FineReticle : data.Reticle;
		var heat = Scene.GetSystem<VehicleGuns>()?.HeatOf( Turret.Turret, Turret.Turret.Weapon ) ?? (0, false);
		WeaponHud.DrawReticle( ref painter, reticle, !heat.Overheated );
		VehicleHud.DrawOverheat( ref painter, Turret.Turret, reticle );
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
		if ( _doing == Steps.Man ) Walk( delta );
		var place = _doing == Steps.On ? Place() : _stand;
		float part = (_time / MathF.Max( _until, 0.01f )).Clamp( 0, 1 );
		if ( _doing == Steps.On ) place = new Transform( Vector3.Lerp( _from.Position, place.Position, part ), Rotation.Slerp( _from.Rotation, place.Rotation, part ) );
		// Ours: his hands come onto the grips as "equip" plays and leave them as "unequip" starts
		_hold = _doing switch { Steps.Man => 1, Steps.On => part, _ => MathF.Max( 0, _hold - 5 * delta ) };
		WorldPosition = place.Position;
		WorldRotation = place.Rotation;
		Animate( delta );
		Follow( delta );
	}

	/// <summary>
	/// Where a hand of his goes on the gun, as Guerrilla's IK has it while he mans one (ik_joint::get_ik_pos RM 0xA7D369, IK_REASON_USING_TURRET:
	/// the turret's place 4 for the left hand and 5 for the right): the gun's secondary_handle and weapon_handle, as a weapon's.
	/// </summary>
	(Vector3 At, float Strength)? Grip( bool left )
	{
		if ( _hold <= 0 || Turret?.Turret is not { } turret || !turret.OnGun( left ? "secondary_handle" : "weapon_handle", out var at ) ) return null;
		return (at, _hold);
	}

	/// <summary>How far the gun is turned from him, and his walking with it (see the class).</summary>
	void Walk( float delta )
	{
		var foot = Turret.WorldPosition;
		float gun = Turret.Turret.Muzzle.Rotation.Yaw(), toward = Rotation.LookAt( (foot - _stand.Position).WithZ( 0 ) ).Yaw();
		// To the left more, as s&box's yaw: so the twists put his hands on the gun's grips and walking keeps him behind it (measured on
		// turret_machinegun; the decoded heading, atan2 of x over z, would grow to the right)
		_twist = MathX.DeltaDegrees( toward, gun ).DegreeToRadian();
		// Ours: how far round he stands, not the gun: read as the gun, a turret that turns 70 degrees each way lets him walk only while it is within
		// 20 of the middle, which a twist of 25 never reaches, and the gun turns past where his twists reach (50)
		float turned = MathX.DeltaDegrees( Turret.WorldRotation.Yaw(), toward ).DegreeToRadian();
		float most = Turret.Limit ?? Turret.Row.Number( "hfovpos", 180 ), least = Turret.Limit is { } limit ? -limit : Turret.Row.Number( "hfovneg", -180 );
		// As far as the turret turns, less what the twist takes; one that turns all round, without end (0xAC6833-0xAC6871)
		(most, least) = most - least >= 359 ? (40, -40) : (most.DegreeToRadian() - 2 * Twist, least.DegreeToRadian() + 2 * Twist);
		if ( _side > 0 && (_twist <= 0 || turned >= most) || _side < 0 && (_twist >= 0 || turned <= least) ) _side = 0;
		if ( _side == 0 && _twist > Twist && turned < most ) _side = 1;
		else if ( _side == 0 && _twist < -Twist && turned > least ) _side = -1;
		float far = (MathF.Abs( _twist ) / Twist).Clamp( 0, 1 );
		_walkRight = _side > 0 ? MathF.Min( _walkRight + 3 * delta, far ) : MathF.Max( 0, _walkRight - 5 * delta );
		_walkLeft = _side < 0 ? MathF.Min( _walkLeft + 3 * delta, far ) : MathF.Max( 0, _walkLeft - 5 * delta );
		if ( _side == 0 ) return;
		// Guerrilla's speed, Hrotspeed x 0.75 m, takes him round the foot as fast as the gun turns; ours: the gun turns at once, so past the twist
		// he goes faster, Catch times as fast as he is past it, so as not to fall behind
		float turn = Turret.Row.Number( "hrotspeed", Turret.Row.Number( "rotspeed", 60 ) ).DegreeToRadian();
		float speed = MathF.Max( turn, (MathF.Abs( _twist ) - Twist) * Catch ) * Behind;
		var to = _stand.Position + _stand.Rotation.Right * (_side * speed * delta * M);
		var away = (to - foot).WithZ( 0 );
		if ( away.LengthSquared < 0.0001f ) return;
		away = away.Normal;
		_stand = new Transform( (foot + away * Behind * M).WithZ( _stand.Position.z ), Rotation.LookAt( -away ) );
	}

	void Animate( float delta )
	{
		var turret = Turret.Turret;
		if ( _mixed?.Mixer is not { } mixer || !mixer.Load( s_states, s_actions ) ) return;
		if ( _doing == Steps.On && !_acted )
		{
			_acted = true;
			if ( mixer.Act( "equip" ) is > 0 and var length ) _until = _time + length;
		}
		float pitch = turret.Pitch, input = (pitch > 0 ? -pitch / Up : -pitch / Down).Clamp( -1, 1 );
		mixer.Input = input;
		// The two twists the gun is between, and the walks
		float at = (_twist.Clamp( -2 * Twist, 2 * Twist ) / Twist) + 2;
		int first = Math.Clamp( (int)MathF.Floor( at ), 0, 3 );
		float part = at - first, standing = 1 - MathF.Max( _walkLeft, _walkRight );
		_shares.Clear();
		_shares.Add( (s_twists[first], (1 - part) * standing) );
		_shares.Add( (s_twists[first + 1], part * standing) );
		if ( _walkLeft > 0 ) _shares.Add( ("walk left", _walkLeft) );
		if ( _walkRight > 0 ) _shares.Add( ("walk right", _walkRight) );
		mixer.Weigh( _shares, 0.2f );
		mixer.Update( delta );
	}

	/// <summary>
	/// The camera as Guerrilla's (turret_update_camera_post RM 0x6DE030): the row's offset (Guerrilla's right, up and forward, metres) turned the
	/// way the gun points, pitch and all (matrix::make of its forward), from the turret's place, its foot; at least 0.5 m above the turret's
	/// ground (0x6DE4B2-0x6DE576, for a turret not on a vehicle); looking at where he aims (player aim_pos), its distance from the muzzle
	/// changing by at most 5 times itself a second (0x6DE186-0x6DE221); nearer where something is in between, tested with 0.2 m from the
	/// point on its line of sight nearest the gun (ix_closest_point_on_ray, camera_collision_test 0x6DE735-0x6DE7D7).
	/// Ours: the gun as it would be pointing the way the view looks, so the camera doesn't swing about while the gun catches up; where he aims is
	/// where that way from the muzzle meets something; the fine aim's offset is from the muzzle, as from the foot it would sit below the gun.
	/// </summary>
	void Follow( float delta )
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		var turret = Turret.Turret;
		var row = Turret.Row;
		var view = Rotation.From( _pitch, _yaw, 0 );
		var gun = turret.Muzzle;
		var muzzle = turret.Pivot + view * (gun.Rotation.Inverse * (gun.Position - turret.Pivot));

		var hit = Scene.Trace.Ray( muzzle, muzzle + view.Forward * 300 * M ).IgnoreGameObjectHierarchy( Turret.GameObject ).IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "player" ).Run();
		_aim = hit.Hit ? hit.HitPosition : hit.EndPosition;
		float far = MathF.Max( (_aim - muzzle).Length, 1 );
		_seen = _seen <= 0 ? far : far.Clamp( _seen - 5 * _seen * delta, _seen + 5 * _seen * delta );
		var seen = muzzle + view.Forward * _seen;

		bool fine = Fine;
		var offset = fine ? row.Vector( "fine_aim_offset" ) : row.Vector( "default_offset" );
		var place = (fine ? muzzle : Turret.WorldPosition) + (view.Right * offset.X + view.Up * offset.Y + view.Forward * offset.Z) * M;
		var foot = Turret.WorldPosition;
		var up = Turret.WorldRotation.Up;
		if ( up.z > 0.4f )
		{
			float ground = foot.z - (up.x * (place.x - foot.x) + up.y * (place.y - foot.y)) / up.z;
			place.z = MathF.Max( place.z, ground + 0.5f * M );
		}

		var way = (seen - place).Normal;
		var near = place + way * MathF.Max( 0, (turret.Pivot - place).Dot( way ) );
		var test = Scene.Trace.Sphere( CameraSize * M, near, place ).IgnoreGameObjectHierarchy( Turret.GameObject ).IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "player" ).Run();
		float part = test.Hit && !test.StartedSolid ? test.Fraction : 1;
		_free = part < _free ? part : MathF.Min( part, _free + delta );
		camera.WorldPosition = near + (place - near) * _free;
		camera.WorldRotation = Rotation.LookAt( seen - camera.WorldPosition );
	}
}
