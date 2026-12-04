using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// A destructible object's collision: for each shape number, its convex hulls' corners. It is a Havok 5.5 packfile (Re-Mars-tered's: a Havok 2014
/// tagfile) holding a list of shapes; convex ones, boxes, and lists of those are read.
/// </summary>
/// <remarks>
/// The section (header 0x1C) starts "MCKH" and 12 bytes; the packfile's three section headers (names, types, data) are at 0x40, 48 bytes
/// each: +20 where, +24 local pointers, +28 pointers between objects, +32 the objects' classes, +36 where those end.
/// </remarks>
public static class CollisionShapes
{
	public static List<List<Vec3[]>> Read( byte[] c ) => Read( c, Bytes.I32( c, 0x1C ) );

	/// <param name="section">Where it is in the file.</param>
	public static List<List<Vec3[]>> Read( byte[] c, int section )
	{
		int at = section + 16;
		if ( Bytes.Name( c, section, 4 ) == "MCKH" && HavokFile.Is( c, at ) ) return Read( new HavokFile( c, at ) );
		if ( Bytes.Name( c, section, 4 ) != "MCKH" || Bytes.U32( c, at ) != 0x57E0E057 || Bytes.U32( c, at + 4 ) != 0x10C0C010 )
			throw new InvalidDataException( "no Havok collision where the header says" );

		int Header( int s, int field ) => Bytes.I32( c, at + 0x40 + s * 0x30 + field );
		int names = at + Header( 0, 20 ), data = at + Header( 2, 20 );
		int local = Header( 2, 24 ), global = Header( 2, 28 ), classes = Header( 2, 32 ), end = Header( 2, 36 );
		if ( local < 0 || global < local || classes < global || end < classes ) throw new InvalidDataException( "the packfile's sections are out of order" );

		var classOf = new Dictionary<int, string>();
		for ( int q = classes; q + 12 <= end; q += 12 )
			if ( Bytes.I32( c, data + q ) is var from and not -1 ) classOf[from] = Bytes.Name( c, names + Bytes.I32( c, data + q + 8 ) );
		var locals = new Dictionary<int, int>();
		for ( int q = local; q + 8 <= global; q += 8 )
			if ( Bytes.I32( c, data + q ) is var from and not -1 ) locals[from] = Bytes.I32( c, data + q + 4 );
		var globals = new Dictionary<int, int>();
		for ( int q = global; q + 12 <= classes; q += 12 )
			if ( Bytes.I32( c, data + q ) is var from and not -1 ) globals[from] = Bytes.I32( c, data + q + 8 );

		// The top list is the one that is no list's child
		var childrenOf = new Dictionary<int, List<int>>();
		foreach ( var (list, name) in classOf )
		{
			if ( name != "hkpListShape" ) continue;
			var children = new List<int>();
			int count = Bytes.I32( c, data + list + 0x1C );
			for ( int k = 0; k < count; k++ ) children.Add( Required( globals, Required( locals, list + 0x18 ) + 16 * k ) );
			childrenOf[list] = children;
		}
		var below = new HashSet<int>();
		foreach ( var children in childrenOf.Values ) below.UnionWith( children );
		var tops = childrenOf.Keys.Where( x => !below.Contains( x ) ).ToList();
		if ( tops.Count != 1 ) throw new InvalidDataException( $"{tops.Count} top lists of shapes" );

		Vec3 V( int a ) => new( Bytes.F32( c, a ), Bytes.F32( c, a + 4 ), Bytes.F32( c, a + 8 ) );

		void Add( int shape, List<Vec3[]> hulls, int depth )
		{
			if ( depth > 8 ) throw new InvalidDataException( "lists of shapes within lists" );
			switch ( Required( classOf, shape ) )
			{
				case "hkpListShape":
					foreach ( int child in childrenOf[shape] ) Add( child, hulls, depth + 1 );
					break;
				case "hkpConvexVerticesShape":
					{
						int corners = data + Required( locals, shape + 0x40 ), count = Bytes.I32( c, data + shape + 0x4C );
						if ( count < 0 || count > 4096 ) throw new InvalidDataException( $"a hull of {count} corners" );
						var hull = new Vec3[count];
						for ( int k = 0; k < count; k++ )
						{
							// Four corners to a block: four x, four y, four z
							int b = corners + k / 4 * 48 + k % 4 * 4;
							hull[k] = new Vec3( Bytes.F32( c, b ), Bytes.F32( c, b + 16 ), Bytes.F32( c, b + 32 ) );
						}
						Keep( hulls, hull, Bytes.F32( c, data + shape + 0x10 ) );
						break;
					}
				case "hkpBoxShape":
					{
						Keep( hulls, Box( V( data + shape + 0x20 ) ), Bytes.F32( c, data + shape + 0x10 ) );
						break;
					}
				default:
					throw new InvalidDataException( $"a collision shape is a {classOf[shape]}" );
			}
		}

		var shapes = new List<List<Vec3[]>>();
		foreach ( int child in childrenOf[tops[0]] )
		{
			var hulls = new List<Vec3[]>();
			Add( child, hulls, 0 );
			shapes.Add( hulls );
		}
		return shapes;
	}

	static List<List<Vec3[]>> Read( HavokFile file )
	{
		void Add( HavokObject shape, List<Vec3[]> hulls, int depth )
		{
			if ( shape is null || depth > 8 ) throw new InvalidDataException( "lists of shapes within lists" );
			float radius = shape.Get<float>( "radius" );
			switch ( shape.Class )
			{
				case "hkpListShape":
					foreach ( var child in Children( shape ) ) Add( file.At( child ), hulls, depth + 1 );
					break;
				case "hkpConvexVerticesShape":
					{
						// Four corners to a block: four x, four y, four z
						var corners = shape.Get<float[]>( "rotatedVertices" );
						var hull = new Vec3[shape.Get<long>( "numVertices" )];
						if ( corners is null || hull.Length > corners.Length / 3 ) throw new InvalidDataException( $"a hull of {hull.Length} corners" );
						for ( int k = 0; k < hull.Length; k++ )
						{
							int b = k / 4 * 12 + k % 4;
							hull[k] = new Vec3( corners[b], corners[b + 4], corners[b + 8] );
						}
						Keep( hulls, hull, radius );
						break;
					}
				case "hkpBoxShape":
					{
						var half = shape.Get<float[]>( "halfExtents" );
						Keep( hulls, Box( new Vec3( half[0], half[1], half[2] ) ), radius );
						break;
					}
				default:
					throw new InvalidDataException( $"a collision shape is a {shape.Class}" );
			}
		}

		var shapes = new List<List<Vec3[]>>();
		foreach ( var child in Children( file.Top ) )
		{
			var hulls = new List<Vec3[]>();
			Add( file.At( child ), hulls, 0 );
			shapes.Add( hulls );
		}
		return shapes;
	}

	static HavokLink[] Children( HavokObject list ) =>
		list.Get<HavokObject>( "childInfo" )?.Get<HavokLink[]>( "shape" ) ?? throw new InvalidDataException( $"a {list.Class} isn't a list of shapes" );

	static Vec3[] Box( Vec3 h )
	{
		var hull = new Vec3[8];
		for ( int k = 0; k < 8; k++ ) hull[k] = new Vec3( (k & 1) == 0 ? -h.X : h.X, (k & 2) == 0 ? -h.Y : h.Y, (k & 4) == 0 ? -h.Z : h.Z );
		return hull;
	}

	static void Keep( List<Vec3[]> hulls, Vec3[] hull, float radius )
	{
		hull = Fewer( hull );
		Grow( hull, radius );
		hulls.Add( Thick( hull, radius ) );
	}

	/// <summary>Makes a hull's box bigger by a radius on every side, and its corners with it: as Havok's are, but with sharp edges.</summary>
	static void Grow( Vec3[] hull, float radius )
	{
		if ( hull.Length == 0 ) return;
		Vec3 low = hull.Aggregate( Vec3.Min ), high = hull.Aggregate( Vec3.Max );
		Vec3 middle = (low + high) / 2, half = (high - low) / 2;
		float Times( float x ) => x > 1e-4f ? (x + radius) / x : 1;
		var times = new Vec3( Times( half.X ), Times( half.Y ), Times( half.Z ) );
		for ( int k = 0; k < hull.Length; k++ ) hull[k] = middle + (hull[k] - middle) * times;
	}

	/// <summary>
	/// A hull's corners, with a flat sheet made into a plate. Havok's shapes are all thicker by their radius,
	/// which is all the thickness a sheet has; s&amp;box makes no hull of one without.
	/// </summary>
	public static Vec3[] Thick( Vec3[] hull, float radius )
	{
		const float Flat = 0.003f, Least = 0.0025f;  // metres
		if ( hull.Length < 4 ) return hull;
		var a = hull[0];
		var b = hull.MaxBy( x => Vec3.DistanceSquared( x, a ) );
		var across = Vec3.Cross( hull.MaxBy( x => Vec3.Cross( x - a, b - a ).LengthSquared() ) - a, b - a );
		float thickness = MathF.Max( radius, Least );
		// All in one line: a sheet first, then a rod
		if ( across.Length() < 1e-6f ) return Vec3.DistanceSquared( a, b ) < Flat * Flat ? hull : Thick( Plate( hull, Across( b - a ) * thickness ), radius );

		var normal = Vec3.Normalize( across );
		float from = hull.Min( x => Vec3.Dot( x - a, normal ) ), to = hull.Max( x => Vec3.Dot( x - a, normal ) );
		return to - from > Flat ? hull : Plate( hull, normal * thickness );
	}

	/// <summary>Some direction at right angles to another.</summary>
	static Vec3 Across( Vec3 v ) => Vec3.Normalize( Vec3.Cross( v, MathF.Abs( v.Y ) < 0.9f * v.Length() ? Vec3.UnitY : Vec3.UnitX ) );

	static Vec3[] Plate( Vec3[] hull, Vec3 side )
	{
		var plate = new Vec3[hull.Length * 2];
		for ( int k = 0; k < hull.Length; k++ )
		{
			plate[k] = hull[k] - side;
			plate[k + hull.Length] = hull[k] + side;
		}
		return plate;
	}

	/// <summary>A hull's corners, the most spread out of them if there are more than s&amp;box is sure to take (its hulls have few edges; n corners make up to 3n - 6).</summary>
	public static Vec3[] Fewer( Vec3[] hull )
	{
		const int Most = 42;
		if ( hull.Length <= Most ) return hull;
		var kept = new Vec3[Most];
		var middle = hull.Aggregate( Vec3.Zero, ( sum, x ) => sum + x ) / hull.Length;
		kept[0] = hull.MaxBy( x => Vec3.DistanceSquared( x, middle ) );
		var away = hull.Select( x => Vec3.DistanceSquared( x, kept[0] ) ).ToArray();
		for ( int k = 1; k < Most; k++ )
		{
			int farthest = Array.IndexOf( away, away.Max() );
			kept[k] = hull[farthest];
			for ( int n = 0; n < hull.Length; n++ ) away[n] = MathF.Min( away[n], Vec3.DistanceSquared( hull[n], kept[k] ) );
		}
		return kept;
	}

	static T Required<T>( Dictionary<int, T> from, int key ) =>
		from.TryGetValue( key, out var value ) ? value : throw new InvalidDataException( $"nothing at 0x{key:X}" );
}
