// Guerrilla's grass and small rocks as its foliage shader (rfg-foliage_clr) draws them: a texture by the piece's colour, the normal turned to the eye,
// the sun wrapped round (0.4 + 0.6 |N·L|), no shine, cut by the texture's alpha. Pieces fade out far off by being cut more and more.

HEADER
{
	Description = "Red Faction: Guerrilla undergrowth";
}

FEATURES
{
	#include "common/features.hlsl"
	Feature( F_ALPHA_TEST, 0..1, "Transparency" );
}

MODES
{
	Forward();
	Depth( S_MODE_DEPTH );
}

COMMON
{
	#define CUSTOM_MATERIAL_INPUTS
	StaticCombo( S_RENDER_BACKFACES, F_RENDER_BACKFACES, Sys( ALL ) );
	#include "common/shared.hlsl"
}

struct VertexInput
{
	#include "common/vertexinput.hlsl"
	float3 vPieceColor : TEXCOORD4 < Semantic( None ); >;
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
	float3 vPieceColor : TEXCOORD14;
};

VS
{
	#define S_UV2 1
	#include "common/vertex.hlsl"

	PixelInput MainVs( VertexInput v )
	{
		PixelInput o = ProcessVertex( v );
		o.vPieceColor = v.vPieceColor;
		return FinalizeVertex( o );
	}
}

PS
{
	StaticCombo( S_ALPHA_TEST, F_ALPHA_TEST, Sys( ALL ) );
	#include "common/pixel.hlsl"

	RenderState( CullMode, F_RENDER_BACKFACES ? NONE : DEFAULT );
	#if ( S_MODE_DEPTH == 0 )
		RenderState( DepthFunc, EQUAL );
		RenderState( DepthWriteEnable, false );
	#endif

	SamplerState g_sWrap < Filter( ANISO ); AddressU( WRAP ); AddressV( WRAP ); >;

	CreateInputTexture2D( ColorMap, Srgb, 8, "None", "_color", ",0/,0/0", Default4( 1, 1, 1, 1 ) );
	Texture2D g_tColor < Channel( RGBA, Box( ColorMap ), Srgb ); OutputFormat( DXT5 ); SrgbRead( true ); >;

	float3 g_vTint < Default3( 1, 1, 1 ); >;
	float g_flCut < Default( 0 ); >;       // the alpha under which it is cut away
	float g_flExposure < Default( 0 ); >;  // how much brighter the colours come out (0: as they are)

	// Guerrilla's tone curve: its dark colours come out brighter, its light ones stay under 1
	float3 Exposed( float3 color )
	{
		return g_flExposure > 0 ? 1 - exp( -g_flExposure * color ) : color;
	}

	#if ( S_MODE_DEPTH == 0 )
		[earlydepthstencil]
	#endif
	float4 MainPs( PixelInput i ) : SV_Target0
	{
		float3 position = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
		float3 toEye = g_vCameraPositionWs.xyz - position;
		float away = length( toEye ) / 39.37;  // metres
		float2 fade = i.vTextureCoords.zw;
		float gone = saturate( (away - fade.x) / max( fade.y - fade.x, 0.01 ) );
		float cut = max( max( g_flCut, gone ), 0.01 );

		float4 color = g_tColor.Sample( g_sWrap, i.vTextureCoords.xy );
		float3 normal = normalize( i.vNormalWs );
		if ( dot( normal, toEye ) < 0 ) normal = -normal;

		Material m = Material::Init( i.vPositionWithOffsetWs.xyz, i.vPositionSs );
		m.Albedo = Exposed( color.rgb * i.vPieceColor * g_vTint );
		m.Normal = normal;
		m.GeometricNormal = normal;
		m.Roughness = 1;
		m.Metalness = 0;
		#if S_ALPHA_TEST
			m.Opacity = gone < 0.999 ? color.a * g_flAlphaTestReference / cut : 0;
		#endif
		m.WorldTangentU = i.vTangentUWs;
		m.WorldTangentV = i.vTangentVWs;
		m.LightmapUV = i.vLightmapUV;
		m.TextureCoords = i.vTextureCoords.xy;

		#if ( S_MODE_DEPTH == 0 )
			// What the sun wrapped round adds to the light the standard shading gives
			if ( g_DirectionalLightEnabled )
			{
				float facing = dot( normal, -normalize( g_DirectionalLightDirection.xyz ) );
				float shadow = DirectionalLightShadow::GetVisibilityWithOffset( i.vPositionWithOffsetWs.xyz, normal, i.vPositionSs );
				m.Emission = m.Albedo * g_DirectionalLightColor.rgb * shadow * (0.4 + 0.6 * abs( facing ) - saturate( facing ));
			}
		#endif
		return ShadingModelStandard::Shade( i, m );
	}
}
