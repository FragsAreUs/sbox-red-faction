using System.Globalization;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>A material file's (.mat_pc) materials as text: each with its shader, flags, textures by slot and constants.</summary>
public static class MaterialListing
{
	/// <summary>The slots and constants known by name (the rest show as #hash).</summary>
	public static readonly string[] Known =
	{
		"Alpha_Map", "Alpha_Map_0", "Alpha_Picker_Sub_B", "Alpha_Picker_Sub_G", "Alpha_Picker_Sub_R", "Alpha_Picker_Top_B", "Alpha_Picker_Top_G", "Alpha_Picker_Top_R",
		"BRDF_Diff_1", "BRDF_Diff_2", "BRDF_Diff_3", "BRDF_Diff_Map", "BRDF_Glancing_1", "BRDF_Map_TilingU", "BRDF_Map_TilingV", "BRDF_Mask_Map",
		"BRDF_Spec_1", "BRDF_Spec_2", "BRDF_Spec_3", "BRDF_Spec_Map", "Clearcoat_Color", "Clearcoat_Dirt_Threshold", "Clearcoat_Falloff_Alpha", "Clearcoat_Falloff_Power",
		"Clearcoat_Specular_Alpha", "Clearcoat_Specular_Power", "Combine_map", "Decal1_Color", "Decal1_Map", "Decal1_Normal_Height", "Decal1_Normal_Map", "Decal1_Opacity",
		"Decal1_TilingU", "Decal1_TilingV", "Decal2_Map", "Decal2_Opacity", "Decal_Map_1", "Decal_Map_1_OffsetU", "Decal_Map_1_OffsetV", "Decal_Map_1_Opacity",
		"Decal_Map_1_Overlay", "Decal_Map_1_TilingU", "Decal_Map_2", "Decal_Map_2_OffsetU", "Decal_Map_2_OffsetV", "Decal_Map_2_Opacity", "Decal_map_1_TilingV", "Diffuse_Alpha",
		"Diffuse_Color", "Diffuse_Color2", "Diffuse_Color_F", "Diffuse_Map", "Diffuse_Map2", "Diffuse_Map_0", "Diffuse_Map_1", "Diffuse_Map_2",
		"Diffuse_Map_3", "Diffuse_Map_Luminosity", "Diffuse_Map_OffsetU", "Diffuse_Map_OffsetV", "Diffuse_Map_Tiling", "Diffuse_Map_TilingU", "Diffuse_Map_TilingV", "Diffuse_Scroll_Speed_U",
		"Diffuse_Scroll_Speed_V", "Diffuse_TilingU", "Diffuse_TilingV", "Diffuse_color", "Diffuse_color_0", "Diffuse_color_1", "Diffuse_color_2", "Diffuse_color_3",
		"Dust_Amount", "Dust_Color", "Environment_Map", "Environment_Map_Opacity", "Foliage_alphaClamp", "Foliage_color", "Glow_Color", "Glow_Falloff_Inversion",
		"Glow_Falloff_Power", "Glow_Map", "Glow_ScrollU", "Glow_ScrollV", "IR_Object_ID", "Main_Opacity", "Main_ScrollU", "Main_ScrollV",
		"Metal_Base_Shine", "Metal_Specular_Alpha", "Metal_Specular_Color", "Metal_Specular_Power", "Normal_Height", "Normal_Map", "Normal_Map_Height", "Normal_map_Tiling",
		"Pattern_map", "SSS_Falloff_Amt", "Self_Illumination", "Shift_U", "Shift_V", "Skin_Color_Hemoglobin", "Skin_Color_Melanin", "Skin_Color_Unscattered",
		"Skin_Specular_Gloss", "Skin_Translucent_Power", "Skin_Translucent_Ramp_Off", "Specular_Alpha", "Specular_Alpha2", "Specular_Amount", "Specular_Color", "Specular_Map",
		"Specular_Map_Tiling", "Specular_Power", "Specular_falloff", "Terrain_layer0_scale_offset", "Terrain_layer0_xform", "Terrain_layer1_scale_offset", "Terrain_layer1_xform", "Terrain_layer2_scale_offset",
		"Terrain_layer2_xform", "Terrain_layer3_xform", "Terrain_layer_spec_alpha", "Terrain_layer_spec_power", "Self_Illumination_Map", "Detail_Map", "Reflection_Amount", "Glass_Fresnel_Bias",
		"Normal_Map_1",
	};

	public static string Listing( List<GameMaterial> materials, IReadOnlyDictionary<uint, string> names )
	{
		var known = new Dictionary<uint, string>( names );
		foreach ( var name in Known ) known.TryAdd( Bytes.Hash( name ), name );
		string Named( uint hash ) => known.TryGetValue( hash, out var name ) ? name : $"#{hash:X8}";
		string F( float x ) => x.ToString( "0.####", CultureInfo.InvariantCulture );
		var lines = new List<string>();
		foreach ( var m in materials )
		{
			lines.Add( string.Join( '\t', "material", Named( m.Name ), $"shader {Named( m.Shader )}", $"flags {m.Flags:X}" ) );
			foreach ( var (slot, texture) in m.Textures ) lines.Add( string.Join( '\t', "\ttexture", Named( slot ), texture ) );
			foreach ( var (name, value) in m.Constants ) lines.Add( string.Join( '\t', "\tconstant", Named( name ), $"{F( value.X )} {F( value.Y )} {F( value.Z )}" ) );
		}
		return string.Join( '\n', lines );
	}
}
