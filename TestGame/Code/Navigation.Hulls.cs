using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// Detour hulls (nav_cell_detour_*): what lies still on the mesh, near the camera, is an outline seen from above, padded, that sight across the
/// mesh doesn't go through and that walkers go round. The mesh itself never changes.
/// </summary>
public sealed partial class Navigation
{
	/// <summary>An outline (convex_hull_2d): its corners seen from above going round, its box and height, and whose it is.</summary>
	public sealed class Hull
	{
		public object Owner;
		public Vec2[] Corners;
		public Vec2 Low, High;
		public float Bottom, Top;
		public Vec3 BuiltAt;
		/// <summary>A piece of a building that broke, or a vehicle: these block navpoints.</summary>
		public bool Blocks;
		public int Compound = -1;
	}

	/// <summary>Hulls merged where their boxes meet (compound_hull): what paths go round. Its number is its place in the list.</summary>
	public sealed class Compound
	{
		public int Id;
		public Vec2[] Corners;
		public Vec2 Low, High;
		public float Bottom, Top;
		public bool Blocks;
	}

	readonly Dictionary<object, Hull> _hulls = new();
	readonly List<Compound> _compounds = new();
	public IReadOnlyList<Compound> Compounds => _compounds;
	float _hullsAt;
	bool _hullsChanged;

	/// <summary>Within how far of the camera loose things are hulls (0x16B0190), in metres; people and vehicles anywhere.</summary>
	const float HullsWithin = 60;
	/// <summary>Padding: things 0.6 m, people 0.3125 m (create_convex_hull_for_request RM 0xAF89F0).</summary>
	const float ThingPad = 0.6f, PersonPad = 0.3125f;

	/// <summary>
	/// The hulls, looked at 4 times a second (Guerrilla: 200 requests a frame, round robin; ours by time): a building's loose part that is large, or
	/// 500 kg, or 3 m on a side (rfg_pf_should_avoid_mover RM 0xAEBC30), lying still (0.4 m/s to become one, 0.05 to stay), not flat (0.65 m high),
	/// within 1.9 m over the mesh and 60 m of the camera; a person standing still; a vehicle stopped (0.3 m/s, 0.2 to stay). One is made again once
	/// it has moved 0.5 m. Ours: a part's box is the box round its body in the world's axes, not its own.
	/// </summary>
	void Hulls()
	{
		if ( Time.Now - _hullsAt < 0.25f ) return;
		_hullsAt = Time.Now;
		var eye = Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : Vector3.Zero;
		var wanted = new HashSet<object>();
		int made = 0;
		void Consider( object owner, BBox box, float speed, float appear, float stay, float pad, bool blocks )
		{
			bool has = _hulls.TryGetValue( owner, out var hull );
			if ( speed > (has ? stay : appear) ) return;
			if ( box.Size.z < 0.65f * M ) return;
			var low = FromWorld( box.Mins );
			var high = FromWorld( box.Maxs );
			var middle = (low + high) / 2;
			if ( has && Vec3.DistanceSquared( hull.BuiltAt, middle ) < 0.25f )
			{
				wanted.Add( owner );
				return;
			}
			if ( made >= 11 ) { if ( has ) wanted.Add( owner ); return; }
			var under = new Vec3( MathF.Min( low.X, high.X ), MathF.Min( low.Y, high.Y ) - 1.9f, MathF.Min( low.Z, high.Z ) );
			var over = new Vec3( MathF.Max( low.X, high.X ), MathF.Max( low.Y, high.Y ), MathF.Max( low.Z, high.Z ) );
			if ( CellsIn( under, over, 1 ).Count == 0 ) return;
			made++;
			wanted.Add( owner );
			_hulls[owner] = Outline( owner, under with { Y = under.Y + 1.9f }, over, pad, blocks );
			_hullsChanged = true;
		}
		if ( Scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is { } world )
			foreach ( var building in world.Buildings )
				foreach ( var chunk in building.Chunks )
				{
					if ( !chunk.Body.IsValid() || chunk.Middle.Distance( eye ) > HullsWithin * M || chunk.Going > 0 ) continue;
					var box = chunk.Body.GetBounds();
					var size = box.Size / M;
					if ( !chunk.Large && chunk.Mass < 500 && MathF.Max( size.x, MathF.Max( size.y, size.z ) ) < 3 ) continue;
					Consider( chunk, box, chunk.Body.Velocity.Length / M, 0.4f, 0.05f, ThingPad, true );
				}
		foreach ( var person in Scene.GetAllComponents<Person>() )
		{
			if ( person.Thing is not { Dead: false } || person.Moving ) continue;
			var at = person.WorldPosition;
			Consider( person, new BBox( at - new Vector3( 0.25f, 0.25f, 0 ) * M, at + new Vector3( 0.25f, 0.25f, 1.9f ) * M ), 0, 0.01f, 0.01f, PersonPad, false );
		}
		foreach ( var vehicle in Scene.GetAllComponents<GuerrillaVehicle>() )
		{
			var body = vehicle.GetComponent<Rigidbody>();
			Consider( vehicle, vehicle.GameObject.GetBounds(), (body?.Velocity.Length ?? 0) / M, 0.3f, 0.2f, ThingPad, true );
		}
		foreach ( var owner in _hulls.Keys.ToList() )
			if ( !wanted.Contains( owner ) ) { _hulls.Remove( owner ); _hullsChanged = true; }
		if ( _hullsChanged ) Merge();
		_hullsChanged = false;
	}

	/// <summary>A box seen from above, padded: each side out by the padding (compute_convex_hull_from_oriented_bbox RM 0xAEF080, expand_convex_hull RM 0xAEE810).</summary>
	static Hull Outline( object owner, Vec3 low, Vec3 high, float pad, bool blocks ) => new()
	{
		Owner = owner,
		Corners = new[] { new Vec2( low.X - pad, low.Z - pad ), new Vec2( high.X + pad, low.Z - pad ), new Vec2( high.X + pad, high.Z + pad ), new Vec2( low.X - pad, high.Z + pad ) },
		Low = new Vec2( low.X - pad, low.Z - pad ),
		High = new Vec2( high.X + pad, high.Z + pad ),
		Bottom = low.Y,
		Top = high.Y,
		BuiltAt = (low + high) / 2,
		Blocks = blocks,
	};

	/// <summary>
	/// Hulls whose boxes meet are one compound, at most 15 and 100 m² (create_compound_hulls RM 0xB07C10), its outline round them all (ours: the
	/// convex outline; Guerrilla's joining of outlines wasn't followed). Those of breaking or vehicles block the navpoints and links in them
	/// (ncd_navpoint_collector RM 0xB022E0: reason 4, given back when no hull covers them).
	/// </summary>
	void Merge()
	{
		_compounds.Clear();
		var left = _hulls.Values.ToList();
		foreach ( var hull in left ) hull.Compound = -1;
		while ( left.Count > 0 )
		{
			var group = new List<Hull> { left[0] };
			left.RemoveAt( 0 );
			Vec2 low = group[0].Low, high = group[0].High;
			float bottom = group[0].Bottom, top = group[0].Top;
			for ( bool grew = true; grew && group.Count < 15; )
			{
				grew = false;
				for ( int k = 0; k < left.Count && group.Count < 15; k++ )
				{
					var hull = left[k];
					if ( hull.Low.X > high.X || hull.High.X < low.X || hull.Low.Y > high.Y || hull.High.Y < low.Y || hull.Bottom > top || hull.Top < bottom ) continue;
					var l = Vec2.Min( low, hull.Low );
					var h = Vec2.Max( high, hull.High );
					if ( (h.X - l.X) * (h.Y - l.Y) > 100 ) continue;
					(low, high, bottom, top) = (l, h, MathF.Min( bottom, hull.Bottom ), MathF.Max( top, hull.Top ));
					group.Add( hull );
					left.RemoveAt( k-- );
					grew = true;
				}
			}
			var compound = new Compound { Id = _compounds.Count, Corners = Convex( Corners( group ) ), Low = low, High = high, Bottom = bottom, Top = top, Blocks = group.Any( x => x.Blocks ) };
			foreach ( var hull in group ) hull.Compound = compound.Id;
			_compounds.Add( compound );
		}
		Block();
	}

	static List<Vec2> Corners( List<Hull> hulls )
	{
		var all = new List<Vec2>();
		foreach ( var hull in hulls ) all.AddRange( hull.Corners );
		return all;
	}

	/// <summary>The convex outline round points, going round anticlockwise seen from above (x right, z forward).</summary>
	static Vec2[] Convex( IEnumerable<Vec2> points )
	{
		var p = points.Distinct().OrderBy( v => v.X ).ThenBy( v => v.Y ).ToList();
		if ( p.Count < 3 ) return p.ToArray();
		static float Cross( Vec2 o, Vec2 a, Vec2 b ) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
		var hull = new List<Vec2>();
		foreach ( var v in p )
		{
			while ( hull.Count >= 2 && Cross( hull[^2], hull[^1], v ) <= 0 ) hull.RemoveAt( hull.Count - 1 );
			hull.Add( v );
		}
		int lower = hull.Count + 1;
		for ( int k = p.Count - 2; k >= 0; k-- )
		{
			while ( hull.Count >= lower && Cross( hull[^2], hull[^1], p[k] ) <= 0 ) hull.RemoveAt( hull.Count - 1 );
			hull.Add( p[k] );
		}
		hull.RemoveAt( hull.Count - 1 );
		return hull.ToArray();
	}

	/// <summary>Navpoints and links of the network's walking types (10 to 16) under a blocking compound are blocked (4); the rest have it taken off.</summary>
	void Block()
	{
		foreach ( var point in _points.Values )
		{
			point.Off = (byte)(point.Off & ~4);
			for ( int k = 0; k < point.LinkOff.Count; k++ ) point.LinkOff[k] = (byte)(point.LinkOff[k] & ~4);
		}
		foreach ( var compound in _compounds )
		{
			if ( !compound.Blocks ) continue;
			foreach ( var point in _points.Values )
			{
				if ( point.Deleted || point.Type is < 10 or > 16 ) continue;
				var at = Flat( point.Pos );
				if ( at.X < compound.Low.X - 5 || at.X > compound.High.X + 5 || at.Y < compound.Low.Y - 5 || at.Y > compound.High.Y + 5 ) continue;
				if ( point.Pos.Y >= compound.Bottom - 0.95f && point.Pos.Y <= compound.Top && Inside( compound, point.Pos ) ) point.Off |= 4;
				for ( int k = 0; k < point.Links.Count; k++ )
				{
					var link = point.Links[k];
					var way = SafeNormal( link.Pos - point.Pos );
					var a = point.Pos + way * point.Radius;
					var b = link.Pos - way * link.Radius;
					if ( MathF.Max( a.Y, b.Y ) < compound.Bottom - 0.95f || MathF.Min( a.Y, b.Y ) > compound.Top ) continue;
					if ( Enters( compound, Flat( a ), Flat( b ), out _ ) ) point.LinkOff[k] |= 4;
				}
			}
		}
	}

	/// <summary>Whether a place is inside a compound's outline, seen from above.</summary>
	public static bool Inside( Compound compound, Vec3 at ) => Inside( compound.Corners, Flat( at ), 0.01f );

	static bool Inside( Vec2[] corners, Vec2 p, float margin )
	{
		if ( corners.Length < 3 ) return false;
		for ( int k = 0; k < corners.Length; k++ )
		{
			var a = corners[k];
			var b = corners[(k + 1) % corners.Length];
			var edge = b - a;
			float length = edge.Length();
			if ( length < 1e-6f ) continue;
			if ( (edge.X * (p.Y - a.Y) - edge.Y * (p.X - a.X)) / length < margin ) return false;
		}
		return true;
	}

	/// <summary>Whether the segment a→b goes into the outline (does_linesegment_enter_compound_hull), and where along it, from 0 to 1, it first does.</summary>
	static bool Enters( Compound compound, Vec2 a, Vec2 b, out float entry )
	{
		entry = 0;
		var corners = compound.Corners;
		if ( corners.Length < 3 ) return false;
		if ( MathF.Max( a.X, b.X ) < compound.Low.X || MathF.Min( a.X, b.X ) > compound.High.X || MathF.Max( a.Y, b.Y ) < compound.Low.Y || MathF.Min( a.Y, b.Y ) > compound.High.Y ) return false;
		// Cyrus-Beck against the outline drawn in by a centimetre, so walking along it isn't going in
		const float In = 0.01f;
		float from = 0, to = 1;
		var way = b - a;
		for ( int k = 0; k < corners.Length; k++ )
		{
			var p = corners[k];
			var q = corners[(k + 1) % corners.Length];
			var edge = q - p;
			float length = edge.Length();
			if ( length < 1e-6f ) continue;
			var inward = new Vec2( -edge.Y, edge.X ) / length;
			float distance = Vec2.Dot( a - p, inward ) - In, rate = Vec2.Dot( way, inward );
			if ( MathF.Abs( rate ) < 1e-9f )
			{
				if ( distance < 0 ) return false;
				continue;
			}
			float t = -distance / rate;
			if ( rate > 0 ) from = MathF.Max( from, t );
			else to = MathF.Min( to, t );
			if ( from > to ) return false;
		}
		entry = from;
		return to - from > 1e-4f;
	}

	/// <summary>Where a leg going through an outline comes out of it, 5 cm past it; its end if it doesn't.</summary>
	static Vec3 LeaveAt( Compound compound, Vec3 a, Vec3 b )
	{
		var corners = compound.Corners;
		float to = 1;
		var way = Flat( b - a );
		for ( int k = 0; k < corners.Length; k++ )
		{
			var p = corners[k];
			var edge = corners[(k + 1) % corners.Length] - p;
			float length = edge.Length();
			if ( length < 1e-6f ) continue;
			var inward = new Vec2( -edge.Y, edge.X ) / length;
			float rate = Vec2.Dot( way, inward );
			if ( rate >= 0 ) continue;
			to = MathF.Min( to, -Vec2.Dot( Flat( a ) - p, inward ) / rate );
		}
		float extra = way.Length() > 1e-6f ? 0.05f / way.Length() : 0;
		return Vec3.Lerp( a, b, Math.Clamp( to + extra, 0, 1 ) );
	}

	/// <summary>A person's own hull taken out as it sets out (human_move_path_set RM 0xA30BA0); the hulls are merged again.</summary>
	public void Forget( object owner )
	{
		if ( _hulls.Remove( owner ) ) Merge();
	}

	/// <summary>Whether a straight line goes into a compound's outline at the height it is at (nav_cell_detour_test_line_of_sight RM 0xB0C230).</summary>
	bool HullAcross( Vec3 from, Vec3 to, int except = -1 ) => FirstHull( from, to, except, out _ ) is not null;

	Compound FirstHull( Vec3 from, Vec3 to, int except, out float entry )
	{
		entry = 1;
		Compound first = null;
		foreach ( var compound in _compounds )
		{
			if ( compound.Id == except || MathF.Max( from.Y, to.Y ) < compound.Bottom - 1.9f || MathF.Min( from.Y, to.Y ) > compound.Top ) continue;
			if ( Enters( compound, Flat( from ), Flat( to ), out float t ) && t < entry ) (entry, first) = (t, compound);
		}
		return first;
	}

	/// <summary>
	/// The path's next 15 m looked over for hulls (nav_cell_detour_add_detour_points_to_path RM 0xB1E960, every 150-300 ms as it is walked): where a
	/// leg goes into one, its corners the shorter way round, each seen from the one before across the mesh (get_shortest_detour_path RM 0xB17D70),
	/// take the place of the points inside. A goal inside it ends at its outline. With no way round, the cells under it are impassable for a search
	/// again from here (up to 4 such hulls, for goals within 5 m of the last); if that finds nothing the walk has failed.
	/// </summary>
	public bool Detour( PathAsker who, object self, Vec3 at, int cell, List<PathNode> path, Vec3 goal, out bool failed )
	{
		failed = false;
		if ( _compounds.Count == 0 || path.Count == 0 ) return false;
		// Its own hull isn't in its way (ai_system::pathfind_to and human_move_path_set RM 0xA30BA0 take it out; ours leaves out what it is in)
		int own = self is not null && _hulls.TryGetValue( self, out var mine ) ? mine.Compound : -1;
		bool changed = false;
		var from = at;
		int fromCell = cell;
		// Starting inside another's: out by its nearest corner first (add_detour_points_for_path_starting_in_compound_hull)
		foreach ( var inside in _compounds )
		{
			if ( inside.Id == own || inside.Corners.Length < 3 || !Inside( inside, at ) || at.Y < inside.Bottom - 1.9f || at.Y > inside.Top ) continue;
			var corner = inside.Corners.OrderBy( x => Vec2.DistanceSquared( x, Flat( at ) ) ).First();
			var outside = new Vec3( corner.X, at.Y, corner.Y );
			int outCell = CellAt( outside, Traversal.Enabled, false, out var on );
			if ( outCell < 0 ) continue;
			path.Insert( 0, new PathNode { Pos = on, Cell = outCell, Hull = inside.Id } );
			(from, fromCell, changed) = (on, outCell, true);
			break;
		}
		float walked = 0;
		for ( int k = changed ? 1 : 0; k < path.Count && walked < 15; k++ )
		{
			var node = path[k];
			var compound = FirstHull( from, node.Pos, node.Hull, out _ );
			if ( compound is not null && compound.Id == own ) compound = null;
			if ( compound is null || node.Point is not null && node.Cell < 0 )
			{
				walked += Vec3.Distance( from, node.Pos );
				(from, fromCell) = (node.Pos, node.Cell >= 0 ? node.Cell : fromCell);
				continue;
			}
			int exit = k;
			while ( exit < path.Count && Inside( compound, path[exit].Pos ) ) exit++;
			if ( exit >= path.Count )
			{
				// The goal is inside: the path ends where it meets the outline
				Enters( compound, Flat( from ), Flat( path[^1].Pos ), out float t );
				var end = Vec3.Lerp( from, path[^1].Pos, MathF.Max( 0, t - 0.01f ) );
				path.RemoveRange( k, path.Count - k );
				path.Add( new PathNode { Pos = end, Cell = fromCell, Hull = compound.Id } );
				return true;
			}
			// Where the path leaves it (get_path_exit_point_from_compound_hull): on the leg into the first point outside, a little past the outline
			var legFrom = exit == k ? from : path[exit - 1].Pos;
			var legTo = path[exit].Pos;
			var leaving = LeaveAt( compound, legFrom, legTo );
			int leavingCell = CellAt( leaving, Traversal.Enabled, false, out var leavingOn );
			var leave = leavingCell >= 0 ? new PathNode { Pos = leavingOn, Cell = leavingCell } : path[exit];
			// And where it meets it: the way round starts there, 5 cm short of the outline (the leg up to it is clear)
			Enters( compound, Flat( from ), Flat( node.Pos ), out float into );
			float back = Vec3.Distance( from, node.Pos ) is > 1e-4f and var legLength ? 0.05f / legLength : 0;
			var meeting = Vec3.Lerp( from, node.Pos, MathF.Max( 0, into - back ) );
			int meetingCell = CellFrom( fromCell, meeting, Traversal.Enabled, false, out var meetingOn );
			if ( meetingCell >= 0 && Vec3.DistanceSquared( meetingOn, from ) > 0.01f ) (from, fromCell) = (meetingOn, meetingCell);
			else meetingCell = -1;
			var round = Round( compound, from, fromCell, leave );
			if ( round is not null && leave != path[exit] ) round.Add( leave );
			if ( round is not null && meetingCell >= 0 ) round.Insert( 0, new PathNode { Pos = meetingOn, Cell = meetingCell } );
			if ( round is null )
			{
				if ( Shown > 1 )
				{
					var reasons = string.Join( "; ", compound.Corners.Select( x => { int c = CellAt( new Vec3( x.X, from.Y, x.Y ), Traversal.Enabled, false, out var o ); return c < 0 ? "no cell" : Sees( fromCell, from, c, o, false ) ? "seen" : "unseen"; } ) );
					Log.Info( $"detour: no way round hull {compound.Id} ({compound.Corners.Length} corners, {_hulls.Values.Count( x => x.Compound == compound.Id )} hulls) from {from} (cell {fromCell}, inside {Inside( compound, from )}) to {path[exit].Pos}; own {own}; corners: {reasons}" );
				}
				failed = !Impassable( who, at, goal, compound, path );
				return !failed;
			}
			path.RemoveRange( k, exit - k );
			path.InsertRange( k, round );
			changed = true;
			walked += Vec3.Distance( from, round[0].Pos );
			(from, fromCell) = (round[^1].Pos, round[^1].Cell >= 0 ? round[^1].Cell : fromCell);
			k += round.Count - 1;
		}
		if ( changed ) Finish( who, path );
		return changed;
	}

	/// <summary>The corners of the outline the shorter way round from a place to a point beyond, each seen from the one before; null if neither way goes.</summary>
	List<PathNode> Round( Compound compound, Vec3 from, int fromCell, PathNode to )
	{
		var corners = compound.Corners;
		int count = corners.Length;
		List<PathNode> best = null;
		float shortest = float.MaxValue;
		// The corner nearest each way: start from the one the place sees, and go round each way till the point beyond is seen
		for ( int side = -1; side <= 1; side += 2 )
		{
			int start = -1;
			float near = float.MaxValue;
			for ( int k = 0; k < count; k++ )
			{
				if ( Enters( compound, Flat( from ), corners[k], out _ ) ) continue;
				float d = Vec2.Distance( Flat( from ), corners[k] );
				if ( d < near ) (near, start) = (d, k);
			}
			if ( start < 0 ) return null;
			// Two ways from the nearest corner seen
			var list = new List<PathNode>();
			int c = start;
			var last = from;
			int lastCell = fromCell;
			float length = 0;
			bool ok = false;
			for ( int step = 0; step <= count; step++ )
			{
				var flat = corners[c];
				var at = new Vec3( flat.X, from.Y, flat.Y );
				int atCell = CellAt( at, Traversal.Enabled, false, out var on );
				if ( atCell < 0 || !Sees( lastCell, last, atCell, on, false ) ) break;
				list.Add( new PathNode { Pos = on, Cell = atCell, Hull = compound.Id } );
				length += Vec3.Distance( last, on );
				(last, lastCell) = (on, atCell);
				if ( !Enters( compound, flat, Flat( to.Pos ), out _ ) && (to.Cell < 0 || Sees( atCell, on, to.Cell, to.Pos, false )) )
				{
					length += Vec3.Distance( on, to.Pos );
					ok = true;
					break;
				}
				c = (c + side + count) % count;
			}
			if ( ok && length < shortest ) (shortest, best) = (length, list);
		}
		return best;
	}

	/// <summary>
	/// The cells under a hull there is no way round made impassable (flag 4) for a search from here (ncd_add_impassable_nav_cells_for_compound_hull RM
	/// 0xB07F40: a cell whose first corner is inside, or two of whose edges to switched-on cells go in; not the start's or the goal's; at most 384),
	/// and the path replaced by what it finds. False if it finds nothing.
	/// </summary>
	bool Impassable( PathAsker who, Vec3 at, Vec3 goal, Compound compound, List<PathNode> path )
	{
		int start = CellFrom( who.Hint, at, Traversal.Enabled, false, out _ ), end = CellAt( goal, Traversal.Enabled, false, out _ );
		_impassable.Clear();
		foreach ( int cell in CellsIn( new Vec3( compound.Low.X, compound.Bottom - 3.8f, compound.Low.Y ), new Vec3( compound.High.X, compound.Top + 3.8f, compound.High.Y ) ) )
		{
			if ( cell == start || cell == end || _impassable.Count >= 384 ) continue;
			int entering = 0;
			for ( int e = 0; e < 3; e++ )
				if ( Across( cell, e ) is >= 0 and var next && (CellOf( next ).Flags & 0x08) == 0 && Enters( compound, Flat( Corner( cell, e ) ), Flat( Corner( cell, (e + 1) % 3 ) ), out _ ) ) entering++;
			if ( Inside( compound.Corners, Flat( Corner( cell, 0 ) ), 0 ) || entering >= 2 ) _impassable.Add( cell );
		}
		int shut = _impassable.Count;
		var again = Pathfind( who, at, goal, -1, out var result );
		_impassable.Clear();
		if ( Shown > 1 ) Log.Info( $"detour: searched again with {shut} cells impassable: {result}" );
		if ( again is null ) return false;
		path.Clear();
		path.AddRange( again );
		return true;
	}
}
