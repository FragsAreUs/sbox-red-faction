using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's maps (its "cartographer"): the minimap at the bottom left and the world map Tab opens, both from Guerrilla's own map pictures:
/// terr01_map, the whole world (12 x 12 zones of 511 m, 85 1/3 pixels a zone, north up), and each zone's own terr01_&lt;column&gt;_&lt;row&gt;_map
/// (a metre a pixel). Columns run east and rows south, 2 to 13 (RFA-Mod's port, docs/game-notes.md, "Guerrilla's minimap and world map").
/// The world map holds the player's keys and mouse while it is open, and pauses the game as Guerrilla did (<see cref="Paused"/>).
/// </summary>
public sealed partial class GuerrillaMap : GameObjectSystem<GuerrillaMap>
{
	const float M = GuerrillaPlayer.M;
	const float ZoneMetres = 511, ZonePixels = 1024f / 12, PicturePixels = 1024;

	/// <summary>Something on the maps: where, which of Guerrilla's map pictures (ui_map_icon_...), its colour and the way it points.</summary>
	/// <param name="Heading">Its turn clockwise from north, in radians; null stands upright.</param>
	/// <param name="Metres">How wide it is in the world, for one drawn to scale (a vehicle); 0 for an icon of Guerrilla's size.</param>
	/// <param name="Sticky">Whether it stays on the minimap's rim when further away, as Guerrilla's safehouses and missions do.</param>
	public readonly record struct MapIcon( Vector3 Place, string Picture, Color Tint, float? Heading = null, float Metres = 0, bool Sticky = false, bool OnMinimap = true, bool OnWorldMap = true );

	/// <summary>
	/// What else the maps show: each gives its icons once a frame. The vehicles are here already; activities, safehouses, districts and
	/// the campaign's objects add theirs when they come.
	/// </summary>
	public static List<Func<Scene, IEnumerable<MapIcon>>> Icons { get; } = new() { Vehicles };

	/// <summary>Whether the world map is open.</summary>
	public bool Open { get; private set; }

	/// <summary>Guerrilla's nav beacon, placed on the world map; null for none.</summary>
	public Vector3? Beacon { get; private set; }

	/// <summary>Guerrilla's nav beacon: yellow (RFA-Mod's port of render_player_marker).</summary>
	static readonly Color BeaconColour = new Color32( 250, 230, 0 );

	public GuerrillaMap( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, -100, Keys, "Guerrilla's maps' keys" );
	}

	public override void Dispose()
	{
		if ( Open ) Close( false );
		base.Dispose();
	}

	/// <summary>The player walking or driving, or null while the camera flies.</summary>
	GuerrillaPlayer Player() => GuerrillaHud.Player( Scene );

	/// <summary>Where the player is: his vehicle while he drives.</summary>
	static Vector3 PlaceOf( GuerrillaPlayer player ) => player.GetComponent<VehicleDriver>() is { Drives: true, Vehicle: { } vehicle } && vehicle.IsValid() ? vehicle.WorldPosition : player.WorldPosition;

	/// <summary>A place in Guerrilla's metres: east and north.</summary>
	static Vector2 Metres( Vector3 place ) => new( -place.y / M, place.x / M );

	/// <summary>A place on Guerrilla's world picture, in its pixels: x east, y south.</summary>
	static Vector2 PictureAt( Vector3 place )
	{
		var at = Metres( place );
		return new( (at.x / ZoneMetres + 6) * ZonePixels, (6 - at.y / ZoneMetres) * ZonePixels );
	}

	/// <summary>The place at a pixel of the world picture, at a height.</summary>
	static Vector3 PlaceAt( Vector2 pixel, float height )
	{
		float east = (pixel.x / ZonePixels - 6) * ZoneMetres, north = (6 - pixel.y / ZonePixels) * ZoneMetres;
		return new( north * M, -east * M, height );
	}

	/// <summary>Which way a direction points, clockwise from north in radians.</summary>
	static float HeadingOf( Vector3 forward ) => MathF.Atan2( -forward.y, forward.x );

	/// <summary>The name of a zone's own map picture.</summary>
	static string ZonePicture( int column, int row ) => s_zonePictures[column * 16 + row] ??= $"textures/terr01_{column:00}_{row:00}_map";
	static readonly string[] s_zonePictures = new string[16 * 16];

	/// <summary>An icon's picture's path, made once.</summary>
	static string PicturePath( string picture )
	{
		if ( !s_picturePaths.TryGetValue( picture, out var path ) ) s_picturePaths[picture] = path = "pictures/" + picture;
		return path;
	}
	static readonly Dictionary<string, string> s_picturePaths = new();

	static bool IsGuerrilla => Edition.Ident is "rfg" or "rfgr";

	void Keys()
	{
		if ( Scene.IsEditor || !IsGuerrilla ) return;
		var player = Player();
		if ( Open && !player.IsValid() )
		{
			Close( false );
			return;
		}
		if ( !player.IsValid() ) return;
		if ( Input.Pressed( "score" ) || Open && Input.EscapePressed )
		{
			if ( Open ) Close( true );
			else OpenMap( player );
			Input.EscapePressed = false;
			Hold();
			return;
		}
		if ( Open )
		{
			FullMapKeys( player );
			Hold();
		}
		else MinimapKeys();
	}

	/// <summary>Keeps the keys and the mouse from the player for the rest of the frame (the weapon cabinet's too).</summary>
	public static void Hold()
	{
		Input.ClearActions();
		Input.AnalogMove = default;
		Input.AnalogLook = default;
		Input.MouseWheel = default;
		Input.MouseDelta = default;
	}

	/// <summary>What the maps show this frame (<see cref="GuerrillaHud"/> draws them): one list, filled again each frame.</summary>
	List<MapIcon> GatherIcons()
	{
		_icons.Clear();
		foreach ( var source in Icons )
			foreach ( var icon in source( Scene ) ) _icons.Add( icon );
		return _icons;
	}
	readonly List<MapIcon> _icons = new();

	/// <summary>The vehicles: Guerrilla's vehicle marker, grey (nobody's), drawn 9.75 m wide and turned as the vehicle is (RFA-Mod's port of render_vehicles).</summary>
	static IEnumerable<MapIcon> Vehicles( Scene scene )
	{
		foreach ( var vehicle in scene.GetAllComponents<GuerrillaVehicle>() )
		{
			// The player's own is under his arrow; wrecks aren't shown (collect_vehicles RM 0x86D590: vehicle_flags.m_corpse)
			if ( vehicle.Driver is { Drives: true } || vehicle.GetComponent<VehicleHealth>() is { Wrecked: true } ) continue;
			yield return new MapIcon( vehicle.WorldPosition, "ui_map_icon_vehicle", new Color32( 200, 200, 200 ), HeadingOf( vehicle.WorldRotation.Forward ), 9.75f );
		}
	}

	/// <summary>The beacon's size, give or take its bob (RFA-Mod's reading of render_player_marker; its rate isn't read: once a second).</summary>
	static float Bob => 1 + 0.15f * MathF.Sin( RealTime.Now * MathF.Tau );

	/// <summary>One of Guerrilla's interface sounds, plain (not placed).</summary>
	static void Sound( string name ) => _ = GuerrillaSounds.Play( name, null );

	/// <summary>A sound that starts, goes on while something lasts and ends: Guerrilla's map's zoom and scroll.</summary>
	sealed class LastingSound
	{
		readonly string _start, _loop, _release;
		GuerrillaSound _playing;
		bool _on;

		public LastingSound( string start, string loop, string release )
		{
			_start = start;
			_loop = loop;
			_release = release;
		}

		public void Set( bool on )
		{
			if ( on == _on ) return;
			_on = on;
			if ( on )
			{
				if ( _start is not null ) Sound( _start );
				_ = Start();
				return;
			}
			_playing?.Stop( 0.05f );
			_playing = null;
			if ( _release is not null ) Sound( _release );
		}

		async Task Start()
		{
			var playing = await GuerrillaSounds.Play( _loop, null );
			if ( _on && _playing is null ) _playing = playing;
			else playing?.Stop( 0 );
		}
	}
}
