namespace RfgMountTest;

/// <summary>
/// A vehicle's hit points, smoke, fire, death and wreck, as Guerrilla's (Re-Mars-tered, RM). It has one pool, vehicles.xtbl's Max_Hitpoints
/// (vehicle_init_damage_areas RM 0xB65660); every hurt goes through <see cref="Take"/> (vehicle_apply_damage 0xBBFC60). It smokes below 30% or 1750, catches
/// fire at 750, burns down and blows up (vehicle_blow_up 0xBB6900), killing who is in it, and its wreck stays until it is far or unseen.
/// </summary>
public sealed class VehicleHealth : Component, Component.ICollisionListener
{
	const float M = VehicleShape.M;

	/// <summary>At or below this it catches fire, and is set to it (vehicle_apply_damage 0xBC05B5, vehicle_catch_fire 0xB8D340).</summary>
	const int FireAt = 750;
	/// <summary>It smokes at or below the larger of this share of its hit points and <see cref="SmokeLeast"/> (vehicle_get_smoke_threshold 0xB7A5E0).</summary>
	const float SmokeShare = 0.3f;
	const int SmokeLeast = 1750;
	/// <summary>
	/// What it loses a second burning: 150 without the player in it, so 5 s; with him 7 s, or 10 s in a tank or walker (vehicle_catch_fire 0xB8D340,
	/// m_fire_damage_rate).
	/// </summary>
	const float BurnsAlone = 150, BurnsWithPlayer = FireAt / 7f, BurnsHeavy = 75;

	/// <summary>tweak_table.xtbl's Damage_multiplier_npc_vehicle: what an NPC, or nothing, does to a vehicle the player isn't in (0xBBFE18).</summary>
	const float NpcTimes = 0.2f;
	/// <summary>tweak_table.xtbl's Vehicle_player_damage_factor: what the player's vehicle takes of all but explosions (0xBBFF80).</summary>
	const float PlayerTimes = 0.5f;
	/// <summary>Vehicle_vs_building_max_damage_per_second: what buildings and debris do to it at most, a second (0xBBFCF0).</summary>
	const float BuildingsMost = 300;
	/// <summary>
	/// tweak_table.xtbl's Collision_damage_multiplier, times the energy of a hit in kilograms and metres a second (havok_collision_calculate_damage 0x80F570),
	/// and Vehicle_collision_damage_threshold, below which a hit does nothing unless the player rams it (havok_collide_vehicle_apply_damage 0x819E3C).
	/// </summary>
	const float CollisionTimes = 0.0004f, CollisionLeast = 20;
	/// <summary>Vehicle_min_ramming_damage_factor and Vehicle_max_ramming_damage_factor: the rammer takes the least, the one rammed up to both (0x81A077).</summary>
	const float RamLeast = 0.75f, RamMost = 4;
	/// <summary>difficulty.xtbl's MENU_PLAYER_VEHICLE_DAMAGE, in its order (0xBBFFBC).</summary>
	const int PlayerVehicleDamage = 12;

	/// <summary>An automobile lying on its side or roof, nearly still, this long catches fire (automobile_do_frame_postsim 0xBA6A68).</summary>
	const float LyingFor = 5;
	/// <summary>
	/// A wreck is looked at after 30 s: it goes if farther than 70 m or out of sight; it always goes after 210 to 240 s; and there are at most 6
	/// (vehicle_post_sim_update_corpse 0xB7A0A0, vehicle_force_corpse_removal 0xB91970).
	/// </summary>
	const float WreckLooked = 30, WreckFar = 70, WreckLeast = 210, WreckMost = 240;
	const int MostWrecks = 6;

	GuerrillaVehicle _vehicle;
	WorldStreamer _world;

	public int Most { get; private set; }
	public int Health { get; private set; }
	public bool Burns { get; private set; }
	public bool Wrecked { get; private set; }
	public float Share => Most > 0 ? (float)Health / Most : 0;
	/// <summary>
	/// It blew up this last second: its own explosion doesn't throw it. Ours: whether Guerrilla's does wasn't read; with it a scout's wreck rose 19 m, and
	/// the hop alone is what throws it.
	/// </summary>
	public bool JustBlewUp => Wrecked && Time.Now - _wreckedAt < 1;

	/// <summary>Who set it on fire, who it is killed by.</summary>
	GameObject _killer;
	/// <summary>It burns with the player in it: nothing else hurts it (m_only_fire_damage). Ours: it isn't taken away again; who does in Guerrilla wasn't read.</summary>
	bool _onlyFire;
	/// <summary>It burns by a nano weapon: unseen, and it goes without an explosion (vehicle_catch_fire 0xB8D340's nano sim fire, vehicle_blow_up's kill_passengers).</summary>
	bool _nano;
	/// <summary>When it is dissolved away by the nano swarm, or null.</summary>
	float? _dissolvedAt;
	float _burnRate, _burnt;
	/// <summary>What buildings may still do to it this second, and when that was.</summary>
	float _buildings = BuildingsMost, _buildingsAt;
	float _lying;
	float _wreckedAt, _lookAt, _goneAt;
	GuerrillaEffect _smoke, _fire, _corpse;
	VehicleParts _parts;

	public static VehicleHealth Of( GameObject thing ) => thing.IsValid() ? (thing.GetComponentInParent<GuerrillaVehicle>() ?? thing.GetComponent<WalkerPart>()?.Vehicle)?.GetComponent<VehicleHealth>() : null;

	protected override void OnStart()
	{
		_vehicle = GetComponent<GuerrillaVehicle>();
		_parts = GetOrAddComponent<VehicleParts>();
		if ( _vehicle?.Data is null ) return;
		Most = Health = (int)_vehicle.Data.Values.Number( "max_hitpoints", _vehicle.Data.Values.Number( "hitpoints", 5000 ) );
	}

	protected override void OnDestroy()
	{
		_smoke?.Stop();
		_fire?.Stop();
		_corpse?.Stop();
	}

	/// <summary>vehicles.xtbl's number, or vehicle_defaults.xtbl's, which the mount merges in.</summary>
	float Scale( string name ) => _vehicle.Data.Values.Number( name, 1 );

	/// <summary>vehicles.xtbl's effect (Effects), or vehicle_defaults.xtbl's; null for none.</summary>
	string Effect( string name, string otherwise )
	{
		var effect = _vehicle.Data.Values.Text( $"effects/{name}" ) ?? otherwise;
		return string.IsNullOrEmpty( effect ) || effect.Equals( "null", StringComparison.OrdinalIgnoreCase ) ? null : effect;
	}

	/// <summary>A tag on its mesh in the world, or where it is.</summary>
	Vector3 Spot( string tag ) => _vehicle.Shape?.Find( tag ) is { } found ? _vehicle.At( found ).Position : _vehicle.WorldPosition;

	Transform EffectPlace( string tag ) => new( Spot( tag ), EffectSystem.Upward( _vehicle.WorldRotation.Up ) );

	/// <summary>Whether the player is in it.</summary>
	bool HoldsPlayer => _vehicle.Driver.IsValid();

	/// <summary>
	/// Hurts it by vehicle_apply_damage's rules (RM 0xBBFC60), in their order, each truncated to whole hit points; what it took. Ours: no one but the player
	/// drives yet, so no vehicle is an enemy's and MENU_ENEMY_VEHICLE_DAMAGE isn't used; buildings' 1.5 on Hard and Insane isn't, as we play at Normal.
	/// </summary>
	/// <param name="from">Who or what did it: null for nothing, as the ground.</param>
	/// <param name="nano">Whether by a nano weapon: one it sets on fire burns unseen.</param>
	/// <param name="at">Where it struck, and how far from there it reaches its parts (<see cref="VehicleParts.Hit"/>), in metres.</param>
	/// <param name="speed">How fast it struck, in metres a second, for a collision.</param>
	public int Take( float amount, DamagedBy by, GameObject from, bool nano = false, Vector3? at = null, float radius = 0, float speed = 0 )
	{
		if ( _vehicle?.Data is null || Most <= 0 || Wrecked || _onlyFire ) return 0;
		if ( _vehicle.Data.Class == "Walker" && by is DamagedBy.Car or DamagedBy.World or DamagedBy.LevelObject ) return 0;
		int damage = (int)amount;
		// Buildings and debris do at most 300 a second (0xBBFCF0)
		if ( by == DamagedBy.LevelObject )
		{
			_buildings = MathF.Min( BuildingsMost, _buildings + (Time.Now - _buildingsAt) * BuildingsMost );
			_buildingsAt = Time.Now;
			damage = (int)MathF.Min( damage, _buildings );
			_buildings -= damage;
		}
		bool player = HoldsPlayer;
		if ( !player && (!from.IsValid() || WorldThing.Of( from ) is { Kind: ThingKind.Person }) ) damage = (int)(damage * NpcTimes);
		if ( by == DamagedBy.Bullet ) damage = (int)(damage * Scale( "bullet_damage_scale" ));
		if ( player && by != DamagedBy.Explosion ) damage = (int)(damage * PlayerTimes);
		if ( player ) damage = (int)(damage * (PeopleTables.Now?.Hard( PlayerVehicleDamage ) ?? 1));
		if ( by == DamagedBy.World ) damage = (int)(damage * Scale( "terrain_damage_scale" ));
		if ( damage <= 0 ) return 0;
		Health -= Math.Min( damage, Health );
		// Its parts within reach take the same (0xBC02E9)
		_parts?.Hit( at ?? _vehicle.Middle, radius, damage, by, speed, nano );
		if ( PlayerWeapons.Tells ) Log.Info( $"{_vehicle.Data.Name} takes {damage} by {by}: {Health} of {Most}" );
		if ( Burns ) return damage;
		if ( Health <= FireAt ) CatchFire( from, nano );
		else if ( Health <= Math.Max( (int)(SmokeShare * Most), SmokeLeast ) && _smoke is null && Effect( "engine_smoke", "veh_smoke_engine" ) is { } smoke )
			_smoke = Scene.GetSystem<EffectSystem>()?.Run( smoke, EffectPlace( "engine" ), goes: true, lasts: float.MaxValue );
		return damage;
	}

	/// <summary>
	/// Ours, by the repair tool with rfg_repair_vehicles (<see cref="PlayerWeapons.RepairsVehicles"/>); Guerrilla's repairs only buildings: it gets so
	/// many hit points back, up to all it has. Once over what it smokes at, its smoke stops and a fire goes out. A wreck isn't mended, nor parts that came off.
	/// </summary>
	public void Mend( float amount )
	{
		if ( _vehicle?.Data is null || Most <= 0 || Wrecked || _dissolvedAt is not null ) return;
		Health = Math.Min( Most, Health + Math.Max( 1, (int)amount ) );
		if ( Health <= Math.Max( (int)(SmokeShare * Most), SmokeLeast ) ) return;
		Burns = _onlyFire = _nano = false;
		_burnt = 0;
		_fire?.Stop();
		_fire = null;
		_smoke?.Stop();
		_smoke = null;
	}

	/// <summary>
	/// It burns (vehicle_catch_fire RM 0xB8D340): set to 750, it loses its fire rate a second until it blows up. Ours: the smoke's amount (expression
	/// variable 8, vehicle_update_smoke_value 0xB8B540) isn't handed to the effect.
	/// </summary>
	void CatchFire( GameObject from, bool nano = false )
	{
		if ( Burns || Wrecked ) return;
		Burns = true;
		Health = FireAt;
		_killer = from;
		_nano = nano;
		bool player = HoldsPlayer;
		_burnRate = !player ? BurnsAlone : _vehicle.Data.IsTank || _vehicle.Data.Class == "Walker" ? BurnsHeavy : BurnsWithPlayer;
		_onlyFire = player;
		_smoke?.Stop();
		_smoke = null;
		if ( !nano && Effect( "engine_fire", "veh_fire_engine" ) is { } fire ) _fire = Scene.GetSystem<EffectSystem>()?.Run( fire, EffectPlace( "engine" ), goes: true, lasts: float.MaxValue );
	}

	protected override void OnUpdate()
	{
		if ( _vehicle?.Data is null || Most <= 0 ) return;
		if ( _dissolvedAt is { } gone && Time.Now >= gone )
		{
			GameObject.Destroy();
			return;
		}
		// A wreck goes even while it waits for ground far off
		if ( Wrecked )
		{
			Linger();
			return;
		}
		if ( _vehicle.Waiting ) return;
		if ( _smoke is not null ) _smoke.Place = EffectPlace( "engine" );
		if ( _fire is not null ) _fire.Place = EffectPlace( "engine" );
		if ( Burns )
		{
			// vehicle_engine_on_fire_do_frame 0xBB7450: whole hit points, the rest kept for the next frame
			_burnt += _burnRate * Time.Delta;
			int lost = (int)_burnt;
			_burnt -= lost;
			Health -= Math.Min( lost, Health );
			if ( Health <= 0 ) BlowUp();
			return;
		}
		// An automobile almost still (under 0.5 m/s) on its side or roof (its up under 0.25) catches fire. Ours: the player and rail patrol conditions
		// weren't all read
		if ( _vehicle.Data.Class == "Automobile" && _vehicle.Velocity.LengthSquared < 0.25f * M * M && _vehicle.WorldRotation.Up.z < 0.25f )
		{
			_lying += Time.Delta;
			if ( _lying >= LyingFor ) CatchFire( null );
		}
		else _lying = 0;
	}

	/// <summary>
	/// It blows up (vehicle_blow_up RM 0xBB6900): who is in it dies, its Explosion goes off at its gas_tank tag, it hops up by its mass times 0.5 to 1
	/// times 9.8 at that place, and its Corpse_Smoke burns on it. Ours: its parts don't come off (component_detach wasn't read), it isn't made heavier
	/// at its corpse's centre of mass nor given 0.5 friction, and it is darkened, for its render flag 8 wasn't read.
	/// </summary>
	void BlowUp()
	{
		Wrecked = true;
		Burns = false;
		_fire?.Stop();
		_fire = null;
		_wreckedAt = Time.Now;
		_lookAt = Time.Now + WreckLooked;
		_goneAt = Time.Now + Game.Random.Float( WreckLeast, WreckMost );
		// vehicle_kill_passengers 0xBB3710: the player dies if still in it. Burnt by a nano weapon it doesn't go off and he lives: Guerrilla only tells NPC
		// passengers it is disabled; ours: he gets out, and it dissolves (Dissolve)
		if ( _vehicle.Driver is { } driver && driver.IsValid() )
		{
			driver.Thrown();
			if ( !_nano ) WorldThing.Of( driver.GameObject )?.Take( new Hurt( 1e9f, DamagedBy.Explosion, _killer, driver.WorldPosition, Vector3.Up ) );
		}
		var at = Spot( "gas_tank" );
		if ( _nano )
		{
			_parts?.BlowUp( true );
			Dissolve();
			return;
		}
		var ahead = _vehicle.WorldRotation.Forward.WithZ( 0 );
		var turn = ahead.LengthSquared > 0.001f ? Rotation.LookAt( ahead.Normal ) : Rotation.Identity;
		_ = Scene.GetSystem<Explosions>()?.Explode( Effect( "explosion", "Vehicle" ), new Transform( at, turn ), _killer );
		// rand_around_dir( UP, 0.8, 1.0 ). Ours: read as between 0.8 and 1 of straight up, any way round
		float up = Game.Random.Float( 0.8f, 1 ), round = Game.Random.Float( 0, MathF.PI * 2 ), aside = MathF.Sqrt( 1 - up * up );
		var way = new Vector3( MathF.Cos( round ) * aside, MathF.Sin( round ) * aside, up );
		var hop = way * _vehicle.Data.Mass * Game.Random.Float( 0.5f, 1 ) * 9.8f;
		_vehicle.Blast( hop, Vector3.Cross( (at - _vehicle.Middle) / M, hop ) );
		if ( Effect( "corpse_smoke", "veh_corpse_fire_a" ) is { } smoke ) _corpse = Scene.GetSystem<EffectSystem>()?.Run( smoke, EffectPlace( "engine" ), goes: true, lasts: float.MaxValue );
		foreach ( var renderer in GetComponentsInChildren<ModelRenderer>() ) renderer.Tint = new Color( 0.25f, 0.25f, 0.25f );
		_parts?.BlowUp( false );
		FewerWrecks();
	}

	/// <summary>It blows up at once: a part flagged so (the fuel tankers' tanks) broke (process_damage_zero_hit_points RM 0xBB7868).</summary>
	public void BlowUpNow()
	{
		if ( Wrecked ) return;
		_fire?.Stop();
		_smoke?.Stop();
		_smoke = null;
		BlowUp();
	}

	/// <summary>
	/// The nano swarm takes it: vehicle::start_nano_rifle_fade_out (RM 0xBB6190) on a dead vehicle fades it out over 2 s (vehicle_fade_out 0xBB637D) and has
	/// who is in it get out. Ours: it isn't drawn dissolving (the nano material effect, 2000 ms), it just goes; and the vehicle byte (+0x350C) that must be
	/// 1 for any of it wasn't read.
	/// </summary>
	/// <param name="at">Where it was struck; Ours: its middle when it burnt out (Guerrilla's vehicle_blow_up hands it the origin).</param>
	public void Dissolve( Vector3? at = null )
	{
		if ( _dissolvedAt is not null ) return;
		MaterialEffects.Apply( GameObject, "reconstructor_shards", 2000, true, at ?? _vehicle?.Middle );
		if ( _vehicle?.Driver is { } driver && driver.IsValid() ) driver.Thrown();
		_dissolvedAt = Time.Now + 2;
	}

	/// <summary>At most 6 wrecks: the oldest go. Ours: Guerrilla's choice of which (by sight and distance) wasn't read.</summary>
	void FewerWrecks()
	{
		var wrecks = new List<VehicleHealth>();
		foreach ( var health in Scene.GetAllComponents<VehicleHealth>() )
			if ( health.Wrecked ) wrecks.Add( health );
		while ( wrecks.Count > MostWrecks )
		{
			var oldest = wrecks[0];
			foreach ( var wreck in wrecks )
				if ( wreck._wreckedAt < oldest._wreckedAt ) oldest = wreck;
			wrecks.Remove( oldest );
			oldest.GameObject.Destroy();
		}
	}

	/// <summary>A wreck goes after 30 s once farther than 70 m or out of sight, else after 210 to 240 s. Ours: it goes at once, without its 1 s fade.</summary>
	void Linger()
	{
		if ( _corpse is not null ) _corpse.Place = EffectPlace( "engine" );
		if ( Time.Now >= _goneAt )
		{
			GameObject.Destroy();
			return;
		}
		if ( Time.Now < _lookAt || Scene.Camera is not { } camera ) return;
		var middle = _vehicle.Middle;
		var screen = camera.PointToScreenNormal( middle, out bool behind );
		bool seen = !behind && screen.x >= 0 && screen.x <= 1 && screen.y >= 0 && screen.y <= 1;
		if ( camera.WorldPosition.Distance( middle ) > WreckFar * M || !seen )
		{
			GameObject.Destroy();
			return;
		}
		_lookAt = Time.Now + Game.Random.Float( 0.5f, 1.5f );
	}

	/// <summary>
	/// A shot hit something: if a vehicle, the weapon's Vehicle_Damage, or Player_Vehicle_Damage with the player in it, by how far it came
	/// (weapons_get_bullet_damage RM 0xBE1AF0); where the table has -1 they are its NPC_Damage and Player_Damage (0xBDF186). Whether it hit one. Ours: every
	/// shot is the player's.
	/// </summary>
	public static bool Shot( WeaponHit hit )
	{
		if ( Of( hit.Object ) is not { } health ) return false;
		var values = hit.Weapon.Values;
		bool player = health.HoldsPlayer;
		string whose = player ? "player_vehicle_damage" : "vehicle_damage", instead = player ? "player_damage" : "npc_damage";
		float near = OrElse( values.Number( $"damage_scaling_min/{whose}", -1 ), values.Number( $"damage_scaling_min/{instead}" ) );
		float far = OrElse( values.Number( $"damage_scaling_max/{whose}", -1 ), values.Number( $"damage_scaling_max/{instead}", near ) );
		float from = values.Number( "damage_scaling_min/threshold" ), to = values.Number( "damage_scaling_max/threshold", from );
		float away = hit.From is { } at ? at.Distance( hit.Place ) / M : from;
		float damage = to > from ? MathX.Lerp( near, far, ((away - from) / (to - from)).Clamp( 0, 1 ) ) : near;
		var shooter = health.Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		// A nano weapon (class 11) dissolves what it leaves dead (vehicle::process_bullet_hit 0xBC28AE)
		bool nano = hit.Weapon.Class == "nano_rifle";
		// Its parts within 0.2 m of where it struck (0x1338680)
		health.Take( damage, DamagedBy.Bullet, shooter?.GameObject, nano, hit.Place, 0.2f );
		// Its look: nanorifle_damage for 2 s from where it struck, counting down (vehicle::start_nano_rifle_fade_out 0xBB6190)
		if ( nano && !health.Wrecked ) MaterialEffects.Apply( health.GameObject, "nanorifle_damage", 2000, true, hit.Place );
		if ( nano && health.Wrecked ) health.Dissolve( hit.Place );
		return true;
	}

	/// <summary>
	/// A blow hit something: if a vehicle, the move's VehicleDamage (human_combat_get_melee_damage RM 0xA09850, the move's +0x44 for a vehicle), less for
	/// each thing it struck before (vehicle::process_melee_hit 0xBC2920). Whether it hit one. Ours: VehicleDamage's default as DefaultDamage; its push,
	/// 10 kg m/s, and the attacker's own scaling of it are left out.
	/// </summary>
	public static bool Blow( WeaponHit hit )
	{
		if ( hit.Blow is null || Of( hit.Object ) is not { } health ) return false;
		var row = hit.Blow.Row;
		float whole = row.Number( "set/damage/defaultdamage", row.Number( "defaultdamage/npcdamage" ) );
		float amount = row.Number( "set/damage/vehicledamage", whole ) * hit.Times;
		var striker = health.Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		health.Take( MathF.Round( amount ), DamagedBy.Melee, striker?.GameObject, false, hit.Place, 0.5f );
		return true;
	}

	/// <summary>The table's -1 is the other.</summary>
	static float OrElse( float value, float otherwise ) => value >= 0 ? value : otherwise;

	/// <summary>
	/// An explosion's damage (explosion_get_damage_and_impulse RM 0x6E76E0): from its vehicle_damage_max at the vehicle's nearest side to vehicle_damage_min at
	/// its crumble radius; times its player_veh_mult with the player in it (vehicle_process_explosion_hit 0xBC2D96).
	/// </summary>
	/// <param name="away">How far its nearest side is, in metres.</param>
	/// <param name="at">Where it went off: its parts within 0.75 of its radius of there are hurt too (explosion_apply_damage 0x6EFAA1).</param>
	public void Blasted( Explosions.Kind kind, float away, GameObject owner, Vector3 at )
	{
		if ( away >= kind.Crumble ) return;
		float damage = MathF.Round( MathX.Lerp( kind.VehicleLeast, kind.VehicleMost, (1 - away / kind.Crumble).Clamp( 0, 1 ) ) );
		if ( HoldsPlayer ) damage = (int)(damage * kind.PlayerVehicleTimes);
		// The nano rifle's swarm is its weapon's: ours, as by the explosion's nano dissolve flag
		bool nano = kind.Flags.Contains( "nano dissolve" );
		Take( damage, DamagedBy.Explosion, owner, nano, at, 0.75f * kind.Radius );
		if ( nano && Wrecked ) Dissolve();
	}

	void ICollisionListener.OnCollisionStart( Collision collision ) => Struck( collision );
	void ICollisionListener.OnCollisionUpdate( Collision collision ) { }
	void ICollisionListener.OnCollisionStop( CollisionStop collision ) { }

	/// <summary>
	/// It hit something (havok_collide_vehicle_apply_damage RM 0x819E10): 0.0004 times the hit's energy, its mass (shared with what it hit, if that moves) times
	/// the speed into each other squared; at least 20, unless the player last drove what hit it; times its Collision_Damage_Scale, and against a vehicle its
	/// Vehicle_Damage_Scale and how much of the push was the other's. Ours: each hit as s&amp;box tells it, not the largest of a step's.
	/// </summary>
	void Struck( Collision collision )
	{
		if ( _vehicle?.Data is null || Wrecked || _vehicle.Waiting ) return;
		var other = collision.Other;
		var them = other.GameObject.IsValid() ? other.GameObject.GetComponentInParent<GuerrillaVehicle>() : null;
		bool moves = other.Body is { BodyType: PhysicsBodyType.Dynamic };
		float mine = _vehicle.Data.Mass, theirs = them?.Data is { } data ? data.Mass : moves ? other.Body.Mass : 0;
		float shared = theirs < 0.001f ? mine : mine * theirs / (mine + theirs);
		float into = MathF.Abs( collision.Contact.NormalSpeed ) / M;
		float damage = CollisionTimes * shared * into * into, raw = damage;
		if ( damage < 1 ) return;
		var driver = Scene.GetAllComponents<VehicleDriver>().FirstOrDefault();
		if ( damage < CollisionLeast && (them is null || driver?.Last != them) ) return;
		_world ??= Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var by = them is not null ? DamagedBy.Car : moves || _world?.PieceOf( other.Shape ) is not null ? DamagedBy.LevelObject : DamagedBy.World;
		damage *= Scale( "collision_damage_scale" );
		if ( them is not null )
		{
			var normal = collision.Contact.Normal;
			float pushed = MathF.Abs( normal.Dot( collision.Self.Body?.Velocity ?? Vector3.Zero ) ) * mine, pushes = MathF.Abs( normal.Dot( them.Velocity ) ) * theirs;
			float share = pushed + pushes > 0 ? pushes / (pushed + pushes) : 0.5f;
			damage *= Scale( "vehicle_damage_scale" ) * (RamLeast + RamMost * share);
		}
		// Its parts within 0.5 m and 0.0075 m for each of the hit's damage before its scales (0x819E10)
		Take( damage, by, by == DamagedBy.World ? null : other.GameObject, false, collision.Contact.Point, 0.5f + 0.0075f * raw, into );
	}
}
