namespace RfgMountTest;

/// <summary>
/// The view of the player manning a vehicle's gun from its own seat (not the driver's): Guerrilla's turret camera, camera mode 9
/// (vi_utilities::switch_to_vehicle_camera RM 0xB838C0 starts it when the seat isn't the driver's and the turret he mans is his seat's), as
/// turret_update_camera_post (RM 0x6DE030) places it, the same as <see cref="TurretGunner"/>'s for a standing turret: the turret row's offset
/// (Guerrilla's right, up and forward, metres) turned the way the view looks, from the turret's foot, looking at where he aims, its distance
/// from the muzzle changing by at most 5 times itself a second; nearer where something is in between (camera_collision_test, 0.2 m). A turret
/// on a vehicle isn't kept 0.5 m over its ground (0x6DE4B2). The mouse turns the view and the gun turns there at once
/// (turret::set_turret_velocity RM 0xA43150); a gunner isn't aimed for (turret::should_autoaim RM 0xA72610: only for seat 0).
/// Ours: the view's pitch within the row's VFovPos and VFovNeg straight ahead; its heading within HFovPos and HFovNeg from the turret's foot.
/// </summary>
public sealed class TurretCamera
{
	const float M = VehicleShape.M;
	/// <summary>The size of the camera, in metres: camera_collision_test's 0.2 (RM 0x6DE7BB).</summary>
	const float Size = 0.2f;

	float _yaw, _pitch, _free = 1, _seen;

	/// <summary>Where he aims, in the world: where the view's way from the muzzle meets something.</summary>
	public Vector3 Aim { get; private set; }
	public float Yaw => _yaw;

	public TurretCamera( Rotation view )
	{
		_yaw = view.Yaw();
		_pitch = 0;
	}

	/// <summary>The view, as far as the turret turns and looks up and down.</summary>
	public void Look( VehicleTurret turret )
	{
		var look = Input.AnalogLook;
		var row = turret.Row;
		_yaw = (_yaw + look.yaw).NormalizeDegrees();
		_pitch = (_pitch + look.pitch).Clamp( -row.Number( "vfovpos", 45 ), -row.Number( "vfovneg", -45 ) );
		float most = row.Number( "hfovpos", 180 ), least = row.Number( "hfovneg", -180 );
		if ( most - least >= 360 ) return;
		// To the right is less yaw
		float foot = turret.Foot.Rotation.Yaw(), right = -MathX.DeltaDegrees( foot, _yaw );
		_yaw = (foot - right.Clamp( least, most )).NormalizeDegrees();
	}

	/// <param name="fine">Whether he aims finely: the second trigger held on a gun without a second weapon (player_is_fine_aimed).</param>
	/// <param name="vehicle">What isn't in the way: the vehicle, and him.</param>
	public void Follow( CameraComponent camera, VehicleTurret turret, bool fine, GameObject vehicle, GameObject him, float delta )
	{
		if ( !camera.IsValid() ) return;
		var row = turret.Row;
		var view = Rotation.From( _pitch, _yaw, 0 );
		var gun = turret.Muzzle;
		var muzzle = turret.Pivot + view * (gun.Rotation.Inverse * (gun.Position - turret.Pivot));

		var hit = camera.Scene.Trace.Ray( muzzle, muzzle + view.Forward * 300 * M ).IgnoreGameObjectHierarchy( vehicle ).IgnoreGameObjectHierarchy( him )
			.WithoutTags( "player" ).Run();
		Aim = hit.Hit ? hit.HitPosition : hit.EndPosition;
		float far = MathF.Max( (Aim - muzzle).Length, 1 );
		_seen = _seen <= 0 ? far : far.Clamp( _seen - 5 * _seen * delta, _seen + 5 * _seen * delta );
		var seen = muzzle + view.Forward * _seen;

		var offset = fine ? row.Vector( "fine_aim_offset" ) : row.Vector( "default_offset" );
		var place = (fine ? muzzle : turret.Foot.Position) + (view.Right * offset.X + view.Up * offset.Y + view.Forward * offset.Z) * M;

		var way = (seen - place).Normal;
		var near = place + way * MathF.Max( 0, (turret.Pivot - place).Dot( way ) );
		var test = camera.Scene.Trace.Sphere( Size * M, near, place ).IgnoreGameObjectHierarchy( vehicle ).IgnoreGameObjectHierarchy( him )
			.WithoutTags( "player" ).Run();
		float part = test.Hit && !test.StartedSolid ? test.Fraction : 1;
		_free = part < _free ? part : MathF.Min( part, _free + delta );
		camera.WorldPosition = near + (place - near) * _free;
		camera.WorldRotation = Rotation.LookAt( seen - camera.WorldPosition );
	}

}
