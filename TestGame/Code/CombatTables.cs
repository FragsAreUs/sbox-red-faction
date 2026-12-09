using System.Globalization;
using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// What Guerrilla's people fight by: weapon_firing_patterns.xtbl (bursts and their pauses by range), aim_drift.xtbl (the error people aim with),
/// character.xtbl's AimErrorPct, melee.xtbl's moves and tweak_table.xtbl's perception and attacker limits. Read once, as PeopleTables is.
/// </summary>
public sealed class CombatTables
{
	/// <summary>A firing pattern's point: from this share of the weapon's range on, bursts of so many rounds and pauses of so many seconds.</summary>
	public readonly record struct Point( float Range, float MinBurst, float MaxBurst, float MinPause, float MaxPause );

	/// <summary>One of weapon_firing_patterns.xtbl's (Firing_Pattern).</summary>
	public sealed class Pattern
	{
		public string Name;
		public Point[] Points = Array.Empty<Point>();
		/// <summary>Ammo_Minimums: below this share of a magazine, the range is taken as at least so much.</summary>
		public (float Ammo, float Range)[] AmmoMinimums = Array.Empty<(float, float)>();
		public (float Multiplier, float Adjustment) Flyer = (1, 0), HeavyVehicle = (1, 0), NormalVehicle = (1, 0), Alert = (1, 0), Covering = (1, 0);
	}

	/// <summary>One of aim_drift.xtbl's (Profile): the error box people aim with.</summary>
	public sealed class Drift
	{
		public string Name;
		public float ChangeMin = 2000, ChangeMax = 4000;
		public float Offscreen, Player, MySpeed, TargetSpeed, PlayerInCover;
		public float AcquireTime, AcquirePenalty;
		public float MaxDegrees = 5, GrowRate = 5, DecayRate = 2, PosVertScale = 0.2f, NegVertScale = 1.2f, MaxVertMeters = 1.5f, MinDegrees = 0.4f;
		public float Kneeling = 100, ReturnFire = 100;
	}

	/// <summary>A melee move for people (melee.xtbl, its Male.xtbl anim set): how near, what it does to the player and to others, how hard it throws.</summary>
	public sealed record Melee( string Name, string Anim, float MaxAttackDist, float PlayerDamage, float Damage, float RagdollImpulse );

	public Dictionary<string, Pattern> Patterns { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, Drift> Drifts { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>character.xtbl's AimErrorPct by character name (lower case).</summary>
	public Dictionary<string, float> AimError { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, Melee> Melees { get; } = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>tweak_table.xtbl, AI:Perception: the view, in metres and degrees (whole widths).</summary>
	public float FovLow = 35, FovHigh = 45, FovLowSpotted = 80, FovHighSpotted = 90, FovWidth = 150, FovWidthSpotted = 190, FovHeight = 80, FovHeightSpotted = 140;
	/// <summary>max_npcs_attacking_player_green to _red.</summary>
	public int[] MostAttackers = { 2, 2, 3, 4 };
	public float ObviousWeaponDist = 3, FootstepDist = 10, FriendlyFireThreshold = 75, FriendlyFireExpire = 20;

	static Task<CombatTables> s_read;
	public static Task<CombatTables> Get() => s_read ??= Read();
	public static CombatTables Now => Get() is { IsCompletedSuccessfully: true } read ? read.Result : null;

	static async Task<string> Text( string table )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		return mount?.GetByPath( $"mount://{Edition.Ident}/tables/{table}" ) is { } loader && await loader.GetOrCreate() is string text ? text : "";
	}

	static float N( string text, float otherwise = 0 ) => float.TryParse( text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : otherwise;

	static (float, float) Modifier( string row, string name )
	{
		var at = Table.First( row, name );
		return at.Length == 0 ? (1, 0) : (N( Table.First( at, "Multiplier" ), 1 ), N( Table.First( at, "Adjustment" ) ));
	}

	static async Task<CombatTables> Read()
	{
		var tables = new CombatTables();
		foreach ( var row in Table.Elements( Table.Rows( await Text( "weapon_firing_patterns.xtbl" ) ), "Firing_Pattern" ) )
		{
			var pattern = new Pattern { Name = Table.First( row, "Name" ).Trim() };
			pattern.Points = Table.Elements( Table.First( row, "Control_Points" ), "Control_Point" )
				.Select( x => new Point( N( Table.First( x, "Range_Percent" ) ), N( Table.First( x, "Min_Burst_Size" ), 1 ), N( Table.First( x, "Max_Burst_Size" ), 1 ),
					N( Table.First( x, "Min_Burst_Interval" ), 1 ), N( Table.First( x, "Max_Burst_Interval" ), 1 ) ) )
				.OrderBy( x => x.Range ).ToArray();
			pattern.AmmoMinimums = Table.Elements( Table.First( row, "Ammo_Minimums" ), "Control_Point" )
				.Select( x => (N( Table.First( x, "Ammo_Percent" ) ), N( Table.First( x, "Min_Effective_Range" ) )) ).ToArray();
			pattern.Flyer = Modifier( row, "Flyer_Modifier" );
			pattern.HeavyVehicle = Modifier( row, "Heavy_Vehicle_Modifier" );
			pattern.NormalVehicle = Modifier( row, "Normal_Vehicle_Modifier" );
			pattern.Alert = Modifier( row, "Alert_Modifier" );
			pattern.Covering = Modifier( row, "Covering_Fire_Modifier" );
			if ( pattern.Name.Length > 0 ) tables.Patterns.TryAdd( pattern.Name, pattern );
		}
		foreach ( var row in Table.Elements( Table.Rows( await Text( "aim_drift.xtbl" ) ), "Profile" ) )
		{
			string P( string path ) => path.Split( '/' ).Aggregate( row, ( at, name ) => Table.First( at, name ) );
			var drift = new Drift
			{
				Name = Table.First( row, "Name" ).Trim(),
				ChangeMin = N( P( "DirectionChange/MinTime" ), 2000 ), ChangeMax = N( P( "DirectionChange/MaxTime" ), 4000 ),
				Offscreen = N( P( "Penalties/Offscreen" ) ), Player = N( P( "Penalties/Player" ) ), MySpeed = N( P( "Penalties/MySpeed" ) ),
				TargetSpeed = N( P( "Penalties/TargetSpeed" ) ), PlayerInCover = N( P( "Penalties/Player_in_cover" ) ),
				AcquireTime = N( P( "Acquire/Time" ) ), AcquirePenalty = N( P( "Acquire/Penalty" ) ),
				MaxDegrees = N( P( "Error/MaxDegrees" ), 5 ), GrowRate = N( P( "Error/GrowRate" ), 5 ), DecayRate = N( P( "Error/DecayRate" ), 2 ),
				PosVertScale = N( P( "Error/PosVertScale" ), 0.2f ), NegVertScale = N( P( "Error/NegVertScale" ), 1.2f ), MaxVertMeters = N( P( "Error/MaxVertMeters" ), 1.5f ),
				MinDegrees = N( P( "Error/MinDegrees" ), 0.4f ),
				Kneeling = N( P( "Bonuses/Kneeling" ), 100 ), ReturnFire = N( P( "Bonuses/ReturnFire" ), 100 ),
			};
			if ( drift.Name.Length > 0 ) tables.Drifts.TryAdd( drift.Name, drift );
		}
		foreach ( var row in Table.Elements( Table.Rows( await Text( "character.xtbl" ) ), "Character" ) )
		{
			var plain = Table.Without( Table.Without( Table.Without( row, "Props" ), "Heads" ), "Inventory" );
			string name = Table.First( plain, "Name" ).Trim();
			if ( name.Length > 0 ) tables.AimError.TryAdd( name, N( Table.First( plain, "AimErrorPct" ), 100 ) );
		}
		foreach ( var row in Table.Elements( Table.Rows( await Text( "melee.xtbl" ) ), "MeleeMove" ) )
		{
			string name = Table.First( row, "Name" ).Trim();
			var male = Table.Elements( Table.First( row, "MoveDataList" ), "AnimSet" ).FirstOrDefault( x => Table.First( x, "AnimSetName" ).Trim().Equals( "Male.xtbl", StringComparison.OrdinalIgnoreCase ) );
			if ( name.Length == 0 || male is null ) continue;
			var damage = Table.First( male, "Damage" );
			float all = N( Table.First( damage, "DefaultDamage" ), 10 );
			tables.Melees.TryAdd( name, new Melee( name, Table.First( male, "AttackAnim" ).Trim() is { Length: > 0 } anim ? anim : "melee",
				N( Table.First( Table.First( male, "AI" ), "MaxAttackDist" ), 1.5f ), N( Table.First( damage, "PlayerDamageFromNPC" ), all ),
				N( Table.First( damage, "damage_to_npcs" ), all ), N( Table.First( male, "RagdollImpulse" ) ) ) );
		}
		tables.FovLow = await PlayerWeapons.Tweak( "Ai_fov_length_low", 35 );
		tables.FovHigh = await PlayerWeapons.Tweak( "Ai_fov_length_high", 45 );
		tables.FovLowSpotted = await PlayerWeapons.Tweak( "Ai_fov_length_low_spotted", 80 );
		tables.FovHighSpotted = await PlayerWeapons.Tweak( "Ai_fov_length_high_spotted", 90 );
		tables.FovWidth = await PlayerWeapons.Tweak( "Ai_fov_width", 150 );
		tables.FovWidthSpotted = await PlayerWeapons.Tweak( "Ai_fov_width_spotted", 190 );
		tables.FovHeight = await PlayerWeapons.Tweak( "Ai_fov_height", 80 );
		tables.FovHeightSpotted = await PlayerWeapons.Tweak( "Ai_fov_height_spotted", 140 );
		string[] levels = { "green", "yellow", "orange", "red" };
		for ( int k = 0; k < 4; k++ ) tables.MostAttackers[k] = (int)await PlayerWeapons.Tweak( $"max_npcs_attacking_player_{levels[k]}", tables.MostAttackers[k] );
		tables.ObviousWeaponDist = await PlayerWeapons.Tweak( "Edf_notice_player_with_obvious_weapon_dist", 3 );
		tables.FootstepDist = await PlayerWeapons.Tweak( "Running_player_footstep_sound_dist", 10 );
		tables.FriendlyFireThreshold = await PlayerWeapons.Tweak( "Player_friendly_fire_threshold", 75 );
		tables.FriendlyFireExpire = await PlayerWeapons.Tweak( "Player_friendly_fire_expire_time", 20 );
		return tables;
	}

	/// <summary>A pattern's point at a range share, between the points it lies between (fl_parameter, clamped).</summary>
	public static Point At( Pattern pattern, float range )
	{
		var points = pattern.Points;
		if ( points.Length == 0 ) return new Point( 0, 1, 1, 1, 1 );
		if ( range <= points[0].Range ) return points[0];
		for ( int k = 1; k < points.Length; k++ )
		{
			if ( range > points[k].Range ) continue;
			var (a, b) = (points[k - 1], points[k]);
			float t = b.Range > a.Range ? (range - a.Range) / (b.Range - a.Range) : 1;
			return new Point( range, MathX.Lerp( a.MinBurst, b.MinBurst, t ), MathX.Lerp( a.MaxBurst, b.MaxBurst, t ), MathX.Lerp( a.MinPause, b.MinPause, t ), MathX.Lerp( a.MaxPause, b.MaxPause, t ) );
		}
		return points[^1];
	}

	/// <summary>The least range share a magazine this full fires at (get_min_effective_range): 0 above the first point, the last's below the last.</summary>
	public static float AmmoMinimum( Pattern pattern, float full )
	{
		var points = pattern.AmmoMinimums;
		if ( points.Length == 0 || full >= points[0].Ammo ) return 0;
		for ( int k = 1; k < points.Length; k++ )
		{
			if ( full < points[k].Ammo ) continue;
			var (a, b) = (points[k - 1], points[k]);
			float t = a.Ammo > b.Ammo ? (a.Ammo - full) / (a.Ammo - b.Ammo) : 1;
			return MathX.Lerp( a.Range, b.Range, t );
		}
		return points[^1].Range;
	}
}
