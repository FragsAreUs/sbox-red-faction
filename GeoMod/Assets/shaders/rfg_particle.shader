// rfg_particle: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's effect particles as EffectDrawer.cs draws them: a square each, made on the CPU in world space, its texture's colour × the
// particle's, laid over what is behind it (by its alpha) or added to it (as many times as its additive value says), and hazed as the world is.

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
	// x: how much it is added (0 laid over by its alpha, 1 added), y: how many times as bright, z: its saturation (0 grey)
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
RenderState( DepthEnable, true );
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
// The colours are the screen's, the world's lit: times the sky's brightness (EffectDrawer.cs)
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
	float3 color = texel.rgb * i.vColor.rgb;
	color = lerp( dot( color, float3( 0.3, 0.59, 0.11 ) ).xxx, color, saturate( i.vBlend.z ) );
	float alpha = saturate( texel.a * i.vColor.a );
	// Below 0 it keeps less of what is behind than its alpha says, laid over taken on past added: a guess, Guerrilla's own blend for it is not read
	float added = min( i.vBlend.x, 1 );
	float fog = RfgFog( i.vPositionWs );
	// What is laid over is hazed like the world; what is added the haze takes away
	float3 light = max( color, 0 ) * g_flRfgParticleBrightness * alpha * max( i.vBlend.y, 1 ) * (1 - fog);
	float3 haze = g_vRfgFogColor * fog * alpha * (1 - added);
	o.vColor = float4( light + haze, saturate( alpha * (1 - added) ) );
	return o;
}
