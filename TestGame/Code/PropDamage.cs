using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's props that break: level_objects.xtbl's hit points on what the zones place as general_mover, loose or held fixed (what is built, rfg_mover,
/// breaks by its pieces instead). general_mover::apply_damage (Re-Mars-tered 0xA8ACF0) takes the damage off: one that dies with a death explosion burns for
/// its Prefix_Effects' time and then goes off (setup_prefix_effect 0xA5EC30, process_prefix_effect 0xA380E0, do_frame_pre_sim 0xA8A950); one without
/// plays its Death_Effect and goes. Its Dislodge_Hitpoints, once gone, knock one held fixed loose.
/// </summary>
public sealed class PropDamage : GameObjectSystem<PropDamage>
{
	const float M = 39.37f;

	/// <summary>One of level_objects.xtbl's.</summary>
	/// <param name="Damaged">What damages it, a bit for each of DamagedBy from Car (1) on: level_object_inst_properties::apply_damage (0xA36CC0) asks its bits 0 to 4.</param>
	/// <param name="Dislodged">What knocks it loose, the same: bits 5 to 9.</param>
	/// <param name="Burning">The effects it has while it burns, and whether each goes on until then.</param>
	/// <param name="BurnLeast">How long it burns, in seconds: from this to BurnMost (int_rand_range in setup_prefix_effect). 0: it goes off at once.</param>
	/// <param name="BurnHealth">The hit points it has again while it burns (Prefix_Hitpoints): killed again it goes off at once.</param>
	public sealed record LevelObject( int Health, int Dislodge, int Damaged, int Dislodged, string Explosion, string DeathEffect, (string Name, bool Looping)[] Burning,
		float BurnLeast, float BurnMost, int BurnHealth );

	/// <summary>One that has been struck, by what the zone has it as.</summary>
	sealed class Life
	{
		public LevelObject Kind;
		public int Health, Dislodge;
		/// <summary>The PushedProp or WorldBuilding it is now.</summary>
		public object Holder;
		public Transform Place;
		public bool Burns, Gone;
		public float GoesAt = float.MaxValue;
		public GameObject Killer;
		public readonly List<GuerrillaEffect> Burning = new();
	}

	readonly Dictionary<ZoneData.Thing, Life> _lives = new();

	static Task<Dictionary<string, LevelObject>> s_kinds;

	public PropDamage( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 5, Update, "Guerrilla's props breaking" );
	}

	/// <summary>Reads them again: they are another edition's.</summary>
	public static void Forget() => s_kinds = null;

	/// <summary>Whether a prop goes off when it dies (level_objects.xtbl's Death_Explosion), as a barrel does: the player's cover rays don't count it.</summary>
	public static bool Explodes( ZoneData.Thing thing ) => Kinds?.GetValueOrDefault( thing.Kind ?? "" ) is { Explosion.Length: > 0 };

	static Dictionary<string, LevelObject> Kinds => (s_kinds ??= Read()) is { IsCompletedSuccessfully: true } read ? read.Result : null;

	static async Task<Dictionary<string, LevelObject>> Read()
	{
		var kinds = new Dictionary<string, LevelObject>();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/tables/level_objects.xtbl" ) is not { } loader || await loader.GetOrCreate() is not string text ) return kinds;
		foreach ( var row in Table.Elements( Table.Rows( text ), "Level_Object" ) )
		{
			var name = Table.First( row, "Name" ).Trim().ToLowerInvariant();
			// Its script points have hit points and effects of their own
			var own = Regex.Replace( Table.First( row, "Non_Destroyable_Attributes" ), "<Script_Point_Effects>.*?</Script_Point_Effects>", "", RegexOptions.Singleline );
			int health = (int)Number( own, "Hitpoints" );
			if ( name.Length == 0 || health <= 0 ) continue;
			// Ours: the table says only of bullets and of other objects; cars, explosions and blows always count
			bool Is( string field ) => !Table.First( own, field ).Trim().Equals( "false", StringComparison.OrdinalIgnoreCase );
			int damaged = 0b10011 | (Is( "Damaged_by_bullets" ) ? 0b100 : 0) | (Is( "Affected_by_objects" ) ? 0b1000 : 0);
			int dislodged = 0b11011 | (Is( "Dislodged_by_bullets" ) ? 0b100 : 0);
			var prefix = Table.First( own, "Prefix_Effects" );
			var burning = Table.Elements( Table.First( prefix, "Effects" ), "Effect" )
				.Select( x => (Table.First( x, "Effect_Name" ).Trim(), Table.First( x, "Looping" ).Trim().Equals( "true", StringComparison.OrdinalIgnoreCase )) )
				.Where( x => x.Item1.Length > 0 ).ToArray();
			kinds.TryAdd( name, new LevelObject( health, (int)Number( own, "Dislodge_Hitpoints" ), damaged, dislodged, Table.First( Table.First( own, "DeathExplosionList" ), "Death_Explosion" ).Trim(),
				Table.First( own, "Death_Effect" ).Trim(), burning, Number( prefix, "Min_Duration" ), Number( prefix, "Max_Duration" ), (int)Number( own, "Prefix_Hitpoints" ) ) );
		}
		return kinds;
	}

	static float Number( string row, string field ) =>
		float.TryParse( Table.First( row, field ), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value ) ? value : 0;

	/// <summary>The prop something is part of: a loose one, or the pieces of one held fixed.</summary>
	static (object Holder, ZoneData.Thing Thing)? PropOf( WorldStreamer world, GameObject thing, PhysicsShape shape )
	{
		if ( thing.IsValid() && thing.GetComponentInParent<PushedProp>() is { } loose ) return (loose, loose.Thing);
		if ( world.PieceOf( shape ) is { } held && held.Building.Thing.Prop is not null ) return (held.Building, held.Building.Thing);
		return null;
	}

	/// <summary>Where it is, its middle.</summary>
	static Transform? PlaceOf( object holder ) => holder switch
	{
		PushedProp loose when loose.IsValid() => new Transform( loose.GameObject.GetBounds().Center, loose.WorldRotation ),
		WorldBuilding building => new Transform( building.Box.Center, building.Place.Rotation ),
		_ => null
	};

	/// <summary>
	/// How hard a shot pushes what moves, times its damage: Guerrilla's Bullet_movable_scalar (0x1694534), 0.3, which object_mover::process_bullet_hit
	/// (0xAA2610) uses. Guerrilla lets it be changed while testing, so this does too.
	/// </summary>
	[ConVar( "rfg_bullet_push" )]
	public static float ShotPush { get; set; } = 0.3f;

	/// <summary>
	/// A shot hit something: whether it was a prop. It takes the shot's damage to people, and one that moves is pushed into where it was hit by that times
	/// ShotPush, in kilogram metres a second. What flies does its damage by its explosion.
	/// </summary>
	public static bool Shot( WorldStreamer world, WeaponHit hit )
	{
		if ( PropOf( world, hit.Object, hit.Shape ) is not { } prop ) return false;
		if ( hit.Weapon.HasProjectile || hit.Weapon.IsThrown ) return true;
		float damage = BodyDamage.ShotDamage( hit, false );
		var props = world.Scene.GetSystem<PropDamage>();
		props?.Damage( world, prop.Holder, prop.Thing, damage, DamagedBy.Bullet, null );
		Push( props?.HolderOf( prop.Thing ) ?? prop.Holder, hit.Place, -hit.Normal * damage * ShotPush, "shot" );
		return true;
	}

	/// <summary>
	/// A blow hit something: a prop takes its damage to what is built (human_combat_get_melee_damage 0xA09850, structuredamage), and one that moves is
	/// pushed where it was struck by the way of the blow and the striker's forward times AwayImpulseScale, times ImpactForce, in kilogram metres a second
	/// (human_combat_unified_melee_hit 0xAD13B0, object_mover::process_melee_hit 0xA139C0).
	/// </summary>
	/// <param name="facing">The striker's forward.</param>
	public static void Blow( WorldStreamer world, WeaponHit hit, Vector3 facing )
	{
		if ( PropOf( world, hit.Object, hit.Shape ) is not { } prop ) return;
		var row = hit.Blow.Row;
		float damage = row.Number( "set/damage/structuredamage", row.Number( "set/damage/defaultdamage", row.Number( "defaultdamage/playerdamage" ) ) ) * hit.Times;
		var props = world.Scene.GetSystem<PropDamage>();
		props?.Damage( world, prop.Holder, prop.Thing, damage, DamagedBy.Melee, null );
		// Ours: the way of the blow is the way he swings; Guerrilla turns the move's HitDirection by him
		float force = row.Number( "set/impactforce", row.Number( "impactforce" ) ), away = row.Number( "set/awayimpulsescale", row.Number( "awayimpulsescale" ) );
		Push( props?.HolderOf( prop.Thing ) ?? prop.Holder, hit.Place, (hit.Way + facing * away) * force, "blow" );
	}

	/// <summary>Pushes a prop that moves where it was struck, in kilogram metres a second; one held fixed doesn't move.</summary>
	static void Push( object holder, Vector3 place, Vector3 impulse, string by )
	{
		var body = holder is PushedProp loose && loose.IsValid() ? loose.GetComponent<Rigidbody>() : null;
		if ( PlayerWeapons.Tells ) Log.Info( $"{by} on {(holder as PushedProp)?.Kind ?? (holder as WorldBuilding)?.Kind}: {impulse.Length:0} kg m/s{(body is null ? ", held fixed" : "")}" );
		body?.ApplyImpulseAt( place, impulse * M );
	}

	/// <summary>
	/// An explosion damages the props within its crumble radius: vehicle_damage_max at its middle down to vehicle_damage_min at the edge, by how far the nearest
	/// of each is (explosion_get_damage_and_impulse 0x6E76E0).
	/// </summary>
	public static void Explode( Scene scene, Vector3 at, Explosions.Kind kind, GameObject owner )
	{
		if ( scene.GetSystem<PropDamage>() is not { } props || scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world ) return;
		var struck = new List<(object Holder, ZoneData.Thing Thing, float Away)>();
		foreach ( var loose in scene.GetAllComponents<PushedProp>() )
			struck.Add( (loose, loose.Thing, loose.GameObject.GetBounds().ClosestPoint( at ).Distance( at ) / M) );
		foreach ( var (building, _) in world.BuildingsNear( at, kind.Crumble * M ) )
			if ( building.Thing.Prop is not null ) struck.Add( (building, building.Thing, building.Box.ClosestPoint( at ).Distance( at ) / M) );
		foreach ( var (holder, thing, away) in struck )
		{
			if ( away > kind.Crumble ) continue;
			float damage = MathX.Lerp( kind.VehicleMost, kind.VehicleLeast, kind.Crumble > 0 ? away / kind.Crumble : 0 );
			props.Damage( world, holder, thing, MathF.Round( damage ), DamagedBy.Explosion, owner );
		}
	}

	/// <summary>
	/// A vehicle ran into a prop held fixed, with so much damage: it takes that as a car's. Guerrilla's vehicle goes on through one that cars knock loose
	/// (its flags' bit 0x20) whose Dislodge_Hitpoints, above 0, are no more than that: it drops the contact (havok_collide_vehicle_immediate, Re-Mars-tered
	/// 0x824780, on level_object_inst_properties +0x28). Null if it wasn't a prop held fixed; otherwise whether it goes through.
	/// </summary>
	public static bool? Rammed( WorldStreamer world, PhysicsShape shape, float damage, GameObject from )
	{
		if ( world.PieceOf( shape ) is not { } held || held.Building.Thing.Prop is null ) return null;
		var thing = held.Building.Thing;
		if ( world.Scene.GetSystem<PropDamage>() is not { } props ) return false;
		var life = props._lives.GetValueOrDefault( thing );
		var kind = life?.Kind ?? Kinds?.GetValueOrDefault( thing.Kind ?? "" );
		if ( kind is null ) return false;
		int dislodge = life?.Dislodge ?? kind.Dislodge;
		bool through = (kind.Dislodged & 1) != 0 && dislodge > 0 && dislodge <= (int)damage;
		props.Damage( world, held.Building, thing, damage, DamagedBy.Car, from );
		return through;
	}

	/// <summary>What a prop that was struck is now: knocked loose, the PushedProp.</summary>
	object HolderOf( ZoneData.Thing thing ) => _lives.GetValueOrDefault( thing )?.Holder;

	/// <summary>
	/// Takes damage off a prop (general_mover::apply_damage). One knocked loose moves at once, so what knocked it loose pushes it: Guerrilla
	/// pushes a prop after its damage (object_mover_process_explosion_hit 0xAA2770, object_mover::process_bullet_hit 0xAA2610).
	/// </summary>
	public void Damage( WorldStreamer world, object holder, ZoneData.Thing thing, float amount, DamagedBy by, GameObject from )
	{
		if ( by < DamagedBy.Car || by > DamagedBy.Melee ) return;
		if ( !_lives.TryGetValue( thing, out var life ) )
		{
			if ( Kinds?.GetValueOrDefault( thing.Kind ?? "" ) is not { } kind ) return;
			_lives[thing] = life = new Life { Kind = kind, Health = kind.Health, Dislodge = kind.Dislodge };
		}
		if ( life.Gone ) return;
		life.Holder = holder;
		if ( PlaceOf( holder ) is { } place ) life.Place = place;
		// What has none left already takes no more
		bool wasDead = life.Health <= 0, wasHeld = life.Dislodge > 0;
		int damage = (int)amount, bit = 1 << ((int)by - 1);
		if ( (life.Kind.Damaged & bit) != 0 ) life.Health -= Math.Min( damage, life.Health );
		if ( (life.Kind.Dislodged & bit) != 0 ) life.Dislodge -= Math.Min( damage, life.Dislodge );
		if ( !wasDead && life.Health <= 0 ) Dies( life, from );
		if ( wasHeld && life.Dislodge <= 0 && holder is WorldBuilding building ) world.Loosen( building, true );
	}

	void Dies( Life life, GameObject from )
	{
		var kind = life.Kind;
		life.Killer = from;
		if ( kind.Explosion.Length == 0 )
		{
			// Ours: Guerrilla shows its chunk's destroyed state, if it has one; that isn't read, so it goes as one without
			if ( kind.DeathEffect.Length > 0 ) Scene.GetSystem<EffectSystem>()?.Run( kind.DeathEffect, life.Place );
			Take( life );
			return;
		}
		// Burning it is killed again: it goes off at once
		if ( life.Burns )
		{
			life.GoesAt = Time.Now;
			return;
		}
		life.Burns = true;
		if ( kind.BurnLeast <= 0 )
		{
			life.GoesAt = Time.Now;
			return;
		}
		life.GoesAt = Time.Now + Game.Random.Float( kind.BurnLeast, MathF.Max( kind.BurnLeast, kind.BurnMost ) );
		life.Health = kind.BurnHealth;
		// Ours: the effects are at its middle; Guerrilla puts them at a place of its chunk named for them, if it has one
		foreach ( var (name, _) in kind.Burning )
			if ( Scene.GetSystem<EffectSystem>()?.Run( name, life.Place ) is { } effect ) life.Burning.Add( effect );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying || _lives.Count == 0 ) return;
		foreach ( var life in _lives.Values.ToList() )
		{
			if ( life.Gone || !life.Burns ) continue;
			// What burns goes with it
			if ( PlaceOf( life.Holder ) is { } place ) life.Place = place;
			foreach ( var effect in life.Burning ) effect.Place = life.Place;
			if ( Time.Now < life.GoesAt ) continue;
			foreach ( var effect in life.Burning ) effect.Stop();
			life.Burning.Clear();
			_ = Scene.GetSystem<Explosions>()?.Explode( life.Kind.Explosion, life.Place, life.Killer );
			// Ours: what went off goes; its explosion's effects show it breaking
			Take( life );
		}
	}

	void Take( Life life )
	{
		life.Gone = true;
		life.Burns = false;
		if ( Scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world ) return;
		if ( life.Holder is PushedProp loose && loose.IsValid() ) world.Take( loose.GameObject );
		else if ( life.Holder is WorldBuilding building ) world.Take( building );
	}

	/// <summary>A prop that was knocked loose is the PushedProp from now on.</summary>
	public void Moved( PushedProp loose )
	{
		if ( _lives.TryGetValue( loose.Thing, out var life ) ) life.Holder = loose;
	}
}
