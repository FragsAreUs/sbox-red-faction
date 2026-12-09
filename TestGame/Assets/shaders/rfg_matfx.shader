// rfg_matfx: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's material effects' coloured layers (matfx.xtbl), drawn by MaterialEffects.cs on a copy of a model over itself, added as Guerrilla's
// RLPAM_ALPHA_ADDITIVE layers are (colour × alpha). Each kind is the maths of Guerrilla's own shader for it, read from its .fxo_kg
// (side-session note material-effects-re.md): 0 rfg-mp-animated, 1 rfg-vfx-heal, 2 rfg-vfx-item-glint, 3 rfg-vfx-nano-damage,
// 4 rfg-vfx-repair-dissolve's edge. Guerrilla draws them at the model's own depth (RLPZM_READ_EQUAL); this copy is the same model, posed the same.
// Ours: what each adds (colour × alpha), in Guerrilla's high numbers (to 100), goes through its tone curve (1 - e^(-0.6 x)) on its brightest
// channel, its hue kept, before it is added: Guerrilla adds it, then curves the frame.

// HEADER: Description = "Red Faction: Guerrilla material effects";

#include "sbox/pass.slangh"

Mode( Forward );
#include "common/features.hlsl"

#define CUSTOM_MATERIAL_INPUTS
#include "common/shared.hlsl"

struct VertexInput
{
	#include "common/vertexinput.hlsl"
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
};

#if ( PROGRAM == VFX_PROGRAM_VS )
#include "common/vertex.hlsl"

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput o = ProcessVertex( v );
	// Ours: drawn a little nearer the eye than the model, instead of at its very depth. A copy posed bone by bone (MatfxBones) lands within a
	// rounding error of it, which an equal depth fails on all but what writes none (glass)
	float3 toEye = g_vCameraPositionWs.xyz - (o.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz);
	float away = length( toEye );
	o.vPositionWithOffsetWs.xyz += toEye / max( away, 0.001 ) * min( 0.05 + 0.001 * away, 2 );
	o.vPositionPs = Position3WsToPs( o.vPositionWithOffsetWs.xyz );
	return FinalizeVertex( o );
}

#endif // VS

#if ( PROGRAM == VFX_PROGRAM_PS )
#include "common/pixel.hlsl"

RenderState( BlendEnable, true );
RenderState( SrcBlend, SRC_ALPHA );
RenderState( DstBlend, ONE );
RenderState( SrcBlendAlpha, ZERO );
RenderState( DstBlendAlpha, ONE );
RenderState( DepthWriteEnable, false );
BoolAttribute( translucent, true );

SamplerState g_sWrap < Filter( MIN_MAG_MIP_LINEAR ); AddressU( WRAP ); AddressV( WRAP ); >;

// FringeMap, Diffuse_Map, Distort_Map or Alpha_Map; Diffuse_Map2
Texture2D g_tMatfxMap < Attribute( "MatfxMap" ); SrgbRead( false ); >;
Texture2D g_tMatfxMap2 < Attribute( "MatfxMap2" ); SrgbRead( true ); >;
float g_flMatfxKind < Attribute( "MatfxKind" ); Default( 0 ); >;
// Diffuse_Color, Sweep_Color_A or Glow_Color_1; Diffuse_Color2 or Sweep_Color_B
float4 g_vMatfxColorA < Attribute( "MatfxColorA" ); Default4( 1, 1, 1, 1 ); >;
float4 g_vMatfxColorB < Attribute( "MatfxColorB" ); Default4( 1, 1, 1, 1 ); >;
// mp-animated: Alpha_1, Alpha_2, illum_cycle; heal: illum_cycle; nano-damage and repair-dissolve: the map's tiling U, V, Edge_Glow_pct
float4 g_vMatfxValues < Attribute( "MatfxValues" ); Default4( 1, 1, 0, 0 ); >;
// mp-animated: Diffuse_Map2_TilingU, V, Diffuse_Map_OffsetU, V
float4 g_vMatfxValues2 < Attribute( "MatfxValues2" ); Default4( 1, 1, 0, 0 ); >;
// The instance's parameters (Guerrilla's instanceData): where it was struck, in the world (inches); w the effect's time, 1 to 0 counting down
float4 g_vMatfxInstance < Attribute( "MatfxInstance" ); Default4( 0, 0, 0, 1 ); >;

// The haze, as on the world (see rfg_surface)
float4 g_vRfgFogDist < Attribute( "RfgFogDist" ); Default4( 0, 0, 0, 0 ); >;

float RfgFog( float3 positionWs )
{
	float3 d = (positionWs - g_vCameraPositionWs.xyz) / 39.37;  // metres; z is up
	float kd = g_vRfgFogDist.x * d.z;
	float term = abs( d.z ) <= 0.01 || abs( kd ) < 0.0001 ? 1 : (1 - exp( -kd )) / kd;
	return 1 - min( exp2( -(term * length( d ) * g_vRfgFogDist.y - g_vRfgFogDist.w) ), 1 );
}

// Guerrilla's axes from s&box's: right, up, forward
float3 Game( float3 v )
{
	return float3( -v.y, v.z, v.x );
}

// rfg-mp-animated: a fresnel rim scrolled across the model, pulsing between its two colours and two rim widths
float4 Animated( float3 toEye, float3 normal )
{
	float3 V = Game( toEye ), N = Game( normal );
	float f = max( dot( V, N ), 0 );
	// Ours: the side axis as read, (0, -V.y, V.x) normalised and crossed back with V
	float3 side = normalize( cross( V, normalize( float3( 0, -V.y, V.x ) + float3( 0, 0, 1e-5 ) ) ) );
	float2 uv = float2( f * g_vMatfxValues2.x, (dot( side, N ) * 0.5 + 0.5) * g_vMatfxValues2.y ) + g_flTime * g_vMatfxValues2.zw;
	// Ours: its pulse's clock (Guerrilla's time.z, not read) is the seconds
	float pulse = (1 + cos( 2 * g_flTime / (g_vMatfxValues.z + 0.01) )) / 2;
	float rim = lerp( pow( 1 - f, g_vMatfxValues.x ), pow( 1 - f, g_vMatfxValues.y ), pulse );
	float4 t = g_tMatfxMap.Sample( g_sWrap, uv );
	float4 c = lerp( g_vMatfxColorA, g_vMatfxColorB, pulse );
	return float4( c.rgb * t.rgb, c.a * t.a * rim );
}

// rfg-vfx-heal: a noise mask, bent by two more looks at it, lighting a spectrum gradient whose row scrolls
float4 Heal( float2 uv )
{
	float2 a = float2( uv.x, uv.y + 0.05 * g_flTime );
	float2 b = float2( 1.5 * uv.y - 0.1 * g_flTime, uv.y );
	float2 c = float2( 2 * uv.x + 0.1 * g_flTime, uv.y + 0.1 * g_flTime );
	float2 d = 2 * (g_tMatfxMap.Sample( g_sWrap, b ).xy - 0.5) + 2 * (g_tMatfxMap.Sample( g_sWrap, c ).xy - 0.5);
	float m = g_tMatfxMap.Sample( g_sWrap, a + 0.1 * d ).z;
	return float4( 10 * m * g_tMatfxMap2.Sample( g_sWrap, float2( m, g_flTime * g_vMatfxValues.x ) ).rgb, 1 );
}

// rfg-vfx-item-glint: a thin bar of light sweeping across the screen left to right every 3.33 s
float4 Glint( float2 screen, float3 normal )
{
	float2 s = float2( 2 * screen.x, 2 - 2 * screen.y );
	float x = saturate( 0.5 * s.x );
	float t = g_flTime;
	float n = g_tMatfxMap.Sample( g_sWrap, float2( (0.5 * s.x + 0.15 * t) * 5, (0.5 * s.y + 0.15 * t) * 3 ) ).x;
	float d = frac( 0.3 * t ) - (x + 0.02 * normal.z + 0.02 * n);
	float a = pow( max( 1 - 2 * abs( d ), 0 ), 100 ), b = min( pow( max( 1 - 2 * d, 0 ), 200 ), 1 );
	float band = max( a - b, 0 );
	return float4( lerp( g_vMatfxColorA.rgb, g_vMatfxColorB.rgb, band * band ) * band, 1 );
}

// rfg-vfx-nano-damage: two thin shells of light spreading from where it was struck as the effect's time counts down
float4 Nano( float2 uv, float3 positionWs )
{
	float p = g_vMatfxInstance.w;
	float D = 0.5 * length( positionWs - g_vMatfxInstance.xyz ) / 39.37;
	// Its material names no Distort_Map: what Guerrilla binds then wasn't read; ours, as a missing one reads, 0
	float n = -1;
	float r = 2 * (1 - p) + 0.1 * n - D;
	float x = pow( min( abs( r ), 1 ), 50 );
	float band = min( 10 * min( x, 1 - x ), 1 );
	return float4( float3( 10, 8, 0 ) * band, band );
}

// rfg-vfx-repair-dissolve with an edge: what is still there by the noise map, the glow at its edge
float4 Dissolve( float2 uv )
{
	float p = g_vMatfxInstance.w, E = g_vMatfxValues.z;
	float2 tiled = uv * g_vMatfxValues.xy;
	float a = g_tMatfxMap.Sample( g_sWrap, tiled ).x;
	float b = g_tMatfxMap.Sample( g_sWrap, tiled + 0.1 * a ).x;
	// Only where the model is still drawn (the mask's E 0: b over 1 - (p + 0.1 a)), as Guerrilla's stencil
	clip( b - (1 - (p + 0.1 * a)) );
	float thr = (1 + E) - (p + 0.1 * a) * (1 + 2 * E);
	float w = saturate( (b - thr) / max( E, 1e-4 ) );
	return float4( (1 - w) * g_vMatfxColorA.rgb, w * g_vMatfxColorA.a );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float3 positionWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
	float3 normal = normalize( i.vNormalWs );
	float3 toEye = normalize( g_vCameraPositionWs.xyz - positionWs );
	float2 uv = i.vTextureCoords.xy;
	int kind = (int)g_flMatfxKind;
	float4 result;
	if ( kind == 0 ) result = Animated( toEye, normal );
	else if ( kind == 1 ) result = Heal( uv );
	else if ( kind == 2 ) result = Glint( i.vPositionSs.xy * g_vInvViewportSize, normal );
	else if ( kind == 3 ) result = Nano( uv, positionWs );
	else result = Dissolve( uv );
	// What Guerrilla adds, its colour times its alpha (a layer flagged 8), before the curve: it adds that and curves the sum. Ours: the curve on
	// its brightest channel, its hue kept
	float3 rgb = max( result.rgb, 0 ) * saturate( result.a );
	float peak = max( max( rgb.r, rgb.g ), max( rgb.b, 1e-5 ) );
	float3 color = rgb / peak * (1 - exp( -0.6 * peak )) * (1 - RfgFog( positionWs ));
	return float4( color, 1 );
}

#endif // PS
