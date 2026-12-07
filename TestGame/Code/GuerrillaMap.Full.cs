namespace RfgMountTest;

/// <summary>
/// Guerrilla's world map: its world picture on black, the zones' own pictures once zoomed in close, its crosshair in the middle, the
/// player's icon turned the way the camera looks, the vehicles and the nav beacon. Its zoom and keys are Guerrilla's as RFA-Mod ported
/// them (guerrilla_hud.cpp, "Guerrilla's world map"): it opens zoomed all the way out on the player; W A S D pan, the wheel or Page Up and
/// Page Down zoom, the left button centres on the spot clicked, the right one puts the beacon there or takes it away, Space centres on
/// the player, Tab or Esc closes it. The crosshair's shape is Guerrilla's document's (rfg_ui_fullscreen: crosshair_main).
/// </summary>
public sealed partial class GuerrillaMap
{
	/// <summary>Guerrilla's zoom, 0.1 to 0.8, shown as (zoom - 0.1) / 0.7, changed at half a unit a second (fullscreen_map_get_zoom_info, fsm_determine_zoom_level); a step of the wheel RFA-Mod's.</summary>
	const float ZoomLeast = 0.1f, ZoomMost = 0.8f, ZoomPerSecond = 0.5f, ZoomPerNotch = 0.05f;

	/// <summary>How much of the world the screen's height shows (RFA-Mod's): all of it zoomed out, 400 m zoomed in, evenly between on a log scale.</summary>
	const float ViewMostMetres = 12 * ZoneMetres, ViewLeastMetres = 400;

	/// <summary>Panning moves this much of the screen's height a second (RFA-Mod's).</summary>
	const float PanPerSecond = 0.6f;

	/// <summary>The zones' own pictures are drawn when the view is closer than this.</summary>
	const float ZonePicturesBelow = 2000;

	/// <summary>The player's icon (the document's map icon at 1.2 of its 32 pixels), the others (40-pixel pictures at half), in layout units; something drawn to scale is never smaller than VehicleLeast.</summary>
	const float PlayerUnits = 32 * 1.2f, FullIconUnits = 20, VehicleLeast = 12;

	/// <summary>Guerrilla's crosshair orange (crosshair_main's corners' tint).</summary>
	static readonly Color CrosshairColour = new( 1, 0.502f, 0 );

	Vector2 _centre;
	float _zoom = ZoomLeast;
	float _wheelFor, _wheelWay;
	MouseVisibility _mouseWas;
	readonly LastingSound _zoomIn = new( "HUD_MAP_FULL_ZOOM_IN_ATTACK_01", "HUD_MAP_FULL_ZOOM_IN_LOOP_01", "HUD_MAP_FULL_ZOOM_IN_RELEASE_01" );
	readonly LastingSound _zoomOut = new( "HUD_MAP_FULL_ZOOM_OUT_START_01", "HUD_MAP_FULL_ZOOM_OUT_LOOP_01", "HUD_MAP_FULL_ZOOM_OUT_RELEASE_01" );
	readonly LastingSound _scroll = new( null, "HUD_MAP_FULL_SCROLL_LOOP_01", "HUD_MAP_FULL_SCROLL_RELEASE_01" );

	float ViewMetres => ViewMostMetres * MathF.Pow( ViewLeastMetres / ViewMostMetres, (_zoom - ZoomLeast) / (ZoomMost - ZoomLeast) );

	/// <summary>Screen pixels a pixel of the world picture.</summary>
	float PictureScale => Screen.Height / (ViewMetres / ZoneMetres * ZonePixels);

	/// <summary>
	/// The game's time while the world map is open: as good as stopped, so nothing moves, steps its physics or thinks, while the map
	/// goes on in real time. Not s&amp;box's 0: that makes a frame's time 0, which the game's code divides by in places (turning,
	/// spines, vehicle sounds, cloth); a millionth keeps those finite, and a physics step comes once in hours of the map open.
	/// </summary>
	const float Paused = 1e-6f;

	/// <summary>The game's time scale before the world map opened, given back when it closes.</summary>
	float _timeScaleWas = 1;

	/// <summary>The game's sounds the world map paused when it opened: only its own are heard while it is open.</summary>
	readonly List<GuerrillaSound> _hushed = new();

	void OpenMap( GuerrillaPlayer player )
	{
		Open = true;
		_timeScaleWas = Scene.TimeScale;
		Scene.TimeScale = Paused;
		foreach ( var sound in GuerrillaSounds.Playing )
		{
			if ( !sound.Handle.IsValid() || sound.Handle.Paused ) continue;
			sound.Handle.Paused = true;
			_hushed.Add( sound );
		}
		_centre = PictureAt( PlaceOf( player ) );
		_zoom = ZoomLeast;
		_miniZoom.Set( false );
		_mouseWas = Mouse.Visibility;
		Mouse.Visibility = MouseVisibility.Visible;
		Sound( "HUD_MAP_FULL_OPEN" );
	}

	void Close( bool sound )
	{
		Open = false;
		Scene.TimeScale = _timeScaleWas;
		foreach ( var hushed in _hushed )
		{
			if ( !hushed.Handle.IsValid() ) continue;
			hushed.Handle.Paused = false;
			// Kept on as it was, should it have been taken for over while paused
			if ( !GuerrillaSounds.Playing.Contains( hushed ) ) GuerrillaSounds.Playing.Add( hushed );
		}
		_hushed.Clear();
		_zoomIn.Set( false );
		_zoomOut.Set( false );
		_scroll.Set( false );
		Mouse.Visibility = _mouseWas;
		if ( sound ) Sound( "HUD_MAP_FULL_CLOSE" );
	}

	/// <summary>The world picture's pixel under the mouse.</summary>
	Vector2 UnderMouse => _centre + (Mouse.Position - Screen.Size / 2) / PictureScale;

	void FullMapKeys( GuerrillaPlayer player )
	{
		// In real time: the game's is paused
		float delta = RealTime.Delta;
		var pan = new Vector2( (Input.Down( "right" ) ? 1 : 0) - (Input.Down( "left" ) ? 1 : 0), (Input.Down( "backward" ) ? 1 : 0) - (Input.Down( "forward" ) ? 1 : 0) );
		_centre += pan * PanPerSecond * (ViewMetres / ZoneMetres * ZonePixels) * delta;
		_scroll.Set( pan != Vector2.Zero );

		// The keys zoom while held, the wheel a step a notch; the wheel's zoom sounds as if held a moment
		float keys = (Input.Keyboard.Down( "pgup" ) || Input.Keyboard.Down( "=" ) ? 1 : 0) - (Input.Keyboard.Down( "pgdn" ) || Input.Keyboard.Down( "-" ) ? 1 : 0);
		float wheel = Input.MouseWheel.y;
		if ( wheel != 0 )
		{
			_wheelFor = 0.2f;
			_wheelWay = MathF.Sign( wheel );
		}
		else _wheelFor -= delta;
		float was = _zoom;
		_zoom = (_zoom + keys * ZoomPerSecond * delta + wheel * ZoomPerNotch).Clamp( ZoomLeast, ZoomMost );
		float way = keys != 0 ? keys : _wheelFor > 0 ? _wheelWay : 0;
		_zoomIn.Set( way > 0 && (_zoom != was || _wheelFor > 0) && _zoom < ZoomMost );
		_zoomOut.Set( way < 0 && (_zoom != was || _wheelFor > 0) && _zoom > ZoomLeast );

		if ( Input.Pressed( "attack1" ) ) _centre = UnderMouse;
		if ( Input.Pressed( "attack2" ) ) PlaceBeacon( UnderMouse, PlaceOf( player ).z );
		if ( Input.Pressed( "jump" ) ) _centre = PictureAt( PlaceOf( player ) );
		_centre = new Vector2( _centre.x.Clamp( 0, PicturePixels ), _centre.y.Clamp( 0, PicturePixels ) );
	}

	/// <summary>
	/// Guerrilla's beacon key (fsm_determine_player_marker): a beacon there is taken away, else one is put on the spot; past the map's edge
	/// its menus' "invalid" sound. Guerrilla also refuses a spot in the fog of war or a border zone, which come later.
	/// </summary>
	void PlaceBeacon( Vector2 pixel, float height )
	{
		if ( Beacon is not null )
		{
			Beacon = null;
			Sound( "HUD_MAP_FULL_GPS_REMOVE" );
		}
		else if ( pixel.x > 0 && pixel.y > 0 && pixel.x < PicturePixels && pixel.y < PicturePixels )
		{
			Beacon = PlaceAt( pixel, height );
			Sound( "HUD_MAP_FULL_GPS_PLACE" );
		}
		else Sound( "SYS_MENU_SELECT_NEGATIVE" );
	}

	/// <summary>Takes the beacon away, for whatever reaches it.</summary>
	public void ClearBeacon() => Beacon = null;

	public void DrawFullMap( ref Painter painter, GuerrillaPlayer player )
	{
		var icons = GatherIcons();
		float unit = GuerrillaHud.Unit, scale = PictureScale;
		var middle = Screen.Size / 2;
		Vector2 OnScreen( Vector2 pixel ) => middle + (pixel - _centre) * scale;

		GuerrillaHud.Fill( ref painter, new Rect( 0, 0, Screen.Width, Screen.Height ), Color.Black );
		GuerrillaHud.Texture( ref painter, HudPictures.Get( "textures/terr01_map" ), new Rect( OnScreen( Vector2.Zero ), PicturePixels * scale ), Color.White );
		if ( ViewMetres < ZonePicturesBelow )
		{
			var first = _centre - middle / scale;
			var last = _centre + middle / scale;
			for ( int column = Math.Max( (int)(first.x / ZonePixels) + 2, 2 ); column <= Math.Min( (int)(last.x / ZonePixels) + 2, 13 ); column++ )
				for ( int row = Math.Max( (int)(first.y / ZonePixels) + 2, 2 ); row <= Math.Min( (int)(last.y / ZonePixels) + 2, 13 ); row++ )
					if ( HudPictures.Get( ZonePicture( column, row ) ) is { } zone )
						GuerrillaHud.Texture( ref painter, zone, new Rect( OnScreen( new Vector2( column - 2, row - 2 ) * ZonePixels ), ZonePixels * scale ), Color.White );
		}

		float metres = scale * ZonePixels / ZoneMetres;
		foreach ( var icon in icons )
		{
			if ( !icon.OnWorldMap ) continue;
			float size = icon.Metres > 0 ? MathF.Max( icon.Metres * metres, VehicleLeast * unit ) : FullIconUnits * unit;
			GuerrillaHud.Picture( ref painter, HudPictures.Get( PicturePath( icon.Picture ) ), OnScreen( PictureAt( icon.Place ) ), size, icon.Heading ?? 0, icon.Tint );
		}
		if ( Beacon is { } beacon )
			GuerrillaHud.Picture( ref painter, HudPictures.Get( "pictures/ui_map_icon_end_point" ), OnScreen( PictureAt( beacon ) ), FullIconUnits * Bob * unit, 0, BeaconColour );
		GuerrillaHud.Picture( ref painter, HudPictures.Get( "pictures/ui_map_icon_player" ), OnScreen( PictureAt( PlaceOf( player ) ) ), PlayerUnits * unit, HeadingOf( Scene.Camera.WorldRotation.Forward ), Color.White );

		Crosshair( ref painter, middle, unit );

		float percent = (_zoom - ZoomLeast) / (ZoomMost - ZoomLeast) * 100;
		// Guerrilla's zoom readout (zoom_level_group, at the right) and hints (hints_main), in its fonts
		GuerrillaHud.Text( ref painter, "font_body", "ZOOM", GuerrillaHud.At( new Vector2( 1150, 64 ), true ), 1, new Vector2( 0.8f ), Color.White, new Vector2( 1, 1.5f ) );
		GuerrillaHud.Text( ref painter, "font_numbers", $"{percent:0}%", GuerrillaHud.At( new Vector2( 1240, 64 ), true ), 1, new Vector2( 0.9f, 0.7f ), CrosshairColour, new Vector2( 1, 1.5f ) );
		string beaconHint = Beacon is null ? "PLACE BEACON" : "REMOVE BEACON";
		GuerrillaHud.Text( ref painter, "font_body", $"TAB  BACK     W A S D  PAN     WHEEL  ZOOM     LEFT CLICK  MOVE     RIGHT CLICK  {beaconHint}     SPACE  CENTER",
			GuerrillaHud.At( new Vector2( 116, 680 ) ), -1, new Vector2( 0.6f ), Color.White, new Vector2( 1, 1.5f ) );
	}

	/// <summary>
	/// Guerrilla's crosshair: four corners 10 units from the middle, each with its hook (ui_fsmap_reticule) and two bars 4 units thick
	/// running 100 units outward from 11 units, and a faint cross (fine_aim1, 2) in the middle.
	/// </summary>
	static void Crosshair( ref Painter painter, Vector2 middle, float unit )
	{
		var faint = CrosshairColour.WithAlpha( 0.33f );
		GuerrillaHud.Fill( ref painter, new Rect( middle - new Vector2( 5, 1 ) * unit, new Vector2( 10, 2 ) * unit ), faint );
		GuerrillaHud.Fill( ref painter, new Rect( middle - new Vector2( 1, 5 ) * unit, new Vector2( 2, 10 ) * unit ), faint );
		var hook = HudPictures.Get( "pictures/ui_fsmap_reticule" );
		foreach ( var (x, y, turn) in new[] { (-1, -1, MathF.PI), (1, -1, MathF.PI * 1.5f), (1, 1, 0f), (-1, 1, MathF.PI / 2) } )
		{
			var corner = middle + new Vector2( x, y ) * 10 * unit;
			// The bars: one along y, one along x, from 11 to 111 units out
			var along = new Rect( corner + new Vector2( x < 0 ? -4 : 0, y < 0 ? -111 : 11 ) * unit, new Vector2( 4, 100 ) * unit );
			var across = new Rect( corner + new Vector2( x < 0 ? -111 : 11, y < 0 ? -4 : 0 ) * unit, new Vector2( 100, 4 ) * unit );
			GuerrillaHud.Fill( ref painter, along, CrosshairColour );
			GuerrillaHud.Fill( ref painter, across, CrosshairColour );
			// The hook's top left is at the corner, turned with it
			GuerrillaHud.Picture( ref painter, hook, corner + new Vector2( x, y ) * 6 * unit, 12 * unit, turn, CrosshairColour );
		}
	}
}
