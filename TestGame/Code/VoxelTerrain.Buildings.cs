using RedFaction;

namespace RfgMountTest;

/// <summary>
/// Buildings over the zone that is voxels. A building's pieces hold on to the ground they stand on when it is made (WorldStreamer's OnGround,
/// <see cref="Structure"/>); a piece a cut has taken that ground from under lets go of it (<see cref="Structure.LetGo"/>), and what then no longer
/// leads to the ground comes loose and falls, as when a blast breaks it off. Only what stood on the ground as the file has it lets go: what stands
/// on a rock or on another building isn't the ground's. Looked at once the ground the cuts changed is solid, so that what comes loose lands in the
/// crater rather than on the ground as it was.
/// </summary>
public sealed partial class VoxelTerrain
{
	/// <summary>How far round a cut, beyond its radius, buildings are looked at, in inches.</summary>
	const float UndermineWithin = 2 * M;
	/// <summary>How far above the ground a piece's bottom may be and still stand on it, in inches: WorldStreamer's own.</summary>
	const float StandsWithin = 4;

	/// <summary>Cuts in the world whose buildings aren't looked at yet.</summary>
	readonly List<(Vector3 At, float Radius)> _undermined = new();

	/// <summary>Lets go of what the cuts took the ground from under, once the ground they changed is solid.</summary>
	void Undermine( WorldStreamer world, Zone zone )
	{
		if ( _undermined.Count == 0 || !zone.Ready || _job is not null || zone.ColumnsToMake.Count > 0 || zone.BlocksToMake.Count > 0 ) return;
		if ( !_cuts.TryGetValue( zone.Name, out var cuts ) || cuts.Count == 0 )
		{
			_undermined.Clear();
			return;
		}
		var seen = new HashSet<WorldBuilding>();
		foreach ( var (at, radius) in _undermined )
			foreach ( var (building, _) in world.BuildingsNear( at, radius + UndermineWithin ) )
			{
				if ( !seen.Add( building ) ) continue;
				int let = building.Structure.LetGo( box =>
				{
					var placed = box.Transform( building.Place );
					return OnGround( zone, cuts, placed, false ) && !OnGround( zone, cuts, placed, true );
				} );
				if ( let > 0 )
				{
					Log.Info( $"voxel terrain: {building.Thing.Name} lost the ground under {let} pieces" );
					building.Settle();
				}
			}
		_undermined.Clear();
	}

	/// <summary>Whether a box in the world reaches the zone's ground, as the file has it or as the cuts left it: WorldStreamer's five places.</summary>
	static bool OnGround( Zone zone, List<VoxelGround.Cut> cuts, BBox box, bool cut )
	{
		var corner = zone.Data.Corner;
		foreach ( var at in new[] { box.Center, box.Mins, box.Maxs, new Vector3( box.Mins.x, box.Maxs.y ), new Vector3( box.Maxs.x, box.Mins.y ) } )
		{
			if ( zone.Data.HeightAt( at ) is not { } height ) continue;
			if ( cut ) height = VoxelGround.Lowered( cuts, at - corner, height - corner.z ) + corner.z;
			if ( box.Mins.z < height + StandsWithin ) return true;
		}
		return false;
	}
}
