using GeoMod.Formats;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>How Guerrilla's shaders mix a material's textures; the numbers are rfg_surface.shader's g_flKind.</summary>
public enum SurfaceKind { Standard, Layered, MirrorGlass, Glass, Composite, ClearCoat }

/// <summary>
/// A Guerrilla material as rfg_surface.shader draws it: which texture goes where, and its values. No s&amp;box types here.
/// </summary>
public sealed class Surface
{
	public SurfaceKind Kind;
	public string Color, Normal, Specular, Layer1, Layer2, Mask;
	public Vec3 Tint = Vec3.One, SpecularColor = Vec3.One, MaskSub, MaskTop;
	public Vec2 ColorTiling = Vec2.One, NormalTiling = Vec2.One, SpecularTiling = Vec2.One, DecalTiling = Vec2.One, MaskShift;
	public float SpecularPower = 100, Layer1Amount, Layer2Amount, NormalHeight = 1, Overlay = 1, Metalness, SelfIllumination;
	/// <summary>
	/// rfg-animated's (signs, screens): how far a second its UV sets scroll (Diffuse_Map_OffsetU/V, Decal_Map_1_OffsetU/V, Decal_Map_2_OffsetU/V:
	/// its vertex shader adds them × Time.x, the renderer's clock in seconds, decal 1's before its tiling), and its self-illumination's pulse
	/// (illum_cycle: its pixel shader takes the light toward 4 by Self_Illumination × (1 + cos(2 Time.x / (illum_cycle + 0.01))) / 2;
	/// rfg-animated_s.fxo_d3d10). Animated is false for every other shader.
	/// </summary>
	public Vec2 Scroll, Scroll1, Scroll2;
	public float IllumCycle;
	public bool Animated;
	public bool SpecularFromAlpha, CutOut, Blended, TwoSided;

	const string DiffuseTiling = "Diffuse_Map_Tiling", NormalMapTiling = "Normal_Map_Tiling";

	/// <param name="Layers">How many texture coordinate sets past the first it reads.</param>
	/// <param name="Diffuse">The colour map's tiling constants (their name without U or V); null: untiled.</param>
	/// <param name="Normal">The normal map's, "" for the colour map's; null: untiled.</param>
	/// <param name="Guarded">A tiling of 0 counts as 1, which only some of the shaders do.</param>
	readonly record struct Rule( SurfaceKind Kind, int Layers, string Diffuse, string Normal, bool DiffuseGuarded = false, bool NormalGuarded = false, bool Specular = true, bool FromAlpha = false, float Metal = 0, bool Animated = false );

	static Rule LayeredRule( int layers, float metal ) => new( SurfaceKind.Layered, layers, DiffuseTiling, "", Metal: metal );

	static readonly Dictionary<uint, Rule> Rules = Build();

	static Dictionary<uint, Rule> Build()
	{
		var rules = new Dictionary<uint, Rule>();
		void Add( string shader, Rule rule ) => rules[Bytes.Hash( shader )] = rule;
		Add( "rfg-nodecal", new( SurfaceKind.Standard, 0, DiffuseTiling, NormalMapTiling, true, true ) );
		Add( "rfg-nospecnodecal", new( SurfaceKind.Standard, 0, DiffuseTiling, NormalMapTiling, true, Specular: false ) );
		Add( "rfg-lightsource", new( SurfaceKind.Standard, 0, DiffuseTiling, null, true ) );
		Add( "rfg-singledecal", new( SurfaceKind.Standard, 1, null, NormalMapTiling ) );
		Add( "rfg-nospecsingledecal", new( SurfaceKind.Standard, 1, DiffuseTiling, NormalMapTiling, Specular: false ) );
		Add( "rfg-standard", new( SurfaceKind.Standard, 2, null, NormalMapTiling ) );
		Add( "rfg-nospec", new( SurfaceKind.Standard, 2, null, NormalMapTiling, Specular: false ) );
		Add( "rfg-stitchpiece", new( SurfaceKind.Standard, 2, null, NormalMapTiling, FromAlpha: true ) );
		Add( "rfg-animated", new( SurfaceKind.Standard, 2, null, NormalMapTiling, Animated: true ) );
		foreach ( var (prefix, layers) in new[] { ("", 0), ("e-", 1), ("ed-", 2) } )
		{
			Add( $"rfg-{prefix}metal", LayeredRule( layers, 0.6f ) );
			Add( $"rfg-{prefix}blend-std-metal", LayeredRule( layers, 0.4f ) );
		}
		foreach ( var name in new[] { "concrete", "dull-met", "dull-paint-met", "paint-metal", "rust-paint-met", "edf-base", "shiny-comp-metal", "edf-base-panels" } )
		{
			Add( $"rfg-brdf-{name}", LayeredRule( 0, 0 ) );
			Add( $"rfg-brdf-e-{name}", LayeredRule( 1, 0 ) );
			Add( $"rfg-brdf-ed-{name}", LayeredRule( 2, 0 ) );
		}
		Add( "rfg-brdf", LayeredRule( 0, 0 ) );
		Add( "rfg-brdf-env", LayeredRule( 1, 0 ) );
		Add( "rfg-glass", new( SurfaceKind.Glass, 0, null, null ) );
		Add( "rfg-eosglass", new( SurfaceKind.MirrorGlass, 1, DiffuseTiling, "" ) );
		Add( "rfg-composite", new( SurfaceKind.Composite, 1, DiffuseTiling, NormalMapTiling, Specular: false ) );
		Add( "rfg-ed-oasisroof", new( SurfaceKind.ClearCoat, 1, null, null ) );
		return rules;
	}

	/// <summary>Whether a material's shader has a rule; else it is drawn as a plain standard one.</summary>
	public static bool IsKnown( GameMaterial material ) => Rules.ContainsKey( material.Shader );

	public static Surface Of( GameMaterial m )
	{
		if ( !Rules.TryGetValue( m.Shader, out var rule ) ) rule = new( SurfaceKind.Standard, 0, DiffuseTiling, NormalMapTiling, true, true );

		float X( string name, float otherwise ) => m.Constant( name, new Vec3( otherwise ) ).X;
		Vec2 Tiling( string name, bool guarded )
		{
			if ( name is null ) return Vec2.One;
			float u = X( name + "U", 1 ), v = X( name + "V", 1 );
			return guarded ? new Vec2( u == 0 ? 1 : u, v == 0 ? 1 : v ) : new Vec2( u, v );
		}

		var s = new Surface
		{
			Kind = rule.Kind,
			Color = m.Texture( "Diffuse_Map" ),
			Normal = m.Texture( "Normal_Map" ),
			Specular = rule.Specular ? m.Texture( "Specular_Map" ) : null,
			Tint = m.Constant( "Diffuse_Color", Vec3.One ),
			SpecularColor = m.Constant( "Specular_Color", Vec3.One ) * X( "Specular_Alpha", 1 ),
			SpecularPower = X( "Specular_Power", 100 ),
			ColorTiling = Tiling( rule.Diffuse, rule.DiffuseGuarded ),
			NormalHeight = X( "Normal_Map_Height", 1 ),
			Overlay = X( "Decal_Map_1_Overlay", 1 ),
			Metalness = rule.Metal,
			SelfIllumination = rule.Kind == SurfaceKind.Standard ? X( "Self_Illumination", 0 ) : 0,
			SpecularFromAlpha = rule.FromAlpha,
			Blended = (m.Flags & 3) == 1,
			CutOut = (m.Flags & 3) == 2,
			TwoSided = (m.Flags & 0x40) != 0,
		};
		if ( rule.Animated )
		{
			s.Animated = true;
			s.Scroll = new Vec2( X( "Diffuse_Map_OffsetU", 0 ), X( "Diffuse_Map_OffsetV", 0 ) );
			s.Scroll1 = new Vec2( X( "Decal_Map_1_OffsetU", 0 ), X( "Decal_Map_1_OffsetV", 0 ) );
			s.Scroll2 = new Vec2( X( "Decal_Map_2_OffsetU", 0 ), X( "Decal_Map_2_OffsetV", 0 ) );
			s.IllumCycle = X( "illum_cycle", 0 );
		}
		s.NormalTiling = rule.Normal == "" ? s.ColorTiling : Tiling( rule.Normal, rule.NormalGuarded );
		s.SpecularTiling = rule.Kind is SurfaceKind.Standard or SurfaceKind.Glass ? Tiling( "Specular_Map_Tiling", false ) : s.ColorTiling;
		if ( rule.Kind != SurfaceKind.MirrorGlass ) s.DecalTiling = Tiling( "Decal_Map_1_Tiling", false );

		string decal1 = m.Texture( "Decal_Map_1" ), decal2 = m.Texture( "Decal_Map_2" ), layer = m.Texture( "Environment_Map" );
		switch ( rule.Kind )
		{
			case SurfaceKind.Standard:
				if ( rule.Layers >= 1 && decal1 is not null ) (s.Layer1, s.Layer1Amount) = (decal1, X( "Decal_Map_1_Opacity", 1 ));
				if ( rule.Layers >= 2 && decal2 is not null ) (s.Layer2, s.Layer2Amount) = (decal2, X( "Decal_Map_2_Opacity", 1 ));
				break;
			case SurfaceKind.Layered:
				if ( rule.Layers >= 1 && layer is not null ) (s.Layer1, s.Layer1Amount) = (layer, X( "Environment_Map_Opacity", 1 ));
				if ( rule.Layers >= 2 && decal1 is not null ) (s.Layer2, s.Layer2Amount) = (decal1, X( "Decal_Map_1_Opacity", 1 ));
				break;
			case SurfaceKind.MirrorGlass:
				(s.Layer1, s.Layer1Amount) = (layer, 1);
				break;
			case SurfaceKind.Composite:
				(s.Layer1, s.Layer1Amount) = (decal1, 1);
				s.Mask = m.Texture( "Alpha_Map" );
				s.MaskSub = new Vec3( X( "Alpha_Picker_Sub_R", 0 ), X( "Alpha_Picker_Sub_G", 0 ), X( "Alpha_Picker_Sub_B", 0 ) );
				s.MaskTop = new Vec3( X( "Alpha_Picker_Top_R", 0 ), X( "Alpha_Picker_Top_G", 0 ), X( "Alpha_Picker_Top_B", 0 ) );
				s.MaskShift = new Vec2( X( "Shift_U", 0 ), X( "Shift_V", 0 ) );
				break;
			case SurfaceKind.ClearCoat:
				if ( layer is not null ) (s.Layer1, s.Layer1Amount) = (layer, X( "Environment_Map_Opacity", 1 ));
				if ( decal1 is not null ) (s.Layer2, s.Layer2Amount) = (decal1, X( "Decal_Map_1_Opacity", 1 ));
				break;
		}
		return s;
	}

	/// <summary>Surfaces with the same key look the same.</summary>
	public string Key => $"{Kind}|{Color}|{Normal}|{Specular}|{Layer1}|{Layer2}|{Mask}|{Tint}|{SpecularColor}|{MaskSub}|{MaskTop}|{ColorTiling}|{NormalTiling}|{SpecularTiling}|{DecalTiling}|{MaskShift}|{SpecularPower}|{Layer1Amount}|{Layer2Amount}|{NormalHeight}|{Overlay}|{Metalness}|{SelfIllumination}|{SpecularFromAlpha}|{CutOut}|{Blended}|{TwoSided}|{Animated}|{Scroll}|{Scroll1}|{Scroll2}|{IllumCycle}".ToLowerInvariant();
}
