namespace RfgMountTest;

/// <summary>
/// What holds a building together: which links are whole and which pieces stand on the ground. No physics or drawing here.
/// A link's strength is its area times its weaker material's; breaking the last path of links to the ground sets pieces loose.
/// </summary>
public sealed class Structure
{
	const int NeverAnchored = 0x44, Unbreakable = 0x20;

	/// <summary>How far above the ground a piece's lowest point may be and still stand on it.</summary>
	const float GroundReach = 4f;

	public PieceFile File { get; }

	/// <summary>What is left of each link's strength; 0 or less: broken.</summary>
	readonly float[] _left;
	readonly bool[] _anchored, _loose;

	public Structure( PieceFile file )
	{
		File = file;
		_left = new float[file.Links.Count];
		_anchored = new bool[file.Pieces.Count];
		_loose = new bool[file.Pieces.Count];
		for ( int n = 0; n < _left.Length; n++ )
		{
			var (a, b, area) = file.Links[n];
			var (first, second) = (file.Pieces[a], file.Pieces[b]);
			_left[n] = (first.Flags & second.Flags & Unbreakable) != 0 ? float.MaxValue : MathF.Max( 1f, area * MathF.Min( first.Strength, second.Strength ) );
		}
		// A building's origin is at the ground; its foundations go below
		float ground = MathF.Max( 0f, file.Pieces.Min( x => x.Box.Mins.z ) );
		for ( int n = 0; n < _anchored.Length; n++ )
			_anchored[n] = (file.Pieces[n].Flags & NeverAnchored) == 0 && file.Pieces[n].Box.Mins.z < ground + GroundReach;
	}

	public bool Whole( int link ) => _left[link] > 0;
	public bool IsLoose( int piece ) => _loose[piece];
	public bool IsAnchored( int piece ) => _anchored[piece];
	public int AnchoredCount => _anchored.Count( x => x );

	/// <summary>A blast: breaks every link of each piece within reach, and its hold on the ground. Returns how many pieces it reached.</summary>
	public int Blast( Vector3 at, float radius )
	{
		int reached = 0;
		for ( int n = 0; n < File.Pieces.Count; n++ )
		{
			if ( _loose[n] || (File.Pieces[n].Flags & Unbreakable) != 0 || Distance( File.Pieces[n].Box, at ) > radius ) continue;
			reached++;
			_anchored[n] = false;
			foreach ( int link in File.Pieces[n].Links ) _left[link] = 0;
		}
		return reached;
	}

	/// <summary>A hit on one piece: its links lose strength by how near and how large they are, as Guerrilla's do.</summary>
	public void Hit( int piece, Vector3 at, float damage )
	{
		float stress = damage * 15f, size = MathF.Max( 1f, File.Pieces[piece].Box.Size.Length );
		foreach ( int link in File.Pieces[piece].Links )
		{
			var other = File.Links[link].A == piece ? File.Links[link].B : File.Links[link].A;
			float near = 1f - (Distance( File.Pieces[other].Box, at ) / size).Clamp( 0f, 1f );
			_left[link] -= stress * (near * near * File.Links[link].Area).Clamp( 0.01f, 1f );
		}
	}

	/// <summary>The groups of pieces that no longer lead to the ground. They are loose from now on.</summary>
	public List<List<int>> TakeLoose()
	{
		int count = File.Pieces.Count;
		var held = new bool[count];
		var next = new Stack<int>();
		for ( int n = 0; n < count; n++ )
			if ( _anchored[n] && !_loose[n] ) { held[n] = true; next.Push( n ); }
		Walk( next, held, null );

		var islands = new List<List<int>>();
		for ( int n = 0; n < count; n++ )
		{
			if ( held[n] || _loose[n] ) continue;
			var island = new List<int> { n };
			held[n] = true;
			next.Push( n );
			Walk( next, held, island );
			foreach ( int piece in island ) _loose[piece] = true;
			islands.Add( island );
		}
		return islands;
	}

	void Walk( Stack<int> next, bool[] seen, List<int> found )
	{
		while ( next.Count > 0 )
		{
			int piece = next.Pop();
			foreach ( int link in File.Pieces[piece].Links )
			{
				if ( _left[link] <= 0 ) continue;
				int other = File.Links[link].A == piece ? File.Links[link].B : File.Links[link].A;
				if ( seen[other] || _loose[other] ) continue;
				seen[other] = true;
				found?.Add( other );
				next.Push( other );
			}
		}
	}

	static float Distance( BBox box, Vector3 at ) => box.ClosestPoint( at ).Distance( at );
}
