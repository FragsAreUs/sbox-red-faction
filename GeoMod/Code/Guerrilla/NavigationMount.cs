using GeoMod.Formats;

namespace GeoMod.Guerrilla;

public partial class GuerrillaMount
{
	/// <summary>
	/// A zone's navigation meshes (people's and vehicles'), null if it has none. Read anew each time: a game keeps what it makes of them while the
	/// zone is in.
	/// </summary>
	public NavigationFile NavigationOf( string zone ) => ReadFile( zone + ".cterrain_pc" ) is { } terrain ? TerrainFile.Navigation( terrain ) : null;
}
