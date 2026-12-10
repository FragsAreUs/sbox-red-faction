using GeoMod;
using GeoMod.Effects;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's coronas: a glow on each effect that has them, worked out as rl_corona's vertex shader does (rl_corona.fxo_d3d10,
/// shader 0) and drawn added to the picture with no depth test, as its corona pass draws them (render_corona_internal, RM 0x52A9F0).
/// How much of one shows comes from how much of a square around it, as wide as its visibility radius, is seen: Guerrilla draws that
/// square twice as occlusion queries, with the depth test and without, and takes the ratio of their pixels (update_corona,
/// RM 0x513990); here rays are cast to a few points over it (ours). That ratio is smoothed from frame to frame (RL_corona_adaption,
/// on, at RL_corona_adaption_rate 0.6: the exe's .data). The sun's corona is its orbital's effect, kept a metre from the eye toward the
/// sun and seen only where nothing at all is in front of it (<see cref="BeginSun"/>).
/// </summary>
public sealed partial class EffectDrawer
{
	/// <summary>"rfg_coronas 0" draws none.</summary>
	[ConVar( "rfg_coronas" )] public static bool CoronasSeen { get; set; } = true;
	/// <summary>The most drawn at once (ours).</summary>
	const int MostCoronas = 256;
	/// <summary>How many points each way over a corona's visibility square rays are cast to (ours): they stand in for its pixels.</summary>
	const int SeenPoints = 3;
	/// <summary>How much nearer than a point something must be to hide it, in inches (ours): what an effect sits on would hide its middle.</summary>
	const float SeenMargin = 2;
	/// <summary>
	/// How near the player a corona must be for him not to hide it, in metres (ours): his own gun's are about him, and his
	/// capsule is rounder than he is drawn. Guerrilla's hiding is by what is drawn, him too.
	/// </summary>
	const float OwnCoronas = 2;
	/// <summary>
	/// The player's capsule, in metres (ours): he has no collider for traces to hit, so a ray that passes within it is tested against
	/// his posed body (<see cref="HidesBehindPlayer"/>). GuerrillaPlayer's radius and standing height.
	/// </summary>
	const float PlayerRadius = 0.4f, PlayerHeight = 1.8f;
	/// <summary>How far from that capsule's middle line his limbs may reach, leaning out of cover or drawn back to its wall (ours).</summary>
	const float PlayerReach = 1;
	/// <summary>
	/// How a corona's seen part follows what is seen, each frame (render_corona_internal, RM 0x52AB19-0x52ABDD): while what is seen is
	/// between 0.05 and 0.99 it moves by rate × |was - seen| × (seen - was), else it is taken as it is; held to 0-1. Its rate:
	/// RL_corona_adaption_rate (RM 0x14FA310, 0.6), RL_corona_adaption (0x14FA301) 1. By frames, as Guerrilla's, not by seconds.
	/// </summary>
	const float AdaptionRate = 0.6f, AdaptionLeast = 0.05f, AdaptionMost = 0.99f;

	readonly List<(Texture Texture, Vertex A, Vertex B, Vertex C, Vertex D)> _coronaSquares = new();
	readonly List<(Texture Texture, int Start, int Count)> _coronaBatches = new();
	readonly List<RenderAttributes> _coronaAttributes = new();
	readonly Vertex[] _coronaVertices = new Vertex[MostCoronas * 6];
	GpuBuffer<Vertex> _coronaBuffer;
	SceneCustomObject _coronasDrawn;
	Material _coronaMaterial;
	/// <summary>The tangents of half the field of view across and up, and the picture's width over its height.</summary>
	float _tanAcross, _tanUp, _aspect;
	GameObject _player;
	/// <summary>The bottom and top of the player's capsule's middle line, when he is standing to hide coronas.</summary>
	Vector3? _playerFoot;
	Vector3 _playerTop;
	/// <summary>Each running effect's coronas' seen parts, as they were last frame; those not drawn this frame are let go.</summary>
	readonly Dictionary<EffectVisual, float[]> _coronaSeen = new();
	readonly HashSet<EffectVisual> _coronaKept = new();
	readonly List<EffectVisual> _coronaGone = new();
	/// <summary>The sun's corona effect, and its name, once started; which way the sun is.</summary>
	EffectVisual _sun;
	string _sunEffect;
	bool _sunStarting;
	Vector3 _sunWay;

	void BeginCoronas()
	{
		_coronaSquares.Clear();
		var camera = Scene.Camera;
		_aspect = Screen.Width / MathF.Max( Screen.Height, 1 );
		float tan = MathF.Tan( camera.FieldOfView.DegreeToRadian() / 2 );
		(_tanAcross, _tanUp) = camera.FovAxis == CameraComponent.Axis.Vertical ? (tan * _aspect, tan) : (tan, tan / _aspect);
		if ( !_player.IsValid() ) _player = Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault()?.GameObject;
		// Limp, his ragdoll's own bodies hide them
		var player = _player.IsValid() ? _player.GetComponent<GuerrillaPlayer>() : null;
		_playerFoot = player is { Enabled: true, Flying: false, Down: false } ? _player.WorldPosition + Vector3.Up * PlayerRadius * M : null;
		_playerTop = _player.IsValid() ? _player.WorldPosition + Vector3.Up * (PlayerHeight - PlayerRadius) * M : default;
		PoseLimbs( _playerFoot is null ? null : player.Drawn );
		_coronaKept.Clear();
		BeginSun( camera.WorldPosition );
	}

	/// <summary>
	/// The sun's corona: the effect its orbital names (terr01.gtodx, the Sun's effect_name env_sun_corona_a), played once the world is
	/// read (game_time_of_day_level_init_post, RM 0x7EEAA0) and put each frame a metre from the eye toward the sun
	/// (object_effect::update_render, RM 0x74A490-0x74A7C0).
	/// </summary>
	void BeginSun( Vector3 eye )
	{
		var look = Scene.GetAllComponents<RedFaction.WorldLook>().FirstOrDefault();
		if ( look is null || look.SunEffect == "" )
		{
			_sun?.Stop();
			_sun = null;
			return;
		}
		_sunWay = look.SunWay;
		if ( _sun is not null && !_running.Contains( _sun ) ) _sun = null;
		if ( _sun is null && !_sunStarting && _sunEffect != look.SunEffect ) _ = StartSun( look.SunEffect );
		if ( _sun is not null ) _sun.Place = new Transform( eye + _sunWay * M );
	}

	async Task StartSun( string name )
	{
		_sunStarting = true;
		_sunEffect = name;
		try
		{
			if ( !(await EffectLists.Read()).Kinds.TryGetValue( name, out var kind ) || kind.Visual == "" ) return;
			var look = await EffectLook.Of( kind.Visual );
			if ( look is null || !Scene.IsValid() || Scene.Camera is not { } camera ) return;
			_sun = Start( look, new Transform( camera.WorldPosition + _sunWay * M ), true );
		}
		finally
		{
			_sunStarting = false;
		}
	}

	/// <summary>
	/// Its seen part this frame, after Guerrilla's smoothing, times its fade: the sun's goes out as the sun nears the skyline, by its height
	/// over 0.02 (object_effect::update_render sets the corona's +0xB8 so; render_corona_internal multiplies, RM 0x52AE60-0x52AED6).
	/// </summary>
	float Adapted( EffectVisual visual, int n, float seen )
	{
		if ( !_coronaSeen.TryGetValue( visual, out var was ) || was.Length != visual.Look.Coronas.Count )
			_coronaSeen[visual] = was = new float[visual.Look.Coronas.Count];
		_coronaKept.Add( visual );
		float now = seen;
		if ( seen >= AdaptionLeast && seen <= AdaptionMost ) now = was[n] + MathF.Abs( was[n] - seen ) * AdaptionRate * (seen - was[n]);
		was[n] = now = Math.Clamp( now, 0, 1 );
		return visual == _sun ? now * Math.Clamp( _sunWay.z / 0.02f, 0, 1 ) : now;
	}

	/// <summary>Lets go of the seen parts of effects not drawn this frame.</summary>
	void ForgetCoronas()
	{
		_coronaGone.Clear();
		foreach ( var visual in _coronaSeen.Keys )
			if ( !_coronaKept.Contains( visual ) ) _coronaGone.Add( visual );
		foreach ( var visual in _coronaGone ) _coronaSeen.Remove( visual );
	}

	/// <summary>Where a point is on the picture, -1 to 1 across and up as Guerrilla's clip space; false if it is behind the eye.</summary>
	bool OnScreen( Vector3 point, out Vector2 at )
	{
		var v = point - _eye;
		float depth = v.Dot( _ahead );
		at = default;
		if ( depth <= 0.01f ) return false;
		at = new Vector2( v.Dot( _right ) / (depth * _tanAcross), v.Dot( _up ) / (depth * _tanUp) );
		return true;
	}

	/// <summary>The point on the picture at a place across and up, so far ahead of the eye.</summary>
	Vector3 FromScreen( Vector2 at, float depth ) => _eye + _ahead * depth + _right * (at.x * depth * _tanAcross) + _up * (at.y * depth * _tanUp);

	/// <summary>
	/// How far along a distance is between two, as rl_corona's vertex shader blends a corona's sizes and colours: the square root of the
	/// part, held to 0-1. Where the two are the same the shader divides by nothing; here that is 0 (ours).
	/// </summary>
	static float Between( float distance, float near, float far ) =>
		far <= near ? 0 : MathF.Sqrt( MathF.Max( MathF.Min( distance, far ) - near, 0 ) / (far - near) );

	static float Smooth( float x ) => x * x * (3 - 2 * x);

	/// <summary>
	/// The part of the points over a square facing the eye, those on the picture, that nothing hides. One at no depth (the sun's: its
	/// +0xB4, render_corona_internal RM 0x52AE11) is tested at the far plane, so anything in front of the sky hides it.
	/// </summary>
	float Visibility( Vector3 at, float size, bool overPlayer, bool sky = false )
	{
		if ( size <= 0 ) return 0;
		int all = 0, seen = 0;
		for ( int i = 0; i < SeenPoints; i++ )
			for ( int j = 0; j < SeenPoints; j++ )
			{
				var point = at + _right * (size * ((i + 0.5f) / SeenPoints - 0.5f)) + _up * (size * ((j + 0.5f) / SeenPoints - 0.5f));
				if ( !OnScreen( point, out var on ) || MathF.Abs( on.x ) > 1 || MathF.Abs( on.y ) > 1 ) continue;
				all++;
				if ( sky ) point = _eye + (point - _eye).Normal * Scene.Camera.ZFar;
				float away = (point - _eye).Length;
				if ( !overPlayer && HidesBehindPlayer( point ) ) continue;
				var trace = Scene.Trace.Ray( _eye, point );
				if ( _player.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( _player );
				var hit = trace.Run();
				if ( !hit.Hit || hit.Distance >= away - SeenMargin ) seen++;
			}
		return all == 0 ? 0 : seen / (float)all;
	}

	/// <summary>
	/// How thick his body is about each bone, in metres, from the bone's parent to it (ours, by the look of the player's model): a bone
	/// not named here hides nothing.
	/// </summary>
	static readonly Dictionary<string, float> s_limbs = new()
	{
		["spine"] = 0.15f, ["spine1"] = 0.16f, ["spine2"] = 0.17f, ["neck"] = 0.12f, ["head"] = 0.08f, ["l-eye"] = 0.1f, ["r-eye"] = 0.1f,
		["l-clavicle"] = 0.08f, ["r-clavicle"] = 0.08f, ["l-upperarmtwist1"] = 0.07f, ["r-upperarmtwist1"] = 0.07f,
		["l-upperarmtwist2"] = 0.07f, ["r-upperarmtwist2"] = 0.07f, ["l-foretwist"] = 0.06f, ["r-foretwist"] = 0.06f,
		["l-foretwist1"] = 0.05f, ["r-foretwist1"] = 0.05f, ["l-hand"] = 0.05f, ["r-hand"] = 0.05f,
		["l-thigh"] = 0.1f, ["r-thigh"] = 0.1f, ["l-calf"] = 0.09f, ["r-calf"] = 0.09f, ["l-foot"] = 0.07f, ["r-foot"] = 0.07f,
		["l-toe0"] = 0.05f, ["r-toe0"] = 0.05f,
	};

	/// <summary>The player's model these were made for, each limb's bone and its parent's, and its thickness.</summary>
	Model _limbModel;
	readonly List<(int Bone, int Parent, float Radius)> _limbs = new();
	/// <summary>Each limb as he is posed this frame, ends and thickness in inches.</summary>
	readonly List<(Vector3 From, Vector3 To, float Radius)> _posedLimbs = new();

	/// <summary>Where his limbs are drawn this frame; none if he hides nothing (or isn't drawn).</summary>
	void PoseLimbs( SkinnedModelRenderer body )
	{
		_posedLimbs.Clear();
		if ( !body.IsValid() || body.Model is not { } model || body.SceneModel is not { } scene || !scene.IsValid() ) return;
		if ( model != _limbModel )
		{
			_limbModel = model;
			_limbs.Clear();
			foreach ( var bone in model.Bones.AllBones )
				if ( bone.Parent is { } parent && s_limbs.TryGetValue( bone.Name, out var radius ) ) _limbs.Add( (bone.Index, parent.Index, radius) );
		}
		foreach ( var (bone, parent, radius) in _limbs )
			_posedLimbs.Add( (scene.GetBoneWorldTransform( parent ).Position, scene.GetBoneWorldTransform( bone ).Position, radius * M) );
	}

	/// <summary>
	/// Whether the player is between the eye and a point: rays near him are tested against his posed limbs, as Guerrilla's hiding is by
	/// what is drawn (ours: thicknesses for his pixels).
	/// </summary>
	bool HidesBehindPlayer( Vector3 point )
	{
		if ( _playerFoot is not { } foot || !Crosses( _eye, point, foot, _playerTop, PlayerReach * M ) ) return false;
		foreach ( var (from, to, radius) in _posedLimbs )
			if ( Crosses( _eye, point, from, to, radius ) ) return true;
		return false;
	}

	/// <summary>Whether a line from one point to another comes within a distance of a line between two others.</summary>
	static bool Crosses( Vector3 from, Vector3 to, Vector3 bottom, Vector3 top, float radius )
	{
		// The nearest points of two lines (Ericson, Real-Time Collision Detection, 5.1.9)
		Vector3 d1 = to - from, d2 = top - bottom, r = from - bottom;
		float a = d1.Dot( d1 ), e = d2.Dot( d2 ), f = d2.Dot( r ), c = d1.Dot( r ), b = d1.Dot( d2 );
		float denominator = a * e - b * b;
		float s = denominator > 0.0001f ? Math.Clamp( (b * f - c * e) / denominator, 0, 1 ) : 0;
		float t = e > 0.0001f ? Math.Clamp( (b * s + f) / e, 0, 1 ) : 0;
		s = Math.Clamp( (b * t - c) / a, 0, 1 );
		return (from + d1 * s - (bottom + d2 * t)).LengthSquared < radius * radius;
	}

	static Vector4 Across4( KeyCurve curve, float part ) =>
		new( curve.Across( part, 0 ), curve.Across( part, 1 ), curve.Across( part, 2 ), curve.Across( part, 3 ) );

	/// <summary>An effect's coronas, as rl_corona's vertex shader places and colours them.</summary>
	void AddCoronas( EffectVisual visual )
	{
		var coronas = visual.Look.Coronas;
		if ( coronas.Count == 0 || !CoronasSeen ) return;
		var simulation = visual.Simulation;
		// Its numbers by the effect's seconds, its place and colours by the part of its time gone (CoronaSettings)
		float seconds = simulation.Time;
		float part = simulation.Duration > 0 ? Math.Clamp( simulation.Time / simulation.Duration, 0, 1 ) : 0;
		// Its forward, which its view fade is measured from: the effect's (its own turn's keys aren't read)
		var forward = (visual.Place.Rotation * Units.Direction( new Vec3( 0, 0, 1 ) )).Normal;
		for ( int n = 0; n < coronas.Count && _coronaSquares.Count < MostCoronas; n++ )
		{
			var c = coronas[n];
			var at = World( visual.Place, c.Position.VectorAcross( part ) );
			float away = (at - _eye).Length;
			if ( away < 0.01f || (at - _eye).Dot( _ahead ) <= 0 ) continue;
			float distance = away / M;
			var toEye = (_eye - at) / away;

			// How much shows: what of its visibility square isn't hidden, less what of that square is off the picture, smoothed
			float size = c.VisibilityRadius.Number( seconds ) * M, half = size / 2;
			bool sky = visual == _sun;
			float visibility = Adapted( visual, n,
				Visibility( at, size, !sky && _player.IsValid() && (at - _player.WorldPosition).Length < OwnCoronas * M, sky ) );
			if ( !OnScreen( at - _right * half + _up * half, out var topLeft ) || !OnScreen( at + _right * half + _up * half, out var topRight )
				|| !OnScreen( at + _right * half - _up * half, out var bottomRight ) )
				continue;
			float area = MathF.Abs( topRight.x - topLeft.x ) * MathF.Abs( bottomRight.y - topRight.y );
			float kept = MathF.Abs( Math.Clamp( topRight.x, -1, 1 ) - Math.Clamp( topLeft.x, -1, 1 ) )
				* MathF.Abs( Math.Clamp( bottomRight.y, -1, 1 ) - Math.Clamp( topRight.y, -1, 1 ) );
			float shown = visibility <= 0 || area <= 0 ? 0 : Smooth( Math.Clamp( (visibility * area - (area - kept)) / area, 0, 1 ) );
			if ( shown <= 0 ) continue;

			// The view fade: less as it is seen from off its forward, none from behind it
			float facing = -toEye.Dot( forward ), fade = 0;
			if ( facing > 0 )
			{
				float off = MathF.Min( MathF.Acos( MathF.Min( facing, 1 ) ) * 2 / MathF.PI, 1 );
				fade = MathF.Pow( 1 - Smooth( off ), c.ViewFadeDecay.Number( seconds ) ) * c.ViewFadeScale.Number( seconds );
			}

			float radius = (Between( distance, c.RadiusDistanceNear.Number( seconds ), c.RadiusDistanceFar.Number( seconds ) )
				* (c.RadiusFar.Number( seconds ) - c.RadiusNear.Number( seconds )) + c.RadiusNear.Number( seconds ))
				* MathF.Pow( shown, c.RadiusVisibilityDecay.Number( seconds ) );
			if ( c.ViewFadeRadius ) radius *= fade;
			if ( radius <= 0 ) continue;
			float width = radius * c.WidthScale.Number( seconds );
			float across = toEye.Dot( _right );
			float angle = c.RotationOffset.Number( seconds ) * (MathF.PI / 180) + 2 * MathF.PI * (0.5f + 0.5f * across * c.RotationScale.Number( seconds ));
			var (sin, cos) = MathF.SinCos( angle );
			float offset = c.PositionOffset.Number( seconds );

			// Brighter seen square on (its intensity scale added to 1), its colour from near to far
			float side = MathF.Min( MathF.Abs( across ), 1 );
			float intensity = MathF.Pow( MathF.Max( 1 - Smooth( side ), 1e-6f ), c.IntensityDecay.Number( seconds ) ) * c.Intensity.Number( seconds ) + 1;
			if ( c.ViewFadeIntensity ) intensity *= fade;
			var colour = Vector4.Lerp( Across4( c.ColourNear, part ), Across4( c.ColourFar, part ),
				Between( distance, c.ColourDistanceNear.Number( seconds ), c.ColourDistanceFar.Number( seconds ) ) );
			float alpha = colour.w * MathF.Pow( shown, c.OpacityVisibilityDecay.Number( seconds ) ) * _opacity;
			if ( c.ViewFadeOpacity ) alpha *= fade;
			if ( alpha <= 0.002f ) continue;
			var tint = new Vector4( colour.x * intensity * _tint.x, colour.y * intensity * _tint.y, colour.z * intensity * _tint.z, alpha );
			var blend = new Vector4( 1, 1, c.Saturation.Number( seconds ), 0 );

			// A corner (u, v) of 0 or 1: (u - 0.5) along its width, (v - 0.5) along its height, turned by its angle; on the picture in
			// parts of half its width (its height times the picture's width over its height), in the world in metres
			var sprite = n < visual.Look.CoronaSprites.Length ? visual.Look.CoronaSprites[n] : null;
			var (tileWidth, tileHeight) = sprite is null ? (1f, 1f) : (1f / sprite.Across, 1f / sprite.Down);
			bool onScreen = c.Type < 1;
			OnScreen( at, out var middle );
			float depth = (at - _eye).Dot( _ahead );
			Vertex Corner( float u, float v )
			{
				float dx = u - 0.5f, dy = v - 0.5f;
				Vector3 position;
				if ( onScreen )
				{
					float x = sin * dy * radius + cos * dx * width + cos * offset;
					float y = -cos * dy * radius + sin * dx * width + sin * offset;
					position = FromScreen( middle + new Vector2( x, y * _aspect ), depth );
				}
				else
				{
					var along = _right * cos + _up * sin;
					var up = _right * sin - _up * cos;
					position = at + along * ((offset + width * dx) * M) + up * (radius * dy * M);
				}
				return new Vertex { Position = position, Uv = new Vector2( u * tileWidth, v * tileHeight ), Colour = tint, Blend = blend };
			}
			_coronaSquares.Add( (sprite?.Texture, Corner( 0, 0 ), Corner( 1, 0 ), Corner( 1, 1 ), Corner( 0, 1 )) );
		}
	}

	void DrawCoronas()
	{
		ForgetCoronas();
		_coronaBatches.Clear();
		if ( _coronaSquares.Count == 0 )
		{
			if ( _coronasDrawn.IsValid() ) _coronasDrawn.RenderingEnabled = false;
			return;
		}
		var dot = Dot();
		var low = _coronaSquares[0].A.Position;
		var high = low;
		int count = 0;
		void Put( in Vertex corner )
		{
			_coronaVertices[count++] = corner;
			low = Vector3.Min( low, corner.Position );
			high = Vector3.Max( high, corner.Position );
		}
		foreach ( var (texture, a, b, c, d) in _coronaSquares )
		{
			var drawn = texture ?? dot;
			if ( _coronaBatches.Count == 0 || _coronaBatches[^1].Texture != drawn ) _coronaBatches.Add( (drawn, count, 0) );
			Put( a );
			Put( b );
			Put( c );
			Put( a );
			Put( c );
			Put( d );
			_coronaBatches[^1] = (drawn, _coronaBatches[^1].Start, count - _coronaBatches[^1].Start);
		}

		_coronaMaterial ??= Material.Create( "rfg corona", "shaders/rfg_corona.shader" );
		_coronaBuffer ??= new GpuBuffer<Vertex>( _coronaVertices.Length, GpuBuffer.UsageFlags.Vertex );
		_coronaBuffer.SetData( new ReadOnlySpan<Vertex>( _coronaVertices, 0, count ), 0 );
		if ( !_coronasDrawn.IsValid() )
		{
			_coronasDrawn = new SceneCustomObject( Scene.SceneWorld ) { RenderOverride = RenderCoronas };
			_coronasDrawn.Flags.IsOpaque = false;
			_coronasDrawn.Flags.IsTranslucent = true;
			_coronasDrawn.Flags.CastShadows = false;
		}
		_coronasDrawn.RenderingEnabled = true;
		_coronasDrawn.Bounds = new BBox( low, high );
		while ( _coronaAttributes.Count < _coronaBatches.Count ) _coronaAttributes.Add( new RenderAttributes() );
		for ( int n = 0; n < _coronaBatches.Count; n++ )
		{
			_coronaAttributes[n].Set( "RfgParticleTexture", _coronaBatches[n].Texture );
			_coronaAttributes[n].Set( "RfgParticleBrightness", Brightness );
		}
	}

	void RenderCoronas( SceneObject _ )
	{
		for ( int n = 0; n < _coronaBatches.Count; n++ )
		{
			var (_, start, count) = _coronaBatches[n];
			Graphics.Draw( _coronaBuffer, _coronaMaterial, start, count, _coronaAttributes[n], Graphics.PrimitiveType.Triangles );
		}
	}

	void RemoveCoronas()
	{
		if ( _coronasDrawn.IsValid() ) _coronasDrawn.Delete();
		_coronaBuffer?.Dispose();
	}
}
