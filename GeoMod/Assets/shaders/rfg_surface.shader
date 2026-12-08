// rfg_surface: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's building surfaces: its layers, tints and tilings as its own shaders mix them, lit by s&box's standard lighting
// (its specular power and strength become a roughness). The mount's SurfaceRules.cs sets the values.
// g_flKind: 0 standard (decals), 1 layered (metal, BRDF and blend: their layer, then a decal over it), 2 mirror glass,
// 3 see-through glass, 4 composite (a panel over its broken core, with holes), 5 clear coat.

// HEADER: Description = "Red Faction: Guerrilla building surface";

#include "sbox/pass.slangh"

Mode( Forward );
Mode( Depth, S_MODE_DEPTH );
#include "common/features.hlsl"
Feature( F_ALPHA_TEST, 0..1, "Transparency" );
Feature( F_TRANSLUCENT, 0..1, "Transparency" );

#define CUSTOM_MATERIAL_INPUTS
StaticCombo( S_RENDER_BACKFACES, F_RENDER_BACKFACES, Sys( ALL ) );
#include "common/shared.hlsl"

struct VertexInput
{
	#include "common/vertexinput.hlsl"
	float2 vTexCoord3 : TEXCOORD4 < Semantic( None ); >;
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
	float2 vTextureCoords3 : TEXCOORD14;
};

#if ( PROGRAM == VFX_PROGRAM_VS )
#define S_UV2 1
#include "common/vertex.hlsl"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput o = ProcessVertex( v );
	o.vTextureCoords3 = v.vTexCoord3;
	return FinalizeVertex( o );
}

#endif // VS

#if ( PROGRAM == VFX_PROGRAM_PS )
StaticCombo( S_ALPHA_TEST, F_ALPHA_TEST, Sys( ALL ) );
StaticCombo( S_TRANSLUCENT, F_TRANSLUCENT, Sys( ALL ) );
#include "common/pixel.hlsl"

SamplerState g_sWrap < Filter( ANISO ); AddressU( WRAP ); AddressV( WRAP ); >;

CreateInputTexture2D( ColorMap, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
CreateInputTexture2D( NormalMap, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.5, 0.5, 1, 1 ) );
CreateInputTexture2D( SpecularMap, Srgb, 8, "None", "_mask", ",0/,0/0", Default4( 0, 0, 0, 1 ) );
CreateInputTexture2D( LayerMap1, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 0, 0, 0, 0 ) );
CreateInputTexture2D( LayerMap2, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 0, 0, 0, 0 ) );
CreateInputTexture2D( MaskMap, Srgb, 8, "None", "_mask", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
Texture2D g_tColor < Channel( RGBA, Box( ColorMap ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tNormal < Channel( RGBA, Box( NormalMap ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tSpecular < Channel( RGBA, Box( SpecularMap ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tLayer1 < Channel( RGBA, Box( LayerMap1 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tLayer2 < Channel( RGBA, Box( LayerMap2 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tMask < Channel( RGBA, Box( MaskMap ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

float g_flKind < Default( 0 ); >;
float3 g_vTint < Default3( 1, 1, 1 ); >;
float4 g_vTiling < Default4( 1, 1, 1, 1 ); >;        // the colour map's, the normal map's
float4 g_vSpecular < Default4( 1, 1, 1, 100 ); >;    // Specular_Color × Specular_Alpha, Specular_Power
float4 g_vSpecularTiling < Default4( 1, 1, 0, 0 ); >;// the specular map's tiling; z 1: the colour map's alpha is the specular map
float4 g_vLayers < Default4( 0, 0, 1, 1 ); >;        // how much of layers 1 and 2 shows, the decal's tiling
float4 g_vShape < Default4( 1, 1, 0, 0 ); >;         // Normal_Map_Height, Decal_Map_1_Overlay, metalness, self-illumination
float g_flExposure < Default( 0 ); >;                // how much brighter the colours come out (0: as they are)
float3 g_vMaskSub < Default3( 0, 0, 0 ); >;          // composite: the mask's channels for the core and the panel, the panel's shift
float3 g_vMaskTop < Default3( 0, 0, 0 ); >;
float2 g_vMaskShift < Default2( 0, 0 ); >;
float4 g_vScroll < Default4( 0, 0, 0, 0 ); >;        // rfg-animated: how far a second UV0 and UV1 scroll
float4 g_vScroll2 < Default4( 0, 0, 0, 0 ); >;       // UV2's; illum_cycle; 1 for rfg-animated

// x from red × alpha (a DXT1 map's alpha is 1, the others' red is 1), y from green
float3 TangentNormal( float4 t )
{
	float x = (2 * t.r - 1) * (2 * t.a - 1), y = 2 * t.g - 1;
	float z = sqrt( max( 1 - x * x - y * y, 0 ) );
	return normalize( float3( g_vShape.x * x, g_vShape.x * y, g_vShape.x * (z - 1) + 1 ) );
}

// Guerrilla's tone curve: its dark colours come out brighter, its light ones stay under 1
float3 Exposed( float3 color )
{
	return g_flExposure > 0 ? 1 - exp( -g_flExposure * color ) : color;
}

float RoughnessOf( float power )
{
	return pow( 2.0 / (max( power, 0 ) + 2.0), 0.25 );
}

// Guerrilla's haze (rfg-nodecal_s and the rest): a fog thickest low down, set each frame by WorldLook.cs from the time of day.
// RfgFogDist: k (how fast it thins with height, per metre), its thickness at the eye, its thickness, how far it starts clear.
float4 g_vRfgFogDist < Attribute( "RfgFogDist" ); Default4( 0, 0, 0, 0 ); >;
// The time of day's ambient light (WorldLook.cs), which alone lights glass: rfg-glass_s.fxo_d3d10's colour pass takes its colour ×
// the ambient (by the facing, between the back ambient and the ambient) plus its shine, and no direct light
float3 g_vRfgAmbient < Attribute( "RfgAmbient" ); Default3( 0.3, 0.3, 0.3 ); >;
float3 g_vRfgFogColor < Attribute( "RfgFogColor" ); Default3( 0, 0, 0 ); >;

float3 RfgFogged( float3 color, float3 positionWs )
{
	float3 d = (positionWs - g_vCameraPositionWs.xyz) / 39.37;  // metres; z is up
	float kd = g_vRfgFogDist.x * d.z;
	float term = abs( d.z ) <= 0.01 || abs( kd ) < 0.0001 ? 1 : (1 - exp( -kd )) / kd;
	float fog = 1 - min( exp2( -(term * length( d ) * g_vRfgFogDist.y - g_vRfgFogDist.w) ), 1 );
	return lerp( color, g_vRfgFogColor, fog );
}

// Guerrilla's material effects' masks, as game code sets them: what of the model is still drawn, as their stencil layers do (rl_layered_material RM
// 0x526C40). RfgMask x: 1 rfg-vfx-repair-dissolve, 2 rfg-vfx-stealth-mask; y: the effect's time, 1 to 0; zw: the map's tiling. RfgMaskHeight:
// the stealth mask's line, in the world (inches up); RfgMaskMap: Alpha_Map or Diffuse_Map. Ours: the cut-out's reference, which wasn't read, 0.5.
float4 g_vRfgMask < Attribute( "RfgMask" ); Default4( 0, 0, 1, 1 ); >;
float g_flRfgMaskHeight < Attribute( "RfgMaskHeight" ); Default( 100000 ); >;
Texture2D g_tRfgMask < Attribute( "RfgMaskMap" ); SrgbRead( false ); >;

void RfgMasked( float2 uv, float3 positionWs )
{
	if ( g_vRfgMask.x < 0.5 ) return;
	if ( g_vRfgMask.x < 1.5 )
	{
		// rfg-vfx-repair-dissolve with no edge: drawn where its noise, looked at twice, is over 1 - (time + 0.1 of the first look)
		float2 tiled = uv * g_vRfgMask.zw;
		float a = g_tRfgMask.Sample( g_sWrap, tiled ).x;
		float b = g_tRfgMask.Sample( g_sWrap, tiled + 0.1 * a ).x;
		clip( b - (1 - (g_vRfgMask.y + 0.1 * a)) );
		return;
	}
	// rfg-vfx-stealth-mask: below its line solid, above only the glitch's brightest
	float above = positionWs.z > g_flRfgMaskHeight ? 1 : 0;
	clip( 0.48 * (2 * g_tRfgMask.Sample( g_sWrap, uv * 2 ).x - 1) + (1 - above) - 0.5 );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float2 uv0 = i.vTextureCoords.xy, uv1 = i.vTextureCoords.zw, uv2 = i.vTextureCoords3;
	RfgMasked( uv0, i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz );
	// rfg-animated scrolls its UV sets with the clock, in seconds (its vertex shader: + Time.x × the offsets)
	uv0 += g_vScroll.xy * g_flTime;
	uv1 += g_vScroll.zw * g_flTime;
	uv2 += g_vScroll2.xy * g_flTime;
	float4 color = g_tColor.Sample( g_sWrap, uv0 * g_vTiling.xy );
	float4 normal = g_tNormal.Sample( g_sWrap, uv0 * g_vTiling.zw );
	float3 specularMap = g_vSpecularTiling.z > 0.5 ? color.aaa : g_tSpecular.Sample( g_sWrap, uv0 * g_vSpecularTiling.xy ).rgb;

	float3 albedo = color.rgb * g_vTint;
	float opacity = color.a;
	float covered = 0;  // how much of the shine the layers hide
	float metalness = g_vShape.z;
	float roughness = RoughnessOf( g_vSpecular.w );
	float shine = saturate( dot( specularMap * g_vSpecular.rgb, float3( 0.3, 0.59, 0.11 ) ) );

	if ( g_flKind < 0.5 )
	{
		// Standard: Decal_Map_1 at UV1, Decal_Map_2 at UV2
		float4 d1 = g_tLayer1.Sample( g_sWrap, uv1 * g_vLayers.zw );
		float4 d2 = g_tLayer2.Sample( g_sWrap, uv2 );
		albedo = lerp( albedo, d1.rgb, d1.a * g_vLayers.x );
		albedo = lerp( albedo, d2.rgb, d2.a * g_vLayers.y );
	}
	else if ( g_flKind < 1.5 )
	{
		// Layered: Environment_Map (dirt, rust) at UV1, Decal_Map_1 at UV2; where both are, the layer over the decal by 1 - overlay
		float4 layer = g_tLayer1.Sample( g_sWrap, uv1 );
		float4 decal = g_tLayer2.Sample( g_sWrap, uv2 * g_vLayers.zw );
		float e = layer.a * g_vLayers.x, d = decal.a * g_vLayers.y;
		albedo = lerp( lerp( albedo, layer.rgb, e ), decal.rgb, d ) + d * e * (1 - g_vShape.y) * (layer.rgb - decal.rgb);
		covered = max( e, d );
	}
	else if ( g_flKind < 2.5 )
	{
		// Mirror glass: the frame layer at UV1 by its alpha; elsewhere a reflection the colour map tints
		float4 frame = g_tLayer1.Sample( g_sWrap, uv1 );
		albedo = lerp( color.rgb, Exposed( frame.rgb ), frame.a );
		metalness = 1 - frame.a;
		roughness = lerp( 0.08, 0.7, frame.a );
		shine = 1;
		opacity = 1;
	}
	else if ( g_flKind < 3.5 )
	{
		// See-through glass: the colour map's alpha is how much of the pane shows
		opacity = min( color.a, 1 );
	}
	else if ( g_flKind < 4.5 )
	{
		// Composite: the panel (layer 1, at the colour map's UV) over the core, by the mask at UV1; holes where neither is
		float sub = min( dot( g_tMask.Sample( g_sWrap, uv1 ).rgb, trunc( g_vMaskSub ) ), 1 );
		float top = min( dot( g_tMask.Sample( g_sWrap, uv1 + g_vMaskShift - 0.5 ).rgb, trunc( g_vMaskTop ) ), 1 );
		albedo = lerp( g_tLayer1.Sample( g_sWrap, uv0 * g_vTiling.xy ).rgb, albedo, top );
		opacity = min( sub + top, 1 );
		shine = 0;
	}
	else
	{
		// Clear coat: no colour map; the decal at UV1, the dirt layer at UV0 over it
		float4 decal = g_tLayer2.Sample( g_sWrap, uv1 * g_vLayers.zw );
		float4 layer = g_tLayer1.Sample( g_sWrap, uv0 );
		float e = layer.a * g_vLayers.x;
		albedo = lerp( lerp( g_vTint, decal.rgb, decal.a * g_vLayers.y ), layer.rgb, e );
		covered = e;
		opacity = 1;
	}

	shine *= 1 - covered;
	if ( g_flKind < 1.5 || g_flKind > 2.5 ) albedo = Exposed( albedo );  // not mirror glass

	Material m = Material::Init( i.vPositionWithOffsetWs.xyz, i.vPositionSs );
	// See-through glass: lit by the ambient light alone, as Guerrilla's (its shine kept)
	bool glass = g_flKind > 2.5 && g_flKind < 3.5;
	m.Albedo = glass ? 0 : albedo;
	m.Normal = Vec3TsToWsNormalized( TangentNormal( normal ), normalize( i.vNormalWs ), normalize( i.vTangentUWs ), normalize( i.vTangentVWs ) );
	m.GeometricNormal = i.vNormalWs;
	m.Roughness = lerp( 0.95, roughness, shine );
	m.Metalness = metalness * shine;
	// rfg-animated's light pulses: (1 + cos(2 t / (illum_cycle + 0.01))) / 2
	float pulse = g_vScroll2.w > 0.5 ? 0.5 * (1 + cos( 2 * g_flTime / (g_vScroll2.z + 0.01) )) : 1;
	m.Emission = glass ? albedo * g_vRfgAmbient : albedo * g_vShape.w * pulse;
	#if S_ALPHA_TEST || S_TRANSLUCENT
		m.Opacity = opacity;
	#endif
	m.WorldTangentU = i.vTangentUWs;
	m.WorldTangentV = i.vTangentVWs;
	m.LightmapUV = i.vLightmapUV;
	m.TextureCoords = uv0;
	float4 shaded = ShadingModelStandard::Shade( i, m );
	#if ( S_MODE_DEPTH == 0 )
		shaded.rgb = RfgFogged( shaded.rgb, i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz );
	#endif
	return shaded;
}

#endif // PS

