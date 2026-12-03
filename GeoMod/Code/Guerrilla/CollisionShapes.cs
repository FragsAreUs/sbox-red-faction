using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// A destructible object's collision: for each shape number, its convex hulls' corners. It is a Havok 5.5 packfile
/// holding a list of shapes; convex ones, boxes, and lists of those are read.
/// </summary>
/// <remarks>
/// The section (header 0x1C) starts "MCKH" and 12 bytes; the packfile's three section headers (names, types, data) are at 0x40, 48 bytes
/// each: +20 where, +24 local pointers, +28 pointers between objects, +32 the objects' classes, +36 where those end.
/// </remarks>
public static class CollisionShapes
{
	public static List<List<Vec3[]>> Read( byte[] c )
	{
		int section = Bytes.I32( c, 0x1C ), at = section + 16;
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
						hulls.Add( hull );
						break;
					}
				case "hkpBoxShape":
					{
						var h = V( data + shape + 0x20 );
						var hull = new Vec3[8];
						for ( int k = 0; k < 8; k++ ) hull[k] = new Vec3( (k & 1) == 0 ? -h.X : h.X, (k & 2) == 0 ? -h.Y : h.Y, (k & 4) == 0 ? -h.Z : h.Z );
						hulls.Add( hull );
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

	static T Required<T>( Dictionary<int, T> from, int key ) =>
		from.TryGetValue( key, out var value ) ? value : throw new InvalidDataException( $"nothing at 0x{key:X}" );
}
