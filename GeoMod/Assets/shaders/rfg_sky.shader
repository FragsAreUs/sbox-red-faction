// rfg_sky: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's sky as rfg-skybox_s draws its dome: colours from the west to the east and from the horizon up, set each frame
// by WorldLook.cs from the time of day; the dome hazed as Guerrilla hazes it; the sun's disc as its orbital is drawn.
// Directions are Guerrilla's (x east, y up, z north) inside.

// HEADER: Description = "Red Faction: Guerrilla sky";

#include "sbox/pass.slangh"

Mode( Forward );

#include "sbox/system.slangh"
#include "sbox/shading.slangh"
#include "sbox/math.slangh"
#include "sbox/sky.slangh"

struct VS_INPUT
{
	float4 vPositionOs : POSITION < Semantic( PosXyz ); >;
};

struct PS_INPUT
{
	float3 vSkyLookupInterpolant : TEXCOORD0;
	float3 vPositionWs : TEXCOORD1;

	float4 vPositionPs : SV_Position;
	property float4 vPositionSs { get { return vPositionPs; } }
};

#define IS_SPRITECARD 1
#include "sbox/lighting.slangh"

[shader( "vertex" )] PS_INPUT MainVs( const VS_INPUT i )
{
	PS_INPUT o;
	o.vSkyLookupInterpolant.xyz = ComputeSkyLookupInterpolant( i.vPositionOs.xyz, false );
	float flSkyboxScale = g_flNearPlane + g_flFarPlane;
	float3 vPositionWs = g_vCameraPositionWs.xyz + i.vPositionOs.xyz * flSkyboxScale;
	o.vPositionPs.xyzw = Position3WsToPs( vPositionWs.xyz );
	o.vPositionWs.xyz = vPositionWs;
	return o;
}

BoolAttribute( sky, true );

RenderState( CullMode, NONE );
RenderState( DepthWriteEnable, false );
RenderState( DepthEnable, true );
RenderState( DepthFunc, GREATER_EQUAL );

// The ten hemisphere colours: west0 to 3 and the zenith, then east0 to 3 and the zenith (Hemisphere_colors[10])
float3 g_vRfgSky0 < Attribute( "RfgSky0" ); Default3( 0, 0, 0 ); >;
float3 g_vRfgSky1 < Attribute( "RfgSky1" ); Default3( 0, 0, 0 ); >;
float3 g_vRfgSky2 < Attribute( "RfgSky2" ); Default3( 0, 0, 0 ); >;
float3 g_vRfgSky3 < Attribute( "RfgSky3" ); Default3( 0, 0, 0 ); >;
float3 g_vRfgSky4 < Attribute( "RfgSky4" ); Default3( 0, 0, 0 ); >;
float3 g_vRfgSky5 < Attribute( "RfgSky5" ); Default3( 0, 0, 0 ); >;
float3 g_vRfgSky6 < Attribute( "RfgSky6" ); Default3( 0, 0, 0 ); >;
float3 g_vRfgSky7 < Attribute( "RfgSky7" ); Default3( 0, 0, 0 ); >;
float3 g_vRfgSky8 < Attribute( "RfgSky8" ); Default3( 0, 0, 0 ); >;
float3 g_vRfgSky9 < Attribute( "RfgSky9" ); Default3( 0, 0, 0 ); >;
// The haze, as on the world (see rfg_surface)
float4 g_vRfgFogDist < Attribute( "RfgFogDist" ); Default4( 0, 0, 0, 0 ); >;
float3 g_vRfgFogColor < Attribute( "RfgFogColor" ); Default3( 0, 0, 0 ); >;
// How the dome is hazed: the far clip (m), fog_skybox_scale, fog_skybox_offset less the eye's height when the haze follows it
float4 g_vRfgSkyFog < Attribute( "RfgSkyFog" ); Default4( 1000, 100, 100, 0 ); >;
// The sun: which way (s&box's axes), the half-width of its square one unit away; its colour × how much shows
float4 g_vRfgSun < Attribute( "RfgSun" ); Default4( 0, 0, 1, 0 ); >;
float3 g_vRfgSunColor < Attribute( "RfgSunColor" ); Default3( 0, 0, 0 ); >;

float3 ToGame( float3 v ) { return float3( -v.y, v.z, v.x ); }

float3 Band( int n )
{
	switch ( n )
	{
		case 0: return g_vRfgSky0;
		case 1: return g_vRfgSky1;
		case 2: return g_vRfgSky2;
		case 3: return g_vRfgSky3;
		case 4: return g_vRfgSky4;
		case 5: return g_vRfgSky5;
		case 6: return g_vRfgSky6;
		case 7: return g_vRfgSky7;
		case 8: return g_vRfgSky8;
		default: return g_vRfgSky9;
	}
}

// rfg-skybox_s's vertex colour: across from west (0) to east (1), bands from the horizon (0) to the top (4)
float3 Dome( float3 d )
{
	float across = acos( clamp( -d.x, -1, 1 ) ) / 3.14159265;
	float h = saturate( d.y );
	float band = min( 4 * asin( h ) / 3.14159265 + 2 * h, 3.999 );
	int n = (int)floor( band );
	float f = band - n;
	float3 west = lerp( Band( n ), Band( n + 1 ), f ), east = lerp( Band( n + 5 ), Band( n + 6 ), f );
	return lerp( west, east, across );
}

// The dome's haze: its 75 m stand-in stretched out to the far clip across and fog_skybox_scale up (half its height 49.09 m)
float DomeFog( float3 d )
{
	float3 v = d * 75;
	v.y = max( v.y, -23.18 );
	float3 p = float3( v.x * g_vRfgSkyFog.x / 75, (v.y + 49.09) * g_vRfgSkyFog.y / 49.09 - 49.09 + g_vRfgSkyFog.z, v.z * g_vRfgSkyFog.x / 75 );
	float kd = g_vRfgFogDist.x * p.y;
	float term = abs( p.y ) <= 0.01 || abs( kd ) < 0.0001 ? 1 : (1 - exp( -kd )) / kd;
	return 1 - min( exp2( -(term * length( p ) * g_vRfgFogDist.y - g_vRfgFogDist.w) ), 1 );
}

struct PS_OUTPUT
{
	float4 vColor : SV_Target0;
};

[shader( "pixel" )] PS_OUTPUT MainPs( PS_INPUT i )
{
	PS_OUTPUT o;
	float3 look = normalize( i.vSkyLookupInterpolant.xyz );
	float3 d = ToGame( look );
	float3 color = lerp( Dome( d ), g_vRfgFogColor, DomeFog( d ) );

	// The sun: a square facing the eye, one unit out, a soft disc in it (vfx_sun_01's), added
	float3 sun = normalize( g_vRfgSun.xyz );
	float facing = dot( look, sun );
	if ( facing > 0 && g_vRfgSun.w > 0 )
	{
		float3 off = look / facing - sun;
		float r = length( off ) / g_vRfgSun.w;
		color += g_vRfgSunColor * saturate( (1 - r) * 2.5 );
	}

	o.vColor = float4( max( color, 0 ), 1 );
	return o;
}
