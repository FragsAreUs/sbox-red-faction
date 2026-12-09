namespace RedFaction;

/// <summary>
/// Guerrilla's dynamic links: a piece of one building held up by a piece of another (a wall on a tower, a walkway between two). The building
/// nearer the ground (the lower anchor_depth, rfg_dyn_link_get_state 0x724250) holds the other's piece as the ground does: what leads to it
/// stands while the link is whole and the piece at its other end still stands (rfg_dyn_collect_unanchored_pieces 0x72CA80).
/// </summary>
public sealed partial class Structure
{
	sealed class Linked
	{
		public int Piece;
		public float Whole, Left;
		public Func<Vector3?> Holds;
	}

	readonly List<Linked> _ties = new();

	/// <summary>
	/// Ties a piece to another building's. Its strength is the link's area by the piece's material's link strength, as Guerrilla's own links
	/// (rfg_shape_calc_link_strength 0x720320; it takes the weaker of the two materials: ours takes this piece's, the other's isn't loaded).
	/// </summary>
	/// <param name="area">The link's yield_limit: an area in square metres.</param>
	/// <param name="holds">Where the piece at its other end holds it, in this building, or null once that piece has fallen.</param>
	public void Tie( int piece, float area, Func<Vector3?> holds )
	{
		if ( piece < 0 || piece >= _part.Length ) return;
		var its = File.Pieces[piece];
		float whole = (its.Flags & Unbreakable) != 0 ? float.MaxValue : MathF.Max( 1f, area * its.Strength );
		_ties.Add( new Linked { Piece = piece, Whole = whole, Left = whole, Holds = holds } );
	}

	/// <summary>Whether a piece stands by another building: tied to it, the tie whole and the other end standing.</summary>
	bool Tied( int piece )
	{
		foreach ( var tie in _ties )
			if ( tie.Piece == piece && tie.Left > 0 && tie.Holds() is not null ) return true;
		return false;
	}

	/// <summary>
	/// What hangs on a piece's ties weighs on them as on its own links, and too much breaks them: Guerrilla's stress pass carries links
	/// between movers as it does a mover's own (rfg_dyn_collect_unanchored_pieces 0x72CA80). Ours: the turning force against the ties' strength,
	/// as Press and Share weigh links, from where the nearest tie holds it.
	/// </summary>
	void HangOnTies( List<int> first, Load[] loads )
	{
		if ( _ties.Count == 0 ) return;
		foreach ( int n in first )
		{
			if ( _anchored[n] ) continue;
			var piece = File.Pieces[n];
			loads[n].Add( piece.Mass, piece.Centre );
			float yield = 0, lever = float.MaxValue;
			foreach ( var tie in _ties )
			{
				if ( tie.Piece != n || tie.Left <= 0 || tie.Holds() is not { } at ) continue;
				yield = MathF.Min( float.MaxValue, yield + tie.Left );
				lever = MathF.Min( lever, Lever( at, loads[n].Centre ) );
			}
			if ( yield <= 0 || yield >= float.MaxValue ) continue;
			float force = lever * WeightTimes * ForceTimes * loads[n].Mass * Gravity;
			if ( force <= yield ) continue;
			foreach ( var tie in _ties )
				if ( tie.Piece == n ) tie.Left = 0;
			_broken.Add( 0 );
			Touched = true;
		}
	}

	/// <summary>Whether any of its pieces is tied to another building.</summary>
	public bool HasTies => _ties.Count > 0;

	/// <summary>
	/// Something that held it fell: what stands is looked at again if the other end of a whole tie has fallen, and what hangs on the
	/// ties that are left is weighed again (HangOnTies), though nothing of its own was hit. Asked of each building as it becomes solid, so it is
	/// <see cref="Touched"/> only if a tie's other end fell: each was tested every frame, and none let go of far away (WorldStreamer.MakeSolid).
	/// </summary>
	public void Recheck()
	{
		if ( _ties.Any( x => x.Left > 0 && x.Holds() is null ) )
		{
			_broken.Add( 0 );
			Touched = true;
		}
		_standingBroke = true;
	}

	/// <summary>Damage to a piece wears its ties as its own links. Returns whether one broke.</summary>
	bool WearTies( int piece, float damage )
	{
		bool broke = false;
		foreach ( var tie in _ties )
		{
			if ( tie.Piece != piece || tie.Left <= 0 || tie.Left >= float.MaxValue ) continue;
			tie.Left -= LinkDamage * damage;
			if ( tie.Left > 0 ) continue;
			_broken.Add( _part[piece] );
			broke = true;
		}
		return broke;
	}

	/// <summary>Cuts a piece's ties, as a blast cuts all its links (rfg_dyn_apply_shape_cutter 0x733C40). Returns whether one was whole.</summary>
	bool CutTies( int piece )
	{
		bool cut = false;
		foreach ( var tie in _ties )
		{
			if ( tie.Piece != piece || tie.Left <= 0 || tie.Left >= float.MaxValue ) continue;
			tie.Left = 0;
			_broken.Add( _part[piece] );
			cut = true;
		}
		return cut;
	}
}
