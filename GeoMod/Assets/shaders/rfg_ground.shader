// rfg_ground: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's ground as its own terrain shaders draw it (rl_terrain_height_mesh_t, rl_terrain_sidemap_t, rl_terrain_road_layer2 to 4,
// rl_terrain_low_lod_t), lit by s&box's standard lighting. The mount's GuerrillaMount.cs sets the values.
// Directions and places are Guerrilla's (x right, y up, z forward) until the end.

// HEADER: Description = "Red Faction: Guerrilla ground";

#include "sbox/pass.slangh"

Mode( Forward );
Mode( Depth, S_MODE_DEPTH );
#include "common/features.hlsl"

#define CUSTOM_MATERIAL_INPUTS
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
#include "common/pixel.hlsl"

SamplerState g_sWrap < Filter( ANISO ); AddressU( WRAP ); AddressV( WRAP ); >;
SamplerState g_sClamp < Filter( ANISO ); AddressU( CLAMP ); AddressV( CLAMP ); >;

CreateInputTexture2D( ColorMap0, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
CreateInputTexture2D( ColorMap1, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
CreateInputTexture2D( ColorMap2, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
CreateInputTexture2D( ColorMap3, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
CreateInputTexture2D( NormalMap0, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.5, 0.5, 1, 1 ) );
CreateInputTexture2D( NormalMap1, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.5, 0.5, 1, 1 ) );
CreateInputTexture2D( NormalMap2, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.5, 0.5, 1, 1 ) );
CreateInputTexture2D( NormalMap3, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.5, 0.5, 1, 1 ) );
CreateInputTexture2D( CliffColorMap0, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
CreateInputTexture2D( CliffColorMap1, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
CreateInputTexture2D( CliffNormalMap0, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.5, 0.5, 1, 1 ) );
CreateInputTexture2D( CliffNormalMap1, Linear, 8, "None", "_normal", ",0/,0/0", Default4( 0.5, 0.5, 1, 1 ) );
CreateInputTexture2D( BlendMap, Linear, 8, "None", "_mask", ",0/,0/0", Default4( 0, 0, 0, 0 ) );
CreateInputTexture2D( FarMap, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
Texture2D g_tColor0 < Channel( RGBA, Box( ColorMap0 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tColor1 < Channel( RGBA, Box( ColorMap1 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tColor2 < Channel( RGBA, Box( ColorMap2 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tColor3 < Channel( RGBA, Box( ColorMap3 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tNormal0 < Channel( RGBA, Box( NormalMap0 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tNormal1 < Channel( RGBA, Box( NormalMap1 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tNormal2 < Channel( RGBA, Box( NormalMap2 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tNormal3 < Channel( RGBA, Box( NormalMap3 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tCliffColor0 < Channel( RGBA, Box( CliffColorMap0 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tCliffColor1 < Channel( RGBA, Box( CliffColorMap1 ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;
Texture2D g_tCliffNormal0 < Channel( RGBA, Box( CliffNormalMap0 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tCliffNormal1 < Channel( RGBA, Box( CliffNormalMap1 ), Linear ); OutputFormat( DXT5 ); SrgbRead( false ); >;
Texture2D g_tBlend < Channel( RGBA, Box( BlendMap ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;
Texture2D g_tFar < Channel( RGBA, Box( FarMap ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

float g_flKind < Default( 0 ); >;                   // 0 ground with its cliffs, 1 far, 2 to 4 roads: which of the layers lie over the road
float g_flExposure < Default( 0 ); >;               // how much brighter the colours come out (0: as they are)
float4 g_vLie0 < Default4( 1, 1, 0, 0 ); >;         // how a layer's texture lies: scale, offset in zones
float4 g_vLie1 < Default4( 1, 1, 0, 0 ); >;
float4 g_vLie2 < Default4( 1, 1, 0, 0 ); >;
float4 g_vLie3 < Default4( 1, 1, 0, 0 ); >;
float3 g_vTint0 < Default3( 1, 1, 1 ); >;
float3 g_vTint1 < Default3( 1, 1, 1 ); >;
float3 g_vTint2 < Default3( 1, 1, 1 ); >;
float3 g_vTint3 < Default3( 1, 1, 1 ); >;
float4 g_vShine < Default4( 0, 0, 0, 0 ); >;        // a layer each
float4 g_vShinePower < Default4( 1, 1, 1, 1 ); >;
float4 g_vRoadEdge < Default4( 0, 1, 0, 0 ); >;     // the fade at a road's sides (scale, offset); z 1: its texture's alpha is its shine
float4 g_vRoadTile < Default4( 1, 0, 0, 0 ); >;     // across the road (-1 to 1) from its texture's u
float g_flBlendSwapped < Default( 0 ); >;          // 1: the blend map's red and blue are the other way round (Re-Mars-tered's)
float g_flCliffs < Default( 0 ); >;                 // how many cliff textures: 0, 1 or 2
float3 g_vCliffTint0 < Default3( 1, 1, 1 ); >;
float3 g_vCliffTint1 < Default3( 1, 1, 1 ); >;
float4 g_vCliffU0 < Default4( 0, 0, 0, 0 ); >;      // a cliff texture's u and v from two sides, then the second one's
float4 g_vCliffV0 < Default4( 0, 0, 0, 0 ); >;
float4 g_vCliffU1 < Default4( 0, 0, 0, 0 ); >;
float4 g_vCliffV1 < Default4( 0, 0, 0, 0 ); >;
float4 g_vCliffU2 < Default4( 0, 0, 0, 0 ); >;
float4 g_vCliffV2 < Default4( 0, 0, 0, 0 ); >;
float4 g_vCliffU3 < Default4( 0, 0, 0, 0 ); >;
float4 g_vCliffV3 < Default4( 0, 0, 0, 0 ); >;

float3 ToGame( float3 v ) { return float3( -v.y, v.z, v.x ); }
float3 FromGame( float3 v ) { return float3( v.z, -v.x, v.y ); }

// x from red × alpha (a DXT1 map's alpha is 1, the others' red is 1), y from green
float3 TangentNormal( float4 t )
{
	float x = (2 * t.r - 1) * (2 * t.a - 1), y = 2 * t.g - 1;
	return float3( x, y, sqrt( max( 1 - x * x - y * y, 0 ) ) );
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

float3 FarColor( float2 uv )
{
	float3 far = g_tFar.Sample( g_sClamp, uv ).rgb;
	return far * far * far;
}

// Guerrilla's haze (rfg-nodecal_s and the rest): a fog thickest low down, set each frame by WorldLook.cs from the time of day.
// RfgFogDist: k (how fast it thins with height, per metre), its thickness at the eye, its thickness, how far it starts clear.
float4 g_vRfgFogDist < Attribute( "RfgFogDist" ); Default4( 0, 0, 0, 0 ); >;
float3 g_vRfgFogColor < Attribute( "RfgFogColor" ); Default3( 0, 0, 0 ); >;

// Guerrilla draws its landmarks with their own near plane, its far clip less 20 m (rl_terrain_renderer::render_landmarks_internal):
// nothing of one nearer than so many metres along the view. Set on each landmark by WorldStreamer.cs; 0 for all else.
float g_flRfgNearClip < Attribute( "RfgNearClip" ); Default( 0 ); >;

float3 RfgFogged( float3 color, float3 positionWs )
{
	float3 d = (positionWs - g_vCameraPositionWs.xyz) / 39.37;  // metres; z is up
	float kd = g_vRfgFogDist.x * d.z;
	float term = abs( d.z ) <= 0.01 || abs( kd ) < 0.0001 ? 1 : (1 - exp( -kd )) / kd;
	float fog = 1 - min( exp2( -(term * length( d ) * g_vRfgFogDist.y - g_vRfgFogDist.w) ), 1 );
	return lerp( color, g_vRfgFogColor, fog );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	if ( g_flRfgNearClip > 0 && dot( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz - g_vCameraPositionWs.xyz, g_vCameraDirWs.xyz ) / 39.37 < g_flRfgNearClip )
		discard;

	float2 place = i.vTextureCoords.xy;
	float2 uvZone = place * (511.0 / 512.0) + 1.0 / 1024.0;
	float shown = saturate( i.vTextureCoords3.y );
	float3 N = normalize( ToGame( i.vNormalWs ) );
	float3 normal = N, albedo;
	float shine = 0, power = 1;

	if ( g_flKind > 0.5 && g_flKind < 1.5 )
	{
		albedo = FarColor( uvZone );
	}
	else
	{
		float away = distance( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz, g_vCameraPositionWs.xyz ) / 39.37;  // metres
		float bias = 2 * saturate( (away - 130) * 0.05 );
		bool road = g_flKind > 1.5;
		float4 b = g_tBlend.Sample( g_sClamp, uvZone );
		if ( g_flBlendSwapped > 0.5 ) b.rb = b.br;

		float2 uv0 = (place + g_vLie0.zw) * g_vLie0.xy, uv1 = (place + g_vLie1.zw) * g_vLie1.xy, uv2 = (place + g_vLie2.zw) * g_vLie2.xy;
		float2 uv3 = road ? abs( i.vTextureCoords.zw ) : (place + g_vLie3.zw) * g_vLie3.xy;
		float4 d0 = g_tColor0.SampleBias( g_sWrap, uv0, bias ), d1 = g_tColor1.SampleBias( g_sWrap, uv1, bias );
		float4 d2 = g_tColor2.SampleBias( g_sWrap, uv2, bias ), d3 = g_tColor3.SampleBias( g_sWrap, uv3, bias );

		// How much of each layer: each lies over those before it, by the blend map
		float4 w = float4( (1 - b.b) * (1 - b.g) * (1 - b.r), b.b * (1 - b.g) * (1 - b.r), b.g * (1 - b.r), b.r );
		float alpha3 = d3.a;
		if ( road )
		{
			float across = i.vTextureCoords.z * g_vRoadTile.x + g_vRoadTile.y;
			float r = saturate( d3.a + g_vRoadEdge.z ) * shown * saturate( (1 - abs( across )) * g_vRoadEdge.x + g_vRoadEdge.y );
			if ( g_flKind < 2.5 ) w = float4( (1 - r) * (1 - b.b) * (1 - b.g), b.b * (1 - b.g), b.g, r * (1 - b.b) * (1 - b.g) );
			else if ( g_flKind < 3.5 ) w = float4( (1 - b.b) * (1 - r) * (1 - b.g), b.b * (1 - r) * (1 - b.g), b.g, r * (1 - b.g) );
			else w = float4( (1 - b.b) * (1 - b.g) * (1 - r), b.b * (1 - b.g) * (1 - r), b.g * (1 - r), r );
			alpha3 = saturate( d3.a + 1 - g_vRoadEdge.z );
		}
		albedo = w.x * d0.rgb * g_vTint0 + w.y * d1.rgb * g_vTint1 + w.z * d2.rgb * g_vTint2 + w.w * d3.rgb * g_vTint3;
		shine = dot( float4( d0.a, d1.a, d2.a, alpha3 ) * g_vShine, w );
		power = dot( g_vShinePower, w );

		// The layers' normals: along the world's -x, and z
		float3 B = normalize( float3( 0, -N.z, N.y ) + float3( 0, 0, 0.00001 ) );
		float3 T = cross( B, N );
		float3 n0 = TangentNormal( g_tNormal0.Sample( g_sWrap, uv0 ) ), n1 = TangentNormal( g_tNormal1.Sample( g_sWrap, uv1 ) );
		float3 n2 = TangentNormal( g_tNormal2.Sample( g_sWrap, uv2 ) ), n3 = TangentNormal( g_tNormal3.Sample( g_sWrap, uv3 ) );
		float3 n = w.x * n0 + w.y * n1 + w.z * n2;
		if ( !road ) n += w.w * n3;
		normal = n.x * T + n.y * B + n.z * N;
		// A road's own lies as its mesh says
		if ( road ) normal += w.w * (n3.x * normalize( ToGame( i.vTangentUWs ) ) + n3.y * normalize( ToGame( i.vTangentVWs ) ) + n3.z * N);

		if ( g_flCliffs > 0.5 && shown > 0.001 )
		{
			// A cliff: its textures from the two sides, by which way it faces, over the ground by how much of it shows
			float4 p = float4( place.x * 511, i.vTextureCoords3.x, place.y * 511, 1 );
			float side = saturate( (abs( N.x ) / max( abs( N.z ) + abs( N.x ), 0.0001 ) - 0.45) * 10 );
			float2 uvA = float2( dot( g_vCliffU0, p ), dot( g_vCliffV0, p ) ), uvB = float2( dot( g_vCliffU1, p ), dot( g_vCliffV1, p ) );
			float3 cliff = lerp( g_tCliffColor0.SampleBias( g_sWrap, uvA, bias ).rgb, g_tCliffColor0.SampleBias( g_sWrap, uvB, bias ).rgb, side ) * g_vCliffTint0;
			float3 cn = lerp( TangentNormal( g_tCliffNormal0.Sample( g_sWrap, uvA ) ), TangentNormal( g_tCliffNormal0.Sample( g_sWrap, uvB ) ), side );
			if ( g_flCliffs > 1.5 )
			{
				float2 uvC = float2( dot( g_vCliffU2, p ), dot( g_vCliffV2, p ) ), uvD = float2( dot( g_vCliffU3, p ), dot( g_vCliffV3, p ) );
				float3 second = lerp( g_tCliffColor1.SampleBias( g_sWrap, uvC, bias ).rgb, g_tCliffColor1.SampleBias( g_sWrap, uvD, bias ).rgb, side ) * g_vCliffTint1;
				float3 secondNormal = lerp( TangentNormal( g_tCliffNormal1.Sample( g_sWrap, uvC ) ), TangentNormal( g_tCliffNormal1.Sample( g_sWrap, uvD ) ), side );
				float over = saturate( (b.a * 255 - 1) / 253 );
				cliff = lerp( cliff, second, over );
				cn = lerp( cn, secondNormal, over );
			}
			float3 CT = float3( -abs( N.z ), 0, abs( N.x ) ), CB = float3( N.y * abs( N.x ), N.x * N.x + N.z * N.z, N.y * abs( N.z ) );
			albedo = lerp( albedo, cliff, shown );
			normal = lerp( normalize( normal ), normalize( cn.x * CT + cn.y * CB + cn.z * N ), shown );
			shine *= 1 - shown;
		}

		// Far off all of it is the zone's colour map, and flat
		float far = saturate( (away - 250) / 70 );
		albedo = lerp( albedo, FarColor( uvZone ), far );
		normal = lerp( normalize( normal ), N, far );
		shine *= 1 - far;
	}

	Material m = Material::Init( i.vPositionWithOffsetWs.xyz, i.vPositionSs );
	m.Albedo = Exposed( albedo );
	m.Normal = normalize( FromGame( normal ) );
	m.GeometricNormal = i.vNormalWs;
	m.Roughness = lerp( 0.95, RoughnessOf( power ), saturate( shine ) );
	m.Metalness = 0;
	m.WorldTangentU = i.vTangentUWs;
	m.WorldTangentV = i.vTangentVWs;
	m.LightmapUV = i.vLightmapUV;
	m.TextureCoords = place;
	float4 shaded = ShadingModelStandard::Shade( i, m );
	#if ( S_MODE_DEPTH == 0 )
		shaded.rgb = RfgFogged( shaded.rgb, i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz );
	#endif
	return shaded;
}

#endif // PS

