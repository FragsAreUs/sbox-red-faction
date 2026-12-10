using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// What Guerrilla's minimap shows over its map (cartographer::render_mini, RM 0x882130): the people near the player and the radar sweep they fade behind,
/// the alert light at its top right, the EDF's important buildings, the nearest safehouse, the missions' starts and the ammo crates pinned to its rim,
/// and the player's arrow under the camera's cone. Sizes are as at 1080p (1.5 screen pixels a layout unit, as <see cref="IconUnits"/>): Guerrilla drew
/// its blips and icons in screen pixels, its arrow and cone by the HUD's scale.
/// </summary>
public sealed partial class GuerrillaMap
{
	/// <summary>render_player (RM 0x8723A0): the arrow a square of ±Player_scale (0x1661268, 5) × 4 by the HUD's scale; the cone a box ±Player_scale × 7 across and twice that ahead.</summary>
	const float ArrowHalf = 5 * 4, ConeHalf = 5 * 7;

	/// <summary>render_player: the arrow green (0xFF00FF00), the cone gold (0xFF00D7FF).</summary>
	static readonly Color ArrowColour = new Color32( 0, 255, 0 ), ConeColour = new Color32( 255, 215, 0 );

	/// <summary>render_humans (RM 0x86D710): a person's dot ±4 × 1.5 screen pixels by the zoom's scale; its ring ±4 × Minimap_radar_blip_scale (0x16611E0, 2) × 1.5 by the ring's size.</summary>
	const float DotUnits = 2 * 4 * 1.5f / 1.5f, RingUnits = 2 * 4 * 2 * 1.5f / 1.5f;

	/// <summary>The ring's size as the sweep passes and how much it grows a sweep (Minimap_blip_start_scale 0x1661200, Minimap_radar_blip_scale_rate 0x16611E4).</summary>
	const float RingStart = 0.5f, RingGrowth = 6;

	/// <summary>The ring's opacity (Minimap_blip_opacity 0x16611FC, 128) and what it adds to the dot's colour (0x16611F8, 128).</summary>
	const float RingOpacity = 128 / 255f, RingLighter = 128 / 255f;

	/// <summary>render_scan_line (RM 0x863A60): the line goes down Minimap_radar_update_rate (150) screen pixels a second.</summary>
	const float SweepUnits = 150 / 1.5f;

	/// <summary>get_human_color (RM 0x862400): allies yellow, the hostile red, Marauders purple.</summary>
	static readonly Color AllyColour = new Color32( 240, 200, 52 ), HostileColour = new Color32( 148, 13, 0 ), MarauderColour = new Color32( 120, 80, 130 );

	/// <summary>
	/// The sticky icons' reach: a mission's start within 250 m of the player across (62500 at RM 0x878354), an ammo crate within 100 m (10000 at
	/// 0x878433), the important buildings within a box of ±250 m round the map's middle (collect_structures RM 0x872E80, collected once a second).
	/// </summary>
	const float MissionStartMetres = 250, AmmoBoxMetres = 100, BuildingBoxMetres = 250;

	/// <summary>rfg_ui_hud.vint_doc's alert_level_group in mini_map_main in hud_group: the anchors added up.</summary>
	static readonly Vector2 AlertAt = new( -110.667f + 169 + 747.833f, -78.1667f + 536.167f - 18.4997f );

	/// <summary>Where the sweep's line is, in frame units from the frame's top: from 0 to twice the frame's height, then 0 again.</summary>
	float _sweep;

	int _alertShown = -1;
	float _alertSince;

	readonly List<(Vector3 Place, int Importance)> _buildings = new();
	float _buildingsAt = float.MinValue;

	/// <summary>The people's blips this frame: where in the frame and their colour.</summary>
	readonly List<(Vector2 At, Color Tint)> _blips = new();

	/// <summary>
	/// The alert light (rfg_ui_hud: alert_level_group's ink splat, the light's black under it, the light, its frame and its shine), coloured as the
	/// HUD's script's alert_level does by the AlertLevel item's value (hud_ui_process_alert_level_info RM 0x895520): the level × 25 and, inside the
	/// level's band, 25 more, so 25 green, 50 yellow, 75 orange, 100 red. Over green the shine grows and fades again and again
	/// (mini_map_alert_anim's tweens, restarted when the level changes). Ours: the level is <see cref="Combat.Alert"/>, until Guerrilla's alert level is built.
	/// </summary>
	void DrawAlert( ref Painter painter, float unit )
	{
		int level = Math.Clamp( Combat.Alert, 0, 3 );
		if ( level != _alertShown )
		{
			_alertShown = level;
			_alertSince = Time.Now;
		}
		var (tint, duration, alphaEnd, scaleEnd) = level switch
		{
			0 => (new Color( 0.01f, 0.64f, 0.01f ), 0f, 0f, 0.8f),
			1 => (new Color( 0.98f, 0.90f, 0.02f ), 1f, 0.33f, 1f),
			2 => (new Color( 1f, 0.40f, 0f ), 0.75f, 0.5f, 1.2f),
			_ => (new Color( 0.70f, 0.08f, 0.08f ), 0.5f, 0.75f, 1.5f),
		};
		void Bitmap( ref Painter painter, string picture, Vector2 anchor, Vector2 size, float scale, float turn, Color colour ) =>
			GuerrillaHud.BitmapAt( ref painter, picture, (AlertAt + anchor) * unit, unit, size, new Vector2( scale ), turn, -size / 2, colour );

		// Back to front by their depths: the splat (10), the light's black (5), the light and its frame (1), the shine (0)
		GuerrillaHud.BitmapAt( ref painter, "ui_hud_diversion_icon_bg", (AlertAt + new Vector2( -554.12f, 83.7004f )) * unit, unit, new Vector2( 87, 85 ), new Vector2( 1.1333f, 1 ), 0, new Vector2( -43.5f, -42.5f ), Color.White );
		Bitmap( ref painter, "ui_hud_alert_light", new Vector2( -550.875f, 73.2656f ), new Vector2( 26 ), 1.4f, -3.1416f, Color.Black );
		Bitmap( ref painter, "ui_hud_alert_light", new Vector2( -548.499f, 73.0687f ), new Vector2( 26 ), 0.9f, -3.1416f, tint );
		GuerrillaHud.BitmapAt( ref painter, "ui_hud_alert_level_frame", (AlertAt + new Vector2( -553.586f, 76.2337f )) * unit, unit, new Vector2( 47, 46 ), Vector2.One, -3.159f, new Vector2( -23.5f, -23 ), Color.White );
		if ( duration <= 0 ) return;
		// The tweens cycle: alpha 0 to the end's, scale 0.8 to the end's, over the duration
		float t = (Time.Now - _alertSince) % duration / duration;
		Bitmap( ref painter, "ui_hud_alert_shine", new Vector2( -548.388f, 70.5944f ), new Vector2( 79 ), MathX.Lerp( 0.8f, scaleEnd, t ), 0, tint.WithAlpha( MathX.Lerp( 0, alphaEnd, t ) ) );
	}

	/// <summary>Moves the sweep's line down (render_scan_line: by the real frame time, not while paused; past the frame's bottom by its height it starts again at the top).</summary>
	void MoveSweep()
	{
		_sweep += SweepUnits * Time.Delta;
		if ( _sweep > 2 * Frame || _sweep < 0 ) _sweep = 0;
	}

	/// <summary>How far behind the sweep's line a point at a height of the frame is, as a share of a sweep (0 just passed, to 1): render_humans' and render_vehicles' fade.</summary>
	float Behind( float y )
	{
		float d = y - _sweep;
		if ( d > 0 ) d -= 2 * Frame;
		return MathF.Min( 1, -d / (2 * Frame) );
	}

	/// <summary>
	/// The people the minimap shows (cartographer::collect_humans RM 0x86D140), within the reach across, by how the player's team regards theirs
	/// (human_teams_get_disposition): the hostile once in combat (human::render_on_minimap RM 0xA074B0: an NPC is in combat while it believes in an
	/// enemy), allies while the alert isn't green. Not the dead, nor anyone in a vehicle. Ours: no one has the Personnel Detector (upgrade 0x11) that
	/// shows every enemy, nor the always-show flags, and no one is of the player's squad.
	/// </summary>
	void GatherBlips( Vector3 here, float radius, Func<Vector3, Vector2> inFrame )
	{
		_blips.Clear();
		float reach = radius * M;
		foreach ( var person in Scene.GetAllComponents<Person>() )
		{
			var thing = person.Thing;
			if ( thing is null || thing.Dead ) continue;
			var place = person.WorldPosition;
			if ( (place - here).WithZ( 0 ).LengthSquared > reach * reach ) continue;
			string team = person.Team;
			Color tint;
			switch ( Combat.Between( "guerrilla", team ) )
			{
				case Disposition.Hostile:
					if ( !InCombat( person ) ) continue;
					tint = team == "marauder" ? MarauderColour : HostileColour;
					break;
				case Disposition.Allied:
					if ( Combat.Alert <= 0 ) continue;
					tint = AllyColour;
					break;
				default:
					continue;
			}
			_blips.Add( (inFrame( place ), tint) );
		}
	}

	/// <summary>npc::is_in_combat: it believes in an enemy (its enemy beliefs aren't empty).</summary>
	static bool InCombat( Person person )
	{
		foreach ( var belief in person.Beliefs.Values )
			if ( belief.Exists ) return true;
		return false;
	}

	/// <summary>
	/// The people's blips, behind the sweep (render_humans RM 0x86D710): first every ring, growing from half the dot's size and fading as the line
	/// goes on, then every dot, fading to nothing as the line comes round again. Colours are a person's, the ring's 128 lighter.
	/// </summary>
	void DrawBlips( ref Painter painter, Vector2 middle, float unit, float zoom )
	{
		var ring = HudPictures.Get( "pictures/ui_map_icon_ring" );
		var dot = HudPictures.Get( "pictures/ui_map_icon_blip_human" );
		foreach ( var (at, tint) in _blips )
		{
			float k = Behind( at.y + Frame / 2 ) * RingGrowth;
			float alpha = MathF.Min( 1, RingOpacity * MathF.Max( 0, 2 - k ) );
			if ( alpha <= 0 ) continue;
			var lighter = new Color( MathF.Min( 1, tint.r + RingLighter ), MathF.Min( 1, tint.g + RingLighter ), MathF.Min( 1, tint.b + RingLighter ), alpha );
			GuerrillaHud.Picture( ref painter, ring, middle + at * unit, RingUnits * (RingStart + k) * zoom * unit, 0, lighter );
		}
		foreach ( var (at, tint) in _blips )
			GuerrillaHud.Picture( ref painter, dot, middle + at * unit, DotUnits * zoom * unit, 0, tint.WithAlpha( 1 - Behind( at.y + Frame / 2 ) ) );
	}

	/// <summary>The sweep's line (ui_minimap_scan_line, its own texture): the frame's width, its height, its bottom at the line.</summary>
	void DrawSweep( ref Painter painter, Rect frame, float unit )
	{
		GuerrillaHud.Texture( ref painter, HudPictures.Get( "textures/ui_minimap_scan_line" ), new Rect( frame.Left, frame.Top + (_sweep - Frame) * unit, frame.Width, Frame * unit ), Color.White );
	}

	/// <summary>
	/// The EDF's important buildings' icons (render_bldg_icons RM 0x86F4D0): ui_map_icon_phigh or ui_map_icon_pmedium, white, pinned to the rim beyond
	/// it as no mission or activity runs. Which (get_structure_importance_icon RM 0x862D30): <see cref="Districts.Important"/>, once a second.
	/// </summary>
	void DrawBuildings( ref Painter painter, Vector3 here, Vector2 middle, float unit, float iconUnits, Func<Vector3, Vector2> inFrame )
	{
		if ( Time.Now - _buildingsAt >= 1 || Time.Now < _buildingsAt )
		{
			_buildingsAt = Time.Now;
			Districts.Important( Scene, here, BuildingBoxMetres, _buildings );
		}
		foreach ( var (place, importance) in _buildings )
			if ( OnMinimap( inFrame( place ), true ) is { } at )
				GuerrillaHud.Picture( ref painter, HudPictures.Get( importance >= 3 ? "pictures/ui_map_icon_phigh" : "pictures/ui_map_icon_pmedium" ), middle + at * unit, iconUnits * unit, 0, Color.White );
	}

	/// <summary>
	/// The minimap's own sticky icons (render_sticky_icons RM 0x878180), white: the nearest safehouse at any distance (determine_nearest_safehouse RM
	/// 0x86CE50), the missions' starts within 250 m, the ammo crates within 100 m that stand up and haven't been opened (ammo_box_is_usable_by_player
	/// RM 0xA10280 without a player). Ours: every enabled safehouse counts as visible, and every enabled mission start not started by itself, as there
	/// is no campaign yet; no mission runs to hide them.
	/// </summary>
	void StickyIcons( Vector3 here, List<MapIcon> into )
	{
		into.Clear();
		if ( Markers() is { } markers )
		{
			Vector3? nearest = null;
			foreach ( var house in markers.Houses )
				if ( nearest is null || house.DistanceSquared( here ) < nearest.Value.DistanceSquared( here ) ) nearest = house;
			if ( nearest is { } safehouse ) into.Add( new MapIcon( safehouse, "ui_map_icon_safe_house", Color.White, Sticky: true, OnWorldMap: false ) );
			foreach ( var start in markers.Missions )
				if ( (start - here).WithZ( 0 ).Length < MissionStartMetres * M ) into.Add( new MapIcon( start, "ui_map_icon_mission_start", Color.White, Sticky: true, OnWorldMap: false ) );
		}
		if ( Scene.GetSystem<AmmoCrates>() is { } crates )
			foreach ( var crate in crates.All )
				if ( !crate.Used && crate.Made.IsValid() && crate.Place.Rotation.Up.z > 0.607f && (crate.Place.Position - here).WithZ( 0 ).Length < AmmoBoxMetres * M )
					into.Add( new MapIcon( crate.Place.Position, "ui_map_icon_ammo_box", Color.White, Sticky: true, OnWorldMap: false ) );
	}

	readonly List<MapIcon> _sticky = new();

	/// <summary>
	/// The player's arrow under the camera's cone, last (render_player RM 0x8723A0): the cone, ui_hud_camera_cone, gold, from the player straight up
	/// the minimap, as it turns with the camera; the arrow, ui_map_icon_player, green, turned as he faces (his vehicle while he drives). The Steam
	/// Edition's minimap_icon_info.xtbl has no MAP_ELEMENT_CAMERA_CONE, nor its bitmap sheets the picture, so it draws no cone; Re-Mars-tered's has.
	/// </summary>
	void DrawPlayer( ref Painter painter, GuerrillaPlayer player, Vector2 middle, float unit, float heading )
	{
		if ( HudPictures.Get( "pictures/ui_hud_camera_cone" ) is { } cone )
			painter.Texture( cone, new Rect( middle.x - ConeHalf * unit, middle.y - 2 * ConeHalf * unit, 2 * ConeHalf * unit, 2 * ConeHalf * unit ), ConeColour );
		var facing = player.GetComponent<VehicleDriver>() is { Drives: true, Vehicle: { } vehicle } && vehicle.IsValid() ? vehicle.WorldRotation.Forward : player.WorldRotation.Forward;
		GuerrillaHud.Picture( ref painter, HudPictures.Get( "pictures/ui_map_icon_player" ), middle, 2 * ArrowHalf * unit, HeadingOf( facing ) - heading, ArrowColour );
	}

	/// <summary>The zones' safehouses (object_safehouse, enabled) and missions' starts (object_mission_start_node, enabled and not autostart), read once.</summary>
	sealed record CampaignMarkers( List<Vector3> Houses, List<Vector3> Missions );

	static Task<CampaignMarkers> s_markers;
	static string s_markersEdition;

	static CampaignMarkers Markers()
	{
		if ( s_markers is null || s_markersEdition != Edition.Ident )
		{
			s_markersEdition = Edition.Ident;
			s_markers = ReadMarkers();
		}
		return s_markers.IsCompletedSuccessfully ? s_markers.Result : null;
	}

	/// <summary>Every zone's, the persistent p_ zones' too, which hold most missions' starts; each once, the p_ zones repeating some of the others'.</summary>
	static async Task<CampaignMarkers> ReadMarkers()
	{
		var markers = new CampaignMarkers( new(), new() );
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount is null ) return markers;
		var zones = mount.Resources.Select( x => x.Path ).Where( x => x.Contains( "/zones/" ) && x.EndsWith( ".objects" ) )
			.Select( x => x[(x.LastIndexOf( '/' ) + 1)..^".objects".Length] ).Distinct().ToList();
		var seen = new HashSet<(string, int, int, int)>();
		foreach ( var zone in zones )
			foreach ( var thing in await ZoneSpawns.ReadOnce( zone ) )
			{
				bool house = thing.Kind == "object_safehouse" && thing.Number( "enabled", 1 ) != 0;
				bool mission = thing.Kind == "object_mission_start_node" && thing.Number( "enabled", 1 ) != 0 && thing.Number( "autostart" ) == 0;
				if ( !house && !mission ) continue;
				var at = thing.Place.Position;
				if ( !seen.Add( (thing.Kind, (int)MathF.Round( at.x / M ), (int)MathF.Round( at.y / M ), (int)MathF.Round( at.z / M )) ) ) continue;
				(house ? markers.Houses : markers.Missions).Add( at );
			}
		return markers;
	}
}
