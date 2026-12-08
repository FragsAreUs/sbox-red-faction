using System.Threading.Tasks;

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
	/// <summary>How long it has flown, in seconds.</summary>
	public float Age => _time;

	float _time;
	Vector3 _spin;
	GameObject _on;
	/// <summary>What it sticks to, where that is part of the world.</summary>
	PhysicsShape _shape;
	Transform _from;

	float Number( string path, float without = 0 ) => Weapon.Values.Number( $"projectile_info/{path}", without );

	WorldStreamer _world;
	WorldStreamer World => _world.IsValid() ? _world : _world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();

	/// <summary>
	/// How far ahead it has the world made solid (WorldStreamer.Ahead), in seconds of its flight: what is there must be solid before it gets
	/// there, as all of Guerrilla's world is. Ours.
	/// </summary>
	const float Lead = 2;

	/// <summary>A launcher's: Guerrilla's is_rocket_weapon (weapon_info's class 1), whose projectiles process_rocket flies.</summary>
	bool IsRocket => Weapon.Class == "launcher";

	/// <summary>
	/// When its fuel catches and when it is spent, in milliseconds: Time_Until_Propelled (0 without) and Time_Until_Prop_Expire,
	/// which parse_weapon_info makes 1500 when it isn't there (the thermobaric's); 0 for one that isn't a rocket: never spent.
	/// </summary>
	(float From, float Until) Fuel => (Number( "time_until_propelled" ), Number( "time_until_prop_expire", IsRocket ? 1500 : 0 ));

	protected override void OnStart()
	{
		_spin = new Vector3( Number( "angular_velocity/z" ), -Number( "angular_velocity/x" ), Number( "angular_velocity/y" ) );
		if ( Velocity.Length > 0.01f && !Weapon.IsThrown ) WorldRotation = Rotation.LookAt( Velocity );
		_launched = Velocity.Normal;
	}

	/// <summary>The way it was launched.</summary>
	Vector3 _launched;

	/// <summary>
	/// Where it was aimed, if anywhere. Ours: a rocket turns to it as its fuel catches, so the fall before (process_rocket 0xAE2810
	/// adds it, and nothing found takes it back) doesn't take it below the aim. Where Guerrilla points its thrust wasn't found.
	/// </summary>
	public Vector3? AimedAt { get; set; }

	bool _lit;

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
		Carry( _time * 1000 );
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
				if ( _goesAt >= 0 )
				{
					if ( _time >= _goesAt ) End( null );
				}
				else if ( IsMine ) Watch();
				else if ( IsSingularity ) Implode( delta );
				return;
			}
		}

		float ms = _time * 1000, gravity = Number( "gravity", -9.8f );
		if ( !Weapon.IsThrown )
		{
			var (from, until) = Fuel;
			bool burns = ms >= from && (until <= 0 || ms < until);
			// A rocket falls before its fuel catches and once it is spent; while it burns only its own Gravity pulls it (none without):
			// process_rocket adds the fall itself, so its body has no other
			if ( IsRocket ) gravity = burns ? Number( "gravity" ) : -9.8f;
			// Once its fuel is spent process_rocket (RM 0xAE2894) has it fall at 9.8 m/s each second, and until Time_Until_Drop (parse_weapon_info
			// makes it 2000 when it isn't there, RM 0xBDF815) lifts it again by 4.9, less and less (0xAE29C0): its fall eases in
			if ( IsRocket && until > 0 && ms >= until && Number( "time_until_drop", 2000 ) is var drop && ms < drop )
				gravity += 4.9f * (drop - ms) / (drop - until);
			if ( IsRocket && burns && !_lit )
			{
				_lit = true;
				var aim = AimedAt is { } at ? (at - WorldPosition).Normal : _launched;
				// Not back to what it has passed
				if ( aim.Dot( _launched ) > 0.5f )
				{
					_launched = aim;
					Velocity = aim * Velocity.Length;
				}
			}
			// It pushes the way it was launched, not the way it has dropped to: Guerrilla's acceleration is a fixed vector (set_acceleration)
			var way = IsRocket ? _launched : Velocity.Normal;
			float along = Velocity.Dot( way );
			if ( burns ) Velocity += way * (MathF.Min( MathF.Max( Number( "max_speed" ), along ), along + Number( "acceleration" ) * delta ) - along);
		}
		Velocity += Vector3.Up * gravity * delta;
		Velocity *= MathF.Max( 0, 1 - Number( "linear_damp" ) * delta );

		var start = WorldPosition;
		World?.Ahead( this, start, start + Velocity * M * Lead );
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
		// Guerrilla's lasts until it hits, its Fuse_Time is up (projectile::process RM 0xAE5546) or it leaves the world's broadphase box
		// (proj_safe_broadphase, 0xAE536D); nothing ends it by its range or age (Time_Until_Drop does, 0xAE2E19, but only in multiplayer).
		// Ours: half a minute ends it, for one that flew off the map
		if ( fuse > 0 && ms >= fuse || ms > 30000 && !Stuck ) End( null );
		else if ( IsDisc )
		{
			if ( _slowSince < 0 && Velocity.Length < 10 ) _slowSince = _time;
			if ( _time >= 10 || _slowSince >= 0 && _time - _slowSince >= 5 ) End( null );
		}
	}

	GuerrillaEffect _carried;
	string _carriedName;
	bool _caught;

	/// <summary>
	/// The effect it carries (Projectile_Info's Attached_Effect), turned as it is: a rocket's first trail before its fuel catches (Attached_Effect3),
	/// the effect of it catching (Attached_Effect4) and its trail then (Attached_Effect), and another once its fuel is gone (Attached_Effect2).
	/// </summary>
	void Carry( float ms )
	{
		string Named( string path ) => Weapon.Values.Text( $"projectile_info/{path}" ) is { Length: > 0 } name ? name : null;
		var effects = Scene.GetSystem<EffectSystem>();
		var name = Named( "attached_effect" );
		// A charge's or mine's light (Attached_Effect2) once it has stuck: "effect should start once attached", the mine's "like the remote charge"
		if ( Weapon.Class is "thrown_charge" or "thrown_mine" or "singularity_bomb" ) name = Stuck ? Named( "attached_effect2" ) : name;
		// The singularity bomb's implosion (Attached_Effect4) once its pull starts
		if ( IsSingularity && !_caught && ms >= Number( "time_until_propelled" ) )
		{
			_caught = true;
			if ( Named( "attached_effect4" ) is { } implosion ) effects?.Run( implosion, WorldTransform );
		}
		else if ( IsRocket )
		{
			var (lit, gone) = Fuel;
			if ( ms < lit ) name = Named( "attached_effect3" ) ?? name;
			else if ( gone > 0 && ms >= gone ) name = Named( "attached_effect2" );
			if ( ms >= lit && !_caught )
			{
				_caught = true;
				if ( Named( "attached_effect4" ) is { } catching ) effects?.Run( catching, WorldTransform );
			}
		}
		if ( name != _carriedName )
		{
			_carried?.Stop();
			_carriedName = name;
			_carried = name is null ? null : effects?.Run( name, WorldTransform, goes: true );
		}
		if ( _carried is not null ) _carried.Place = WorldTransform;
	}

	protected override void OnDestroy() => _carried?.Stop();

	void Hit( SceneTraceResult hit )
	{
		if ( Weapon.ProjectileFlag( "detonate on impact" ) && !IsDisc )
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
		float speed = into.Length;
		Velocity = (Velocity - into) * MathF.Max( 0, 1 - rubs ) - into * MathF.Min( back, 0.9f );
		WorldPosition += hit.Normal * 0.1f;
		if ( !IsDisc )
		{
			Touched?.Invoke( this, hit );
			return;
		}
		// A disc marks only a hit of more than 2 m/s, with its ricochet sparks (Attached_Effect2) as well
		if ( speed <= 2 ) return;
		if ( Weapon.Values.Text( "projectile_info/attached_effect2" ) is { Length: > 0 } sparks ) Scene.GetSystem<EffectSystem>()?.Run( sparks, new Transform( hit.HitPosition, Rotation.LookAt( hit.Normal ) ) );
		Touched?.Invoke( this, hit );
	}

	/// <summary>
	/// The grinder's disc. Guerrilla's impaling_collide lets it bounce and sets off grinder_explosive only with the upgrade_has_grinder_explosive,
	/// which this game doesn't give; process_grinder takes it away 10 s after it was fired, or 5 s after it slowed below 10 m/s.
	/// </summary>
	public bool IsDisc => Weapon.Class == "grinder";

	/// <summary>When a disc slowed below 10 m/s, in seconds of its flight; below 0 not yet.</summary>
	float _slowSince = -1;

	/// <summary>A proximity mine: Guerrilla's thrown_mine, which projectile::process_mine watches.</summary>
	bool IsMine => Weapon.Class == "thrown_mine";

	/// <summary>tweak_table's numbers that process_mine reads.</summary>
	static readonly (string Name, float Otherwise)[] MineTweaks =
	{
		("Proxy_mine_activation_delay_ms", 1500), ("Proxy_mine_radius", 3), ("Proxy_mine_detonation_delay_ms", 600),
		("Proxy_mine_vehicle_radius", 4.5f), ("Proxy_mine_vehicle_detonation_delay_ms", 200), ("Proxy_mine_vehicle_detonation_vel", 15),
	};
	static Task<float>[] s_mineTweaks;

	static float MineTweak( int n )
	{
		s_mineTweaks ??= MineTweaks.Select( x => PlayerWeapons.Tweak( x.Name, x.Otherwise ) ).ToArray();
		return s_mineTweaks[n].IsCompletedSuccessfully ? s_mineTweaks[n].Result : MineTweaks[n].Otherwise;
	}

	/// <summary>"rfg_mine_owner_trips 1" lets his own mines go off for him, to test them: Guerrilla's never do, and nobody else is about yet.</summary>
	[ConVar( "rfg_mine_owner_trips" )] public static bool OwnerTrips { get; set; }

	/// <summary>When a mine stuck and when it goes off once tripped, in seconds of its flight; below 0 not yet.</summary>
	float _stuckSince = -1, _goesAt = -1;
	bool _armed;

	/// <summary>
	/// A mine's watch, as process_mine keeps it: Proxy_mine_activation_delay_ms after it is down it is armed and plays its Secondary_Sound
	/// (WEP_PROX_MINE_ARM). Then anyone but its owner within Proxy_mine_radius trips it, or within Proxy_mine_vehicle_radius of the vehicle
	/// he is in; it plays its Special_Sound (WEP_PROX_MINE_TRIP) and goes off Proxy_mine_detonation_delay_ms later, sooner in a vehicle
	/// the faster that goes: down to Proxy_mine_vehicle_detonation_delay_ms at Proxy_mine_vehicle_detonation_vel (fl_parameter).
	/// Guerrilla also spares the player's squad and the dead, and with the smart mines upgrade anyone not unfriendly: none of them are here.
	/// </summary>
	void Watch()
	{
		if ( _stuckSince < 0 ) _stuckSince = _time;
		if ( !_armed )
		{
			if ( (_time - _stuckSince) * 1000 < MineTweak( 0 ) ) return;
			_armed = true;
			Sound( "sounds/secondary_sound" );
			return;
		}
		var people = Scene.GetAllComponents<GuerrillaPlayer>().Select( x => x.GameObject ).ToList();
		people.AddRange( Scene.GetAllComponents<AlienWalker>().Select( x => x.GameObject ) );
		foreach ( var person in people )
		{
			if ( !OwnerTrips && Owner.IsValid() && person.Root == Owner.Root ) continue;
			var vehicle = person.GetComponent<VehicleDriver>()?.Vehicle;
			bool driving = vehicle.IsValid();
			var at = driving ? vehicle.WorldPosition : person.WorldPosition;
			if ( at.Distance( WorldPosition ) > MineTweak( driving ? 3 : 1 ) * M ) continue;
			float wait = MineTweak( 2 );
			if ( driving ) wait = MathX.Lerp( wait, MineTweak( 4 ), vehicle.Velocity.Length / M / MathF.Max( MineTweak( 5 ), 0.01f ) );
			EndIn( wait / 1000 );
			Sound( "sounds/special_sound" );
			return;
		}
	}

	void Sound( string path )
	{
		if ( Weapon.Values.Text( path ) is { Length: > 0 } cue ) _ = GuerrillaSounds.Play( cue, WorldPosition );
	}

	/// <summary>The singularity bomb: Guerrilla's singularity_bomb class.</summary>
	bool IsSingularity => Weapon.Class == "singularity_bomb";

	/// <summary>
	/// The singularity bomb once down: from Time_Until_Propelled (5000 ms after it is thrown) it pulls, at Time_Until_Drop (9300) it goes off.
	/// Armageddon's port of it, its cut singularity_bomb projectile, has the same: wait 5000, Vacuum, 4300, Detonate.
	/// </summary>
	void Implode( float delta )
	{
		float ms = _time * 1000;
		if ( ms >= Number( "time_until_drop", 9300 ) ) End( null );
		else if ( ms >= Number( "time_until_propelled" ) ) Vacuum( delta );
	}

	/// <summary>
	/// singularity_bomb_vacuum (RM 0xAD69F0): what lies loose within 8 m gets a push toward it each frame of (8.5 m less how far it is) times 0.3,
	/// times Singularity_bomb_vacuum_multiplier (1) and a number its caller gives, not read: taken as one a frame at Guerrilla's 30 a second.
	/// It pulls to a point 1.5 m above it, Armageddon's port's Destination_Y_Offset. People (a ragdoll push) and vehicles aren't pulled yet,
	/// nor are buildings torn at: it casts rays at random into them and damages what they hit (RM 0xAD7338 to 0xAD748E).
	/// </summary>
	void Vacuum( float delta )
	{
		var to = WorldPosition + Vector3.Up * 1.5f * M;
		foreach ( var body in Scene.GetAllComponents<Rigidbody>().ToList() )
		{
			if ( !body.MotionEnabled || body.GetComponentInParent<GuerrillaVehicle>() is not null || body.GetComponentInParent<GuerrillaPlayer>() is not null ) continue;
			float away = body.WorldPosition.Distance( WorldPosition ) / M;
			if ( away > 8 ) continue;
			var way = to - body.WorldPosition;
			if ( way.Length < 0.01f ) continue;
			body.Velocity += way.Normal * (8.5f - away) * 0.3f * 30 * delta * M;
		}
	}

	/// <summary>Whether it is set to go off.</summary>
	public bool Going => _goesAt >= 0;

	/// <summary>Has it go off where it is after a while, in seconds, if it is stuck by then.</summary>
	public void EndIn( float seconds ) => _goesAt = _time + seconds;

	/// <summary>Ends it where it is.</summary>
	public void End( SceneTraceResult? hit )
	{
		World?.Around( WorldPosition );
		Ended?.Invoke( this, hit );
		if ( GameObject.IsValid() ) GameObject.Destroy();
	}
}
