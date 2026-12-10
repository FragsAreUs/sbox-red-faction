using System.Globalization;
using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's districts, with their civilians' morale and the EDF's control (Re-Mars-tered, "RM"; the research is in the shared notes'
/// morale-research.md). The districts are terr01's of territories.xtbl, in its order after the "Default" (control 0 of 0, morale 0 of 1000), which
/// object_district_preload_default_district (RM 0x775030) makes first; each lists its zones as "CCRR", and District_map[RR × 16 + CC] names the
/// district of each (get_grid_id RM 0x91BD90, district::set_gid_list RM 0x78F140). A place is in the zone (int)((x + 4088) / 511),
/// (int)((4088 − z) / 511) in Guerrilla's metres (rfg_zonex_get_grid_coords RM 0x91BB90): a zone no district names is the Default's, and so is
/// one off the grid, the pool's first (district_get_from_pos RM 0x78F3C0).
/// Morale and control change as gfm_change_district_morale (RM 0x7AB070) and gfm_change_edf_control (RM 0x7B00B0) change them, by what happens:
/// people killed (gfm_control_morale_human_killed RM 0x7AB6E0), the player killed (local_player_is_killed RM 0xA34620), propaganda destroyed
/// (set_game_destroyed RM 0x716E70) and the EDF's buildings destroyed (object_mover::drop_control RM 0xA13D70), each building once by the world's
/// destroyed table. Guerrilla saves them with the game (object_district_save_districts RM 0x78F680); TestGame has no saves, so they are kept while
/// the game runs. Not here: liberation, which waits for the district's missions too (district::liberate_district RM 0x7A5CE0); the activities'
/// rewards, the scripts' changes, the hostages', raids' and mining's rules; props' control (general_mover::apply_damage); the HUD's meters.
/// </summary>
public sealed class Districts : GameObjectSystem<Districts>
{
	const float M = 39.37f;
	/// <summary>A zone's side in metres, and half the 16 zones' (rfg_zonex_get_grid_coords RM 0x91BB90).</summary>
	const float ZoneMetres = 511, Half = 4088;
	/// <summary>difficulty.xtbl's items: MENU_MORALE_BOOSTS, MENU_MORALE_PENALITIES, MENU_MORALE_PLAYER_DEATH, MENU_CONTROL_PARKER (the control multiplier).</summary>
	const int Boosts = 19, Penalties = 20, PlayerDeath = 21, ControlTimes = 22;
	/// <summary>A building's game_destroyed_pct when its gameplay properties have none (-1): rfg_mover::serialize RM 0x725E33.</summary>
	const float DestroyedDefault = 0.3f;

	public sealed class District
	{
		public string Name { get; init; }
		public float Control { get; set; }
		public float ControlMost { get; set; }
		public float Morale { get; set; }
		public float MoraleMost { get; set; }
		/// <summary>gfm_get_edf_control_percent RM 0x7A4E10: 0 for a district without control.</summary>
		public float ControlShare => ControlMost > 0 ? Control / ControlMost : 0;
		/// <summary>gfm_get_district_morale_percent: its own morale, as the ammo crates read it.</summary>
		public float MoraleShare => MoraleMost > 0 ? Morale / MoraleMost : 0;
		/// <summary>gfm_get_effective_morale RM 0x7AADF0: with the scripts' Morale_offset (none yet), clamped.</summary>
		public float Effective => (Morale + Offset).Clamp( 0, MoraleMost );
		public float EffectiveShare => MoraleMost > 0 ? Effective / MoraleMost : 0;
		public override string ToString() => Name;
	}

	/// <summary>What gameplay_properties.xtbl says of a building (gameplay_properties, read by gpm_parse_gameplay_property RM 0xA7AB80).</summary>
	/// <param name="Importance">0 none to 3 high.</param>
	/// <param name="Control">The control code, before the importance makes it points.</param>
	/// <param name="Destroyed">game_destroyed_pct as a share (the table's / 100), or -1.</param>
	sealed record Use( string Team, int Importance, float Control, float Destroyed, bool Propaganda );

	/// <summary>What a zone's rfg_mover says of itself: its parent, its gameplay properties, and its own team, control and game_destroyed_pct when it has them.</summary>
	sealed record Mover( uint Parent, string Use, string Team, float? Control, float? Destroyed );

	sealed class Tables
	{
		public readonly List<District> All = new();
		public readonly District[] Map = new District[256];
		public readonly Dictionary<string, Use> Uses = new( StringComparer.OrdinalIgnoreCase );
		public float PlayerCivilian = -3, PlayerGuerrilla = -3, EdfCivilian = -2, EdfGuerrilla = -1, Propaganda = 5, LostWithin = 30;
	}

	static Task<Tables> s_read;
	static string s_edition;
	/// <summary>The world's destroyed table (world::object_add_to_destroyed_table): buildings, by handle, that counted.</summary>
	static readonly HashSet<uint> s_destroyed = new();
	/// <summary>Buildings already game-destroyed (rfg_mover_flags.game_destroyed).</summary>
	static readonly HashSet<uint> s_gameDestroyed = new();
	/// <summary>Each zone's movers, by zone name, read from its listing (zones/&lt;zone&gt;.objects).</summary>
	static readonly Dictionary<string, Task<Dictionary<uint, Mover>>> s_zones = new();
	/// <summary>The scripts' Morale_offset (morale_offset_set and the like); none yet.</summary>
	public static float Offset { get; set; }

	/// <summary>Buildings that lost pieces, to look at once their zone's movers are read.</summary>
	readonly List<WorldBuilding> _waiting = new();

	public Districts( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 5, Update, "Guerrilla's districts" );
		WorldBuilding.PiecesOff += PiecesOff;
		WorldThing.Killed += Killed;
	}

	public override void Dispose()
	{
		WorldBuilding.PiecesOff -= PiecesOff;
		WorldThing.Killed -= Killed;
		base.Dispose();
	}

	static Task<Tables> Read()
	{
		if ( s_edition != Edition.Ident || s_read is null || s_read.IsFaulted )
		{
			s_edition = Edition.Ident;
			s_destroyed.Clear();
			s_gameDestroyed.Clear();
			s_zones.Clear();
			s_read = ReadNow();
		}
		return s_read;
	}

	static Tables Now => Read() is { IsCompletedSuccessfully: true } read ? read.Result : null;

	static float Number( string text, float otherwise = 0 ) => float.TryParse( text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : otherwise;

	static async Task<string> Text( string table )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		return mount?.GetByPath( $"mount://{Edition.Ident}/tables/{table}" ) is { } loader && await loader.GetOrCreate() is string text ? text : "";
	}

	static async Task<Tables> ReadNow()
	{
		var tables = new Tables();
		var fallback = new District { Name = "Default", MoraleMost = 1000 };
		tables.All.Add( fallback );
		Array.Fill( tables.Map, fallback );
		var territory = Table.Elements( Table.Rows( await Text( "territories.xtbl" ) ), "Territory" )
			.FirstOrDefault( x => Table.First( x, "Name" ).Equals( "terr01", StringComparison.OrdinalIgnoreCase ) );
		foreach ( var row in Table.Elements( Table.First( territory ?? "", "Districts" ), "District" ) )
		{
			var district = new District
			{
				Name = Table.First( row, "Name" ),
				Control = Number( Table.First( row, "Control" ) ),
				ControlMost = Number( Table.First( row, "Control_max" ) ),
				Morale = Number( Table.First( row, "Morale" ) ),
				MoraleMost = Number( Table.First( row, "Morale_max" ) ),
			};
			tables.All.Add( district );
			foreach ( var item in Table.Elements( Table.First( row, "Grid_index" ), "Grid_item" ) )
			{
				// get_grid_id: atoi, then column and row a nibble each
				if ( !int.TryParse( Table.First( item, "Index" ), out int n ) ) continue;
				int column = n / 100 & 15, row2 = n % 100 & 15;
				tables.Map[row2 * 16 + column] = district;
			}
		}
		foreach ( var table in new[] { "gameplay_properties.xtbl", "dlc01_gameplay_properties.xtbl" } )
			foreach ( var row in Table.Elements( Table.Rows( await Text( table ) ), "Gameplay" ) )
			{
				int importance = Table.First( row, "importance" ).ToUpperInvariant() switch { "LOW" => 1, "MEDIUM" => 2, "HIGH" => 3, _ => 0 };
				// The table's percentage, as a share: any value but -1 is divided by 100 (RM 0xA7AC8B); the column's default is -1
				float destroyed = Number( Table.First( row, "game_destroyed_pct" ), -1 );
				if ( destroyed != -1 ) destroyed /= 100;
				bool propaganda = Table.Elements( Table.First( row, "chunk_flags" ), "Flag" ).Any( x => x.Equals( "propaganda", StringComparison.OrdinalIgnoreCase ) );
				tables.Uses.TryAdd( Table.First( row, "Name" ), new Use( Table.First( row, "team" ), importance, Number( Table.First( row, "control" ) ), destroyed, propaganda ) );
			}
		tables.PlayerCivilian = await PlayerWeapons.Tweak( "Player_killed_civilian_morale_delta", -3 );
		tables.PlayerGuerrilla = await PlayerWeapons.Tweak( "Player_killed_guerilla_morale_delta", -3 );
		tables.EdfCivilian = await PlayerWeapons.Tweak( "EDF_killed_civilian_morale_delta", -2 );
		tables.EdfGuerrilla = await PlayerWeapons.Tweak( "EDF_killed_guerilla_morale_delta", -1 );
		tables.Propaganda = await PlayerWeapons.Tweak( "Propaganda_destroyed_morale_delta", 5 );
		tables.LostWithin = await PlayerWeapons.Tweak( "Max_morale_lost_dist", 30 );
		Log.Info( $"Districts: {tables.All.Count - 1} of terr01 from territories.xtbl, {tables.Map.Count( x => x != fallback )} zones; {tables.Uses.Count} gameplay properties, {tables.Uses.Values.Count( x => x.Propaganda )} propaganda" );
		return tables;
	}

	/// <summary>All the districts, the Default first; empty while they are read.</summary>
	public static IReadOnlyList<District> All => Now?.All ?? (IReadOnlyList<District>)Array.Empty<District>();

	/// <summary>The district a place is in (district_get_from_pos RM 0x78F3C0); null while they are read.</summary>
	public static District At( Vector3 place )
	{
		if ( Now is not { } tables ) return null;
		// Guerrilla's x is s&box's -y, its z s&box's x; truncated toward 0 as cvttsd2si does
		int column = (int)((-place.y / M + Half) / ZoneMetres), row = (int)((Half - place.x / M) / ZoneMetres);
		if ( column < 0 || column >= 16 || row < 0 || row >= 16 ) return tables.All[0];
		return tables.Map[row * 16 + column];
	}

	/// <summary>The player's district, as a null district is in Guerrilla's calls; without a player the pool's first.</summary>
	public static District Here( Scene scene ) => GuerrillaHud.Player( scene ) is { } player ? At( player.WorldPosition ) : Now?.All[0];

	static void Say( Scene scene, string tag )
	{
		if ( tag is not null ) scene?.GetSystem<GuerrillaHud>()?.Secondary( WeaponCabinet.GameWord( tag ) );
	}

	/// <summary>
	/// gfm_change_district_morale (RM 0x7AB070): its message first, even for nothing; a rise times the difficulty's MORALE_BOOSTS, a fall its
	/// MORALE_PENALITIES, in whole points and at least one, within 0 and the most (gfm_set_district_morale RM 0x7A49F0).
	/// </summary>
	public static void ChangeMorale( Scene scene, float delta, District district = null, string tag = null, string why = null )
	{
		Say( scene, tag );
		if ( delta == 0 ) return;
		district ??= Here( scene );
		if ( district is null ) return;
		float scaled = delta * (PeopleTables.Now?.Hard( delta < 0 ? Penalties : Boosts ) ?? 1);
		float whole = MathF.Abs( (int)scaled );
		float step = (scaled < 0 ? -1 : 1) * MathF.Max( 1, whole );
		float was = district.Morale;
		district.Morale = (was + step).Clamp( 0, district.MoraleMost );
		Log.Info( $"Districts: {district.Name} morale {was:0.#} → {district.Morale:0.#} of {district.MoraleMost:0.#} ({why ?? tag})" );
	}

	/// <summary>
	/// gfm_change_edf_control (RM 0x7B00B0): times the difficulty's MENU_CONTROL_PARKER, rounded; within 0 and the most, and a district already at 0
	/// is left as it is (gfm_set_edf_control RM 0x7AFFE0); the message only for a change.
	/// </summary>
	public static void ChangeControl( Scene scene, float delta, District district = null, string tag = null, string why = null )
	{
		if ( delta == 0 ) return;
		delta = MathF.Round( delta * (PeopleTables.Now?.Hard( ControlTimes ) ?? 1), MidpointRounding.AwayFromZero );
		district ??= Here( scene );
		if ( district is null || district.Control <= 0 ) return;
		float was = district.Control;
		district.Control = (was + delta).Clamp( 0, district.ControlMost );
		if ( district.Control == was ) return;
		Say( scene, tag );
		Log.Info( $"Districts: {district.Name} EDF control {was:0.#} → {district.Control:0.#} of {district.ControlMost:0.#} ({why ?? tag})" );
	}

	/// <summary>
	/// gfm_control_morale_human_killed (RM 0x7AB6E0) for people, local_player_is_killed (RM 0xA34620) for the player. Killed by the player: a
	/// civilian or a guerrilla lowers the player's district's morale (Player_killed_civilian_morale_delta, Player_killed_guerilla_morale_delta,
	/// HM_TRUST_BETRAYED); killed by the EDF within Max_morale_lost_dist of the player, a civilian (EDF_killed_civilian_morale_delta,
	/// HM_CIVILIAN_KILLED) or a guerrilla (EDF_killed_guerilla_morale_delta, HM_GUERRILLA_KILLED). The player killed: MENU_MORALE_PLAYER_DEATH.
	/// Not here: hostages (victim flag 0x8000), raids' guerrillas (0x6000), the "fodder" action, missions and activities.
	/// </summary>
	void Killed( WorldThing victim, Hurt hurt )
	{
		if ( victim?.Scene != Scene || Scene.IsEditor || Now is not { } tables ) return;
		if ( victim.Kind == ThingKind.Player )
		{
			ChangeMorale( Scene, PeopleTables.Now?.Hard( PlayerDeath ) ?? -3, null, null, "the player died" );
			return;
		}
		if ( victim.Kind != ThingKind.Person ) return;
		bool civilian = Is( victim.Team, "Civilian" ), guerrilla = Is( victim.Team, "Guerilla" );
		if ( !civilian && !guerrilla ) return;
		var killer = Killer( hurt.From );
		if ( killer?.Kind == ThingKind.Player )
		{
			ChangeMorale( Scene, civilian ? tables.PlayerCivilian : tables.PlayerGuerrilla, null, "HM_TRUST_BETRAYED", civilian ? "the player killed a civilian" : "the player killed a guerrilla" );
			return;
		}
		if ( killer is null || !Is( killer.Team, "EDF" ) ) return;
		var player = GuerrillaHud.Player( Scene );
		float away = player.IsValid() ? player.WorldPosition.Distance( victim.WorldPosition ) / M : 0;
		if ( away >= tables.LostWithin ) return;
		if ( civilian ) ChangeMorale( Scene, tables.EdfCivilian, null, "HM_CIVILIAN_KILLED", "the EDF killed a civilian" );
		else ChangeMorale( Scene, tables.EdfGuerrilla, null, "HM_GUERRILLA_KILLED", "the EDF killed a guerrilla" );
	}

	static bool Is( string team, string name ) => string.Equals( team?.Trim(), name, StringComparison.OrdinalIgnoreCase );

	/// <summary>Who killed: what struck, or the driver of the vehicle it was fired from.</summary>
	static WorldThing Killer( GameObject from )
	{
		if ( !from.IsValid() ) return null;
		if ( WorldThing.Of( from ) is { } thing ) return thing;
		var vehicle = from.GetComponentInParent<GuerrillaVehicle>( true );
		return vehicle?.Driver is { Drives: true } driver ? WorldThing.Of( driver.GameObject ) : null;
	}

	void PiecesOff( WorldBuilding building, List<int> pieces )
	{
		if ( Scene.IsEditor || building?.Scene != Scene || string.IsNullOrEmpty( building.Use ) || Now is not { } tables ) return;
		// Its zone's movers are read first: they may change its team, control and when it counts as destroyed
		if ( !tables.Uses.ContainsKey( building.Use ) || s_gameDestroyed.Contains( building.Thing.Handle ) || _waiting.Contains( building ) ) return;
		_waiting.Add( building );
	}

	void Update()
	{
		if ( Scene.IsEditor || Edition.Ident is not ("rfg" or "rfgr") ) return;
		if ( Now is not { } tables ) return;
		for ( int n = _waiting.Count - 1; n >= 0; n-- )
		{
			var building = _waiting[n];
			if ( building?.Structure is null )
			{
				_waiting.RemoveAt( n );
				continue;
			}
			var zone = Zone( Scene, building.Thing.Place.Position );
			if ( zone is { IsCompleted: false } ) continue;
			_waiting.RemoveAt( n );
			var mover = zone is { IsCompletedSuccessfully: true } ? zone.Result.GetValueOrDefault( building.Thing.Handle ) : null;
			Report( tables, building, tables.Uses[building.Use], mover );
		}
	}

	/// <summary>
	/// rfg_mover::do_frame_report (RM 0x71F350): once, as its damage (Structure.LostShare: by weight, as Guerrilla's 1 − structural mass now / at
	/// first) reaches its game_destroyed_pct, it is game-destroyed (set_game_destroyed RM 0x716E70: propaganda not counted before gives
	/// Propaganda_destroyed_morale_delta in the player's district) and drops its control (object_mover::drop_control RM 0xA13D70).
	/// </summary>
	void Report( Tables tables, WorldBuilding building, Use use, Mover mover )
	{
		uint handle = building.Thing.Handle;
		float destroyed = mover?.Destroyed ?? (use.Destroyed == -1 ? DestroyedDefault : use.Destroyed);
		if ( s_gameDestroyed.Contains( handle ) || building.Structure.LostShare < destroyed ) return;
		s_gameDestroyed.Add( handle );
		if ( use.Propaganda && s_destroyed.Add( handle ) )
			ChangeMorale( Scene, tables.Propaganda, null, "HM_PROPAGANDA_DESTROYED", $"propaganda {building.Use} destroyed" );
		DropControl( tables, building, use, mover );
	}

	/// <summary>
	/// object_mover::drop_control (RM 0xA13D70): an EDF building with control, or of more than low importance, not counted before, goes into the
	/// destroyed table and takes its control from the district it stands in; HM_EDF_PROPERTY_DESTROYED for one of low importance or none.
	/// Its control (object_mover::serialize RM 0xADFF30): the gameplay properties' team and control code, the zone object's own if it has them; one
	/// whose parent is a mover has its parent's team and no control (whether the parent is a mover is taken from its being listed as one: the
	/// object flag 0x100000 that keeps control isn't read). The code becomes points by the importance (object_mover::set_control_value RM 0xA13AF0).
	/// </summary>
	void DropControl( Tables tables, WorldBuilding building, Use use, Mover mover )
	{
		var (team, control) = TeamAndControl( Scene, tables, building, use, mover );
		if ( !Is( team, "EDF" ) || control <= 0 && use.Importance <= 1 ) return;
		if ( !s_destroyed.Add( building.Thing.Handle ) || control <= 0 ) return;
		ChangeControl( Scene, -control, At( building.Thing.Place.Position ), use.Importance <= 1 ? "HM_EDF_PROPERTY_DESTROYED" : null, $"EDF {building.Use} destroyed" );
	}

	static (string Team, float Control) TeamAndControl( Scene scene, Tables tables, WorldBuilding building, Use use, Mover mover )
	{
		var parent = mover is null ? null : Zone( scene, building.Thing.Place.Position ) is { IsCompletedSuccessfully: true } zone ? zone.Result.GetValueOrDefault( mover.Parent ) : null;
		if ( parent is not null ) return (parent.Team ?? tables.Uses.GetValueOrDefault( parent.Use ?? "" )?.Team, 0);
		return (mover?.Team ?? use.Team, Points( use.Importance, mover?.Control ?? use.Control ));
	}

	/// <summary>"rfg_district_buildings 200": the buildings within so many metres that would count when destroyed, their control and when they count.</summary>
	[ConCmd( "rfg_district_buildings" )]
	public static void ListBuildings( float metres = 200 )
	{
		if ( Game.ActiveScene is not { } scene || Now is not { } tables || GuerrillaHud.Player( scene ) is not { } player ) return;
		var world = scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		if ( world is null ) return;
		foreach ( var (building, _) in world.BuildingsNear( player.WorldPosition, metres * M ) )
		{
			if ( building.Use is null || !tables.Uses.TryGetValue( building.Use, out var use ) ) continue;
			var zone = Zone( scene, building.Thing.Place.Position );
			var mover = zone is { IsCompletedSuccessfully: true } read ? read.Result.GetValueOrDefault( building.Thing.Handle ) : null;
			var (team, control) = TeamAndControl( scene, tables, building, use, mover );
			if ( !use.Propaganda && !(Is( team, "EDF" ) && (control > 0 || use.Importance > 1)) ) continue;
			float destroyed = mover?.Destroyed ?? (use.Destroyed == -1 ? DestroyedDefault : use.Destroyed);
			Log.Info( $"  {building.Use} {building.Thing.Handle:x8} at {building.Thing.Place.Position.Distance( player.WorldPosition ) / M:0} m: {team}, control {control}, importance {use.Importance}{(use.Propaganda ? ", propaganda" : "")}, destroyed at {destroyed:P0}, lost {building.Structure.LostShare:P0}{(s_destroyed.Contains( building.Thing.Handle ) ? ", counted" : "")}{(zone is { IsCompleted: false } ? " (zone being read)" : "")}" );
		}
	}

	/// <summary>
	/// The EDF's important buildings near a place, for the minimap's icons: collect_structures (RM 0x872E80) takes the buildings in a box of so many
	/// metres each way round the map's middle, and get_structure_importance_icon (RM 0x862D30) gives one of medium or high importance an icon if it is
	/// alive, of team EDF and not a child piece. Alive here: not game-destroyed; team and parent as <see cref="DropControl"/> takes them, so a building
	/// waits for its zone's movers to be read. Not read: mover_type_bit_flags bit 0, which takes the icon away too.
	/// </summary>
	public static void Important( Scene scene, Vector3 near, float metres, List<(Vector3 Place, int Importance)> into )
	{
		into.Clear();
		if ( Now is not { } tables || scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world ) return;
		foreach ( var building in world.Buildings )
		{
			if ( building.Use is null || !tables.Uses.TryGetValue( building.Use, out var use ) || use.Importance < 2 ) continue;
			var place = building.Thing.Place.Position;
			if ( MathF.Abs( place.x - near.x ) > metres * M || MathF.Abs( place.y - near.y ) > metres * M || s_gameDestroyed.Contains( building.Thing.Handle ) ) continue;
			if ( Zone( scene, place ) is not { IsCompletedSuccessfully: true } zone ) continue;
			var mover = zone.Result.GetValueOrDefault( building.Thing.Handle );
			if ( mover is not null && zone.Result.ContainsKey( mover.Parent ) ) continue;
			if ( Is( mover?.Team ?? use.Team, "EDF" ) ) into.Add( (place, use.Importance) );
		}
	}

	/// <summary>object_mover::set_control_value (RM 0xA13AF0): the control code as points by the importance.</summary>
	static float Points( int importance, float code ) => importance switch
	{
		1 => code switch { 0 => 0, 0.5f => 1, 1 => 1, 2 => 2, 3 => 3, _ => 1 },
		2 => code switch { 0 => 0, 1 => 10, 2 => 12, 3 => 15, _ => 10 },
		3 => code < 0 || code == 1 ? 80 : code,
		_ => 0,
	};

	/// <summary>The movers of the zone a place is in, read once (null off the map or before the world has the zone).</summary>
	static Task<Dictionary<uint, Mover>> Zone( Scene scene, Vector3 place )
	{
		int column = (int)((-place.y / M + Half) / ZoneMetres), row = (int)((Half - place.x / M) / ZoneMetres);
		if ( column < 0 || column >= 16 || row < 0 || row >= 16 ) return null;
		// The world's name for it (terr01_CC_RR)
		string end = $"_{column:00}_{row:00}";
		string name = scene.GetAllComponents<WorldStreamer>().FirstOrDefault()?.Zones.Select( x => x.Name ).FirstOrDefault( x => x.EndsWith( end, StringComparison.Ordinal ) );
		if ( name is null ) return null;
		if ( !s_zones.TryGetValue( name, out var read ) ) s_zones[name] = read = ReadZone( name );
		return read;
	}

	static async Task<Dictionary<uint, Mover>> ReadZone( string name )
	{
		var movers = new Dictionary<uint, Mover>();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/zones/{name}.objects" ) is not { } loader || await loader.GetOrCreate() is not string listing ) return movers;
		return await GameTask.RunInThreadAsync( () => Movers( listing ) );
	}

	/// <summary>A zone's rfg_movers from its listing (ZoneObjects.Listing): "rfg_mover handle parent ..." and their team, control and game_destroyed_pct.</summary>
	static Dictionary<uint, Mover> Movers( string listing )
	{
		var movers = new Dictionary<uint, Mover>();
		uint handle = 0, parent = 0xFFFFFFFF;
		string use = null, team = null;
		float? control = null, destroyed = null;
		bool mover = false;
		void Keep()
		{
			if ( mover ) movers[handle] = new Mover( parent, use, team, control, destroyed );
		}
		foreach ( var raw in listing.Split( '\n' ) )
		{
			var line = raw.TrimEnd( '\r' );
			if ( !line.StartsWith( '\t' ) )
			{
				Keep();
				var words = line.Split( ' ' );
				mover = words.Length > 2 && words[0] == "rfg_mover" && uint.TryParse( words[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out handle );
				parent = mover && uint.TryParse( words[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint p ) ? p : 0xFFFFFFFF;
				(use, team, control, destroyed) = (null, null, null, null);
				continue;
			}
			if ( !mover ) continue;
			var parts = line.Substring( 1 ).Split( ' ', 3 );
			if ( parts.Length < 3 ) continue;
			switch ( parts[0] )
			{
				case "gameplay_props":
					use = parts[2].Trim();
					break;
				case "team":
					team = parts[1] == "4" ? parts[2].Trim() : null;
					break;
				case "control":
					control = Single( parts[2] );
					break;
				case "game_destroyed_pct":
					destroyed = Single( parts[2] );
					break;
			}
		}
		Keep();
		return movers;
	}

	static float? Single( string hex ) => hex.Length == 8 ? BitConverter.ToSingle( Convert.FromHexString( hex ) ) : null;

	/// <summary>"rfg_district": the player's district, its EDF control and its morale.</summary>
	[ConCmd( "rfg_district" )]
	public static void Show()
	{
		var scene = Game.ActiveScene;
		if ( scene is null || Here( scene ) is not { } district )
		{
			Log.Info( "Districts: not read yet" );
			return;
		}
		Log.Info( $"District {district.Name}: EDF control {district.Control:0.#} of {district.ControlMost:0.#} ({district.ControlShare:P0}), morale {district.Morale:0.#} of {district.MoraleMost:0.#} ({district.MoraleShare:P0}, effective {district.EffectiveShare:P0}); {s_destroyed.Count} buildings in the destroyed table" );
		foreach ( var other in All.Skip( 1 ) )
			Log.Info( $"  {other.Name}: control {other.Control:0.#}/{other.ControlMost:0.#}, morale {other.Morale:0.#}/{other.MoraleMost:0.#}" );
	}

	/// <summary>"rfg_district_set control 100" or "rfg_district_set morale 50": sets the player's district's, as the scripts' set_civilian_morale does (no difficulty, no message).</summary>
	[ConCmd( "rfg_district_set" )]
	public static void Set( string what, float value )
	{
		if ( Game.ActiveScene is not { } scene || Here( scene ) is not { } district ) return;
		if ( what == "control" ) district.Control = value.Clamp( 0, district.ControlMost );
		else if ( what == "morale" ) district.Morale = value.Clamp( 0, district.MoraleMost );
		Show();
	}
}
