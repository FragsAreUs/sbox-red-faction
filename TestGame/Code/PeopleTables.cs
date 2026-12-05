using System.Globalization;
using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>What Guerrilla's tables say of people: who they are, how squads are made of them, and the difficulty's numbers.</summary>
public sealed class PeopleTables
{
	/// <summary>One of character.xtbl's.</summary>
	/// <param name="Name">In lower case: its model is mount://rfg/characters/&lt;name&gt;.vmdl.</param>
	/// <param name="Weapon">What it holds (Equip_Item_Name), or null.</param>
	public sealed record Character( string Name, string Team, float Health, string Weapon, string[] Personas );

	/// <summary>One a squad of a team may be made of, by its weight (squad_progression.xtbl).</summary>
	public sealed record Member( string Character, string Weapon, float Weight );

	public Dictionary<string, Character> Characters { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>squads.xtbl: each one's team and how many.</summary>
	public Dictionary<string, (string Team, int Count)> Squads { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>squad_progression.xtbl at its first level, by team.</summary>
	public Dictionary<string, List<Member>> Progression { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>spawn_group_human.xtbl: who of a group may come.</summary>
	public Dictionary<string, List<string>> Groups { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>ambient_spawn_info.xtbl: a zone's group of people.</summary>
	public Dictionary<string, string> Ambient { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>spawn_parameters.xtbl: how near the player a team's squads may come, in metres.</summary>
	public Dictionary<string, float> Nearest { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>difficulty.xtbl's items in their order (Guerrilla's enum difficulty_items), at Medium: the campaign's Normal.</summary>
	public float[] Difficulty { get; private set; } = Array.Empty<float>();
	/// <summary>upgrades.xtbl's first level of player_armor, what is had before any is bought.</summary>
	public float ArmorLevel { get; private set; }
	/// <summary>tweak_table.xtbl's falls, in metres a second.</summary>
	public float PlayerSafeFall { get; private set; } = 12;
	public float PlayerFatalFall { get; private set; } = 24;
	public float NpcSafeFall { get; private set; } = 8;
	public float NpcFatalFall { get; private set; } = 14;

	public float Hard( int item ) => item < Difficulty.Length ? Difficulty[item] : 1;

	/// <summary>The difficulty's items that are used.</summary>
	public const int EnemyDamage = 0, PlayerDamage = 7, RegenDelay = 8, RegenRate = 9, DeathBuffer = 14, ExplosionDamage = 15, Falling = 17;

	static Task<PeopleTables> s_tables;
	static string s_edition;

	public static Task<PeopleTables> Get()
	{
		if ( s_edition != Edition.Ident || s_tables is null || s_tables.IsFaulted )
		{
			s_edition = Edition.Ident;
			s_tables = Read();
		}
		return s_tables;
	}

	/// <summary>Null while they are read.</summary>
	public static PeopleTables Now => Get() is { IsCompletedSuccessfully: true } read ? read.Result : null;

	static async Task<string> Text( string table )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		return mount?.GetByPath( $"mount://{Edition.Ident}/tables/{table}" ) is { } loader && await loader.GetOrCreate() is string text ? text : "";
	}

	static float Number( string text, float otherwise = 0 ) => float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : otherwise;

	static async Task<PeopleTables> Read()
	{
		var tables = new PeopleTables();
		foreach ( var row in Table.Elements( Table.Rows( await Text( "character.xtbl" ) ), "Character" ) )
		{
			var plain = Table.Without( Table.Without( Table.Without( row, "Props" ), "Heads" ), "Inventory" );
			string name = Table.First( plain, "Name" ).Trim().ToLowerInvariant();
			if ( name.Length == 0 ) continue;
			var personas = Table.Elements( Table.First( row, "Personas" ), "Persona" ).Select( x => x.Trim().ToLowerInvariant() ).ToArray();
			string weapon = Table.First( plain, "Equip_Item_Name" ).Trim();
			tables.Characters.TryAdd( name, new Character( name, Table.First( plain, "Team" ).Trim(), Number( Table.First( plain, "max_hit_points" ), 100 ), weapon.Length > 0 ? weapon.ToLowerInvariant() : null, personas ) );
		}
		foreach ( var row in Table.Elements( Table.Rows( await Text( "squads.xtbl" ) ), "Squads" ) )
			tables.Squads.TryAdd( Table.First( row, "Name" ).Trim(), (Table.First( row, "team_name" ).Trim(), (int)Number( Table.First( row, "member_count" ), 1 )) );
		var loadouts = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var row in Table.Elements( Table.Rows( await Text( "squad_loadout.xtbl" ) ), "squad_loadout" ) )
			loadouts.TryAdd( Table.First( row, "Name" ).Trim(), Table.First( row, "weapon_type" ).Trim().ToLowerInvariant() );
		foreach ( var row in Table.Elements( Table.Rows( await Text( "squad_progression.xtbl" ) ), "squad_progression" ) )
		{
			string team = Table.First( row, "Team" ).Trim();
			// The first set of a team's is its own: "Primary EDF" before "Reinforcement EDF"
			if ( tables.Progression.ContainsKey( team ) ) continue;
			tables.Progression[team] = Table.Elements( Table.First( row, "squad_level_1" ), "squad_property" )
				.Select( x => new Member( Table.First( x, "human_type" ).Trim().ToLowerInvariant(), loadouts.GetValueOrDefault( Table.First( x, "weapon_type" ).Trim() ), Number( Table.First( x, "spawn_weight" ) ) ) )
				.Where( x => x.Weight > 0 ).ToList();
		}
		foreach ( var row in Table.Elements( Table.Rows( await Text( "spawn_group_human.xtbl" ) ), "spawn_group_human" ) )
			tables.Groups.TryAdd( Table.First( row, "Name" ).Trim(), Table.Elements( Table.First( row, "human_list" ), "human_type" ).Select( x => x.Trim().ToLowerInvariant() ).ToList() );
		foreach ( var row in Table.Elements( Table.Rows( await Text( "ambient_spawn_info.xtbl" ) ), "ambient_spawn_info" ) )
			tables.Ambient.TryAdd( Table.First( row, "Name" ).Trim(), Table.First( row, "npc_spawn_group" ).Trim() );
		foreach ( var row in Table.Elements( Table.Rows( await Text( "spawn_parameters.xtbl" ) ), "SpawnParameters" ) )
			tables.Nearest.TryAdd( Table.First( row, "Name" ).Trim(), Number( Table.First( row, "MinSpawnDistance" ), 100 ) );
		tables.Difficulty = Table.Elements( Table.First( Table.Rows( await Text( "difficulty.xtbl" ) ), "Difficulty_Items" ), "Item" )
			.Select( x => Number( Table.First( x, "Medium" ), 1 ) ).ToArray();
		tables.ArmorLevel = await PlayerWeapons.Upgrade( "player_armor", 0 );
		tables.PlayerSafeFall = await PlayerWeapons.Tweak( "Player_safe_fall_speed", 12 );
		tables.PlayerFatalFall = await PlayerWeapons.Tweak( "Player_fatal_fall_speed", 24 );
		tables.NpcSafeFall = await PlayerWeapons.Tweak( "Npc_safe_fall_speed", 8 );
		tables.NpcFatalFall = await PlayerWeapons.Tweak( "Npc_fatal_fall_speed", 14 );
		return tables;
	}
}
