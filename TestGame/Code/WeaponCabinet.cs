using System.Globalization;
using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's weapon cabinet, as an ammo crate opens it (hud_ui_weapon_cabinet_show(true), Re-Mars-tered 0x8696A0, from
/// player::do_frame_open_ammo_box 0xACD6A6; RFA-Mod's docs/game-notes.md, "Guerrilla's weapon cabinet") or a safehouse's weapon locker
/// (show(false), from player::do_frame_action_node 0xAC25AA; <see cref="LockerOpener"/>). While it is open the game is
/// paused and only its screen is drawn (hud_ui_unload_items). Its list holds the weapons found: every one he carries is added as he is
/// seen with it. W / S, the arrows or the wheel pick one (the list runs top to bottom, the next below); 1, 2 and 3 put it into that slot
/// (a weapon in another of the three swaps places with the slot's; the fourth is Mason's sledgehammer and never changes); Esc, Tab or
/// Backspace leave it (Guerrilla's back). As it closes each weapon carried gets its rounds by Guerrilla's rule (<see cref="RoundsAfter"/>).
/// The screen is Guerrilla's document rfg_ui_safehouse_weapons, its places and pictures as it has them.
/// Not here yet: weapons bought at the upgrade tables and those on sale shown locked (no upgrades),
/// the list's slide and the info panel's animation, the tool tips Ammo_Crate_Weapons and Ammo_Boxes, the handbook's entries.
/// </summary>
public sealed class WeaponCabinet : GameObjectSystem<WeaponCabinet>
{
	const float M = GuerrillaPlayer.M;

	/// <summary>A weapon in its list (ui_weapon_list_item): its name, and whether it was found or bought (else it is on sale, locked).</summary>
	sealed record Item( string Weapon, bool Unlocked );

	/// <summary>Guerrilla's list (Weapon_list, 0x1661ED0): kept for as long as the game runs. Guerrilla saves it; TestGame has no saves yet.</summary>
	static readonly List<Item> s_list = new();

	/// <summary>The ammo crates' share of their restock by the district's morale, a step a tenth (Re-Mars-tered 0x1662710).</summary>
	static readonly float[] MoraleShare = { 0.2f, 0.3f, 0.35f, 0.4f, 0.45f, 0.5f, 0.55f, 0.6f, 0.7f, 0.8f, 1.0f };

	/// <summary>difficulty.xtbl's item MENU_PLAYER_AMMO_CRATES (Guerrilla's difficulty item 11).</summary>
	const int CratesDifficulty = 11;

	/// <summary>A zone's size, as the maps have it (<see cref="GuerrillaMap"/>).</summary>
	const float ZoneMetres = 511;

	/// <summary>
	/// The weapon list's groups list_group0 to 5 (offsets -3 to 2 from the one picked, in the fourth) as animate_down slides them a place down: where they
	/// rest (its tweens' start values: the script resets the animation each time it sets the icons, sh_ws_set_list_icons, so the first group rests
	/// unseen) and where they end (the next group's place). Their place, scale, grey (tint) and alpha. list_group6 is never shown.
	/// </summary>
	static readonly (Vector2 At, float Scale, float Grey, float Alpha)[] ListRest =
	{
		(new( -148, -164 ), 0.5f, 0.117647f, 0), (new( -103, -158 ), 0.75f, 0.227451f, 1), (new( -45, -101 ), 1, 0.392157f, 1), (new( -42, 0 ), 1.5f, 1, 1),
		(new( -45, 98 ), 1, 0.392157f, 1), (new( -103, 148 ), 0.75f, 0.227451f, 1),
	};

	/// <summary>Where animate_down takes each of <see cref="ListRest"/>.</summary>
	static readonly (Vector2 At, float Scale, float Grey, float Alpha)[] ListMoved =
	{
		(new( -103, -158 ), 0.75f, 0.227451f, 1), (new( -45, -101 ), 1, 0.392157f, 1), (new( -42, 0 ), 1.5f, 1, 1), (new( -45, 98 ), 1, 0.627451f, 1),
		(new( -103, 148 ), 0.75f, 0.227451f, 1), (new( -148, 148 ), 0.5f, 0.117647f, 0),
	};

	/// <summary>The document's fade in as it opens (ui_load_document from hud_ui_weapon_cabinet_enter 0x87CC90: DFIT_ALPHA, 0.5 s); it goes at once (DFOT_NONE).</summary>
	const float FadeIn = 0.5f;

	/// <summary>animate_down's length (the list's slide), and the arrows' (arrow_up_anim, arrow_down_anim).</summary>
	const float SlideTime = 0.33333f, ArrowTime = 0.266664f;

	/// <summary>How far into show_info_anim the info panel comes back after a slide (sh_ws_anim_end starts it 0.2 s back).</summary>
	const float InfoSkip = 0.2f;

	/// <summary>weapon_shine_anim's length, and weapon_plate_anim's: the highlight pulses five times (loop_mode cycle, max_loops 5).</summary>
	const float ShineTime = 0.5f, PulseTime = 0.33333f;
	const int Pulses = 5;

	/// <summary>Guerrilla's screen blur (ui_handle_screen_blur 0x8B45F0): its time to come and to go.</summary>
	const float BlurTime = 0.1f;

	/// <summary>
	/// s&amp;box's Blur size for Guerrilla's blurred copy of the frame. s&amp;box's pp_blur reads the frame's mip level size × 2 × 4 (its Quality);
	/// Guerrilla's copy is a quarter of the frame across (rl_scene_renderer::resize: width and height >> 2), blurred by a Gaussian of 1 texel
	/// over 13 taps (rl_gaussian5x5_blur_kernel::init_simple 0x4DB2A0: |x| + |y| ≤ 2, exp(-(x² + y²) / 2)), and stretched back: about 4.5
	/// screen pixels of blur (√(4² + the quarter's box 1.15² + its stretch 1.63²)). A mip level L read as s&amp;box does blurs about 2^L / 2
	/// pixels, so L ≈ 3.2, a size of 0.4. Guerrilla shows it 90 % over the sharp frame (its override blur 0.9); s&amp;box can't mix them.
	/// </summary>
	const float BlurSize = 0.4f;

	/// <summary>The hint's words: the document's own (hint_text's text_tag DONE, which no text file has, so Vint shows it as it is).</summary>
	const string HintText = "DONE";

	/// <summary>The four plates (weapon_plate_01 to 04 in weapon_plates_main): where and how turned, and the icons on them (weapon_icon_01 to 04).</summary>
	static readonly (Vector2 At, float Turn, Vector2 Icon)[] Plates =
	{
		(new( -76.4f, 3.8f ), 1.55334f, new( -78.1909f, 5.20871f )), (new( 0.171441f, -75.4f ), 3.12414f, new( 0, -76 )),
		(new( 79, 1.6f ), -1.5708f, new( 82.4f, 2.4f )), (new( 2, 72 ), 0, new( 4, 76 )),
	};

	/// <summary>The three slots' ammunition (weapon_ammo_group_1 to 3): the group, its background's place and turn, its number's place and how it is aligned (c middle, e right).</summary>
	static readonly (Vector2 Group, Vector2 Back, float Turn, Vector2 Text, float Align)[] Counts =
	{
		(new( -193.692f, -1.83462f ), new( 59.7801f, 60.5625f ), -2.44346f, new( 63.8808f, 55.6628f ), 0),
		(new( -131.27f, -179.081f ), new( 60.9667f, 57.9215f ), -0.925024f, new( 79.723f, 60.5942f ), 1),
		(new( 53.0512f, -125.824f ), new( 56.5674f, 60.7009f ), 0.593412f, new( 48.0011f, 73.8014f ), 0),
	};

	/// <summary>The keys of the three slots (weapon_x_button, _y_, _b_ by plates 1 to 3) and their shadows: Guerrilla's PC pictures for 1, 2 and 3 on ui_bms_pc_buttons.</summary>
	static readonly (Vector2 Button, Vector2 Shadow, string Key)[] Keys3 =
	{
		(new( -29.1428f, 1 ), new( -38.4444f, 1.95557f ), "key_20"), (new( -0.0713997f, -21.7857f ), new( -1.55563f, -31.2f ), "key_43"),
		(new( 27.6429f, -0.42857f ), new( 39.6f, 0.888867f ), "key_66"),
	};

	static readonly Color Orange = new( 1, 0.501961f, 0 ), Numbers = new( 0.784314f, 0.603922f, 0.0196078f );
	const float Lock = 0.2f;

	/// <summary>
	/// The files of English texts that have the words it shows (MENU_GH_AMMO_BOX, TOOLTIP_LOCKER, MENU_WC_UPGRADE_AVAILABLE, MENU_WEAPON, MENU_BACK,
	/// MENU_WPN_CAB_SING_BOMB, HM_FULL_AMMO; and MENU_FULL, the HUD's pickup message's, <see cref="GameWord"/>): the Steam Edition's (menu, weapons,
	/// hud, and scripts for the locker's title, TOOLTIP_LOCKER: the title Guerrilla gives the cabinet away from a crate, 0x85AC37) and Re-Mars-tered's one.
	/// </summary>
	static readonly string[] TextFiles = { "menu_us", "weapons_us", "hud_us", "scripts_us", "locatexts_en_us" };

	/// <summary>What it reads of Guerrilla's files: the texts, each inventory item's name as shown, and each zone's district's morale at the start.</summary>
	sealed class Readings
	{
		/// <summary>The texts by their tags' hashes, both ways of hashing (GameText.HashOf): Re-Mars-tered's (version 3) and the Steam Edition's (version 2).</summary>
		public Dictionary<uint, string> Zip, Old;

		/// <summary>A tag's text, or null where neither has it.</summary>
		public string Said( string tag ) => Zip.TryGetValue( GameText.HashOf( tag, 3 ), out var text ) || Old.TryGetValue( GameText.HashOf( tag, 2 ), out text ) ? text : null;

		public readonly Dictionary<string, string> Shown = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<(int Column, int Row), float> Morale = new();
		/// <summary>items_3d.xtbl's Touch_Sound_2 by item: item_info's pickup_snd_2, what the cabinet plays as it gives the rounds.</summary>
		public readonly Dictionary<string, string> Restocked = new( StringComparer.OrdinalIgnoreCase );
	}

	static Task<Readings> s_read;
	static string s_edition;

	public bool Open { get; private set; }

	GuerrillaPlayer _player;
	WeaponData.List _weapons;
	bool _crate, _bombCarried, _warning;
	int _current, _skipped = -1, _shine = -1;
	float _shineAt, _look;
	readonly Dictionary<string, int> _roundsAtShow = new();
	readonly Action<GuerrillaPlayer> _opened;
	float _timeScaleWas = 1;
	readonly List<GuerrillaSound> _hushed = new();

	// Its animations, in real time (the game is paused while it is open): when it opened, when the info panel's animation started, when the list
	// last slid (and which way, and from which weapon), and whether the arrows have been put back in place since it opened (sh_ws_anim_end)
	float _openedAt, _infoAt, _slideAt = -1000;
	bool _slideBack, _arrowsReset;
	int _slideFrom;

	// Guerrilla's screen blur: how far it has come (0 to BlurTime); the blur put on the camera for it; the game unpaused once it has gone
	float _blur;
	Sandbox.Blur _blurEffect;
	bool _unpause;

	/// <summary>A Vint group as it is drawn now: its anchor (layout units), its scale and its alpha, which its elements take on.</summary>
	readonly record struct Group( Vector2 At, float Scale, float Alpha )
	{
		public static readonly Group Plain = new( default, 1, 1 );

		/// <summary>An element's anchor, given as if the group were at its own size, where the group's scale puts it.</summary>
		public Vector2 Place( Vector2 anchor ) => At + (anchor - At) * Scale;
	}

	Group _group = Group.Plain;

	/// <summary>The whole document's alpha (its fade in).</summary>
	float _fade = 1;

	/// <summary>The game's time while it is open: as good as stopped (see GuerrillaMap.Paused).</summary>
	const float Paused = 1e-6f;

	public WeaponCabinet( Scene scene ) : base( scene )
	{
		_opened = player => Show( player, true );
		Listen( Stage.StartUpdate, -101, Update, "Guerrilla's weapon cabinet" );
	}

	public override void Dispose()
	{
		if ( Open ) Close( false );
		if ( _unpause )
		{
			_unpause = false;
			Pause( false );
		}
		if ( _blurEffect.IsValid() ) _blurEffect.Destroy();
		if ( AmmoCrates.Opened == _opened ) AmmoCrates.Opened = null;
		base.Dispose();
	}

	static Task<Readings> Read()
	{
		// A reading kept over a hotload that changed Readings has its new fields empty (the hotload makes it anew without running its
		// initialisers): it is read again
		bool stale = s_read is { IsCompletedSuccessfully: true } && (s_read.Result.Zip is null || s_read.Result.Restocked is null);
		if ( s_edition != Edition.Ident || s_read is null || s_read.IsFaulted || stale )
		{
			s_edition = Edition.Ident;
			s_read = ReadNow();
		}
		return s_read;
	}

	/// <summary>A word of Guerrilla's texts in English by its tag (any tag of <see cref="TextFiles"/>), for others to show; the tag itself until the texts are read.</summary>
	public static string GameWord( string tag )
	{
		var read = Read();
		return read.IsCompletedSuccessfully ? read.Result.Said( tag ) ?? tag : tag;
	}

	/// <summary>A weapon's name as Guerrilla shows it: its inventory item's Display_Name (items_inventory.xtbl, inv_item_info::display_name) in English; its own name until the texts are read.</summary>
	public static string ShownName( WeaponData weapon )
	{
		var read = Read();
		return read.IsCompletedSuccessfully ? read.Result.Shown.GetValueOrDefault( weapon.Values.Text( "inventory_item" )?.Trim() ?? weapon.Name ) ?? weapon.Name : weapon.Name;
	}

	static async Task<Readings> ReadNow()
	{
		var read = new Readings();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		async Task<string> File( string path ) => mount?.GetByPath( $"mount://{Edition.Ident}/{path}" ) is { } loader && await loader.GetOrCreate() is string text ? text : "";

		// The texts by their tags' hashes, both ways of hashing (GameText.HashOf): a tag the mount couldn't name is listed as #hash
		var old = read.Old = new Dictionary<uint, string>();
		var zip = read.Zip = new Dictionary<uint, string>();
		foreach ( var name in TextFiles )
		{
			var lines = (await File( $"texts/{name}.txt" )).Split( '\n' );
			if ( lines.Length < 2 ) continue;
			int version = lines[0].Contains( "version 3" ) ? 3 : 2;
			var into = version == 3 ? zip : old;
			foreach ( var line in lines.Skip( 1 ) )
			{
				int tab = line.IndexOf( '\t' );
				if ( tab <= 0 ) continue;
				string tag = line[..tab];
				uint hash = tag.StartsWith( '#' ) && uint.TryParse( tag[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint h ) ? h : GameText.HashOf( tag, version );
				into.TryAdd( hash, line[(tab + 1)..].Replace( "\\n", "\n" ) );
			}
		}

		// items_inventory.xtbl: an inventory item's Display_Name
		foreach ( var row in Table.Elements( Table.Rows( await File( "tables/items_inventory.xtbl" ) ), "Inventory_Item" ) )
		{
			string tag = Table.First( row, "Display_Name" ).Trim();
			read.Shown.TryAdd( Table.First( row, "Name" ).Trim(), read.Said( tag ) ?? tag );
		}

		// items_3d.xtbl: each item's Touch_Sound_2 (mostly SYS_WEP_AMMO_PICKUP)
		foreach ( var row in Table.Elements( Table.Rows( await File( "tables/items_3d.xtbl" ) ), "Item" ) )
			read.Restocked.TryAdd( Table.First( row, "Name" ).Trim(), Table.First( row, "Touch_Sound_2" ).Trim() );

		// territories.xtbl: terr01's districts, their zones ("CCRR", as the zones' names) and their morale at the start (0 to 100)
		var territory = Table.Elements( Table.Rows( await File( "tables/territories.xtbl" ) ), "Territory" )
			.FirstOrDefault( x => Table.First( x, "Name" ).Trim().Equals( "terr01", StringComparison.OrdinalIgnoreCase ) );
		foreach ( var district in Table.Elements( Table.First( territory ?? "", "Districts" ), "District" ) )
		{
			float morale = float.TryParse( Table.First( district, "Morale" ), NumberStyles.Float, CultureInfo.InvariantCulture, out float m ) ? m : 0;
			foreach ( var item in Table.Elements( Table.First( district, "Grid_index" ), "Grid_item" ) )
			{
				var index = Table.First( item, "Index" ).Trim();
				if ( index.Length == 4 && int.TryParse( index[..2], out int column ) && int.TryParse( index[2..], out int row ) ) read.Morale[(column, row)] = morale;
			}
		}
		return read;
	}

	static Readings Now => Read() is { IsCompletedSuccessfully: true } read ? read.Result : null;

	string Word( string tag ) => Now?.Said( tag ) ?? tag;

	void Update()
	{
		if ( Scene.IsEditor || Edition.Ident is not ("rfg" or "rfgr") ) return;
		AmmoCrates.Opened = _opened;
		Blur();
		_ = Read();
		if ( _weapons is null && WeaponData.Load() is { IsCompletedSuccessfully: true } loaded ) _weapons = loaded.Result;
		if ( !Open )
		{
			// The weapons he carries join the list (Guerrilla adds them as they are picked up, pick_up_cb 0x87CDE0)
			_look -= RealTime.Delta;
			if ( _look > 0 ) return;
			_look = 0.5f;
			if ( GuerrillaHud.Player( Scene ) is { } player && player.GetComponent<PlayerWeapons>() is { } carried ) LookAt( carried );
			return;
		}
		if ( !_player.IsValid() || _player.GetComponent<PlayerWeapons>() is not { } weapons )
		{
			Close( false );
			return;
		}
		Keys( weapons );
		GuerrillaMap.Hold();
	}

	WeaponData Data( string name ) => _weapons?.Weapons.GetValueOrDefault( name );

	/// <summary>Never in its list: the sledgehammers (weapon class melee_sledgehammer) and a weapon with the flag non-inventory.</summary>
	static bool Listable( WeaponData weapon ) => weapon.Class != "melee_sledgehammer" && !weapon.Flag( "non-inventory" );

	static bool IsBomb( WeaponData weapon ) => weapon?.Class == "singularity_bomb";

	void LookAt( PlayerWeapons weapons )
	{
		foreach ( var slot in weapons.Slots )
			if ( Listable( slot.Data ) && !s_list.Any( x => x.Weapon == slot.Data.Name ) ) s_list.Add( new Item( slot.Data.Name, true ) );
	}

	/// <summary>Shows it (hud_ui_weapon_cabinet_show): at an ammo crate, or at a safehouse's locker. Nothing in its list: it stays shut (HM_NO_WEAPONS).</summary>
	public void Show( GuerrillaPlayer player, bool crate )
	{
		if ( Open || !player.IsValid() || player.GetComponent<PlayerWeapons>() is not { } weapons ) return;
		LookAt( weapons );
		if ( s_list.Count == 0 || _weapons is null )
		{
			Log.Info( "weapon cabinet: nothing in it yet; it stays shut" );
			return;
		}
		// What each carries as it opens (user_ammo_data): the crate adds to it
		_roundsAtShow.Clear();
		foreach ( var slot in weapons.Slots ) _roundsAtShow[slot.Data.Name] = slot.Total;
		// The singularity bomb is passed over unless he carries it
		_bombCarried = weapons.Slots.Any( x => IsBomb( x.Data ) );
		_skipped = _bombCarried ? -1 : s_list.FindIndex( x => IsBomb( Data( x.Weapon ) ) );
		_current = 0;
		if ( _current == _skipped ) _current = Place( 0, 1 );
		_crate = crate;
		_player = player;
		_warning = false;
		_shine = -1;
		_openedAt = _infoAt = RealTime.Now;
		_slideAt = -1000;
		_arrowsReset = false;
		Open = true;
		// Opened again before the last one's blur had gone: still paused
		if ( _unpause ) _unpause = false;
		else Pause( true );
		// No sound of its own: HUD_SAFE_CABINET_OPEN is the locker's, played as Mason uses it (LockerOpener)
	}

	/// <summary>
	/// Closes it (hud_ui_weapon_cabinet_exit, 0x85AFA0): each weapon carried gets its rounds (<see cref="RoundsAfter"/>), the magazine full first
	/// and the rest besides, with one sound: the pickup_snd_2 (items_3d's Touch_Sound_2) of the weapon in his hands, else of the first he carries
	/// that uses ammunition (0x85AFF8-0x85B10C). Then the weapon select shows for 3 s with the new rounds (ovl_inventory_open(-1, 3.0), 0x85B1A0),
	/// at a crate as at a locker; that is all the HUD shows at a crate. At a locker Guerrilla also says FULL AMMO on the minor message line
	/// (ui_add_secondary_message(HM_FULL_AMMO, -1: 3 s), 0x85B1DF-0x85B1FD; <see cref="GuerrillaHud.Secondary"/>). Not here yet: the tips it adds
	/// (Ammo_Boxes at a crate, Locker_Ammo at a locker).
	/// </summary>
	void Close( bool done )
	{
		if ( done && _player.IsValid() && _player.GetComponent<PlayerWeapons>() is { } weapons )
		{
			foreach ( var slot in weapons.Slots )
			{
				int rounds = RoundsAfter( slot.Data );
				if ( rounds < 0 ) continue;
				slot.Magazine = Math.Clamp( rounds, 0, Math.Max( 0, slot.Data.Magazine ) );
				slot.Reserve = rounds - slot.Magazine;
				slot.Model.Loaded = slot.Magazine > 0;
			}
			var held = weapons.Slots.Contains( weapons.Current ) && !weapons.Current.Endless ? weapons.Current : weapons.Slots.FirstOrDefault( x => !x.Endless );
			if ( held is not null && Now?.Restocked.GetValueOrDefault( held.Data.Values.Text( "item_3d" )?.Trim() ?? "" ) is { Length: > 0 } sound )
				_ = GuerrillaSounds.Play( sound, null );
			_player.GetComponent<WeaponHud>()?.ShowSelect( 3 );
			if ( !_crate ) Scene.GetSystem<GuerrillaHud>()?.Secondary( Word( "HM_FULL_AMMO" ) );
		}
		Open = false;
		_warning = false;
		// The game goes on once the blur has gone (ui_handle_screen_blur unpauses then)
		_unpause = true;
		// No sound of its own either: game_audio.xtbl's Weapon_cabinet_close (HUD_SAFE_CABINET_CLOSE) is read in (0x7BCB78) but nothing plays it
	}

	/// <summary>
	/// Guerrilla's screen blur while it is open (ui_set_screen_blur(true, false) from enter, (false, false) from exit; ui_handle_screen_blur
	/// 0x8B45F0 each frame). Over 0.1 s the camera's frame override blur comes up to 0.9, and goes back down as it closes; Guerrilla's depth of
	/// field pass (rl_depth_of_field::composite 0x539B00) takes it as how much of its blurred copy of the frame to show (the frame made smaller,
	/// rl_compositor::downsample, and blurred 5 x 5, simple_blur), and once it is all the way up Guerrilla holds the frame (lock_framebuffer).
	/// Here s&box's own Blur on the camera, coming up to as much blur as Guerrilla's copy has (<see cref="BlurSize"/>) in the same 0.1 s. The game,
	/// paused, holds still. It is unpaused once the blur has gone, as Guerrilla does.
	/// </summary>
	void Blur()
	{
		_blur = (_blur + (Open ? RealTime.Delta : -RealTime.Delta)).Clamp( 0, BlurTime );
		float amount = _blur / BlurTime * BlurSize;
		if ( amount > 0 && Scene.Camera.IsValid() )
		{
			if ( !_blurEffect.IsValid() ) _blurEffect = Scene.Camera.AddComponent<Sandbox.Blur>();
			_blurEffect.Size = amount;
		}
		else if ( _blurEffect.IsValid() )
		{
			_blurEffect.Destroy();
			_blurEffect = null;
		}
		if ( !Open && _blur <= 0 && _unpause )
		{
			_unpause = false;
			Pause( false );
		}
	}

	/// <summary>
	/// The rounds a weapon has as it closes (weapon_cabinet_get_ammo_box_ammo, 0x85A170), -1 for none: a weapon "never in cabinet" keeps its own,
	/// one with ammunition "melee" has none; at a locker all it can carry (Max_Rounds; Max_Rounds_Upgrade with its extra-ammo upgrade, which TestGame
	/// hasn't); at a crate what it had as the cabinet opened (none for one taken from it) and the crate's Ammo_Box_Restock × the morale's share ×
	/// the difficulty's, up to that.
	/// </summary>
	int RoundsAfter( WeaponData weapon )
	{
		int before = _roundsAtShow.GetValueOrDefault( weapon.Name );
		if ( weapon.Flag( "never in cabinet" ) ) return before;
		if ( weapon.IsMelee ) return -1;
		int most = (int)weapon.Values.Number( "max_rounds" );
		if ( !_crate ) return most;
		float difficulty = PeopleTables.Now?.Hard( CratesDifficulty ) ?? 1;
		int restock = (int)(weapon.Values.Number( "ammo_box_restock" ) * MoraleShare[MoraleStep()] * difficulty);
		return Math.Min( most, before + restock );
	}

	/// <summary>
	/// The morale's step of the district he is in: a tenth of its morale (0 to 100), cut to a whole number. It is the district's morale at the
	/// start (territories.xtbl), as TestGame has no morale yet; 0 outside every district.
	/// </summary>
	int MoraleStep()
	{
		var place = _player.WorldPosition;
		float east = -place.y / M, north = place.x / M;
		int column = (int)MathF.Floor( east / ZoneMetres + 6 ) + 2, row = (int)MathF.Floor( 6 - north / ZoneMetres ) + 2;
		float morale = Now?.Morale.GetValueOrDefault( (column, row) ) ?? 0;
		return Math.Clamp( (int)(morale / 10), 0, 10 );
	}

	/// <summary>The list's place that many on from another (get_weapon(offset, true), 0x85A0F0): round its ends, passing over the singularity bomb's.</summary>
	int Place( int from, int by )
	{
		int count = s_list.Count;
		if ( count == 0 ) return -1;
		int place = from;
		while ( by != 0 )
		{
			place = by > 0 ? (place + 1) % count : (place + count - 1) % count;
			if ( place == _skipped && count > 1 ) continue;
			by -= Math.Sign( by );
		}
		return place;
	}

	/// <summary>Its keys (process_input, 0x85A300).</summary>
	void Keys( PlayerWeapons weapons )
	{
		bool back = Input.EscapePressed || Input.Pressed( "score" ) || Input.Keyboard.Pressed( "backspace" );
		Input.EscapePressed = false;
		int move = (Input.Pressed( "backward" ) || Input.Keyboard.Pressed( "downarrow" ) ? 1 : 0) - (Input.Pressed( "forward" ) || Input.Keyboard.Pressed( "uparrow" ) ? 1 : 0)
			- Math.Sign( Input.MouseWheel.y );
		int slot = Input.Pressed( "slot1" ) ? 0 : Input.Pressed( "slot2" ) ? 1 : Input.Pressed( "slot3" ) ? 2 : -1;

		if ( _warning )
		{
			// Ours: the warning asks once more; back again leaves, anything else stays
			if ( back ) Close( true );
			else if ( move != 0 || slot >= 0 ) _warning = false;
			return;
		}
		if ( back )
		{
			// Leaving the singularity bomb behind: MENU_WPN_CAB_SING_BOMB's warning first
			if ( _bombCarried && !weapons.Slots.Any( x => IsBomb( x.Data ) ) ) _warning = true;
			else Close( true );
			return;
		}
		// One place a press, and not while the list slides (the game goes on when the script calls back at the slide's end, rfg_wepon_cab_tween_end)
		if ( move != 0 && !Sliding )
		{
			int from = _current;
			_current = Place( _current, Math.Sign( move ) );
			if ( _current != from )
			{
				// SafehouseWeaponAnim: "down" is moving back, which slides the list down for the weapon above (played forward, the icons set
				// after); the next weapon plays it backward (the icons set first). The info panel is hidden till it ends, then comes back
				// 0.2 s into its animation; the arrow on the side moved to flies off.
				_slideFrom = from;
				_slideBack = move < 0;
				_slideAt = RealTime.Now;
				_infoAt = _slideAt + SlideTime - InfoSkip;
				_arrowsReset = true;
			}
			_ = GuerrillaSounds.Play( "HUD_SAFE_CABINET_SCROLL", null );
		}
		if ( slot >= 0 ) _ = PutInSlot( weapons, slot );
	}

	/// <summary>The weapon picked into a slot; a locked one, or one already there, not (Guerrilla's menu sound 0xB; its sound 4 when it goes in).</summary>
	async Task PutInSlot( PlayerWeapons weapons, int slot )
	{
		var item = s_list[_current];
		if ( !item.Unlocked ) return;
		if ( !await weapons.PutInCabinetSlot( item.Weapon, slot ) ) return;
		_shine = slot;
		_shineAt = RealTime.Now;
	}

	void Pause( bool on )
	{
		if ( on )
		{
			_timeScaleWas = Scene.TimeScale;
			Scene.TimeScale = Paused;
			foreach ( var sound in GuerrillaSounds.Playing )
			{
				if ( !sound.Handle.IsValid() || sound.Handle.Paused ) continue;
				sound.Handle.Paused = true;
				_hushed.Add( sound );
			}
			return;
		}
		Scene.TimeScale = _timeScaleWas;
		foreach ( var hushed in _hushed )
		{
			if ( !hushed.Handle.IsValid() ) continue;
			hushed.Handle.Paused = false;
			if ( !GuerrillaSounds.Playing.Contains( hushed ) ) GuerrillaSounds.Playing.Add( hushed );
		}
		_hushed.Clear();
	}

	// ---- The screen ----

	static float U => GuerrillaHud.FitUnit;
	static Vector2 S( Vector2 layout ) => GuerrillaHud.Fit( layout );
	static Texture Picture( string name ) => GuerrillaHud.Picture( name );
	static Vector2 Centred( Vector2 size ) => -size / 2;

	/// <summary>A tween's part done at a time: 0 before its start, 1 after its end (the document's tweens are all linear).</summary>
	static float Done( float time, float start, float duration ) => duration <= 0 ? (time >= start ? 1 : 0) : ((time - start) / duration).Clamp( 0, 1 );

	static float Mix( float from, float to, float done ) => from + (to - from) * done;
	static Vector2 Mix( Vector2 from, Vector2 to, float done ) => from + (to - from) * done;

	/// <summary>Whether the list is sliding (animate_down).</summary>
	bool Sliding => RealTime.Now - _slideAt < SlideTime;

	/// <summary>The weapon the list is drawn around: the one left while it slides down (the icons are set after), else the one picked.</summary>
	int Centre => Sliding && _slideBack ? _slideFrom : _current;

	/// <summary>A bitmap of the group being drawn (<see cref="_group"/>), with the document's fade.</summary>
	void Bitmap( ref Painter painter, string picture, Vector2 anchor, Vector2 size, Vector2 scale, float turn, Vector2 offset, Color tint )
	{
		float alpha = tint.a * _group.Alpha * _fade;
		if ( alpha <= 0 || _group.Scale <= 0 ) return;
		GuerrillaHud.Bitmap( ref painter, picture, _group.Place( anchor ), size, scale * _group.Scale, turn, offset, tint.WithAlpha( alpha ) );
	}

	/// <summary>A text of the group being drawn (<see cref="_group"/>), with the document's fade.</summary>
	void Words( ref Painter painter, string font, string text, Vector2 anchor, Vector2 scale, Color tint, float? align = null )
	{
		float alpha = tint.a * _group.Alpha * _fade;
		if ( alpha <= 0 || _group.Scale <= 0 ) return;
		GuerrillaHud.Words( ref painter, font, text, _group.Place( anchor ), scale * _group.Scale, tint.WithAlpha( alpha ), align );
	}

	public void Draw( ref Painter painter )
	{
		if ( !Open || !_player.IsValid() || _player.GetComponent<PlayerWeapons>() is not { } weapons || s_list.Count == 0 ) return;
		_fade = Done( RealTime.Now, _openedAt, FadeIn );
		_group = Group.Plain;
		DrawInfo( ref painter );
		DrawList( ref painter );
		DrawHint( ref painter );
		DrawSlots( ref painter, weapons );
		DrawTitle( ref painter );
		_fade = 1;
		if ( _warning ) DrawWarning( ref painter );
	}

	/// <summary>weapons_title_main: the debris behind, the header's bars, the dags and the title (MENU_GH_AMMO_BOX "AMMO CRATE" or TOOLTIP_LOCKER "WEAPONS LOCKER").</summary>
	void DrawTitle( ref Painter painter )
	{
		var t = new Vector2( 0.912598f, 60.311f );
		Bitmap( ref painter, "ui_hud_mission_debris_bg", t + new Vector2( 507.087f, -41.311f ), new( 426, 136 ), new( 1.2f, -1.2f ), MathF.PI, default, Color.White );
		Bitmap( ref painter, "ui_hud_mission_header_bg", t + new Vector2( 520.087f, 21.689f ), new( 582, 23 ), new( -1.2f, 1.2f ), 0, default, Color.White );
		Bitmap( ref painter, "ui_hud_mission_header_bg", t + new Vector2( 495.087f, 21.689f ), new( 582, 23 ), new( -1.2f, 1.2f ), 0, default, Color.White );
		var dim = new Color( 0.27451f, 0.27451f, 0.27451f );
		Words( ref painter, "font_header", Word( _crate ? "MENU_GH_AMMO_BOX" : "TOOLTIP_LOCKER" ), t + new Vector2( 106.087f, 22.689f ), new( 0.7f ), Color.Black );
		Bitmap( ref painter, "ui_hud_dags2", t + new Vector2( -0.912598f, 50.689f ), new( 240, 25 ), Vector2.One, 0, default, dim );
		Bitmap( ref painter, "ui_hud_dagsfade", t + new Vector2( 312.087f, 75.689f ), new( 80, 25 ), new( -1, -1 ), 0, default, dim );
	}

	/// <summary>
	/// weapons_main: the four plates as the weapon select has them, each slot's weapon on it and the rounds it will have, the keys for the three
	/// slots, and the plate just filled lit and shining (weapon_plate_highlight, weapon_shine). Vint draws the deeper first, and of the same
	/// depth the first listed on top: backgrounds (10), the rounds (9), the plates (8: the highlight, the plates, the icons), the keys (2), the dust
	/// and the shine. As it opens (fade_in) the backgrounds, then the plates, the keys and the rounds grow in from a tenth of their size, one after
	/// another, and the dust falls once past them and fades.
	/// </summary>
	void DrawSlots( ref Painter painter, PlayerWeapons weapons )
	{
		float t = RealTime.Now - _openedAt;
		var w = new Vector2( 1049.4f, 553.201f );

		// weapon_bg_main: a tenth till 0.51 s, then full in 0.12 s; seen from 0.49 s, fading in over 0.14 s
		var back = w + new Vector2( -3.13199f, -9.8312f );
		_group = new Group( back, t < 0.505539f ? 0.1f : Mix( 0.1f, 1, Done( t, 0.505539f, 0.115349f ) ), Done( t, 0.48851f, 0.140595f ) );
		foreach ( var (at, turn) in new[] { (new Vector2( 70.799f, 68.008f ), MathF.PI), (new Vector2( -57.467f, 80.008f ), -MathF.PI / 2), (new Vector2( 56.933f, -59.9922f ), MathF.PI / 2), (new Vector2( -71.336f, -47.961f ), 0f) } )
			Bitmap( ref painter, "ui_hud_weapon_bg", back + at, new( 143, 118 ), Vector2.One, turn, new( -71.5f, -59 ), Color.White );

		// weapon_ammo_count: a tenth, then from 0.63 s half to full in 0.1 s; each slot's group (weapon_ammo_group_1 to 3) seen from about 0.64 s
		var slots = weapons.CabinetSlots();
		var counts = w + new Vector2( 5.66641f, -4.66666f );
		float countScale = t < 0.631545f ? 0.1f : Mix( 0.5f, 1, Done( t, 0.631545f, 0.0993351f ) );
		float[] countsFrom = { 0.638218f, 0.633546f, 0.647622f };
		for ( int n = 0; n < 3; n++ )
		{
			if ( slots[n] is not { } slot ) continue;
			_group = new Group( counts, countScale, t < countsFrom[n] ? 0 : 1 );
			var (group, behind, turn, text, align) = Counts[n];
			Bitmap( ref painter, "ui_hud_weapon_number_bg", counts + group + behind, new( 70, 96 ), Vector2.One, turn, Centred( new( 70, 96 ) ), Color.White );
			int rounds = RoundsAfter( slot.Data );
			if ( rounds < 0 || slot.Endless )
			{
				// No limit: its "8" turned a quarter
				var anchor = counts + group + text;
				var at = S( _group.Place( anchor ) );
				using ( painter.Scope() )
				{
					painter.Transform = Matrix.CreateRotationZ( 90, new Vector3( at.x, at.y, 0 ) );
					Words( ref painter, "font_numbers", "8", anchor, Vector2.One, Numbers, 0 );
				}
			}
			else Words( ref painter, "font_numbers", rounds.ToString(), counts + group + text, Vector2.One, Numbers, align );
		}

		// weapon_plates_main: a tenth till 0.56 s, then full in 0.12 s; seen from 0.55 s
		var plates = w + new Vector2( -6.2f, -8 );
		_group = new Group( plates, t < 0.56105f ? 0.1f : Mix( 0.1f, 1, Done( t, 0.56105f, 0.116378f ) ), t < 0.553543f ? 0 : 1 );
		// The highlight (depth 2, under the plates): it rests on the first plate; on the plate just filled, turned for it (90, 180, 270 degrees),
		// it pulses five times, growing to 1.5 as it fades, and is gone
		if ( _shine < 0 )
			Bitmap( ref painter, "ui_hud_weapon_plate", plates + new Vector2( -76.5f, 4.5f ), new( 106, 121 ), Vector2.One, MathF.PI / 2, Centred( new( 106, 121 ) ), Color.White );
		else
		{
			float pulse = (RealTime.Now - _shineAt) / PulseTime;
			if ( pulse < Pulses )
			{
				float part = pulse - MathF.Floor( pulse );
				Bitmap( ref painter, "ui_hud_weapon_plate", plates + Plates[_shine].At, new( 106, 121 ), new( 1 + 0.5f * part ), (_shine + 1) * MathF.PI / 2, Centred( new( 106, 121 ) ), Color.White.WithAlpha( 1 - part ) );
			}
		}
		for ( int n = 0; n < 4; n++ )
			Bitmap( ref painter, "ui_hud_weapon_plate", plates + Plates[n].At, new( 106, 121 ), Vector2.One, Plates[n].Turn, Centred( new( 106, 121 ) ), n == 3 ? new Color( 0.231373f, 0.231373f, 0.231373f ) : Color.White );
		var hammer = weapons.Sledgehammer;
		for ( int n = 0; n < 4; n++ )
			if ( (n < 3 ? slots[n] : hammer) is { } slot )
				Bitmap( ref painter, slot.Data.Icon, plates + Plates[n].Icon, new( 78, 78 ), new( 0.8f ), 0, Centred( new( 78, 78 ) ), n == 3 ? new Color( 0.301961f, 0.301961f, 0.301961f ) : Color.White );

		// weapon_button_art_main: a tenth till 0.61 s, then full in 0.08 s; seen from 0.61 s
		var keys = w + new Vector2( -3.401f, -4.30879f );
		_group = new Group( keys, t < 0.0145349f ? 1 : t < 0.612529f ? 0.1f : Mix( 0.1f, 1, Done( t, 0.612529f, 0.0767108f ) ), t < 0.612436f ? 0 : 1 );
		foreach ( var (_, shadow, _) in Keys3 )
			Bitmap( ref painter, "ui_hud_circle_shadow", keys + shadow, new( 32, 32 ), new( 2 ), 0, Centred( new( 32, 32 ) ), Color.White );
		bool locked = s_list[_current] is { Unlocked: false };
		foreach ( var (button, _, key) in Keys3 )
			Bitmap( ref painter, key, keys + button, new( 32, 32 ), Vector2.One, 0, Centred( new( 32, 32 ) ), locked ? new Color( Lock, Lock, Lock ) : Color.White );

		// weapon_dust_group: from 0.64 s it falls 267 units over 2.4 s as it fades, and is gone
		float dustAlpha = t < 0.645741f ? 0 : 1 - Done( t, 0.645741f, 2.38245f );
		if ( dustAlpha > 0 )
		{
			var start = new Vector2( -189.268f, -162.585f );
			var dust = w + (t < 0.641669f ? start : Mix( start, new Vector2( -181.935f, 104.082f ), Done( t, 0.641669f, 2.40015f ) ));
			_group = new Group( dust, 1, dustAlpha );
			foreach ( var (at, scale) in new[] { (new Vector2( 207.333f, 212 ), 0.666667f), (new Vector2( 53.3333f, 165.333f ), 0.666667f), (new Vector2( 247.333f, 78 ), 0.666667f), (new Vector2( 144.634f, 66.6258f ), 1f) } )
				Bitmap( ref painter, "ui_hud_dust", dust + at, new( 70, 124 ), new( scale ), 0, Centred( new( 70, 124 ) ), Color.White );
		}
		_group = Group.Plain;

		// The shine where the script puts it, the plate's own place in weapons_main: it grows from 1 to 2 as it fades over half a second
		if ( _shine >= 0 && RealTime.Now - _shineAt < ShineTime )
		{
			float done = Done( RealTime.Now, _shineAt, ShineTime );
			Bitmap( ref painter, "ui_hud_alert_shine", w + Plates[_shine].At, new( 79, 79 ), new( 1 + done ), 0, Centred( new( 79, 79 ) ), Color.White.WithAlpha( 1 - done ) );
		}
	}

	/// <summary>weapons_hint_main: its black box and debris, and Guerrilla's back: the Esc key's picture (key_124 on ui_bms_pc_buttons) and the document's DONE.</summary>
	void DrawHint( ref Painter painter )
	{
		var h = new Vector2( 95.5f, 589 );
		Bitmap( ref painter, "ui_hud_base_square", h + new Vector2( -97.5f, 65 ), Vector2.One, new( 303.286f, 66.1429f ), 0, default, Color.Black );
		Bitmap( ref painter, "ui_hud_weapon_bg", h + new Vector2( 316.5f, 164 ), new( 143, 118 ), new( 0.812188f, 0.845036f ), -MathF.PI, default, Color.White );
		Bitmap( ref painter, "ui_hud_mission_debris_bg", h + new Vector2( 324.5f, 142 ), new( 426, 136 ), Vector2.One, MathF.PI, default, Color.White );
		Bitmap( ref painter, BackKey, h + new Vector2( 104.5f, 41 ), new( 32, 32 ), Vector2.One, 0, default, Color.White );
		Words( ref painter, "font_body", HintText, h + new Vector2( 141.5f, 44 ), new( 0.8f, 0.9f ), Orange );
	}

	/// <summary>Guerrilla's PC picture of the Esc key, on ui_bms_pc_buttons.</summary>
	const string BackKey = "key_124";

	/// <summary>
	/// weapon_list_main: five of the list around the one picked (list_group1 to 5, offsets -2 to 2; list_group0, -3, rests unseen and comes in as
	/// the list slides down), sliding a place as the pick moves (animate_down, a third of a second), its arrows (the one on the side moved to flies off
	/// and fades in a quarter of a second, then is put back), "n / count" and WEAPON.
	/// </summary>
	void DrawList( ref Painter painter )
	{
		var l = new Vector2( 439.5f, 361 );
		Bitmap( ref painter, "ui_hud_dust1", l + new Vector2( -115.5f, 55 ), new( 195, 120 ), new( 1, 1.19774f ), -3.05432f, default, Color.White );
		// How far animate_down has gone: played forward for the weapon above, backward for the one below
		float done = Sliding ? Done( RealTime.Now, _slideAt, SlideTime ) : 0;
		if ( Sliding && !_slideBack ) done = 1 - done;
		int centre = Centre;
		// The deeper ones first (depth 3, 2, 1, 0), and of the same depth the later listed: the one picked is on top
		foreach ( int n in new[] { 0, 5, 1, 4, 2, 3 } )
		{
			var (fromAt, fromScale, fromGrey, fromAlpha) = ListRest[n];
			var (toAt, toScale, toGrey, toAlpha) = ListMoved[n];
			float alpha = Mix( fromAlpha, toAlpha, done );
			int place = Place( centre, n - 3 );
			if ( alpha <= 0 || place < 0 ) continue;
			var item = s_list[place];
			float grey = Mix( fromGrey, toGrey, done );
			var tint = new Color( grey, grey, grey );
			var middle = l + Mix( fromAt, toAt, done );
			_group = new Group( middle, Mix( fromScale, toScale, done ), alpha );
			Bitmap( ref painter, "ui_hud_weapon_plate", middle, new( 106, 121 ), Vector2.One, 2.35619f, Centred( new( 106, 121 ) ), tint );
			Bitmap( ref painter, Data( item.Weapon )?.Icon, middle, new( 78, 78 ), new( 0.8f ), 0, Centred( new( 78, 78 ) ), tint );
			if ( !item.Unlocked ) Bitmap( ref painter, "ui_ach_lock", middle + new Vector2( 0, -0.666664f ), new( 84, 84 ), new( 0.8f ), 0, Centred( new( 84, 84 ) ), tint );
		}
		_group = Group.Plain;
		int count = s_list.Count - (_skipped >= 0 ? 1 : 0), index = centre + 1 - (_skipped >= 0 && _skipped < centre ? 1 : 0);
		Words( ref painter, "font_numbers", $"{index} / {count}", l + new Vector2( -139.5f, -1 ), new( 1.5f ), Orange, 1 );
		Words( ref painter, "font_body", Word( "MENU_WEAPON" ), l + new Vector2( -139.5f, -31 ), new( 0.7f ), new Color( 0.682353f, 0.341176f, 0 ), 1 );

		// The arrows, over all (depth -1): Guerrilla's corner, two orange bars and a smudge of dust behind, in its frame and turned with it. The down
		// arrow is at x -42.5 in the document and -42 once the script has put it back.
		foreach ( var (down, rest, gone, turn) in new[]
		{
			(false, new Vector2( -50, -91 ), new Vector2( -50, -150 ), 0.785398f),
			(true, new Vector2( _arrowsReset ? -42 : -42.5f, 81 ), new Vector2( -42, 150 ), -2.35619f),
		} )
		{
			var at = rest;
			float alpha = 1;
			if ( Sliding && down == _slideBack )
			{
				float flown = Done( RealTime.Now, _slideAt, ArrowTime );
				at = Mix( new Vector2( down ? -42 : -50, rest.y ), gone, flown );
				alpha = 1 - flown;
			}
			_group = new Group( default, 1, alpha );
			var arrow = l + at;
			Bitmap( ref painter, "ui_hud_dust1", arrow + Turned( new Vector2( -2.5f, 29 ), turn ), new( 195, 120 ), new( 0.2f, 0.5f ), turn - 2.21657f, default, Color.White );
			Bitmap( ref painter, "ui_hud_target_corner", arrow, new( 57, 48 ), Vector2.One, turn, Centred( new( 57, 48 ) ), Color.White );
			var bar = arrow + Turned( new Vector2( 0.5f, -4 ), turn );
			Bitmap( ref painter, "ui_hud_base_square", bar, Vector2.One, new( 3, 20 ), turn, default, Orange );
			Bitmap( ref painter, "ui_hud_base_square", bar, Vector2.One, new( 20, 3 ), turn, default, Orange );
		}
		_group = Group.Plain;
	}

	static Vector2 Turned( Vector2 v, float turn ) => new( v.x * MathF.Cos( turn ) - v.y * MathF.Sin( turn ), v.x * MathF.Sin( turn ) + v.y * MathF.Cos( turn ) );

	/// <summary>
	/// weapon_info_main: in its 500 x 200 mask, its backgrounds, the picked weapon's name, the ammo it will have (a crate's with Guerrilla's logo; one
	/// on sale "PURCHASE AT UPGRADE TABLE"; none for one without), its team's logo and the dirt over it all. Its upgrades' line stays empty: TestGame
	/// has none. Hidden while the list slides; show_info_anim brings it in as it opens and after each slide (from 0.2 s in): the debris sweeps in, the
	/// black box opens downward, the name and ammo slide in from the left as they fade in, the dags slide across, the dust grows, the logo fades in.
	/// Where its tweens end is where it stays (a little off the elements' own places: the name at 62, 51, not 69, 55).
	/// </summary>
	void DrawInfo( ref Painter painter )
	{
		if ( Sliding ) return;
		float t = RealTime.Now - _infoAt;
		var q = new Vector2( 405, 274 );
		var item = s_list[_current];
		var weapon = Data( item.Weapon );
		using ( painter.Scope() )
		{
			painter.Clip( new Rect( S( q ), new Vector2( 500, 200 ) * U ), default );
			// weapon_info_bg_group, stretched 1.03132 across
			var g = q + new Vector2( 26, 29 );
			const float across = 1.03132f;
			Vector2 G( Vector2 v ) => g + new Vector2( v.x * across, v.y );
			// bg6 and bg5, the dust: seen from a third of a second, growing from nothing in 0.2 s
			if ( t >= 0.33333f )
			{
				float grow = Done( t, 0.33333f, 0.199998f );
				Bitmap( ref painter, "ui_hud_dust1", G( new( 263.829f, 54.6735f ) ), new( 195, 120 ), new( 1.32686f * grow * across, grow ), 0.244346f, new( -171, -54 ), Color.White );
				Bitmap( ref painter, "ui_hud_dust1", G( new( 96.8295f, 26.6735f ) ), new( 195, 120 ), new( grow * across, grow ), 0.244346f, default, Color.White );
			}
			// bg4, the black box: opening downward from 0.17 s
			float open = Done( t, 0.166665f, 0.166665f );
			Bitmap( ref painter, "ui_hud_base_square", G( new( 25.8295f, 40.6735f ) ), Vector2.One, new( -263f * across, -47f * open ), MathF.PI, default, Color.Black );
			// bg3, debris: seen from 0.17 s, growing from nothing from 0.2 s
			if ( t >= 0.166665f )
			{
				var size = t < 0.199998f ? new Vector2( 0.887324f, 1 ) : Mix( Vector2.Zero, new Vector2( 0.887324f, 1 ), Done( t, 0.199998f, 0.166665f ) );
				Bitmap( ref painter, "ui_hud_mission_debris_bg", G( new( 304.829f, 68.6735f ) ), new( 426, 136 ), new( size.x * across, size.y ), -0.0872666f, new( -413, -78 ), Color.White );
			}
			// bg2: seen from 0.2 s, moving into place in 0.1 s
			if ( t >= 0.199998f )
				Bitmap( ref painter, "ui_hud_weapon_bg", G( Mix( new Vector2( 337.94f, 147.895f ), new Vector2( 383.829f, 144.673f ), Done( t, 0.199998f, 0.099999f ) ) ), new( 143, 118 ), new( 0.90676f * across, 1.00565f ), MathF.PI, default, Color.White );
			// bg1, debris: sweeping in from the left in 0.17 s
			Bitmap( ref painter, "ui_hud_mission_debris_bg", G( Mix( new Vector2( 100, 122 ), new Vector2( 423, 122 ), Done( t, 0, 0.166665f ) ) ), new( 426, 136 ), new( across, 1 ), MathF.PI, default, Color.White );

			// The team's logo, fading in from 0.37 s over a third of a second, and its shadow from 0.37 s
			string logo = weapon?.Values.Text( "default_team" )?.Trim().ToLowerInvariant() switch
			{
				"guerilla" => "ui_hud_guerilla_logo_large",
				"edf" => "ui_hud_edf_logo_large",
				"ultor" => "ui_hud_ultor_logo",
				"marauder" => "ui_hud_marauder_logo",
				_ => null,
			};
			Bitmap( ref painter, logo, q + new Vector2( 324, 87 ), new( 36, 47 ), new( 1.5f ), 0, Centred( new( 36, 47 ) ), new Color( 0.431373f, 0.431373f, 0.431373f, Done( t, 0.366663f, 0.33333f ) ) );
			if ( t >= 0.366663f )
				Bitmap( ref painter, "ui_hud_health_gradient", q + new Vector2( 369, 126 ), new( 61, 124 ), new( 1.62295f, 0.6f ), MathF.PI, default, Color.Black );

			// info_dags_group: sliding across from 0.33 s
			var dags = q + Mix( new Vector2( 144, 117 ), new Vector2( 396, 117 ), Done( t, 0.33333f, 0.166665f ) );
			var dim = new Color( 0.301961f, 0.301961f, 0.301961f );
			Bitmap( ref painter, "ui_hud_dags2", dags + new Vector2( -350, -11 ), new( 240, 25 ), new( 0.8f ), 0, default, dim );
			Bitmap( ref painter, "ui_hud_dagsfade", dags + new Vector2( -112, 8 ), new( 80, 25 ), new( -0.8f, -0.8f ), 0, default, dim );
			Bitmap( ref painter, "ui_hud_health_gradient", dags + new Vector2( -79, 12 ), new( 61, 124 ), new( 5, 0.2f ), MathF.PI, default, Color.Black );

			if ( weapon is not null )
			{
				// The name and the ammo: off to the left till 0.23 s, then sliding in as they fade in, in a sixth of a second
				float come = Done( t, 0.233331f, 0.166665f );
				bool waiting = t < 0.233331f;
				string shown = ShownName( weapon );
				var nameAt = waiting ? new Vector2( -500, 51 ) : Mix( new Vector2( -500, 51 ), new Vector2( 62, 51 ), come );
				Words( ref painter, "font_body", shown, q + nameAt, new( 0.8f ), Orange.WithAlpha( waiting ? 1 : come ) );
				var ammoAt = q + (waiting ? new Vector2( -100, 72 ) : Mix( new Vector2( -100, 77 ), new Vector2( 64, 77 ), come ));
				var yellow = new Color( 0.976471f, 0.737255f, 0.0235294f, waiting ? 1 : come );
				int rounds = RoundsAfter( weapon );
				if ( !item.Unlocked ) Words( ref painter, "font_body", Word( "MENU_WC_UPGRADE_AVAILABLE" ), ammoAt, new( 0.9f ), yellow );
				else if ( rounds >= 0 && !_crate ) Words( ref painter, "font_body", rounds.ToString(), ammoAt, new( 0.9f ), yellow );
				else if ( rounds >= 0 )
				{
					// "[format][scale:0.5][image:ui_hud_guerilla_logo_white][/format] %i": the logo at half its size, then the number
					float logoWidth = 0;
					if ( Picture( "ui_hud_guerilla_logo_white" ) is { } white )
					{
						var size = white.Size / (Edition.Ident == "rfgr" ? 4 : 1) * 0.5f * 0.9f;
						Bitmap( ref painter, "ui_hud_guerilla_logo_white", ammoAt, size, Vector2.One, 0, default, yellow );
						logoWidth = size.x;
					}
					float space = (GuerrillaFont.Get( "font_body" )?.Width( " " ) ?? 0) * 0.9f;
					Words( ref painter, "font_body", rounds.ToString(), ammoAt + new Vector2( logoWidth + space, 0 ), new( 0.9f ), yellow );
				}
			}
			foreach ( var at in new[] { new Vector2( 76, 37 ), new Vector2( 132, 44 ), new Vector2( 190, 43 ) } )
				Bitmap( ref painter, "ui_hud_dirt2", q + at, new( 99, 104 ), new( 1.03737f, 0.661538f ), 0, default, Color.White.WithAlpha( 0.5f ) );
		}
	}

	/// <summary>Ours: Guerrilla's warning (MENU_WPN_CAB_SING_BOMB) in a black box over the middle, with its back key to leave all the same.</summary>
	void DrawWarning( ref Painter painter )
	{
		var box = new Rect( S( new Vector2( 340, 300 ) ), new Vector2( 600, 120 ) * U );
		GuerrillaHud.Fill( ref painter, box, Color.Black.WithAlpha( 0.85f ) );
		var font = GuerrillaFont.Get( "font_body" );
		if ( font is null ) return;
		// Its words over as many lines as they need, 560 units wide at 0.8
		var lines = new List<string>();
		var line = "";
		foreach ( var word in Word( "MENU_WPN_CAB_SING_BOMB" ).Split( ' ', '\n' ) )
		{
			string longer = line.Length == 0 ? word : $"{line} {word}";
			if ( line.Length > 0 && font.Width( longer ) * 0.8f > 560 )
			{
				lines.Add( line );
				line = word;
			}
			else line = longer;
		}
		lines.Add( line );
		float height = font.Height * 0.8f;
		for ( int n = 0; n < lines.Count; n++ ) Words( ref painter, "font_body", lines[n], new Vector2( 360, 315 + n * height ), new( 0.8f ), Color.White );
		Bitmap( ref painter, BackKey, new Vector2( 360, 386 ), new( 32, 32 ), Vector2.One, 0, default, Color.White );
		Words( ref painter, "font_body", Word( "MENU_BACK" ), new Vector2( 397, 389 ), new( 0.8f ), Orange );
	}
}
