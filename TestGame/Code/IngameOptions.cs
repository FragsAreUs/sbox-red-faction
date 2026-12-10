namespace RfgMountTest;

/// <summary>
/// Guerrilla's in-game options screen (rfg_ui_ingame_options.vint_doc and its script), as the death menu has it: player_death_options_enter
/// (RM 0x90FCC0) loads the document, blurs the screen (Screen_blur_info) and pauses; player_death_options_create_menu (RM 0x904370) makes its
/// ui_menu, "_ingame", MENU_YOU_DIED over MENU_CONTINUE, MENU_LOAD_GAME and MENU_QUIT_GAME, with one hint, CBA_MENU_SELECT's key and
/// MENU_SELECT_WITH_BUTTON, and turns the title's box red (paused_box tint 1,0,0) and its text dark red (paused_text 0.5,0,0).
/// Load Game is disabled while saving is off (game_save_is_saving_enbaled, RM 0x90456B).
/// Places and sizes are the document's for 1280 x 720, in screen_group (anchor 6, -2.5); times are from when it opens, in real time, as the
/// game is paused. Vint draws the deeper first: the background (10), the hints (1), the title and the items (-5), the highlight (-10).
/// </summary>
public static class IngameOptions
{
	/// <summary>An item: its text and whether it is enabled (the script's alpha: 1 chosen, 0.67 not, 0.33 disabled).</summary>
	public readonly record struct Item( string Text, bool Enabled );

	static readonly Vector2 ScreenGroup = new( 6, -2.5f );

	/// <summary>
	/// The items' fade-in (the script's ig_trigger_fadein_tween): the chosen one bounces in by text_group_slidein1 to 4 and the highlight with it
	/// by highlight_button_slidein1 to 4, each started where the one before ends from FADE_IN_START_TIME 0.67 s (ig_get_handles); the others
	/// slide in by text_group_slidein_norm1, 0.05 s apart a place. Until its tween starts an item waits off the screen, at slidein1's start.
	/// </summary>
	const float FadeInStart = 0.67f;
	static readonly float[] BounceFor = { 0.2667f, 0.1667f, 0.1333f, 0.1f };
	static readonly float[] TextBounce = { 1800, 780, 820, 780, 790 };
	static readonly float[] HighlightBounce = { 1280, 410, 450, 410, 420 };

	/// <summary>When the chosen item's bounce ends and the script calls back that the fade-in is done (ig_io_fade_in_end): ours takes a choice only from then.</summary>
	public static float FadedIn => FadeInStart + BounceFor.Sum();

	/// <summary>How long the slide out takes once an item is chosen (text_group_slideout1, highlight_button_slideout1), before the game acts on it (ig_io_tween_on_select_end).</summary>
	public const float SlideOut = 0.4f;

	/// <summary>
	/// The screen. Since: seconds since it opened; chosen: seconds since an item was chosen, or null. Title tints are paused_box's and paused_text's
	/// as the menu sets them.
	/// </summary>
	public static void Draw( ref Painter painter, float since, float? chosen, string title, Color boxTint, Color titleTint, IReadOnlyList<Item> items, int selected, string hintKey, string hintText )
	{
		DrawBlur( ref painter, since );
		DrawBackground( ref painter, since );
		DrawHint( ref painter, hintKey, hintText );
		DrawTitle( ref painter, since, title, boxTint, titleTint );
		float height = ItemHeight();
		for ( int n = 0; n < items.Count; n++ ) DrawItem( ref painter, since, chosen, items[n], n, n == selected, height );
		DrawHighlight( ref painter, since, chosen, items, selected, height );
	}

	/// <summary>
	/// The blur behind (ui_handle_screen_blur RM 0x8B45F0): it rises over 0.1 s to the camera frame blur 0.9 (game_render_set_camera_frame_override_blur).
	/// Ours: 0.9 is a 12-pixel blur on a screen 720 high.
	/// </summary>
	static void DrawBlur( ref Painter painter, float since )
	{
		float blur = 0.9f * Math.Clamp( since / 0.1f, 0, 1 );
		if ( blur <= 0 ) return;
		painter.FilterBackdrop( new Rect( Vector2.Zero, Screen.Size ), new Painter.Filter { Blur = blur / 0.9f * 12 * GuerrillaHud.FitUnit }, default );
	}

	/// <summary>
	/// background_group: ui_hud_base_square in black at 0.8, the group seen from 0.75 s, rising to 0.54 over 0.5 s (background_group_anim). Each of
	/// the document's resolutions sizes it to cover the whole screen and 8 more on each side (at 1280 x 720 -8, -8 scaled 1298.67 x 732; at 1280 x 1024
	/// 1298.67 x 1042), so it covers the whole screen here at any shape.
	/// </summary>
	static void DrawBackground( ref Painter painter, float since )
	{
		float alpha = 0.54f * Done( since, 0.75f, 0.5f );
		if ( alpha <= 0 ) return;
		GuerrillaHud.Fill( ref painter, new Rect( Vector2.Zero, Screen.Size ), Color.Black.WithAlpha( 0.8f * alpha ) );
	}

	/// <summary>
	/// pause_group (607.533, 223.733, scaled 1.1333): unseen till 0.4667 s, then grown from 3 times in 0.25 s (pause_group_anim_1). paused_box
	/// (ui_menu_paused, 523 x 158, at 0.33) under paused_text: the title in font_header at 1.67, at 0.67, centred and turned -0.1658.
	/// Ours: the script would make a title wider than 544 1.2 x 1.4 (ig_io_update_title), but compares the text's handle, not its width; at 1.67 it is.
	/// </summary>
	static void DrawTitle( ref Painter painter, float since, string title, Color boxTint, Color titleTint )
	{
		if ( since < 0.4667f ) return;
		var at = ScreenGroup + new Vector2( 607.533f, 223.733f );
		float scale = Mix( 3, 1.1333f, Done( since, 0.4667f, 0.25f ) );
		GuerrillaHud.Bitmap( ref painter, "ui_menu_paused", at + new Vector2( 10.5f, -3 ) * scale, new( 523, 158 ), new( scale ), 0, new( -261.5f, -79 ), boxTint.WithAlpha( 0.33f ) );
		if ( string.IsNullOrEmpty( title ) || GuerrillaFont.Get( "font_header" ) is not { } font ) return;
		var middle = GuerrillaHud.Fit( at + new Vector2( 12.5473f, 5.2571f ) * scale );
		using ( painter.Scope() )
		{
			painter.Transform = Matrix.CreateRotationZ( (-0.1658f).RadianToDegree(), new Vector3( middle.x, middle.y, 0 ) );
			font.Draw( ref painter, title, middle, 0, new Vector2( 1.67f * scale * GuerrillaHud.FitUnit ), titleTint.WithAlpha( 0.67f ) );
		}
	}

	/// <summary>
	/// Each item's place a line apart (ig_update_item_position): text_group's y less 5, then the group's height a place; the script keeps it at least
	/// 40 (or 0.8 of the highlight's), and font_header's line is taller. Its text (text_clone): font_header, 1, 0.6, 0 at 0.9839, its left at -354.667
	/// and the middle of its height at -23.5 (auto_offset "w"). Narrowed to 0.85 past 570 wide and 0.75 past 600 (resize_text).
	/// </summary>
	static void DrawItem( ref Painter painter, float since, float? chosen, Item item, int place, bool selected, float height )
	{
		float x = TextX( since, chosen, place, selected );
		var at = ScreenGroup + new Vector2( x, 330 + height * place );
		float alpha = !item.Enabled ? 0.33f : selected ? 1 : 0.67f;
		float width = GuerrillaFont.Get( "font_header" )?.Width( item.Text ) ?? 0;
		var scale = new Vector2( width > 600 ? 0.75f : width > 570 ? 0.85f : 1, 1 );
		GuerrillaHud.Words( ref painter, "font_header", item.Text, at + new Vector2( -354.667f, -23.5f ), scale, new Color( 1, 0.6f, 0, 0.9839f * alpha ), -1 );
	}

	/// <summary>text_group's x: the fade-in (see <see cref="FadeInStart"/>), and once chosen text_group_slideout1, 762 to 1646 in 0.4 s.</summary>
	static float TextX( float since, float? chosen, int place, bool selected )
	{
		if ( chosen is { } gone ) return Mix( 762, 1646, Done( gone, 0, SlideOut ) );
		if ( selected ) return Bounce( since, TextBounce );
		float start = FadeInStart + 0.05f * place;
		return since < start ? TextBounce[0] : Mix( 1646, 790, Done( since, start, 0.2667f ) );
	}

	/// <summary>Where along the four bounce tweens it is: before the first its start, after the last its end.</summary>
	static float Bounce( float since, float[] values )
	{
		if ( since < FadeInStart ) return values[0];
		float start = FadeInStart;
		for ( int n = 0; n < BounceFor.Length; n++ )
		{
			if ( since < start + BounceFor[n] ) return Mix( values[n], values[n + 1], Done( since, start, BounceFor[n] ) );
			start += BounceFor[n];
		}
		return values[^1];
	}

	/// <summary>
	/// menu_highlight_button (420, 279; depth -10, over the items), on the chosen item's line: unseen till 0.75 s (menu_highlight_button_alpha_twn),
	/// bouncing in with it, moving to another line in 0.125 s (highlight_button_move) and out to 1280 in 0.4 s once chosen. Its frame (ui_menu_button,
	/// 397 x 55, at -0.05, -4.258) and tail (ui_menu_button_tail, 439 x 55) are moved to fit the widest item (resize_highlight: the tail at the text's
	/// width less the frame's plus twice IO_HIGHLIGHT_PADDING 23, not before 0), and the diagonals' group (bar_fill_group, ui_menu_button2 twice) after the tail.
	/// </summary>
	static void DrawHighlight( ref Painter painter, float since, float? chosen, IReadOnlyList<Item> items, int selected, float height )
	{
		if ( since < 0.75f || selected < 0 ) return;
		float x = chosen is { } gone ? Mix( 420, 1280, Done( gone, 0, SlideOut ) ) : Bounce( since, HighlightBounce );
		var at = ScreenGroup + new Vector2( x, 279 + height * selected );
		float widest = 0;
		if ( GuerrillaFont.Get( "font_header" ) is { } font ) foreach ( var item in items ) widest = MathF.Max( widest, font.Width( item.Text ) );
		float tailX = MathF.Max( 0, -0.05f + widest - 397 + 23 * 2 ), barX = tailX + 439;
		// The first listed on top: the diagonals, then the frame, then the tail
		GuerrillaHud.Bitmap( ref painter, "ui_menu_button_tail", at + new Vector2( tailX, -4.258f ), new( 439, 55 ), Vector2.One, 0, default, Color.White );
		GuerrillaHud.Bitmap( ref painter, "ui_menu_button", at + new Vector2( -0.05f, -4.258f ), new( 397, 55 ), Vector2.One, 0, default, Color.White );
		var bar = at + new Vector2( barX, -4.5f );
		GuerrillaHud.Bitmap( ref painter, "ui_menu_button2", bar + new Vector2( 119.721f, 28.4917f ), new( 238, 55 ), Vector2.One, 0, new( -119, -27.5f ), Color.White );
		GuerrillaHud.Bitmap( ref painter, "ui_menu_button2", bar + new Vector2( 330.5f, 28.75f ), new( 238, 55 ), Vector2.One, 0, new( -119, -27.5f ), Color.White );
	}

	/// <summary>
	/// hints_group in black_shape (717.5 - 606.5, 387.5 + 244), shown at once: the key's picture (hint_bmp, 32 x 32 centred at 9, 17) and its text
	/// (hint_text, font_body at 0.8 in 1, 0.502, 0, its top left at 33.4286, 3.7143).
	/// </summary>
	static void DrawHint( ref Painter painter, string key, string text )
	{
		var at = ScreenGroup + new Vector2( 111, 631.5f );
		if ( !string.IsNullOrEmpty( key ) ) GuerrillaHud.Bitmap( ref painter, key, at + new Vector2( 9, 17 ), new( 32, 32 ), Vector2.One, 0, new( -16, -16 ), Color.White );
		GuerrillaHud.Words( ref painter, "font_body", text, at + new Vector2( 33.4286f, 3.7143f ), new( 0.8f ), new Color( 1, 0.502f, 0 ) );
	}

	/// <summary>text_group's height: font_header's line (the item's text and its value, one a pixel lower), at least 40 as the script keeps it.</summary>
	static float ItemHeight() => MathF.Max( 40, (GuerrillaFont.Get( "font_header" )?.Height ?? 43) + 1 );

	static float Done( float now, float start, float length ) => Math.Clamp( (now - start) / length, 0, 1 );
	static float Mix( float a, float b, float t ) => a + (b - a) * t;
}
