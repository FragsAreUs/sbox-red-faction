using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>A path's point (path_node, 64 bytes in Guerrilla): where, on which cell (-1 off the mesh), at which navpoint, and what it is.</summary>
public sealed class PathNode
{
	public Vec3 Pos;
	public int Cell = -1;
	public Navigation.NavPoint Point;
	/// <summary>The way on to the next one (finalize_path RM 0xAF3F00); the last keeps the one before's.</summary>
	public Vec3 Normal;
	public PathFlags Flags;
	/// <summary>The detour hull whose corner it is, -1 none.</summary>
	public int Hull = -1;
}

/// <summary>path_node +0x3C.</summary>
[Flags]
public enum PathFlags { None = 0, Keep = 1, Jumping = 2, Dropping = 4, Leap = 8, Ladder = 16, Optimized = 32, OffMesh = 64, Bridge = 128, Stairs = 256 }

/// <summary>ai_pathfind_results.</summary>
public enum PathResult { Success = 0, NotReady = 1, Ragdolled = 2, InVehicle = 4, Danger = 5, NoPath = 6, StartInvalid = 7, DestInvalid = 8 }

/// <summary>What a search knows of who asks: its team, the last cell it stood on, the navpoint it mustn't take again and its last goal.</summary>
public sealed class PathAsker
{
	/// <summary>Of the EDF (human +0xC98 == 1): doors to doors are theirs.</summary>
	public bool Edf;
	/// <summary>last_visited_nav_cell (human +0x128).</summary>
	public int Hint = -1;
	/// <summary>The navpoint left out (human +0x1E4), 0 none.</summary>
	public uint Excluded;
	public Vec3 LastGoal;
	/// <summary>Of the last search: the rest of the way is to be searched for when it is walked (human +0xB8 bit 0x400).</summary>
	public bool Partial;
}

public sealed partial class Navigation
{
	/// <summary>rfg_pf_find_closest_navpoint_to_pos's types: path to transition hole.</summary>
	const int FirstNodal = 10, LastNodal = 21;

	/// <summary>
	/// A path for a person from a place to another (rfg_pf_pathfind RM 0xB1B330), or null. Each end is on the mesh or on the navpoint network:
	/// a place more than 0.65 m above the mesh and the ground near a navpoint is on the network. The four ways (mesh to mesh, mesh to network,
	/// network to mesh, network to network) each give the whole path or, by the network, as far as a transition: the rest is searched for when
	/// that is walked.
	/// </summary>
	public List<PathNode> Pathfind( PathAsker who, Vec3 start, Vec3 goal, int goalHint, out PathResult result )
	{
		result = PathResult.Success;
		who.Partial = false;
		int s = CellFrom( who.Hint, start, Traversal.Enabled, false, out var startOn );
		int g = CellFrom( goalHint, goal, Traversal.Enabled, false, out var goalOn );
		bool sFound = s >= 0;
		var sn = ClosestNavPoint( start, out var sn2, out float ds );
		var gn = ClosestNavPoint( goal, out var gn2, out float dg );
		bool ground = TerrainHeight( start.X, start.Z, out float terrain );

		// The start
		if ( sn is not null && sn2 is not null && sn.Type == 14 && sn2.Type == 14 )
		{
			var on = ClosestOnSegment( start, sn.Pos, sn2.Pos );
			if ( MathF.Abs( start.Y - on.Y ) < 2 && (ds < 1 || s >= 0 && MathF.Abs( start.Y - startOn.Y ) > 2.5f) ) s = -1;
		}
		else if ( sn is not null && s >= 0 && MathF.Abs( start.Y - startOn.Y ) > 0.65f && MathF.Abs( start.Y - sn.Pos.Y ) < 2 && ds < 4 && (!ground || start.Y - terrain > 0.65f) )
			s = -1;
		else if ( s < 0 )
		{
			bool snapped = ClosestOnMesh( start, out var point, out int cell );
			var off = point - start;
			float across = off.X * off.X + off.Z * off.Z;
			bool accepted = snapped && (ds > 3 && across < 2.25f || MathF.Abs( off.Y ) < 0.65f && across < 0.25f);
			if ( accepted && sn is not null && across >= Vec2.DistanceSquared( Flat( sn.Pos ), Flat( start ) ) ) accepted = false;
			if ( accepted && (sn is null || ds > 0) ) (s, startOn, sn) = (cell, point, null);
			else if ( sn is null )
			{
				// rfg_pf_find_path_from_null_area RM 0xB08E30: the nearest point of any edge within 25 m
				if ( ClosestOnMesh( start, out var far, out int farCell, 25 ) )
					return Finish( who, new List<PathNode> { new() { Pos = far, Cell = farCell } } );
				result = PathResult.StartInvalid;
				return null;
			}
		}

		// The goal
		if ( gn is not null && gn2 is not null && gn.Type == 14 && gn2.Type == 14 )
		{
			var on = ClosestOnSegment( goal, gn.Pos, gn2.Pos );
			float r = MathF.Min( gn.Radius, gn2.Radius ) + 0.5f;
			if ( MathF.Abs( goal.Y - on.Y ) < 2 && (Vec2.DistanceSquared( Flat( on ), Flat( goal ) ) < r * r || g >= 0 && MathF.Abs( goal.Y - goalOn.Y ) > 2.5f) ) g = -1;
		}
		else if ( gn is not null && g >= 0 && MathF.Abs( goal.Y - goalOn.Y ) > 0.65f && MathF.Abs( goal.Y - gn.Pos.Y ) < 0.65f ) g = -1;
		if ( g < 0 && (gn is null || gn2 is null || gn.Type != 14 || gn2.Type != 14) )
		{
			bool snapped = ClosestOnMesh( goal, out var point, out int cell );
			var off = point - goal;
			float across = off.X * off.X + off.Z * off.Z;
			if ( gn is null )
			{
				if ( !snapped || across >= 4 )
				{
					result = PathResult.DestInvalid;
					return null;
				}
				(g, goalOn) = (cell, point);
			}
			else if ( snapped && (dg > 3 && across < 2.25f || MathF.Abs( off.Y ) < 0.65f && across < 0.25f) ) (g, goalOn, gn) = (cell, point, null);
		}

		// The start may go onto the network for a goal on it in the same set
		if ( gn is not null && g < 0 && s >= 0 && sn is not null && sn.Set == gn.Set && Gates( sn, who.Edf ) )
		{
			if ( !sFound && ds < 3 || sn.Transition && ds < 1 || sn2 is null && ds < 0 || (sn2 is { Transition: true } || sn.Type is 12 or 13) && ds < 1 ) s = -1;
		}
		if ( Vec3.DistanceSquared( goal, who.LastGoal ) > 625 ) who.Excluded = 0;
		who.LastGoal = goal;

		List<PathNode> path = null;
		bool startNodal = s < 0 && sn is not null, goalNodal = g < 0 && gn is not null;
		int set = startNodal && goalNodal && sn.Set != gn.Set ? sn.Set : 0;
		if ( s >= 0 && g >= 0 ) path = MeshPath( who, s, startOn, g, goalOn, set );
		else if ( s >= 0 && goalNodal ) path = MeshToNodes( who, s, startOn, gn, goal );
		else if ( startNodal && g >= 0 ) path = NodesToMesh( who, sn, g, goalOn );
		else if ( startNodal && goalNodal ) path = BetweenNodes( who, sn, gn, goal );
		if ( path is null || path.Count == 0 )
		{
			result = !goalNodal && g < 0 ? PathResult.DestInvalid : !startNodal && s < 0 ? PathResult.StartInvalid : PathResult.NoPath;
			return null;
		}
		return Finish( who, path );
	}

	/// <summary>The door and transition gates for starting on the network (RM 0xB1BC2C).</summary>
	static bool Gates( NavPoint sn, bool edf )
	{
		if ( edf || sn.Links.Count > 2 ) return true;
		if ( sn.Door && sn.Links.Count == 2 && sn.Links.Any( x => x.Type == 11 && !x.Door ) ) return false;
		return !(sn.Type == 11 && sn.Links.Count == 1 && sn.Links[0].Door);
	}

	/// <summary>
	/// The navpoint nearest a place, of types 10 to 21 (rfg_pf_find_closest_navpoint_to_pos RM 0xB032F0), within 10.6 m across and 2 m up or down:
	/// one whose radius holds it, else the nearer end of the link it is nearest seen from above, less the smaller radius, where that point is
	/// within 2 m in height (ladders' links needn't be). The link's other end, and how far.
	/// </summary>
	NavPoint ClosestNavPoint( Vec3 at, out NavPoint other, out float distance )
	{
		other = null;
		distance = 1000;
		NavPoint best = null;
		const float Across = 10.605f;
		foreach ( var point in _points.Values )
		{
			if ( point.Deleted || point.Type < FirstNodal || point.Type > LastNodal ) continue;
			var off = point.Pos - at;
			if ( MathF.Abs( off.X ) > Across || MathF.Abs( off.Z ) > Across || MathF.Abs( off.Y ) > 2 ) continue;
			float inside = Vec2.Distance( Flat( point.Pos ), Flat( at ) ) - point.Radius;
			if ( inside <= 0 && inside < distance )
			{
				(best, other, distance) = (point, null, inside);
				continue;
			}
			foreach ( var link in point.Links )
			{
				if ( link.Deleted || link.Type < FirstNodal || link.Type > LastNodal ) continue;
				var on = ClosestOnSegment( at, point.Pos, link.Pos );
				bool ladder = point.Type is 12 or 13 && link.Type is 12 or 13;
				if ( !ladder && MathF.Abs( on.Y - at.Y ) > 2 ) continue;
				float d = Vec2.Distance( ClosestOnSegment( Flat( at ), Flat( point.Pos ), Flat( link.Pos ) ), Flat( at ) ) - MathF.Min( point.Radius, link.Radius );
				if ( d >= distance ) continue;
				bool near = Vec3.DistanceSquared( on, point.Pos ) <= Vec3.DistanceSquared( on, link.Pos );
				(best, other, distance) = near ? (point, link, d) : (link, point, d);
			}
		}
		return best;
	}

	// The cell search: one at a time
	int _session;
	readonly PriorityQueue<int, float> _open = new();

	/// <summary>
	/// The search's reach (get_max_search_distance RM 0xB02D00): 1.5 × (the start's and the goal's farthest edge middles from their places, and the
	/// farthest middles of the two cells apart) + 150, at most 350 m (.data 0x16B017C-0x16B0188).
	/// </summary>
	float Reach( int s, Vec3 start, int g, Vec3 goal )
	{
		float Far( int cell, Vec3 at )
		{
			float most = 0;
			for ( int e = 0; e < 3; e++ )
				if ( Across( cell, e ) >= 0 ) most = MathF.Max( most, Vec3.Distance( at, EdgeMiddle( cell, e ) ) );
			return most;
		}
		float apart = 0;
		for ( int a = 0; a < 3; a++ )
			for ( int b = 0; b < 3; b++ )
				if ( Across( s, a ) >= 0 && Across( g, b ) >= 0 ) apart = MathF.Max( apart, Vec3.Distance( EdgeMiddle( s, a ), EdgeMiddle( g, b ) ) );
		return MathF.Min( 1.5f * (Far( s, start ) + Far( g, goal ) + apart) + 150, 350 );
	}

	/// <summary>
	/// The path over the mesh between two of its cells (get_path RM 0xB1A680 → get_raw_path RM 0xB19260): the cells searched from the goal to the
	/// start (get_raw_path_internal RM 0xB156B0), the path through the middles of the edges crossed, pulled straight where the mesh is seen across
	/// (simplify_nav_path_by_los RM 0xB14520), and its first point slid along its edge (optimize_node_positions RM 0xB147B0).
	/// </summary>
	List<PathNode> MeshPath( PathAsker who, int s, Vec3 start, int g, Vec3 goal, int set )
	{
		if ( Vec3.DistanceSquared( start, goal ) < 0.001f || s == g && Vec3.DistanceSquared( start, goal ) < 1e-6f ) return null;
		if ( s == g ) return new List<PathNode> { new() { Pos = start, Cell = s, Flags = PathFlags.Optimized }, new() { Pos = goal, Cell = g } };
		if ( !Search( who, s, start, g, goal, set ) ) return null;
		var path = Build( s, start, g, goal );
		if ( path is null ) return null;
		Pull( path );
		Optimize( path, 1 );
		return path;
	}

	/// <summary>
	/// The cells' A*, from the goal's cell to the start's: what a cell costs to reach is the way through the middles of the edges crossed (3D), what
	/// it is guessed to cost on is the straight way from where it was reached to the start; a step is left if what it costs and 0.75 of the guess
	/// from the cell it leaves is past the reach. At most 4,096 cells. A cell's navpoints are ways across the network to a transition on another
	/// cell, at 1.25 times their length (RM 0xB158C4).
	/// </summary>
	bool Search( PathAsker who, int s, Vec3 start, int g, Vec3 goal, int set )
	{
		_session++;
		_open.Clear();
		float reach = Reach( s, start, g, goal );
		int inserted = 0;
		bool Add( int cell, float cost, Vec3 at, int edge )
		{
			var zone = ZoneOf( cell );
			int i = Index( cell );
			if ( zone.Session[i] == _session )
			{
				if ( zone.Closed[i] || cost >= zone.G[i] ) return false;
			}
			else
			{
				if ( inserted >= 4096 ) return false;
				inserted++;
				zone.Session[i] = _session;
				zone.Closed[i] = false;
			}
			zone.G[i] = cost;
			zone.Arrival[i] = at;
			zone.ArrivalEdge[i] = edge;
			var flat = at with { Y = HeightOn( cell, at ) };
			zone.H[i] = Vec3.Distance( flat, start );
			_open.Enqueue( cell, cost + zone.H[i] );
			return true;
		}
		Add( g, 0, goal, -1 );
		while ( _open.TryDequeue( out int cell, out float f ) )
		{
			var zone = ZoneOf( cell );
			int i = Index( cell );
			if ( zone.Closed[i] || f > zone.G[i] + zone.H[i] + 1e-3f ) continue;
			zone.Closed[i] = true;
			if ( cell == s ) return true;
			if ( Shut( cell ) ) continue;
			var from = zone.Arrival[i];
			float cost = zone.G[i], guess = zone.H[i];
			for ( int e = 0; e < 3; e++ )
			{
				int next = Across( cell, e );
				if ( e == zone.ArrivalEdge[i] || next < 0 || Shut( next ) ) continue;
				var nz = ZoneOf( next );
				if ( nz.Session[Index( next )] == _session && nz.Closed[Index( next )] ) continue;
				var middle = EdgeMiddle( cell, e );
				float step = Vec3.Distance( from, middle );
				if ( next == s ) step += Vec3.Distance( middle, start );
				if ( cost + step + 0.75f * guess > reach ) continue;
				int back = -1;
				for ( int k = 0; k < 3; k++ )
					if ( Across( next, k ) == cell ) back = k;
				Add( next, cost + step, middle, back );
			}
			// The navpoints on it: across the network to a transition's cell
			if ( !zone.Attached.TryGetValue( i, out var chain ) ) continue;
			for ( int k = 0; k < chain.Count && k < 26; k++ )
			{
				var point = chain[k];
				if ( point.Deleted || point.Set == set && set != 0 || zone.ArrivalEdge[i] == k + 3 || point.Handle == who.Excluded ) continue;
				float there = cost + Vec3.Distance( from, point.Pos );
				var best = BestTransition( start, point, out float length, false, who.Edf, point.Handle );
				if ( best is null || best == point || best.Off != 0 || best.Cell < 0 || Shut( best.Cell ) || best.Cell == cell ) continue;
				// Ours: reached at the transition's place, where the person comes onto that cell (the note reads the first navpoint's)
				var owner = ZoneOf( best.Cell );
				int index = owner.Attached.TryGetValue( Index( best.Cell ), out var list ) ? list.IndexOf( best ) : -1;
				if ( index >= 0 ) Add( best.Cell, there + 1.25f * length, best.Pos, 3 + index );
			}
		}
		return false;
	}

	/// <summary>
	/// The path from the start's cell, each cell's way on as it was reached (build_raw_path RM 0xB0CDC0): a point in each where it was reached
	/// from the next, the goal last. A cell reached from a navpoint's: that navpoint, and one link onto the network; the path ends there, and the rest
	/// is searched for from it.
	/// </summary>
	List<PathNode> Build( int s, Vec3 start, int g, Vec3 goal )
	{
		var path = new List<PathNode> { new() { Pos = start, Cell = s } };
		int cell = s;
		for ( int guard = 0; guard < 8192; guard++ )
		{
			var zone = ZoneOf( cell );
			int i = Index( cell ), edge = zone.ArrivalEdge[i];
			if ( edge < 0 )
			{
				path.Add( new PathNode { Pos = goal, Cell = g } );
				return path;
			}
			if ( edge >= 3 )
			{
				var point = zone.Attached[i][edge - 3];
				var last = path[^1].Pos;
				if ( Vec2.Distance( Flat( last ), Flat( point.Pos ) ) - point.Radius > 0 ) path.Add( new PathNode { Pos = point.Pos, Point = point } );
				var on = point.Links.Count( x => x.Type == 11 ) == 1 ? point.Links.First( x => x.Type == 11 ) : point.Links.FirstOrDefault( x => x.Type is 17 or 10 or 18 or 19 or 14 );
				if ( on is not null ) path.Add( new PathNode { Pos = on.Pos, Point = on } );
				return path;
			}
			path.Add( new PathNode { Pos = Force( cell, zone.Arrival[i] ), Cell = cell } );
			cell = Across( cell, edge );
			if ( cell < 0 ) return null;
		}
		return null;
	}

	/// <summary>
	/// String pulling (simplify_nav_path_by_los RM 0xB14520): from each point the farthest one on that it sees across the mesh, found by halving,
	/// with those between dropped; detour hulls aren't looked at here (flag ignore_detour_hulls), the walk goes round them.
	/// </summary>
	void Pull( List<PathNode> path )
	{
		int anchor = 0;
		while ( anchor < path.Count - 1 )
		{
			int end = anchor + 1;
			while ( end < path.Count - 1 && (path[end].Flags & PathFlags.Keep) == 0 ) end++;
			int low = anchor + 1, high = end;
			while ( low < high )
			{
				int middle = (low + high + 1) / 2;
				if ( Sees( path[anchor].Cell, path[anchor].Pos, path[middle].Cell, path[middle].Pos, false ) ) low = middle;
				else high = middle - 1;
			}
			if ( low > anchor + 1 ) path.RemoveRange( anchor + 1, low - anchor - 1 );
			anchor++;
		}
		path[0].Flags |= PathFlags.Optimized;
		for ( int k = path.Count - 1; k > 0; k-- )
			if ( path[k].Pos == path[k - 1].Pos ) path.RemoveAt( k );
	}

	/// <summary>
	/// The first points not yet optimized slid along the edge of their cell nearest them, to where the line from the point before to the one after
	/// comes nearest it, at the ground's height (optimize_node_positions RM 0xB147B0, optimize_node_position RM 0xB13F20).
	/// </summary>
	void Optimize( List<PathNode> path, int count )
	{
		for ( int k = 1; k < path.Count - 1 && count > 0; k++ )
		{
			var node = path[k];
			if ( (node.Flags & (PathFlags.Optimized | PathFlags.Keep)) != 0 || node.Cell < 0 || node.Hull >= 0 || node.Pos == path[k - 1].Pos ) continue;
			count--;
			int best = -1;
			float nearest = float.MaxValue;
			for ( int e = 0; e < 3; e++ )
			{
				int across = Across( node.Cell, e );
				if ( across < 0 || Shut( across ) ) continue;
				float d = Vec3.DistanceSquared( EdgeMiddle( node.Cell, e ), node.Pos );
				if ( d < nearest ) (nearest, best) = (d, e);
			}
			if ( best >= 0 )
			{
				var p = NearestOnEdge( Flat( path[k - 1].Pos ), Flat( path[k + 1].Pos ), Flat( Corner( node.Cell, best ) ), Flat( Corner( node.Cell, (best + 1) % 3 ) ) );
				var at = new Vec3( p.X, node.Pos.Y, p.Y );
				node.Pos = TerrainHeight( at.X, at.Z, out float height ) ? at with { Y = height } : at with { Y = HeightOn( node.Cell, at ) };
			}
			node.Flags |= PathFlags.Optimized;
		}
	}

	/// <summary>The point of the edge u→v nearest the line through a and b (where it crosses it, if it does).</summary>
	static Vec2 NearestOnEdge( Vec2 a, Vec2 b, Vec2 u, Vec2 v )
	{
		Vec2 r = b - a, s = v - u;
		float cross = r.X * s.Y - r.Y * s.X;
		if ( MathF.Abs( cross ) > 1e-9f )
		{
			var q = u - a;
			float w = (q.X * r.Y - q.Y * r.X) / cross;
			return u + s * Math.Clamp( w, 0, 1 );
		}
		var n = r.LengthSquared() > 1e-9f ? Vec2.Normalize( r ) : Vec2.UnitX;
		float Off( Vec2 p ) => MathF.Abs( (p - a).X * n.Y - (p - a).Y * n.X );
		return Off( u ) <= Off( v ) ? u : v;
	}

	/// <summary>
	/// The best transition onto the mesh from a navpoint, for a place (rfg_pf_find_best_transition_node RM 0xB15180): over the whole of its set, the
	/// transition or ladder transition (and jump and leap if allowed) switched on and on a switched-on cell whose way there and 1.5 times its straight
	/// distance to the place are least. Links blocked (4) aren't taken; a drop point only from a hole in a floor; doors to doors only if allowed.
	/// </summary>
	NavPoint BestTransition( Vec3 to, NavPoint from, out float length, bool jumps, bool doors, uint excluded )
	{
		length = 0;
		int session = ++_session;
		var open = new PriorityQueue<NavPoint, float>();
		from.Session = session;
		from.G = 0;
		from.Closed = false;
		open.Enqueue( from, 0 );
		NavPoint best = null;
		float score = float.MaxValue;
		while ( open.TryDequeue( out var point, out float g ) )
		{
			if ( point.Closed || g > point.G + 1e-4f ) continue;
			point.Closed = true;
			bool kind = point.Type is 11 or 12 || jumps && point.Type is 15 or 16;
			if ( kind && point.Handle != excluded && point.Off == 0 && point.Cell >= 0 && !Shut( point.Cell ) )
			{
				float s = point.G + 1.5f * Vec3.Distance( point.Pos, to );
				if ( s < score ) (score, best, length) = (s, point, point.G);
			}
			for ( int k = 0; k < point.Links.Count; k++ )
			{
				var link = point.Links[k];
				if ( link.Deleted || (point.LinkOff[k] & 4) != 0 || Climb( point, link ) ) continue;
				if ( link.Type == 20 && point.Type != 19 ) continue;
				if ( link.Door && point.Door && !doors ) continue;
				float cost = point.G + Vec3.Distance( point.Pos, link.Pos );
				if ( link.Session == session && (link.Closed || cost >= link.G) ) continue;
				link.Session = session;
				link.Closed = false;
				link.G = cost;
				open.Enqueue( link, cost );
			}
		}
		return best;
	}

	/// <summary>A ladder's link, from one of its ends to the other. Ours: people don't climb ladders yet, so these aren't taken.</summary>
	static bool Climb( NavPoint a, NavPoint b ) => a.Type is 12 or 13 && b.Type is 12 or 13 && MathF.Abs( a.Pos.Y - b.Pos.Y ) > 1;

	/// <summary>
	/// The way over the network from one navpoint to another of its set (rfg_pf_find_path_between_nodes_of_same_set RM 0xAFAAF0), searched from
	/// the goal: navpoints switched off are left, jumps and leaps aren't gone on from, doors to doors are the EDF's, a hole in a floor leads only to
	/// its drop point or a jump, and a link switched off costs 2.5 times its length unless it is blocked (or goes up stairs), when it isn't taken.
	/// </summary>
	List<PathNode> NodePath( PathAsker who, NavPoint start, NavPoint goal )
	{
		if ( start is null || goal is null || start.Set != goal.Set || start == goal ) return null;
		int session = ++_session;
		var open = new PriorityQueue<NavPoint, float>();
		goal.Session = session;
		goal.G = 0;
		goal.Closed = false;
		goal.Prev = null;
		open.Enqueue( goal, Vec3.Distance( goal.Pos, start.Pos ) );
		bool found = false;
		while ( open.TryDequeue( out var point, out float f ) )
		{
			if ( point.Closed || f > point.G + Vec3.Distance( point.Pos, start.Pos ) + 1e-4f ) continue;
			point.Closed = true;
			if ( point == start ) { found = true; break; }
			if ( point.Off != 0 || point.Deleted || point.Type is 15 or 16 ) continue;
			for ( int k = 0; k < point.Links.Count; k++ )
			{
				var link = point.Links[k];
				if ( link.Deleted || link.Session == session && link.Closed || Climb( point, link ) ) continue;
				if ( point.Door && link.Door && !who.Edf ) continue;
				if ( point.Type == 19 && link.Type is not (20 or 15) ) continue;
				if ( point.Type == 20 && link.Type == 19 ) continue;
				float step = Vec3.Distance( point.Pos, link.Pos );
				if ( point.LinkOff[k] != 0 )
				{
					if ( (point.LinkOff[k] & 4) != 0 || point.Type == 14 && link.Type == 14 && link.Pos.Y > point.Pos.Y ) continue;
					step *= 2.5f;
				}
				float cost = point.G + step;
				if ( link.Session == session && cost >= link.G ) continue;
				link.Session = session;
				link.Closed = false;
				link.G = cost;
				link.Prev = point;
				open.Enqueue( link, cost + Vec3.Distance( link.Pos, start.Pos ) );
			}
		}
		if ( !found ) return null;
		var path = new List<PathNode>();
		for ( var point = start; point is not null; point = point.Prev )
		{
			var flags = point.Type switch { 15 => PathFlags.Jumping, 16 => PathFlags.Leap, 14 => PathFlags.Stairs, 12 or 13 => PathFlags.Ladder, _ => PathFlags.None };
			path.Add( new PathNode { Pos = point.Pos, Point = point, Cell = point.Cell, Flags = flags | PathFlags.Keep } );
			if ( point == goal ) break;
		}
		return path;
	}

	/// <summary>
	/// From the mesh onto the network (rfg_pf_find_path_from_navmesh_to_nodal RM 0xB1AAE0): the transition best for the start, from the goal's
	/// navpoint; over the mesh to it, then onto the network by its first link. The walk searches on from there.
	/// </summary>
	List<PathNode> MeshToNodes( PathAsker who, int s, Vec3 start, NavPoint gn, Vec3 goal )
	{
		var t = BestTransition( start, gn, out _, false, who.Edf, 0 );
		if ( t is null ) return null;
		int cell = t.Cell >= 0 ? t.Cell : CellAt( t.Pos, Traversal.Enabled, false, out _ );
		if ( cell < 0 ) return null;
		var on = Force( cell, t.Pos );
		var path = cell == s ? new List<PathNode> { new() { Pos = start, Cell = s, Flags = PathFlags.Optimized }, new() { Pos = on, Cell = cell } } : MeshPath( who, s, start, cell, on, 0 );
		if ( path is null ) return null;
		if ( Vec2.DistanceSquared( Flat( path[^1].Pos ), Flat( t.Pos ) ) < 0.1f )
		{
			var link = t.Links.FirstOrDefault( x => !x.Deleted && x.Type is 17 or 10 or 18 or 19 or 13 );
			if ( link is not null )
				path.Add( new PathNode { Pos = link.Pos, Point = link, Flags = PathFlags.Keep | (t.Type == 12 && link.Type == 13 ? PathFlags.Ladder : PathFlags.None) } );
		}
		if ( path.Count >= 2 && path[^2].Point is { } second ) who.Excluded = second.Handle;
		return path;
	}

	/// <summary>
	/// From the network onto the mesh (rfg_pf_find_path_from_nodal_to_navmesh RM 0xB1AEC0): over the network to the transition best for the goal,
	/// then a point on its cell. The mesh's way on is searched for when that is reached.
	/// </summary>
	List<PathNode> NodesToMesh( PathAsker who, NavPoint sn, int g, Vec3 goal )
	{
		var t = BestTransition( goal, sn, out _, false, who.Edf, 0 );
		if ( t is null || t.Cell < 0 ) return null;
		if ( t == sn ) return MeshPath( who, t.Cell, Force( t.Cell, t.Pos ), g, goal, 0 );
		var path = NodePath( who, sn, t );
		if ( path is null ) return null;
		path.Add( new PathNode { Pos = Force( t.Cell, t.Pos ), Cell = t.Cell } );
		who.Partial = true;
		return path;
	}

	/// <summary>
	/// Over the network (rfg_pf_find_path_between_nodes RM 0xB15AB0): within one set straight there; between sets to the transition best for the goal,
	/// and on from there when it is reached.
	/// </summary>
	List<PathNode> BetweenNodes( PathAsker who, NavPoint sn, NavPoint gn, Vec3 goal )
	{
		if ( sn.Set == gn.Set )
			return sn == gn ? new List<PathNode> { new() { Pos = goal, Point = gn } } : NodePath( who, sn, gn );
		var t = BestTransition( goal, sn, out _, false, who.Edf, who.Excluded );
		if ( t is null ) return null;
		var path = t == sn ? new List<PathNode> { new() { Pos = t.Pos, Point = t, Cell = t.Cell } } : NodePath( who, sn, t );
		who.Partial = true;
		return path;
	}

	/// <summary>
	/// The path as it is walked (finalize_path RM 0xAF3F00): a point within 0.1 m of the one before is dropped, and each looks on to the next.
	/// </summary>
	static List<PathNode> Finish( PathAsker who, List<PathNode> path )
	{
		for ( int k = path.Count - 1; k > 0; k-- )
			if ( Vec3.DistanceSquared( path[k].Pos, path[k - 1].Pos ) < 0.01f ) path.RemoveAt( k );
		for ( int k = 0; k < path.Count; k++ )
			path[k].Normal = k + 1 < path.Count ? SafeNormal( path[k + 1].Pos - path[k].Pos ) : k > 0 ? path[k - 1].Normal : Vec3.UnitZ;
		return path;
	}

	static Vec3 SafeNormal( Vec3 v ) => v.LengthSquared() > 1e-12f ? Vec3.Normalize( v ) : Vec3.UnitZ;

	// The rate limiter (Ai_pathfind_rate_limiter RM 0x16416B0): one search a frame; a request not asked again for 3 frames is dropped
	sealed class Request
	{
		public object Who;
		public int Priority, SinceFirst, SinceLast;
	}

	readonly List<Request> _requests = new();
	int _granted;

	/// <summary>
	/// Whether a person may search this frame (ai_queued_rate_limiter::request_immediate RM 0x68DE00): one a frame, the highest priority (0 low,
	/// 1 normal, 2 high) and then the oldest first. Those not granted must ask again each frame.
	/// </summary>
	public bool MaySearch( object who, int priority = 1 )
	{
		var request = _requests.FirstOrDefault( x => x.Who == who );
		if ( request is not null && request.Priority < priority ) { _requests.Remove( request ); request = null; }
		if ( request is null ) _requests.Add( request = new Request { Who = who, Priority = priority } );
		int room = 1 - _granted;
		int rank = _requests.OrderByDescending( x => x.Priority ).ThenByDescending( x => x.SinceFirst ).ToList().IndexOf( request );
		if ( rank < room )
		{
			_requests.Remove( request );
			_granted++;
			return true;
		}
		request.SinceLast = 0;
		return false;
	}

	/// <summary>ai_queued_rate_limiter::do_frame RM 0x68DEE0.</summary>
	void Limiter()
	{
		_granted = 0;
		foreach ( var request in _requests )
		{
			request.SinceFirst++;
			request.SinceLast++;
		}
		_requests.RemoveAll( x => x.SinceLast >= 3 );
	}
}
