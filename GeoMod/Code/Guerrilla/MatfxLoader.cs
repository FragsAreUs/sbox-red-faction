using System.Globalization;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// Guerrilla's material effects for game code (matfx.xtbl and its vfx_*_matfx.mat_pc materials): mount://rfg/matfx.txt. A line each, its parts with tabs
/// between, the first what it is:
///   effect, its name
///   layer, "base" (the model's own material) or its material's shader's name, then its layer flags (matfx.xtbl's Stencil_write and Additive_blending,
///     the only two Guerrilla reads: find_or_create_map_library_entry RM 0x6F1BDB), with commas between; for a material its material flags (0 opaque,
///     1 see-through, 2 cut out), its textures as slot=texture with commas between, and its constants as name=x y z w with commas between.
/// Slots, constants and shaders are named by the hashes of the names the shaders have; one not known keeps its hash.
/// </summary>
public class MatfxLoader : ResourceLoader<GuerrillaMount>
{
	/// <summary>The shaders' names the materials name by hash.</summary>
	static readonly string[] s_shaders = { "rfg-mp-animated", "rfg-vfx-heal", "rfg-vfx-item-glint", "rfg-vfx-nano-damage", "rfg-vfx-repair-dissolve", "rfg-vfx-stealth-mask" };

	/// <summary>The shaders' textures' and constants' names.</summary>
	static readonly string[] s_names =
	{
		"FringeMap", "Diffuse_Map", "Diffuse_Map2", "Distort_Map", "Alpha_Map", "Diffuse_Color", "Diffuse_Color2", "Alpha_1", "Alpha_2", "Diffuse_Map2_TilingU",
		"Diffuse_Map2_TilingV", "Diffuse_Map_OffsetU", "Diffuse_Map_OffsetV", "illum_cycle", "Diffuse_Map_Amount", "Sweep_Color_A", "Sweep_Color_B",
		"Distort_Map_TileU", "Distort_Map_TileV", "Alpha_Map_TileU", "Alpha_Map_TileV", "Glow_Color_1", "Glow_Color_2", "Edge_Glow_pct"
	};

	protected override object Load()
	{
		var named = new Dictionary<uint, string>();
		foreach ( var name in s_shaders ) named.TryAdd( Bytes.Hash( name ), name );
		foreach ( var name in s_names ) named.TryAdd( Bytes.Hash( name ), name );

		var lines = new List<string>();
		foreach ( var effect in Table.Elements( Table.Rows( Host.TableText( "matfx.xtbl" ) ), "Effect" ) )
		{
			lines.Add( $"effect\t{Table.First( effect, "Name" )}" );
			foreach ( var layer in Table.Elements( Table.First( effect, "Layers" ), "Layer" ) )
			{
				var type = Table.First( layer, "Type" );
				var flags = string.Join( ',', Table.Elements( Table.First( layer, "Flags" ), "Flag" ) );
				var material = Table.First( type, "Material" );
				if ( string.IsNullOrEmpty( material ) )
				{
					lines.Add( $"layer\tbase\t{flags}" );
					continue;
				}
				var file = Table.WithoutEnding( Table.First( Table.First( material, "Name" ), "Filename" ) ) + ".mat_pc";
				int.TryParse( Table.First( material, "Index" ), out int index );
				var materials = Host.ReadFile( file ) is { } bytes ? GameMaterial.ReadFile( bytes ) : new List<GameMaterial>();
				if ( index < 0 || index >= materials.Count )
				{
					Log.Warning( $"matfx: {file} has no material {index}" );
					continue;
				}
				var m = materials[index];
				var textures = new List<string>();
				foreach ( var (slot, texture) in m.Textures ) textures.Add( $"{NameOf( named, slot )}={texture}" );
				var constants = new List<string>();
				foreach ( var (name, value) in m.Constants )
					constants.Add( $"{NameOf( named, name )}={Number( value.X )} {Number( value.Y )} {Number( value.Z )} {Number( m.Fourths.GetValueOrDefault( name ) )}" );
				lines.Add( $"layer\t{NameOf( named, m.Shader )}\t{flags}\t{m.Flags}\t{string.Join( ',', textures )}\t{string.Join( ',', constants )}" );
			}
		}
		return string.Join( '\n', lines );
	}

	static string NameOf( Dictionary<uint, string> named, uint hash ) => named.GetValueOrDefault( hash, hash.ToString( "x8" ) );

	static string Number( float value ) => value.ToString( "0.#####", CultureInfo.InvariantCulture );
}
