namespace RedFaction;

/// <summary>
/// Ours. Guerrilla's streamed world is solid all through: Havok holds every loaded zone's buildings, rocks and ground. Here they are solid only
/// within <see cref="SolidWithin"/> of the viewer, for the time making them takes, so a shot fired farther, a tank's shell at 300 m/s at a building
/// 300 m off, flew through what it was aimed at. What a shot is about to fly through is made solid as well (<see cref="Ahead"/>), and what is
/// round where it went off, for a while (<see cref="Around"/>), so what it broke is there to fall and has ground to fall on (ground only as far
/// as it is drawn in detail, <see cref="DetailWithin"/>).
/// </summary>
public sealed partial class WorldStreamer
{
	/// <summary>How far to either side of a shot's way things are made solid, in metres. Ours.</summary>
	const float WayReach = 2;
	/// <summary>How long a shot's way is kept after it last told it, in seconds. Ours.</summary>
	const float WayKept = 0.5f;
	/// <summary>How far round where a shot went off things are made solid and what breaks there moves, in metres, and for how many seconds. Ours.</summary>
	const float AroundReach = 40, AroundKept = 20;

	readonly Dictionary<object, (Vector3 From, Vector3 To, float Until)> _ways = new();
	readonly List<(Vector3 At, float Until)> _around = new();
	readonly List<object> _gone = new();
	float _forgotAt = -1;

	/// <summary>Has what lies on a shot's way, from where it is to where it will be, made solid until it tells another way or a moment after it last told.</summary>
	/// <param name="shot">Whose way it is: each has one.</param>
	public void Ahead( object shot, Vector3 from, Vector3 to ) => _ways[shot] = (from, to, Time.Now + WayKept);

	/// <summary>Has what is round where a shot went off made solid, and what breaks there move, for a while.</summary>
	public void Around( Vector3 at ) => _around.Add( (at, Time.Now + AroundKept) );

	/// <summary>Whether any shot wants something solid, once those it no longer does are forgotten (once a frame).</summary>
	bool Shots()
	{
		if ( _forgotAt != Time.Now )
		{
			_forgotAt = Time.Now;
			_gone.Clear();
			foreach ( var (shot, way) in _ways )
				if ( way.Until < Time.Now ) _gone.Add( shot );
			foreach ( var shot in _gone ) _ways.Remove( shot );
			_around.RemoveAll( x => x.Until < Time.Now );
		}
		return _ways.Count > 0 || _around.Count > 0;
	}

	/// <summary>Whether a box is on a shot's way, or round where one went off.</summary>
	bool Wanted( BBox box )
	{
		if ( !Shots() ) return false;
		foreach ( var (_, around) in _around )
			if ( box.ClosestPoint( around ).Distance( around ) < AroundReach * 39.37f ) return true;
		var wide = box.Grow( WayReach * 39.37f );
		foreach ( var way in _ways.Values )
			if ( Crosses( wide, way.From, way.To ) ) return true;
		return false;
	}

	/// <summary>Whether one of a zone's things is wanted solid: by what is drawn of it, else by its place.</summary>
	bool Wanted( Zone zone, int index ) =>
		Shots() && Wanted( zone.Drawn.TryGetValue( index, out var drawn ) && drawn.IsValid() ? drawn.Bounds
			: zone.Buildings.TryGetValue( index, out var building ) ? building.Box : BBox.FromPositionAndSize( zone.Data.Things[index].Place.Position, 1 ) );

	/// <summary>Whether a ninth of a zone's ground is wanted solid, at any height.</summary>
	bool WantedGround( Vector3 corner, float size ) => Shots() && Wanted( new BBox( corner.WithZ( -1e6f ), corner + new Vector3( size, size, 1e6f ) ) );

	/// <summary>Whether a piece that came loose there moves, near the viewer or not: round where a shot went off, over ground that is solid.</summary>
	bool Wanted( Vector3 at )
	{
		if ( !Shots() ) return false;
		foreach ( var (place, _) in _around )
			if ( place.Distance( at ) < AroundReach * 39.37f ) return GroundSolidUnder( at );
		return false;
	}

	/// <summary>Whether the ninth of a zone's ground a place is over is solid.</summary>
	bool GroundSolidUnder( Vector3 at )
	{
		float size = ZoneSize / 3;
		foreach ( var zone in _zones.Values )
		{
			if ( !zone.Ready || DistanceTo( zone.Data.Corner, at ) > 0 ) continue;
			// As DrawGround counts them: a ninth's column is along Guerrilla's x, which is s&box's -y
			int across = Math.Clamp( (int)MathF.Floor( (at.x - zone.Data.Corner.x) / size ), 0, 2 );
			int along = Math.Clamp( (int)MathF.Floor( (at.y - zone.Data.Corner.y) / size ), 0, 2 );
			return zone.Bodies[across * 3 + 2 - along].IsValid();
		}
		return false;
	}

	/// <summary>Whether a line from one place to another goes through a box.</summary>
	static bool Crosses( BBox box, Vector3 from, Vector3 to )
	{
		float enter = 0, leave = 1;
		for ( int axis = 0; axis < 3; axis++ )
		{
			float start = from[axis], along = to[axis] - from[axis], low = box.Mins[axis], high = box.Maxs[axis];
			if ( MathF.Abs( along ) < 1e-4f )
			{
				if ( start < low || start > high ) return false;
				continue;
			}
			float a = (low - start) / along, b = (high - start) / along;
			if ( a > b ) (a, b) = (b, a);
			enter = MathF.Max( enter, a );
			leave = MathF.Min( leave, b );
			if ( enter > leave ) return false;
		}
		return true;
	}
}
