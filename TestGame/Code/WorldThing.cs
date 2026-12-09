namespace RfgMountTest;

/// <summary>What hurt something: Guerrilla's damaged_by_types, in its order.</summary>
public enum DamagedBy { None, Car, Explosion, Bullet, LevelObject, Melee, World, Radiation }

/// <summary>What kind of thing in the world it is.</summary>
public enum ThingKind { Player, Person, Prop, Piece, Vehicle }

/// <summary>Something hurts it.</summary>
/// <param name="Amount">Hit points, before the thing's own rules.</param>
/// <param name="From">Who or what did it, if anyone.</param>
/// <param name="Place">Where it was struck.</param>
/// <param name="Way">Which way the blow went.</param>
/// <param name="Weapon">With what, if a weapon.</param>
/// <param name="Push">How hard what struck pushes it, in kilogram metres a second; for an explosion how fast it throws it, in metres a second.</param>
public sealed record Hurt( float Amount, DamagedBy By, GameObject From, Vector3 Place, Vector3 Way, WeaponData Weapon = null, float Push = 0 );

/// <summary>
/// A thing in Guerrilla's world that can be hurt and killed: its kind, hit points and owner. The player and people have one; props, building pieces and
/// vehicles keep their own for now. Hurting it follows Guerrilla's human_damage (Re-Mars-tered 0xACED70), healing its human_restore_health (0xA2DF50).
/// </summary>
public sealed class WorldThing : Component
{
	public ThingKind Kind { get; set; }
	/// <summary>character.xtbl's max_hit_points.</summary>
	public float MostHealth { get; set; } = 100;
	public float Health { get; set; } = 100;
	/// <summary>Its team (character.xtbl), for whom it counts as an enemy of.</summary>
	public string Team { get; set; }
	public bool Dead => Health <= 0;
	public float Share => MostHealth > 0 ? (Health / MostHealth).Clamp( 0, 1 ) : 0;
	/// <summary>The last that hurt it.</summary>
	public Hurt Last { get; private set; }

	/// <summary>It was hurt and lives; it died.</summary>
	public Action<WorldThing, Hurt> Hurted { get; set; }
	public Action<WorldThing, Hurt> Died { get; set; }
	/// <summary>Anything died, with what killed it (Hurt.From: the killer, or what it was in): Guerrilla's human_died, for the rules of the world round it.</summary>
	public static event Action<WorldThing, Hurt> Killed;

	/// <summary>When it begins to heal (Time.Now), or null when it isn't waiting to.</summary>
	float? _healAt;
	/// <summary>Whether the player has been saved from dying since he last began to heal (human flag 0x4000000).</summary>
	bool _saved;

	public static WorldThing Of( GameObject thing ) => thing.IsValid() ? thing.GetComponentInParent<WorldThing>( true ) : null;

	/// <summary>Whether it is on the player's side: Guerrilla's local_player_is_friendly, by team.</summary>
	public bool Friendly => Kind == ThingKind.Player || string.Equals( Team, "Guerilla", StringComparison.OrdinalIgnoreCase );

	/// <summary>Takes a hurt; what it took.</summary>
	public float Take( Hurt hurt )
	{
		if ( Dead ) return 0;
		var tables = PeopleTables.Now;
		float amount = hurt.Amount;
		// The player in cover takes less of a shot from beyond the wall (PlayerCover.ShotShare)
		if ( Kind == ThingKind.Player && hurt.By == DamagedBy.Bullet && GetComponent<PlayerCover>() is { } cover ) amount *= cover.ShotShare( hurt );
		if ( amount > 0 && hurt.By != DamagedBy.Radiation && tables is not null )
		{
			// The player takes the difficulty's share and less with armour; the player's enemies theirs
			if ( Kind == ThingKind.Player ) amount *= tables.Hard( PeopleTables.PlayerDamage ) * Armor( tables.ArmorLevel );
			else if ( !Friendly ) amount *= tables.Hard( PeopleTables.EnemyDamage );
		}
		Health -= amount;
		Last = hurt;
		// Once until he heals again a blow that would kill him leaves him 1 to 20, unless it took him far below: then he is knocked down too
		if ( Kind == ThingKind.Player && !_saved && hurt.By is >= DamagedBy.Car and <= DamagedBy.Melee && Health <= -1 && Health >= -600 * (tables?.Hard( PeopleTables.DeathBuffer ) ?? 1) )
		{
			_saved = true;
			float left = Game.Random.Int( 1, 20 );
			if ( Health < -150 ) GetComponent<GuerrillaPlayer>()?.KnockDown( hurt );
			Health = left;
		}
		Health = MathF.Max( 0, Health );
		// Healing waits: the player 5.5 s by the difficulty, others 2.5 s (human_health_damage_register 0xA2DEE0)
		_healAt = Time.Now + (Kind == ThingKind.Player ? 5.5f * (tables?.Hard( PeopleTables.RegenDelay ) ?? 1) : 2.5f);
		if ( Dead )
		{
			Died?.Invoke( this, hurt );
			Killed?.Invoke( this, hurt );
		}
		else Hurted?.Invoke( this, hurt );
		return amount;
	}

	/// <summary>upgrade_get_player_armor (0x776280): bought levels 1 and 2 take 0.8 and 0.625 of it.</summary>
	static float Armor( float level ) => level >= 2 ? 0.625f : level >= 1 ? 0.8f : 1;

	/// <summary>All of it back, as after coming back to life.</summary>
	public void Heal()
	{
		Health = MostHealth;
		_healAt = null;
		_saved = false;
	}

	protected override void OnUpdate()
	{
		// Only the player (and his squad, none yet) heals by itself
		if ( Kind != ThingKind.Player || Dead || Health >= MostHealth ) return;
		if ( _healAt is { } at && Time.Now < at ) return;
		_saved = false;
		// 80 hit points a second, times the difficulty's rate
		Health = MathF.Min( MostHealth, Health + 80 * (PeopleTables.Now?.Hard( PeopleTables.RegenRate ) ?? 1) * Time.Delta );
		if ( Health >= MostHealth ) _healAt = null;
	}

	/// <summary>"rfg_hurt 100" hurts the player by so many hit points; "rfg_hurt -1" kills him.</summary>
	[ConCmd( "rfg_hurt" )]
	public static void HurtPlayer( float amount = 100 )
	{
		foreach ( var thing in Game.ActiveScene?.GetAllComponents<WorldThing>().Where( x => x.Kind == ThingKind.Player ).ToList() ?? new() )
			thing.Take( new Hurt( amount < 0 ? thing.Health * 100 : amount, DamagedBy.None, null, thing.WorldPosition, Vector3.Down ) );
	}
}
