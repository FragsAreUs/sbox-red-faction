using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Formats;

/// <summary>
/// One triangle of a navigation mesh (nav_cell): the cells across its three edges (-1 where none is; edge k runs from corner k to corner k + 1),
/// its three corners, its zone and its flags.
/// </summary>
/// <param name="Flags">
/// 0x08 off until a mission switches it on (Guerrilla's ground under buildings and walls; bb_pf_enable_nav_cells, RM 0xAEB810), 0x10 with it on
/// cells a person can't stand in either, 0x20 the vehicles' layer. The game sets 0x04 on cells it finds blocked while it runs.
/// </param>
public readonly record struct NavigationCell( int Across0, int Across1, int Across2, int Corner0, int Corner1, int Corner2, byte Zone, byte Flags )
{
	public int Across( int edge ) => edge switch { 0 => Across0, 1 => Across1, _ => Across2 };
	public int Corner( int k ) => k switch { 0 => Corner0, 1 => Corner1, _ => Corner2 };
	/// <summary>Whether a mission has to switch it on first.</summary>
	public bool Off => (Flags & 0x18) != 0;
}

/// <summary>One of a zone's navigation meshes (bb_pfg_layer, "FRPF"): its corners in the game's metres and axes, its cells, and its outer edges.</summary>
/// <param name="Edges">The edges on the zone's border, each a cell and which of its edges, where the next zone's mesh joins it as the game loads it.</param>
public sealed record NavigationLayer( Vec3[] Vertices, NavigationCell[] Cells, (int Cell, int Edge)[] Edges, Vec3 Low, Vec3 High );

/// <summary>
/// A zone's navigation: the mesh its people walk on and the one its vehicles drive on. Guerrilla keeps them in its terrain files after the cliffs'
/// materials (terrain_pf_data, see <see cref="GeoMod.Guerrilla.TerrainFile.Navigation"/>), Armageddon in a file of its own (.navdata_pc).
/// </summary>
/// <remarks>
/// The block: 1, its size, then for people and for vehicles where its layer is, its size (0: none), where its tree is, its size; from the file's
/// start. A layer: "FRPF", its version (Guerrilla's 0x00020000, Armageddon's 0x00040001), +0x08 how many vertices (16 bits), where they are,
/// +0x10 how many cells (16 bits), where they are, +0x18 where their heap is (a word a cell slot, after spare cells), +0x1C how many outer edges
/// (16 bits), where they are (8 bytes each: the cell's number in 16 bits, the edge, a byte, the next zone's, which the game fills), +0x24 its box;
/// offsets from the layer's start. A cell (Guerrilla's 32 bytes, Armageddon's 36, with its island and zone after): the layer offsets of the cells
/// across its edges (-1 none), two words the game fills (+0x0C the navpoint on it, +0x10 a search's number), +0x14 its corners (16 bits each),
/// +0x1A a hull (0xFFFF), +0x1C its heap slot, +0x1E its zone, +0x1F its flags. Read the same over all of Re-Mars-tered's terrain files (Check).
/// </remarks>
public sealed class NavigationFile
{
	const int Block = 0x34;
	public const uint Layer = 0x46505246;
	const uint Tree = 0x50504F4D;
	public const int GuerrillaCell = 32, ArmageddonCell = 36;

	public NavigationLayer People { get; }
	public NavigationLayer Vehicles { get; }

	/// <summary>Armageddon's .navdata_pc: a header of 0x34 bytes (its size, 2, a time stamp, 0, 0, where the block is), then the block.</summary>
	public NavigationFile( byte[] b )
	{
		if ( Bytes.I32( b, 0 ) != b.Length || Bytes.I32( b, 4 ) != 2 || Bytes.I32( b, 0x14 ) != Block )
			throw new InvalidDataException( "not a navigation file (version 2)" );
		(People, Vehicles) = (ReadBlock( b, Block, ArmageddonCell, out var vehicles ), vehicles);
	}

	NavigationFile( NavigationLayer people, NavigationLayer vehicles ) => (People, Vehicles) = (people, vehicles);

	/// <summary>The block at <paramref name="at"/> of a file whose cells are <paramref name="cellSize"/> bytes (Guerrilla's terrain file: 32).</summary>
	public static NavigationFile FromBlock( byte[] b, int at, int cellSize ) => new( ReadBlock( b, at, cellSize, out var vehicles ), vehicles );

	static NavigationLayer ReadBlock( byte[] b, int block, int cellSize, out NavigationLayer vehicles )
	{
		if ( Bytes.I32( b, block ) != 1 ) throw new InvalidDataException( "the navigation block isn't version 1" );
		vehicles = Read( b, block + 24, cellSize );
		return Read( b, block + 8, cellSize );
	}

	static NavigationLayer Read( byte[] b, int record, int cellSize )
	{
		int at = Bytes.I32( b, record ), size = Bytes.I32( b, record + 4 ), tree = Bytes.I32( b, record + 8 ), treeSize = Bytes.I32( b, record + 12 );
		if ( size == 0 ) return null;
		if ( at < 0 || at > b.Length - size || Bytes.U32( b, at ) != Layer ) throw new InvalidDataException( "a navigation layer isn't where its record says" );
		if ( treeSize > 0 && (tree < 0 || tree > b.Length - treeSize || Bytes.U32( b, tree ) != Tree) ) throw new InvalidDataException( "a navigation tree isn't where its record says" );
		int I( int from ) => Bytes.I32( b, at + from );
		int vertices = Bytes.U16( b, at + 8 ), cells = Bytes.U16( b, at + 0x10 ), edges = Bytes.U16( b, at + 0x1C );
		int vertexAt = I( 0x0C ), cellAt = I( 0x14 ), heapAt = I( 0x18 ), edgeAt = I( 0x20 );
		if ( vertexAt + vertices * 12 > size || (heapAt - cellAt) % cellSize != 0 || cells * cellSize > heapAt - cellAt || edgeAt + edges * 8 > size )
			throw new InvalidDataException( "a navigation layer's parts aren't where its header says" );
		var points = new Vec3[vertices];
		for ( int k = 0; k < vertices; k++ ) points[k] = V( b, at + vertexAt + k * 12 );
		int Across( int c, int k )
		{
			int offset = I( c + k * 4 );
			if ( offset == -1 ) return -1;
			int n = (offset - cellAt) / cellSize;
			if ( (offset - cellAt) % cellSize != 0 || n < 0 || n >= cells ) throw new InvalidDataException( "a navigation cell's neighbour isn't a cell" );
			return n;
		}
		var list = new NavigationCell[cells];
		for ( int k = 0; k < cells; k++ )
		{
			int c = cellAt + k * cellSize;
			int a = Bytes.U16( b, at + c + 0x14 ), m = Bytes.U16( b, at + c + 0x16 ), z = Bytes.U16( b, at + c + 0x18 );
			if ( a >= vertices || m >= vertices || z >= vertices ) throw new InvalidDataException( "a navigation cell's corner isn't a vertex" );
			list[k] = new NavigationCell( Across( c, 0 ), Across( c, 1 ), Across( c, 2 ), a, m, z, Bytes.U8( b, at + c + 0x1E ), Bytes.U8( b, at + c + 0x1F ) );
		}
		var outer = new (int, int)[edges];
		for ( int k = 0; k < edges; k++ ) outer[k] = (Bytes.U16( b, at + edgeAt + k * 8 ), Bytes.U8( b, at + edgeAt + k * 8 + 2 ));
		return new NavigationLayer( points, list, outer, V( b, at + 0x24 ), V( b, at + 0x30 ) );
	}

	static Vec3 V( byte[] b, int at ) => new( Bytes.F32( b, at ), Bytes.F32( b, at + 4 ), Bytes.F32( b, at + 8 ) );
}
