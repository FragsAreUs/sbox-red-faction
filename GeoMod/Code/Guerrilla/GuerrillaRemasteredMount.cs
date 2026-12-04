namespace GeoMod.Guerrilla;

/// <summary>
/// Red Faction: Guerrilla Re-Mars-tered: everything <see cref="GuerrillaMount"/> has of the Steam Edition, at mount://rfgr/ instead. Its files are of
/// later versions, which the readers know by themselves, and its buildings lie in containers of chunks.vpp_pc.
/// </summary>
public class GuerrillaRemasteredMount : GuerrillaMount
{
	public override string Ident => "rfgr";
	public override string Title => "Red Faction: Guerrilla Re-Mars-tered";
	protected override long AppId => 667720;
	protected override string Archives => "data";

	/// <summary>
	/// Re-Mars-tered's own ground shaders (rl_terrain_height_mesh_t, _blend_t, rl_terrain_sidemap_t) never read
	/// Terrain_layer_spec_alpha or _power, and its layer textures' alpha means something else: nearly all 255, and
	/// (1 − alpha) × 1000 is a sand glint added over the colour toward the horizon. Read as the Steam Edition's, the
	/// near ground came out glossy against the matte far ground, with straight seams between. So it stays matte here.
	/// </summary>
	protected override bool GroundShines => false;

	/// <summary>
	/// Its blend maps have the same format number as the Steam Edition's but red and blue the other way round (94 of 102 zones;
	/// the other 8 have equal red and blue): read as the Steam Edition's, layers 1 and 3 change places with each other's weights.
	/// </summary>
	protected override bool BlendMapsSwapped => true;

}
