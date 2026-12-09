namespace RedFaction;

/// <summary>
/// What holds a building together, by Guerrilla's rules: its links, its hold on the ground, and which pieces go with which. No physics or drawing here.
/// Places are the building's own, in inches; radii are too.
/// </summary>
public sealed partial class Structure
{
	const float M = 39.37f;
	const int NeverAnchored = 0x44, Unbreakable = 0x20, Glass = 0x40;
	/// <summary>How far above the ground a piece's lowest point may be and still stand on it.</summary>
	const float GroundReach = 4f;
	/// <summary>How far above a building's origin the ground is looked for.</summary>
	const float SlopeReach = 4 * M;
	/// <summary>Links lose this much of the damage for each square metre; what holds on to the ground and is bigger than that (in metres) keeps them.</summary>
	const float LinkDamage = 15, SmallLength = 3, SmallVolume = 10;
	const float KnockPush = 0.01f, Push = 1.75f, ShatterRadius = 0.04f, ShatterPush = 5;
	/// <summary>A part that is no more.</summary>
	public const int Gone = -1;

	public PieceFile File { get; }

	/// <summary>What is left of each link's strength and each piece's hold on the ground; 0 or less: broken.</summary>
	readonly float[] _left, _hold;
	/// <summary>What each piece goes with: 0 stands, the others are loose.</summary>
	readonly int[] _part;
	readonly bool[] _anchored;
	readonly Vector3[] _push;
	/// <summary>Where each piece was hit last.</summary>
	readonly Vector3?[] _hit;
	readonly HashSet<int> _broken = new();
	/// <summary>Glass that lost a link: it loses all of them.</summary>
	readonly Queue<int> _cracked = new();
	/// <summary>Parts that came to be whose push wasn't taken yet.</summary>
	readonly HashSet<int> _awaited = new();
	int _parts;

	/// <param name="stands">Whether a piece's box is on the ground; its lowest pieces are anyway.</param>
	/// <param name="anchors">The pieces that hold on to the world, where that is known (WorldStreamer.AnchorsOf): then only those.</param>
	public Structure( PieceFile file, Func<BBox, bool> stands = null, IEnumerable<int> anchors = null )
	{
		File = file;
		_left = new float[file.Links.Count];
		_anchored = new bool[file.Pieces.Count];
		_hold = new float[file.Pieces.Count];
		_part = new int[file.Pieces.Count];
		_push = new Vector3[file.Pieces.Count];
		_hit = new Vector3?[file.Pieces.Count];
		for ( int n = 0; n < _left.Length; n++ )
		{
			var (a, b, area) = file.Links[n];
			var (first, second) = (file.Pieces[a], file.Pieces[b]);
			_left[n] = (first.Flags & second.Flags & Unbreakable) != 0 ? float.MaxValue : MathF.Max( 1f, area * MathF.Min( first.Strength, second.Strength ) );
		}
		// A building's origin is at the ground; its foundations go below
		float ground = file.Pieces.Count == 0 ? 0 : MathF.Max( 0f, file.Pieces.Min( x => x.Box.Mins.z ) );
		var holds = anchors?.ToHashSet();
		for ( int n = 0; n < _anchored.Length; n++ )
		{
			var piece = file.Pieces[n];
			_anchored[n] = holds is not null ? holds.Contains( n )
				: (piece.Flags & NeverAnchored) == 0 && (piece.Box.Mins.z < ground + GroundReach || piece.Box.Mins.z < ground + SlopeReach && stands?.Invoke( piece.Box ) == true);
			var size = piece.Box.Size / M;
			_hold[n] = (piece.Flags & Unbreakable) != 0 ? float.MaxValue : piece.Strength * size.x * size.y;
		}
		(_leftWhole, _anchoredWhole) = (_left.ToArray(), _anchored.ToArray());
	}

	/// <summary>Where its loose parts lay when it was last there, and how old they were; they come back with it.</summary>
	public Dictionary<int, (Transform Place, float Age)> Lay { get; } = new();

	public bool Whole( int link ) => _left[link] > 0;
	public bool IsLoose( int piece ) => _part[piece] != 0;
	public int PartOf( int piece ) => _part[piece];
	public bool IsAnchored( int piece ) => _anchored[piece];
	public bool IsGlass( int piece ) => (File.Pieces[piece].Flags & Glass) != 0;
	public int AnchoredCount => _anchored.Count( x => x );
	/// <summary>Whether it isn't as its zone has it any more: something of it broke, or was cut.</summary>
	public bool Touched { get; private set; }

	bool _standingBroke;

	/// <summary>Whether something of what stands came off since the last time, not taken.</summary>
	public bool StandingBroke => _standingBroke;

	/// <summary>Whether something broke that <see cref="Settle"/> hasn't looked at yet.</summary>
	public bool Unsettled => _broken.Count > 0 || _cracked.Count > 0;

	/// <summary>Whether something of what stands came off since the last time.</summary>
	public bool TakeStandingBroke()
	{
		bool broke = _standingBroke;
		_standingBroke = false;
		return broke;
	}

	public IEnumerable<int> PiecesOf( int part )
	{
		for ( int n = 0; n < _part.Length; n++ )
			if ( _part[n] == part ) yield return n;
	}

	/// <summary>A part is no more.</summary>
	public void Remove( int part )
	{
		for ( int n = 0; n < _part.Length; n++ )
			if ( _part[n] == part ) _part[n] = Gone;
	}

	/// <summary>The push pieces got as they came loose, in kilograms × metres a second.</summary>
	/// <param name="all">Their sum, as an explosion pushes a part that is loose already; otherwise less as more of them were pushed.</param>
	public Vector3 TakePush( IEnumerable<int> pieces, bool all = false )
	{
		Vector3 sum = default;
		int many = 0;
		foreach ( int n in pieces )
		{
			if ( _push[n] != default ) many++;
			sum += _push[n];
			_push[n] = default;
			_awaited.Remove( _part[n] );
		}
		return many > 1 && !all ? sum / MathF.Sqrt( many ) : sum;
	}

	/// <summary>An explosion's damage to a part. Returns how many pieces it reached.</summary>
	/// <param name="radius">How far it pushes, and crumble how far it damages.</param>
	public int Explode( int part, Vector3 at, float radius, float crumble, float damage, float push )
	{
		int reached = 0;
		for ( int n = 0; n < _part.Length; n++ )
		{
			if ( _part[n] != part ) continue;
			var piece = File.Pieces[n];
			var near = piece.Box.ClosestPoint( at );
			// A quarter of the way in from where it is nearest
			var place = near + (piece.Centre - near) * 0.25f;
			float away = place.Distance( at );
			if ( near.Distance( at ) > crumble || away > crumble ) continue;
			reached++;
			float falls = 1 - away / crumble;
			Damage( n, damage * falls, place );
			if ( away <= radius ) _push[n] += (place - at).Normal * push * Push * (MathF.Max( 1, piece.Mass ) / MathF.Max( 1, piece.Density )).Clamp( 0, 1 ) * falls;
		}
		return reached;
	}

	/// <summary>Cuts out what is within reach: its links go, whatever their strength, unless it is in the ground.</summary>
	public int Cut( int part, Vector3 at, float radius, float push = 0 )
	{
		int reached = 0;
		for ( int n = 0; n < _part.Length; n++ )
		{
			var piece = File.Pieces[n];
			if ( _part[n] != part || (piece.Flags & Unbreakable) != 0 || _anchored[n] ) continue;
			var near = piece.Box.ClosestPoint( at );
			float away = near.Distance( at );
			if ( away > radius ) continue;
			reached++;
			_hit[n] = at;
			bool cut = false;
			foreach ( int link in piece.Links ) cut |= Break( link );
			cut |= CutTies( n );
			if ( cut && push > 0 ) _push[n] += (near - at).Normal * push * Push * (MathF.Max( 1, piece.Mass ) / MathF.Max( 1, piece.Density )).Clamp( 0, 1 ) * (1 - away / radius);
		}
		return reached;
	}

	/// <summary>The same of what is in the ground too. Returns how many pieces it reached.</summary>
	public int Blast( Vector3 at, float radius )
	{
		for ( int n = 0; n < _part.Length; n++ )
			if ( _part[n] == 0 && (File.Pieces[n].Flags & Unbreakable) == 0 && File.Pieces[n].Box.ClosestPoint( at ).Distance( at ) <= radius ) _anchored[n] = false;
		return Cut( 0, at, radius );
	}

	/// <summary>Cuts out what of a part is within reach, what the ground holds too. Returns those pieces.</summary>
	public List<int> CutOut( int part, Vector3 at, float radius )
	{
		var reached = new List<int>();
		for ( int n = 0; n < _part.Length; n++ )
		{
			if ( _part[n] != part || (File.Pieces[n].Flags & Unbreakable) != 0 || File.Pieces[n].Box.ClosestPoint( at ).Distance( at ) > radius ) continue;
			_anchored[n] = false;
			reached.Add( n );
		}
		Cut( part, at, radius );
		return reached;
	}

	/// <summary>Damage to a piece: its hold on the ground first, then its links by how near they are. Returns whether some of that gave way.</summary>
	/// <param name="breakAll">Every link it reaches breaks, whatever the damage: a hit of a vehicle flagged Force_Break_Links (the civilian walkers;
	/// rfg_dyn_apply_damage_to_subpiece RM 0x732E75). Its hold on the ground still wears as ever.</param>
	public bool Damage( int n, float damage, Vector3 at, bool breakAll = false )
	{
		var piece = File.Pieces[n];
		Touched = true;
		_hit[n] = at;
		if ( _anchored[n] )
		{
			if ( _hold[n] < float.MaxValue ) _hold[n] -= damage;
			if ( _hold[n] > 0 )
			{
				var size = piece.Box.Size / M;
				if ( MathF.Max( size.x, MathF.Max( size.y, size.z ) ) > SmallLength || size.x * size.y * size.z > SmallVolume ) return false;
			}
			else
			{
				// It loses all its links with it
				_anchored[n] = false;
				_broken.Add( _part[n] );
				foreach ( int link in piece.Links ) Break( link );
				CutTies( n );
				return true;
			}
		}
		bool broke = WearTies( n, damage );
		float across = MathF.Max( 1, piece.Box.Size.LengthSquared );
		foreach ( int link in piece.Links )
		{
			if ( _left[link] <= 0 || _left[link] >= float.MaxValue ) continue;
			if ( breakAll )
			{
				_left[link] = 0;
				Broke( link );
				broke = true;
				continue;
			}
			var (a, b, area) = File.Links[link];
			var other = File.Pieces[a == n ? b : a];
			float near = ((1 - at.DistanceSquared( Between( piece.Box, other ) ) / across) * area).Clamp( 0.01f, 1 );
			_left[link] -= LinkDamage * damage * near;
			if ( _left[link] > 0 ) continue;
			Broke( link );
			broke = true;
		}
		return broke;
	}

	/// <summary>How much damage at a place takes a piece off all that holds it: what hits that hits back with no more.</summary>
	public float Takes( int n, Vector3 at )
	{
		var box = File.Pieces[n].Box;
		float across = MathF.Max( 1, box.Size.LengthSquared );
		if ( _anchored[n] && _hold[n] >= float.MaxValue ) return float.MaxValue;
		float most = _anchored[n] ? _hold[n] : 0;
		bool linked = false;
		foreach ( int link in File.Pieces[n].Links )
		{
			if ( _left[link] <= 0 ) continue;
			if ( _left[link] >= float.MaxValue ) return float.MaxValue;
			linked = true;
			var (a, b, area) = File.Links[link];
			float near = ((1 - at.DistanceSquared( Between( box, File.Pieces[a == n ? b : a] ) ) / across) * area).Clamp( 0.01f, 1 );
			most = MathF.Max( most, _left[link] / (LinkDamage * near) );
		}
		// A block by itself is solid
		return linked || _anchored[n] ? most : float.MaxValue;
	}

	/// <summary>Gives a piece a speed, in metres a second, if it comes off.</summary>
	public void Give( int n, Vector3 speed ) => _push[n] = speed * MathF.Max( 1, File.Pieces[n].Mass );

	/// <summary>What hits a piece pushes it, if it comes off.</summary>
	public void Knock( int n, float damage, Vector3 way ) => _push[n] += way * MathF.Max( 1, File.Pieces[n].Mass ) * MathF.Sqrt( damage ) * KnockPush;

	/// <summary>A piece comes off all that holds it.</summary>
	public void ComeOff( int n )
	{
		foreach ( int link in File.Pieces[n].Links ) Break( link );
	}

	/// <summary>Where two pieces meet.</summary>
	static Vector3 Between( BBox box, PieceFile.Piece other )
	{
		var least = Vector3.Max( box.Mins, other.Box.Mins );
		var most = Vector3.Min( box.Maxs, other.Box.Maxs );
		return least.x <= most.x && least.y <= most.y && least.z <= most.z ? (least + most) / 2 : box.ClosestPoint( other.Centre );
	}

	/// <summary>Whether so much damage beats a piece's hold on the ground and each of its links.</summary>
	public bool Beats( int n, float damage )
	{
		if ( _anchored[n] && _hold[n] > damage ) return false;
		foreach ( int link in File.Pieces[n].Links )
			if ( _left[link] > damage ) return false;
		return true;
	}

	/// <summary>Where a piece was hit last, on its box; its middle if it wasn't.</summary>
	public Vector3 HitAt( int n ) => _hit[n] is { } at ? File.Pieces[n].Box.ClosestPoint( at ) : File.Pieces[n].Centre;

	/// <summary>The glass round a place comes out, the further the more damage.</summary>
	/// <param name="way">The way it is hit, if it is.</param>
	public int Shatter( int part, Vector3 at, float damage, Vector3 way )
	{
		float radius = ShatterRadius * MathF.Sqrt( damage ) * M, push = ShatterPush * MathF.Sqrt( damage );
		int reached = 0;
		for ( int n = 0; n < _part.Length; n++ )
		{
			if ( _part[n] != part || !IsGlass( n ) ) continue;
			var piece = File.Pieces[n];
			if ( piece.Box.ClosestPoint( at ).Distance( at ) > radius ) continue;
			reached++;
			Touched = true;
			_hit[n] = at;
			_anchored[n] = false;
			_broken.Add( part );
			foreach ( int link in piece.Links ) Break( link );
			CutTies( n );
			float size = ((1 - piece.Centre.Distance( at ) / radius) * push).Clamp( piece.Mass, piece.Mass * 10 );
			_push[n] += ((piece.Centre - at).Normal + way) * size * Game.Random.Float( 0.75f, 1.25f );
		}
		return reached;
	}

	bool Break( int link )
	{
		if ( _left[link] <= 0 || _left[link] >= float.MaxValue ) return false;
		_left[link] = 0;
		Broke( link );
		return true;
	}

	void Broke( int link )
	{
		Touched = true;
		var (a, b, _) = File.Links[link];
		_broken.Add( _part[a] );
		_broken.Add( _part[b] );
		if ( IsGlass( a ) ) _cracked.Enqueue( a );
		if ( IsGlass( b ) ) _cracked.Enqueue( b );
	}

	/// <summary>The groups of pieces that no longer lead to the ground. They are loose from now on.</summary>
	public List<List<int>> TakeLoose()
	{
		_broken.Add( 0 );
		return Settle().Select( x => x.Pieces ).ToList();
	}

	/// <summary>The parts that came to be by what broke since the last time: those that no longer lead to the ground, and those a loose one fell into.</summary>
	/// <returns>The new parts, each with what it was before.</returns>
	public List<(int Part, int Was, List<int> Pieces)> Settle()
	{
		Crack();
		// Asked each time something may have broken: most times nothing did, and nothing is made
		if ( _broken.Count == 0 ) return s_none;
		var made = new List<(int, int, List<int>)>();
		foreach ( int part in _broken.ToList() )
		{
			if ( part == Gone ) continue;
			_standingBroke |= part == 0;
			var found = Loose( part );
			// The glass of what is loose doesn't hold
			bool cracked = false;
			foreach ( var pieces in found )
				foreach ( int n in pieces.Where( IsGlass ) )
					foreach ( int link in File.Pieces[n].Links ) cracked |= Break( link );
			if ( cracked )
			{
				Crack();
				found = Loose( part );
			}
			// A loose one goes on as its biggest
			if ( part > 0 ) found.Remove( found.OrderByDescending( x => x.Count ).FirstOrDefault() );
			foreach ( var pieces in found )
			{
				_parts++;
				foreach ( int n in pieces ) _part[n] = _parts;
				made.Add( (_parts, part, pieces) );
			}
		}
		_broken.Clear();
		// What went nowhere keeps no push
		var moved = made.Select( x => x.Item1 ).ToHashSet();
		for ( int n = 0; n < _push.Length; n++ )
			if ( !moved.Contains( _part[n] ) && !_awaited.Contains( _part[n] ) ) _push[n] = default;
		_awaited.UnionWith( moved );
		return made;
	}

	static readonly List<(int Part, int Was, List<int> Pieces)> s_none = new();

	/// <summary>The groups of a part's pieces that don't lead to the ground.</summary>
	List<List<int>> Loose( int part )
	{
		var seen = Unseen();
		if ( part == 0 )
			for ( int n = 0; n < _part.Length; n++ )
				if ( _part[n] == 0 && (_anchored[n] || Tied( n )) && !seen[n] ) Walk( n, seen );
		var found = new List<List<int>>();
		for ( int n = 0; n < _part.Length; n++ )
			if ( _part[n] == part && !seen[n] ) found.Add( Walk( n, seen ) );
		return found;
	}

	void Crack()
	{
		while ( _cracked.TryDequeue( out int n ) )
			foreach ( int link in File.Pieces[n].Links ) Break( link );
	}

	bool[] _seen;

	/// <summary>
	/// A flag for each piece, all cleared, and kept for the next time: one made each time was asked for each part that broke, and at each
	/// height of each test for tipping over, of buildings of thousands of pieces.
	/// </summary>
	bool[] Unseen()
	{
		if ( _seen is null ) _seen = new bool[_part.Length];
		else Array.Clear( _seen );
		return _seen;
	}

	/// <summary>All that a piece holds up: glass holds nothing but glass.</summary>
	List<int> Walk( int from, bool[] seen )
	{
		var found = new List<int> { from };
		seen[from] = true;
		for ( int n = 0; n < found.Count; n++ )
			foreach ( int link in File.Pieces[found[n]].Links )
			{
				if ( _left[link] <= 0 ) continue;
				var (a, b, _) = File.Links[link];
				int other = a == found[n] ? b : a;
				if ( seen[other] || _part[other] != _part[from] || IsGlass( found[n] ) && !IsGlass( other ) ) continue;
				seen[other] = true;
				found.Add( other );
			}
		return found;
	}
}
