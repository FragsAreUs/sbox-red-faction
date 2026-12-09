namespace RfgMountTest;

/// <summary>
/// What the weapon shows on the screen, as Guerrilla's HUD does (drawn by <see cref="GuerrillaHud"/>):
/// - its reticle in the middle, in Guerrilla's yellow (rfg_ui_hud_reticles: reticle_main at 640 360, reticule_target), faint when it is
///   out of ammunition; its reticles don't widen with the spread on foot, so that is only shown for testing;
/// - its ammunition just right of the reticle (ammo_main): what is in the magazine, and the rest in a box (ui_hud_reti_ammobox1 to 3 by
///   its digits), in Guerrilla's font_numbers with black shadows, red and pulsing when the magazine is low; Guerrilla's "8" turned for
///   no limit; for what is thrown only how many are left; none for melee weapons or the repair tool, which has its overheat meter there instead;
/// - Guerrilla's weapon select at the bottom right (rfg_ui_hud_weapon_sel, see DrawSelect): four plates in a cross, one for each place of his
///   inventory (PlayerWeapons.InPlace: 0 left, key 1; 1 up, 2; 2 right, 3; 3 down, the hammer's, 4), each with its weapon's icon and rounds, the
///   keys in the middle, the chosen weapon's name beside it; shown for 3 s after the weapon changes (Guerrilla's 1 s; "rfg_weapon_wheel_time" sets
///   it), and for 3 s after the weapon cabinet gives rounds (ShowSelect).
/// A propane tank in his hands shows none of them (see Draw and OnUpdate).
/// </summary>
public sealed class WeaponHud : Component
{
	public PlayerWeapons Weapons { get; set; }

	/// <summary>Shows how far shots stray as a ring.</summary>
	[ConVar( "rfg_spread" )]
	public static bool ShowSpread { get; set; }

	/// <summary>Below this share of a magazine it is low (Guerrilla's reload warning comes from its game code, not read yet).</summary>
	const float Low = 0.25f;

	/// <summary>Guerrilla's yellow and its warning red (ammo_main's tints), the reticle's alpha and its alpha when it can't fire (ALPHA_MAX_RETIC, ALPHA_INACTIVE_RETIC).</summary>
	static readonly Color Yellow = new( 0.92f, 0.80f, 0 ), Warning = new( 0.75f, 0, 0 );
	const float ReticleAlpha = 0.67f, ReticleInactive = 0.15f;

	/// <summary>The weapon select's place (weapons_main, scaled 0.8).</summary>
	static readonly Vector2 SelectAt = new( 1064.4f, 571.201f );
	const float SelectScale = 0.8f;

	/// <summary>
	/// How long the select stays up after the weapon changes, in seconds: Ours 3, Guerrilla's 1. Its weapon menu opens with 1 s as a place's
	/// key is pressed (control_gameplay_process, ovl_inventory_open(CBA_WEAPON_MENU_DOWN, 1.0) at 0x700EA7), sets 1 s again for each key while it
	/// is open (ovl_inventory::process, 0x8DDF96) and counts it down a second a second from there (0x8DE187-0x8DE308), the grow-in included:
	/// nothing waits for it. When it is up the script hides the select at once (ws_weapon_show: no fade out). So of Guerrilla's second the plates
	/// take the first 0.31 s to grow in and light, and the name shows only from 0.81 s, too short to read: 3 s played best.
	/// </summary>
	[ConVar( "rfg_weapon_wheel_time", ConVarFlags.Saved, Min = 0.5f, Max = 10 )]
	public static float SelectShown { get; set; } = 3;

	/// <summary>
	/// The document's clock: as the select opens the script sets it to 0.4 s and starts fade_in from there (ws_weapon_show), and lights the plates
	/// when fade_in's last tween ends (weapon_button_alpha_tween_2, 0.612436 + 0.101628 s: ws_fade_in_end).
	/// </summary>
	const float ClockFrom = 0.4f, LitAt = 0.714064f;

	static readonly Color Grey = new( 0.5f, 0.5f, 0.5f ), Numbers = new( 0.784314f, 0.603922f, 0.0196078f ), Orange = new( 1, 0.501961f, 0 );

	/// <summary>The select's plates (weapon_plate_01 to 04 in weapon_plates_main at -6.2 -8), their icons, and their ammunition's backgrounds and texts (weapon_ammo_group_n + weapon_ammo_count's anchors).</summary>
	static readonly (Vector2 At, float Turn)[] Plates = { (new( -76.4f, 3.8f ), 1.5533f), (new( 0.1714f, -75.4f ), 3.1241f), (new( 79, 1.6f ), -1.5708f), (new( 2, 72 ), 0) };
	static readonly Vector2[] Icons = { new( -78.1909f, 5.2087f ), new( 0, -76 ), new( 82.4f, 2.4f ), new( 4, 76 ) };
	static readonly (Vector2 Text, Vector2 Back, float Turn, Vector2 Scale)[] Counts =
	{
		(new( -193.692f + 58.8808f, -1.8346f + 62.6628f ), new( -193.692f + 46.7801f, -1.8346f + 68.5625f ), -2.4435f, new( 1.1629f, 1.1594f )),
		(new( -131.27f + 62.723f, -179.081f + 58.5942f ), new( -131.27f + 51.9667f, -179.081f + 50.9215f ), -0.925f, new( 1.0795f, 1.1955f )),
		(new( 53.0512f + 51.0011f, -125.824f + 68.8014f ), new( 53.0512f + 59.5674f, -125.824f + 55.7009f ), 0.5934f, new( 1.0547f, 1.2059f )),
		(new( -6.0796f + 42.8352f, 57.1877f + 47.6353f ), new( -6.0796f + 60.5674f, 57.1877f + 56.7013f ), -4.119f, Vector2.One),
	};
	static readonly Vector2 PlatesAt = new( -6.2f, -8 ), CountsAt = new( 5.6664f, -4.6667f ), BackAt = new( -3.132f, -9.8312f );
	static readonly (Vector2 At, float Turn, Vector2 Scale)[] Backs =
	{
		(new( -71.336f, -47.961f ), 0, Vector2.One), (new( 56.933f, -59.9922f ), 1.5708f, Vector2.One),
		(new( -67.467f, 70.008f ), -1.5708f, new( 1.2731f, 1.2642f )), (new( 70.799f, 68.008f ), 3.1416f, Vector2.One),
	};

	/// <summary>When each place's rounds (weapon_ammo_group_1 to 4) come into sight in fade_in.</summary>
	static readonly float[] CountsFrom = { 0.638218f, 0.633546f, 0.647622f, 0.647096f };

	/// <summary>
	/// The keys in the middle (weapon_button_art_main at -3.401 -4.30879): weapon_a, _x, _y and _b_button at the bottom, left, top and right, given
	/// the pictures of the keys for the weapon menu's down, left, up and right (CBA_WEAPON_MENU_*, hud_ui_weapons_process_weapon_select_buttons
	/// 0x898FE0): on a PC 4, 1, 2 and 3 (ui_bms_pc_buttons), as the weapon cabinet shows them. Their shadows: weapon_button_shadow_01 to 04.
	/// </summary>
	static readonly (Vector2 At, string Key)[] Keys = { (new( 0, 23.5f ), "key_89"), (new( -29.1428f, 1 ), "key_20"), (new( -0.0713997f, -21.7857f ), "key_43"), (new( 27.6429f, -0.42857f ), "key_66") };
	static readonly Vector2[] KeyShadows = { new( -38.4444f, 1.95557f ), new( -1.55563f, -31.2f ), new( 39.6f, 0.888867f ), new( 1.91117f, 36.6222f ) };
	static readonly Vector2 KeysAt = new( -3.401f, -4.30879f );

	/// <summary>weapon_dust_4 to _1 (ui_hud_dust) in weapon_dust_group, and where fade_in takes the group from and to.</summary>
	static readonly (Vector2 At, float Scale)[] Dust = { (new( 207.333f, 212 ), 0.666667f), (new( 53.3333f, 165.333f ), 0.666667f), (new( 247.333f, 78 ), 0.666667f), (new( 144.634f, 66.6258f ), 1) };
	static readonly Vector2 DustFrom = new( -189.268f, -162.585f ), DustTo = new( -181.935f, 104.082f );

	/// <summary>A group of the select as it is drawn now, as the weapon cabinet's: its anchor (in weapons_main's units), its scale and its alpha, which its elements take on.</summary>
	readonly record struct Group( Vector2 At, float Scale, float Alpha )
	{
		public static readonly Group Plain = new( default, 1, 1 );

		/// <summary>An element's anchor, given as if the group were at its own size, where the group's scale puts it.</summary>
		public Vector2 Place( Vector2 anchor ) => At + (anchor - At) * Scale;
	}

	Group _group = Group.Plain;
	Vector2 _main;
	float _unit;

	// The weapon in his hands and the one before it (Guerrilla's last equipped weapon); how long the select has yet, when it opened, whether this
	// opening has lit its plates (the script's Tween_is_done) and when; the places it lit last (Slot, P_slot: kept between openings, as the
	// plates keep their tints), whether it has ever lit them, and the name it shows
	PlayerWeapons.Slot _shown, _last;
	bool _shownCarried, _done, _everLit;
	float _selectFor, _openedAt, _litAt;
	int _lit = -1, _was = -1;
	string _name;

	protected override void OnUpdate()
	{
		if ( !Weapons.IsValid() ) return;
		var current = Weapons.Current;
		if ( current != _shown )
		{
			// Not as he picks up, throws or sets down a tank: Guerrilla's select shows only while its weapon menu is open (ovl_inventory sets the flag
			// hud_ui_weapons_process_weapon_select_info reads, 0x2C4CB3C), never for a pickup
			bool carried = current is not null && current == Weapons.Carried;
			if ( _shown is not null && current is not null && !carried && !_shownCarried )
			{
				_last = _shown;
				ShowSelect( SelectShown );
			}
			_shown = current;
			_shownCarried = carried;
		}
		if ( _selectFor <= 0 ) return;
		_selectFor -= Time.Delta;
		if ( _selectFor <= 0 )
		{
			_ = GuerrillaSounds.Play( "SYS_WEP_SELECT_CLOSE", null );
			return;
		}
		// WeaponShowInfo's places: the one in his hands and the one before, which is his own when the one his last weapon was in is empty
		// (0x8DE29F-0x8DE2BF); the script lights them once fade_in is done, and again whenever they change
		int chosen = Weapons.PlaceOf( current ), before = Weapons.PlaceOf( _last );
		if ( before < 0 ) before = chosen;
		if ( _done ? chosen != _lit || before != _was : RealTime.Now - _openedAt >= LitAt - ClockFrom ) Light( chosen, before );
	}

	/// <summary>
	/// Shows the select for that long, as Guerrilla's weapon menu opens just to be seen (ovl_inventory_open(-1, time), 0x8DDB80: its Display mode,
	/// shown while that time lasts). The weapon cabinet opens it for 3 s as it gives the rounds; a weapon changed meanwhile doesn't cut that short.
	/// Opening, it plays SYS_WEP_SELECT_OPEN and starts fade_in again (ws_weapon_show).
	/// </summary>
	public void ShowSelect( float seconds )
	{
		if ( _selectFor <= 0 )
		{
			_ = GuerrillaSounds.Play( "SYS_WEP_SELECT_OPEN", null );
			_openedAt = RealTime.Now;
			_done = false;
		}
		_selectFor = Math.Max( _selectFor, seconds );
	}

	/// <summary>
	/// actual_weapon_show once fade_in is done: the chosen place's plate lit and 1.1 times as big, the one before lit, the rest grey (0.5); the
	/// icons at 0.7, the chosen one 0.9 and the one before 0.8, which wins when they are one (handle_icon_scale); the highlight onto the chosen
	/// plate, its shine and its name started again (handle_highlight); and the chosen place's sound: SYS_WEP_SELECT_A for the top, B the right,
	/// X the bottom, Y the left.
	/// </summary>
	void Light( int chosen, int before )
	{
		(_lit, _was, _done, _everLit, _litAt) = (chosen, before, true, true, RealTime.Now);
		_name = chosen >= 0 && Weapons.InPlace( chosen ) is { } slot ? WeaponCabinet.ShownName( slot.Data ) : null;
		_ = GuerrillaSounds.Play( chosen switch { 1 => "SYS_WEP_SELECT_A", 2 => "SYS_WEP_SELECT_B", 3 => "SYS_WEP_SELECT_X", _ => "SYS_WEP_SELECT_Y" }, null );
	}

	public void Draw( ref Painter painter )
	{
		if ( !Weapons.IsValid() || !Scene.Camera.IsValid() ) return;
		if ( _selectFor > 0 ) DrawSelect( ref painter );
		if ( Weapons.Away || Weapons.Current is not { } slot ) return;
		var middle = GuerrillaHud.AtMiddle( new Vector2( 640, 360 ) );
		var data = slot.Data;
		bool empty = !slot.Endless && slot.Total == 0;
		// A weapon whose row names no reticule_name is no weapon to Guerrilla's reticle script (weapon_change: valid_weapon needs one, and
		// weapons_read_table leaves it null, RM 0xBDDF50), so it shows no reticle and no ammunition. Of the player's only the propane tank.
		if ( string.IsNullOrEmpty( data.Reticle ) ) return;

		// The heat is the player's, not each weapon's: only one that heats shows it
		var (heat, overheated) = data.Values.Number( "overheat_percent_per_shot" ) > 0 ? Weapons.Hot : (0, false);
		// can_fire: not while it is overheated (weapon::can_fire RM 0xBE26D0)
		// In cover facing the wall it can't fire (pflags.no_reticule, ui_document_hud_weapons can_fire)
		bool covered = Weapons.GetComponent<PlayerCover>() is { NoReticle: true };
		if ( !Weapons.Equipping ) DrawReticle( ref painter, Weapons.Stance.Fine ? data.FineReticle : data.Reticle, !empty && !overheated && !covered );
		// fire_change's overheat meter, the repair tool's 14 right and 5 up (rfg_ui_hud_reticles.lua)
		VehicleHud.DrawOverheat( ref painter, heat, overheated, data.Reticle, data.Name == "repair_tool" ? new Vector2( 14, -5 ) : Vector2.Zero );
		if ( ShowSpread && data.IsFirearm )
		{
			float focal = Screen.Height / 2 / MathF.Tan( Scene.Camera.FieldOfView.DegreeToRadian() / 2 );
			float ring = focal * MathF.Tan( Weapons.Spread.Now.DegreeToRadian() );
			using ( painter.Scope() )
			{
				painter.Stroke = Stroke.Solid( Color.Yellow, 1 );
				painter.Fill = Fill.None;
				painter.Circle( middle, ring );
			}
		}
		// show_ammo_counter is false for melee weapons, the hammers, the gutter and the repair tool (hud_ui_weapons_process_weapon_fire_info RM 0x8B3289)
		if ( data.IsMelee || data.Class == "repair" ) return;
		DrawAmmo( ref painter, slot, middle );
	}

	/// <summary>The ammunition by the reticle (ammo_main at 702.185 350.506; its texts at 0.9 x 0.7, shadows 1, 1.5 down right).</summary>
	void DrawAmmo( ref Painter painter, PlayerWeapons.Slot slot, Vector2 middle )
	{
		float unit = GuerrillaHud.Unit;
		var main = middle + new Vector2( 62.185f, -9.494f ) * unit;
		var data = slot.Data;
		var textScale = new Vector2( 0.9f, 0.7f );
		var shadow = new Vector2( 1, 1.5f );
		bool low = data.IsThrown ? slot.Total == 0 : !slot.Endless && slot.Magazine < data.Magazine * Low;
		// Guerrilla pulses its reload warning; the alpha 0.875 otherwise (0.8 in its script)
		var tint = low ? Warning.WithAlpha( 0.6f + 0.4f * MathF.Cos( RealTime.Now * MathF.Tau * 2 ) ) : Yellow.WithAlpha( 0.8f );

		if ( slot.Endless )
		{
			// No limit: its "8" turned a quarter (ammo_text_nolimit)
			using ( painter.Scope() )
			{
				var at = main + new Vector2( 18.5317f, 8.5106f ) * unit;
				painter.Transform = Matrix.CreateRotationZ( 90, new Vector3( at.x, at.y, 0 ) );
				GuerrillaHud.Text( ref painter, "font_numbers", "8", at, 0, Vector2.One, tint, new Vector2( 0, 1.7f ) );
			}
			return;
		}
		int rest = data.IsThrown ? slot.Total : slot.Reserve;
		if ( data.IsThrown )
		{
			GuerrillaHud.Text( ref painter, "font_numbers", rest.ToString(), main + new Vector2( 40, 7.47f ) * unit, 1, textScale, tint, shadow );
			return;
		}
		// The box by the rest's digits, and where the magazine's count ends left of it (rfg_ui_hud_reticles.lua, fire_change)
		var (box, width, magazineRight, restAt) = rest < 10 ? ("ui_hud_reti_ammobox1", 23f, 40f, 0f) : rest < 100 ? ("ui_hud_reti_ammobox2", 37f, 36f, 0f) : rest < 200 ? ("ui_hud_reti_ammobox3", 45f, 33f, -3f) : ("ui_hud_reti_ammobox3", 45f, 30f, 0f);
		GuerrillaHud.Text( ref painter, "font_numbers", slot.Magazine.ToString(), main + new Vector2( magazineRight, 7.47f ) * unit, 1, textScale, tint, shadow );
		var boxAt = main + new Vector2( 60.066f, 8 ) * unit;
		var boxSize = new Vector2( width, 26 ) * unit;
		if ( Picture( box ) is { } picture ) painter.Texture( picture, new Rect( boxAt - boxSize / 2, boxSize ), tint );
		GuerrillaHud.Text( ref painter, "font_numbers", rest.ToString(), boxAt + new Vector2( restAt + 1, -0.5f ) * unit, 0, textScale, tint, shadow );
	}

	/// <summary>
	/// Guerrilla's weapon select (rfg_ui_hud_weapon_sel: its document and its script). Vint draws the deeper first, and of the same depth the
	/// first listed on top: the backgrounds (10), the rounds (9), the plates (8), the keys (2), then the name, the shine and the dust (0). As it
	/// opens (fade_in, from 0.4 s on the document's clock) the backgrounds, the plates, the keys and the rounds grow in from a tenth of their size
	/// one after another, and the dust falls as it fades.
	/// </summary>
	void DrawSelect( ref Painter painter )
	{
		_main = GuerrillaHud.At( SelectAt, true );
		_unit = GuerrillaHud.Unit * SelectScale;
		float t = ClockFrom + RealTime.Now - _openedAt;
		DrawBacks( ref painter, t );
		DrawCounts( ref painter, t );
		DrawPlates( ref painter, t );
		DrawKeys( ref painter, t );
		if ( _done && _lit >= 0 )
		{
			DrawName( ref painter );
			DrawShine( ref painter );
		}
		DrawDust( ref painter, t );
		_group = Group.Plain;
	}

	/// <summary>weapon_bg_main: Guerrilla's black splatter, a tenth of its size till 0.51 s, then full in 0.12 s; seen from 0.49 s, fading in over 0.14 s.</summary>
	void DrawBacks( ref Painter painter, float t )
	{
		_group = new Group( BackAt, t < 0.505539f ? 0.1f : Mix( 0.1f, 1, Done( t, 0.505539f, 0.115349f ) ), Done( t, 0.48851f, 0.140595f ) );
		for ( int n = Backs.Length - 1; n >= 0; n-- )
		{
			var (at, turn, scale) = Backs[n];
			Bitmap( ref painter, "ui_hud_weapon_bg", BackAt + at, new( 143, 118 ), scale, turn, new( -71.5f, -59 ), Color.White );
		}
	}

	/// <summary>
	/// weapon_ammo_count: each place's rounds (in the magazine and the rest: hud_ui_weapons_process_weapon_slot_info, 0x8B2CCA) on its background,
	/// "8" turned a quarter for no limit (-1), and none for the hammer, which uses none (-2), or an empty place. A tenth of their size, then from
	/// 0.63 s half to full in 0.1 s; each place's seen from about 0.64 s.
	/// </summary>
	void DrawCounts( ref Painter painter, float t )
	{
		float scale = t < 0.631545f ? 0.1f : Mix( 0.5f, 1, Done( t, 0.631545f, 0.0993351f ) );
		for ( int n = 0; n < 4; n++ )
		{
			if ( Weapons.InPlace( n ) is not { } slot || slot.Data.IsMelee ) continue;
			_group = new Group( CountsAt, scale, t < CountsFrom[n] ? 0 : 1 );
			var (text, behind, turn, stretch) = Counts[n];
			Bitmap( ref painter, "ui_hud_weapon_number_bg", CountsAt + behind, new( 70, 96 ), stretch, turn, new( -35, -48 ), Color.White );
			Words( ref painter, "font_numbers", slot.Endless ? "8" : slot.Total.ToString(), CountsAt + text, 1, Numbers, 0, slot.Endless ? MathF.PI / 2 : 0 );
		}
	}

	/// <summary>
	/// weapon_plates_main: the highlight under the plates (depth 2), the plates (1), each place's icon on its plate (0; none on an empty place's).
	/// A tenth of their size till 0.56 s, then full in 0.12 s; seen from 0.55 s. Till the select is first lit they are as the document has them
	/// (all lit, the icons at 0.7, the highlight on the left plate); then as <see cref="Light"/> left them. The highlight pulses all the while,
	/// growing from 1 to 1.5 as it fades in a second, over and over on the document's clock (weapon_highlight_anim, loop_mode cycle); the script
	/// turns it for its plate (90, 180, 270 degrees, 0 for the bottom).
	/// </summary>
	void DrawPlates( ref Painter painter, float t )
	{
		_group = new Group( PlatesAt, t < 0.56105f ? 0.1f : Mix( 0.1f, 1, Done( t, 0.56105f, 0.116378f ) ), t < 0.553543f ? 0 : 1 );
		if ( !_everLit || _lit >= 0 )
		{
			float pulse = t - MathF.Floor( t );
			var (at, turn) = _everLit ? (Plates[_lit].At, (_lit + 1) % 4 * MathF.PI / 2) : (new Vector2( -76.5f, 4.5f ), MathF.PI / 2);
			Bitmap( ref painter, "ui_hud_weapon_plate", PlatesAt + at, new( 106, 121 ), new( 1 + 0.5f * pulse ), turn, new( -53, -60.5f ), Color.White.WithAlpha( 1 - pulse ) );
		}
		for ( int n = 3; n >= 0; n-- )
		{
			bool lit = !_everLit || n == _lit || n == _was;
			Bitmap( ref painter, "ui_hud_weapon_plate", PlatesAt + Plates[n].At, new( 106, 121 ), new( _everLit && n == _lit ? 1.1f : 1 ), Plates[n].Turn, new( -53, -60.5f ), lit ? Color.White : Grey );
		}
		for ( int n = 0; n < 4; n++ )
		{
			if ( Weapons.InPlace( n ) is not { } slot ) continue;
			bool lit = !_everLit || n == _lit || n == _was;
			float scale = n == _was ? 0.8f : n == _lit ? 0.9f : 0.7f;
			Bitmap( ref painter, slot.Data.Icon, PlatesAt + Icons[n], new( 78, 78 ), new( scale ), 0, new( -39, -39 ), lit ? Color.White : Grey );
		}
	}

	/// <summary>
	/// weapon_button_art_main: the four keys on their shadows, a tenth of their size till 0.61 s, then full in 0.08 s; seen from 0.61 s. The
	/// script shows them for input_type, which off a controller is whether the weapon menu is open (hud_ui_weapons_process_weapon_select_info,
	/// 0x8B2E26-0x8B2E77): on a keyboard always as the select shows.
	/// </summary>
	void DrawKeys( ref Painter painter, float t )
	{
		_group = new Group( KeysAt, t < 0.612529f ? 0.1f : Mix( 0.1f, 1, Done( t, 0.612529f, 0.0767108f ) ), t < 0.612436f ? 0 : 1 );
		foreach ( var shadow in KeyShadows )
			Bitmap( ref painter, "ui_hud_circle_shadow", KeysAt + shadow, new( 32, 32 ), new( 2 ), 0, new( -16, -16 ), Color.White );
		for ( int n = Keys.Length - 1; n >= 0; n-- )
			Bitmap( ref painter, Keys[n].Key, KeysAt + Keys[n].At, new( 32, 32 ), Vector2.One, 0, new( -16, -16 ), Color.White );
	}

	/// <summary>
	/// weapon_name_group: the chosen weapon's name (its inventory item's Display_Name, hud_ui_weapons_process_weapon_slot_info 0x8B2D0B) in
	/// font_body at 0.8 in orange, right aligned, on a black box as wide as it and 15 more (weapon_name_bg, sized by handle_highlight), with
	/// Guerrilla's debris and splatter about it and a shadow over it. The script puts the group 50 left of the chosen icon's anchor, taking that
	/// anchor (the plates') as the select's own. Hidden for 0.5 s after it is lit, then fading in in 0.17 s (weapon_name_anim). The box and the
	/// shadow are app_visible 0 in the document, a flag of Volition's editor that neither game reads (no "app_visible" in either exe), so they show.
	/// </summary>
	void DrawName( ref Painter painter )
	{
		if ( string.IsNullOrEmpty( _name ) || GuerrillaFont.Get( "font_body" ) is not { } font ) return;
		var guts = Icons[_lit] + new Vector2( -50 + 0.749985f, -2.75f );
		_group = new Group( guts, 1, Done( RealTime.Now, _litAt + 0.5f, 0.166665f ) );
		float width = font.Width( _name ) * 0.8f;
		Bitmap( ref painter, "ui_hud_mission_debris_bg", guts + new Vector2( -87.2169f, -48.4667f ), new( 426, 136 ), new( 0.190454f, 0.5f ), 0, default, Color.White );
		Bitmap( ref painter, "ui_hud_mission_debris_bg", guts + new Vector2( -84.0168f, 53.2667f ), new( 426, 136 ), new( 0.192019f, -0.5f ), 0, default, Color.White );
		Bitmap( ref painter, "ui_hud_base_square", guts + new Vector2( -2.79999f, -12 ), Vector2.One, new( -(width + 15), 30 ), 0, default, Color.Black );
		Bitmap( ref painter, "ui_hud_weapon_bg", guts + new Vector2( 41.45f, -12 ), new( 143, 118 ), new( 0.471134f, 0.608273f ), -4.15389f, default, Color.White );
		Words( ref painter, "font_body", _name, guts + new Vector2( -7.79999f, 3 ), 0.8f, Orange, 1 );
		Bitmap( ref painter, "ui_hud_health_gradient", guts + new Vector2( -9.49998f, 16 ), new( 61, 124 ), new( width / 61, 0.3f ), MathF.PI, default, Color.Black.WithAlpha( 0.67f ) );
	}

	/// <summary>weapon_shine: at the chosen plate's anchor (taken as the select's own, as the name's), growing to twice its size as it fades in half a second from when it is lit (weapon_shine_anim).</summary>
	void DrawShine( ref Painter painter )
	{
		float done = Done( RealTime.Now, _litAt, 0.5f );
		if ( done >= 1 ) return;
		_group = Group.Plain;
		Bitmap( ref painter, "ui_hud_alert_shine", Plates[_lit].At, new( 79, 79 ), new( 1 + done ), 0, new( -39.5f, -39.5f ), Color.White.WithAlpha( 1 - done ) );
	}

	/// <summary>weapon_dust_group: from 0.64 s it falls 267 units over 2.4 s as it fades (the select is gone sooner after a change).</summary>
	void DrawDust( ref Painter painter, float t )
	{
		float alpha = t < 0.645741f ? 0 : 1 - Done( t, 0.645741f, 2.38245f );
		if ( alpha <= 0 ) return;
		var at = t < 0.641669f ? DustFrom : Mix( DustFrom, DustTo, Done( t, 0.641669f, 2.40015f ) );
		_group = new Group( at, 1, alpha );
		for ( int n = Dust.Length - 1; n >= 0; n-- )
			Bitmap( ref painter, "ui_hud_dust", at + Dust[n].At, new( 70, 124 ), new( Dust[n].Scale ), 0, new( -35, -62 ), Color.White );
	}

	/// <summary>A tween's part done at a time: 0 before its start, 1 after its end (the document's tweens are all linear).</summary>
	static float Done( float time, float start, float duration ) => duration <= 0 ? (time >= start ? 1 : 0) : ((time - start) / duration).Clamp( 0, 1 );

	static float Mix( float from, float to, float done ) => from + (to - from) * done;
	static Vector2 Mix( Vector2 from, Vector2 to, float done ) => from + (to - from) * done;

	/// <summary>A bitmap of the group being drawn (<see cref="_group"/>), its anchor in weapons_main's units.</summary>
	void Bitmap( ref Painter painter, string picture, Vector2 anchor, Vector2 size, Vector2 scale, float turn, Vector2 offset, Color tint )
	{
		float alpha = tint.a * _group.Alpha;
		if ( alpha <= 0 || _group.Scale <= 0 ) return;
		GuerrillaHud.BitmapAt( ref painter, picture, _main + _group.Place( anchor ) * _unit, _unit * _group.Scale, size, scale, turn, offset, tint.WithAlpha( alpha ) );
	}

	/// <summary>A text of the group being drawn by a point of it (align -1 left, 0 middle, 1 right; the middle of its height), turned about that point.</summary>
	void Words( ref Painter painter, string font, string text, Vector2 anchor, float scale, Color tint, float align, float turn = 0 )
	{
		float alpha = tint.a * _group.Alpha;
		if ( alpha <= 0 || _group.Scale <= 0 || string.IsNullOrEmpty( text ) || GuerrillaFont.Get( font ) is not { } guerrilla ) return;
		var at = _main + _group.Place( anchor ) * _unit;
		using ( painter.Scope() )
		{
			if ( turn != 0 ) painter.Transform = Matrix.CreateRotationZ( turn.RadianToDegree(), new Vector3( at.x, at.y, 0 ) );
			guerrilla.Draw( ref painter, text, at, align, new Vector2( scale * _unit * _group.Scale ), tint.WithAlpha( alpha ) );
		}
	}

	/// <summary>A reticle (a weapon's reticule_name or fine_aim_reticule) in the screen's middle, faint when it can't fire.</summary>
	public static void DrawReticle( ref Painter painter, string name, bool fires )
	{
		if ( Picture( name ) is not { } reticle ) return;
		// Re-Mars-tered's pictures are larger for the same size on the screen
		var size = reticle.Size * GuerrillaHud.Unit / (Edition.Ident == "rfgr" ? 4 : 1);
		var middle = GuerrillaHud.AtMiddle( new Vector2( 640, 360 ) );
		painter.Texture( reticle, new Rect( middle - size / 2, size ), Yellow.WithAlpha( fires ? ReticleAlpha : ReticleInactive ) );
	}

	static Texture Picture( string name ) => string.IsNullOrEmpty( name ) || name == "none" ? null : HudPictures.Get( $"pictures/{name.ToLowerInvariant()}" );
}
