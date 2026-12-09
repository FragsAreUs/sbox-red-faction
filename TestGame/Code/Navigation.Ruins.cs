using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>What breaking does to the network: Guerrilla never changes the mesh, it switches links off and takes a fallen building's navpoints away.</summary>
public sealed partial class Navigation
{
	/// <summary>Pieces that came off a building (rfg_destruction_event): their box in the building's space, and when.</summary>
	sealed class Breaking
	{
		public WorldBuilding Building;
		public Transform Place;
		public BBox Box;
		public float At;
		public int Passes;
	}

	readonly List<Breaking> _breakings = new();

	/// <summary>A building is fully destroyed at half of it lost, when its gameplay properties say nothing else (fully_destroyed_pct -1: 0.5).</summary>
	const float FullyDestroyed = 0.5f;

	void PiecesOff( WorldBuilding building, List<int> pieces )
	{
		if ( Scene.IsEditor || building?.Structure?.File is not { } file ) return;
		BBox box = default;
		bool any = false;
		foreach ( int n in pieces )
		{
			if ( n < 0 || n >= file.Pieces.Count ) continue;
			box = any ? box.AddBBox( file.Pieces[n].Box ) : file.Pieces[n].Box;
			any = true;
		}
		if ( any ) _breakings.Add( new Breaking { Building = building, Place = building.Place, Box = box, At = Time.Now } );
		// set_fully_destroyed RM 0x716FF0 → delete_all_navpoints_in_building RM 0xA3CF00; a repair gives none back
		if ( building.Structure.LostShare >= FullyDestroyed ) DeleteIn( building.Thing.Handle );
	}

	/// <summary>Every navpoint of a building goes, and its links with it (navpoint::free_this RM 0xA926F0).</summary>
	void DeleteIn( uint building )
	{
		bool any = false;
		foreach ( var point in _points.Values )
		{
			if ( point.Parent != building || point.Deleted ) continue;
			point.Deleted = true;
			any = true;
			foreach ( var link in point.Links.ToList() ) Unlink( point, link );
			if ( point.Cell >= 0 && ZoneOf( point.Cell ) is { } zone && zone.Attached.TryGetValue( Index( point.Cell ), out var list ) ) list.Remove( point );
		}
		if ( any ) Sets();
	}

	/// <summary>
	/// Each breaking is looked at 3, 9 and 27 s after it (dynamic_hole_requests_do_frame RM 0xB119E0), at most 2 a frame, as debris settles: the
	/// links through its box are switched off.
	/// </summary>
	void Ruins()
	{
		int done = 0;
		for ( int k = 0; k < _breakings.Count && done < 2; k++ )
		{
			var breaking = _breakings[k];
			float due = breaking.Passes switch { 0 => 3, 1 => 9, _ => 27 };
			if ( Time.Now - breaking.At < due ) continue;
			Through( breaking );
			done++;
			if ( ++breaking.Passes >= 3 ) _breakings.RemoveAt( k-- );
		}
	}

	/// <summary>
	/// The links a breaking went through (check_nav_links_against_destruction_event RM 0xB04190): its box grown 0.1 m, and 3.25 m each way along
	/// any side shorter than 7.5 m; of up to 32 navpoints in it, each link of one that isn't a transition to another that isn't, where it passes
	/// the box grown by the smaller radius, is switched off at both ends by destruction (1). Nothing switches it on again: it costs 2.5 times as
	/// much to walk, as the search has it.
	/// </summary>
	void Through( Breaking breaking )
	{
		var box = breaking.Box.Grow( 0.1f * M );
		var size = box.Size;
		var grow = new Vector3( size.x < 7.5f * M ? 3.25f * M : 0, size.y < 7.5f * M ? 3.25f * M : 0, size.z < 7.5f * M ? 3.25f * M : 0 );
		box = new BBox( box.Mins - grow, box.Maxs + grow );
		var place = breaking.Place;
		var found = new List<NavPoint>();
		foreach ( var point in _points.Values )
		{
			if ( point.Deleted || !box.Contains( place.PointToLocal( World( point.Pos ) ) ) ) continue;
			found.Add( point );
			if ( found.Count >= 32 ) break;
		}
		foreach ( var point in found )
		{
			if ( point.Type < 10 || point.Type == 11 ) continue;
			for ( int k = 0; k < point.Links.Count; k++ )
			{
				var link = point.Links[k];
				if ( link.Type == 11 ) continue;
				var grown = box.Grow( MathF.Min( point.Radius, link.Radius ) * M );
				if ( !SegmentMeets( grown, place.PointToLocal( World( point.Pos ) ), place.PointToLocal( World( link.Pos ) ) ) ) continue;
				point.LinkOff[k] |= 1;
				int back = link.Links.IndexOf( point );
				if ( back >= 0 ) link.LinkOff[back] |= 1;
			}
		}
	}

	/// <summary>Whether a segment meets a box (ix_linesegment_boundingbox), by slabs.</summary>
	static bool SegmentMeets( BBox box, Vector3 a, Vector3 b )
	{
		float from = 0, to = 1;
		for ( int axis = 0; axis < 3; axis++ )
		{
			float start = a[axis], way = b[axis] - a[axis], low = box.Mins[axis], high = box.Maxs[axis];
			if ( MathF.Abs( way ) < 1e-6f )
			{
				if ( start < low || start > high ) return false;
				continue;
			}
			float t0 = (low - start) / way, t1 = (high - start) / way;
			if ( t0 > t1 ) (t0, t1) = (t1, t0);
			from = MathF.Max( from, t0 );
			to = MathF.Min( to, t1 );
			if ( from > to ) return false;
		}
		return true;
	}
}
