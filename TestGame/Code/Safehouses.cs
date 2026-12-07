using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's safehouses as places to come back to after dying (safehouse_find_spawn_safehouse, Re-Mars-tered 0xA6B660): the nearest by x and y
/// of those enabled. Each one's spot is its own player_start, else the nearest player_start within 50 m, else its own place
/// (safehouse_get_start_pos_orient 0xA6B860). Ours: of all of them, as there is no campaign yet to make them visible (+0x9C, false on all in the
/// zones), and not only those in the district he died in (district_get_from_pos is still to read).
/// </summary>
public static class Safehouses
{
	/// <summary>How near a player_start has to be to a safehouse without one of its own (0x1311000), in metres.</summary>
	const float StartWithin = 50;
	const float M = 39.37f;

	static Task<List<Transform>> s_spots;
	static string s_edition;

	/// <summary>Their spots, read once from every zone's objects.</summary>
	public static Task<List<Transform>> Read()
	{
		if ( s_spots is null || s_edition != Edition.Ident )
		{
			s_edition = Edition.Ident;
			s_spots = ReadAll();
		}
		return s_spots;
	}

	/// <summary>Where he comes back after dying at a place: null until they are read, or if there are none.</summary>
	public static Transform? SpotFor( Vector3 at )
	{
		if ( Read() is not { IsCompletedSuccessfully: true } read || read.Result.Count == 0 ) return null;
		return read.Result.MinBy( x => x.Position.WithZ( 0 ).Distance( at.WithZ( 0 ) ) );
	}

	static async Task<List<Transform>> ReadAll()
	{
		var spots = new List<Transform>();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount is null ) return spots;
		// Each p_ zone holds its zone's safehouses again
		var zones = mount.Resources.Select( x => x.Path ).Where( x => x.Contains( "/zones/" ) && x.EndsWith( ".objects" ) )
			.Select( x => x[(x.LastIndexOf( '/' ) + 1)..^".objects".Length] ).Where( x => !x.StartsWith( "p_" ) ).Distinct().ToList();
		var houses = new List<ZoneSpawns.Thing>();
		var starts = new List<ZoneSpawns.Thing>();
		foreach ( var zone in zones )
			foreach ( var thing in await ZoneSpawns.ReadOnce( zone ) )
			{
				if ( thing.Kind == "object_safehouse" ) houses.Add( thing );
				else if ( thing.Kind == "player_start" ) starts.Add( thing );
			}
		foreach ( var house in houses )
		{
			if ( house.Number( "enabled", 1 ) == 0 ) continue;
			var own = starts.FirstOrDefault( x => x.Parent == house.Handle );
			var near = own ?? starts.Where( x => x.Place.Position.Distance( house.Place.Position ) < StartWithin * M ).MinBy( x => x.Place.Position.Distance( house.Place.Position ) );
			spots.Add( (near ?? house).Place );
		}
		return spots;
	}
}
