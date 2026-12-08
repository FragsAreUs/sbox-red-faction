// rfg_effect_mesh: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's effect meshes (a force field's sheet, a lamp's light cone, a comm tower's light rings) as EffectDrawer.Meshes.cs draws them:
// their triangles made on the CPU in world space, each pixel as Guerrilla's own shader for it works it out (read from its .fxo_d3d10, the
// colour pass, as below), then through Guerrilla's tone curve, into the particles' buffer after the picture's tone mapping
// (EffectDrawer.Picture.cs). As rfg_particle, each pixel is tested against a copy of the view's depth.
// Tint_color's w is the mesh's opacity key: rfg-vfx-mask-scroll-a/b read it as their clock (their opacity keys run from 0 to 1, or 10, over the
// effect's loop), the light cone and glow2 as their fade.

// HEADER: Description = "Red Faction: Guerrilla effect meshes";

#include "sbox/pass.slangh"

Mode( Forward );

#include "sbox/system.slangh"
#include "sbox/shading.slangh"
#include "sbox/math.slangh"

struct VS_INPUT
{
	float3 vPositionWs : POSITION < Semantic( PosXyz ); >;
	// The first UV set, the second
	float4 vUvs : TEXCOORD0 < Semantic( None ); >;
	// The third UV set; z: Tint_color's w (the mesh's opacity key)
	float4 vUv3 : TEXCOORD1 < Semantic( None ); >;
	// The normal in the world
	float4 vNormalWs : TEXCOORD2 < Semantic( None ); >;
	// Tint_color's red, green, blue: the effect's tint
	float4 vTint : TEXCOORD3 < Semantic( None ); >;
};

struct PS_INPUT
{
	float4 vUvs : TEXCOORD0;
	float4 vUv3 : TEXCOORD1;
	float4 vNormalWs : TEXCOORD2;
	float4 vTint : TEXCOORD3;
	float3 vPositionWs : TEXCOORD4;

	float4 vPositionPs : SV_Position;
};

[shader( "vertex" )] PS_INPUT MainVs( const VS_INPUT i )
{
	PS_INPUT o;
	o.vPositionPs.xyzw = Position3WsToPs( i.vPositionWs.xyz );
	o.vPositionWs = i.vPositionWs;
	o.vUvs = i.vUvs;
	o.vUv3 = i.vUv3;
	o.vNormalWs = i.vNormalWs;
	o.vTint = i.vTint;
	return o;
}

// One side only, as Guerrilla draws them: its force fields are two copies facing each way (terr01_05_04's two gp_edf_forcefield_a at one
// place, yawed 25 and 205 degrees) and its light cone mesh has its quad twice, facing each way
RenderState( CullMode, BACK );
RenderState( DepthWriteEnable, false );
// Tested against the scene's depth in the pixel shader instead
RenderState( DepthEnable, false );
// Premultiplied, as the particles in the same buffer: laid over by its alpha, or added (alpha 0)
RenderState( BlendEnable, true );
RenderState( SrcBlend, ONE );
RenderState( DstBlend, INV_SRC_ALPHA );
RenderState( SrcBlendAlpha, ONE );
RenderState( DstBlendAlpha, INV_SRC_ALPHA );

BoolAttribute( translucent, true );

// The view's depth, copied by EffectDrawer.Picture.cs before the particles are drawn
Texture2D g_tRfgSceneDepth < Attribute( "RfgSceneDepth" ); SrgbRead( false ); >;

// How far from the eye the scene is at this pixel, in inches (as rfg_particle)
float SceneDistance( float2 screenPosition )
{
	float depth = g_tRfgSceneDepth.Load( int3( screenPosition, 0 ) ).r;
	if ( depth > 0.99 ) depth = RemapValClamped( depth, 0.99, 1.0, g_flViewportMinZ, g_flViewportMaxZ );
	float3 ray = float3( screenPosition * g_vInvViewportSize, RemapValClamped( depth, g_flViewportMinZ, g_flViewportMaxZ, 0.0, 1.0 ) );
	ray.y = 1.0 - ray.y;
	ray.xy = 2.0 * ray.xy - 1.0;
	float4 world = mul( g_matProjectionToWorld, float4( ray, 1.0 ) );
	return length( world.xyz / max( world.w, 1e-10 ) );
}

// Diffuse_Map: the colour (RfgMeshMap), or a mask-scroll's bending map, read as numbers (RfgMeshBend); Diffuse_Map2: a mask-scroll's colour
Texture2D g_tMap < Attribute( "RfgMeshMap" ); SrgbRead( true ); >;
Texture2D g_tBend < Attribute( "RfgMeshBend" ); SrgbRead( false ); >;
Texture2D g_tMap2 < Attribute( "RfgMeshMap2" ); SrgbRead( true ); >;
SamplerState g_sWrap < Filter( MIN_MAG_MIP_LINEAR ); AddressU( WRAP ); AddressV( WRAP ); >;

// 0 rfg-vfx-mask-scroll-a, 1 rfg-vfx-mask-scroll-b, 2 rfg-vfx-light-cone, 3 rfg-vfx-glow2
float g_flRfgMeshKind < Attribute( "RfgMeshKind" ); Default( 0 ); >;
float4 g_vDiffuseColor < Attribute( "RfgMeshDiffuse" ); Default4( 1, 1, 1, 1 ); >;
float4 g_vDiffuseColor2 < Attribute( "RfgMeshDiffuse2" ); Default4( 1, 1, 1, 1 ); >;
// Self_Illumination, Diffuse_Scroll_Speed_U, Diffuse_Scroll_Speed_V, Diffuse_Map_Luminosity
float4 g_vRfgMeshValues < Attribute( "RfgMeshValues" ); Default4( 1, 0, 0, 1 ); >;
// Diffuse_Alpha, the lamps' on/off by the time of day (Time's w), whether it is added, Guerrilla's exposure
float4 g_vRfgMeshMore < Attribute( "RfgMeshMore" ); Default4( 1, 1, 0, 0.6 ); >;
float g_flRfgParticleBrightness < Attribute( "RfgParticleBrightness" ); Default( 1 ); >;

// The haze, as on the world (see rfg_surface)
float4 g_vRfgFogDist < Attribute( "RfgFogDist" ); Default4( 0, 0, 0, 0 ); >;
float3 g_vRfgFogColor < Attribute( "RfgFogColor" ); Default3( 0, 0, 0 ); >;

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

// rfg-vfx-mask-scroll-a and -b (pass 2): a bending map scrolled by the clock moves where a colour map is read, twice; their colours and
// alphas mixed, pulsing 0.7 to 1 with sin(250 × the clock), × 100 × Self_Illumination. b reads the colour by its second UV set, scrolled
// too, its second look the other way, and fades by its third set's v.
float4 MaskScroll( PS_INPUT i, bool b, float fog )
{
	float clock = i.vUv3.z;
	float2 speed = g_vRfgMeshValues.yz * clock;
	float4 bendTexel = g_tBend.Sample( g_sWrap, i.vUvs.xy + speed );
	float3 bend = float3( bendTexel.b, bendTexel.g, bendTexel.r ) * 2 - 1;
	float4 first = g_tMap2.Sample( g_sWrap, (b ? i.vUvs.zw + speed : i.vUv3.xy) - bend.xy );
	float2 second = (b ? i.vUvs.xy : i.vUvs.zw) + bend.zy * 0.1 + clock * (b ? float2( 0, 2 ) : float2( 2, 0 ));
	float4 secondTexel = g_tMap2.Sample( g_sWrap, second ) * g_vDiffuseColor;
	float4 tinted = first * g_vDiffuseColor;
	float pulse = (sin( 250 * clock ) + 1) * 0.15 + 0.7;
	float a1 = tinted.a * pulse, a2 = secondTexel.a * pulse;
	float alpha = (a1 + a2 + a1 * a2) * bendTexel.a * (b ? saturate( i.vUv3.y ) : 1);
	float3 color = first.rgb * g_vDiffuseColor.rgb + secondTexel.rgb + tinted.rgb * secondTexel.rgb * 5;
	color *= g_vRfgMeshValues.x * 100;
	return float4( lerp( color, g_vRfgFogColor, fog ), alpha );
}

[shader( "pixel" )] PS_OUTPUT MainPs( PS_INPUT i )
{
	PS_OUTPUT o;
	clip( SceneDistance( i.vPositionPs.xy ) - distance( i.vPositionWs, g_vCameraPositionWs.xyz ) + 0.5 );
	float fog = RfgFog( i.vPositionWs );
	float4 result;
	int kind = (int)g_flRfgMeshKind;
	if ( kind <= 1 ) result = MaskScroll( i, kind == 1, fog );
	else if ( kind == 2 )
	{
		// rfg-vfx-light-cone: brightest facing the eye, only while the lamps are on; nothing of the haze's colour (it is added)
		float3 toEye = normalize( g_vCameraPositionWs.xyz - i.vPositionWs );
		float facing = saturate( dot( toEye, normalize( i.vNormalWs.xyz ) ) );
		float3 color = g_tMap.Sample( g_sWrap, i.vUvs.xy ).rgb * g_vDiffuseColor.rgb * (g_vRfgMeshMore.y * g_vRfgMeshValues.w) * facing * 10 * (1 - fog);
		result = float4( color, 1 ) * float4( i.vTint.rgb, i.vUv3.z );
	}
	else
	{
		// rfg-vfx-glow2: its colour from Diffuse_Color to Diffuse_Color2 as it fades in, × 10 × Self_Illumination
		float4 texel = g_tMap.Sample( g_sWrap, i.vUvs.xy );
		float fade = i.vUv3.z * g_vRfgMeshMore.x;
		float3 color = texel.rgb * lerp( g_vDiffuseColor.rgb, g_vDiffuseColor2.rgb, fade ) * 10 * g_vRfgMeshValues.x;
		result = float4( lerp( color, g_vRfgFogColor, fog ), texel.a * fade ) * float4( i.vTint.rgb, i.vUv3.z );
	}
	// Guerrilla's picture: its tone curve, 1 - e^(-exposure × colour), taken of what it adds to what is behind (its colour × its alpha), as
	// Guerrilla's is of the blended sum: curved first, its bright blue (Self_Illumination × 100 × Diffuse_Color: 3.4, 2.3, 27 a force
	// field's) came out white
	float alpha = saturate( result.a );
	float3 light = (1 - exp( -g_vRfgMeshMore.w * max( result.rgb, 0 ) * alpha )) * g_flRfgParticleBrightness;
	bool added = g_vRfgMeshMore.z > 0.5;
	o.vColor = float4( saturate( light ), added ? 0 : alpha );
	return o;
}
