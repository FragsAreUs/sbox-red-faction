using System.Threading.Tasks;
using GeoMod.Effects;
using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// Ours, with <see cref="PlayerWeapons.SwarmAsParticles"/> ("rfg_repair_particles 1"): one of the repair tool's effects, its swarm or its muzzle flash,
/// drawn by s&amp;box's own particles (a <see cref="ParticleEffect"/>, an emitter and a sprite renderer for each of its emitters) instead of by
/// <see cref="EffectDrawer"/>, a trial of whether they look and run better. Each is made from Guerrilla's emitter as the effect file has it
/// (<see cref="EmitterSettings"/>): its texture and its saturation, colours and alpha over its life, size over its life, lifetime, rate, most particles,
/// speed and spread, place and turn, its spin, whether it is added and whether its particles go with the effect (local space) or stay where they were sent.
/// Its turn is its rotation key's as Guerrilla applies it (<see cref="KeyCurve.Rotation"/>): the muzzle flashes' rings, sparks and smoke, turned by
/// (-0.707, 0, 0, 0.707), fly out along the shot.
/// Not as Guerrilla's: a cloud is fitted to a sphere (the swarm to Repair_radius: wep_reconstructor_swarm_a sends its flakes from a sphere of 4 m and
/// draws its dust 6 and 8 m across, both scaled down by as much, to 1.6 m and 2.4 and 3.2 m); its colours, up to 9.4 in the files, go no higher than
/// makes its texture white, as Guerrilla clamps texture times colour to 1 (<see cref="GradientOf"/>); one added for part of its life (Additive) is added
/// if it is at half its life. They fade near the camera, and a soft one where it meets what is behind it. A flip book is cut into its tiles: s&amp;box
/// shows a sprite's animation at the same frame for all its particles, so those are sent by four effects, each a quarter of the frames on.
/// A distortion (the flash's heat haze) isn't drawn, as by EffectDrawer.
/// </summary>
public sealed class EffectParticles : Component
{
	const float M = 39.37f;
	/// <summary>How many effects send a flip book's particles, each starting its frames further on.</summary>
	const int Groups = 4;

	readonly List<ParticleEffect> _effects = new();
	readonly List<ParticleEmitter> _emitters = new();
	bool _stopped;

	/// <summary>A texture as its particles draw it: its tiles (itself if it is one), and how bright it is where it is seen (its luminance by its alpha).</summary>
	sealed record Tiles( Texture[] Frames, float Brightness );

	/// <summary>Textures as they are drawn, by the texture and their saturation in tenths.</summary>
	static readonly Dictionary<(Texture, int), Tiles> s_tiles = new();

	/// <summary>Starts one, its up (Guerrilla's y) the place's up, as <see cref="GuerrillaEffect"/>'s; move it by its <see cref="Component.WorldTransform"/>.</summary>
	/// <param name="visual">The effect's visual (its name in vfx.xtbl).</param>
	/// <param name="radius">A sphere its cloud is made no bigger than, in metres; 0 for none.</param>
	public static EffectParticles Start( Scene scene, string visual, Transform place, float radius = 0 )
	{
		var made = scene.CreateObject();
		made.Name = $"{visual} (s&box particles)";
		made.WorldTransform = place;
		var effect = made.AddComponent<EffectParticles>();
		_ = effect.Build( visual, radius );
		return effect;
	}

	/// <summary>It sends no more; what it sent dies out, then it goes.</summary>
	public void Stop()
	{
		_stopped = true;
		foreach ( var emitter in _emitters )
			if ( emitter.IsValid() ) emitter.Enabled = false;
	}

	protected override void OnUpdate()
	{
		if ( !_stopped ) return;
		foreach ( var effect in _effects )
			if ( effect.IsValid() && effect.ParticleCount > 0 ) return;
		GameObject.Destroy();
	}

	async Task Build( string visual, float radius )
	{
		var look = await EffectLook.Of( visual );
		if ( look is null || !this.IsValid() || _stopped ) return;
		EffectSummary summary;
		try
		{
			summary = EffectSummary.Read( look.Bytes );
		}
		catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException )
		{
			Log.Warning( $"effect particles: {visual}: {e.Message}" );
			return;
		}
		var emitters = new List<(int Index, EmitterSettings Settings, bool Soft)>();
		float widest = 0;
		for ( int n = 0; n < summary.Emitters.Count; n++ )
		{
			var settings = EmitterSettings.Read( look.Bytes, n );
			// Billboards and point sprites sent from the effect's place: the swarm's three, the flash's
			if ( look.IsHidden( n ) || settings.ParticleType is not (0 or 1) || settings.Parent >= 0 ) continue;
			emitters.Add( (n, settings, summary.Emitters[n].Soft) );
			if ( settings.Shape == "sphere" && settings.ShapeSize.Length > 0 ) widest = MathF.Max( widest, MathF.Abs( settings.ShapeSize[0] ) );
		}
		float fit = radius > 0 && widest > radius ? radius / widest : 1;
		foreach ( var (index, settings, soft) in emitters )
		{
			var sprite = index < look.Sprites.Length ? look.Sprites[index] : null;
			var tiles = sprite is null ? null : TilesOf( sprite, settings.UseSaturation ? settings.Saturation.At( 0.5f ) : 1 );
			bool flips = tiles is { Frames.Length: > 1 };
			int groups = flips ? Groups : 1;
			for ( int g = 0; g < groups; g++ ) Add( settings, soft, tiles, g, groups, fit, radius );
		}
	}

	/// <summary>One of Guerrilla's emitters as an s&amp;box particle effect: the <paramref name="group"/>th of <paramref name="groups"/> sending its particles.</summary>
	void Add( EmitterSettings e, bool soft, Tiles tiles, int group, int groups, float fit, float radius )
	{
		// Placed by its position key and turned by its rotation key at the start; it sends its particles up its turned y, s&box's forward here
		var turn = e.RotationKeys.Rotation( 0 );
		// Made off and turned on once set: an emitter reads its burst (100 unless told) as it is turned on
		var made = new GameObject( GameObject, false, e.Name );
		made.LocalPosition = GeoMod.Units.Point( e.PositionKeys.Vector( 0 ) );
		made.LocalRotation = Rotation.LookAt( GeoMod.Units.Direction( Vec3.Transform( Vec3.UnitY, turn ) ) );

		float lifetime = MathF.Max( 0.05f, e.Lifetime );
		float spread = e.UseLifetimeVariance ? MathF.Min( e.LifetimeVariance, lifetime - 0.05f ) : 0;
		var size = e.SizeAt( 0, new float[4] );
		// The dust, drawn wider than the sphere it fills, is scaled with the cloud; the flakes keep their size
		float grow = radius > 0 && (size.Start > radius || size.MidA > radius) ? fit : 1;

		var effect = made.AddComponent<ParticleEffect>();
		effect.MaxParticles = Math.Max( 1, e.MaxParticles / groups );
		effect.LocalSpace = e.LocalSpace ? 1 : 0;
		effect.Lifetime = spread > 0 ? new ParticleFloat( lifetime - spread, lifetime + spread ) : lifetime;
		float speed = MathF.Max( 0, e.SpeedKeys.Number( 0 ) ), speedSpread = MathF.Min( MathF.Abs( e.SpeedVariance ), speed );
		effect.StartVelocity = speedSpread > 0 ? new ParticleFloat( (speed - speedSpread) * M, (speed + speedSpread) * M ) : speed * M;
		effect.ApplyColor = true;
		effect.Tint = Color.White;
		effect.Brightness = 1;
		effect.Gradient = new ParticleGradient
		{
			Type = ParticleGradient.ValueType.Gradient,
			Evaluation = ParticleGradient.EvaluationType.Life,
			GradientA = GradientOf( e, 1 / MathF.Max( tiles?.Brightness ?? 1, 0.05f ) ),
		};
		effect.ApplyAlpha = true;
		effect.Alpha = 1;
		effect.ApplyShape = true;
		effect.InitialScale = 1;
		effect.Scale = Over( size, grow * M );
		effect.ApplyRotation = e.RotationEnabled;
		if ( e.RotationEnabled )
		{
			effect.InitialRoll = e.RandomStartRotation ? new ParticleFloat( 0, 360 ) : 0;
			effect.Roll = Spin( e.AngularStartKeys.Number( 0 ), e.AngularEndKeys.Number( 0 ), lifetime );
		}
		_effects.Add( effect );

		// One that flies goes its way, spread by its yaw and pitch variances; one that doesn't is sent from its sphere, or its point
		ParticleEmitter emitter;
		if ( speed > 0 )
		{
			var cone = made.AddComponent<ParticleConeEmitter>();
			cone.ConeAngle = Math.Clamp( MathF.Max( MathF.Abs( e.YawVariance ), MathF.Abs( e.PitchVariance ) ) * 180 / MathF.PI, 0, 89 );
			cone.ConeNear = 0.01f;
			cone.InVolume = false;
			cone.OnEdge = false;
			emitter = cone;
		}
		else
		{
			var sphere = made.AddComponent<ParticleSphereEmitter>();
			sphere.Velocity = 0;
			sphere.Radius = e.Shape == "sphere" && e.ShapeSize.Length > 0 ? MathF.Abs( e.ShapeSize[0] ) * fit * M : 0;
			emitter = sphere;
		}
		emitter.Loop = true;
		emitter.Duration = 1;
		// s&box sends a whole number a second: the groups' share the rate between them
		float rate = MathF.Max( 0, e.EmissionRateKeys.Number( 0 ) );
		emitter.Rate = MathF.Floor( rate * (group + 1) / groups ) - MathF.Floor( rate * group / groups );
		emitter.Burst = 0;
		_emitters.Add( emitter );

		var renderer = made.AddComponent<ParticleSpriteRenderer>();
		renderer.ParticleEffect = effect;
		renderer.Sprite = SpriteOf( tiles?.Frames, group, groups, e.TextureAnimationRateKeys.Number( 0 ), lifetime );
		// Added if it is at half its life: the dust that turns from laid over to added on its way out
		renderer.Additive = e.UseAdditive && e.Additive.At( 0.5f ) >= 0.5f;
		renderer.Lighting = false;
		renderer.Shadows = false;
		renderer.SortMode = renderer.Additive ? ParticleSpriteRenderer.ParticleSortMode.Unsorted : ParticleSpriteRenderer.ParticleSortMode.ByDistance;
		renderer.DepthFeather = soft ? 0.5f * M : 0;
		renderer.CameraFadeNear = 0.5f * M;
		renderer.CameraFadeFar = 2 * M;
		made.Enabled = true;
	}

	/// <summary>
	/// Its colour and alpha over its life, each with its own mid points, its material's ambient added to the colour (the diffuse isn't, as by EffectDrawer). Each colour is clamped to <paramref name="most"/>: Guerrilla clamps the texture
	/// times the colour to 1 (mul_sat, as rfg_particle.shader), so past 1 over the texture's brightness a colour is as white as it gets there.
	/// </summary>
	static Gradient GradientOf( EmitterSettings e, float most )
	{
		var gradient = new Gradient();
		float a = e.UseColourMid ? Math.Clamp( e.ColourMidAOffset, 0, 1 ) : 0, b = e.UseColourMid ? Math.Clamp( e.ColourMidBOffset, a, 1 ) : 1;
		gradient.AddColor( 0, Clamped( e.ColourStart, e.Ambient, most ) );
		if ( e.UseColourMid )
		{
			gradient.AddColor( a, Clamped( e.ColourMidA, e.Ambient, most ) );
			gradient.AddColor( b, Clamped( e.ColourMidB, e.Ambient, most ) );
		}
		gradient.AddColor( 1, Clamped( e.ColourEnd, e.Ambient, most ) );
		float alphaA = e.UseColourMid ? Math.Clamp( e.AlphaMidAOffset, 0, 1 ) : 0, alphaB = e.UseColourMid ? Math.Clamp( e.AlphaMidBOffset, alphaA, 1 ) : 1;
		gradient.AddAlpha( 0, Math.Clamp( e.ColourStart.W, 0, 1 ) );
		if ( e.UseColourMid )
		{
			gradient.AddAlpha( alphaA, Math.Clamp( e.ColourMidA.W, 0, 1 ) );
			gradient.AddAlpha( alphaB, Math.Clamp( e.ColourMidB.W, 0, 1 ) );
		}
		gradient.AddAlpha( 1, Math.Clamp( e.ColourEnd.W, 0, 1 ) );
		return gradient;
	}

	/// <summary>A key colour with its material's ambient added, as Guerrilla's particle shader adds it (<see cref="EmitterSettings.Ambient"/>), clamped.</summary>
	static Color Clamped( System.Numerics.Vector4 c, Vec3 ambient, float most ) =>
		new( Math.Clamp( c.X + ambient.X, 0, most ), Math.Clamp( c.Y + ambient.Y, 0, most ), Math.Clamp( c.Z + ambient.Z, 0, most ), 1 );

	/// <summary>A value over its life (start, the two mid points, end), times <paramref name="times"/>.</summary>
	static ParticleFloat Over( LifeCurve life, float times )
	{
		var curve = new Curve();
		foreach ( float t in new[] { 0, 0.125f, 0.25f, 0.375f, 0.5f, 0.625f, 0.75f, 0.875f, 1 } )
			curve.AddPoint( new Curve.Frame( t, life.At( t ) * times ) );
		curve.TimeRange = new Vector2( 0, 1 );
		curve.ValueRange = new Vector2( 0, 1 );
		return new ParticleFloat { Type = ParticleFloat.ValueType.Curve, Evaluation = ParticleFloat.EvaluationType.Life, CurveA = curve };
	}

	/// <summary>How far it has turned over its life, in degrees, spinning from <paramref name="from"/> to <paramref name="to"/> degrees a second.</summary>
	static ParticleFloat Spin( float from, float to, float lifetime )
	{
		var curve = new Curve();
		for ( int k = 0; k <= 8; k++ )
		{
			float t = k / 8f;
			curve.AddPoint( new Curve.Frame( t, lifetime * (from * t + (to - from) * t * t / 2) ) );
		}
		curve.TimeRange = new Vector2( 0, 1 );
		curve.ValueRange = new Vector2( 0, 1 );
		return new ParticleFloat { Type = ParticleFloat.ValueType.Curve, Evaluation = ParticleFloat.EvaluationType.Life, CurveA = curve };
	}

	/// <summary>
	/// Its texture as a sprite: a still one, or a flip book's tiles played as Guerrilla's texture animation rate says (1 through them once over a
	/// particle's life), from the <paramref name="group"/>th quarter on. One played at 0, a frame picked for each particle, shows the group's first.
	/// </summary>
	static Sprite SpriteOf( Texture[] tiles, int group, int groups, float rate, float lifetime )
	{
		if ( tiles is not { Length: > 0 } ) return null;
		int first = tiles.Length * group / groups;
		if ( tiles.Length == 1 || rate <= 0 ) return Sprite.FromTexture( tiles[first] );
		var frames = new List<Texture>( tiles.Length );
		for ( int k = 0; k < tiles.Length; k++ ) frames.Add( tiles[(first + k) % tiles.Length] );
		return Sprite.FromTextures( frames, tiles.Length * rate / lifetime );
	}

	/// <summary>
	/// A texture as its particles draw it: its tiles left to right and down, each its own texture, or itself if it is one; saturated as its emitter
	/// says (Guerrilla's shader lerps the texel from its luminance, 0.3, 0.59, 0.11, by it, none below 0: the swarm's flakes 0, grey; the flash's
	/// rings 0.7, its arcs -1). As it is, brightness 1, if it can't be read back.
	/// </summary>
	static Tiles TilesOf( EffectLook.Sprite sprite, float saturation )
	{
		var texture = sprite.Texture;
		int tenths = (int)MathF.Round( saturation * 10 );
		bool recoloured = tenths != 10;
		if ( s_tiles.TryGetValue( (texture, tenths), out var known ) ) return known;
		int count = sprite.Across * sprite.Down, width = texture.Width / sprite.Across, height = texture.Height / sprite.Down;
		var pixels = texture.GetPixels( 0 );
		if ( pixels is null || pixels.Length < texture.Width * texture.Height || width <= 0 || height <= 0 ) return s_tiles[(texture, tenths)] = new Tiles( [texture], 1 );
		double lit = 0, seen = 0;
		foreach ( var c in pixels )
		{
			lit += (0.3 * c.r + 0.59 * c.g + 0.11 * c.b) / 255 * c.a / 255;
			seen += c.a / 255.0;
		}
		float brightness = seen > 0 ? (float)(lit / seen) : 1;
		if ( count <= 1 && !recoloured ) return s_tiles[(texture, tenths)] = new Tiles( [texture], brightness );
		var frames = new Texture[count];
		for ( int n = 0; n < count; n++ )
		{
			int left = n % sprite.Across * width, top = n / sprite.Across * height;
			var bytes = new byte[width * height * 4];
			for ( int y = 0; y < height; y++ )
				for ( int x = 0; x < width; x++ )
				{
					var c = pixels[(top + y) * texture.Width + left + x];
					int at = (y * width + x) * 4;
					float luma = 0.3f * c.r + 0.59f * c.g + 0.11f * c.b, s = tenths / 10f;
					bytes[at] = (byte)Math.Clamp( luma + (c.r - luma) * s, 0, 255 );
					bytes[at + 1] = (byte)Math.Clamp( luma + (c.g - luma) * s, 0, 255 );
					bytes[at + 2] = (byte)Math.Clamp( luma + (c.b - luma) * s, 0, 255 );
					bytes[at + 3] = c.a;
				}
			frames[n] = Texture.Create( width, height ).WithData( bytes ).Finish();
		}
		return s_tiles[(texture, tenths)] = new Tiles( frames, brightness );
	}
}
