using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;
using Vec4 = System.Numerics.Vector4;

namespace RfgMountTest;

/// <summary>
/// Ours, not Guerrilla's: a closed mesh cut into convex pieces round random points in it (Voronoi cells), as a building's pieces are cut
/// before the game ships. Each piece has the mesh's surface within its cell, faces where it was cut, its hull's corners and its volume; pieces
/// that were cut apart are linked by the area of their cut. Nothing of s&amp;box here, so it can be timed outside it. Lengths are the mesh's own.
/// </summary>
public static class RockFracture
{
	public struct Corner
	{
		public Vec3 Position, Normal;
		public Vec4 Tangent;
		public Vec2 Uv0, Uv1, Uv2;

		public static Corner Lerp( in Corner a, in Corner b, float t ) => new()
		{
			Position = Vec3.Lerp( a.Position, b.Position, t ),
			Normal = Vec3.Normalize( Vec3.Lerp( a.Normal, b.Normal, t ) ),
			Tangent = Vec4.Lerp( a.Tangent, b.Tangent, t ),
			Uv0 = Vec2.Lerp( a.Uv0, b.Uv0, t ),
			Uv1 = Vec2.Lerp( a.Uv1, b.Uv1, t ),
			Uv2 = Vec2.Lerp( a.Uv2, b.Uv2, t ),
		};
	}

	/// <summary>Triangles drawn with one material: three indices each.</summary>
	public sealed record Part( int Material, Corner[] Corners, int[] Indices );

	public sealed class Piece
	{
		public List<Part> Parts { get; } = new();
		/// <summary>Its corners, its cut faces' too: its convex hull is its shape.</summary>
		public List<Vec3> Hull { get; } = new();
		public Vec3 Min, Max;
		public float Volume;
		/// <summary>How many of its triangles are cut faces.</summary>
		public int CapTriangles;
	}

	/// <param name="Area">Where they were cut apart.</param>
	public readonly record struct Link( int A, int B, float Area );

	/// <summary>How many pieces a rock of so many cubic metres is cut into: 8 for one of 2 m, 30 for one of 8 m.</summary>
	public static int CountFor( float cubicMetres ) => Math.Clamp( (int)MathF.Round( 6 * MathF.Cbrt( cubicMetres ) ), 8, 30 );

	/// <summary>Whether every edge of a mesh has a triangle on each side: what is cut needs an inside.</summary>
	public static bool IsClosed( IReadOnlyList<Part> mesh )
	{
		var ids = new Dictionary<Vec3, int>();
		var edges = new Dictionary<(int, int), int>();
		foreach ( var part in mesh )
			for ( int i = 0; i + 2 < part.Indices.Length; i += 3 )
			{
				Span<int> c = stackalloc int[3];
				for ( int k = 0; k < 3; k++ )
				{
					var at = part.Corners[part.Indices[i + k]].Position;
					if ( !ids.TryGetValue( at, out c[k] ) ) ids[at] = c[k] = ids.Count;
				}
				for ( int k = 0; k < 3; k++ )
				{
					var (a, b) = (c[k], c[(k + 1) % 3]);
					var edge = a < b ? (a, b) : (b, a);
					edges[edge] = edges.GetValueOrDefault( edge ) + 1;
				}
			}
		return edges.Count > 0 && edges.Values.All( x => x >= 2 );
	}

	/// <summary>What a closed mesh holds.</summary>
	public static float VolumeOf( IReadOnlyList<Part> mesh )
	{
		double sum = 0;
		foreach ( var part in mesh )
			for ( int i = 0; i + 2 < part.Indices.Length; i += 3 )
				sum += Vec3.Dot( part.Corners[part.Indices[i]].Position, Vec3.Cross( part.Corners[part.Indices[i + 1]].Position, part.Corners[part.Indices[i + 2]].Position ) );
		return (float)Math.Abs( sum / 6 );
	}

	/// <summary>Cuts a closed mesh into about so many pieces. The same seed cuts it the same way.</summary>
	/// <param name="capMaterial">What the cut faces are drawn with; the most used material if it is below 0.</param>
	public static (List<Piece> Pieces, List<Link> Links) Cut( IReadOnlyList<Part> mesh, int count, int seed, int capMaterial = -1 )
	{
		var corners = new List<Corner>();
		foreach ( var part in mesh ) corners.AddRange( part.Corners );
		var all = new List<(int Material, Corner A, Corner B, Corner C)>();
		foreach ( var part in mesh )
			for ( int i = 0; i + 2 < part.Indices.Length; i += 3 )
				all.Add( (part.Material, part.Corners[part.Indices[i]], part.Corners[part.Indices[i + 1]], part.Corners[part.Indices[i + 2]]) );
		if ( capMaterial < 0 ) capMaterial = all.GroupBy( x => x.Material ).OrderByDescending( x => x.Count() ).First().Key;

		// Which way the mesh's triangles turn to face out, how its texture is stretched, and which side its tangents' V is
		double facing = 0, uvLength = 0, length = 0;
		foreach ( var (_, a, b, c) in all )
		{
			facing += Vec3.Dot( Vec3.Cross( b.Position - a.Position, c.Position - a.Position ), a.Normal + b.Normal + c.Normal );
			uvLength += (b.Uv0 - a.Uv0).Length() + (c.Uv0 - b.Uv0).Length();
			length += (b.Position - a.Position).Length() + (c.Position - b.Position).Length();
		}
		bool outward = facing >= 0;
		float uvPerLength = length > 0 ? (float)(uvLength / length) : 0.01f;
		float tangentSide = corners.Count( x => x.Tangent.W >= 0 ) >= corners.Count / 2 ? 1 : -1;

		var min = corners.Aggregate( new Vec3( float.MaxValue ), ( m, x ) => Vec3.Min( m, x.Position ) );
		var max = corners.Aggregate( new Vec3( float.MinValue ), ( m, x ) => Vec3.Max( m, x.Position ) );
		float size = (max - min).Length(), near = size * 1e-4f;
		var seeds = Seeds( corners, count, seed, size );

		var pieces = new List<Piece>();
		var numberOf = new int[seeds.Count];
		// Each cell's cut faces' areas, by the cell on their other side
		var caps = new Dictionary<int, float>[seeds.Count];
		for ( int i = 0; i < seeds.Count; i++ )
		{
			numberOf[i] = -1;
			var polygons = all.Select( x => (x.Material, new List<Corner> { x.A, x.B, x.C }) ).ToList();
			var cutBy = new List<(Vec3 Normal, float Offset, int Other)>();
			for ( int j = 0; j < seeds.Count && polygons.Count > 0; j++ )
			{
				if ( j == i ) continue;
				var normal = Vec3.Normalize( seeds[j] - seeds[i] );
				float offset = Vec3.Dot( normal, (seeds[i] + seeds[j]) / 2 );
				if ( Clip( polygons, normal, offset ) ) cutBy.Add( (normal, offset, j) );
			}
			if ( polygons.Count == 0 ) continue;

			var piece = new Piece();
			var byMaterial = new Dictionary<int, (List<Corner> Corners, List<int> Indices)>();
			(List<Corner> Corners, List<int> Indices) PartOf( int material ) => byMaterial.TryGetValue( material, out var it ) ? it : byMaterial[material] = (new(), new());
			foreach ( var (material, polygon) in polygons )
			{
				var (list, indices) = PartOf( material );
				int first = list.Count;
				list.AddRange( polygon );
				for ( int k = 1; k + 1 < polygon.Count; k++ ) indices.AddRange( new[] { first, first + k, first + k + 1 } );
			}

			caps[i] = new();
			foreach ( var (normal, offset, other) in cutBy )
			{
				var on = new List<Corner>();
				foreach ( var (_, polygon) in polygons )
					foreach ( var corner in polygon )
						if ( MathF.Abs( Vec3.Dot( normal, corner.Position ) - offset ) < near ) on.Add( corner );
				if ( Cap( on, normal, uvPerLength, tangentSide, near ) is not { } cap ) continue;
				caps[i][other] = cap.Area;
				var (list, indices) = PartOf( capMaterial );
				int first = list.Count;
				list.AddRange( cap.Corners );
				for ( int k = 1; k + 1 < cap.Corners.Count; k++ ) indices.AddRange( outward ? new[] { first, first + k, first + k + 1 } : new[] { first, first + k + 1, first + k } );
				piece.CapTriangles += cap.Corners.Count - 2;
			}

			foreach ( var (material, (list, indices)) in byMaterial.OrderBy( x => x.Key ) ) piece.Parts.Add( new Part( material, list.ToArray(), indices.ToArray() ) );
			var points = new List<Vec3>();
			foreach ( var part in piece.Parts ) points.AddRange( part.Corners.Select( x => x.Position ) );
			piece.Min = points.Aggregate( new Vec3( float.MaxValue ), Vec3.Min );
			piece.Max = points.Aggregate( new Vec3( float.MinValue ), Vec3.Max );
			var seen = new HashSet<(int, int, int)>();
			foreach ( var p in points )
				if ( seen.Add( ((int)MathF.Round( p.X / near ), (int)MathF.Round( p.Y / near ), (int)MathF.Round( p.Z / near )) ) ) piece.Hull.Add( p );
			piece.Volume = VolumeOf( piece.Parts );
			// Too thin to be a hull
			if ( piece.Hull.Count < 4 || piece.Volume < size * size * size * 1e-7f ) continue;
			numberOf[i] = pieces.Count;
			pieces.Add( piece );
		}

		var links = new List<Link>();
		for ( int i = 0; i < seeds.Count; i++ )
		{
			if ( numberOf[i] < 0 ) continue;
			foreach ( var (j, area) in caps[i] )
				if ( j > i && numberOf[j] >= 0 && caps[j].TryGetValue( i, out float back ) && MathF.Min( area, back ) > 0 )
					links.Add( new Link( numberOf[i], numberOf[j], MathF.Min( area, back ) ) );
		}
		Join( pieces, links );
		return (pieces, links);
	}

	/// <summary>
	/// A cell across a hollow can hold bits of the rock that touch nothing of it but by a sliver: what isn't linked to the rest is linked
	/// to the piece whose box is nearest, as strongly as a link is on average.
	/// </summary>
	static void Join( List<Piece> pieces, List<Link> links )
	{
		float typical = links.Count > 0 ? links.Average( x => x.Area ) : 1;
		while ( true )
		{
			var group = new int[pieces.Count];
			Array.Fill( group, -1 );
			int groups = 0;
			for ( int n = 0; n < pieces.Count; n++ )
			{
				if ( group[n] >= 0 ) continue;
				var stack = new Stack<int>();
				stack.Push( n );
				group[n] = groups;
				while ( stack.TryPop( out int at ) )
					foreach ( var link in links )
					{
						int other = link.A == at ? link.B : link.B == at ? link.A : -1;
						if ( other < 0 || group[other] >= 0 ) continue;
						group[other] = groups;
						stack.Push( other );
					}
				groups++;
			}
			if ( groups <= 1 ) return;
			float best = float.MaxValue;
			var (a, b) = (0, 0);
			for ( int n = 0; n < pieces.Count; n++ )
				for ( int k = 0; k < pieces.Count; k++ )
				{
					if ( group[n] != 0 || group[k] == 0 ) continue;
					var gap = Vec3.Max( Vec3.Zero, Vec3.Max( pieces[n].Min - pieces[k].Max, pieces[k].Min - pieces[n].Max ) ).Length();
					if ( gap < best ) (best, a, b) = (gap, n, k);
				}
			links.Add( new Link( a, b, typical ) );
		}
	}

	/// <summary>Points inside: between the middle and the mesh's corners, not too near each other.</summary>
	static List<Vec3> Seeds( List<Corner> corners, int count, int seed, float size )
	{
		var random = new Random( seed );
		var middle = corners.Aggregate( Vec3.Zero, ( m, x ) => m + x.Position ) / corners.Count;
		var seeds = new List<Vec3>();
		float apart = size / (2.5f * MathF.Cbrt( count ));
		for ( int tries = 0; seeds.Count < count && tries < count * 50; tries++ )
		{
			var corner = corners[random.Next( corners.Count )].Position;
			var at = middle + (corner - middle) * (0.15f + 0.75f * (float)random.NextDouble());
			if ( seeds.All( x => (x - at).Length() >= apart ) || tries > count * 40 ) seeds.Add( at );
		}
		return seeds;
	}

	/// <summary>Keeps what is behind a plane. Returns whether it took something away.</summary>
	static bool Clip( List<(int Material, List<Corner> Polygon)> polygons, Vec3 normal, float offset )
	{
		bool cut = false;
		for ( int n = polygons.Count - 1; n >= 0; n-- )
		{
			var polygon = polygons[n].Polygon;
			bool inside = true, outside = true;
			foreach ( var corner in polygon )
			{
				float away = Vec3.Dot( normal, corner.Position ) - offset;
				inside &= away <= 0;
				outside &= away >= 0;
			}
			if ( inside ) continue;
			cut = true;
			if ( outside )
			{
				polygons.RemoveAt( n );
				continue;
			}
			var kept = new List<Corner>( polygon.Count + 1 );
			for ( int k = 0; k < polygon.Count; k++ )
			{
				var (a, b) = (polygon[k], polygon[(k + 1) % polygon.Count]);
				float da = Vec3.Dot( normal, a.Position ) - offset, db = Vec3.Dot( normal, b.Position ) - offset;
				if ( da <= 0 ) kept.Add( a );
				if ( da <= 0 != db <= 0 )
				{
					var between = Corner.Lerp( a, b, da / (da - db) );
					between.Position -= normal * (Vec3.Dot( normal, between.Position ) - offset);
					kept.Add( between );
				}
			}
			if ( kept.Count >= 3 ) polygons[n] = (polygons[n].Material, kept);
			else polygons.RemoveAt( n );
		}
		return cut;
	}

	/// <summary>
	/// A cut face: the convex outline of where the surface meets the plane, facing out of the piece, its texture laid flat on it at the mesh's
	/// stretch. Where the rock is hollowed in, it is a little bigger than the rock is there.
	/// </summary>
	static (List<Corner> Corners, float Area)? Cap( List<Corner> on, Vec3 normal, float uvPerLength, float tangentSide, float near )
	{
		if ( on.Count < 3 ) return null;
		var u = Vec3.Normalize( Vec3.Cross( normal, MathF.Abs( normal.Z ) < 0.9f ? Vec3.UnitZ : Vec3.UnitX ) );
		var v = Vec3.Cross( normal, u );
		var flat = on.Select( x => (P: new Vec2( Vec3.Dot( x.Position, u ), Vec3.Dot( x.Position, v ) ), C: x) ).OrderBy( x => x.P.X ).ThenBy( x => x.P.Y ).ToList();
		// Andrew's monotone chain: anticlockwise round u, v, which turns to face +normal
		static float Turn( Vec2 o, Vec2 a, Vec2 b ) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
		var hull = new List<(Vec2 P, Corner C)>();
		for ( int pass = 0; pass < 2; pass++ )
		{
			int start = hull.Count;
			foreach ( var point in pass == 0 ? flat : Enumerable.Reverse( flat ) )
			{
				while ( hull.Count >= start + 2 && Turn( hull[^2].P, hull[^1].P, point.P ) <= near * near ) hull.RemoveAt( hull.Count - 1 );
				hull.Add( point );
			}
			hull.RemoveAt( hull.Count - 1 );
		}
		if ( hull.Count < 3 ) return null;
		float area = 0;
		for ( int k = 0; k < hull.Count; k++ ) area += Turn( Vec2.Zero, hull[k].P, hull[(k + 1) % hull.Count].P ) / 2;
		if ( area <= near * near ) return null;
		Vec2 uv1 = Vec2.Zero, uv2 = Vec2.Zero;
		foreach ( var (_, c) in hull ) (uv1, uv2) = (uv1 + c.Uv1, uv2 + c.Uv2);
		(uv1, uv2) = (uv1 / hull.Count, uv2 / hull.Count);
		var corners = hull.Select( x => new Corner
		{
			Position = x.C.Position,
			Normal = normal,
			Tangent = new Vec4( u, tangentSide ),
			Uv0 = x.P * uvPerLength,
			Uv1 = uv1,
			Uv2 = uv2,
		} ).ToList();
		return (corners, area);
	}
}
