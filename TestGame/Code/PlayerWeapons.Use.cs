using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Firing, throwing and striking. What is hit is only told: damage, effects and explosions listen to the events here.</summary>
public sealed partial class PlayerWeapons
{
	/// <summary>The weapon fired: where the shot is from and its way.</summary>
	public Action<WeaponData, Vector3, Vector3> Fired { get; set; }
	public Action<WeaponHit> ShotHit { get; set; }
	public Action<WeaponData> DryFired { get; set; }
	public Action<WeaponData> Reloaded { get; set; }
	public Action<WeaponData, WeaponData.Blow> Swung { get; set; }
	public Action<WeaponHit> SwingHit { get; set; }
	/// <summary>Something fired or thrown flies off; it ends, with what it hit if it did.</summary>
	public Action<WeaponProjectile> Launched { get; set; }
	public Action<WeaponProjectile, SceneTraceResult?> ProjectileEnded { get; set; }

	WeaponData.Blow _blow;
	Vector3 _blockedWay;
	Vector3[] _lastPoints;
	AnimationMixer.Acting _recoil;
	int _hits;
	float _sweepIn;
	readonly HashSet<object> _struck = new();
	readonly List<WeaponProjectile> _thrown = new();
	readonly Random _random = new();
	Task<GuerrillaLoop> _loop;
	/// <summary>The muzzle flash of one whose effects go on while it fires (<see cref="Flash"/>).</summary>
	GuerrillaEffect _flash;
	/// <summary>The repair tool's looping muzzle flash as s&amp;box particles, with <see cref="SwarmAsParticles"/>.</summary>
	EffectParticles _flashParticles;
	float _refire;
	bool _delayed, _quickTurn, _released, _blocked, _airBlow, _stopped, _secondDone, _askedBlow, _placing, _atWall, _marked;

	void Keys( WeaponData data )
	{
		if ( Input.Pressed( "reload" ) )
		{
			if ( data.Class == "thrown_charge" ) Detonate();
			else Reload();
		}
		// Which key it is is this game's choice
		if ( Input.Pressed( "use" ) && GetComponent<VehicleDriver>() is not { Uses: true } && GetComponent<CrateOpener>() is not { Uses: true } && GetComponent<WeaponPicker>() is not { Uses: true } && GetComponent<TurretGunner>() is not { Uses: true } ) Blow( data.IsMelee ? "tertiary" : "primary" );

		Cool( data );
		bool pressed = Input.Pressed( "attack1" ), held = Input.Down( "attack1" );
		if ( !held ) StopLoop();
		if ( !held || _spunWith != data ) SpinDown();
		else if ( _spin is not null ) _spin.Place = Muzzle;
		// What goes on while it fires goes with him and where he aims
		if ( _flash is not null ) _flash.Place = Muzzle;
		if ( _flashParticles.IsValid() ) _flashParticles.WorldTransform = Muzzle;
		if ( (_swarm is not null || _swarmParticles.IsValid()) && data.Class == "repair" )
		{
			var ahead = Ahead.Forward;
			var from = ShotStart( ahead );
			Swarm( data, RepairPoint( Current.Model.Tag( "muzzle_flash", out var muzzle ) ? muzzle.Position : from, from, ahead ), ahead, false );
		}
		if ( !data.IsFirearm )
		{
			if ( !pressed ) return;
			if ( data.IsMelee ) Blow( "primary" );
			else Throw();
		}
		else if ( !pressed || !data.ProjectileFlag( "allow mid air detonation" ) || !SetOffInAir( data ) ) Pull( pressed, held );
	}

	static Task<float> s_airDelay;

	/// <summary>
	/// Sets off what he fired that may go off in mid-air (a projectile flag, the thermobaric rocket's) when he fires again, once it has flown
	/// tweak_table's Thermo_mid_air_detonation_delay_ms. Whether one went off.
	/// </summary>
	bool SetOffInAir( WeaponData data )
	{
		s_airDelay ??= Tweak( "Thermo_mid_air_detonation_delay_ms", 500 );
		float wait = (s_airDelay.IsCompletedSuccessfully ? s_airDelay.Result : 500) / 1000;
		bool any = false;
		foreach ( var one in _thrown.ToArray() )
		{
			if ( !one.IsValid() || one.Weapon != data || one.Stuck || one.Age < wait ) continue;
			one.End( null );
			any = true;
		}
		return any;
	}

	/// <summary>One of tweak_table.xtbl's numbers, Guerrilla's tunings by name.</summary>
	internal static async Task<float> Tweak( string name, float otherwise )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/tables/tweak_table.xtbl" ) is not { } loader || await loader.GetOrCreate() is not string text ) return otherwise;
		int at = text.IndexOf( $"<Name>{name}</Name>", StringComparison.OrdinalIgnoreCase );
		int from = at < 0 ? -1 : text.IndexOf( "<Value>", at, StringComparison.OrdinalIgnoreCase );
		int to = from < 0 ? -1 : text.IndexOf( "</Value>", from, StringComparison.OrdinalIgnoreCase );
		return to > from && float.TryParse( text.AsSpan( from + 7, to - from - 7 ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : otherwise;
	}

	/// <summary>How hot what overheats is, 0 to 1, and whether it overheated: then it doesn't fire until it has cooled.</summary>
	float _heat;
	bool _overheated;
	GuerrillaEffect _overheat;

	/// <summary>
	/// Each shot of one that overheats heats it by its Overheat_Percent_Per_Shot (the repair tool's 0.1; weapon::fire RM 0xBEB2AA); at full it is
	/// overheated and runs its Overheated_effect at the muzzle (0xBEB376). Every frame, firing or not, it cools by the frame's time over
	/// Overheat_Cool_Down_Time (weapon::do_frame_post 0xBE6810), and it doesn't fire (weapon::can_fire 0xBE26D0) until it is cold again, at 0.
	/// The repair tool's 0.5 a second against 1 / 2.45 overheats it after about 11 s of firing. Ours: with the developer menu's Unlimited ammo
	/// (<see cref="DevMenu.UnlimitedAmmo"/>) nothing heats.
	/// </summary>
	void Heat( WeaponData data )
	{
		if ( DevMenu.UnlimitedAmmo ) return;
		_heat = MathF.Min( 1, _heat + data.Values.Number( "overheat_percent_per_shot" ) );
		if ( _heat < 1 || _overheated ) return;
		_overheated = true;
		StopLoop();
		if ( data.Values.Text( "visuals/overheated_effect" ) is { Length: > 0 } name ) _overheat = Scene.GetSystem<EffectSystem>()?.Run( name, Muzzle, goes: true );
	}

	void Cool( WeaponData data )
	{
		if ( _overheat is not null ) _overheat.Place = Muzzle;
		if ( _heat <= 0 ) return;
		_heat = MathF.Max( 0, _heat - Time.Delta / MathF.Max( data.Values.Number( "overheat_cool_down_time", 2 ), 0.1f ) );
		if ( _heat > 0 || !_overheated ) return;
		_overheated = false;
		_overheat?.Stop();
		_overheat = null;
	}

	/// <summary>How hot what he holds is, 0 to 1, and whether it overheated, for the HUD's overheat meter.</summary>
	public (float Percent, bool Overheated) Hot => (_heat, _overheated);

	static Task<float> s_repairRange, s_repairRadius;

	/// <summary>A tweak_table number once it is read, what Guerrilla's exe starts with until then.</summary>
	static float Tuned( ref Task<float> read, string name, float otherwise )
	{
		read ??= Tweak( name, otherwise );
		return read.IsCompletedSuccessfully ? read.Result : otherwise;
	}

	/// <summary>
	/// The repair tool's shot (weapon::fire_repair, RM 0xBE2310): what of a building stands within tweak_table's Repair_radius (1.6 m; the exe's
	/// own 1) of a place is repaired. Each link there gets back the weapon's Default_Refire_Delay in milliseconds × 45: fire_repair hands
	/// rfg_dyn_repair_sphere the delay × 1000 (parse_weapon_info keeps it in seconds), and rfg_dyn_apply_repair multiplies it by a number of
	/// Guerrilla's own at 0x16502F8 (RM 0x7340D6). The repair tool's 200 ms come to 9,000 a shot, against a link's area × LinkStrength × 1,000.
	/// </summary>
	void Repair( WeaponData data, Vector3 at )
	{
		float radius = Tuned( ref s_repairRadius, "Repair_radius", 1 ) * M, amount = data.RefireTime * 1000 * 45;
		if ( RepairsVehicles )
		{
			var mended = new HashSet<VehicleHealth>();
			foreach ( var thing in Scene.FindInPhysics( new Sphere( at, radius ) ) )
				if ( VehicleHealth.Of( thing ) is { } vehicle && mended.Add( vehicle ) ) vehicle.Mend( VehicleMended * vehicle.Most );
		}
		if ( World is not { } world ) return;
		foreach ( var (building, _) in world.BuildingsNear( at, radius ) ) building.Repair( at, radius, amount );
	}

	/// <summary>
	/// Ours, Guerrilla's repair tool doesn't: it repairs where what he aims at is, up to <see cref="AimedRepairReach"/>, and its swarm is there.
	/// Aimed at nothing that near it repairs where Guerrilla's does. "rfg_repair_aim 1" turns it on.
	/// </summary>
	[ConVar( "rfg_repair_aim", ConVarFlags.Saved )]
	public static bool RepairsAimed { get; set; }

	/// <summary>How far ahead the repair tool reaches with <see cref="RepairsAimed"/>, in metres. Ours.</summary>
	const float AimedRepairReach = 15;

	/// <summary>
	/// Ours, Guerrilla's repair tool doesn't (rfg_dyn_repair_sphere RM 0x714820 collects only buildings): each shot gives the vehicles within its
	/// reach back <see cref="VehicleMended"/> of their hit points (<see cref="VehicleHealth.Mend"/>). "rfg_repair_vehicles 1" turns it on.
	/// </summary>
	[ConVar( "rfg_repair_vehicles", ConVarFlags.Saved )]
	public static bool RepairsVehicles { get; set; }

	/// <summary>What of a vehicle's hit points a shot gives back with <see cref="RepairsVehicles"/>: a tenth a second at 5 shots a second. Ours.</summary>
	const float VehicleMended = 0.02f;

	/// <summary>
	/// Where the repair tool repairs: Repair_range (tweak_table's 2.5 m; the exe's own 3) ahead of the muzzle the way he aims (weapon::fire RM 0xBEBEB8),
	/// or with <see cref="RepairsAimed"/> what he aims at.
	/// </summary>
	/// <param name="from">Where his shots start, beside him.</param>
	Vector3 RepairPoint( Vector3 muzzle, Vector3 from, Vector3 ahead )
	{
		if ( RepairsAimed && Scene.Trace.Ray( from, from + ahead * AimedRepairReach * M ).IgnoreGameObjectHierarchy( GameObject ).Run() is { Hit: true } hit ) return hit.HitPosition;
		return muzzle + ahead * Tuned( ref s_repairRange, "Repair_range", 3 ) * M;
	}

	/// <summary>
	/// The repair tool's swarm: process_repair (RM 0xBEC320) keeps one of its Special_Effect going, looping, where it repairs, turned as the camera
	/// looks, and moves it there every frame while the trigger is held; let go, it stops (0xBEC4EA). Its Secondary_Special_Effect each frame isn't
	/// played: the repair tool has none. Ours: it stops too when the tool overheats.
	/// </summary>
	GuerrillaEffect _swarm;

	/// <summary>
	/// Ours, experimental: the repair tool's swarm and its looping muzzle flash drawn by s&amp;box's own particles (<see cref="EffectParticles"/>), kept
	/// and moved and stopped as Guerrilla's are, instead of its effects drawn as Guerrilla's. "rfg_repair_particles 1" turns it on.
	/// </summary>
	[ConVar( "rfg_repair_particles", ConVarFlags.Saved )]
	public static bool SwarmAsParticles { get; set; }

	EffectParticles _swarmParticles;

	void Swarm( WeaponData data, Vector3 at, Vector3 ahead, bool start )
	{
		var place = new Transform( at, Rotation.LookAt( ahead ) );
		// Switched while it fires, the other one stops
		if ( SwarmAsParticles )
		{
			_swarm?.Stop();
			_swarm = null;
			if ( _swarmParticles.IsValid() ) _swarmParticles.WorldTransform = place;
			else if ( start && data.Values.Text( "visuals/special_effect" ) is { Length: > 0 } effect && Scene.GetSystem<EffectSystem>()?.VisualOf( effect ) is { } visual )
				_swarmParticles = EffectParticles.Start( Scene, visual, place, Tuned( ref s_repairRadius, "Repair_radius", 1 ) );
			return;
		}
		if ( _swarmParticles.IsValid() ) _swarmParticles.Stop();
		_swarmParticles = null;
		if ( _swarm is { Over: false } ) _swarm.Place = place;
		else if ( start && data.Values.Text( "visuals/special_effect" ) is { Length: > 0 } name )
			_swarm = Scene.GetSystem<EffectSystem>()?.Run( name, place, goes: true, lasts: float.MaxValue );
	}

	/// <summary>Where his shots start: as far along the way he looks as he is from the camera, beside him rather than behind.</summary>
	Vector3 ShotStart( Vector3 ahead )
	{
		var eye = Scene.Camera.WorldPosition;
		return eye + ahead * (WorldPosition - eye).WithZ( 0 ).Length;
	}

	/// <summary>One of upgrades.xtbl's values at its first level, what Guerrilla gives before any is bought.</summary>
	internal static async Task<float> Upgrade( string name, float otherwise )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/tables/upgrades.xtbl" ) is not { } loader || await loader.GetOrCreate() is not string text ) return otherwise;
		int at = text.IndexOf( $"<Name>{name}</Name>", StringComparison.OrdinalIgnoreCase );
		int from = at < 0 ? -1 : text.IndexOf( "<Value>", at, StringComparison.OrdinalIgnoreCase );
		int to = from < 0 ? -1 : text.IndexOf( "</Value>", from, StringComparison.OrdinalIgnoreCase );
		return to > from && float.TryParse( text.AsSpan( from + 7, to - from - 7 ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : otherwise;
	}

	static Task<float> s_charges;

	/// <summary>
	/// Whether he may throw another remote charge: can_fire_charge refuses once he has as many out as upgrade_get_max_charges,
	/// upgrades.xtbl's remote_charge_count (2 before any upgrade).
	/// </summary>
	bool MayThrowCharge()
	{
		s_charges ??= Upgrade( "remote_charge_count", 2 );
		float most = s_charges.IsCompletedSuccessfully ? s_charges.Result : 2;
		return _thrown.Count( x => x.IsValid() && x.Weapon.Class == "thrown_charge" ) < most;
	}

	void Play( string cue )
	{
		if ( !string.IsNullOrEmpty( cue ) ) _ = GuerrillaSounds.Play( cue, WorldPosition, GameObject, true );
	}

	/// <summary>Firing stops: what goes on while it fires stops, its sound, muzzle flash and the repair tool's swarm.</summary>
	void StopLoop()
	{
		if ( _loop is { } loop ) _ = Stop( loop );
		_loop = null;
		_flash?.Stop();
		_flash = null;
		if ( _flashParticles.IsValid() ) _flashParticles.Stop();
		_flashParticles = null;
		_swarm?.Stop();
		_swarm = null;
		if ( _swarmParticles.IsValid() ) _swarmParticles.Stop();
		_swarmParticles = null;
	}

	static async Task Stop( Task<GuerrillaLoop> loop )
	{
		if ( await loop is { } sound ) sound.Stop( 0.1f );
	}

	/// <summary>The trigger is pulled, or still held, or it is from before and he has only now turned.</summary>
	void Pull( bool pressed, bool held )
	{
		var data = Current.Data;
		if ( !pressed && !(held && data.Trigger != "single") && !_delayed ) return;
		// The grinder's spinning up paces it
		if ( Equipping || Reloading || Striking || _refire > 0 && data.Trigger != "charge" ) return;
		if ( _overheated )
		{
			StopLoop();
			return;
		}
		if ( _player.SprintLeft > 0 )
		{
			_delayed = false;
			return;
		}
		if ( !Current.Endless && Current.Magazine <= 0 )
		{
			_delayed = false;
			StopLoop();
			if ( !pressed || Current.Total <= 0 && Swap() ) return;
			Play( data.DrySound );
			DryFired?.Invoke( data );
			return;
		}
		if ( _player.Cover is { InCover: true } cover )
		{
			// In cover it fires as cover lets it, without turning first (player_firearm_attack_start RM 0xACDA1B)
			if ( !cover.MayFire( out bool wait ) )
			{
				_delayed = wait;
				return;
			}
			_delayed = _quickTurn = false;
			if ( data.Trigger != "charge" || SpunUp( data ) ) Shoot();
			return;
		}
		bool standard = _player.State == GuerrillaPlayer.States.Standard;
		if ( !standard && _ready <= 0 )
		{
			_delayed = true;
			SetReady( 15 );
			return;
		}
		if ( standard && _aim <= 0 && !_player.Aiming )
		{
			// The first shot waits until he has turned to where he looks, then a frame
			_delayed = true;
			if ( _quickTurn )
			{
				if ( _shuffle is null || _shuffle.Until - _shuffle.Time < 0.02f ) _aim = 2;
			}
			else if ( _ready > 0 ) _aim = 2;
			else
			{
				_quickTurn = true;
				SetReady( 15 );
			}
			return;
		}
		_delayed = _quickTurn = false;
		if ( data.Trigger != "charge" || SpunUp( data ) ) Shoot();
	}

	/// <summary>The grinder's spin: how far up it is (1 fires), with what, and its effect.</summary>
	float _charge;
	WeaponData _spunWith;
	GuerrillaEffect _spin;

	/// <summary>
	/// The grinder's trigger ("charge", weapon::charge_grinder): held, it spins up at 3 a second (a constant of Guerrilla's; 5 with the fast grinder
	/// upgrade), fires once it is up and spins up again. It starts with Special_Sound and Special_Effect. Whether it fires now.
	/// </summary>
	bool SpunUp( WeaponData data )
	{
		if ( _spunWith is null )
		{
			_spunWith = data;
			Play( data.Values.Text( "sounds/special_sound" ) );
			// Its Secondary_Camera_Shake (the grinder's weapon_rev_grinder); that it is for spinning up is ours
			CameraShakes.Start( Scene, data.Values.Text( "visuals/secondary_camera_shake" ) );
			if ( data.Values.Text( "visuals/special_effect" ) is { Length: > 0 } up ) _spin = Scene.GetSystem<EffectSystem>()?.Run( up, Muzzle, goes: true );
		}
		_charge += 3 * Time.Delta;
		if ( _charge < 1 ) return false;
		_charge = 0;
		return true;
	}

	/// <summary>Let go, the grinder spins down: its Secondary_Sound and Secondary_Special_Effect (when Guerrilla plays them is a guess).</summary>
	void SpinDown()
	{
		if ( _spunWith is not { } data ) return;
		_spunWith = null;
		_charge = 0;
		_spin?.Stop();
		_spin = null;
		Play( data.Values.Text( "sounds/secondary_sound" ) );
		if ( data.Values.Text( "visuals/secondary_special_effect" ) is { Length: > 0 } down ) Scene.GetSystem<EffectSystem>()?.Run( down, Muzzle );
	}

	/// <summary>The gun's muzzle, its forward where he aims.</summary>
	Transform Muzzle => new( Current is not null && Current.Model.Tag( "muzzle_flash", out var at ) ? at.Position : WorldPosition + Vector3.Up * 1.3f * M, Rotation.LookAt( Ahead.Forward ) );

	/// <summary>He is ready to fire for so long; Guerrilla adds a second and a half.</summary>
	void SetReady( float seconds ) => _ready = MathF.Max( _ready, seconds + 1.5f );

	void Shoot()
	{
		var data = Current.Data;
		_refire = data.RefireTime;
		if ( !Current.Endless ) Current.Magazine--;
		CameraShakes.Start( Scene, data.Shake );
		SetReady( 15 );
		_aim = MathF.Max( _aim, 3 );
		// In cover it is cover's own (custom_fire_animation, human_weapons_firearm_get_attack_animation RM 0xABDD00), none if it has none
		var cover = _player.Cover is { InCover: true } inCover ? inCover : null;
		if ( cover is not null )
		{
			cover.Fired();
			if ( cover.Fire is { } fire && _set?.Action( fire ) is not null ) _mixed.Mixer.Do( fire, 0, true );
			if ( cover.Made.Weight > 0 ) cover.Made.Kick();
		}
		else _mixed.Mixer.Do( _set?.Action( Stance.Fire ) is not null ? Stance.Fire : "stand fire", 0, true );
		Current.Model.Fire();
		// One that goes on firing has a sound that goes on
		if ( Loops( data ) )
		{
			if ( _loop is null && !string.IsNullOrEmpty( data.FireSound ) ) _loop = GuerrillaLoop.StartWith( data.FireSound, WorldPosition, GameObject, true );
		}
		else Play( data.FireSound );

		var ahead = Ahead.Forward;
		// From beside him on, not from the camera behind
		var from = ShotStart( ahead );
		float reach = 250;
		if ( !Current.Model.Tag( "muzzle_flash", out var muzzle ) ) muzzle = new Transform( from );
		else if ( cover is { Made.Weight: > 0.5f } )
		{
			// Ours: fired blind with the made pose, the shot leaves the muzzle, over the wall or round its edge, for what he aims at
			var aimed = Scene.Trace.Ray( from, from + ahead * reach * M ).IgnoreGameObjectHierarchy( GameObject ).Run().EndPosition;
			from = muzzle.Position;
			ahead = (aimed - from).Normal;
		}
		Flash( data, muzzle.Position, ahead );
		if ( data.HasProjectile )
		{
			var seen = Scene.Trace.Ray( from, from + ahead * reach * M ).IgnoreGameObjectHierarchy( GameObject ).Run();
			foreach ( var one in Spread.Ways( data, (seen.EndPosition - muzzle.Position).Normal, _random ) )
			{
				// The grinder's discs go up a little
				var way = data.Class == "grinder" ? (one + Vector3.Up * 0.02f).Normal : one;
				var aside = _player.Velocity - way * _player.Velocity.Dot( way );
				Launch( data, muzzle.Position, way * data.Values.Number( "projectile_info/start_speed" ) + aside, muzzle.Position + way * seen.EndPosition.Distance( muzzle.Position ) );
				Fired?.Invoke( data, muzzle.Position, way );
			}
		}
		else if ( data.Class == "repair" )
		{
			var at = RepairPoint( muzzle.Position, from, ahead );
			Fired?.Invoke( data, muzzle.Position, ahead );
			Swarm( data, at, ahead, true );
			Repair( data, at );
			Heat( data );
		}
		else if ( data.Class == "arc_welder" )
		{
			Fired?.Invoke( data, muzzle.Position, ahead );
			Arcs( data, from, ahead, muzzle.Position );
		}
		else
			foreach ( var way in Spread.Ways( data, ahead, _random ) )
			{
				Fired?.Invoke( data, muzzle.Position, way );
				Bullet( data, from, way, reach, muzzle.Position );
			}
		Spread.Shot( data );
	}

	/// <summary>
	/// The arc welder's shot (weapon::process_arc_welder, arc_welder_test): two arcs (three with an upgrade), each to what a ray hits a random way
	/// within Fire_Cone_Angle about the aim, as far as Range_Max. Its Special_Effect goes along a curve from the muzzle there; its Special_Hit_Effect
	/// plays there three times in ten, and on a person Secondary_Special_Effect (char_electrocution_a) three in twenty (create_electrocution_effect).
	/// What is built takes nothing. An arc that hits nothing ends in the air 1 to 3 m out: a guess. People aren't sought out yet: there are none.
	/// </summary>
	void Arcs( WeaponData data, Vector3 from, Vector3 ahead, Vector3 muzzle )
	{
		float reach = data.Values.Number( "range_max", 10 ), cone = data.Values.Number( "fire_cone_angle", 50 ) / 2;
		var effects = Scene.GetSystem<EffectSystem>();
		var aim = Rotation.LookAt( ahead );
		for ( int n = 0; n < 2; n++ )
		{
			var way = (aim * Rotation.FromRoll( _random.Float( 0, 360 ) ) * Rotation.FromYaw( _random.Float( 0, cone ) )).Forward;
			var hit = Scene.Trace.Ray( from, from + way * reach * M ).IgnoreGameObjectHierarchy( GameObject ).UseHitboxes().Run();
			var end = hit.Hit ? hit.HitPosition : from + way * _random.Float( 1, 3 ) * M;
			if ( data.Values.Text( "visuals/special_effect" ) is { Length: > 0 } arc ) effects?.Arc( arc, muzzle, end, _random );
			if ( !hit.Hit ) continue;
			bool person = hit.GameObject.IsValid() && hit.GameObject.GetComponentInParent<SkinnedModelRenderer>() is not null;
			if ( person && _random.Float( 0, 1 ) < 0.15f && data.Values.Text( "visuals/secondary_special_effect" ) is { Length: > 0 } shocked )
				effects?.Run( shocked, new Transform( hit.HitPosition ) );
			if ( _random.Float( 0, 1 ) < 0.3f && data.Values.Text( "visuals/special_hit_effect" ) is { Length: > 0 } spark )
				effects?.Run( spark, new Transform( hit.HitPosition, EffectSystem.Upward( hit.Normal ) ) );
		}
	}

	/// <summary>
	/// A shot that is where it hits at once. Penetrating bullets (the rail driver's) go on through people, what lies about and what is built,
	/// each struck once, as far as its Range_Max (Armageddon's Penetrating_Bullet reaches that far, its port of Guerrilla's), and stop at the ground.
	/// </summary>
	void Bullet( WeaponData data, Vector3 from, Vector3 way, float reach, Vector3 muzzle )
	{
		bool through = data.Flag( "penetrating bullets" );
		if ( through ) reach = data.Values.Number( "range_max", reach );
		var trace = Scene.Trace.Ray( from, from + way * reach * M ).IgnoreGameObjectHierarchy( GameObject ).UseHitboxes();
		var hits = through ? trace.RunAll().Where( x => x.Hit ).OrderBy( x => x.Distance ).ToArray() : new[] { trace.Run() };
		var end = through ? from + way * reach * M : hits[0].EndPosition;
		var struck = new HashSet<object>();
		foreach ( var hit in hits )
		{
			if ( !hit.Hit ) continue;
			bool built = World?.PieceOf( hit.Shape ) is not null;
			object thing = built ? hit.Shape : hit.GameObject.IsValid() ? hit.GameObject : hit.Body;
			if ( thing is not null && !struck.Add( thing ) ) continue;
			var shot = new WeaponHit( data, null, hit.HitPosition, hit.Normal, way, hit.GameObject, hit.Shape, From: muzzle, By: GameObject );
			Scene.GetSystem<HitEffects>()?.Shot( shot, OnTo( hit ) );
			// What it hit is read before the shot breaks it: a piece that breaks loses its shape
			string material = data.Explosion is { Length: > 0 } ? World?.SurfaceOf( hit ).Material : null;
			ShotHit?.Invoke( shot );
			// One whose bullets explode where they hit, as the nano rifle's swarm does
			if ( data.Explosion is { Length: > 0 } explosion )
			{
				_ = Scene.GetSystem<Explosions>()?.Explode( explosion, new Transform( hit.HitPosition, EffectSystem.Upward( hit.Normal ) ), GameObject, material );
				if ( data.Class == "nano_rifle" ) _ = GuerrillaSounds.Play( SwarmSound( data, hit ), hit.HitPosition );
			}
			if ( through && (built || GoesThrough( hit )) ) continue;
			end = hit.HitPosition;
			break;
		}
		Tracer( data, muzzle, end );
	}

	/// <summary>
	/// The nano swarm's sound by what it eats, by their cues' names: Special_Sound (WEP_NANO_RIFLE_CLOUD), on a person Secondary_Sound (_FLESH),
	/// on a vehicle Upgrade_Sound (_VEHICLE).
	/// </summary>
	static string SwarmSound( WeaponData data, SceneTraceResult hit )
	{
		var on = hit.GameObject;
		string cue = !on.IsValid() ? null
			: on.GetComponentInParent<GuerrillaVehicle>() is not null ? data.Values.Text( "sounds/upgrade_sound" )
			: on.GetComponentInParent<SkinnedModelRenderer>() is not null ? data.Values.Text( "sounds/secondary_sound" ) : null;
		return cue ?? data.Values.Text( "sounds/special_sound" );
	}

	/// <param name="aim">Where it was aimed: a rocket turns to it as its fuel catches.</param>
	void Launch( WeaponData data, Vector3 from, Vector3 velocity, Vector3? aim = null )
	{
		var thing = new GameObject( true, data.Projectile ?? data.Name );
		thing.WorldPosition = from;
		_ = Show( thing.AddComponent<ModelRenderer>(), $"mount://{Edition.Ident}/weapons/{data.Projectile}.vmdl" );
		var projectile = thing.AddComponent<WeaponProjectile>();
		(projectile.Weapon, projectile.Owner, projectile.Velocity, projectile.AimedAt) = (data, GameObject, velocity, aim);
		projectile.Ended = ( one, hit ) =>
		{
			_thrown.Remove( one );
			ProjectileEnded?.Invoke( one, hit );
			Explode( one, hit );
			if ( hit is { } at ) ProjectileHit( one, at );
		};
		projectile.Touched = ProjectileHit;
		_thrown.Add( projectile );
		Launched?.Invoke( projectile );
	}

	int _shots;

	/// <summary>The muzzle smoke last started.</summary>
	GuerrillaEffect _smoke;

	/// <summary>Whether its sound and muzzle flash go on while it fires: flagged looping effects, and not one shot a pull (0xBE8D24).</summary>
	static bool Loops( WeaponData data ) => data.Flag( "looping effects" ) && data.Trigger == "automatic";

	/// <summary>
	/// Its muzzle flash and smoke (Muzzle_Flash, Muzzle_Smoke), their forward (Guerrilla's z, which their flames and sparks fly along) along the shot.
	/// The flash comes with each shot, but one flagged looping effects that fires on its own (the assault rifle, the Enforcer, the arc welder, the
	/// repair tool) has one, looping, for as long as it fires (weapon::play_individual_fire_effects RM 0xBE8D2D, start_looping_effects 0xBE2CB3),
	/// which stops when it stops (end_looping_effects 0xBDCE60). The smoke is a whisp that goes on rising for seconds, so one is started only once
	/// the last has stopped puffing: one with each shot of an automatic piles up into a cloud.
	/// </summary>
	void Flash( WeaponData data, Vector3 at, Vector3 way )
	{
		var effects = Scene.GetSystem<EffectSystem>();
		var place = new Transform( at, Rotation.LookAt( way ) );
		if ( data.Values.Text( "visuals/muzzle_flash" ) is { Length: > 0 } flash )
		{
			if ( !Loops( data ) ) effects?.Run( flash, place );
			else if ( SwarmAsParticles && data.Class == "repair" )
			{
				// Ours: as s&box particles (EffectParticles)
				_flash?.Stop();
				_flash = null;
				if ( _flashParticles.IsValid() ) _flashParticles.WorldTransform = place;
				else if ( effects?.VisualOf( flash ) is { } visual ) _flashParticles = EffectParticles.Start( Scene, visual, place );
			}
			else if ( _flash is { Over: false } ) _flash.Place = place;
			else _flash = effects?.Run( flash, place, goes: true, lasts: float.MaxValue );
		}
		if ( data.Values.Text( "visuals/muzzle_smoke" ) is { Length: > 0 } smoke && _smoke is null or { Over: true } or { Visual.Simulation.Emitting: false } )
			_smoke = effects?.Run( smoke, place );
	}

	/// <summary>
	/// A tracer every Tracer_Frequency shots (none for 0), flying from the muzzle to where the shot ends: its Tracer_Effect, else Guerrilla's own,
	/// wep_bullet_tracer_a (tracers_create takes it for a weapon that names none). The Enforcer's ("auto-aim curved trail") draws none:
	/// Guerrilla's create_curved_tracers plays one only for a multiplayer backpack's bullet_tracer.
	/// </summary>
	void Tracer( WeaponData data, Vector3 from, Vector3 to )
	{
		if ( data.Flag( "auto-aim curved trail" ) ) return;
		int every = (int)data.Values.Number( "visuals/tracer_frequency", 1 );
		if ( every <= 0 || _shots++ % every != 0 ) return;
		var name = data.Values.Text( "visuals/tracer_effect" ) is { Length: > 0 } own ? own : "wep_bullet_tracer_a";
		Scene.GetSystem<EffectSystem>()?.Fly( name, from, to );
	}

	/// <summary>What ends with an explosion does.</summary>
	void Explode( WeaponProjectile one, SceneTraceResult? hit )
	{
		if ( one.IsDisc ) return;
		var normal = hit?.Normal ?? (one.Stuck ? one.WorldRotation.Up : Vector3.Up);
		var place = new Transform( one.WorldPosition, EffectSystem.Upward( normal ) );
		var on = hit is { } at ? World?.SurfaceOf( at ).Material : one.On;
		_ = Scene.GetSystem<Explosions>()?.Explode( one.Weapon.Explosion, place, GameObject, on );
	}

	WorldStreamer World => Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();

	void ProjectileHit( WeaponProjectile one, SceneTraceResult hit )
	{
		var shot = new WeaponHit( one.Weapon, null, hit.HitPosition, hit.Normal, one.Velocity.Normal, hit.GameObject, hit.Shape, By: GameObject );
		// What only bounces or sticks makes none
		if ( one.Weapon.Values.Text( "bullet_group" ) is not null ) Scene.GetSystem<HitEffects>()?.Shot( shot, OnTo( hit ) );
		ShotHit?.Invoke( shot );
	}

	static async Task Show( ModelRenderer body, string path )
	{
		var model = await Model.LoadAsync( path );
		if ( body.IsValid() && model is not null && !model.IsError ) body.Model = model;
	}

	/// <summary>Throws what he has in the hand, or puts it on the wall before him or at his feet.</summary>
	void Throw()
	{
		var data = Current.Data;
		if ( Equipping || Striking || Throwing || _refire > 0 || _player.SprintLeft > 0 || _player.State != GuerrillaPlayer.States.Standard || _set is null ) return;
		if ( Current.Total <= 0 )
		{
			if ( Swap() ) return;
			Play( data.DrySound );
			DryFired?.Invoke( data );
			return;
		}
		if ( data.Class == "thrown_charge" && !MayThrowCharge() ) return;
		bool places = data.ProjectileFlag( "placeable" );
		var centre = WorldPosition + Vector3.Up * (_player.Crouching ? 0.6f : 0.9f) * M;
		_atWall = places && Scene.Trace.Ray( centre, centre + WorldRotation.Forward * 2 * M ).IgnoreGameObjectHierarchy( GameObject ).Run().Hit;
		_placing = _atWall || places && !data.ProjectileFlag( "tossable" );
		var id = _placing ? "place item" : Stance.Throw;
		if ( _set.Action( id ) is null ) id = "throw item";
		// In cover it is cover's fire action (human_weapons_get_throw_animation RM 0xABDB60)
		if ( _player.Cover is { InCover: true, Fire: { } fire } && _set.Action( fire ) is not null ) id = fire;
		var action = _mixed.Mixer.Do( id, AnimationMixer.HighestLevel );
		// Not loaded yet
		if ( action is null && _set.Action( id ) is not null ) return;
		SetReady( 15 );
		_refire = data.RefireTime;
		_released = false;
		_throw = action;
		_blocked = action is not null && action.Notes.TimeOf( "release movement" ) > 0;
		_blockedWay = Moving && !_placing ? _player.Moving.WithZ( 0 ).Normal : Rotation.FromYaw( _camera.Heading ).Forward;
		if ( action is null ) EndThrow();
	}

	/// <summary>It leaves the hand.</summary>
	void Release()
	{
		if ( _released ) return;
		_released = true;
		var data = Current.Data;
		float speed = data.Values.Number( "projectile_info/start_speed" ) * (!_placing ? 0.7f : _atWall ? 0.1f : 0);
		// Twelve degrees above where he looks
		var turn = Ahead;
		var way = turn.Forward * MathF.Cos( 0.2094395f ) + turn.Up * MathF.Sin( 0.2094395f );
		var from = ThrowingHand;
		Current.Model.Loaded = false;
		Current.Magazine--;
		if ( Current == Carried ) Toss( from, way * speed + _player.Velocity * 0.8f );
		else Launch( data, from, way * speed + (_placing ? Vector3.Zero : _player.Velocity * 0.8f) );
		Fired?.Invoke( data, from, way );
		if ( Current.Magazine <= 0 && Current.Reserve > 0 ) GiveAmmo();
	}

	void EndThrow()
	{
		// Without its mark it goes at the end
		Release();
		_throw = null;
		_blocked = false;
		Current.Model.Loaded = Current.Magazine > 0;
		if ( Current == Carried && Current.Magazine <= 0 ) Thrown();
	}

	/// <summary>Where what he throws is before it leaves the hand.</summary>
	Vector3 ThrowingHand
	{
		get
		{
			bool right = Current.Data.InLeftHand == Current.Data.ProjectileInOtherHand;
			return _mixed.Find( _tags, right ? "r-hand" : "l-hand", out var at ) ? at.Position : WorldPosition + Vector3.Up * 1.3f * M;
		}
	}

	/// <summary>
	/// Sets off the charges he has thrown that have stuck, one every 250 ms (detonate_charges, RM 0x1694728); those still in the air stay.
	/// </summary>
	void Detonate()
	{
		if ( Equipping || Striking || Throwing ) return;
		_mixed.Mixer.Do( "stand fire", 0, true );
		float after = 0;
		foreach ( var thrown in _thrown.ToArray() )
		{
			if ( !thrown.IsValid() || thrown.Weapon.Class != "thrown_charge" || !thrown.Stuck || thrown.Going ) continue;
			thrown.EndIn( after );
			after += 0.25f;
		}
	}

	/// <summary>Strikes with the weapon.</summary>
	/// <param name="which">primary, secondary or tertiary.</param>
	public void Blow( string which )
	{
		if ( Current is null || Equipping || Throwing || _player.Waiting ) return;
		if ( Striking )
		{
			_askedBlow = true;
			return;
		}
		var data = Current.Data;
		// A blow leaves cover, unless it is a melee weapon's that allows cover (human_melee_attack RM 0xAB1D23, Melee_cover_attack_enabled)
		if ( _player.Cover is { InCover: true } cover && !(data.IsMelee && !data.Flag( "disable player cover" )) ) cover.Exit( false );
		if ( data.Class == "thrown_charge" && !Current.Model.Loaded ) which = "secondary";
		var blow = data.BlowFor( (_player.Crouching ? "crouching" : "standing") + which ) ?? data.BlowFor( "standing" + which );
		if ( blow?.Action is not { } id ) return;

		var down = Scene.Trace.Ray( WorldPosition + Vector3.Up * 0.2f * M, WorldPosition + Vector3.Down * 0.4f * M ).IgnoreGameObjectHierarchy( GameObject );
		bool air = !_player.Supported && (_player.Velocity.z > 1 || !down.Run().Hit);
		var goes = _player.Moving.WithZ( 0 );
		bool forward = !air && goes.Length > 2.4f && goes.Normal.Dot( WorldRotation.Forward ) > MathF.Cos( 1 ) && _player.Velocity.WithZ( 0 ).Length > 3.4f;
		var swing = _mixed.Mixer.Do( id, AnimationMixer.HighestLevel, false, air ? "air" : forward ? "forward" : null );
		if ( swing is null ) return;
		EndReload( false );
		StopLoop();
		(_swing, _blow, _airBlow) = (swing, blow, air);
		_struck.Clear();
		_marked = false;
		_lastPoints = null;
		_hits = 0;
		_sweepIn = 0;
		_stopped = _secondDone = _askedBlow = _delayed = _quickTurn = false;
		if ( data.IsMelee ) _ready = 0;
		else SetReady( 5 );
		_blocked = true;
		_blockedWay = blow.KeepsFacing ? WorldRotation.Forward : Rotation.FromYaw( _camera.Heading ).Forward;
		Swung?.Invoke( data, blow );
	}

	/// <summary>Where a blow takes him, in metres a second; null: he goes where he wants.</summary>
	public Vector3? Carry
	{
		get
		{
			if ( _throw is not null && _blocked && _placing ) return Vector3.Zero;
			if ( !_blocked || _airBlow || !Striking ) return null;
			if ( _stopped ) return Vector3.Zero;
			// The clip's whole way is spread over it evenly: Guerrilla goes by each of its frames
			return WorldRotation.Forward * (_swing.Clip.Movement.x / M / _swing.Clip.Length);
		}
	}

	/// <summary>The blow goes on: what it meets on its way is struck, each thing once.</summary>
	void Strike()
	{
		if ( !_mixed.Mixer.IsDoing( _swing ) )
		{
			_blow = null;
			_swing = null;
			_blocked = false;
			if ( _askedBlow ) Blow( "primary" );
			return;
		}
		if ( _stopped )
		{
			// Once he has recoiled, the rest of the swing fades
			if ( Current.Data.Class != "melee_sledgehammer" || !_mixed.Mixer.IsDoing( _recoil ) ) _mixed.Mixer.LetGo( _swing, 12 / 30f );
			if ( _swing.Out > 0 && _swing.OutFor > _swing.Out / 2 ) _blocked = false;
			return;
		}
		if ( _blocked && !_blow.KeepsFacing ) _blockedWay = Rotation.FromYaw( _camera.Heading ).Forward;
		float time = _swing.Time, start = _swing.Notes.TimeOf( "impact start" ), end = _swing.Notes.TimeOf( "impact end" ), second = _swing.Notes.TimeOf( "secondary impact" );
		_sweepIn -= Time.Delta;
		if ( start < 0 || time < start || time > end ) _lastPoints = null;
		else if ( _sweepIn <= 0 ) Sweep();
		if ( _stopped || second < 0 || time < second || _secondDone ) return;
		_secondDone = true;
		SecondPart();
	}

	/// <summary>What strikes: the hammer's head, or the muzzle, or the grip.</summary>
	Vector3[] Points()
	{
		var model = Current.Model;
		var names = model.HasTag( "destruction" ) ? new[] { "destruction", "destruction2" } : new[] { model.HasTag( "muzzle_flash" ) ? "muzzle_flash" : "weapon_handle" };
		var points = new List<Vector3>();
		foreach ( var name in names )
			if ( model.Tag( name, out var at ) ) points.Add( at.Position );
		return points.ToArray();
	}

	/// <summary>What is between here and where it was: each of the world's pieces is struck again, as Guerrilla does at its thirty frames a second.</summary>
	void Sweep()
	{
		_sweepIn = 1 / 30f;
		var points = Points();
		if ( _lastPoints is not null && _lastPoints.Length == points.Length )
			for ( int n = 0; n < points.Length; n++ )
				// Nearest first: what it meets before what stops it is struck, and nothing beyond
				foreach ( var hit in Scene.Trace.Sphere( _blow.Radius * M, _lastPoints[n], points[n] ).IgnoreGameObjectHierarchy( GameObject ).RunAll().OrderBy( x => x.Fraction ) )
				{
					if ( _stopped ) return;
					Struck( hit, (points[n] - _lastPoints[n]).Normal, false );
				}
		_lastPoints = points;
	}

	/// <summary>The blow's second part reaches ahead from the body.</summary>
	void SecondPart()
	{
		if ( _blow.SecondRange <= 0 ) return;
		var from = WorldPosition + Vector3.Up * _blow.SecondHeight * M;
		var way = Rotation.From( _camera.Pitch, WorldRotation.Yaw(), 0 ).Forward;
		var hit = Scene.Trace.Sphere( _blow.Radius * M, from, from + way * _blow.SecondRange * M ).IgnoreGameObjectHierarchy( GameObject ).Run();
		// It leaves the ground alone; what is ground is a guess by how level it is
		if ( hit.Hit && hit.Normal.z < 0.7f ) Struck( hit, way, true );
	}

	void Struck( SceneTraceResult hit, Vector3 way, bool second )
	{
		// The world's buildings have a body and no object
		object thing = hit.GameObject.IsValid() ? hit.GameObject : hit.Body;
		bool held = World?.PieceOf( hit.Shape ) is not null;
		if ( thing is null || !_struck.Add( thing ) && !held ) return;
		// It shakes the camera on what it hits first; that it is only the first is ours
		if ( _hits == 0 ) CameraShakes.Start( Scene, _blow.Shake, 1, hit.HitPosition );
		// The more it has hit the less it does, down to a fifth
		float times = MathX.Lerp( 1, 0.2f, (_hits++ / 100f).Clamp( 0, 1 ) );
		var blow = new WeaponHit( Current.Data, _blow, hit.HitPosition, hit.Normal, way, hit.GameObject, hit.Shape, second, times, By: GameObject );
		var on = OnTo( hit );
		bool through = held ? WorldDamage.Blow( World, blow ) : GoesThrough( hit );
		BodyDamage.Blow( blow );
		VehicleHealth.Blow( blow );
		if ( World is { } world ) PropDamage.Blow( world, blow, WorldRotation.Forward );
		LooseWeapons.Blow( Scene, blow, WorldRotation.Forward, GameObject );
		SwingHit?.Invoke( blow );
		// One effect a blow, and one of what stops it
		if ( !_marked || !through ) Scene.GetSystem<HitEffects>()?.Blow( blow, on );
		_marked = true;
		if ( !through ) StopSwing();
	}

	/// <summary>What it hit counts as.</summary>
	(string Material, string Shape) OnTo( SceneTraceResult hit ) => HitEffects.Struck( World, hit );

	/// <summary>People and what moves let a blow through, the ground and what never breaks don't.</summary>
	static bool GoesThrough( SceneTraceResult hit ) => hit.GameObject.IsValid() && (hit.GameObject.GetComponentInParent<Rigidbody>() is not null || hit.GameObject.GetComponentInParent<SkinnedModelRenderer>() is not null);

	/// <summary>The swing stops where it is, and he recoils from what he struck.</summary>
	void StopSwing()
	{
		if ( _stopped || !Striking ) return;
		_stopped = true;
		_askedBlow = false;
		_mixed.Mixer.Hold( _swing );
		_recoil = _mixed.Mixer.Do( "impact from front", AnimationMixer.HighestLevel );
	}

	/// <summary>Says what weapons do as it happens, for testing.</summary>
	[ConVar( "rfg_weapon_log" )]
	public static bool Tells { get; set; }

	protected override void OnStart()
	{
		ShotHit += hit => { if ( World is { } world ) WorldDamage.Shot( world, hit ); };
		Fired += ( weapon, from, way ) => Say( $"{weapon.Name} fired, spread {Spread.Now:0.00}" );
		ShotHit += hit => Say( $"{hit.Weapon.Name} hit {hit.Object?.Name} at {hit.Place}" );
		DryFired += weapon => Say( $"{weapon.Name} is empty" );
		Reloaded += weapon => Say( $"{weapon.Name} reloaded" );
		Swung += ( weapon, blow ) => Say( $"{weapon.Name}: {blow.Name}" );
		SwingHit += hit => Say( $"{hit.Blow.Name} struck {hit.Object?.Name} at {hit.Place}{(hit.Second ? " (second)" : "")}" );
		ProjectileEnded += ( one, hit ) => Say( $"{one.Weapon.Name} ended at {one.WorldPosition}" );
	}

	static void Say( string text )
	{
		if ( Tells ) Log.Info( text );
	}
}
