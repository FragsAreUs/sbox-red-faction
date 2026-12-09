using GeoMod.Guerrilla;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>Finding cells and points on the people's mesh, and seeing across it.</summary>
public sealed partial class Navigation
{
	/// <summary>Which cells a lookup takes (nav_cell_traversal_rule): those switched on, also the light structures' (0x08 with 0x10), or all.</summary>
	public enum Traversal { Enabled, EnabledPlusLight, All }

	/// <summary>Cells made impassable for one search (flag 0x04; Impassable_nav_cells, at most 384, RM 0x35B9088).</summary>
	readonly HashSet<int> _impassable = new();

	/// <summary>Whether the search goes into it: not switched off (0x08) nor made impassable for this search (0x04), the mask 0x0C (RM 0xB1570B).</summary>
	bool Shut( int cell ) => (CellOf( cell ).Flags & 0x08) != 0 || _impassable.Contains( cell );

	/// <summary>Whether a lookup by this rule takes it (bb_pf_get_nav_cell RM 0xB0E19F).</summary>
	bool Takes( int cell, Traversal rule )
	{
		byte flags = CellOf( cell ).Flags;
		if ( (flags & 0x08) == 0 ) return true;
		return rule == Traversal.All || rule == Traversal.EnabledPlusLight && (flags & 0x10) != 0;
	}

	/// <summary>The ground's height in Guerrilla's height fields (havok_terrain_height); false where no zone in has it.</summary>
	public bool TerrainHeight( float x, float z, out float height )
	{
		height = 0;
		foreach ( var zone in _zones.Values )
		{
			if ( x < zone.CornerX || z < zone.CornerZ || x >= zone.CornerX + ZoneGrid.Size || z >= zone.CornerZ + ZoneGrid.Size ) continue;
			if ( zone.Heights is { } heights && heights.At( x - zone.CornerX, z - zone.CornerZ, out height, out _ ) ) return true;
		}
		return false;
	}

	readonly HashSet<int> _seen = new();

	/// <summary>The cells whose boxes meet a box, in the zones in.</summary>
	List<int> CellsIn( Vec3 low, Vec3 high, int most = int.MaxValue )
	{
		var found = new List<int>();
		_seen.Clear();
		foreach ( var zone in _zones.Values )
		{
			for ( int x = (int)MathF.Floor( low.X / GridSize ); x <= (int)MathF.Floor( high.X / GridSize ); x++ )
				for ( int z = (int)MathF.Floor( low.Z / GridSize ); z <= (int)MathF.Floor( high.Z / GridSize ); z++ )
				{
					if ( !zone.Grid.TryGetValue( Square( x, z ), out var list ) ) continue;
					foreach ( int c in list )
					{
						if ( zone.Low[c * 3] > high.X || zone.High[c * 3] < low.X || zone.Low[c * 3 + 1] > high.Y || zone.High[c * 3 + 1] < low.Y || zone.Low[c * 3 + 2] > high.Z || zone.High[c * 3 + 2] < low.Z ) continue;
						if ( !_seen.Add( Ref( zone.Slot, c ) ) ) continue;
						found.Add( Ref( zone.Slot, c ) );
						if ( found.Count >= most ) return found;
					}
				}
		}
		return found;
	}

	static Vec2 Flat( Vec3 v ) => new( v.X, v.Z );

	/// <summary>Whether a place is over or under the cell, seen from above (nav_cell_is_point_in_cell_column RM 0xB09340).</summary>
	public bool InColumn( int cell, Vec3 at )
	{
		Vec2 p = Flat( at ), a = Flat( Corner( cell, 0 ) ), b = Flat( Corner( cell, 1 ) ), c = Flat( Corner( cell, 2 ) );
		float Side( Vec2 u, Vec2 v ) => (v.X - u.X) * (p.Y - u.Y) - (v.Y - u.Y) * (p.X - u.X);
		float s0 = Side( a, b ), s1 = Side( b, c ), s2 = Side( c, a );
		const float Slack = -1e-4f;
		return s0 >= Slack && s1 >= Slack && s2 >= Slack || s0 <= -Slack && s1 <= -Slack && s2 <= -Slack;
	}

	/// <summary>The cell's height under a place, on its plane.</summary>
	public float HeightOn( int cell, Vec3 at )
	{
		Vec3 a = Corner( cell, 0 ), b = Corner( cell, 1 ), c = Corner( cell, 2 );
		var normal = Vec3.Cross( b - a, c - a );
		if ( MathF.Abs( normal.Y ) < 1e-6f ) return a.Y;
		return a.Y - (normal.X * (at.X - a.X) + normal.Z * (at.Z - a.Z)) / normal.Y;
	}

	/// <summary>A place put into the cell: its nearest point seen from above, at the cell's height there (nav_cell_force_point_to_cell RM 0xB094D0).</summary>
	public Vec3 Force( int cell, Vec3 at )
	{
		Vec2 p = Flat( at );
		if ( !InColumn( cell, at ) )
		{
			float best = float.MaxValue;
			var near = p;
			for ( int k = 0; k < 3; k++ )
			{
				var q = ClosestOnSegment( p, Flat( Corner( cell, k ) ), Flat( Corner( cell, (k + 1) % 3 ) ) );
				float d = Vec2.DistanceSquared( p, q );
				if ( d < best ) (best, near) = (d, q);
			}
			p = near;
		}
		var flat = new Vec3( p.X, 0, p.Y );
		return flat with { Y = HeightOn( cell, flat ) };
	}

	static Vec2 ClosestOnSegment( Vec2 p, Vec2 a, Vec2 b )
	{
		var ab = b - a;
		float length = ab.LengthSquared();
		if ( length < 1e-9f ) return a;
		return a + ab * Math.Clamp( Vec2.Dot( p - a, ab ) / length, 0, 1 );
	}

	static Vec3 ClosestOnSegment( Vec3 p, Vec3 a, Vec3 b )
	{
		var ab = b - a;
		float length = ab.LengthSquared();
		if ( length < 1e-9f ) return a;
		return a + ab * Math.Clamp( Vec3.Dot( p - a, ab ) / length, 0, 1 );
	}

	/// <summary>The middle of a cell's edge (nav_cell_get_edge_midpoint RM 0x5DCBE0).</summary>
	public Vec3 EdgeMiddle( int cell, int edge ) => (Corner( cell, edge ) + Corner( cell, (edge + 1) % 3 )) * 0.5f;

	/// <summary>
	/// The cell under a place (bb_pf_get_nav_cell RM 0xB0DFD0): of the cells in a box 3 m across each way (0.5 m with no ground there) and 5 m up and
	/// down about the ground's height, the one whose nearest point is nearest seen from above; none if that one isn't taken by the rule, or the place
	/// isn't over it and that isn't allowed. The people's mesh is on the ground: floors above are the navpoints'.
	/// </summary>
	public int CellAt( Vec3 at, Traversal rule, bool outsideColumn, out Vec3 forced )
	{
		forced = at;
		bool ground = TerrainHeight( at.X, at.Z, out float height );
		float half = ground ? 3 : 0.5f, middle = ground ? height : 0;
		int best = -1;
		float nearest = float.MaxValue;
		foreach ( int cell in CellsIn( new Vec3( at.X - half, middle - 5, at.Z - half ), new Vec3( at.X + half, middle + 5, at.Z + half ), 256 ) )
		{
			var point = Force( cell, at );
			float d = Vec2.DistanceSquared( Flat( point ), Flat( at ) );
			if ( d < nearest ) (nearest, best, forced) = (d, cell, point);
		}
		if ( best < 0 || !Takes( best, rule ) || !outsideColumn && !InColumn( best, at ) ) return -1;
		return best;
	}

	/// <summary>
	/// The cell under a place, from one it was near (bb_pf_get_nav_cell_from_hint RM 0xB0E260): the hint if it is over it, else a walk out from the
	/// hint within 10 m seen from above (search_for_nav_cell RM 0xB08AF0), else the lookup.
	/// </summary>
	public int CellFrom( int hint, Vec3 at, Traversal rule, bool outsideColumn, out Vec3 forced )
	{
		forced = at;
		if ( hint >= 0 && _slots[hint >> 16] is { } zone && Index( hint ) < zone.Cells.Length )
		{
			if ( InColumn( hint, at ) && Takes( hint, rule ) )
			{
				forced = Force( hint, at );
				return hint;
			}
			if ( Vec2.DistanceSquared( Flat( Centre( hint ) ), Flat( at ) ) <= 100 && Walk( hint, at, rule ) is >= 0 and var found )
			{
				forced = Force( found, at );
				return found;
			}
		}
		return CellAt( at, rule, outsideColumn, out forced );
	}

	/// <summary>From a cell across its neighbours to the one over a place, within 10 m.</summary>
	int Walk( int from, Vec3 at, Traversal rule )
	{
		var queue = new Queue<int>();
		var seen = new HashSet<int> { from };
		queue.Enqueue( from );
		while ( queue.Count > 0 && seen.Count < 512 )
		{
			int cell = queue.Dequeue();
			if ( InColumn( cell, at ) && MathF.Abs( HeightOn( cell, at ) - at.Y ) < 5 ) return Takes( cell, rule ) ? cell : -1;
			for ( int e = 0; e < 3; e++ )
				if ( Across( cell, e ) is >= 0 and var next && seen.Add( next ) && Vec2.DistanceSquared( Flat( Centre( next ) ), Flat( at ) ) <= 121 ) queue.Enqueue( next );
		}
		return -1;
	}

	public Vec3 Centre( int cell ) => (Corner( cell, 0 ) + Corner( cell, 1 ) + Corner( cell, 2 )) / 3;

	/// <summary>
	/// The nearest point on the border of the mesh people may walk (bb_pf_find_closest_point_on_nav_mesh RM 0xB0E680): of the cells within the
	/// reach (5 m; at most 128), the edges of switched-on cells with no cell across or a switched-off one, and the edges a switched-off cell over
	/// the place has to switched-on ones.
	/// </summary>
	public bool ClosestOnMesh( Vec3 at, out Vec3 point, out int cell, float reach = 5 )
	{
		point = at;
		cell = -1;
		float best = 1e6f;
		var r = new Vec3( reach );
		foreach ( int c in CellsIn( at - r, at + r, 128 ) )
		{
			bool off = Shut( c );
			if ( off && !InColumn( c, at ) ) continue;
			for ( int e = 0; e < 3; e++ )
			{
				int across = Across( c, e );
				int on;
				if ( !off && (across < 0 || Shut( across )) ) on = c;
				else if ( off && across >= 0 && !Shut( across ) ) on = across;
				else continue;
				var q = ClosestOnSegment( at, Corner( c, e ), Corner( c, (e + 1) % 3 ) );
				float d = Vec3.DistanceSquared( q, at );
				if ( d < best ) (best, point, cell) = (d, q, on);
			}
		}
		if ( cell < 0 ) return false;
		point = Force( cell, point );
		return true;
	}

	/// <summary>
	/// Whether a straight line seen from above goes from one cell to another over cells a person may walk (nav_cell_test_line_of_sight RM
	/// 0xB12680, walking from the start's cell edge by edge): it may cross an edge only to a cell there is and that isn't switched off
	/// (is_nav_cell_edge_passable RM 0xB01B20), and it must end in the other's cell. Detour hulls are checked too unless <paramref name="hulls"/> is
	/// false (flag 4, ignore_detour_hulls).
	/// </summary>
	public bool Sees( int fromCell, Vec3 from, int toCell, Vec3 to, bool hulls = true )
	{
		if ( fromCell < 0 || toCell < 0 ) return false;
		if ( hulls && HullAcross( from, to ) ) return false;
		Vec2 a = Flat( from ), b = Flat( to );
		int cell = fromCell, entered = -1;
		float along = 0;
		for ( int step = 0; step < 4096; step++ )
		{
			if ( cell == toCell ) return true;
			if ( InColumn( cell, to ) ) return false;
			int exit = -1;
			float farthest = along - 1e-5f;
			for ( int e = 0; e < 3; e++ )
			{
				if ( e == entered ) continue;
				if ( !Crosses( a, b, Flat( Corner( cell, e ) ), Flat( Corner( cell, (e + 1) % 3 ) ), out float t ) || t < farthest ) continue;
				(farthest, exit) = (t, e);
			}
			if ( exit < 0 ) return false;
			int next = Across( cell, exit );
			if ( next < 0 || Shut( next ) ) return false;
			entered = -1;
			for ( int e = 0; e < 3; e++ )
				if ( Across( next, e ) == cell ) entered = e;
			(cell, along) = (next, farthest);
		}
		return false;
	}

	/// <summary>Where along a→b (0 to 1) it crosses the edge u→v, if it does.</summary>
	static bool Crosses( Vec2 a, Vec2 b, Vec2 u, Vec2 v, out float t )
	{
		t = 0;
		Vec2 r = b - a, s = v - u;
		float cross = r.X * s.Y - r.Y * s.X;
		if ( MathF.Abs( cross ) < 1e-9f ) return false;
		Vec2 q = u - a;
		t = (q.X * s.Y - q.Y * s.X) / cross;
		float w = (q.X * r.Y - q.Y * r.X) / cross;
		return t >= -1e-4f && t <= 1 + 1e-4f && w >= -1e-3f && w <= 1 + 1e-3f;
	}
}
