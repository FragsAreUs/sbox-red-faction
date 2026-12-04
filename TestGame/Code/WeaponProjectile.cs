namespace RfgMountTest;

/// <summary>Something fired or thrown that flies, in Guerrilla's numbers. What it does where it ends is up to whoever listens.</summary>
public sealed class WeaponProjectile : Component
{
	const float M = GuerrillaPlayer.M;

	public WeaponData Weapon { get; set; }
	public GameObject Owner { get; set; }
	/// <summary>In metres a second.</summary>
	public Vector3 Velocity { get; set; }
	/// <summary>It sticks to something.</summary>
	public bool Stuck { get; private set; }
	/// <summary>What it sticks to counts as, for effects.</summary>
	public string On { get; private set; }
	/// <summary>It has ended: it hit something and goes off there, or its time is up (then it hit nothing).</summary>
	public Action<WeaponProjectile, SceneTraceResult?> Ended { get; set; }
	/// <summary>It hit something and goes on, or sticks to it.</summary>
	public Action<WeaponProjectile, SceneTraceResult> Touched { get; set; }

	float _time;
	Vector3 _spin;
	GameObject _on;
	/// <summary>What it sticks to, where that is part of the world.</summary>
	PhysicsShape _shape;
	Transform _from;

	float Number( string path, float without = 0 ) => Weapon.Values.Number( $"projectile_info/{path}", without );

	protected override void OnStart()
	{
		_spin = new Vector3( Number( "angular_velocity/z" ), -Number( "angular_velocity/x" ), Number( "angular_velocity/y" ) );
		if ( Velocity.Length > 0.01f && !Weapon.IsThrown ) WorldRotation = Rotation.LookAt( Velocity );
	}

	/// <summary>Holds it to what it is at.</summary>
	/// <param name="shape">The part of that.</param>
	public void StickTo( GameObject thing, PhysicsShape shape, Vector3 place, Vector3 normal )
	{
		_shape = thing.IsValid() ? null : shape;
		Stuck = true;
		Velocity = Vector3.Zero;
		WorldPosition = place;
		// Its up is off the wall: a guess, Guerrilla turns each thing its own way
		WorldRotation = Rotation.LookAt( MathF.Abs( normal.z ) > 0.99f ? Vector3.Forward : Vector3.Cross( normal, Vector3.Up ).Normal, normal );
		_on = thing;
		if ( thing.IsValid() ) _from = thing.WorldTransform.ToLocal( WorldTransform );
		else if ( _shape.IsValid() ) _from = _shape.Body.Transform.ToLocal( WorldTransform );
	}

	protected override void OnUpdate()
	{
		float delta = MathF.Min( Time.Delta, 0.05f );
		_time += delta;
		if ( Stuck )
		{
			// What it was on is gone: it falls
			if ( _on is not null && !_on.IsValid() || _shape is not null && !_shape.IsValid() )
			{
				Stuck = false;
				_on = null;
				_shape = null;
			}
			else
			{
				if ( _on.IsValid() ) WorldTransform = _on.WorldTransform.ToWorld( _from ).WithScale( WorldScale );
				else if ( _shape is not null ) WorldTransform = _shape.Body.Transform.ToWorld( _from ).WithScale( WorldScale );
				return;
			}
		}

		float ms = _time * 1000, gravity = Number( "gravity", -9.8f ), drop = Number( "time_until_drop" );
		if ( Weapon.ProjectileFlag( "rocket flight" ) )
		{
			// It falls until its fuel catches and again once that is gone, less at first
			float lit = Number( "time_until_propelled" ), gone = Number( "time_until_prop_expire" );
			if ( ms < lit ) gravity = -9.8f;
			else if ( ms >= gone ) gravity = -9.8f + (ms < drop ? 4.9f * (drop - ms) / (drop - gone) : 0);
		}
		if ( !Weapon.IsThrown )
		{
			float from = Number( "time_until_propelled" ), until = Number( "time_until_prop_expire" );
			var way = Velocity.Normal;
			if ( ms >= from && (until <= 0 || ms < until) ) Velocity = way * MathF.Min( MathF.Max( Number( "max_speed" ), Velocity.Length ), Velocity.Length + Number( "acceleration" ) * delta );
		}
		Velocity += Vector3.Up * gravity * delta;
		Velocity *= MathF.Max( 0, 1 - Number( "linear_damp" ) * delta );

		var start = WorldPosition;
		var hit = Scene.Trace.Ray( start, start + Velocity * M * delta ).IgnoreGameObjectHierarchy( Owner ).Run();
		if ( hit.Hit )
		{
			WorldPosition = hit.EndPosition;
			Hit( hit );
			if ( !this.IsValid() ) return;
		}
		else WorldPosition = hit.EndPosition;

		if ( Weapon.ProjectileFlag( "align orient to flightpath" ) || Weapon.ProjectileFlag( "rocket flight" ) )
		{
			if ( !Stuck && Velocity.Length > 0.1f ) WorldRotation = Rotation.LookAt( Velocity );
		}
		else if ( !Stuck && _spin.Length > 0 ) WorldRotation *= Rotation.FromAxis( _spin.Normal, _spin.Length * delta );

		float fuse = Number( "fuse_time" );
		// Guerrilla's lasts as long as it is near; nothing here does, so half a minute ends it
		if ( fuse > 0 && ms >= fuse || ms > 30000 && !Stuck ) End( null );
	}

	void Hit( SceneTraceResult hit )
	{
		if ( Weapon.ProjectileFlag( "detonate on impact" ) )
		{
			End( hit );
			return;
		}
		if ( Weapon.ProjectileFlag( "attach on impact" ) || Weapon.ProjectileFlag( "attach to ground" ) )
		{
			StickTo( hit.GameObject, hit.Shape, hit.EndPosition, hit.Normal );
			On = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault()?.SurfaceOf( hit ).Material;
			Touched?.Invoke( this, hit );
			return;
		}
		float back = Number( "restitution" ), rubs = Number( "friction" );
		var into = hit.Normal * Velocity.Dot( hit.Normal );
		Velocity = (Velocity - into) * MathF.Max( 0, 1 - rubs ) - into * MathF.Min( back, 0.9f );
		WorldPosition += hit.Normal * 0.1f;
		Touched?.Invoke( this, hit );
	}

	/// <summary>Ends it where it is.</summary>
	public void End( SceneTraceResult? hit )
	{
		Ended?.Invoke( this, hit );
		if ( GameObject.IsValid() ) GameObject.Destroy();
	}
}
