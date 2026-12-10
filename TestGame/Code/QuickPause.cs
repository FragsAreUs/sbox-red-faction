namespace RfgMountTest;

/// <summary>
/// Guerrilla's quick pause: while its window isn't in front the game stops under a PAUSED box. interface_process (RM 0x8DDB58) pushes the
/// quick pause state (0x3E, gamestate_quick_pause_init RM 0x7E8FB0) in single player when the window isn't in the foreground (os_foreground)
/// and no menu shows its cursor (ui_cursor_set_visible's flag, 0x2C081B5); gamestate_quick_pause_process (RM 0x7D9180) pops it once the window
/// is in front again. Entering it (RM 0x7CD3D0) adds a message box of type MBT_LOADING (5) titled MENU_PC_PAUSED; for a loading box the title
/// becomes its loading text (ui_add_msgbox RM 0x8F6DCC), and the first box open pauses the game (game_pause at RM 0x8F6E8D: its clocks stop and
/// every sound pauses, RM 0x7C16A0) and takes the player's input. Leaving it (RM 0x7CD420) hides the box, and game_unpause gives it all back.
/// The box is rfg_ui_utility's (its script, msgbox_update_msgbox and play_loading_anim): the screen's scrim, the band (popup_frame) revealed
/// by its hexagons (popup_reveal_anim; ui_process_utility_data RM 0x8DCCB2 plays it for a box not yet changed), and the loading box with
/// its slashes (loading_anim, started again as it ends). Vint draws the deeper first and, of the same depth, the first listed on top.
/// Ours: the game is paused as the world map pauses it (<see cref="GuerrillaMap"/>), with Guerrilla's sounds; the menus that count as showing
/// the cursor are those that show s&amp;box's, and the death menu.
/// </summary>
public sealed class QuickPause : GameObjectSystem<QuickPause>
{
	public QuickPause( Scene scene ) : base( scene )
	{
		// After Guerrilla's HUD (100): the box is over it
		Listen( Stage.FinishUpdate, 110, Process, "Guerrilla's quick pause" );
	}

	/// <summary>
	/// Ours, on as in Guerrilla: off, the game goes on while its window isn't in front, as scripts driving the editor's Play from outside it
	/// need (the window isn't in front for them).
	/// </summary>
	[ConVar( "rfg_quick_pause", ConVarFlags.Saved )]
	public static bool Allowed { get; set; } = true;

	/// <summary>Whether the game is paused under the box.</summary>
	public bool Open { get; private set; }

	/// <summary>When the box came up, on the interface's clock (real time): its animations start there.</summary>
	float _openedAt;

	/// <summary>The game's time while it is paused: as good as stopped (see GuerrillaMap.Paused).</summary>
	const float Paused = 1e-6f;

	float _timeScaleWas = 1;
	readonly List<GuerrillaSound> _hushed = new();

	void Process()
	{
		if ( Scene.IsEditor || !Allowed || Edition.Ident is not ("rfg" or "rfgr") )
		{
			if ( Open ) Close();
			return;
		}
		if ( !Open && !Application.IsFocused && !CursorShown() ) Enter();
		else if ( Open && Application.IsFocused ) Close();
		if ( Open && Scene.Camera.IsValid() ) Draw();
	}

	/// <summary>Whether a menu shows its cursor: the world map and the dev menu show s&amp;box's, and the death menu.</summary>
	bool CursorShown() => Mouse.Visibility == MouseVisibility.Visible || Scene.GetAllComponents<GuerrillaPlayer>().Any( x => x.Choosing );

	void Enter()
	{
		Open = true;
		_openedAt = RealTime.Now;
		_timeScaleWas = Scene.TimeScale;
		Scene.TimeScale = Paused;
		foreach ( var sound in GuerrillaSounds.Playing )
		{
			if ( !sound.Handle.IsValid() || sound.Handle.Paused ) continue;
			sound.Handle.Paused = true;
			_hushed.Add( sound );
		}
	}

	void Close()
	{
		Open = false;
		Scene.TimeScale = _timeScaleWas;
		foreach ( var hushed in _hushed )
		{
			if ( !hushed.Handle.IsValid() ) continue;
			hushed.Handle.Paused = false;
			if ( !GuerrillaSounds.Playing.Contains( hushed ) ) GuerrillaSounds.Playing.Add( hushed );
		}
		_hushed.Clear();
	}

	void Draw()
	{
		var painter = Scene.Camera.BeginHud();
		try
		{
			DrawScreen( ref painter, RealTime.Now - _openedAt );
		}
		finally
		{
			painter.Dispose();
		}
	}

	/// <summary>The screen as it is so many seconds after it came up.</summary>
	public static void DrawScreen( ref Painter painter, float t )
	{
		// The document's top level: screen_scrim (depth 20), popup_frame (10), main_group (0)
		DrawScrim( ref painter );
		DrawBand( ref painter, t );
		DrawBox( ref painter, t );
	}

	const float LayoutWidth = GuerrillaHud.LayoutWidth, LayoutHeight = GuerrillaHud.LayoutHeight;

	/// <summary>
	/// screen_scrim: Re-Mars-tered's anchoring properties (#e4e85795, #93ef6703, #7f0b2a26, #080c1ab0: start, start, fill, fill) stretch it over
	/// the whole screen. In it screen_coloring (depth 30): ui_hud_base_square from -312.57 -175.714, 1874.29 x 1088.57, tinted 0.65882 0.39216 0
	/// at alpha 0.14; over it scan_lines (25): ui_hud_scanline_large (7 x 512) from -710 -132 at 10000 x 1 across, tinted black, and its child
	/// scan_lines2 508.1 below it. Ours: the lines are drawn across the screen only; the picture's columns are alike.
	/// </summary>
	static void DrawScrim( ref Painter painter )
	{
		var unit = new Vector2( Screen.Width / LayoutWidth, Screen.Height / LayoutHeight );
		Rect Box( Vector2 at, Vector2 size ) => new( at * unit, size * unit );
		GuerrillaHud.Fill( ref painter, Box( new( -312.57f, -175.714f ), new( 1874.29f, 1088.57f ) ), new Color( 0.65882f, 0.39216f, 0 ).WithAlpha( 0.14f ) );
		var lines = GuerrillaHud.Picture( "ui_hud_scanline_large" );
		foreach ( float top in new[] { -132f, -132f + 508.1f } )
		{
			var box = Box( new( 0, top ), new( LayoutWidth, 512 ) );
			GuerrillaHud.Texture( ref painter, lines, box, Color.Black );
		}
	}

	/// <summary>Where popup_frame is (640 360).</summary>
	static readonly Vector2 Frame = new( 640, 360 );

	/// <summary>
	/// popup_frame's places on the screen: Re-Mars-tered's anchoring properties (start, center, fill, maintain_ratio) stretch it across the
	/// screen from its left and keep its height at the document's, about the middle.
	/// </summary>
	static Vector2 BandAt( Vector2 layout ) => new( layout.x * Screen.Width / LayoutWidth, Screen.Height / 2 + (layout.y - LayoutHeight / 2) * GuerrillaHud.FitUnit );

	static Vector2 BandUnit => new( Screen.Width / LayoutWidth, GuerrillaHud.FitUnit );

	/// <summary>
	/// The hexagon masks (ui_hexagon, 115 x 100 about their anchors, scaled) by when popup_reveal_anim brings each from alpha 0 to 1, over
	/// 0.01667 s: from both ends of the band in to its middle, the last at 0.30001 s.
	/// </summary>
	static readonly (Vector2 At, Vector2 Scale, float From)[] Hexagons =
	{
		(new( 635.556f, 131.378f ), new( 2.31304f, 2.38f ), 0), (new( 566.556f, -163.622f ), new( 2.31304f, 2.38f ), 0.01667f),
		(new( -623.444f, -173.622f ), new( 2.31304f, 2.38f ), 0.01667f), (new( 658.556f, -18.622f ), new( 2.31304f, 2.38f ), 0.03333f),
		(new( -694.444f, 195.378f ), new( 2.31304f, 2.38f ), 0.03333f), (new( 429.556f, -216.622f ), new( 1.47826f, 1.47f ), 0.05f),
		(new( -634.444f, 3.378f ), new( 2.31304f, 2.38f ), 0.05f), (new( 461.556f, -87.622f ), new( 1.47826f, 1.47f ), 0.06667f),
		(new( -489.444f, -81.622f ), new( 1.47826f, 1.47f ), 0.06667f), (new( 514.556f, 17.378f ), new( 1.47826f, 1.47f ), 0.08333f),
		(new( -508.444f, 51.378f ), new( 1.7f, 1.7f ), 0.08333f), (new( 473.556f, 115.378f ), new( 1.47826f, 1.47f ), 0.1f),
		(new( -562.444f, 163.378f ), new( 1.47826f, 1.47f ), 0.1f), (new( 353.556f, 149.378f ), new( 1.47826f, 1.47f ), 0.11667f),
		(new( -437.444f, 129.378f ), new( 1.47826f, 1.47f ), 0.11667f), (new( -410.444f, -161.622f ), new( 1.47826f, 1.47f ), 0.13334f),
		(new( 320.556f, -115.622f ), new( 2.31304f, 2.38f ), 0.13334f), (new( 391.556f, 20.378f ), new( 1.47826f, 1.47f ), 0.15f),
		(new( -347.444f, -28.622f ), new( 2.31304f, 2.38f ), 0.15f), (new( -272.444f, -187.622f ), new( 1.47826f, 1.47f ), 0.16667f),
		(new( 197.556f, -62.622f ), new( 1.47826f, 1.47f ), 0.16667f), (new( 178.556f, -197.622f ), new( 1.47826f, 1.47f ), 0.18334f),
		(new( -117.444f, 96.378f ), new( 1.47826f, 1.47f ), 0.18334f), (new( 250.556f, 90.378f ), new( 2.31304f, 2.38f ), 0.2f),
		(new( -105.444f, 232.378f ), new( 2.31304f, 2.38f ), 0.2f), (new( -208.444f, 6.378f ), new( 1.47826f, 1.47f ), 0.21667f),
		(new( -275.444f, 136.378f ), new( 2.31304f, 2.38f ), 0.21667f), (new( 49.556f, -207.622f ), new( 1.47826f, 1.47f ), 0.23334f),
		(new( 109.556f, 143.378f ), new( 1.47826f, 1.47f ), 0.23334f), (new( -206.444f, -115.622f ), new( 1.47826f, 1.47f ), 0.23334f),
		(new( 96.556f, -111.622f ), new( 1.47826f, 1.47f ), 0.25001f), (new( -92.444f, -185.622f ), new( 1.47826f, 1.47f ), 0.26667f),
		(new( 91.556f, 20.378f ), new( 1.47826f, 1.47f ), 0.26667f), (new( 35.556f, 203.378f ), new( 1.47826f, 1.47f ), 0.28334f),
		(new( -51.444f, -65.622f ), new( 2.31304f, 2.38f ), 0.28334f), (new( -1.444f, 94.378f ), new( 1.47826f, 1.47f ), 0.30001f),
	};

	/// <summary>
	/// The band (popup_frame at 640 360): popup_middle (depth 1, first) is ui_popup_basesquare tinted black from -699 -64, 1360 x 136
	/// (2 x 2 at 680 x 68); then popup_bottom (at -669 73) and popup_top (at -699 -64), each two of ui_popup_roughedge (510 x 58 at 1.41569
	/// across): the top's at 639 -43 and -10 -51, the bottom's at 1344 48 and 697 43 turned half round. The masks are drawn before popup_top
	/// and popup_bottom, so these show only where a hexagon has come in (vint_element_base::render RM 0x478520: the first mask among the
	/// children clears the stencil and writes it, the next that isn't tests it). The menus' items, the title, the description and the hints
	/// are hidden or empty for a loading box. Ours: a hexagon is taken as its box, unturned, and as writing nothing while at alpha 0.
	/// </summary>
	static void DrawBand( ref Painter painter, float t )
	{
		var unit = BandUnit;
		GuerrillaHud.Fill( ref painter, new Rect( BandAt( Frame + new Vector2( -699, -64 ) ), new Vector2( 1360, 136 ) * unit ), Color.Black );
		var edge = GuerrillaHud.Picture( "ui_popup_roughedge" );
		if ( edge is null ) return;
		const float last = 0.30001f;
		if ( t > last )
		{
			Edges( ref painter, edge, unit );
			return;
		}
		foreach ( var (at, scale, from) in Hexagons )
		{
			if ( t <= from ) continue;
			var half = new Vector2( 57.5f, 50 ) * scale;
			using ( painter.Scope() )
			{
				painter.Clip( new Rect( BandAt( Frame + at - half ), half * 2 * unit ), default );
				Edges( ref painter, edge, unit );
			}
		}
	}

	/// <summary>The band's rough edges, the later listed of the same depth first: popup_bottom's, then popup_top's.</summary>
	static void Edges( ref Painter painter, Texture edge, Vector2 unit )
	{
		var size = new Vector2( 510 * 1.41569f, 58 );
		var bottom = Frame + new Vector2( -669, 73 );
		var top = Frame + new Vector2( -699, -64 );
		// Turned half round about their anchors: from the anchor back by the size, mirrored both ways
		foreach ( var at in new[] { bottom + new Vector2( 697, 43 ), bottom + new Vector2( 1344, 48 ) } )
			GuerrillaHud.Flipped( ref painter, edge, new Rect( BandAt( at - size ), size * unit ), true, true, Color.White );
		foreach ( var at in new[] { top + new Vector2( -10, -51 ), top + new Vector2( 639, -43 ) } )
			GuerrillaHud.Texture( ref painter, edge, new Rect( BandAt( at ), size * unit ), Color.White );
	}

	/// <summary>Where loading_group is, in main_group at 0 0.</summary>
	static readonly Vector2 Box = new( 386, 333 );

	/// <summary>
	/// loading_anim: each slash fades in over 0.5 s and out over the next 0.5 s (tick_N_fadein, tick_N_fadeout), from when it starts. Its last
	/// tween (tick_5_fadeout) ends at 2.00071 s, and the script starts the animation again then (tween_end).
	/// </summary>
	static readonly (float In, float Out)[] Slashes = { (0, 0.5f), (0.23365f, 0.73365f), (0.5f, 1.00731f), (0.73429f, 1.23429f), (1, 1.50071f) };

	const float SlashesLoop = 1.50071f + 0.5f;

	/// <summary>The slashes' places (tick_fill_1 to 5) in tick_fill_main at -500.5 -592.5.</summary>
	static readonly float[] SlashX = { 788, 838.401f, 887.2f, 938, 988 };

	/// <summary>
	/// The loading box (loading_group at 386 333): loading_box (depth 10, ui_popup_loading 510 x 45 at 0.5 0.5), over it box_extension (5,
	/// ui_popup_longerbox 226 x 45 at -26 1), then the slashes (ui_tickfill 90 x 90 by their middles, at 615.4 down) and on top the text
	/// (LOADING: font_header from -17 6, tinted 0.98039 0.58824 0.01961), the title MENU_PC_PAUSED ("PAUSED") narrowed to fit 242
	/// (util_set_text_width).
	/// </summary>
	static void DrawBox( ref Painter painter, float t )
	{
		GuerrillaHud.Bitmap( ref painter, "ui_popup_loading", Box + new Vector2( 0.5f, 0.5f ), new( 510, 45 ), Vector2.One, 0, default, Color.White );
		GuerrillaHud.Bitmap( ref painter, "ui_popup_longerbox", Box + new Vector2( -26, 1 ), new( 226, 45 ), Vector2.One, 0, default, Color.White );
		float loop = t % SlashesLoop;
		var slashes = Box + new Vector2( -500.5f, -592.5f );
		for ( int n = 0; n < Slashes.Length; n++ )
		{
			var (fadeIn, fadeOut) = Slashes[n];
			float alpha = loop < fadeOut ? ((loop - fadeIn) / 0.5f).Clamp( 0, 1 ) : 1 - ((loop - fadeOut) / 0.5f).Clamp( 0, 1 );
			if ( alpha <= 0 ) continue;
			GuerrillaHud.Bitmap( ref painter, "ui_tickfill", slashes + new Vector2( SlashX[n], 615.4f ), new( 90, 90 ), Vector2.One, 0, new( -45, -45 ), Color.White.WithAlpha( alpha ) );
		}
		// Ours: the Steam Edition's texts haven't it; Re-Mars-tered's English (locatexts_en_us) is said then
		string text = WeaponCabinet.GameWord( "MENU_PC_PAUSED" );
		if ( text == "MENU_PC_PAUSED" ) text = "PAUSED";
		float wide = GuerrillaFont.Get( "font_header" )?.Width( text ) ?? 0;
		float across = wide > 242 ? 242 / wide : 1;
		GuerrillaHud.Words( ref painter, "font_header", text, Box + new Vector2( -17, 6 ), new( across, 1 ), new Color( 0.98039f, 0.58824f, 0.01961f ) );
	}
}
