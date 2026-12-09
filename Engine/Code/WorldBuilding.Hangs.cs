namespace RedFaction;

public sealed partial class WorldBuilding
{
	/// <summary>
	/// Whether it hangs on a joint the game makes (Guerrilla's constraints, <see cref="ZoneJoints"/>): nothing holds it to the world, so it is
	/// loose once it is let go (<see cref="LetGo"/>), as Guerrilla's rfg_movers the world doesn't anchor are, and its pieces move together while
	/// their links hold. Until then it stands as it was placed. That it comes loose is quiet: nothing came off anything, so nothing is dropped,
	/// falls or lets go (ours: Guerrilla's are bodies from the start, nothing comes off).
	/// </summary>
	public bool Hangs
	{
		get => _hangs;
		init => _hangs = _hushing = value;
	}

	bool _hangs, _hushing, _let;

	/// <summary>
	/// One that hangs has come loose: told at once, before the physics are stepped, so that it is joined before it touches what it hangs on
	/// (ours: their pieces meet there, and what is loose breaks what it hits).
	/// </summary>
	public Action<WorldBuilding> CameLoose { get; init; }

	/// <summary>
	/// Whether a part turns on a joint the game made: how fast it goes is the joint's motor, not a fall, so it neither goes through nor
	/// presses on what is in its way (ours: Guerrilla has neither; its turbines' blades turn by their towers without breaking them).
	/// </summary>
	public Func<Chunk, bool> OnJoint { get; init; }

	bool Turns( Chunk chunk ) => OnJoint?.Invoke( chunk ) == true;

	/// <summary>
	/// One that hangs comes loose, to be joined to what it hangs on: once that is there to hold it (ours: our buildings are made solid one by
	/// one, so what hangs would fall while what it hangs on isn't there yet).
	/// </summary>
	public void LetGo()
	{
		if ( !_hangs || _let ) return;
		_let = true;
		Structure.Unhold();
	}
	/// <summary>The parts that came loose as it loaded, while they wait to be made.</summary>
	readonly HashSet<int> _quietParts = new();

	/// <summary>The first parts that come loose of one that hangs are quiet.</summary>
	void Hush( List<(int Part, int Was, List<int> Pieces)> settled )
	{
		if ( !_hushing || settled.Count == 0 ) return;
		_hushing = false;
		foreach ( var (part, _, _) in settled ) _quietParts.Add( part );
	}

	bool Quiet( int part ) => _quietParts.Contains( part );

	/// <summary>The body that holds a piece now: the building's own while it stands, its loose part's once that is made; null while that is being made, once it goes, or once the piece is gone.</summary>
	public PhysicsBody BodyOf( int piece )
	{
		if ( _removed || piece < 0 || piece >= File.Pieces.Count ) return null;
		int part = Structure.PartOf( piece );
		if ( part == 0 ) return _body.IsValid() ? _body : null;
		return part != Structure.Gone && ChunkOf( part ) is { Going: <= 0 } chunk && chunk.Body.IsValid() ? chunk.Body : null;
	}

	/// <summary>
	/// Turns the loose part a piece is in about a place and an axis in that part's own space, by so many degrees, and draws it there: one held
	/// still only, if <paramref name="held"/>. False if there is no such part (ours: far turbines' blades, <see cref="WorldStreamer"/>.TurnFar).
	/// </summary>
	public bool Turn( int piece, Vector3 at, Vector3 axis, float degrees, bool held )
	{
		if ( _removed || piece < 0 || piece >= File.Pieces.Count || ChunkOf( Structure.PartOf( piece ) ) is not { Going: <= 0 } chunk || held && !chunk.Held || !chunk.Body.IsValid() ) return false;
		var place = chunk.Body.Transform;
		var pivot = place.PointToWorld( at );
		var turn = Rotation.FromAxis( place.NormalToWorld( axis ), degrees );
		place = place.WithPosition( pivot + turn * (place.Position - pivot) ).WithRotation( (turn * place.Rotation).Normal );
		chunk.Body.Transform = place;
		chunk.Middle = chunk.Body.MassCenter;
		// It moved: what lies is looked at again
		chunk.Lies = false;
		foreach ( int n in chunk.Pieces )
			if ( _pieces.TryGetValue( n, out var drawn ) ) drawn.Transform = place.ToWorld( new Transform( File.Pieces[n].Centre ) );
		return true;
	}

	/// <summary>The piece nearest a place in its own space, and how far that is in inches (to its box); -1 if it has none.</summary>
	public (int Piece, float Away) PieceNearest( Vector3 place )
	{
		var (best, away) = (-1, float.MaxValue);
		for ( int n = 0; n < File.Pieces.Count; n++ )
		{
			if ( Structure.PartOf( n ) == Structure.Gone ) continue;
			float d = File.Pieces[n].Box.ClosestPoint( place ).Distance( place );
			if ( d < away ) (best, away) = (n, d);
		}
		return (best, away);
	}
}
