// rfg_voxel_ground: ours, for the test game's voxel terrain (Code/VoxelTerrain.cs), off by default; not Guerrilla's. A standalone module as
// rfg_ground.shader is, with the same inputs, which the mount's GuerrillaMount.GroundMaterial( zone, shader ) sets: a zone's four ground layers
// by its blend map, and its first cliff. Guerrilla's ground is drawn from above, with cliffs where its files say; ground cut by blasts has
// walls and overhangs, so here each layer is drawn from three sides (triplanar) by which way the surface faces, and steep faces show the cliff.
// Directions and places are Guerrilla's (x right, y up, z forward) until the end.

// HEADER: Description = "Red Faction: Guerrilla ground, cut by blasts (ours)";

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

float g_flKind < Default( 0 ); >;                   // rfg_ground.shader's; only its ground (0) is made here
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

float3 RfgFogged( float3 color, float3 positionWs )
{
	float3 d = (positionWs - g_vCameraPositionWs.xyz) / 39.37;  // metres; z is up
	float kd = g_vRfgFogDist.x * d.z;
	float term = abs( d.z ) <= 0.01 || abs( kd ) < 0.0001 ? 1 : (1 - exp( -kd )) / kd;
	float fog = 1 - min( exp2( -(term * length( d ) * g_vRfgFogDist.y - g_vRfgFogDist.w) ), 1 );
	return lerp( color, g_vRfgFogColor, fog );
}

// A layer's colour from the three sides, each as much as it shows: from above as Guerrilla's ground lies, and along its z and its x, across
// and up the height. A layer lies at (the place / the zone's size + offset) × scale, so the height goes in as zones too.
float4 Tri( Texture2D tex, float4 lie, float2 top, float2 alongZ, float2 alongX, float3 t, float bias )
{
	float4 c = t.x * tex.SampleBias( g_sWrap, (top + lie.zw) * lie.xy, bias );
	if ( t.y > 0.01 ) c += t.y * tex.SampleBias( g_sWrap, (alongZ + lie.zw) * lie.xy, bias );
	if ( t.z > 0.01 ) c += t.z * tex.SampleBias( g_sWrap, (alongX + lie.zw) * lie.xy, bias );
	return c;
}

// The same of its normal map, each side's turned to the way it faces
float3 TriNormal( Texture2D tex, float4 lie, float2 top, float2 alongZ, float2 alongX, float3 t, float3 N, float3 T, float3 B )
{
	float3 n = TangentNormal( tex.Sample( g_sWrap, (top + lie.zw) * lie.xy ) );
	float3 r = t.x * (n.x * T + n.y * B + n.z * N);
	if ( t.y > 0.01 )
	{
		n = TangentNormal( tex.Sample( g_sWrap, (alongZ + lie.zw) * lie.xy ) );
		r += t.y * (n.x * float3( 1, 0, 0 ) + n.y * float3( 0, 1, 0 ) + n.z * N);
	}
	if ( t.z > 0.01 )
	{
		n = TangentNormal( tex.Sample( g_sWrap, (alongX + lie.zw) * lie.xy ) );
		r += t.z * (n.x * float3( 0, 0, 1 ) + n.y * float3( 0, 1, 0 ) + n.z * N);
	}
	return r;
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float2 place = i.vTextureCoords.xy;
	float2 uvZone = place * (511.0 / 512.0) + 1.0 / 1024.0;
	float metres = i.vTextureCoords3.x;
	float3 N = normalize( ToGame( i.vNormalWs ) );
	float away = distance( i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz, g_vCameraPositionWs.xyz ) / 39.37;  // metres
	float bias = 2 * saturate( (away - 130) * 0.05 );

	// How much of each layer: each lies over those before it, by the blend map, from above
	float4 b = g_tBlend.Sample( g_sClamp, uvZone );
	if ( g_flBlendSwapped > 0.5 ) b.rb = b.br;
	float4 w = float4( (1 - b.b) * (1 - b.g) * (1 - b.r), b.b * (1 - b.g) * (1 - b.r), b.g * (1 - b.r), b.r );

	// How much each side shows, sharpened: gentle slopes are drawn almost wholly from above, as Guerrilla draws them (90% at 30 degrees)
	float3 t = pow( abs( float3( N.y, N.z, N.x ) ), 4 );
	t /= t.x + t.y + t.z;
	float2 top = place, alongZ = float2( place.x, metres / 511.0 ), alongX = float2( place.y, metres / 511.0 );
	float3 B = normalize( float3( 0, -N.z, N.y ) + float3( 0, 0, 0.00001 ) );
	float3 T = cross( B, N );

	float4 d0 = Tri( g_tColor0, g_vLie0, top, alongZ, alongX, t, bias ), d1 = Tri( g_tColor1, g_vLie1, top, alongZ, alongX, t, bias );
	float4 d2 = Tri( g_tColor2, g_vLie2, top, alongZ, alongX, t, bias ), d3 = Tri( g_tColor3, g_vLie3, top, alongZ, alongX, t, bias );
	float3 albedo = w.x * d0.rgb * g_vTint0 + w.y * d1.rgb * g_vTint1 + w.z * d2.rgb * g_vTint2 + w.w * d3.rgb * g_vTint3;
	float shine = dot( float4( d0.a, d1.a, d2.a, d3.a ) * g_vShine, w );
	float power = dot( g_vShinePower, w );
	float3 normal = w.x * TriNormal( g_tNormal0, g_vLie0, top, alongZ, alongX, t, N, T, B ) + w.y * TriNormal( g_tNormal1, g_vLie1, top, alongZ, alongX, t, N, T, B )
		+ w.z * TriNormal( g_tNormal2, g_vLie2, top, alongZ, alongX, t, N, T, B ) + w.w * TriNormal( g_tNormal3, g_vLie3, top, alongZ, alongX, t, N, T, B );

	// Steep faces, from about 45 to 65 degrees on: the zone's cliff, from its two sides as rfg_ground.shader draws it
	float steep = smoothstep( 0.3, 0.55, 1 - abs( N.y ) );
	if ( g_flCliffs > 0.5 && steep > 0.001 )
	{
		float4 p = float4( place.x * 511, metres, place.y * 511, 1 );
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
		albedo = lerp( albedo, cliff, steep );
		normal = lerp( normalize( normal ), normalize( cn.x * CT + cn.y * CB + cn.z * N ), steep );
		shine *= 1 - steep;
	}

	// Far off all of it is the zone's colour map, and flat
	float far = saturate( (away - 250) / 70 );
	albedo = lerp( albedo, FarColor( uvZone ), far );
	normal = lerp( normalize( normal ), N, far );
	shine *= 1 - far;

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
