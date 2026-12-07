using GeoMod;
using GeoMod.Effects;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's coronas: a glow on each effect that has them, worked out as rl_corona's vertex shader does (rl_corona.fxo_d3d10,
/// shader 0) and drawn added to the picture with no depth test, as its corona pass draws them (render_corona_internal, RM 0x52A9F0).
/// How much of one shows comes from how much of a square around it, as wide as its visibility radius, is seen: Guerrilla draws that
/// square twice as occlusion queries, with the depth test and without, and takes the ratio of their pixels (update_corona,
/// RM 0x513990); here rays are cast to a few points over it (ours). Its smoothing (RL_corona_adaption) is off: nothing in the exe
/// sets it or its rate, so the ratio is taken as it is each frame.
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
	/// The player's capsule that hides coronas, in metres (ours): he has no collider for traces to hit, so rays are tested against
	/// an upright capsule as he stands (GuerrillaPlayer's radius and standing height).
	/// </summary>
	const float PlayerRadius = 0.4f, PlayerHeight = 1.8f;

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

	/// <summary>The part of the points over a square facing the eye, those on the picture, that nothing hides.</summary>
	float Visibility( Vector3 at, float size, bool overPlayer )
	{
		if ( size <= 0 ) return 0;
		int all = 0, seen = 0;
		for ( int i = 0; i < SeenPoints; i++ )
			for ( int j = 0; j < SeenPoints; j++ )
			{
				var point = at + _right * (size * ((i + 0.5f) / SeenPoints - 0.5f)) + _up * (size * ((j + 0.5f) / SeenPoints - 0.5f));
				if ( !OnScreen( point, out var on ) || MathF.Abs( on.x ) > 1 || MathF.Abs( on.y ) > 1 ) continue;
				all++;
				float away = (point - _eye).Length;
				if ( !overPlayer && _playerFoot is { } foot && Crosses( _eye, point, foot, _playerTop, PlayerRadius * M ) ) continue;
				var trace = Scene.Trace.Ray( _eye, point );
				if ( _player.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( _player );
				var hit = trace.Run();
				if ( !hit.Hit || hit.Distance >= away - SeenMargin ) seen++;
			}
		return all == 0 ? 0 : seen / (float)all;
	}

	/// <summary>Whether a line from one point to another comes within a distance of a line between two others.</summary>
	static bool Crosses( Vector3 from, Vector3 to, Vector3 bottom, Vector3 top, float radius )
	{
		// The nearest points of two lines (Ericson, Real-Time Collision Detection, 5.1.9)
		Vector3 d1 = to - from, d2 = top - bottom, r = from - bottom;
		float a = d1.Dot( d1 ), e = d2.Dot( d2 ), f = d2.Dot( r ), c = d1.Dot( r ), b = d1.Dot( d2 );
		float denominator = a * e - b * b;
		float s = denominator > 0.0001f ? Math.Clamp( (b * f - c * e) / denominator, 0, 1 ) : 0;
		float t = Math.Clamp( (b * s + f) / e, 0, 1 );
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
			float visibility = Visibility( at, size, _player.IsValid() && (at - _player.WorldPosition).Length < OwnCoronas * M );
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
