using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// A landmark (.clandmark_pc with its .glandmark_pc): the mountains of a zone outside the map, as Guerrilla draws them from afar. Its colours are the
/// zone's &lt;zone&gt;_lm_d texture laid over it from above, its light the world-space normals of &lt;zone&gt;_lm_nws.
/// </summary>
/// <remarks>
/// "0BB116AB" version 1; 0x08 its box (lowest x, y, z; highest x, y, z), from the zone's corner, 0x20 that corner; 0x40 a mesh block (version 6) whose
/// vertices are 12 bytes: x, y and z in 16 bits each, within the box (y in 14 of them), two bytes (the second always 127), and u and v × 1024.
/// </remarks>
public sealed class LandmarkFile
{
	const uint Magic = 0xAB16B10B;
	const int BlockAt = 0x40;

	/// <summary>From the zone's corner, in metres.</summary>
	public Vec3[] Positions { get; }
	/// <summary>Made from the triangles: the file has none.</summary>
	public Vec3[] Normals { get; }
	public List<int> Triangles { get; } = new();

	public LandmarkFile( byte[] c, byte[] g )
	{
		if ( Bytes.U32( c, 0 ) != Magic || Bytes.I32( c, 4 ) != 1 ) throw new InvalidDataException( "not a landmark (version 1)" );
		var low = new Vec3( Bytes.F32( c, 0x08 ), Bytes.F32( c, 0x0C ), Bytes.F32( c, 0x10 ) );
		var size = new Vec3( Bytes.F32( c, 0x14 ), Bytes.F32( c, 0x18 ), Bytes.F32( c, 0x1C ) ) - low;
		var block = new MeshBlock( c, BlockAt, g, 0 );
		if ( block.VertexSize != 12 ) throw new InvalidDataException( $"vertices of {block.VertexSize} bytes" );
		Positions = new Vec3[block.Vertices];
		for ( int v = 0; v < Positions.Length; v++ )
		{
			int p = block.VertexAt( v );
			float Along( int at ) => (Bytes.I16( g, p + at ) + 32768) / 65535f;
			Positions[v] = low + size * new Vec3( Along( 0 ), Bytes.I16( g, p + 2 ) / 16383f, Along( 4 ) );
		}
		foreach ( var part in block.Parts() ) Triangles.AddRange( part.Triangles );

		Normals = new Vec3[Positions.Length];
		for ( int i = 0; i + 2 < Triangles.Count; i += 3 )
		{
			int a = Triangles[i], b = Triangles[i + 1], k = Triangles[i + 2];
			var face = Vec3.Cross( Positions[b] - Positions[a], Positions[k] - Positions[a] );
			Normals[a] += face;
			Normals[b] += face;
			Normals[k] += face;
		}
		// Which way the triangles turn isn't known here: the mountains face up
		float up = Normals.Sum( x => x.Y ) < 0 ? -1 : 1;
		for ( int v = 0; v < Normals.Length; v++ ) Normals[v] = Normals[v].LengthSquared() > 0 ? Vec3.Normalize( Normals[v] ) * up : Vec3.UnitY;
	}
}
