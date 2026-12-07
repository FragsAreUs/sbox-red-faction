// rfg_particle: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's effect particles as EffectDrawer.cs draws them: a square each, made on the CPU in world space, its texture's colour × the
// particle's, laid over what is behind it (by its alpha) or added to it (as many times as its additive value says), and hazed as the world is.
// They are drawn into a buffer of their own after the picture's tone mapping, as Guerrilla's (EffectDrawer.Picture.cs), where the depth
// buffer isn't bound: each pixel is tested here against a copy of the view's depth taken just before them (the depth chain there may be
// another view's).

// HEADER: Description = "Red Faction: Guerrilla effect particles";

#include "sbox/pass.slangh"

Mode( Forward );

#include "sbox/system.slangh"
#include "sbox/shading.slangh"
#include "sbox/math.slangh"

struct VS_INPUT
{
	float3 vPositionWs : POSITION < Semantic( PosXyz ); >;
	// Where on the texture
	float2 vUv : TEXCOORD0 < Semantic( None ); >;
	// The particle's colour and alpha, which may be over 1
	float4 vColor : TEXCOORD1 < Semantic( None ); >;
	// x: how much it is added (0 laid over by its alpha, 1 added), y: how many times as bright, z: its texture's saturation (0 grey, 1 as it is)
	float4 vBlend : TEXCOORD2 < Semantic( None ); >;
};

struct PS_INPUT
{
	float2 vUv : TEXCOORD0;
	float4 vColor : TEXCOORD1;
	float4 vBlend : TEXCOORD2;
	float3 vPositionWs : TEXCOORD3;

	float4 vPositionPs : SV_Position;
};

[shader( "vertex" )] PS_INPUT MainVs( const VS_INPUT i )
{
	PS_INPUT o;
	o.vPositionPs.xyzw = Position3WsToPs( i.vPositionWs.xyz );
	o.vPositionWs = i.vPositionWs;
	o.vUv = i.vUv;
	o.vColor = i.vColor;
	o.vBlend = i.vBlend;
	return o;
}

RenderState( CullMode, NONE );
RenderState( DepthWriteEnable, false );
// Tested against the scene's depth in the pixel shader instead
RenderState( DepthEnable, false );
// Premultiplied, as Guerrilla's editor's player blends: what is behind is kept by 1 - alpha x (1 - added), the colour added x alpha x brightness
RenderState( BlendEnable, true );
RenderState( SrcBlend, ONE );
RenderState( DstBlend, INV_SRC_ALPHA );
// And how much they cover kept the same way in alpha, for the glow's buffer
RenderState( SrcBlendAlpha, ONE );
RenderState( DstBlendAlpha, INV_SRC_ALPHA );

BoolAttribute( translucent, true );

// The view's depth, copied by EffectDrawer.Picture.cs before the particles are drawn
Texture2D g_tRfgSceneDepth < Attribute( "RfgSceneDepth" ); SrgbRead( false ); >;

// How far from the eye the scene is at this pixel, in inches (as Depth::GetWorldPosition, from our own copy of the depth)
float SceneDistance( float2 screenPosition )
{
	float depth = g_tRfgSceneDepth.Load( int3( screenPosition, 0 ) ).r;
	// Viewmodels draw in the nearest 1% (as Depth::Get)
	if ( depth > 0.99 ) depth = RemapValClamped( depth, 0.99, 1.0, g_flViewportMinZ, g_flViewportMaxZ );
	float3 ray = float3( screenPosition * g_vInvViewportSize, RemapValClamped( depth, g_flViewportMinZ, g_flViewportMaxZ, 0.0, 1.0 ) );
	ray.y = 1.0 - ray.y;
	ray.xy = 2.0 * ray.xy - 1.0;
	float4 world = mul( g_matProjectionToWorld, float4( ray, 1.0 ) );
	return length( world.xyz / max( world.w, 1e-10 ) );
}

Texture2D g_tParticle < Attribute( "RfgParticleTexture" ); SrgbRead( true ); Filter( MIN_MAG_MIP_LINEAR ); >;
SamplerState g_sParticle < Filter( MIN_MAG_MIP_LINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;

// The haze, as on the world (see rfg_surface)
float4 g_vRfgFogDist < Attribute( "RfgFogDist" ); Default4( 0, 0, 0, 0 ); >;
float3 g_vRfgFogColor < Attribute( "RfgFogColor" ); Default3( 0, 0, 0 ); >;
// 1 as Guerrilla's (EffectDrawer.cs): its particles are added after its tone mapping (rl_hdr pass 19), as they are here
float g_flRfgParticleBrightness < Attribute( "RfgParticleBrightness" ); Default( 1 ); >;

float RfgFog( float3 positionWs )
{
	float3 d = (positionWs - g_vCameraPositionWs.xyz) / 39.37;  // metres; z is up
	float kd = g_vRfgFogDist.x * d.z;
	float term = abs( d.z ) <= 0.01 || abs( kd ) < 0.0001 ? 1 : (1 - exp( -kd )) / kd;
	return 1 - min( exp2( -(term * length( d ) * g_vRfgFogDist.y - g_vRfgFogDist.w) ), 1 );
}

struct PS_OUTPUT
{
	float4 vColor : SV_Target0;
};

[shader( "pixel" )] PS_OUTPUT MainPs( PS_INPUT i )
{
	PS_OUTPUT o;
	// Hidden where the world is nearer, along the same ray from the eye (a little leeway, in inches: ours)
	clip( SceneDistance( i.vPositionPs.xy ) - distance( i.vPositionWs, g_vCameraPositionWs.xyz ) + 0.5 );
	float4 texel = g_tParticle.Sample( g_sParticle, i.vUv );
	// As Guerrilla's (rl_particle_standard_billboard, its pixel shader): the texture saturated by itself, past 1 more vivid, below 0 none
	// left, then times the particle's colour (into which the emitter's colour matrix is baked)
	float3 tex = lerp( dot( texel.rgb, float3( 0.3, 0.59, 0.11 ) ).xxx, texel.rgb, i.vBlend.z );
	float3 color = max( tex, 0 ) * i.vColor.rgb;
	float alpha = saturate( texel.a * i.vColor.a );
	// Below 0 it keeps less of what is behind than its alpha says, laid over taken on past added: a guess, Guerrilla's own blend for it is not read
	float added = min( i.vBlend.x, 1 );
	float fog = RfgFog( i.vPositionWs );
	// What is laid over is hazed like the world; what is added the haze takes away
	float3 light = color * g_flRfgParticleBrightness * max( i.vBlend.y, 1 ) * alpha * (1 - fog);
	float3 haze = g_vRfgFogColor * fog * alpha * (1 - added);
	// What it gives, times its alpha, clamped to 0-1 as Guerrilla's (mul_sat)
	o.vColor = float4( saturate( light + haze ), saturate( alpha * (1 - added) ) );
	return o;
}
