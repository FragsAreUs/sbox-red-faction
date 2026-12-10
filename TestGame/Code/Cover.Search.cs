using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>Guerrilla's cover search (cover_selection_do_search RM 0x6BC8A0, cover_search_object::do_search RM 0x6BC740).</summary>
public sealed partial class Cover
{
	int _searches;

	/// <summary>Whether one more search may run this frame: 3 (Ai_cover_search_limiter RM 0x1641690).</summary>
	public bool MaySearch => _searches < 3;

	/// <summary>A place on the search: a cell, a navpoint or a node.</summary>
	readonly record struct Step( int Cell, Navigation.NavPoint Point, Node Node, Vec3 Pos, float Travel );

	/// <summary>
	/// The node nearest by way of walking (cheapest first over cells, navpoints and nodes, at most 350 places) that shields from a threat: of the nodes
	/// within 0.6 of the search distance (at most 150 looked at, 100 kept: get_candidate_cover_nodes RM 0x65A6F0), on, not the one left out, facing the
	/// threat, not backing out of range nor walking into it; reached within the distance × 1 to 1.5 (by the threat's distance, 10 to 40 m) by a way
	/// that costs up to 5 times its length near the threat (get_travel_cost RM 0x5E6A50); free, unobstructed and offensive against it (or defensive
	/// only, when allowed, 5 m dearer for one armed: do_secondary_cover_evaluation RM 0x69B430). Null if none, or past the 3 searches a frame. Against
	/// a place instead of the threat itself (cover_last_location's search against the believed position, 1.9 m up: RM 0x6C1EB0), given.
	/// </summary>
	public Node Search( Person asker, WorldThing threat, float distance, bool allowDefensive, Node ignore, Vector3? place = null )
	{
		if ( !MaySearch || Scene.GetSystem<Navigation>() is not { } nav || threat is null ) return null;
		_searches++;
		var me = Navigation.FromWorld( asker.WorldPosition );
		var t = Navigation.FromWorld( place ?? threat.WorldPosition );
		var aim = t + new Vec3( 0, place is null ? 1.6f : 1.9f, 0 );
		float initial = Vec3.Distance( me, t );
		var data = asker.HeldData;
		bool ranged = data is { IsFirearm: true };
		float minFire = ranged ? data.Values.Number( "min_engagement_distance" ) : 10, maxFire = ranged ? data.Values.Number( "range_max", 35 ) : 50;
		var theirs = threat.GetComponent<Person>()?.HeldData ?? threat.GetComponent<PlayerWeapons>()?.Current?.Data;
		float avoid = theirs is { IsFirearm: true } ? MathF.Max( 0.1f, theirs.Values.Number( "min_engagement_distance", 5 ) ) : 5;
		float maxTravel = distance * MathX.Lerp( 1, 1.5f, Math.Clamp( (initial - 10) / 30, 0, 1 ) ), maxCollect = maxTravel * 0.6f;
		if ( MathF.Max( 0, initial - maxTravel ) > maxFire ) return null;

		// The candidates
		var toThreat = SafeFlat( t - me );
		var candidates = new List<(Node Node, Navigation.NavPoint Point)>();
		int looked = 0;
		foreach ( var node in Nodes )
		{
			if ( candidates.Count >= 100 || looked >= 150 ) break;
			if ( Vec3.DistanceSquared( node.Pos, me ) > maxCollect * maxCollect ) continue;
			looked++;
			if ( !node.Enabled || node == ignore || node.Cell < 0 && !node.OnMover ) continue;
			if ( Vec3.Dot( node.Forward, t - node.Pos ) < 0 ) continue;
			var off = node.Pos - me;
			float along = Vec3.Dot( off, toThreat ), length = off.Length(), cos = length > 1e-4f ? along / length : 0;
			float fromThreat = Vec3.Distance( node.Pos, t );
			if ( fromThreat > maxFire && along <= -0.5f && cos <= -0.174f ) continue;
			if ( fromThreat < minFire && along >= 0.5f && cos >= 0.174f ) continue;
			Navigation.NavPoint point = null;
			if ( node.OnMover )
			{
				point = nav.Points.Where( p => !p.Deleted && p.Parent == node.Parent && p.Type is >= 10 and <= 17 && !(p.Transition && p.Links.Count == 1)
					&& MathF.Abs( p.Pos.Y - node.Pos.Y ) <= 1 ).MinBy( p => Vec3.DistanceSquared( p.Pos, node.Pos ) );
				if ( point is null || Vec3.Distance( point.Pos, node.Pos ) > 4 ) continue;
			}
			candidates.Add( (node, point) );
		}
		if ( candidates.Count == 0 ) return null;

		// The walk, cheapest first (do_astar_search RM 0x6B6470: no guess, so Dijkstra's)
		float Cost( Vec3 a, Vec3 b )
		{
			float d = Vec3.Distance( a, b );
			if ( d < 0.001f ) return 0;
			float toward = Vec3.Dot( Vec3.Normalize( b - a ), SafeFlat( t - a ) with { Y = 0 } );
			if ( toward < 0 ) return d;
			var ab = b - a;
			float k = Math.Clamp( Vec3.Dot( t - a, ab ) / ab.LengthSquared(), 0, 1 );
			float near = Vec3.Distance( a + ab * k, t );
			return near >= avoid ? d : d * MathF.Pow( 5, (1 - near / avoid) * toward );
		}
		var open = new PriorityQueue<Step, float>();
		var seenCells = new HashSet<int>();
		var seenPoints = new HashSet<Navigation.NavPoint>();
		var evaluated = new Dictionary<Node, float?>();
		int places = 0;
		int start = nav.CellFrom( asker.Asker.Hint, me, Navigation.Traversal.Enabled, false, out _ );
		if ( start >= 0 ) open.Enqueue( new Step( start, null, null, me, 0 ), 0 );
		else if ( nav.Points.Where( p => !p.Deleted && Vec3.Distance( p.Pos, me ) < 3 ).MinBy( p => Vec3.Distance( p.Pos, me ) ) is { } nearest )
			open.Enqueue( new Step( -1, nearest, null, nearest.Pos, Vec3.Distance( nearest.Pos, me ) ), 0 );
		else return null;
		void Reach( Node node, Vec3 from, float travel )
		{
			if ( !evaluated.TryGetValue( node, out var firing ) ) evaluated[node] = firing = Evaluate( node, asker, threat, aim, allowDefensive, ranged );
			if ( firing is null ) return;
			float total = travel + Cost( from, node.Pos ) + firing.Value;
			if ( total <= maxTravel && places++ < 350 ) open.Enqueue( new Step( -1, null, node, node.Pos, total ), total );
		}
		while ( open.TryDequeue( out var step, out float cost ) )
		{
			if ( step.Node is { } found ) return found;
			if ( step.Cell >= 0 )
			{
				if ( !seenCells.Add( step.Cell ) ) continue;
				for ( int e = 0; e < 3; e++ )
				{
					int next = nav.Across( step.Cell, e );
					if ( next < 0 || seenCells.Contains( next ) || (nav.CellOf( next ).Flags & 0x08) != 0 ) continue;
					var middle = nav.EdgeMiddle( step.Cell, e );
					float travel = step.Travel + Cost( step.Pos, middle );
					if ( travel <= maxTravel && places++ < 350 ) open.Enqueue( new Step( next, null, null, middle, travel ), travel );
				}
				foreach ( var point in nav.PointsOn( step.Cell ) )
				{
					float travel = step.Travel + Cost( step.Pos, point.Pos );
					if ( !point.Deleted && !seenPoints.Contains( point ) && travel <= maxTravel && places++ < 350 ) open.Enqueue( new Step( -1, point, null, point.Pos, travel ), travel );
				}
				foreach ( var (node, _) in candidates )
					if ( !node.OnMover && node.Cell == step.Cell ) Reach( node, step.Pos, step.Travel );
			}
			else if ( step.Point is { } point )
			{
				if ( !seenPoints.Add( point ) ) continue;
				if ( point.Transition && point.Cell >= 0 && !seenCells.Contains( point.Cell ) && places++ < 350 )
					open.Enqueue( new Step( point.Cell, null, null, point.Pos, step.Travel ), step.Travel );
				for ( int k = 0; k < point.Links.Count; k++ )
				{
					var link = point.Links[k];
					if ( link.Deleted || link.Off != 0 || (point.LinkOff[k] & 4) != 0 || seenPoints.Contains( link ) ) continue;
					float travel = step.Travel + Cost( point.Pos, link.Pos );
					if ( travel <= maxTravel && places++ < 350 ) open.Enqueue( new Step( -1, link, null, link.Pos, travel ), travel );
				}
				foreach ( var (node, by) in candidates )
					if ( node.OnMover && by == point ) Reach( node, point.Pos, step.Travel );
			}
		}
		return null;
	}

	/// <summary>
	/// A node to advance to (get_cover_node_for_advance RM 0x6597A0): of at most 100 placed nodes in a box toward the target (10 m to each side and up
	/// and down, from 5 m ahead out to the target's distance less the weapon's min_engagement_distance, at most 20 m; none if that is under 10 m),
	/// on and not reached by a building's navpoints, looked at from one at random on: the first offensive against it (its line of fire and occupancy
	/// looked at, not the range), else the last that is defensive only. With whether it is defensive only. Ours: a node with no cell can't be walked to.
	/// </summary>
	public (Node Node, bool DefensiveOnly) ForAdvance( Person asker, WorldThing target, Vec3 aim )
	{
		var data = asker.HeldData;
		if ( data is null || data.IsThrown || data.IsMelee ) return (null, false);
		var me = Navigation.FromWorld( asker.WorldPosition );
		var t = Navigation.FromWorld( target.WorldPosition );
		float d = Vec3.Distance( me, t );
		if ( d < 1e-3f ) return (null, false);
		var ahead = (t - me) / d;
		var side = Vec3.Cross( Vec3.UnitY, ahead );
		side = side.LengthSquared() > 1e-6f ? Vec3.Normalize( side ) : Vec3.UnitX;
		var up = Vec3.Cross( ahead, side );
		float half = MathF.Max( 10, MathF.Min( d, 20 ) ) / 2, depth = MathF.Min( d - data.Values.Number( "min_engagement_distance" ), 20 );
		if ( depth < 10 ) return (null, false);
		var found = new List<Node>();
		foreach ( var node in Nodes )
		{
			if ( found.Count >= 100 ) break;
			var off = node.Pos - me;
			float z = Vec3.Dot( off, ahead );
			if ( z < 5 || z > depth || MathF.Abs( Vec3.Dot( off, side ) ) > half || MathF.Abs( Vec3.Dot( off, up ) ) > half ) continue;
			found.Add( node );
		}
		Node defensive = null;
		int start = found.Count > 0 ? Game.Random.Int( 0, found.Count - 1 ) : 0;
		for ( int k = 0; k < found.Count; k++ )
		{
			var node = found[(start + k) % found.Count];
			if ( node.OnMover || node.Cell < 0 || !node.Enabled ) continue;
			var gives = Check( node, aim, asker, true, true, false );
			if ( gives == Gives.Offensive ) return (node, false);
			if ( gives == Gives.DefensiveOnly ) defensive = node;
		}
		return (defensive, defensive is not null);
	}

	/// <summary>
	/// do_secondary_cover_evaluation: occupied → no; something loose standing in it (a box 0.6 m across and 1.8 m high, 1.325 crouched without pop up:
	/// cover_selection_node_is_obstructed_by_geometry RM 0x679390; ours: anything that moves, not the building it hangs on) → no; against the threat
	/// none → no, defensive only → no unless allowed, then 5 m dearer for one armed. The extra cost, or null.
	/// </summary>
	float? Evaluate( Node node, Person asker, WorldThing threat, Vec3 aim, bool allowDefensive, bool armed )
	{
		if ( Occupied( node, asker ) ) return null;
		float height = node.Crouch && !node.Popup ? 1.325f : 1.8f;
		var at = Navigation.World( node.Pos );
		foreach ( var hit in Scene.Trace.Box( new BBox( new Vector3( -0.3f, -0.3f, 0.1f ) * M, new Vector3( 0.3f, 0.3f, height ) * M ), at, at ).WithoutTags( BodyRagdoll.Tag, "person" ).RunAll() )
			if ( hit.Body is { BodyType: PhysicsBodyType.Dynamic or PhysicsBodyType.Keyframed } ) return null;
		var gives = Check( node, aim, asker, false, true, true );
		if ( gives == Gives.None || gives == Gives.DefensiveOnly && !allowDefensive ) return null;
		return gives == Gives.DefensiveOnly && armed ? 5 : 0;
	}
}
