using System.Runtime.InteropServices;
using System.Text;

namespace RedFaction;

/// <summary>
/// Guerrilla's clouds and far mountains over its sky (rfg_sky_clouds.shader), drawn on the main camera's picture just after the sky as
/// Guerrilla's skybox draws them after its dome: the parts of skybox.vpp_pc's skybox_clouds (mount://rfg/meshes/skybox_clouds.sky), in its
/// order: the clouds overhead, those along the horizon, then the backdrop of far mountains in front of them. <see cref="WorldLook"/> gives
/// them the time of day's numbers each frame.
/// </summary>
public sealed class WorldSky : IDisposable
{
	/// <summary>Whether they are drawn.</summary>
	[ConVar( "rfg_clouds" )] public static bool On { get; set; } = true;

	/// <summary>
	/// Cloud_scroll_separate_clock_scale_factor: the clouds drift by their speeds times the real hours gone times this (a texture width in 24 s
	/// at speed 1), as Guerrilla's game_time_of_day_do_frame moves them, taken back by 10 when they reach 10.
	/// </summary>
	const float DriftClock = 150;

	/// <summary>
	/// The clouds are lit from Guerrilla's light direction (tod_shared_calcaulate_light_direction_at_time RM 0x7C8BE0), held at least this
	/// many degrees above the horizon (game_time_of_day_get_cloud_lighting; the world's light 40).
	/// </summary>
	const float CloudLightLeast = 15;

	/// <summary>A vertex as rfg_sky_clouds.shader reads it.</summary>
	[StructLayout( LayoutKind.Sequential )]
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Point;
		[VertexLayout.TexCoord( 0 )] public Vector4 Normal;
		[VertexLayout.TexCoord( 1 )] public Vector2 Uv;
	}

	/// <summary>A part of the model: its kind (0 the clouds overhead, 1 those along the horizon, 2 the backdrop), where its corners are, its material's numbers and textures, half its box.</summary>
	sealed class Part
	{
		public int Kind, Start, Count;
		public float Fade, Full;
		public Vector3 Diffuse, Half;
		public Texture Layers01, Layers23;
		public readonly RenderAttributes Attributes = new();
	}

	readonly List<Part> _parts = new();
	GpuBuffer<Vertex> _buffer;
	Material _material;
	Sandbox.Rendering.CommandList _list;
	CameraComponent _camera;
	bool _loading;
	string _loaded;
	Vector2 _drift;

	/// <summary>The time of day this frame, as WorldLook has it.</summary>
	public readonly record struct Look( float Hour, Func<string, Vector3, Vector3> Color, Func<string, float, float> Number, Vector3 Tint, float Brightness,
		Vector4 FogDist, Vector3 FogColor, float FarClip, float EyeHeight, bool FogFollows );

	public void Update( CameraComponent camera, string edition, in Look look )
	{
		if ( _loaded != edition && !_loading ) _ = Load( edition );
		if ( !On || _parts.Count == 0 ) camera = null;
		if ( _camera != camera )
		{
			if ( _camera.IsValid() && _list is not null ) _camera.RemoveCommandList( _list );
			_camera = camera;
			if ( camera.IsValid() ) camera.AddCommandList( _list ??= new Sandbox.Rendering.CommandList( "Guerrilla's clouds" ), Sandbox.Rendering.Stage.AfterSkybox, 0 );
		}
		if ( _list is null ) return;
		_list.Reset();
		if ( !camera.IsValid() ) return;

		float delta = Time.Delta;
		if ( delta < 1 )
		{
			_drift += new Vector2( look.Number( "cloud_layer01_speed", 0.125f ), look.Number( "cloud_layer23_speed", 0.125f ) ) * (delta / 3600 * DriftClock);
			if ( _drift.x >= 10 ) _drift.x -= 10;
			if ( _drift.y >= 10 ) _drift.y -= 10;
		}
		var light = LightToward( look.Hour, CloudLightLeast );
		var tint = look.Tint * look.Brightness;

		// A copy of the view's depth: the clouds go only where it is the far plane's
		_list.Attributes.GrabDepthTexture( "RfgSceneDepth" );
		foreach ( var part in _parts )
		{
			var a = part.Attributes;
			a.Set( "RfgSkyKind", (float)part.Kind );
			a.Set( "RfgSkyDistance", camera.ZFar * 0.5f );
			a.Set( "RfgSkyDrift", _drift );
			a.Set( "RfgSkyLight", light );
			a.Set( "RfgFogDist", look.FogDist );
			a.Set( "RfgFogColor", look.FogColor );
			a.Set( "RfgSkyLayers01", part.Layers01 ?? Texture.White );
			a.Set( "RfgSkyLayers23", part.Layers23 ?? Texture.White );
			a.Set( "RfgSkyDiffuse", part.Diffuse );

			// Each part's fog by its own curves (object_skybox_update_render_all RM 0xA6BC00 through 0xA6B9C0): the clouds overhead the sky's
			// (fog_skybox_), those along the horizon the clouds' (fog_clouds_), the backdrop the matte's (fog_matte_); the defaults are
			// tod_district_parameters::set_defaults' (RM 0x7CCD50)
			var (scale, offset) = part.Kind switch
			{
				0 => (look.Number( "fog_skybox_scale", 100 ), look.Number( "fog_skybox_offset", 100 )),
				1 => (look.Number( "fog_clouds_scale", 100 ), look.Number( "fog_clouds_offset", 100 )),
				_ => (look.Number( "fog_matte_scale", 100 ), look.Number( "fog_matte_offset", 10 )),
			};
			a.Set( "RfgSkyFogScale", new Vector4( look.FarClip / part.Half.x, scale / part.Half.y, look.FarClip / part.Half.z, part.Half.y ) );
			a.Set( "RfgSkyFogOffset", offset - (look.FogFollows ? look.EyeHeight : 0) );

			if ( part.Kind == 2 )
			{
				// The far mountains lit on the side facing the light and on the far side, the haze mixed into their picture first (empty: 1, 0.75, 0.44 and 1)
				a.Set( "RfgSkyFront", look.Color( "horizon_mountain_color", new Vector3( 1, 0.75f, 0.44f ) ) * tint );
				a.Set( "RfgSkyRear", look.Color( "horizon_mountain_color_back", new Vector3( 1, 0.75f, 0.44f ) ) * tint );
				var haze = look.Color( "horizon_mountain_fog_color", new Vector3( 1, 0.75f, 0.44f ) );
				a.Set( "RfgSkyStrengths", new Vector4( haze, look.Number( "horizon_mountain_fog_density", 1 ) ) );
			}
			else
			{
				// The clouds' light from the front and the rear (empty: white twice as bright), their four layers' strengths (empty: 1, 1, 0, 0), the rim
				string place = part.Kind == 0 ? "" : "horizon_", layer = part.Kind == 0 ? "overhead_layer" : "horizon_layer";
				a.Set( "RfgSkyFront", look.Color( $"clouds_{place}front_light_color", new Vector3( 2 ) ) * tint );
				a.Set( "RfgSkyRear", look.Color( $"clouds_{place}rear_light_color", new Vector3( 2 ) ) * tint );
				a.Set( "RfgSkyStrengths", new Vector4( look.Number( layer + "0_strength", 1 ), look.Number( layer + "1_strength", 1 ), look.Number( layer + "2_strength", 0 ), look.Number( layer + "3_strength", 0 ) ) );
				a.Set( "RfgSkyShape", new Vector4( part.Fade, part.Full > part.Fade ? part.Full : part.Fade + 0.01f, look.Number( "cloud_backlight_strength", 100 ), look.Number( "cloud_backlight_power", 2 ) ) );
			}
			_list.Draw( _buffer, _material, part.Start, part.Count, a, Graphics.PrimitiveType.Triangles );
		}
	}

	/// <summary>
	/// Toward Guerrilla's light, in its axes, as tod_shared_calcaulate_light_direction_at_time (RM 0x7C8BE0): an arc that rises in the east at
	/// 7:30, crosses the south at 13:30 and sets in the west at 19:30, at night mirrored back through the north, never lower than
	/// <paramref name="leastDegrees"/> above the horizon (turned about y by TOD_rot_around_y, 0 in Guerrilla's world).
	/// </summary>
	static Vector3 LightToward( float hour, float leastDegrees )
	{
		float t = hour - 7.5f;
		if ( t < 0 ) t += 24;
		float a = MathF.PI * (t / 12 - 1);
		float y = Math.Clamp( MathF.Abs( MathF.Sin( a ) ), MathF.Sin( leastDegrees * MathF.PI / 180 ), 1 );
		return new Vector3( -MathF.Cos( a ), y, 0.53f * MathF.Sin( a ) ).Normal;
	}

	async Task Load( string edition )
	{
		_loading = true;
		try
		{
			var mount = await Sandbox.Mounting.Directory.Mount( edition );
			var loader = mount?.GetByPath( $"mount://{edition}/meshes/skybox_clouds.sky" );
			if ( loader is null || await loader.GetOrCreate() is not byte[] bytes ) return;
			var vertices = new List<Vertex>();
			var parts = new List<Part>();
			int at = 0;
			int I() { int v = BitConverter.ToInt32( bytes, at ); at += 4; return v; }
			float F() { float v = BitConverter.ToSingle( bytes, at ); at += 4; return v; }
			Vector3 V() => new( F(), F(), F() );
			string S() { int length = I(); var text = Encoding.ASCII.GetString( bytes, at, length ); at += length; return text; }
			if ( I() != 0x53474652 || I() != 1 ) throw new Exception( "not a version 1 sky file" );
			for ( int count = I(), n = 0; n < count; n++ )
			{
				var part = new Part { Kind = I(), Fade = F(), Full = F(), Diffuse = V() };
				part.Layers01 = Picture( mount, edition, S() );
				part.Layers23 = Picture( mount, edition, S() );
				part.Start = vertices.Count;
				part.Count = I();
				var low = new Vector3( float.MaxValue );
				var high = new Vector3( float.MinValue );
				for ( int k = 0; k < part.Count; k++ )
				{
					var vertex = new Vertex { Point = V(), Normal = new Vector4( V(), 0 ), Uv = new Vector2( F(), F() ) };
					low = Vector3.Min( low, vertex.Point );
					high = Vector3.Max( high, vertex.Point );
					vertices.Add( vertex );
				}
				// Half its box, as object_skybox_update_render_all scales its fog by
				var half = (high - low) / 2;
				part.Half = new Vector3( MathF.Max( half.x, 0.001f ), MathF.Max( half.y, 0.001f ), MathF.Max( half.z, 0.001f ) );
				parts.Add( part );
			}
			_material ??= Material.Create( "rfg sky clouds", "shaders/rfg_sky_clouds.shader" );
			_buffer?.Dispose();
			_buffer = new GpuBuffer<Vertex>( Math.Max( vertices.Count, 1 ), GpuBuffer.UsageFlags.Vertex );
			_buffer.SetData( new ReadOnlySpan<Vertex>( vertices.ToArray() ), 0 );
			_parts.Clear();
			_parts.AddRange( parts );
			Log.Info( $"Sky ({edition}): {parts.Count} parts of clouds and far mountains, {vertices.Count / 3} triangles" );
		}
		catch ( Exception e )
		{
			Log.Warning( $"Sky's clouds: {e.Message}" );
		}
		finally
		{
			_loaded = edition;
			_loading = false;
		}
	}

	static Texture Picture( Sandbox.Mounting.BaseGameMount mount, string edition, string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return null;
		var path = $"mount://{edition}/textures/{name.ToLowerInvariant()}.vtex";
		var texture = mount.GetByPath( path ) is null ? null : Texture.Load( path, false );
		return texture is { IsValid: true } ? texture : null;
	}

	public void Dispose()
	{
		if ( _camera.IsValid() && _list is not null ) _camera.RemoveCommandList( _list );
		_camera = null;
		_list = null;
		_buffer?.Dispose();
		_buffer = null;
	}
}
