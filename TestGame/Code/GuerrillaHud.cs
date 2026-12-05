namespace RfgMountTest;

/// <summary>
/// Guerrilla's HUD, drawn once a frame with one painter in Guerrilla's order: the blood at the screen's edges and the health meter
/// (rfg_ui_hud_health), the weapon's reticle, ammunition and weapon select (<see cref="WeaponHud"/>), the minimap
/// (<see cref="GuerrillaMap"/>); the world map instead of all of them while it is open. Places and sizes are Guerrilla's documents',
/// laid out for a screen 1280 x 720: a layout unit is a 720th of the screen's height; what Guerrilla anchored at the right keeps its
/// distance from the right edge on wider screens.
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
	/// The player walking or driving, or null while the camera flies. A driver's player component is off while he drives
	/// (<see cref="VehicleDriver"/>), so he is found through his driving then.
	/// </summary>
	public static GuerrillaPlayer Player( Scene scene )
	{
		var walking = scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault( x => !x.Flying );
		if ( walking.IsValid() ) return walking;
		var driver = scene.GetAllComponents<VehicleDriver>().FirstOrDefault( x => x.Drives );
		return driver.IsValid() ? driver.GetComponent<GuerrillaPlayer>( true ) : null;
	}

	/// <summary>Whether the player drives: Guerrilla shows no reticle or ammunition then.</summary>
	static bool Drives( GuerrillaPlayer player ) => player.GetComponent<VehicleDriver>() is { Drives: true };

	void Draw()
	{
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
			DrawHealth( ref painter, player );
			if ( !Drives( player ) && player.GetComponent<WeaponHud>() is { } weapon ) weapon.Draw( ref painter );
			map?.DrawMinimap( ref painter, player );
		}
		finally
		{
			painter.Dispose();
		}
	}

	/// <summary>The health meter's bar under its fill: black at a third (the_health_meter_bg), and its top left and size (health_meter_main).</summary>
	static readonly Vector2 MeterAt = new( 461, 63 ), MeterSize = new( 358, 6 );

	/// <summary>
	/// Guerrilla's health (rfg_ui_hud_health.lua, health_change): dark red blood from the screen's four corners (ui_hud_blood_gradient,
	/// its group at the screen's middle scaled 2.02) as much as health is missing; the meter at the top only while hurt, red (as red as
	/// what is missing, at least half), blinking at 60 % and below; in a vehicle its health in orange, blinking at 30 % and below.
	/// </summary>
	void DrawHealth( ref Painter painter, GuerrillaPlayer player )
	{
		if ( Health is null ) return;
		var (health, vehicle) = Health( player );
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
		var bar = new Rect( At( MeterAt ), MeterSize * unit );
		Fill( ref painter, bar, Color.Black.WithAlpha( 0.33f * alpha ) );
		var filled = bar with { Width = bar.Width * shown.Clamp( 0, 1 ) };
		if ( vehicle is not null ) Fill( ref painter, filled, new Color( 1, 0.74f, 0.26f, alpha ) );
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

	/// <summary>Guerrilla's text in one of its fonts by a point of it (align -1 left, 0 middle, 1 right), its letters scaled across and down; with a shadow behind it if given (its offset, in layout units).</summary>
	public static void Text( ref Painter painter, string font, string text, Vector2 at, float align, Vector2 scale, Color tint, Vector2? shadow = null, float shadowAlpha = 0.67f )
	{
		if ( GuerrillaFont.Get( font ) is not { } guerrilla ) return;
		float unit = Unit;
		if ( shadow is { } by ) guerrilla.Draw( ref painter, text, at + by * unit, align, scale * unit, Color.Black.WithAlpha( shadowAlpha * tint.a ) );
		guerrilla.Draw( ref painter, text, at, align, scale * unit, tint );
	}
}
