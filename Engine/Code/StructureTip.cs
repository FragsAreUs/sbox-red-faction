namespace RedFaction;

/// <summary>Whether what still stands of a building is over what holds it. Guerrilla has no such rule: there a building only falls once what is left of it is too weak.</summary>
public sealed partial class Structure
{
	/// <summary>How far apart the heights it is looked at are, in metres, and how many there are at most.</summary>
	const float TipStep = 0.75f;
	const int MostSteps = 24;
	/// <summary>How much of its strength a link has when it is pulled apart by what tips, and how heavy (in kilograms) that has to be.</summary>
	const float Pulled = 0.25f, TipsFrom = 2000;

	/// <summary>How easily buildings tip over: 1 as they weigh, 0 not at all.</summary>
	[ConVar( "rfg_tipping", Min = 0, Max = 5 )]
	public static float TipTimes { get; set; } = 1;

	/// <summary>Where something is held: the box there, seen from above, and how strongly.</summary>
	readonly record struct Hold( int Link, Vector2 From, Vector2 To, float Strength )
	{
		public Vector2 Middle => (From + To) / 2;
	}

	/// <summary>How much further over than when it was whole something has to be.</summary>
	const float MoreThanWhole = 1.5f;

	readonly float[] _leftWhole;
	readonly bool[] _anchoredWhole;
	/// <summary>How near to tipping over it was at each height when it was whole: what leans on something else does so by itself.</summary>
	float[] _tipsWhole;

	Structure( Structure from )
	{
		File = from.File;
		(_left, _hold, _part, _anchored) = (from._left.ToArray(), from._hold, from._part.ToArray(), from._anchored.ToArray());
		(_push, _hit) = (new Vector3[_part.Length], new Vector3?[_part.Length]);
		(_leftWhole, _anchoredWhole, _tipsWhole, _parts) = (from._leftWhole, from._anchoredWhole, from._tipsWhole, from._parts);
		_ties = from._ties;
	}

	/// <summary>As it is now, to look at while this one goes on.</summary>
	public Structure Copy() => new( this );

	/// <summary>The links that hold a part of it that hangs over too far; none if nothing does.</summary>
	/// <param name="lies">What lies on each piece, in kilograms.</param>
	public List<int> Tears( float[] lies = null )
	{
		if ( TipTimes <= 0 ) return new();
		_tipsWhole ??= TipsWhole();
		float worst = 0;
		List<Hold> tears = null;
		foreach ( var (step, ratio, holds) in AllTips( lies ) )
		{
			float its = ratio / MathF.Max( 1 / TipTimes, _tipsWhole[step] * MoreThanWhole );
			if ( its > worst ) (worst, tears) = (its, holds);
		}
		return worst < 1 ? new() : tears.Select( x => x.Link ).Distinct().ToList();
	}

	/// <summary>Takes over what a copy found out.</summary>
	public void Learn( Structure copy ) => _tipsWhole = copy._tipsWhole;

	/// <summary>Breaks links; Settle then sets loose what they held.</summary>
	public void Tear( List<int> links )
	{
		foreach ( int link in links ) Break( link );
	}

	float[] TipsWhole()
	{
		var whole = new Structure( this );
		_leftWhole.CopyTo( whole._left, 0 );
		_anchoredWhole.CopyTo( whole._anchored, 0 );
		Array.Clear( whole._part );
		whole.TakeLoose();
		var most = new float[MostSteps + 2];
		foreach ( var (step, ratio, _) in whole.AllTips( null ) ) most[step] = MathF.Max( most[step], ratio );
		return most;
	}

	IEnumerable<(int Step, float Ratio, List<Hold> Holds)> AllTips( float[] lies )
	{
		var standing = new List<int>();
		for ( int n = 0; n < _part.Length; n++ )
			if ( _part[n] == 0 ) standing.Add( n );
		if ( standing.Count < 2 ) yield break;
		float low = File.Pieces.Min( x => x.Centre.z ), high = File.Pieces.Max( x => x.Centre.z );
		float step = MathF.Max( TipStep * M, (high - low) / MostSteps );
		for ( int n = 0; n <= MostSteps && low + (n + 0.5f) * step < high; n++ )
			foreach ( var (ratio, holds) in Tips( standing, low + (n + 0.5f) * step, lies ) ) yield return (n, ratio, holds);
	}

	/// <summary>The parts above a height that aren't over what holds them there.</summary>
	IEnumerable<(float Ratio, List<Hold> Holds)> Tips( List<int> standing, float height, float[] lies )
	{
		// One height is done with before the next one is asked
		var seen = Unseen();
		foreach ( int from in standing )
		{
			if ( seen[from] || File.Pieces[from].Centre.z < height ) continue;
			seen[from] = true;
			var group = new List<int> { from };
			var holds = new List<Hold>();
			float mass = 0;
			Vector2 centre = default;
			bool held = false;
			for ( int n = 0; n < group.Count; n++ )
			{
				var piece = File.Pieces[group[n]];
				float its = piece.Mass + (lies is null ? 0 : lies[group[n]]);
				mass += its;
				centre += new Vector2( piece.Centre.x, piece.Centre.y ) * its;
				// What is in the ground itself doesn't tip
				held |= _anchored[group[n]];
				foreach ( int link in piece.Links )
				{
					if ( !Carries( link ) ) continue;
					int other = Other( link, group[n] );
					if ( _part[other] != 0 ) continue;
					if ( File.Pieces[other].Centre.z < height ) holds.Add( HoldOf( link, piece.Box, File.Pieces[other].Box ) );
					else if ( !seen[other] )
					{
						seen[other] = true;
						group.Add( other );
					}
				}
			}
			if ( held || holds.Count == 0 || mass < TipsFrom || holds.Any( x => x.Strength >= float.MaxValue ) ) continue;
			centre /= mass;
			var (over, edge) = Over( centre, holds );
			if ( over <= 0 ) continue;
			var way = (centre - edge) / over;
			float holdsBack = 0;
			foreach ( var hold in holds ) holdsBack += hold.Strength * MathF.Max( 0, (edge - hold.Middle).Dot( way ) ) / M;
			float pulls = mass * Gravity * over / M;
			yield return (pulls / MathF.Max( 1, holdsBack * Pulled ), holds);
		}
	}

	Hold HoldOf( int link, BBox a, BBox b )
	{
		var from = new Vector2( MathF.Max( a.Mins.x, b.Mins.x ), MathF.Max( a.Mins.y, b.Mins.y ) );
		var to = new Vector2( MathF.Min( a.Maxs.x, b.Maxs.x ), MathF.Min( a.Maxs.y, b.Maxs.y ) );
		// Two that don't overlap are held half way
		if ( from.x > to.x ) from.x = to.x = (from.x + to.x) / 2;
		if ( from.y > to.y ) from.y = to.y = (from.y + to.y) / 2;
		return new Hold( link, from, to, link < 0 ? 0 : _left[link] );
	}

	/// <summary>How far out of what holds it a place is, and where that ends towards it.</summary>
	static (float Over, Vector2 Edge) Over( Vector2 place, List<Hold> holds )
	{
		var points = new List<Vector2>();
		foreach ( var hold in holds )
		{
			points.Add( hold.From );
			points.Add( hold.To );
			points.Add( new Vector2( hold.From.x, hold.To.y ) );
			points.Add( new Vector2( hold.To.x, hold.From.y ) );
		}
		var around = Around( points );
		if ( around.Count > 2 )
		{
			bool within = true;
			for ( int n = 0; n < around.Count; n++ )
				within &= Turn( around[n], around[(n + 1) % around.Count], place ) >= 0;
			if ( within ) return (0, place);
		}
		float least = float.MaxValue;
		Vector2 edge = default;
		for ( int n = 0; n < around.Count; n++ )
		{
			var (a, b) = (around[n], around[(n + 1) % around.Count]);
			float along = (b - a).LengthSquared > 0 ? ((place - a).Dot( b - a ) / (b - a).LengthSquared).Clamp( 0, 1 ) : 0;
			var near = a + (b - a) * along;
			float away = (place - near).Length;
			if ( away < least ) (least, edge) = (away, near);
		}
		return (least, edge);
	}

	/// <summary>What a tall part that came off goes on leaning on: where, the way it goes over, and the pieces that meet there.</summary>
	public readonly record struct Pivot( Vector3 Place, Vector3 Way, int Piece, int Stump );

	/// <summary>How far a part's weight must be off what it stood on for that to tell the way it goes over, and how far it is put off if it isn't, in metres.</summary>
	const float TellsFrom = 0.05f, PutOff = 0.3f;

	/// <summary>How high the foot of a part is and how much below it may be crushed, in metres.</summary>
	const float FootHeight = 1.5f, CrushedHeight = 1;

	/// <summary>Where a part that came off what stands tips over: on the edge of what it stood on, to the side where that is missing.</summary>
	/// <param name="centre">The middle of its weight.</param>
	public Pivot? PivotOf( List<int> pieces, Vector3 centre )
	{
		var holds = new List<(Hold Hold, int Piece, int Stump, float Height, float Area)>();
		foreach ( int n in pieces )
			foreach ( int link in File.Pieces[n].Links )
			{
				int other = Other( link, n );
				if ( _left[link] > 0 || _part[other] != 0 || File.Pieces[other].Centre.z >= File.Pieces[n].Centre.z ) continue;
				holds.Add( (HoldOf( link, File.Pieces[n].Box, File.Pieces[other].Box ), n, other, Between( File.Pieces[n].Box, File.Pieces[other] ).z, MathF.Max( 0.01f, File.Links[link].Area )) );
			}
		float low = pieces.Min( n => File.Pieces[n].Box.Mins.z );
		// What it stood on may be crushed, with more that stands right below
		if ( holds.Count == 0 )
			foreach ( int n in pieces )
			{
				if ( File.Pieces[n].Box.Mins.z > low + FootHeight * M ) continue;
				var near = File.Pieces[n].Box.Grow( CrushedHeight * M );
				for ( int other = 0; other < _part.Length; other++ )
					if ( _part[other] == 0 && File.Pieces[other].Centre.z < File.Pieces[n].Centre.z && near.Overlaps( File.Pieces[other].Box ) )
						holds.Add( (HoldOf( -1, File.Pieces[n].Box, File.Pieces[other].Box ), n, other, (File.Pieces[n].Box.Mins.z + File.Pieces[other].Box.Maxs.z) / 2, 1) );
			}
		if ( holds.Count == 0 ) return null;
		// What it stood on counts, not what it came off beside it
		var under = holds.Where( x => x.Hold.From.x < x.Hold.To.x && x.Hold.From.y < x.Hold.To.y ).ToList();
		if ( under.Count > 0 ) holds = under;
		float area = 0, height = 0;
		Vector2 middle = default, at = new( centre.x, centre.y );
		foreach ( var hold in holds )
		{
			area += hold.Area;
			middle += hold.Hold.Middle * hold.Area;
			height += hold.Height * hold.Area;
		}
		(middle, height) = (middle / area, height / area);
		var (over, edge) = Over( at, holds.Select( x => x.Hold ).ToList() );
		var (place, way) = (edge, at - edge);
		if ( over < TellsFrom * M )
		{
			// It stands on what it stood on, but that didn't hold
			(place, way) = (middle, at - middle);
			if ( way.Length < TellsFrom * M ) way = Vector2.FromRadians( Game.Random.Float( 0, MathF.PI * 2 ) );
			if ( (at - middle).Length < PutOff * M ) place = at - way.Normal * PutOff * M;
		}
		float tall = centre.z - height;
		if ( tall <= (at - place).Length ) return null;
		var nearest = holds.MinBy( x => (x.Hold.Middle - place).LengthSquared );
		return new Pivot( new Vector3( place.x, place.y, height ), new Vector3( way.Normal.x, way.Normal.y, 0 ), nearest.Piece, nearest.Stump );
	}

	/// <summary>What stands within a box, and isn't in the ground, comes off.</summary>
	public void Crumble( BBox box )
	{
		for ( int n = 0; n < _part.Length; n++ )
			if ( _part[n] == 0 && !_anchored[n] && (File.Pieces[n].Flags & Unbreakable) == 0 && box.Contains( File.Pieces[n].Centre ) ) ComeOff( n );
	}

	static float Turn( Vector2 a, Vector2 b, Vector2 c ) => (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

	/// <summary>The outermost of some places, in order to the left.</summary>
	static List<Vector2> Around( List<Vector2> points )
	{
		var sorted = points.Distinct().OrderBy( x => x.x ).ThenBy( x => x.y ).ToList();
		if ( sorted.Count < 3 ) return sorted;
		var hull = new List<Vector2>();
		for ( int side = 0; side < 2; side++ )
		{
			int first = hull.Count;
			foreach ( var point in sorted )
			{
				while ( hull.Count >= first + 2 && Turn( hull[^2], hull[^1], point ) <= 0 ) hull.RemoveAt( hull.Count - 1 );
				hull.Add( point );
			}
			hull.RemoveAt( hull.Count - 1 );
			sorted.Reverse();
		}
		return hull;
	}
}
