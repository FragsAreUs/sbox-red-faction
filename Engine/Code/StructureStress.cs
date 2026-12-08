namespace RedFaction;

/// <summary>Whether what still stands of a building can carry itself, by Guerrilla's rules: what is overloaded breaks.</summary>
public sealed partial class Structure
{
	/// <summary>What a load weighs in this, and how much stronger than its weight what holds a piece has to be.</summary>
	const float ForceTimes = 0.12f, YieldTimes = 1.4f, Gravity = 9.8f;
	/// <summary>How many times Guerrilla's weight buildings have: 1 as there.</summary>
	[ConVar( "rfg_weight", Min = 0.5f, Max = 5 )]
	public static float WeightTimes { get; set; } = 1;
	/// <summary>A load straight above what carries it counts least.</summary>
	const float LeastLever = 0.25f;

	/// <summary>Pieces that carry together, and how near they are to breaking.</summary>
	/// <param name="Piece">One of them.</param>
	/// <param name="Force">What of their load they bear, and Ratio that to their strength (1: they break).</param>
	public readonly record struct Strain( int Piece, float Force, float Ratio );

	/// <summary>How much of it is gone, by weight.</summary>
	public float LostShare
	{
		get
		{
			float all = 0, lost = 0;
			for ( int n = 0; n < _part.Length; n++ )
			{
				all += File.Pieces[n].Mass;
				if ( _part[n] != 0 ) lost += File.Pieces[n].Mass;
			}
			return all > 0 ? lost / all : 0;
		}
	}

	public int Standing => _part.Count( x => x == 0 );

	struct Load
	{
		public float Mass, Force, Yield;
		public Vector3 Centre;

		public void Add( float mass, Vector3 centre )
		{
			Centre = Mass + mass > 0 ? (Centre * Mass + centre * mass) / (Mass + mass) : centre;
			Mass += mass;
		}
	}

	/// <summary>Breaks what is overloaded; Settle then sets it loose.</summary>
	/// <returns>The groups of pieces that carry something.</returns>
	/// <param name="lies">What lies on each piece, in kilograms.</param>
	public List<Strain> Evaluate( float[] lies = null )
	{
		int count = _part.Length;
		// Kept for the next test, cleared: made each time they were a building's size in garbage for each test
		var layer = _layer ??= new int[count];
		Array.Fill( layer, -1 );
		var layers = new List<List<int>>();
		var first = new List<int>();
		for ( int n = 0; n < count; n++ )
			if ( _part[n] == 0 && (_anchored[n] || Tied( n )) )
			{
				layer[n] = 0;
				first.Add( n );
			}
		// What is held by what: a layer is as many pieces from the ground
		for ( var now = first; now.Count > 0; )
		{
			layers.Add( now );
			var next = new List<int>();
			foreach ( int n in now )
				foreach ( int link in File.Pieces[n].Links )
				{
					if ( !Carries( link ) ) continue;
					int other = Other( link, n );
					if ( layer[other] >= 0 || _part[other] != 0 ) continue;
					layer[other] = layers.Count;
					next.Add( other );
				}
			now = next;
		}

		var loads = _loads ??= new Load[count];
		Array.Clear( loads );
		var breaks = _breaks ??= new();
		breaks.Clear();
		var strains = new List<Strain>();
		for ( int l = layers.Count - 1; l > 0; l-- )
		{
			foreach ( int n in layers[l] )
			{
				if ( lies is not null && lies[n] > 0 ) loads[n].Add( lies[n], File.Pieces[n].Centre );
				Press( n, l, layer, loads, breaks );
			}
			Share( layers[l], l, layer, loads, breaks, strains );
		}
		if ( layers.Count > 0 ) HangOnTies( layers[0], loads );
		foreach ( int link in breaks ) Break( link );
		return strains;
	}

	int[] _layer;
	Load[] _loads;
	HashSet<int> _breaks, _shared;

	int Other( int link, int n ) => File.Links[link].A == n ? File.Links[link].B : File.Links[link].A;

	/// <summary>Whether a link is whole and not between glass and something else.</summary>
	bool Carries( int link ) => _left[link] > 0 && IsGlass( File.Links[link].A ) == IsGlass( File.Links[link].B );

	/// <summary>A piece, with what lies on it, weighs on those that hold it.</summary>
	void Press( int n, int l, int[] layer, Load[] loads, HashSet<int> breaks )
	{
		var piece = File.Pieces[n];
		float yield = 0;
		int holders = 0;
		foreach ( int link in piece.Links )
		{
			if ( !Carries( link ) || layer[Other( link, n )] != l - 1 ) continue;
			holders++;
			yield = MathF.Min( int.MaxValue, yield + _left[link] );
		}
		if ( holders == 0 ) return;
		bool weak = yield < YieldTimes * piece.Mass;
		loads[n].Add( piece.Mass, piece.Centre );
		loads[n].Mass /= holders;
		float weight = WeightTimes * ForceTimes * loads[n].Mass * Gravity;
		foreach ( int link in piece.Links )
		{
			int other = Other( link, n );
			if ( !Carries( link ) || layer[other] != l - 1 ) continue;
			if ( weak && _left[link] < float.MaxValue )
			{
				breaks.Add( link );
				continue;
			}
			loads[n].Force += Lever( piece, File.Pieces[other], loads[n].Centre ) * weight;
			loads[n].Yield += MathF.Min( int.MaxValue, _left[link] );
			loads[other].Add( loads[n].Mass, loads[n].Centre );
		}
	}

	/// <summary>How far out a load hangs, in metres; less if it lies on what carries it.</summary>
	static float Lever( PieceFile.Piece piece, PieceFile.Piece holder, Vector3 load )
	{
		var least = Vector3.Max( piece.Box.Mins, holder.Box.Mins );
		var most = Vector3.Min( piece.Box.Maxs, holder.Box.Maxs );
		var contact = least.x <= most.x && least.y <= most.y && least.z <= most.z ? (least + most) / 2 : Leaves( holder, load );
		return Lever( contact, load );
	}

	/// <summary>The turning arm of a load about where it's held: its distance out from there, less as it stands right above.</summary>
	static float Lever( Vector3 contact, Vector3 load )
	{
		var way = load - contact;
		float away = way.Length;
		if ( away < 0.001f ) return 0;
		float up = MathF.Max( 0, way.z / away );
		return MathF.Max( LeastLever, 1 - up * up ) * away / M;
	}

	/// <summary>Where the way from a piece's middle to a place leaves its box.</summary>
	static Vector3 Leaves( PieceFile.Piece piece, Vector3 to )
	{
		var from = piece.Box.Center;
		var way = to - from;
		float t = float.MaxValue;
		for ( int n = 0; n < 3; n++ )
			if ( MathF.Abs( way[n] ) > 0.001f ) t = MathF.Min( t, piece.Box.Extents[n] / MathF.Abs( way[n] ) );
		return t <= 1 ? from + way * t : piece.Centre;
	}

	/// <summary>Those of a layer that hold on to each other carry together.</summary>
	void Share( List<int> pieces, int l, int[] layer, Load[] loads, HashSet<int> breaks, List<Strain> strains )
	{
		var seen = _shared ??= new();
		seen.Clear();
		foreach ( int from in pieces )
		{
			if ( !seen.Add( from ) ) continue;
			var group = new List<int> { from };
			float force = 0, yield = 0;
			for ( int n = 0; n < group.Count; n++ )
			{
				if ( (File.Pieces[group[n]].Flags & Unbreakable) == 0 )
				{
					force += loads[group[n]].Force;
					yield += loads[group[n]].Yield;
				}
				foreach ( int link in File.Pieces[group[n]].Links )
					if ( Carries( link ) && layer[Other( link, group[n] )] == l && seen.Add( Other( link, group[n] ) ) ) group.Add( Other( link, group[n] ) );
			}
			if ( force <= 0 ) continue;
			float ratio = yield > 0 ? (force / yield).Clamp( 0, 1 ) : 1;
			strains.Add( new Strain( Game.Random.FromList( group ), MathF.Min( force, yield ) * ratio, ratio ) );
			if ( yield >= force ) continue;
			foreach ( int n in group )
				foreach ( int link in File.Pieces[n].Links )
				{
					int other = Other( link, n );
					if ( !Carries( link ) || layer[other] != l - 1 || _left[link] >= float.MaxValue || !breaks.Add( link ) ) continue;
					// What broke off weighs on it no more
					loads[other].Mass = MathF.Max( 0, loads[other].Mass - loads[n].Mass );
				}
		}
	}

	/// <summary>Cuts a loose part in two: the pieces in a thin slab through a place lose all their links.</summary>
	/// <param name="axis">Across what the slab goes, as it lies in the part; turned by the two angles about the others.</param>
	public bool Slice( int part, Vector3 at, int axis, float angle, float other )
	{
		var box = BoxOf( part );
		var size = box.Size;
		size[axis] = 0.02f * M;
		var middle = box.Center;
		middle[axis] = at[axis];
		// Guerrilla takes the whole sides for half of them
		var turn = Rotation.FromAxis( AxisOf( axis ), angle.RadianToDegree() ) * Rotation.FromAxis( AxisOf( (axis + 2) % 3 ), other.RadianToDegree() );
		var within = new List<int>();
		for ( int n = 0; n < _part.Length; n++ )
			if ( _part[n] == part && Reaches( File.Pieces[n].Box, middle, turn, size ) ) within.Add( n );
		if ( within.Count <= 10 ) return false;
		foreach ( int n in within )
			foreach ( int link in File.Pieces[n].Links ) Break( link );
		return true;
	}

	static Vector3 AxisOf( int n ) => n == 0 ? Vector3.Forward : n == 1 ? Vector3.Left : Vector3.Up;

	/// <summary>Whether a box reaches into a slab; a slab's edges count for little here.</summary>
	static bool Reaches( BBox box, Vector3 middle, Rotation turn, Vector3 half )
	{
		for ( int n = 0; n < 3; n++ )
		{
			var axis = turn * AxisOf( n );
			float reach = MathF.Abs( axis.x ) * box.Extents.x + MathF.Abs( axis.y ) * box.Extents.y + MathF.Abs( axis.z ) * box.Extents.z;
			if ( MathF.Abs( (box.Center - middle).Dot( axis ) ) > reach + half[n] ) return false;
		}
		return true;
	}

	/// <summary>The piece a place is at.</summary>
	public int PieceAt( Vector3 place ) => Enumerable.Range( 0, _part.Length ).MinBy( n => File.Pieces[n].Box.ClosestPoint( place ).DistanceSquared( place ) * 1000 + File.Pieces[n].Centre.DistanceSquared( place ) );

	/// <summary>The box a part's pieces lie in.
	public BBox BoxOf( int part )
	{
		BBox box = default;
		bool any = false;
		foreach ( int n in PiecesOf( part ) )
		{
			box = any ? box.AddBBox( File.Pieces[n].Box ) : File.Pieces[n].Box;
			any = true;
		}
		return box;
	}

	/// <summary>Where pieces came off what they were part of: the middle of those that lost a link, if any did.</summary>
	public Vector3? TornAt( List<int> pieces )
	{
		Vector3 sum = default;
		int many = 0;
		foreach ( int n in pieces )
		{
			bool torn = false;
			foreach ( int link in File.Pieces[n].Links )
				torn |= _left[link] <= 0;
			if ( !torn ) continue;
			sum += File.Pieces[n].Centre;
			many++;
		}
		return many > 0 ? sum / many : null;
	}

	/// <summary>How many times over, at most, a link or tie that a building hangs on as it loads is made twice as strong.</summary>
	const int MostStrengthened = 12;

	/// <summary>
	/// A building stands as its zone has it. The links and ties the weight test (<see cref="Evaluate"/>) would break as it is are made twice as
	/// strong, again and again, until they carry it. Ours: every building is tested as it loads, and of the 198 round terr01_07_09 ours
	/// broke one that nothing had cut or touched, an EDF tower (0101ea: two links under a 2 t piece, then what tipped), which stands in
	/// Guerrilla; whether Guerrilla's stress pass looks at a building nothing has hit wasn't read. Damage after weakens them as any.
	/// </summary>
	public void StandsAsLoaded()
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
	}
}
