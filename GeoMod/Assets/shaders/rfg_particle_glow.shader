// rfg_particle_glow: a standalone module, the whole shader for Borealis.Vulkan (docs/reference/borealis-standalone-modules.md).
// Guerrilla's particle layer laid on the picture with its glow, as EffectDrawer.Picture.cs draws it. Guerrilla's bloom takes, besides
// the scene's, the particle buffer's own bright pass (rl_particle_brightpass, its Tint (0.85, 0.3, 2, 3)), blurs it at a quarter, an
// eighth and a sixteenth of the picture's size (rl_gaussian_blur; render_bloom_3 RM 0x53CE50), adds them up (rl_hdr pass 22,
// bloom_composite_3) and lays that on the picture with the particles after its tone mapping (pass 19, composite_tonemapped_bloom;
// rl_hdr_compositor::composite RM 0x54A9F0): what makes the blue halo round a monitor's bright screen. Only the particles' share of
// that bloom is made here: s&box's own bloom has the scene's.
// RfgGlowPass: 0 the bright pass, 1 a blur along RfgGlowAxis, 2 a box to a smaller stage, 3 the particles and glow onto the picture.

// HEADER: Description = "Red Faction: Guerrilla effect particles' glow";

#include "sbox/pass.slangh"

Mode( Default );

#include "sbox/system.slangh"
#include "sbox/view.slangh"
#include "sbox/math.slangh"

struct VS_INPUT
{
	float3 vPositionSs : POSITION < Semantic( PosXyz ); >;
	float2 vTexCoords : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct PS_INPUT
{
	float2 vTexCoords : TEXCOORD0;

	float4 vPositionPs : SV_Position;
};

[shader( "vertex" )] PS_INPUT MainVs( const VS_INPUT i )
{
	PS_INPUT o;
	o.vPositionPs.xyzw = float4( i.vPositionSs, 1.0 );
	o.vTexCoords.xy = i.vTexCoords.xy;
	return o;
}

RenderState( ColorWriteEnable0, RGBA );
RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, false );

// The particle buffer: premultiplied colour, and in alpha how much they cover
Texture2D g_tParticles < Attribute( "RfgParticles" ); SrgbRead( false ); >;
// The picture as it was before them (pass 3), kept in sRGB: read back to linear values, as the target takes them
Texture2D g_tPicture < Attribute( "RfgPicture" ); SrgbRead( true ); >;
// What a blur or a box reads
Texture2D g_tSource < Attribute( "RfgGlowSource" ); SrgbRead( false ); >;
// The three stages (pass 3)
Texture2D g_tStage0 < Attribute( "RfgGlow0" ); SrgbRead( false ); >;
Texture2D g_tStage1 < Attribute( "RfgGlow1" ); SrgbRead( false ); >;
Texture2D g_tStage2 < Attribute( "RfgGlow2" ); SrgbRead( false ); >;
SamplerState g_sSmooth < Filter( MIN_MAG_MIP_LINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;

float g_flPass < Attribute( "RfgGlowPass" ); Default( 0 ); >;
// A blur's axis, (1, 0) or (0, 1), and its sigma in its stage's texels
float2 g_vAxis < Attribute( "RfgGlowAxis" ); Default2( 1, 0 ); >;
float g_flSigma < Attribute( "RfgGlowSigma" ); Default( 2 ); >;
// How strongly the glow is laid on (E x bloom_amount; 0: no glow)
float g_flStrength < Attribute( "RfgGlowStrength" ); Default( 0 ); >;

struct PS_OUTPUT
{
	float4 vColor : SV_Target0;
};

float2 TexelOf( Texture2D t )
{
	float w, h;
	t.GetDimensions( w, h );
	return 1 / float2( w, h );
}

[shader( "pixel" )] PS_OUTPUT MainPs( PS_INPUT i )
{
	PS_OUTPUT o;
	int pass = (int)g_flPass;
	float2 uv = i.vTexCoords;
	if ( pass == 0 )
	{
		// rl_particle_brightpass at a quarter of the size: each of 4 x 4 of the buffer's pixels, what is over 0.85 ÷ (that + 0.3) x 3,
		// averaged (the scene's own bright pass is s&box's bloom's)
		int2 corner = int2( i.vPositionPs.xy ) * 4;
		float3 glow = 0;
		[unroll] for ( int y = 0; y < 4; ++y )
			[unroll] for ( int x = 0; x < 4; ++x )
			{
				float3 over = max( g_tParticles.Load( int3( corner + int2( x, y ), 0 ) ).rgb - 0.85, 0 );
				glow += over / (over + 0.3) * 3;
			}
		o.vColor = float4( glow / 16, 1 );
	}
	else if ( pass == 1 )
	{
		// rl_gaussian_blur: 17 taps of a Gaussian along one axis (Guerrilla folds them into 9 filtered taps, the same sum; init RM 0x4DB000,
		// init_bilinear RM 0x508820)
		float2 step = g_vAxis * TexelOf( g_tSource );
		float3 sum = 0;
		float weights = 0;
		[unroll] for ( int k = -8; k <= 8; ++k )
		{
			float w = exp( -k * k / (2 * g_flSigma * g_flSigma) );
			sum += g_tSource.SampleLevel( g_sSmooth, uv + step * k, 0 ).rgb * w;
			weights += w;
		}
		o.vColor = float4( sum / weights, 1 );
	}
	else if ( pass == 2 )
	{
		// rl_downsample to the next stage: 4 x 4 filtered samples a picture's texel apart, whatever the stage's size (RM 0x537D00)
		float2 texel = TexelOf( g_tParticles );
		float3 sum = 0;
		[unroll] for ( int y = 0; y < 4; ++y )
			[unroll] for ( int x = 0; x < 4; ++x )
				sum += g_tSource.SampleLevel( g_sSmooth, uv + float2( x - 1.5, y - 1.5 ) * texel, 0 ).rgb;
		o.vColor = float4( sum / 16, 1 );
	}
	else
	{
		// The particles laid over the picture, then the glow: 2 x the first stage + 1.15 x the second + 0.45 x the third (pass 22), on as
		// Guerrilla's tone mapping puts its bloom on, 1 - e^(-E x bloom_amount x bloom), over what is there (pass 19)
		int3 at = int3( i.vPositionPs.xy, 0 );
		float4 picture = g_tPicture.Load( at );
		float4 particles = g_tParticles.Load( at );
		float3 mixed = particles.rgb + picture.rgb * saturate( 1 - particles.a );
		if ( g_flStrength > 0 )
		{
			float3 bloom = g_tStage0.SampleLevel( g_sSmooth, uv, 0 ).rgb * 2 + g_tStage1.SampleLevel( g_sSmooth, uv, 0 ).rgb * 1.15
				+ g_tStage2.SampleLevel( g_sSmooth, uv, 0 ).rgb * 0.45;
			mixed += max( 1 - mixed, 0 ) * (1 - exp( -g_flStrength * bloom ));
		}
		o.vColor = float4( mixed, picture.a );
	}
	return o;
}
