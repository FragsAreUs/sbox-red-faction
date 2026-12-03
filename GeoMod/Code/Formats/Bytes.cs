using System.Text;

namespace GeoMod.Formats;

/// <summary>Reading numbers and names out of the games' files. Reads past the end throw InvalidDataException.</summary>
public static class Bytes
{
	public static uint U32( byte[] b, int at ) => BitConverter.ToUInt32( Checked( b, at, 4 ), at );
	public static int I32( byte[] b, int at ) => BitConverter.ToInt32( Checked( b, at, 4 ), at );
	public static ushort U16( byte[] b, int at ) => BitConverter.ToUInt16( Checked( b, at, 2 ), at );
	public static short I16( byte[] b, int at ) => BitConverter.ToInt16( Checked( b, at, 2 ), at );
	public static float F32( byte[] b, int at ) => BitConverter.ToSingle( Checked( b, at, 4 ), at );
	public static byte U8( byte[] b, int at ) => Checked( b, at, 1 )[at];

	/// <summary>A name ending with a NUL.</summary>
	public static string Name( byte[] b, int at, int most = int.MaxValue )
	{
		Checked( b, at, 1 );
		int end = at;
		while ( end < b.Length && end - at < most && b[end] != 0 ) end++;
		return Encoding.ASCII.GetString( b, at, end - at );
	}

	public static int Align( int value, int to ) => (value + to - 1) / to * to;
	public static long Align( long value, int to ) => (value + to - 1) / to * to;

	/// <summary>The games' hash of a shader, texture slot or constant name: CRC-32 of the lower-case name, starting from 0.</summary>
	public static uint Hash( string name ) => HashAsWritten( name.ToLowerInvariant() );

	/// <summary>The same of a name as it is written, as sounds' are.</summary>
	public static uint HashAsWritten( string name )
	{
		uint hash = 0;
		foreach ( char c in name ) hash = HashNext( hash, (byte)c );
		return hash;
	}

	/// <summary>A hash with one more character.</summary>
	public static uint HashNext( uint hash, byte c )
	{
		hash ^= c;
		for ( int k = 0; k < 8; k++ ) hash = (hash & 1) != 0 ? 0xEDB88320 ^ (hash >> 1) : hash >> 1;
		return hash;
	}

	static byte[] Checked( byte[] b, int at, int length )
	{
		if ( at < 0 || at > b.Length - length ) throw new InvalidDataException( $"{length} bytes at {at} of {b.Length}" );
		return b;
	}
}
