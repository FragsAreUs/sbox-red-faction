namespace RfgMountTest;

/// <summary>
/// Where the particles are drawn. Guerrilla draws them into a buffer of their own (premultiplied colour, each clamped to 0-1 by its particle
/// shader's mul_sat; how much they cover in its alpha) and lays that on its picture after the tone mapping: picture =
/// 1 - (1 - P) e^(-E (scene (1 - cover) + bloom)) (rl_hdr pass 19, composite_tonemapped_bloom, from rl_hdr_compositor::composite RM 0x54A9F0).
/// So they are as bright on the screen as their colours and dim only what is behind them. They feed not the exposure, and the bloom only
/// through a bright pass of their own (rl_particle_brightpass): the halo round a monitor's bright blue screen.
/// Here they are drawn the same way into a buffer of their own after s&amp;box's post-processing (its tone mapping, exposure and bloom),
/// back to front, with the depth test against the world, then laid on its picture with their glow (rfg_particle_glow.shader). Drawn into the
/// scene instead, its tone mapping squeezed them: a kiosk's news, whose layers add up to a bright cyan (0.6, 0.9, 1) there, came out a dull
/// grey-blue.
/// </summary>
public sealed partial class EffectDrawer
{
	/// <summary>"rfg_effects_after_tonemap 0" draws them into the scene before its tone mapping, as before (ours, to compare).</summary>
	[ConVar( "rfg_effects_after_tonemap" )] public static bool AfterToneMapping { get; set; } = true;

	/// <summary>
	/// How strongly the particles' glow is laid on: Guerrilla's exposure × its bloom_amount (rl_hdr pass 19). 1.5: the bloom_amount 2.5 the
	/// Re-Mars-tered renderer sets every frame (rl_hdr_state::update_overridden_values RM 0x4C20A0) × its exposure by day, about 0.6
	/// (0.55-0.71 measured), held there (ours: s&amp;box's tone mapping isn't Guerrilla's). "rfg_particle_glow 0": none.
	/// </summary>
	[ConVar( "rfg_particle_glow" )] public static float Glow { get; set; } = 1.5f;

	Sandbox.Rendering.CommandList _late;
	CameraComponent _lateCamera;
	Material _glowMaterial;
	readonly RenderAttributes _glowAttributes = new();

	/// <summary>Draws this frame's batches, and their glow, onto the main camera's picture after its post-processing, or nothing.</summary>
	void DrawLate( bool on )
	{
		var camera = on ? Scene.Camera : null;
		if ( _lateCamera != camera )
		{
			if ( _lateCamera.IsValid() && _late is not null ) _lateCamera.RemoveCommandList( _late );
			_lateCamera = camera;
			if ( camera.IsValid() ) camera.AddCommandList( _late ??= new Sandbox.Rendering.CommandList( "Guerrilla's particles" ), Sandbox.Rendering.Stage.AfterPostProcess, 0 );
		}
		if ( _late is null ) return;
		_late.Reset();
		if ( !on ) return;
		// A copy of the view's depth for rfg_particle to test against: the depth buffer isn't bound after post-processing, and the depth chain
		// there may be another view's (kiosk screens were drawn over Mason in the game's view)
		_late.Attributes.GrabDepthTexture( "RfgSceneDepth" );
		_late.Attributes.GrabFrameTexture( "RfgPicture", false );
		// All made while the view's target is bound: a target's size is divided from the one bound when it is made
		var particles = Target( "rfg particles", 1 );
		var first = Target( "rfg glow 0", 4 );
		var firstAcross = Target( "rfg glow 0 across", 4 );
		var second = Target( "rfg glow 1", 8 );
		var secondAcross = Target( "rfg glow 1 across", 8 );
		var third = Target( "rfg glow 2", 16 );
		var thirdAcross = Target( "rfg glow 2 across", 16 );
		_late.SetRenderTarget( particles );
		_late.Clear( Color.Transparent, true, false, false );
		// The effects' meshes first, the particles over them
		DrawMeshes();
		for ( int n = 0; n < _batches.Count; n++ )
		{
			var (_, start, count) = _batches[n];
			_late.Draw( _buffer, _material, start, count, _attributes[n], Graphics.PrimitiveType.Triangles );
		}
		_late.Attributes.Set( "RfgParticles", particles.ColorTexture );
		_glowMaterial ??= Material.Create( "rfg particle glow", "shaders/rfg_particle_glow.shader" );

		if ( Glow > 0 )
		{
			GlowStage( 0, first, firstAcross, particles );
			GlowStage( 1, second, secondAcross, first );
			GlowStage( 2, third, thirdAcross, second );
		}
		Composite();
		_late.ReleaseRenderTarget( particles );
		_late.ReleaseRenderTarget( first );
		_late.ReleaseRenderTarget( firstAcross );
		_late.ReleaseRenderTarget( second );
		_late.ReleaseRenderTarget( secondAcross );
		_late.ReleaseRenderTarget( third );
		_late.ReleaseRenderTarget( thirdAcross );
	}

	/// <summary>
	/// One of the glow's three stages, at a quarter, an eighth and a sixteenth of the picture's size, blurred with a sigma of 2, 3 and 3 of
	/// its texels (render_bloom_3 RM 0x53CE50: S0 W/4, then each half the last): the particles' bright pass, or the last stage boxed down.
	/// </summary>
	void GlowStage( int number, Sandbox.Rendering.RenderTargetHandle stage, Sandbox.Rendering.RenderTargetHandle across, Sandbox.Rendering.RenderTargetHandle from )
	{
		_late.SetRenderTarget( stage );
		if ( number > 0 ) _late.Attributes.Set( "RfgGlowSource", from.ColorTexture );
		Pass( number == 0 ? 0 : 2 );
		_late.Attributes.Set( "RfgGlowSigma", number == 0 ? 2f : 3f );
		_late.SetRenderTarget( across );
		_late.Attributes.Set( "RfgGlowSource", stage.ColorTexture );
		_late.Attributes.Set( "RfgGlowAxis", new Vector2( 1, 0 ) );
		Pass( 1 );
		_late.SetRenderTarget( stage );
		_late.Attributes.Set( "RfgGlowSource", across.ColorTexture );
		_late.Attributes.Set( "RfgGlowAxis", new Vector2( 0, 1 ) );
		Pass( 1 );
		_late.Attributes.Set( $"RfgGlow{number}", stage.ColorTexture );
	}

	/// <summary>The particles and their glow onto the view's picture.</summary>
	void Composite()
	{
		_late.ClearRenderTarget();
		_late.Attributes.Set( "RfgGlowStrength", MathF.Max( Glow, 0 ) );
		Pass( 3 );
	}

	Sandbox.Rendering.RenderTargetHandle Target( string name, int divided ) =>
		_late.GetRenderTarget( name, divided, ImageFormat.RGBA16161616F, ImageFormat.None, MultisampleAmount.MultisampleNone, 1 );

	void Pass( int pass )
	{
		_late.Attributes.Set( "RfgGlowPass", (float)pass );
		_late.Blit( _glowMaterial, _glowAttributes );
	}

	void RemoveLate()
	{
		if ( _lateCamera.IsValid() && _late is not null ) _lateCamera.RemoveCommandList( _late );
		_lateCamera = null;
		_late = null;
	}
}
