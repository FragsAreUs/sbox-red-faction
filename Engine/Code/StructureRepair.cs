namespace RedFaction;

/// <summary>Guerrilla's repair, the repair tool's: links near a place get their strength back, and what came off them comes back.</summary>
public sealed partial class Structure
{
	/// <summary>What each broken link has got back of its strength: it holds again once that is all it had whole.</summary>
	float[] _mending;

	/// <summary>
	/// Repairs what stands within reach of a place, as Guerrilla's rfg_dyn_apply_repair (RM 0x733FE0) does. Each link of each piece there gets
	/// back so much strength, up to what it had whole. A broken link holds again only once it has all of it (restore_link), and then the piece
	/// at its other end comes back if it had come off (fade_subpiece, RM 0x7342F7). Guerrilla finds the pieces with its shape's box tree
	/// (rfg_rbb_node::query_sphere), taken here as those that stand and whose box is within reach. Glass doesn't come back: Guerrilla deletes a
	/// shattered pane and nothing in its repair makes one again. Anchors to the ground aren't repaired: nothing read of it does.
	/// What a piece that came back lay with lets go of it; Settle then sets apart what that leaves in pieces.
	/// Returns the pieces that came back, each with the part it was in.
	/// </summary>
	/// <param name="amount">How much strength each link gets back, as link strengths are counted: area × LinkStrength × 1,000.</param>
	public List<(int Piece, int Was)> Repair( Vector3 at, float radius, float amount )
	{
		var back = new List<(int, int)>();
		_mending ??= new float[_left.Length];
		var near = new List<int>();
		for ( int n = 0; n < _part.Length; n++ )
			if ( _part[n] == 0 && File.Pieces[n].Box.ClosestPoint( at ).Distance( at ) <= radius ) near.Add( n );
		foreach ( int n in near )
			foreach ( int link in File.Pieces[n].Links )
			{
				float whole = _leftWhole[link];
				if ( whole >= float.MaxValue ) continue;
				if ( _left[link] > 0 )
				{
					_left[link] = MathF.Min( whole, _left[link] + amount );
					continue;
				}
				_mending[link] = MathF.Min( whole, _mending[link] + amount );
				int other = Other( link, n );
				if ( _mending[link] < whole || IsGlass( other ) && _part[other] != 0 ) continue;
				if ( _part[other] != 0 )
				{
					back.Add( (other, _part[other]) );
					_part[other] = 0;
					_push[other] = default;
					_hit[other] = null;
					// It leaves what it lay with, which may fall apart without it
					foreach ( int its in File.Pieces[other].Links )
					{
						if ( _left[its] <= 0 || _left[its] >= float.MaxValue || _part[Other( its, other )] == 0 ) continue;
						_left[its] = 0;
						_broken.Add( _part[Other( its, other )] );
					}
				}
				_left[link] = whole;
				_mending[link] = 0;
			}
		return back;
	}
}
