namespace RfgMountTest;

/// <summary>
/// Guerrilla's HUD, drawn once a frame with one painter in Guerrilla's order: the blood at the screen's edges and the health meter
/// (rfg_ui_hud_health), the weapon's reticle, ammunition and weapon select (<see cref="WeaponHud"/>; while he drives <see cref="VehicleHud"/>), the minimap
/// (<see cref="GuerrillaMap"/>); the world map instead of all of them while it is open. Places and sizes are Guerrilla's documents',
/// laid out for a screen 1280 x 720: a layout unit is a 720th of the screen's height; what Guerrilla anchored at the right keeps its
/// distance from the right edge on wider screens, and what sits in the middle (reticle, ammunition, health meter) from the middle.
/// </summary>
public sealed class GuerrillaHud : GameObjectSystem<GuerrillaHud>
{
	public const float LayoutWidth = 1280, LayoutHeight = 720;

	/// <summary>
	/// How the player is: his health and, while he drives, his vehicle's (0 to 1). TestGame has no health yet; until something gives it
	/// he is whole, and Guerrilla shows nothing of it then.
	/// </summary>
	public static Func<GuerrillaPlayer, (float Health, float? Vehicle)> Health { get; set; }

	public GuerrillaHud( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 100, Draw, "Guerrilla's HUD" );
	}

	/// <summary>Screen pixels a layout unit.</summary>
	public static float Unit => Screen.Height / LayoutHeight;

	/// <summary>A point of the layout on the screen; one anchored at the right keeps its distance from the right edge.</summary>
	public static Vector2 At( Vector2 layout, bool right = false ) => right ? new Vector2( Screen.Width - (LayoutWidth - layout.x) * Unit, layout.y * Unit ) : layout * Unit;

	/// <summary>
	/// A point of the layout that keeps its distance from the screen's middle: the reticle and what is placed from it, and the health
	/// meter. Vint fits the 1280 x 720 document in the window and centres it, so these sit on the true middle at any shape, where the
	/// shots go (anchored at the left they'd be off by half the difference from 16:9).
	/// </summary>
	public static Vector2 AtMiddle( Vector2 layout ) => new( Screen.Width / 2 + (layout.x - LayoutWidth / 2) * Unit, layout.y * Unit );

	/// <summary>
	/// The player walking, driving or at a turret, or null while the camera flies. His player component is off while he drives
	/// (<see cref="VehicleDriver"/>) or mans a turret (<see cref="TurretGunner"/>), so he is found through those then.
	/// </summary>
	public static GuerrillaPlayer Player( Scene scene )
	{
		var walking = scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault( x => !x.Flying );
		if ( walking.IsValid() ) return walking;
		var driver = scene.GetAllComponents<VehicleDriver>().FirstOrDefault( x => x.Drives );
		if ( driver.IsValid() ) return driver.GetComponent<GuerrillaPlayer>( true );
		var gunner = scene.GetAllComponents<TurretGunner>().FirstOrDefault( x => x.Busy );
		return gunner.IsValid() ? gunner.GetComponent<GuerrillaPlayer>( true ) : null;
	}

	/// <summary>Whether the player drives: Guerrilla shows no weapon of his then, only the reticle of a gun he aims himself (<see cref="VehicleHud"/>).</summary>
	static bool Drives( GuerrillaPlayer player ) => player.GetComponent<VehicleDriver>() is { Drives: true };

	public override void Dispose()
	{
		if ( LooseWeapons.Picked == _picked ) LooseWeapons.Picked = null;
		base.Dispose();
	}

	void Draw()
	{
		LooseWeapons.Picked = _picked ??= Picked;
		if ( Scene.IsEditor || Edition.Ident is not ("rfg" or "rfgr") || !Scene.Camera.IsValid() ) return;
		var player = Player( Scene );
		if ( !player.IsValid() ) return;
		var map = Scene.GetSystem<GuerrillaMap>();
		var painter = Scene.Camera.BeginHud();
		try
		{
			if ( map is { Open: true } )
			{
				map.DrawFullMap( ref painter, player );
				return;
			}
			if ( player.Choosing )
			{
				DrawDeathMenu( ref painter, player );
				return;
			}
			// Guerrilla hides its HUD while the weapon cabinet is open (hud_ui_unload_items)
			if ( Scene.GetSystem<WeaponCabinet>() is { Open: true } cabinet )
			{
				cabinet.Draw( ref painter );
				return;
			}
			DrawHealth( ref painter, player );
			if ( player.GetComponent<TurretGunner>() is { Busy: true } gunner ) gunner.Draw( ref painter );
			else if ( Drives( player ) ) VehicleHud.Draw( ref painter, player.GetComponent<VehicleDriver>() );
			else
			{
				if ( player.GetComponent<WeaponHud>() is { } weapon ) weapon.Draw( ref painter );
				DrawUse( ref painter, player );
			}
			DrawPickup( ref painter );
			DrawMinor( ref painter );
			map?.DrawMinimap( ref painter, player );
		}
		finally
		{
			painter.Dispose();
		}
	}

	/// <summary>The health meter's bar under its fill: black at a third (the_health_meter_bg), and its top left and size (health_meter_main).</summary>
	static readonly Vector2 MeterAt = new( 461, 63 ), MeterSize = new( 358, 6 );
	/// <summary>Where the meter starts without armour: health_anchor's x (rfg_ui_hud_health.vint_doc).</summary>
	const float ShortMeterX = 556;

	/// <summary>
	/// The second armour's meter (armor_meter_main, at -8, -8 from the health meter): armor_meter, dark red (0.251, 0, 0) at 0.8, from 0, -11 as long
	/// as 372 times what of his health is over half, seen only through armor2's frame of four lines.
	/// </summary>
	static void DrawArmor( ref Painter painter, Vector2 meter, float share, float alpha, float unit )
	{
		var origin = meter + new Vector2( -8, -8 ) * unit;
		var colour = new Color( 0.251f, 0, 0, 0.8f * alpha );
		using ( painter.Scope() )
		{
			painter.Clip( new Rect( origin + new Vector2( 0, -11 ) * unit, new Vector2( 372 * share, 50 ) * unit ), default );
			Fill( ref painter, new Rect( origin + new Vector2( 2, 2 ) * unit, new Vector2( 370, 4 ) * unit ), colour );
			Fill( ref painter, new Rect( origin + new Vector2( 2, 16 ) * unit, new Vector2( 370, 4 ) * unit ), colour );
			Fill( ref painter, new Rect( origin + new Vector2( 2, 2 ) * unit, new Vector2( 4, 17 ) * unit ), colour );
			Fill( ref painter, new Rect( origin + new Vector2( 368, 2 ) * unit, new Vector2( 4, 18 ) * unit ), colour );
		}
	}

	/// <summary>
	/// Guerrilla's health (rfg_ui_hud_health.lua, health_change): dark red blood from the screen's four corners (ui_hud_blood_gradient,
	/// its group at the screen's middle scaled 2.02) as much as health is missing; the meter at the top only while hurt, red (as red as
	/// what is missing, at least half), blinking at 60 % and below; in a vehicle its health in orange, blinking at 30 % and below.
	/// </summary>
	void DrawHealth( ref Painter painter, GuerrillaPlayer player )
	{
		if ( Health is null ) return;
		var (health, vehicle) = Health( player );
		// While he drives, his vehicle's
		vehicle ??= player.GetComponent<VehicleDriver>() is { Drives: true, Vehicle: { } driven } ? driven.GetComponent<VehicleHealth>()?.Share : null;
		float unit = Unit;
		if ( health < 1 && HudPictures.Get( "textures/ui_hud_blood_gradient" ) is { } blood )
		{
			var quarter = new Vector2( 320, 192 ) * 2.02f * unit;
			var middle = Screen.Size / 2;
			// The picture is a pale gradient: Guerrilla tints its group (health_bar_main) 0.22, 0.03, 0.03 for blood, and 1, 1, 1
			// only while it swaps the picture for ui_hud_radiation (rfg_ui_hud_health.lua, health_change)
			var tint = new Color( 0.22f, 0.03f, 0.03f, (1 - health).Clamp( 0, 1 ) );
			foreach ( var (x, y) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) } )
				Flipped( ref painter, blood, new Rect( middle + new Vector2( x < 0 ? -quarter.x : 0, y < 0 ? -quarter.y : 0 ), quarter ), x > 0, y > 0, tint );
		}
		float shown = vehicle ?? health;
		if ( shown >= 1 || shown <= 0 && vehicle is null ) return;
		bool blink = shown <= (vehicle is null ? 0.6f : 0.3f);
		float alpha = blink ? 0.5f + 0.5f * MathF.Cos( RealTime.Now * MathF.Tau * 2 ) : 1;
		// Its length by his armour (health_change): without any bought half as long, from health_anchor's x; with the first the whole meter; with
		// the second the meter holds the first half of his health and the armour meter around it the rest. A vehicle's is always the whole
		int armor = vehicle is null ? (int)(PeopleTables.Now?.ArmorLevel ?? 0) : 1;
		float fill = shown, armorFill = 0;
		if ( armor >= 2 )
		{
			float above = shown * 2 - 1;
			fill = above >= 0 ? 1 : shown * 2;
			armorFill = MathF.Max( above, 0 );
		}
		var at = armor < 1 ? new Vector2( ShortMeterX, MeterAt.y ) : MeterAt;
		var bar = new Rect( AtMiddle( at ), new Vector2( armor < 1 ? MeterSize.x / 2 : MeterSize.x, MeterSize.y ) * unit );
		Fill( ref painter, bar, Color.Black.WithAlpha( 0.33f * alpha ) );
		if ( armorFill > 0 ) DrawArmor( ref painter, bar.Position, armorFill, alpha, unit );
		var filled = bar with { Width = bar.Width * fill.Clamp( 0, 1 ) };
		// A vehicle on fire's is dark red
		bool burns = vehicle is not null && player.GetComponent<VehicleDriver>() is { Vehicle: { } burning } && burning.GetComponent<VehicleHealth>() is { Burns: true };
		if ( vehicle is not null ) Fill( ref painter, filled, burns ? new Color( 0.5f, 0, 0, alpha ) : new Color( 1, 0.74f, 0.26f, alpha ) );
		else if ( HudPictures.Get( "pictures/ui_hud_stamp_border" ) is { } stamp )
			using ( painter.Scope() )
			{
				painter.Clip( filled, default );
				var red = new Color( MathF.Max( 1 - health, 0.5f ), 0, 0, alpha );
				// Two of its stamped borders side by side, half their height
				for ( int n = 0; n < 2; n++ ) painter.Texture( stamp, new Rect( bar.Position + new Vector2( 179 * n, 0 ) * unit, new Vector2( 179, 8 ) * unit ), red );
			}
	}

	/// <summary>Fills a box with a colour.</summary>
	public static void Fill( ref Painter painter, Rect box, Color colour )
	{
		using ( painter.Scope() )
		{
			painter.Fill = colour;
			painter.Rect( box, default );
		}
	}

	/// <summary>Draws a picture into a box; nothing while it is still loading.</summary>
	public static void Texture( ref Painter painter, Texture texture, Rect box, Color tint )
	{
		if ( texture is not null ) painter.Texture( texture, box, tint );
	}

	/// <summary>Draws a picture by its middle, turned clockwise by radians.</summary>
	public static void Picture( ref Painter painter, Texture texture, Vector2 middle, Vector2 size, float turn, Color tint )
	{
		if ( texture is null ) return;
		using ( painter.Scope() )
		{
			if ( turn != 0 ) painter.Transform = Matrix.CreateRotationZ( turn.RadianToDegree(), new Vector3( middle.x, middle.y, 0 ) );
			painter.Texture( texture, new Rect( middle - size / 2, size ), tint );
		}
	}

	/// <summary>Draws a picture into a box, mirrored across and or down.</summary>
	public static void Flipped( ref Painter painter, Texture texture, Rect box, bool across, bool down, Color tint )
	{
		using ( painter.Scope() )
		{
			if ( across || down ) painter.Transform = Matrix.CreateScale( new Vector3( across ? -1 : 1, down ? -1 : 1, 1 ), new Vector3( box.Center.x, box.Center.y, 0 ) );
			painter.Texture( texture, box, tint );
		}
	}

	// ---- Guerrilla's documents' elements as Vint draws them, for its full screens (the weapon cabinet) and the prompts ----

	/// <summary>Screen pixels a layout unit for a whole document: Vint fits its 1280 x 720 in the window and centres it.</summary>
	public static float FitUnit => MathF.Min( Screen.Width / LayoutWidth, Screen.Height / LayoutHeight );

	/// <summary>A point of a whole document on the screen (see <see cref="FitUnit"/>).</summary>
	public static Vector2 Fit( Vector2 layout ) => Screen.Size / 2 + (layout - new Vector2( LayoutWidth, LayoutHeight ) / 2) * FitUnit;

	/// <summary>One of the interface's pictures by its name in bitmap_sheets.xtbl; null while it loads, and for none.</summary>
	public static Texture Picture( string name ) => string.IsNullOrEmpty( name ) || name == "none" ? null : HudPictures.Get( $"pictures/{name.ToLowerInvariant()}" );

	/// <summary>An angle in -π to π.</summary>
	static float Wrapped( float angle ) => angle - MathF.Tau * MathF.Floor( angle / MathF.Tau + 0.5f );

	/// <summary>
	/// A document's bitmap, all in layout units (<see cref="Fit"/>): its picture's top left at its anchor moved by its offset (in the picture's pixels;
	/// auto_offset "c" is minus half its size), scaled and turned about the anchor (radians, clockwise). Scaled by -1 across and down is a half turn, and
	/// a mirror turned half way round the other mirror; a mirror turned any other way isn't in the documents drawn. ui_hud_base_square, one white
	/// pixel, is a filled box.
	/// </summary>
	public static void Bitmap( ref Painter painter, string picture, Vector2 anchor, Vector2 size, Vector2 scale, float turn, Vector2 offset, Color tint ) =>
		BitmapAt( ref painter, picture, Fit( anchor ), FitUnit, size, scale, turn, offset, tint );

	/// <summary>A document's bitmap as <see cref="Bitmap"/> draws it, its anchor given on the screen and so many screen pixels a unit (the HUD's documents at its edges).</summary>
	public static void BitmapAt( ref Painter painter, string picture, Vector2 at, float unit, Vector2 size, Vector2 scale, float turn, Vector2 offset, Color tint )
	{
		bool square = picture == "ui_hud_base_square";
		var texture = square ? null : Picture( picture );
		if ( !square && texture is null ) return;
		if ( scale.x < 0 && scale.y < 0 )
		{
			scale = -scale;
			turn += MathF.PI;
		}
		else if ( (scale.x < 0 || scale.y < 0) && MathF.Abs( MathF.Abs( Wrapped( turn ) ) - MathF.PI ) < 0.01f )
		{
			scale = -scale;
			turn = 0;
		}
		bool mirrored = scale.x < 0 || scale.y < 0;
		Vector2 a = offset * scale, b = (offset + size) * scale;
		var box = new Rect( at + new Vector2( MathF.Min( a.x, b.x ), MathF.Min( a.y, b.y ) ) * unit, new Vector2( MathF.Abs( b.x - a.x ), MathF.Abs( b.y - a.y ) ) * unit );
		using ( painter.Scope() )
		{
			if ( mirrored ) painter.Transform = Matrix.CreateScale( new Vector3( scale.x < 0 ? -1 : 1, scale.y < 0 ? -1 : 1, 1 ), new Vector3( box.Center.x, box.Center.y, 0 ) );
			else if ( MathF.Abs( Wrapped( turn ) ) > 0.0001f ) painter.Transform = Matrix.CreateRotationZ( turn.RadianToDegree(), new Vector3( at.x, at.y, 0 ) );
			if ( square )
			{
				painter.Fill = tint;
				painter.Rect( box, default );
			}
			else painter.Texture( texture, box, tint );
		}
	}

	/// <summary>A document's text at its anchor (<see cref="Fit"/>): its top left (auto_offset "nw"), or given an align, the middle of its height at its left, middle or right (-1, 0, 1).</summary>
	/// <summary>
	/// The death menu: Guerrilla's in-game options screen (<see cref="IngameOptions"/>) as player_death_options_create_menu (RM 0x904370) makes it,
	/// MENU_YOU_DIED in red over Continue (chosen), Load Game (disabled: there is no saving) and Quit Game, and the select hint. Its hint key is
	/// CBA_MENU_SELECT's (0x49); ours shows Enter's picture (key_178 on ui_bms_pc_buttons, the "return" key's), as Enter continues. Its text,
	/// MENU_SELECT_WITH_BUTTON, is only in Re-Mars-tered's texts ("[button:menu_accept]\sSELECT"): ours leaves out the button's mark, as hint_bmp shows
	/// the key, and in the Steam Edition, which hasn't it, shows MENU_SELECT ("SELECT"). Ours: Quit Game is drawn disabled too, until quitting is there.
	/// </summary>
	static void DrawDeathMenu( ref Painter painter, GuerrillaPlayer player )
	{
		var items = new IngameOptions.Item[]
		{
			new( WeaponCabinet.GameWord( "MENU_CONTINUE" ), true ),
			new( WeaponCabinet.GameWord( "MENU_LOAD_GAME" ), false ),
			new( WeaponCabinet.GameWord( "MENU_QUIT_GAME" ), false ),
		};
		IngameOptions.Draw( ref painter, player.DeathMenuSince, player.DeathMenuChosen, WeaponCabinet.GameWord( "MENU_YOU_DIED" ), new Color( 1, 0, 0 ), new Color( 0.5f, 0, 0 ),
			items, 0, "key_178", SelectHint() );
	}

	static string SelectHint()
	{
		string text = WeaponCabinet.GameWord( "MENU_SELECT_WITH_BUTTON" );
		if ( text == "MENU_SELECT_WITH_BUTTON" ) return WeaponCabinet.GameWord( "MENU_SELECT" );
		return System.Text.RegularExpressions.Regex.Replace( text, @"\[button:[^\]]*\]", "" ).Replace( "\\s", " " ).Trim();
	}

	public static void Words( ref Painter painter, string font, string text, Vector2 anchor, Vector2 scale, Color tint, float? align = null )
	{
		if ( string.IsNullOrEmpty( text ) || GuerrillaFont.Get( font ) is not { } guerrilla ) return;
		if ( align is { } side ) guerrilla.Draw( ref painter, text, Fit( anchor ), side, scale * FitUnit, tint );
		else guerrilla.Draw( ref painter, text, Fit( anchor ), scale * FitUnit, tint );
	}

	/// <summary>
	/// Guerrilla's use prompt (rfg_ui_messages' message_use, use_info) at an ammo crate he can open or a weapon lying about he can pick up, a propane
	/// tank most of all: player_process_usable_items (RM 0xADDF30) gives both use icon 1, the default (0xADE3A3, 0xADE427), whose picture is
	/// ui_hud_hand_icon; a safehouse's weapon locker gets it too (player_is_near_action_node, 0xAC2048; <see cref="LockerOpener"/>). The hand at 0.8 in
	/// its orange, the use key's picture (E, key_24 on ui_bms_pc_buttons) and the dust behind them. A vehicle he may get into gets icon 4, the car, and one
	/// lying flipped the hand (<see cref="VehicleDriver.Prompt"/>). A weapon that
	/// would need a slot when none is free gets icon 0 instead, the swap prompt; none such lies about: the campaign's are propane tanks, and singularity
	/// caches, which touching gives. Nothing while he carries a tank: Guerrilla clears what he may use while the weapon in his hands is non-inventory
	/// (player_process_object_interaction, 0xADE584); nor while the pickup message shows at alpha 0.1 or more (hud_ui_process_use_action_info,
	/// 0x8E94BF-0x8E952C). It shows and goes at once in Guerrilla too: the document has no use_anim, and use_anim_out fades the group after the
	/// script has hidden it.
	/// </summary>
	void DrawUse( ref Painter painter, GuerrillaPlayer player )
	{
		if ( player.GetComponent<PlayerWeapons>() is { Carrying: true } || PickupAlpha >= 0.1f ) return;
		bool crate = player.GetComponent<CrateOpener>() is { Uses: true } opener && opener.Usable() is not null;
		bool locker = player.GetComponent<LockerOpener>() is { Prompted: true };
		// At a vehicle the others aren't offered (their own Uses give way to VehicleDriver's)
		var vehicle = player.GetComponent<VehicleDriver>()?.Prompt ?? VehicleDriver.Prompts.None;
		if ( !crate && !locker && vehicle == VehicleDriver.Prompts.None && player.GetComponent<WeaponPicker>() is not { Uses: true } ) return;
		var use = new Vector2( 658, 441.334f );
		Bitmap( ref painter, "ui_hud_dust1", use + new Vector2( -92, -10.5f ), new( 195, 120 ), new( 0.8f ), -0.401425f, default, Color.White );
		Bitmap( ref painter, "key_24", use + new Vector2( -38, 9.5f ), new( 32, 32 ), Vector2.One, 0, new( -16, -16 ), Color.White );
		// use_type 4, getting into a vehicle: ui_hud_convoy_car_icon untinted (use_info), at its picture's size, centred as the hand. Its scale is left as the
		// last hand set it, 0.8; ours: always 1
		if ( vehicle == VehicleDriver.Prompts.Enter && Picture( "ui_hud_convoy_car_icon" ) is { } car )
			Bitmap( ref painter, "ui_hud_convoy_car_icon", use + new Vector2( 2, -3.5f ), car.Size, Vector2.One, 0, -car.Size / 2, Color.White );
		else Bitmap( ref painter, "ui_hud_hand_icon", use + new Vector2( 2, -3.5f ), new( 40, 53 ), new( 0.8f ), 0, new( -20, -26.5f ), new Color( 0.96f, 0.65f, 0.20f ) );
	}

	// ---- Guerrilla's pickup message (rfg_ui_messages' message_ammo) ----

	/// <summary>The message shown: the weapon's icon, the rounds given (-1: FULL), and since when.</summary>
	(string Icon, int Rounds, float At)? _pickup;
	Action<LooseWeapons.Loose, int> _picked;

	/// <summary>ammo_anim's fade of the whole message (ammo_alpha_twn_3): from 2.66665 s, over 0.166665 s.</summary>
	const float PickupFades = 2.66665f, PickupFade = 0.166665f;

	/// <summary>
	/// What Guerrilla's touch hands hud_ui_add_item_pickup_message (RM 0x895700): the weapon's icon_name and the rounds. A new one takes the old one's
	/// place and starts again: a touch gives one, AmmoData's item 1, updated (hud_ui_process_item_pickup_info, 0x8951B0).
	/// </summary>
	void Picked( LooseWeapons.Loose loose, int rounds ) => _pickup = (loose.Weapon.Icon ?? "", rounds, RealTime.Now);

	/// <summary>The message's alpha now, 0 without one.</summary>
	float PickupAlpha => _pickup is { } p ? 1 - ((RealTime.Now - p.At - PickupFades) / PickupFade).Clamp( 0, 1 ) : 0;

	/// <summary>
	/// Guerrilla's pickup message (message_ammo, filled by rfg_ui_messages.lua's ammo_info, played by ammo_anim), its group at 639.5 490.499 scaled
	/// 0.8: the dust (message_ammobg3, depth 10), the plate turned 2.37365 and the weapon's icon at 0.8 on it (message_ammo_icon_group at -43.5 -0.5),
	/// and the text (message_ammo_text, 1.2 in its orange): "+ %i" of the rounds in font_numbers, or MENU_FULL ("FULL") in font_body for -1, and
	/// none for the gutter, nor dust then (0x8957A4-0x895839). ammo_anim: the plate and icon grow from 0.2 as they come in over 0.266664 s; then the
	/// dust grows from 0.4 and moves up from -70.5 -32.5 as it comes in over 0.166665 s; then the text rises from 0.5 19.5 as it comes in over
	/// 0.166665 s; all of it fades from 2.66665 s.
	/// </summary>
	void DrawPickup( ref Painter painter )
	{
		if ( _pickup is not { } p ) return;
		float t = RealTime.Now - p.At;
		if ( t > PickupFades + PickupFade )
		{
			_pickup = null;
			return;
		}
		float alpha = PickupAlpha;
		const float scale = 0.8f;
		static Vector2 In( Vector2 local ) => new Vector2( 639.5f, 490.499f ) + local * scale;
		static float Part( float t, float start, float length ) => ((t - start) / length).Clamp( 0, 1 );
		string text = p.Icon == "ui_hud_weapon_icon_gutter" ? "" : p.Rounds == -1 ? WeaponCabinet.GameWord( "MENU_FULL" ) : $"+ {p.Rounds}";

		// Each part is at alpha 0 until its tweens start (ammobg3_alpha_twn_1, ammo_text_alpha_twn_1)
		float dust = Part( t, 0.266664f, 0.166665f );
		if ( text.Length > 0 && t >= 0.266664f )
			Bitmap( ref painter, "ui_hud_dust1", In( Vector2.Lerp( new( -70.5f, -32.5f ), new( -79.5f, -67.5f ), dust ) ), new( 195, 120 ), new Vector2( scale * MathX.Lerp( 0.4f, 1, dust ) ),
				0.261799f, default, Color.White.WithAlpha( alpha * dust ) );
		float grow = Part( t, 0, 0.266664f ), size = MathX.Lerp( 0.2f, 1, grow );
		var icons = new Vector2( -43.5f, -0.5f );
		var white = Color.White.WithAlpha( alpha * grow );
		Bitmap( ref painter, "ui_hud_weapon_plate", In( icons ), new( 106, 121 ), new Vector2( scale * size ), 2.37365f, new( -53, -60.5f ), white );
		Bitmap( ref painter, p.Icon, In( icons + new Vector2( -1, 0 ) * size ), new( 78, 78 ), new Vector2( scale * size * 0.8f ), 0, new( -39, -39 ), white );
		if ( text.Length == 0 || t < 0.433329f ) return;
		float rise = Part( t, 0.433329f, 0.166665f );
		Words( ref painter, p.Rounds == -1 ? "font_body" : "font_numbers", text, In( Vector2.Lerp( new( 0.5f, 19.5f ), new( 1.5f, -10.5f ), rise ) ), new Vector2( scale * 1.2f ),
			new Color( 0.980392f, 0.690196f, 0.0196078f, alpha * rise ) );
	}

	readonly Queue<(string Text, float Seconds)> _secondary = new();
	(string Text, float Seconds, float At)? _minor;

	/// <summary>
	/// Puts words on Guerrilla's minor message line, its secondary messages (ui_add_secondary_message, RM 0x8D8270; ui_process_secondary_messages
	/// 0x8E8E50): one at a time, each for its seconds (-1: 3), the same words never twice at once (ui_secondary_string_exists). Guerrilla puts control
	/// and morale changes, a new mission, a safehouse's name and the like there; here so far the weapon locker's FULL AMMO
	/// (hud_ui_weapon_cabinet_exit 0x85B1FD).
	/// </summary>
	public void Secondary( string text, float seconds = -1 )
	{
		if ( string.IsNullOrEmpty( text ) || _minor?.Text == text || _secondary.Any( x => x.Text == text ) ) return;
		_secondary.Enqueue( (text, seconds > 0 ? seconds : 3) );
	}

	/// <summary>
	/// The minor line (rfg_ui_messages' usage_text_minor_group1, at -3 50), deepest first as Vint draws: mask_group at 123.759 3.09212, in it the mask
	/// (usage_text_minor_bg_group at -0.6377 -0.47148: two of ui_hud_dust1 and the strip ui_hud_msg_bg; for a second line minor_line2's under them) and
	/// over it the dags (dags_fade, dark, seen only where the mask is); then the debris (ui_hud_dust) and the words (usage_text_minor1: font_body at
	/// 0.7 in its orange, from 124.071 18.167, wrapped at 305). usage_text_minor_anim_in slides the group in from -500 over 0.33334 s; then the debris
	/// falls from 10 to 30 as it fades over 0.33334 s. usage_text_minor_anim_out slides it back to -500 over 0.33334 s, ending as its time does
	/// (as the messages script starts it). usage_text_minor_anim leaves the words and the second dags (dag_group) as they are, the dags at alpha 0.
	/// Ours: Vint's mask is a stencil (vint_element_base::render RM 0x478520); here the dags are clipped to the strips' box. The document's
	/// 1280x720(AR) variant of the words (right-aligned at 422.071) isn't used, as for Guerrilla's other documents here.
	/// </summary>
	void DrawMinor( ref Painter painter )
	{
		if ( _minor is null && _secondary.TryDequeue( out var next ) ) _minor = (next.Text, next.Seconds, RealTime.Now);
		if ( _minor is not { } m ) return;
		float t = RealTime.Now - m.At;
		if ( t >= m.Seconds )
		{
			_minor = null;
			return;
		}
		const float slide = 0.33334f;
		static float Part( float t, float start, float length ) => ((t - start) / length).Clamp( 0, 1 );
		float x = t < slide ? MathX.Lerp( -500, -3, Part( t, 0, slide ) ) : MathX.Lerp( -3, -500, Part( t, MathF.Max( 0, m.Seconds - slide ), slide ) );
		var group = new Vector2( x, 50 );
		var mask = group + new Vector2( 123.759f, 3.09212f );
		var back = mask + new Vector2( -0.6377f, -0.47148f );
		var lines = Lines( m.Text );
		bool two = lines.Count > 1;

		var dust = new Vector2( 195, 120 );
		var middle = new Vector2( -97.5f, -60 );
		Bitmap( ref painter, "ui_hud_dust1", back + new Vector2( 15.7197f, 25.8214f ), dust, new( 0.67124f, 0.49561f ), -3.35104f, middle, Color.White );
		Bitmap( ref painter, "ui_hud_dust1", back + new Vector2( 265.06f, 22.7869f ), dust, new( 0.67124f, 0.49561f ), -3.05433f, middle, Color.White );
		var strip = back + new Vector2( -120.447f, -0.73332f );
		Bitmap( ref painter, "ui_hud_msg_bg", strip, new( 400, 54 ), new( 1.105f, 1 ), 0, default, Color.White );
		var masked = new Rect( strip, new Vector2( 400 * 1.105f, 54 ) );
		if ( two )
		{
			var second = back + new Vector2( 260.055f, 167.99f );
			// bg4 and bg3, the same dust twice
			for ( int n = 0; n < 2; n++ )
				Bitmap( ref painter, "ui_hud_dust1", second + new Vector2( -247.384f, -112.213f ), dust, new( 0.66957f, 0.551f ), 0.12217f, middle, Color.White );
			// bg2, mirrored down: it reaches up from its anchor
			var under = second + new Vector2( -442.474f, -92.7074f );
			Bitmap( ref painter, "ui_hud_msg_bg", under, new( 400, 54 ), new( 1.18333f, -1 ), 0, default, Color.White );
			float left = MathF.Min( masked.Left, under.x ), right = MathF.Max( masked.Right, under.x + 400 * 1.18333f );
			masked = new Rect( left, masked.Top, right - left, MathF.Max( masked.Bottom, under.y ) - masked.Top );
		}
		using ( painter.Scope() )
		{
			painter.Clip( new Rect( Fit( masked.Position ), masked.Size * FitUnit ), default );
			Bitmap( ref painter, "ui_hud_dagsfade", mask + new Vector2( 114.632f, 3.16872f ), new( 80, 25 ), new( -3, 3 ), 0, default, new Color( 0.12941f, 0.12941f, 0.12941f ) );
		}

		if ( t >= slide && t < slide * 2 )
		{
			float fall = Part( t, slide, slide );
			Bitmap( ref painter, "ui_hud_dust", group + new Vector2( 85.413f, MathX.Lerp( 10, 30, fall ) ), new( 70, 124 ), Vector2.One, 0, default, Color.White.WithAlpha( 1 - fall ) );
		}
		float high = (GuerrillaFont.Get( "font_body" )?.Height ?? 0) * 0.7f;
		for ( int n = 0; n < lines.Count; n++ )
			Words( ref painter, "font_body", lines[n], group + new Vector2( 124.071f, 18.167f + n * high ), new( 0.7f ), new Color( 0.95294f, 0.69412f, 0.21961f ) );
	}

	/// <summary>The minor line's words in lines of at most its wrap_width (305 at its scale, 0.7).</summary>
	static List<string> Lines( string text )
	{
		var lines = new List<string>();
		var font = GuerrillaFont.Get( "font_body" );
		foreach ( var paragraph in text.Split( '\n' ) )
		{
			string line = "";
			foreach ( var word in paragraph.Split( ' ' ) )
			{
				string longer = line.Length == 0 ? word : $"{line} {word}";
				if ( line.Length > 0 && font is not null && font.Width( longer ) * 0.7f > 305 )
				{
					lines.Add( line );
					line = word;
				}
				else line = longer;
			}
			lines.Add( line );
		}
		return lines;
	}

	/// <summary>Guerrilla's text in one of its fonts by a point of it (align -1 left, 0 middle, 1 right), its letters scaled across and down; with a shadow behind it if given (its offset, in layout units).</summary>
	public static void Text( ref Painter painter, string font, string text, Vector2 at, float align, Vector2 scale, Color tint, Vector2? shadow = null, float shadowAlpha = 0.67f )
	{
		if ( GuerrillaFont.Get( font ) is not { } guerrilla ) return;
		float unit = Unit;
		if ( shadow is { } by ) guerrilla.Draw( ref painter, text, at + by * unit, align, scale * unit, Color.Black.WithAlpha( shadowAlpha * tint.a ) );
		guerrilla.Draw( ref painter, text, at, align, scale * unit, tint );
	}
}
