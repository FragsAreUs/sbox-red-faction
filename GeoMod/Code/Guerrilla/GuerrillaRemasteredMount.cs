namespace GeoMod.Guerrilla;

/// <summary>
/// Red Faction: Guerrilla Re-Mars-tered: everything <see cref="GuerrillaMount"/> has of the Steam Edition, at mount://rfgr/ instead. Its files are of
/// later versions, which the readers know by themselves, and its buildings lie in containers of an archive of their own too.
/// </summary>
public class GuerrillaRemasteredMount : GuerrillaMount
{
	public override string Ident => "rfgr";
	public override string Title => "Red Faction: Guerrilla Re-Mars-tered";
	protected override long AppId => 667720;
	protected override string Archives => "data";

	protected override bool HasContainers( string archive ) => base.HasContainers( archive ) || archive == "chunks.vpp_pc";
}
