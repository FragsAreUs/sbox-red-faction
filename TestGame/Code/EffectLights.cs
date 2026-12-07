using GeoMod;
using GeoMod.Effects;

namespace RfgMountTest;

/// <summary>
/// The lights of Guerrilla's effects (muzzle flashes, explosions), set each frame as its vfx_effect::update_dynamic_lights does
/// (RM 0xCA3E60): every curve read at the effect's time as a part of its duration (clamped 0 to 1); none while its intensity is
/// under 0.001; its colour × its intensity, where its position curve puts it, turned with the effect; a point light for Guerrilla's
/// type 1 (the mount's 0 and 2), a spot along its forward curve for the rest, its inner and outer half-angles the hotspot and
/// falloff. Its light fades in a straight line from its attenuation start (+0x30) to its end (+0x34), where it is gone
/// (V_light_info = (end / (end − start), 1 / (end − start)), RM 0x4C2884: sat((end − d) / (end − start)) × sat(N·L)). s&amp;box's
/// lights fade as sat(1 / (linear × d + quadratic × d²) − what that is at the radius) (SceneLight.Description.cs, light.slangh), so
/// ours is the term that comes closest (<see cref="Fading"/>). Ours too: the light casts no shadow, and only the first
/// <see cref="Most"/> are lit.
/// </summary>
public sealed class EffectLights
{
	const float M = 39.37f;

	/// <summary>"rfg_effect_lights": the most effects' lights lit at once (ours); 0 lights none.</summary>
	[ConVar( "rfg_effect_lights" )] public static int Most { get; set; } = 32;

	readonly Scene _scene;
	readonly List<PointLight> _points = new();
	readonly List<SpotLight> _spots = new();
	int _pointsLit, _spotsLit;

	public EffectLights( Scene scene ) => _scene = scene;

	/// <summary>Before the frame's: none lit yet.</summary>
	public void Begin() => _pointsLit = _spotsLit = 0;

	/// <summary>Lights one's lights, as they are at its time.</summary>
	public void Light( EffectVisual visual )
	{
		var lights = visual.Look.Lights;
		if ( lights.Count == 0 ) return;
		var simulation = visual.Simulation;
		float time = simulation.Duration > 0 ? Math.Clamp( simulation.Time / simulation.Duration, 0, 1 ) : 0;
		var place = visual.Place;
		for ( int n = 0; n < lights.Count; n++ )
		{
			if ( _pointsLit + _spotsLit >= Most ) return;
			var light = lights[n];
			float intensity = light.Intensity.Across( time );
			if ( intensity < 0.001f ) continue;
			var colour = light.Colour.VectorAcross( time );
			var at = place.Position + place.Rotation * Units.Point( light.Position.VectorAcross( time ) );
			float radius = MathF.Max( light.FadeEnd, 0.01f ) * M;
			Light shown;
			if ( light.Type == 1 )
			{
				var spot = Spot();
				var way = place.Rotation * Units.Direction( light.Forward.VectorAcross( time ) );
				spot.WorldRotation = Rotation.LookAt( way.IsNearlyZero() ? Vector3.Down : way.Normal );
				spot.Radius = radius;
				// SceneLight keeps a ten-thousandth of it
				spot.Attenuation = Fading( light.FadeStart, light.FadeEnd, true ) / (radius * radius) * 10000;
				spot.ConeInner = MathF.Max( light.Hotspot, 0 ).RadianToDegree();
				spot.ConeOuter = MathF.Max( light.Falloff, light.Hotspot ).RadianToDegree();
				shown = spot;
			}
			else
			{
				var point = Point();
				point.Radius = radius;
				point.LinearAttenuation = Fading( light.FadeStart, light.FadeEnd, false ) / radius;
				shown = point;
			}
			shown.WorldPosition = at;
			shown.LightColor = new Color( colour.X, colour.Y, colour.Z );
			shown.Intensity = intensity;
		}
	}

	/// <summary>After the frame's: those not lit this frame switched off.</summary>
	public void End()
	{
		for ( int n = _pointsLit; n < _points.Count; n++ ) if ( _points[n].IsValid() ) _points[n].GameObject.Enabled = false;
		for ( int n = _spotsLit; n < _spots.Count; n++ ) if ( _spots[n].IsValid() ) _spots[n].GameObject.Enabled = false;
	}

	PointLight Point()
	{
		if ( _pointsLit == _points.Count || !_points[_pointsLit].IsValid() )
		{
			var light = Made( "effect point light" ).Components.Create<PointLight>();
			light.ConstantAttenuation = 0;
			light.Attenuation = 0;
			light.Shadows = false;
			if ( _pointsLit == _points.Count ) _points.Add( light );
			else _points[_pointsLit] = light;
		}
		var point = _points[_pointsLit++];
		point.GameObject.Enabled = true;
		return point;
	}

	SpotLight Spot()
	{
		if ( _spotsLit == _spots.Count || !_spots[_spotsLit].IsValid() )
		{
			var light = Made( "effect spot light" ).Components.Create<SpotLight>();
			light.Attenuation = 0;
			light.Shadows = false;
			if ( _spotsLit == _spots.Count ) _spots.Add( light );
			else _spots[_spotsLit] = light;
		}
		var spot = _spots[_spotsLit++];
		spot.GameObject.Enabled = true;
		return spot;
	}

	GameObject Made( string name )
	{
		var made = _scene.CreateObject();
		made.Name = name;
		made.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		return made;
	}

	/// <summary>
	/// The attenuation that comes closest to Guerrilla's straight fade from start to end, fitted by least squares over the distance
	/// (ours): a point's linear term × its radius (about 0.1 off against 0.5 for a light full to its end; 2.46 with the fade from the
	/// light itself, 2.0 from a tenth of the way, 1.4 from a quarter, 0.74 from half), or a spot's quadratic term × its radius², the
	/// only one its component sets (about 0.15 off; 7.6, 5.9, 3.9, 1.9).
	/// </summary>
	static float Fading( float start, float end, bool squared )
	{
		float left = 1 - (end > 0 ? Math.Clamp( start / end, 0, 0.95f ) : 0);
		return squared ? 7.6f * MathF.Pow( left, 2.2f ) : 2.46f * MathF.Pow( left, 1.9f );
	}

	/// <summary>Takes them all away.</summary>
	public void Clear()
	{
		foreach ( var light in _points ) if ( light.IsValid() ) light.GameObject.Destroy();
		foreach ( var light in _spots ) if ( light.IsValid() ) light.GameObject.Destroy();
		_points.Clear();
		_spots.Clear();
	}
}
