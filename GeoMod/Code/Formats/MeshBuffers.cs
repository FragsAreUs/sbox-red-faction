namespace GeoMod.Formats;

/// <summary>Where a mesh block's indices and vertices are in its buffers: after its checksum, each on 16 bytes. The block has it too, but not in Re-Mars-tered.</summary>
public static class MeshBuffers
{
	/// <param name="start">Where its buffers start.</param>
	public static int IndexAt( int start ) => Bytes.Align( start + 4, 16 );

	public static int VertexAt( int start, int indexSize, int indices ) => Bytes.Align( IndexAt( start ) + indexSize * indices, 16 );

	/// <summary>
	/// Where a mesh file's header has its materials (0), how many there are (1), the texture names (2), its detail levels (3 how many, 4 which)
	/// and what else it has: Re-Mars-tered has room for pointers of 8 bytes.
	/// </summary>
	public static int HeaderAt( int field, bool remastered ) => remastered ? 0x18 + field * 8 : 0x10 + field * 4;

	/// <summary>Where a mesh block's table of submeshes is.</summary>
	public static int TableAt( int block ) => Bytes.Align( block + 0x30, 16 );
}
