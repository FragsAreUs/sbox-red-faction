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

	/// <summary>How many times over, at most, a link or tie that what a cut left hangs on is made twice as strong.</summary>
	const int MostStrengthened = 12;

	/// <summary>
	/// What the cutters left is the building as its zone has it, and stands so. The links and ties the weight test (<see cref="Evaluate"/>)
	/// would break as it is are made twice as strong, again and again, until they carry it; then what of it leans is as far over as it may
	/// be before it tips (<see cref="Tears"/>), as when it was whole. Ours: what is cut is tested as the building loads, and ours broke what a
	/// cut left with too little holding it and tore off what hangs out past the cut, as the walkways and stairs by terr01_03_12's pipes,
	/// which stand in Guerrilla; whether Guerrilla's stress pass looks at a mover its zone's cutter cut wasn't read. Damage after weakens
	/// them as any. Asked once they cut it, after what came loose is removed.
	/// </summary>
	public void StandsAsCut()
	{
		for ( int round = 0; round < MostStrengthened; round++ )
		{
			// The copy shares the ties: what its test breaks of them is put back
			var ties = new float[_ties.Count];
			for ( int n = 0; n < ties.Length; n++ ) ties[n] = _ties[n].Left;
			var copy = Copy();
			copy.Evaluate();
			bool weak = false;
			for ( int n = 0; n < _left.Length; n++ )
			{
				if ( copy._left[n] > 0 || _left[n] <= 0 || _left[n] >= float.MaxValue ) continue;
				_left[n] = MathF.Min( _left[n] * 2, float.MaxValue / 2 );
				_leftWhole[n] = MathF.Max( _leftWhole[n], _left[n] );
				weak = true;
			}
			for ( int n = 0; n < ties.Length; n++ )
			{
				var tie = _ties[n];
				bool broke = tie.Left <= 0 && ties[n] > 0 && ties[n] < float.MaxValue;
				tie.Left = broke ? MathF.Min( ties[n] * 2, float.MaxValue / 2 ) : ties[n];
				tie.Whole = MathF.Max( tie.Whole, tie.Left );
				weak |= broke;
			}
			if ( !weak ) break;
		}
		_tipsWhole ??= TipsWhole();
		foreach ( var (step, ratio, _) in AllTips( null ) ) _tipsWhole[step] = MathF.Max( _tipsWhole[step], ratio );
	}
}
