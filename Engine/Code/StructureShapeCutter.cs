namespace RedFaction;

/// <summary>Guerrilla's shape cutter, the damage its zones are made with (<see cref="ZoneShapeCutters"/>).</summary>
public sealed partial class Structure
{
	/// <summary>
	/// Each standing piece whose box a sphere reaches loses all its links and its ties to other buildings, as rfg_dyn_apply_shape_cutter
	/// (RM 0x733C40) does: it finds them with its shape's box tree (rfg_rbb_node::query_sphere), skips those flagged indestructible (0x20),
	/// removes each link (remove_link) and deletes its dynamic link (rfg_mover_delete_dynamic_link). Its hold on the ground it keeps: nothing
	/// there touches a world anchor. Settle after. Returns how many pieces it reached.
	/// </summary>
	/// <param name="at">Where, in the building's space.</param>
	public int ShapeCut( Vector3 at, float radius )
	{
		// Cut, even where it reached nothing: it isn't as its zone has it, and stays so
		Touched = true;
		int reached = 0;
		for ( int n = 0; n < _part.Length; n++ )
		{
			var piece = File.Pieces[n];
			if ( _part[n] != 0 || (piece.Flags & Unbreakable) != 0 || piece.Box.ClosestPoint( at ).Distance( at ) > radius ) continue;
			reached++;
			_hit[n] = at;
			foreach ( int link in piece.Links ) Break( link );
			CutTies( n );
		}
		return reached;
	}
}
