namespace RfgMountTest;

/// <summary>
/// Guerrilla's minimap: the map around the player turned so the camera looks up, cut by Guerrilla's octagon (map_mini_mask), under its
/// frame (ui_map_overlay: the frame, its shading and the player's arrow). Its place and background are Guerrilla's HUD document's
/// (rfg_ui_hud: hud_group, mini_map_main, map_overlay, mini_map_bg_main); its reach, zoom, north marker and icons Guerrilla's cartographer's,
/// as RFA-Mod read them (rfg_ui_hud.lua). The map inside the octagon is put together on the CPU, a texture a frame: the HUD's painter
/// has no masks of a picture.
/// </summary>
public sealed partial class GuerrillaMap
{
	/// <summary>The frame's top left on the layout (hud_group + mini_map_main + map_overlay's anchors) and its size (ui_map_overlay's).</summary>
	static readonly Vector2 FrameAt = new( -110.667f + 169 + 44.1901f, -78.1667f + 536.167f + 34.1607f );
	const float Frame = 170;

	/// <summary>Pixels across of the map put together: the mask's, which covers the frame.</summary>
	const int Composed = 256;

	/// <summary>Guerrilla's zoom: metres from the player to the frame's edge, changed at 50 m a second (determine_map_information_mini, change_minimap_zoom).</summary>
	const float NearRadius = 40, FarRadius = 80, MiniZoomPerSecond = 50;

	/// <summary>And this much more for each metre a second the vehicle the player drives goes.</summary>
	const float SpeedRadius = 0.5f;

	/// <summary>Guerrilla's icons are 26 screen pixels across at 1080p, its north marker 40 (RFA-Mod: 1.5 pixels a layout unit there); smaller as it zooms out, to 0.75.</summary>
	const float IconUnits = 26 / 1.5f, NorthUnits = 40 / 1.5f, LeastIconScale = 0.75f;

	/// <summary>The north marker's distance from the middle, the octagon's edge; a sticky icon further than 0.9 of the reach sits at 0.9.</summary>
	const float NorthRim = 80, StickyRim = 0.9f;

	/// <summary>Guerrilla's minimap background (mini_map_bg_1 to 4: ui_hud_weapon_bg, 143 x 118, the group scaled 1.2): middle, turn, scale.</summary>
	static readonly (Vector2 At, float Turn, Vector2 Scale)[] Splatter =
	{
		(new( 100.369f, 96.3902f ), -0.4538f, Vector2.One),
		(new( 182.231f, 76.0877f ), 1.2043f, Vector2.One),
		(new( 194.863f, 153.419f ), -3.6303f, Vector2.One),
		(new( 95.3194f, 166.35f ), -1.5708f, new Vector2( 0.8f, 1 )),
	};
	static readonly Vector2 SplatterAt = new( -110.667f + 169 - 42.4769f, -78.1667f + 536.167f - 29.9993f );

	float _radius = NearRadius;
	float _speed;
	readonly Color32[] _composed = new Color32[Composed * Composed];
	readonly Color32[][] _zones = new Color32[16 * 16][];
	readonly (int Width, int Height)[] _zoneSizes = new (int, int)[16 * 16];
	Texture _minimap;
	readonly LastingSound _miniZoom = new( null, "HUD_MAP_MINI_ZOOM_LOOP", "HUD_MAP_MINI_ZOOM_RELEASE" );

	/// <summary>Guerrilla's ZOOM IN / ZOOM OUT MINIMAP: Page Up and Page Down, or = and -.</summary>
	void MinimapKeys()
	{
		float by = (Input.Keyboard.Down( "pgdn" ) || Input.Keyboard.Down( "-" ) ? 1 : 0) - (Input.Keyboard.Down( "pgup" ) || Input.Keyboard.Down( "=" ) ? 1 : 0);
		float was = _radius;
		_radius = (_radius + by * MiniZoomPerSecond * Time.Delta).Clamp( NearRadius, FarRadius );
		_miniZoom.Set( _radius != was );
	}

	public void DrawMinimap( ref Painter painter, GuerrillaPlayer player )
	{
		var icons = GatherIcons();
		float unit = GuerrillaHud.Unit;
		var frame = new Rect( FrameAt * unit, Frame * unit );
		var middle = frame.Center;

		if ( HudPictures.Get( "pictures/ui_hud_weapon_bg" ) is { } splatter )
			foreach ( var (at, turn, stretch) in Splatter )
				GuerrillaHud.Picture( ref painter, splatter, (SplatterAt + at * 1.2f) * unit, new Vector2( 143, 118 ) * stretch * 1.2f * unit, turn, Color.White );

		// The reach: the zoom, and half the vehicle's speed while driving (smoothed over half a second)
		var driver = player.GetComponent<VehicleDriver>();
		float speed = driver is { Drives: true, Vehicle: { } vehicle } && vehicle.IsValid() ? vehicle.Velocity.Length / M : 0;
		_speed = MathX.Lerp( _speed, speed, (Time.Delta / 0.5f).Clamp( 0, 1 ) );
		float radius = _radius + SpeedRadius * _speed;
		float heading = HeadingOf( Scene.Camera.WorldRotation.Forward );
		var here = PlaceOf( player );

		if ( Compose( Metres( here ), heading, radius ) )
		{
			_minimap ??= Texture.Create( Composed, Composed, ImageFormat.RGBA8888 ).WithDynamicUsage().Finish();
			_minimap.Update( new ReadOnlySpan<Color32>( _composed ), 0, 0, Composed, Composed );
			GuerrillaHud.Texture( ref painter, _minimap, frame, Color.White );
		}

		// Frame units a metre, and where a place is in the frame (from its middle)
		float scale = Frame / 2 / radius;
		float sine = MathF.Sin( heading ), cosine = MathF.Cos( heading );
		Vector2 InFrame( Vector3 place )
		{
			var d = (Metres( place ) - Metres( here )) * scale;
			// East and north to the frame's right and down, turned against the camera
			return new( d.x * cosine - d.y * sine, -d.x * sine - d.y * cosine );
		}
		float zoomedOut = ((_radius - NearRadius) / (FarRadius - NearRadius)).Clamp( 0, 1 );
		float iconUnits = IconUnits * (1 - (1 - LeastIconScale) * zoomedOut);

		// Things drawn to scale (vehicles), inside the octagon only
		foreach ( var icon in icons )
		{
			if ( !icon.OnMinimap || icon.Metres <= 0 ) continue;
			var at = InFrame( icon.Place );
			if ( !InOctagon( at ) ) continue;
			float size = MathF.Max( icon.Metres * scale, 4 ) * unit;
			GuerrillaHud.Picture( ref painter, HudPictures.Get( $"pictures/{icon.Picture}" ), middle + at * unit, size, (icon.Heading ?? heading) - heading, icon.Tint );
		}

		GuerrillaHud.Texture( ref painter, HudPictures.Get( "pictures/ui_map_overlay" ), frame, Color.White );

		// Guerrilla's north marker on the rim
		GuerrillaHud.Picture( ref painter, HudPictures.Get( "pictures/ui_map_icon_north" ), middle + new Vector2( -sine, -cosine ) * NorthRim * unit, NorthUnits * unit, 0, Color.White );

		// Icons, upright and over the frame; sticky ones further than the rim sit on it
		foreach ( var icon in icons )
			if ( icon.OnMinimap && icon.Metres <= 0 && OnMinimap( InFrame( icon.Place ), icon.Sticky ) is { } at )
				GuerrillaHud.Picture( ref painter, HudPictures.Get( $"pictures/{icon.Picture}" ), middle + at * unit, iconUnits * unit, 0, icon.Tint );
		if ( Beacon is { } beacon && OnMinimap( InFrame( beacon ), true ) is { } beaconAt )
			GuerrillaHud.Picture( ref painter, HudPictures.Get( "pictures/ui_map_icon_end_point" ), middle + beaconAt * unit, iconUnits * Bob * unit, 0, BeaconColour );
	}

	/// <summary>Where an icon at a point of the frame (from its middle) is drawn: a sticky one further than the rim on it, another only inside the octagon.</summary>
	Vector2? OnMinimap( Vector2 at, bool sticky )
	{
		float rim = Frame / 2 * StickyRim;
		if ( sticky ) return at.Length > rim ? at.Normal * rim : at;
		return at.Length <= rim && InOctagon( at ) ? at : null;
	}

	/// <summary>Whether a point of the frame (from its middle) is inside the octagon (the mask's own).</summary>
	bool InOctagon( Vector2 at )
	{
		var mask = HudPictures.Pixels( "textures/map_mini_mask", out int width, out int height );
		if ( mask is null ) return false;
		int x = (int)((at.x / Frame + 0.5f) * width), y = (int)((at.y / Frame + 0.5f) * height);
		return x >= 0 && y >= 0 && x < width && y < height && mask[y * width + x].a > 127;
	}

	/// <summary>
	/// Puts the map inside the octagon together: each pixel from the zone's own picture where it is loaded, else from the world picture,
	/// the mask's alpha as its own. False until the mask and the world picture are loaded.
	/// </summary>
	/// <param name="here">The player, in metres east and north.</param>
	bool Compose( Vector2 here, float heading, float radius )
	{
		var mask = HudPictures.Pixels( "textures/map_mini_mask", out int maskWidth, out int maskHeight );
		var world = HudPictures.Pixels( "textures/terr01_map", out int worldWidth, out int worldHeight );
		if ( mask is null || world is null ) return false;

		// The zones the octagon can reach (its corners are at most 1.42 of the reach away)
		Array.Clear( _zones );
		float reach = radius * 1.42f;
		int firstColumn = (int)MathF.Floor( (here.x - reach) / ZoneMetres + 8 ), lastColumn = (int)MathF.Floor( (here.x + reach) / ZoneMetres + 8 );
		int firstRow = (int)MathF.Floor( 8 - (here.y + reach) / ZoneMetres ), lastRow = (int)MathF.Floor( 8 - (here.y - reach) / ZoneMetres );
		for ( int column = Math.Max( firstColumn, 0 ); column <= Math.Min( lastColumn, 15 ); column++ )
			for ( int row = Math.Max( firstRow, 0 ); row <= Math.Min( lastRow, 15 ); row++ )
			{
				_zones[column * 16 + row] = HudPictures.Pixels( ZonePicture( column, row ), out int width, out int height );
				_zoneSizes[column * 16 + row] = (width, height);
			}

		// Metres a frame unit
		float metres = radius / (Frame / 2);
		float sine = MathF.Sin( heading ), cosine = MathF.Cos( heading );
		for ( int y = 0; y < Composed; y++ )
		{
			float down = (y + 0.5f) * Frame / Composed - Frame / 2;
			int maskRow = Math.Min( y * maskHeight / Composed, maskHeight - 1 ) * maskWidth;
			for ( int x = 0; x < Composed; x++ )
			{
				var alpha = mask[maskRow + Math.Min( x * maskWidth / Composed, maskWidth - 1 )].a;
				if ( alpha == 0 )
				{
					_composed[y * Composed + x] = default;
					continue;
				}
				float right = (x + 0.5f) * Frame / Composed - Frame / 2;
				// The frame's right and down turned back with the camera to east and south
				float east = here.x + (right * cosine - down * sine) * metres;
				float north = here.y - (right * sine + down * cosine) * metres;
				float columnAt = east / ZoneMetres + 8, rowAt = 8 - north / ZoneMetres;
				int column = (int)MathF.Floor( columnAt ), row = (int)MathF.Floor( rowAt );
				Color32 colour;
				if ( column is >= 0 and < 16 && row is >= 0 and < 16 && _zones[column * 16 + row] is { } zone )
				{
					var (width, height) = _zoneSizes[column * 16 + row];
					colour = Sample( zone, width, height, (columnAt - column) * width, (rowAt - row) * height );
				}
				else if ( columnAt is >= 2 and < 14 && rowAt is >= 2 and < 14 )
					colour = Sample( world, worldWidth, worldHeight, (columnAt - 2) / 12 * worldWidth, (rowAt - 2) / 12 * worldHeight );
				else colour = new Color32( 0, 0, 0 );
				colour.a = alpha;
				_composed[y * Composed + x] = colour;
			}
		}
		return true;
	}

	/// <summary>A picture's colour between its pixels.</summary>
	static Color32 Sample( Color32[] pixels, int width, int height, float x, float y )
	{
		x -= 0.5f;
		y -= 0.5f;
		int left = (int)MathF.Floor( x ), top = (int)MathF.Floor( y );
		float across = x - left, along = y - top;
		int x0 = Math.Clamp( left, 0, width - 1 ), x1 = Math.Clamp( left + 1, 0, width - 1 );
		int y0 = Math.Clamp( top, 0, height - 1 ) * width, y1 = Math.Clamp( top + 1, 0, height - 1 ) * width;
		Color32 a = pixels[y0 + x0], b = pixels[y0 + x1], c = pixels[y1 + x0], d = pixels[y1 + x1];
		byte Mix( byte p, byte q, byte r, byte s ) => (byte)MathX.Lerp( MathX.Lerp( p, q, across ), MathX.Lerp( r, s, across ), along );
		return new Color32( Mix( a.r, b.r, c.r, d.r ), Mix( a.g, b.g, c.g, d.g ), Mix( a.b, b.b, c.b, d.b ) );
	}
}
