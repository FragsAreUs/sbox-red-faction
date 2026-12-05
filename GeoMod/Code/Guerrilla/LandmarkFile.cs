using GeoMod.Formats;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// A landmark (.clandmark_pc with its .glandmark_pc): a zone's far ground thinned out, as Guerrilla draws it from 455 m away. Its colours are the
/// zone's &lt;zone&gt;_lm_d texture, its light the world-space normals of &lt;zone&gt;_lm_nws.
/// </summary>
/// <remarks>
/// "0BB116AB" version 1; 0x08 its box (lowest x, y, z; highest x, y, z), from the zone's corner, 0x20 that corner; 0x40 a mesh block (version 6) whose
/// vertices are 12 bytes (format 26): the position in one 32-bit word, x, y and z in 10 bits each from the lowest; the normal in four bytes; u and v
/// in 16 bits each, over 1024. Each 10-bit number q is (q - 1024) x 0.499023 above 511.5, else q x 0.5, and x and z are from the zone's middle.
/// </remarks>
public sealed class LandmarkFile
{
	const uint Magic = 0xAB16B10B;
	const int BlockAt = 0x40;

	/// <summary>From the zone's corner, in metres.</summary>
	public Vec3[] Positions { get; }
	public Vec3[] Normals { get; }
	/// <summary>Where on the zone's _lm_d texture: not always where the position is (up to 44 m off in 04_09).</summary>
	public Vec2[] Uvs { get; }
	public List<int> Triangles { get; } = new();

	public LandmarkFile( byte[] c, byte[] g )
	{
		if ( Bytes.U32( c, 0 ) != Magic || Bytes.I32( c, 4 ) != 1 ) throw new InvalidDataException( "not a landmark (version 1)" );
		var block = new MeshBlock( c, BlockAt, g, 0 );
		if ( block.VertexSize != 12 ) throw new InvalidDataException( $"vertices of {block.VertexSize} bytes" );
		Positions = new Vec3[block.Vertices];
		Normals = new Vec3[block.Vertices];
		Uvs = new Vec2[block.Vertices];
		for ( int v = 0; v < Positions.Length; v++ )
		{
			int p = block.VertexAt( v );
			uint word = Bytes.U32( g, p );
			Positions[v] = new Vec3( Ten( word ) + 255.5f, Ten( word >> 10 ), Ten( word >> 20 ) + 255.5f );
			var normal = new Vec3( Bytes.U8( g, p + 4 ), Bytes.U8( g, p + 5 ), Bytes.U8( g, p + 6 ) ) / 127.5f - Vec3.One;
			Normals[v] = normal.LengthSquared() > 0 ? Vec3.Normalize( normal ) : Vec3.UnitY;
			Uvs[v] = new Vec2( Bytes.I16( g, p + 8 ), Bytes.I16( g, p + 10 ) ) / 1024f;
		}
		foreach ( var part in block.Parts() ) Triangles.AddRange( part.Triangles );
	}

	/// <summary>The lowest 10 bits of a word as one of the position's numbers, in metres.</summary>
	static float Ten( uint word )
	{
		uint q = word & 1023;
		return q > 511.5f ? (q - 1024f) * 0.499023f : q * 0.5f;
	}
}
