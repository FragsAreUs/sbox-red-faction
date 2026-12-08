using GeoMod.Guerrilla;

namespace RedFaction;

/// <summary>
/// Guerrilla's time of day on its world: each district's curves (terr01_&lt;district&gt;.dtodx), blended by where the camera is as
/// Guerrilla blends them, give the sun's and the ambient light's colour, the haze (rfg_*.shader's RfgFogged), the sky's colours
/// (rfg_sky.shader), its clouds and far mountains (<see cref="WorldSky"/>) and the picture's colour correction; terr01.gtodx gives where the sun is. The clock runs as Guerrilla's: a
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

	/// <summary>Which way the sun is from the eye, and the effect its orbital plays there (its effect_name; "" for none or before the world is read).</summary>
	public Vector3 SunWay { get; private set; } = Vector3.Up;
	public string SunEffect { get; private set; } = "";

	/// <summary>Re-Mars-tered's balance of its lights (rl_renderer::set_light, set_ambient_color).</summary>
	const float SunShare = 0.8f, AmbientShare = 0.65f;

	/// <summary>Guerrilla's far clip at its nearest level of detail, in metres: how far its sky's haze stretches the dome.</summary>
	const float FarClip = 1000;

	const float M = 39.37f;

	/// <summary>
	/// Every how many frames the sun's light is turned and its colour changed: 1, every frame, as Guerrilla. s&amp;box's renderer makes its
	/// GPU-driven records again each time the sun's light changes, shadows or not, and once a value changes within 8 frames of the last
	/// (GpuDrivenTables.ChurnGap) it makes them every frame until 120 frames pass unchanged (CalmFrames): with a town loaded about
	/// 370 KiB of garbage a frame, and a GC pause every third of a second. Ours, as an option: changed more seldom the garbage goes
	/// (every ~25 frames 30-60 KiB a frame, every ~190 4-27), but the shadows move in steps one sees; every 9 or 5 frames cost as much.
	/// </summary>
	[ConVar( "rfg_sun_every", ConVarFlags.Saved, Min = 1, Max = 600 )] public static int SunEvery { get; set; } = 1;

	/// <summary>
	/// Ours: the haze the world's shaders read (RfgFogDist, RfgFogColor) is given them again only once a part of it is off by more than
	/// this of itself: a change of it makes those records again as well (the sky's own values don't). It changes with the clock, and as
	/// the camera climbs.
	/// </summary>
	const float Step = 0.01f;

	/// <summary>Which way the light last came from and its colour then, frames since, and the haze last given the world.</summary>
	Vector3 _lightWay, _lightColor, _fogColor, _ambient;
	int _lightSet;
	Vector4 _fogDist;

	string _loaded;
	bool _loading;
	Territory _territory;
	WorldTimeOfDay _world;
	readonly Dictionary<int, TimeOfDaySet> _sets = new();
	Material _sky;
	SkyBox2D _skyBox;
	Material _skyBefore;
	bool _indirectBefore;
	WorldSky _clouds;
	Func<string, Vector3, Vector3> _colorOf;
	Func<string, float, float> _numberOf;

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
		_blend.Clear();
		foreach ( var (district, weight) in _territory.Blend( column, row ) )
			if ( (_sets.GetValueOrDefault( district ) ?? _sets.GetValueOrDefault( -1 )) is { } set ) _blend.Add( (set, weight) );
		float total = 0;
		foreach ( var (_, weight) in _blend ) total += weight;
		if ( total <= 0 ) return;
		(_hour, _total) = (hour, total);

		// The colour correction: the picture × the tint, divided by its brightest channel
		var hue = Vector3.Zero;
		foreach ( var (set, weight) in _blend ) hue += (set.Hue( "color_correct_tint", hour ) is { } c ? Of( c ) : Vector3.One) * weight;
		hue /= total;
		var tint = hue / MathF.Max( MathF.Max( hue.x, hue.y ), MathF.Max( hue.z, 0.0001f ) );

		// The sun by day, Phobos by night; never from below
		var sun = Orbital( "Sun" );
		var moon = Orbital( "Phobos" );
		var sunWay = sun is null ? new Vector3( 0, 0, 1 ) : FromGame( sun.Direction( hour ) );
		SunWay = sunWay;
		SunEffect = sun?.Effect ?? "";
		var lightWay = sunWay.z > 0 || moon is null ? sunWay : FromGame( moon.Direction( hour ) );
		lightWay = lightWay.WithZ( MathF.Max( lightWay.z, 0.1f ) ).Normal;
		var light = Color( "tod_light_color", Vector3.Zero ) * SunShare * tint;
		var ambient = Color( "ambient_color", Vector3.Zero ) * AmbientShare * tint;
		// At once where it moved far (the hour set), else every so many frames
		if ( _lightWay == Vector3.Zero || ++_lightSet >= SunEvery || Vector3.GetAngle( _lightWay, lightWay ) > 1 )
		{
			(_lightWay, _lightColor) = (lightWay, light);
			_lightSet = 0;
		}
		foreach ( var directional in Scene.GetAllComponents<DirectionalLight>() )
		{
			directional.WorldRotation = Rotation.LookAt( -_lightWay );
			directional.LightColor = new Color( _lightColor.x, _lightColor.y, _lightColor.z );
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
		if ( Moved( _fogDist, fogDist ) || Moved( new Vector4( _fogColor, 0 ), new Vector4( fogColor, 0 ) ) ) (_fogDist, _fogColor) = (fogDist, fogColor);
		attributes.Set( "RfgFogDist", _fogDist );
		attributes.Set( "RfgFogColor", _fogColor );
		// The ambient light, for what Guerrilla lights by it alone (rfg_surface's glass); given anew only once it moved, as the haze
		if ( Moved( new Vector4( _ambient, 0 ), new Vector4( ambient, 0 ) ) ) _ambient = ambient;
		attributes.Set( "RfgAmbient", _ambient );

		// The sky: west0 to 3 and the zenith, east0 to 3 and the zenith
		_sky ??= Material.Create( "rfg sky", "shaders/rfg_sky.shader" );
		for ( int n = 0; n < Bands.Length; n++ ) Both( attributes, SkyNames[n], Color( Bands[n], Vector3.Zero ) * tint * SkyBrightness );
		Both( attributes, "RfgSkyFog", skyFog );
		_sky.Set( "RfgFogDist", fogDist );
		_sky.Set( "RfgFogColor", fogColor );

		// The sun's disc: half its square's width is its scale ÷ 100, its colour its tint × how much shows
		float size = sun is not null && sun.Scale.Parts( hour ) > 0 ? sun.Scale.Part( hour, 0 ) / 100 : 0;
		var sunTint = sun is not null && sun.Tint.Parts( hour ) >= 4 ? new Vector3( sun.Tint.Part( hour, 0 ), sun.Tint.Part( hour, 1 ), sun.Tint.Part( hour, 2 ) ) * sun.Tint.Part( hour, 3 ) : Vector3.One;
		float opacity = sun is not null && sun.Opacity.Parts( hour ) > 0 ? sun.Opacity.Part( hour, 0 ) : 1;
		Both( attributes, "RfgSun", new Vector4( sunWay, size ) );
		Both( attributes, "RfgSunColor", sunTint * opacity * tint * SkyBrightness );

		// The clouds and far mountains over it
		_clouds ??= new WorldSky();
		_colorOf ??= Color;
		_numberOf ??= Number;
		_clouds.Update( camera, Edition.Ident, new WorldSky.Look( hour, _colorOf, _numberOf, tint, SkyBrightness, fogDist, fogColor, FarClip, eye, _world.FogCameraFollow ) );

		_skyBox ??= Scene.GetAllComponents<SkyBox2D>().FirstOrDefault();
		if ( _skyBox.IsValid() && _skyBox.SkyMaterial != _sky )
		{
			_skyBefore = _skyBox.SkyMaterial;
			_indirectBefore = _skyBox.SkyIndirectLighting;
			_skyBox.SkyMaterial = _sky;
			_skyBox.SkyIndirectLighting = false;
		}
	}

	/// <summary>The sky's bands from the horizon up: west0 to 3 and the zenith, east0 to 3 and the zenith; and their names in the shader.</summary>
	static readonly string[] Bands = { "west0", "west1", "west2", "west3", "zenith", "east0", "east1", "east2", "east3", "zenith" };
	static readonly string[] SkyNames = Enumerable.Range( 0, 10 ).Select( n => $"RfgSky{n}" ).ToArray();

	/// <summary>The districts' sets blended where the camera is this frame, at this hour, their weights adding up to this.</summary>
	readonly List<(TimeOfDaySet Set, float Weight)> _blend = new();
	float _hour, _total;

	/// <summary>Whether a part of what is wanted is off by more than <see cref="Step"/> of itself from what was given (of a hundredth of the largest, for one near 0).</summary>
	static bool Moved( Vector4 given, Vector4 wanted )
	{
		float floor = MathF.Max( MathF.Max( MathF.Abs( wanted.x ), MathF.Abs( wanted.y ) ), MathF.Max( MathF.Abs( wanted.z ), MathF.Abs( wanted.w ) ) ) * 0.01f;
		bool Off( float a, float b ) => MathF.Abs( b - a ) > Step * MathF.Max( MathF.Abs( b ), floor ) || a != b && floor == 0;
		return Off( given.x, wanted.x ) || Off( given.y, wanted.y ) || Off( given.z, wanted.z ) || Off( given.w, wanted.w );
	}

	Vector3 Color( string name, Vector3 empty )
	{
		var sum = Vector3.Zero;
		foreach ( var (set, weight) in _blend ) sum += (set.Color( name, _hour ) is { } c ? Of( c ) : empty) * weight;
		return sum / _total;
	}

	float Number( string name, float empty )
	{
		float sum = 0;
		foreach ( var (set, weight) in _blend ) sum += set.Number( name, _hour, empty ) * weight;
		return sum / _total;
	}

	Orbital Orbital( string name )
	{
		foreach ( var orbital in _world.Orbitals )
			if ( orbital.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) ) return orbital;
		return null;
	}

	void Both( RenderAttributes attributes, string name, Vector3 value )
	{
		attributes.Set( name, value );
		_sky.Set( name, value );
	}

	void Both( RenderAttributes attributes, string name, Vector4 value )
	{
		attributes.Set( name, value );
		_sky.Set( name, value );
	}

	protected override void OnDestroy()
	{
		_clouds?.Dispose();
		_clouds = null;
		var attributes = Scene.RenderAttributes;
		attributes.Set( "RfgFogDist", Vector4.Zero );
		if ( _skyBox.IsValid() && _skyBefore is not null )
		{
			_skyBox.SkyMaterial = _skyBefore;
			_skyBox.SkyIndirectLighting = _indirectBefore;
		}
	}
}
