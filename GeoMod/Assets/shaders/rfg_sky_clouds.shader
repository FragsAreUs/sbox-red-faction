// rfg_sky_clouds: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's clouds and far mountains over its sky, as WorldSky.cs draws them just after the sky: the parts of skybox.vpp_pc's
// skybox_clouds (mount://rfg/meshes/skybox_clouds.sky), each as Guerrilla's own shader draws it: the clouds overhead as
// rfg-skybox-clouds-2_s, those along the horizon as rfg-skybox-clouds_s, the backdrop of far mountains as rfg-skybox-matte_s (all three
// read from Guerrilla's misc.vpp_pc, .fxo_d3d10). Their points are directions from the eye, put far off; each pixel is kept only where
// nothing was drawn before the sky (the view's depth there is the far plane's), as Guerrilla draws them at its far plane.
// Directions are Guerrilla's (x east, y up, z north) inside.

// HEADER: Description = "Red Faction: Guerrilla clouds and far mountains";

#include "sbox/pass.slangh"

Mode( Forward );

#include "sbox/system.slangh"
#include "sbox/shading.slangh"
#include "sbox/math.slangh"

struct VS_INPUT
{
	// The model's point, round the eye (Guerrilla's metres and axes)
	float3 vPoint : POSITION < Semantic( PosXyz ); >;
	float4 vNormal : TEXCOORD0 < Semantic( None ); >;
	float2 vUv : TEXCOORD1 < Semantic( None ); >;
};

struct PS_INPUT
{
	float3 vNormal : TEXCOORD0;
	// The way from the middle of the sky (skybox_position) to the point, and the fog there
	float4 vLook : TEXCOORD1;
	// Where the two textures are read
	float4 vLayers : TEXCOORD2;

	float4 vPositionPs : SV_Position;
};

// 0 the clouds overhead, 1 those along the horizon, 2 the backdrop
float g_flRfgSkyKind < Attribute( "RfgSkyKind" ); Default( 0 ); >;
// How far off the points are put, in inches (WorldSky.cs: well inside the far clip)
float g_flRfgSkyDistance < Attribute( "RfgSkyDistance" ); Default( 10000 ); >;
// Cloud_U_Offset: layers 0-1's and 2-3's drift
float2 g_vRfgSkyDrift < Attribute( "RfgSkyDrift" ); Default2( 0, 0 ); >;
// Scale: the far clip ÷ the part's half-width, the fog scale ÷ its half-height, the far clip ÷ its half-depth, its half-height; and
// Offset: the fog offset, less the eye's height when the haze follows the camera (object_skybox_update_render_all RM 0xA6BC00)
float4 g_vRfgSkyFogScale < Attribute( "RfgSkyFogScale" ); Default4( 1, 1, 1, 0 ); >;
float g_flRfgSkyFogOffset < Attribute( "RfgSkyFogOffset" ); Default( 0 ); >;
// The haze, as on the world (see rfg_surface): Fog_dist, Fog_color
float4 g_vRfgFogDist < Attribute( "RfgFogDist" ); Default4( 0, 0, 0, 0 ); >;
float3 g_vRfgFogColor < Attribute( "RfgFogColor" ); Default3( 0, 0, 0 ); >;

float3 FromGame( float3 v ) { return float3( v.z, -v.x, v.y ); }

[shader( "vertex" )] PS_INPUT MainVs( const VS_INPUT i )
{
	PS_INPUT o;
	float3 look = normalize( i.vPoint );
	o.vPositionPs = Position3WsToPs( g_vCameraPositionWs.xyz + FromGame( look ) * g_flRfgSkyDistance );
	o.vNormal = i.vNormal.xyz;

	// The fog, as the three vertex shaders work it out: the point stretched by Scale, raised by Offset, fogged as the world is there
	float3 at = float3( i.vPoint.x, i.vPoint.y + g_vRfgSkyFogScale.w, i.vPoint.z ) * g_vRfgSkyFogScale.xyz;
	at.y += g_flRfgSkyFogOffset;
	float kh = at.y * g_vRfgFogDist.x;
	float term = abs( at.y ) > 0.01 ? (1 - exp2( kh * -1.442695 )) / kh : 1;
	o.vLook = float4( look, 1 - min( exp2( -(term * length( at ) * g_vRfgFogDist.y - g_vRfgFogDist.w) ), 1 ) );

	if ( g_flRfgSkyKind < 0.5 )
	{
		// rfg-skybox-clouds-2_s: each pair of layers turned about the top of the dome by its offset (half a turn an offset of 1), tiled
		// 4 and 4.5 times
		float2 c = float2( i.vUv.x - 0.5, i.vUv.y + 0.5 );
		float s01, c01, s23, c23;
		sincos( -3.14159 * g_vRfgSkyDrift.x, s01, c01 );
		sincos( -3.14159 * g_vRfgSkyDrift.y, s23, c23 );
		o.vLayers.xy = (float2( c.x * c01 - c.y * s01, c.y * c01 + c.x * s01 ) + 0.5) * 4.0;
		o.vLayers.zw = (float2( c.x * c23 - c.y * s23, c.y * c23 + c.x * s23 ) + 0.5) * 4.5;
	}
	else if ( g_flRfgSkyKind < 1.5 )
	{
		// rfg-skybox-clouds_s: slid round the horizon
		o.vLayers = float4( i.vUv.x + g_vRfgSkyDrift.x, i.vUv.y, i.vUv.x + g_vRfgSkyDrift.y, i.vUv.y );
	}
	// rfg-skybox-matte_s: as they are
	else o.vLayers = i.vUv.xyxy;
	return o;
}

RenderState( CullMode, NONE );
RenderState( DepthWriteEnable, false );
// Tested against the view's depth in the pixel shader instead
RenderState( DepthEnable, false );
// Their colour comes out already times their cover (alpha), laid over the sky
RenderState( BlendEnable, true );
RenderState( SrcBlend, ONE );
RenderState( DstBlend, INV_SRC_ALPHA );

BoolAttribute( translucent, true );

// The view's depth, copied by WorldSky.cs before the clouds are drawn
Texture2D g_tRfgSceneDepth < Attribute( "RfgSceneDepth" ); SrgbRead( false ); >;

// Layer01_map and Layer23_map (the backdrop's Diffuse_map is the first), as sRGB colour (Guerrilla's are)
Texture2D g_tLayers01 < Attribute( "RfgSkyLayers01" ); SrgbRead( true ); Filter( MIN_MAG_MIP_LINEAR ); >;
Texture2D g_tLayers23 < Attribute( "RfgSkyLayers23" ); SrgbRead( true ); Filter( MIN_MAG_MIP_LINEAR ); >;
SamplerState g_sWrapped < Filter( MIN_MAG_MIP_LINEAR ); AddressU( WRAP ); AddressV( WRAP ); >;

// TOD_Light_Dir
float3 g_vRfgSkyLight < Attribute( "RfgSkyLight" ); Default3( 0, 1, 0 ); >;
// The clouds: TOD_Light_Color_Front and _Rear. The backdrop: Mountain_color_front and _back
float3 g_vRfgSkyFront < Attribute( "RfgSkyFront" ); Default3( 1, 1, 1 ); >;
float3 g_vRfgSkyRear < Attribute( "RfgSkyRear" ); Default3( 1, 1, 1 ); >;
// The clouds: Layer_strengths. The backdrop: Mountain_fog_color and Mountain_fog_density
float4 g_vRfgSkyStrengths < Attribute( "RfgSkyStrengths" ); Default4( 1, 1, 0, 0 ); >;
// Cloud_Fade_Height, Cloud_Full_Height, Rimlight_scale, Rimlight_power
float4 g_vRfgSkyShape < Attribute( "RfgSkyShape" ); Default4( 0, 1, 0, 0 ); >;
// The backdrop's Diffuse_Color
float3 g_vRfgSkyDiffuse < Attribute( "RfgSkyDiffuse" ); Default3( 1, 1, 1 ); >;

struct PS_OUTPUT
{
	float4 vColor : SV_Target0;
};

float4 Clouds( PS_INPUT i, float3 look )
{
	float4 layers01 = g_tLayers01.Sample( g_sWrapped, i.vLayers.xy );
	float4 layers23 = g_tLayers23.Sample( g_sWrapped, i.vLayers.zw );
	float fade = saturate( (clamp( look.y, -1, 1 ) - g_vRfgSkyShape.x) / (g_vRfgSkyShape.y - g_vRfgSkyShape.x) );
	// Each layer's cover (green and alpha), and how much of what is behind it shows through
	float4 cover = float4( layers01.g, layers01.a, layers23.g, layers23.a ) * g_vRfgSkyStrengths;
	float4 through = 1 - cover * fade;
	float covered = 1 - through.x * through.y * through.z * through.w;
	// Their light (red and blue), each layer over the ones before
	float light = layers01.r * through.y + cover.y * fade * layers01.b;
	light = through.z * light + cover.z * fade * layers23.r;
	light = saturate( through.w * light + cover.w * fade * layers23.b );
	// Front or rear light by which way the cloud faces the light; a rim where it is thin, toward the light
	float3 lit = lerp( g_vRfgSkyFront, g_vRfgSkyRear, dot( normalize( i.vNormal ), g_vRfgSkyLight ) * 0.5 + 0.5 );
	float rim = min( exp2( -covered * g_vRfgSkyShape.w ), 1 );
	lit += g_vRfgSkyFront * g_vRfgSkyShape.z * rim * pow( saturate( dot( look, g_vRfgSkyLight ) ), 30 );
	// No ambient: Guerrilla's V_ambient_render here is RL_skybox_ambient, which nothing sets
	float3 color = lerp( light * lit, g_vRfgFogColor, i.vLook.w );
	float alpha = covered * covered;
	return min( float4( color * alpha, alpha ), 32 );
}

float4 Backdrop( PS_INPUT i )
{
	float4 picture = g_tLayers01.Sample( g_sWrapped, i.vLayers.xy );
	float3 mountain = lerp( g_vRfgSkyRear, g_vRfgSkyFront, dot( normalize( i.vNormal ), normalize( g_vRfgSkyLight ) ) * 0.5 + 0.5 );
	float3 color = lerp( picture.rgb * g_vRfgSkyDiffuse, g_vRfgSkyStrengths.rgb, g_vRfgSkyStrengths.a ) * mountain;
	color = lerp( color, g_vRfgFogColor, i.vLook.w );
	return min( float4( color * picture.a, picture.a ), 32 );
}

[shader( "pixel" )] PS_OUTPUT MainPs( PS_INPUT i )
{
	PS_OUTPUT o;
	// Only over the sky: where the view's depth is still the far plane's (0; 1 is the nearest)
	float depth = g_tRfgSceneDepth.Load( int3( i.vPositionPs.xy, 0 ) ).r;
	clip( 0.000001 - RemapValClamped( depth, g_flViewportMinZ, g_flViewportMaxZ, 0.0, 1.0 ) );
	float3 look = normalize( i.vLook.xyz );
	o.vColor = g_flRfgSkyKind > 1.5 ? Backdrop( i ) : Clouds( i, look );
	return o;
}
