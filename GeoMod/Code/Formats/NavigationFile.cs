using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Formats;

/// <summary>One of a zone's navigation meshes: its corners, and its cells, triangles each joined to those across its edges.</summary>
/// <param name="Edges">Where it meets the next zone's.</param>
public sealed record NavigationLayer( Vec3[] Vertices, int Cells, int Edges, Vec3 Low, Vec3 High );

/// <summary>
/// A zone's navigation (Armageddon's .navdata_pc; Guerrilla kept it in its terrain files): the mesh its people walk on and the one its vehicles
/// drive on, each with a collision tree to find a cell by a place. The mount doesn't use them yet.
/// </summary>
/// <remarks>
/// 0x00 the file's size, 2, a time stamp, 0, 0, where the block is (0x34). The block: 1, its size, then for people and for vehicles where its layer
/// is, its size (0: none), where its tree is, its size. A layer ("FRPF"): +0x08 vertices, where they are (0x6C), cells, where they are (36 bytes each),
/// where their heap is (a word a cell's room), outer edges, where they are (8 bytes each), +0x24 its box; then twelve words about what follows.
/// </remarks>
public sealed class NavigationFile
{
	const int Block = 0x34, LayerHeader = 0x6C, CellSize = 36;
	const uint Layer = 0x46505246, Tree = 0x50504F4D;

	public NavigationLayer People { get; }
	public NavigationLayer Vehicles { get; }

	public NavigationFile( byte[] b )
	{
		if ( Bytes.I32( b, 0 ) != b.Length || Bytes.I32( b, 4 ) != 2 || Bytes.I32( b, 0x14 ) != Block || Bytes.I32( b, Block ) != 1 )
			throw new InvalidDataException( "not a navigation file (version 2)" );
		People = Read( b, Block + 8 );
		Vehicles = Read( b, Block + 24 );
	}

	static NavigationLayer Read( byte[] b, int record )
	{
		int at = Bytes.I32( b, record ), size = Bytes.I32( b, record + 4 ), tree = Bytes.I32( b, record + 8 ), treeSize = Bytes.I32( b, record + 12 );
		if ( size == 0 ) return null;
		if ( at < 0 || size < LayerHeader || at > b.Length - size || Bytes.U32( b, at ) != Layer ) throw new InvalidDataException( "a navigation layer isn't where its record says" );
		if ( treeSize > 0 && (tree < 0 || tree > b.Length - treeSize || Bytes.U32( b, tree ) != Tree) ) throw new InvalidDataException( "a navigation tree isn't where its record says" );
		int I( int from ) => Bytes.I32( b, at + from );
		int vertices = I( 8 ), cells = I( 0x10 ), edges = I( 0x1C );
		if ( I( 0x0C ) != LayerHeader || I( 0x14 ) != LayerHeader + vertices * 12 || (I( 0x18 ) - I( 0x14 )) % CellSize != 0 || cells * CellSize > I( 0x18 ) - I( 0x14 ) || I( 0x20 ) + edges * 8 > size )
			throw new InvalidDataException( "a navigation layer's parts aren't where its header says" );
		var points = new Vec3[vertices];
		for ( int k = 0; k < vertices; k++ ) points[k] = V( b, at + LayerHeader + k * 12 );
		return new NavigationLayer( points, cells, edges, V( b, at + 0x24 ), V( b, at + 0x30 ) );
	}

	static Vec3 V( byte[] b, int at ) => new( Bytes.F32( b, at ), Bytes.F32( b, at + 4 ), Bytes.F32( b, at + 8 ) );
}
