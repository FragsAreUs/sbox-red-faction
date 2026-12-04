using GeoMod.Guerrilla;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's time of day on its world: each district's curves (terr01_&lt;district&gt;.dtodx), blended by where the camera is as
/// Guerrilla blends them, give the sun's and the ambient light's colour, the haze (rfg_*.shader's RfgFogged), the sky's colours
/// (rfg_sky.shader) and the picture's colour correction; terr01.gtodx gives where the sun is. The clock runs as Guerrilla's: a
/// day in half an hour.
/// </summary>
public sealed class WorldLook : Component
{
	/// <summary>The hour, 0 to 24.</summary>
	[ConVar( "rfg_hour" )] public static float Hour { get; set; } = 12;

	/// <summary>How many times faster than real time the clock runs: Guerrilla's 48, 0 stops it.</summary>
	[ConVar( "rfg_clock_speed" )] public static float ClockSpeed { get; set; } = 48;

	/// <summary>
	/// The sky's and the haze's colours are Guerrilla's as it keeps them for its sky, eight times darker than what its tone mapping
	/// makes of its world's: by how much they are brighter here.
	/// </summary>
	[ConVar( "rfg_sky_brightness" )] public static float SkyBrightness { get; set; } = 8;

	/// <summary>How thick the haze is: 1 as Guerrilla's, 0 none.</summary>
	[ConVar( "rfg_haze" )] public static float Haze { get; set; } = 1;

	/// <summary>Re-Mars-tered's balance of its lights (rl_renderer::set_light, set_ambient_color).</summary>
	const float SunShare = 0.8f, AmbientShare = 0.65f;

	/// <summary>Guerrilla's far clip at its nearest level of detail, in metres: how far its sky's haze stretches the dome.</summary>
	const float FarClip = 1000;

	const float M = 39.37f;

	string _loaded;
	bool _loading;
	Territory _territory;
	WorldTimeOfDay _world;
	readonly Dictionary<int, TimeOfDaySet> _sets = new();
	Material _sky;
	SkyBox2D _skyBox;
	Material _skyBefore;
	bool _indirectBefore;

	protected override void OnUpdate()
	{
		Hour = ((Hour + Time.Delta * ClockSpeed / 3600) % 24 + 24) % 24;
		if ( _loaded != Edition.Ident && !_loading ) _ = Load( Edition.Ident );
		if ( _territory is null || _sets.Count == 0 ) return;
		Apply();
	}

	async Task Load( string edition )
	{
		_loading = true;
		try
		{
			var mount = await Sandbox.Mounting.Directory.Mount( edition );
			async Task<string> Text( string path ) => mount?.GetByPath( $"mount://{edition}/{path}" ) is { } loader ? await loader.GetOrCreate() as string : null;

			var territory = new Territory( await Text( "tables/territories.xtbl" ), "terr01" );
			var world = new WorldTimeOfDay( await Text( "data/terr01.gtodx" ) );
			var sets = new Dictionary<int, TimeOfDaySet>();
			for ( int district = -1; district < territory.Districts.Count; district++ )
				if ( await Text( "data/" + territory.SetFile( district ) ) is { } text ) sets[district] = new TimeOfDaySet( text );
			if ( !this.IsValid() ) return;

			_territory = territory;
			_world = world;
			_sets.Clear();
			foreach ( var (district, set) in sets ) _sets[district] = set;
			Log.Info( $"Time of day ({edition}): {territory.Districts.Count} districts over {territory.Zones} zones, {sets.Count} sets, {world.Orbitals.Count} suns and moons, haze follows the camera: {world.FogCameraFollow}" );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Time of day: {e.Message}" );
		}
		finally
		{
			_loaded = edition;
			_loading = false;
		}
	}

	/// <summary>Guerrilla's directions (x east, y up, z north) in s&amp;box's (x forward, y left, z up), as the world is laid out.</summary>
	static Vector3 FromGame( System.Numerics.Vector3 v ) => new( v.Z, -v.X, v.Y );

	static Vector3 Of( System.Numerics.Vector3 v ) => new( v.X, v.Y, v.Z );

	void Apply()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		var at = camera.WorldPosition;
		float hour = Hour;

		// Which districts' sets, and how much of each: zones' middles are whole columns and rows (see WorldStreamer's map)
		float column = 7.5f - at.y / WorldStreamer.ZoneSize, row = 7.5f - at.x / WorldStreamer.ZoneSize;
		var blend = new List<(TimeOfDaySet Set, float Weight)>();
		foreach ( var (district, weight) in _territory.Blend( column, row ) )
			if ( (_sets.GetValueOrDefault( district ) ?? _sets.GetValueOrDefault( -1 )) is { } set ) blend.Add( (set, weight) );
		float total = blend.Sum( x => x.Weight );
		if ( total <= 0 ) return;

		Vector3 Color( string name, Vector3 empty ) => blend.Aggregate( Vector3.Zero, ( sum, x ) => sum + (x.Set.Color( name, hour ) is { } c ? Of( c ) : empty) * x.Weight ) / total;
		float Number( string name, float empty ) => blend.Sum( x => x.Set.Number( name, hour, empty ) * x.Weight ) / total;

		// The colour correction: the picture × the tint, divided by its brightest channel
		var hue = blend.Aggregate( Vector3.Zero, ( sum, x ) => sum + (x.Set.Hue( "color_correct_tint", hour ) is { } c ? Of( c ) : Vector3.One) * x.Weight ) / total;
		var tint = hue / MathF.Max( MathF.Max( hue.x, hue.y ), MathF.Max( hue.z, 0.0001f ) );

		// The sun by day, Phobos by night; never from below
		var sun = _world.Orbitals.FirstOrDefault( x => x.Name.Equals( "Sun", StringComparison.OrdinalIgnoreCase ) );
		var moon = _world.Orbitals.FirstOrDefault( x => x.Name.Equals( "Phobos", StringComparison.OrdinalIgnoreCase ) );
		var sunWay = sun is null ? new Vector3( 0, 0, 1 ) : FromGame( sun.Direction( hour ) );
		var lightWay = sunWay.z > 0 || moon is null ? sunWay : FromGame( moon.Direction( hour ) );
		lightWay = lightWay.WithZ( MathF.Max( lightWay.z, 0.1f ) ).Normal;
		var light = Color( "tod_light_color", Vector3.Zero ) * SunShare * tint;
		var ambient = Color( "ambient_color", Vector3.Zero ) * AmbientShare * tint;
		foreach ( var directional in Scene.GetAllComponents<DirectionalLight>() )
		{
			directional.WorldRotation = Rotation.LookAt( -lightWay );
			directional.LightColor = new Color( light.x, light.y, light.z );
			directional.SkyColor = new Color( ambient.x, ambient.y, ambient.z );
		}

		// The haze (game_render_setup_frame): its ground follows the camera, held between camera height + min and + max
		float k = Number( "fog_atmosphere_scale", 0.001f ) + 0.00001f, density = Number( "fog_density_new", 0.007f );
		float eye = at.z / M, ground = Number( "fog_ground", 0 );
		if ( _world.FogCameraFollow ) ground = eye + Math.Clamp( ground, Number( "fog_camera_min", -1000 ), Number( "fog_camera_max", 3 ) );
		float atEye = Math.Clamp( MathF.Exp( -k * (eye - ground) ) * density * 1.4427f, 0, 1000 );
		var fogDist = new Vector4( k, atEye * Haze, density, Number( "fog_density_offset", 0 ) );
		var fogColor = Color( "fog_color", Vector3.Zero ) * tint * SkyBrightness;
		var skyFog = new Vector4( FarClip, Number( "fog_skybox_scale", 100 ), Number( "fog_skybox_offset", 100 ) - (_world.FogCameraFollow ? eye : 0), 0 );

		var attributes = Scene.RenderAttributes;
		attributes.Set( "RfgFogDist", fogDist );
		attributes.Set( "RfgFogColor", fogColor );

		// The sky: west0 to 3 and the zenith, east0 to 3 and the zenith
		_sky ??= Material.Create( "rfg sky", "shaders/rfg_sky.shader" );
		string[] bands = { "west0", "west1", "west2", "west3", "zenith", "east0", "east1", "east2", "east3", "zenith" };
		for ( int n = 0; n < bands.Length; n++ ) Both( $"RfgSky{n}", Color( bands[n], Vector3.Zero ) * tint * SkyBrightness );
		Both( "RfgSkyFog", skyFog );
		_sky.Set( "RfgFogDist", fogDist );
		_sky.Set( "RfgFogColor", fogColor );

		// The sun's disc: half its square's width is its scale ÷ 100, its colour its tint × how much shows
		float size = sun?.Scale.At( hour ) is [var s, ..] ? s / 100 : 0;
		var sunTint = sun?.Tint.At( hour ) is [var r, var g, var b, var w, ..] ? new Vector3( r, g, b ) * w : Vector3.One;
		float opacity = sun?.Opacity.At( hour ) is [var o, ..] ? o : 1;
		Both( "RfgSun", new Vector4( sunWay, size ) );
		Both( "RfgSunColor", sunTint * opacity * tint * SkyBrightness );

		_skyBox ??= Scene.GetAllComponents<SkyBox2D>().FirstOrDefault();
		if ( _skyBox.IsValid() && _skyBox.SkyMaterial != _sky )
		{
			_skyBefore = _skyBox.SkyMaterial;
			_indirectBefore = _skyBox.SkyIndirectLighting;
			_skyBox.SkyMaterial = _sky;
			_skyBox.SkyIndirectLighting = false;
		}

		void Both( string name, object value )
		{
			switch ( value )
			{
				case Vector3 v3:
					attributes.Set( name, v3 );
					_sky.Set( name, v3 );
					break;
				case Vector4 v4:
					attributes.Set( name, v4 );
					_sky.Set( name, v4 );
					break;
			}
		}
	}

	protected override void OnDestroy()
	{
		var attributes = Scene.RenderAttributes;
		attributes.Set( "RfgFogDist", Vector4.Zero );
		if ( _skyBox.IsValid() && _skyBefore is not null )
		{
			_skyBox.SkyMaterial = _skyBefore;
			_skyBox.SkyIndirectLighting = _indirectBefore;
		}
	}
}
