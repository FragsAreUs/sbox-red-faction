// rfg_corona: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's coronas as EffectDrawer.Coronas.cs draws them: rfg_particle.shader without the depth test, as Guerrilla draws its coronas
// (rl_corona: pass 0 draws, passes 1 and 2 are the visibility queries, which say how much of it is hidden instead). Each square is
// made on the CPU at the corona's distance, so it is hazed as the world there; all are added (Blend x 1).

// HEADER: Description = "Red Faction: Guerrilla coronas";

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
RenderState( DepthEnable, false );
// Premultiplied, as Guerrilla's editor's player blends: what is behind is kept by 1 - alpha x (1 - added), the colour added x alpha x brightness
RenderState( BlendEnable, true );
RenderState( SrcBlend, ONE );
RenderState( DstBlend, INV_SRC_ALPHA );

BoolAttribute( translucent, true );

Texture2D g_tParticle < Attribute( "RfgParticleTexture" ); SrgbRead( true ); Filter( MIN_MAG_MIP_LINEAR ); >;
SamplerState g_sParticle < Filter( MIN_MAG_MIP_LINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;

// The haze, as on the world (see rfg_surface)
float4 g_vRfgFogDist < Attribute( "RfgFogDist" ); Default4( 0, 0, 0, 0 ); >;
float3 g_vRfgFogColor < Attribute( "RfgFogColor" ); Default3( 0, 0, 0 ); >;
// 1 as Guerrilla's (EffectDrawer.cs): its particles are added after its tone mapping (rl_hdr pass 19), as the world's colours here already are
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
