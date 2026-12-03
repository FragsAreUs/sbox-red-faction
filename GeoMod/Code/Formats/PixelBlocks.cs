namespace GeoMod.Formats;

/// <summary>Reading a part of a texture's pixels, as red, green, blue and alpha a byte each.</summary>
public static class PixelBlocks
{
	/// <param name="width">The texture's own, with its height.</param>
	public static byte[] Read( int format, byte[] from, int width, int height, int x, int y, int wide, int high )
	{
		if ( x < 0 || y < 0 || x + wide > width || y + high > height ) throw new InvalidDataException( $"{wide} x {high} at {x}, {y} of a texture of {width} x {height}" );
		var pixels = new byte[wide * high * 4];
		var block = new byte[64];
		if ( format == TextureEntry.Argb8888 )
		{
			for ( int row = 0; row < high; row++ )
				for ( int column = 0; column < wide; column++ )
				{
					int at = ((y + row) * width + x + column) * 4, to = (row * wide + column) * 4;
					(pixels[to], pixels[to + 1], pixels[to + 2], pixels[to + 3]) = (from[at + 2], from[at + 1], from[at], from[at + 3]);
				}
			return pixels;
		}
		int size = format == TextureEntry.Dxt1 ? 8 : 16, across = (width + 3) / 4;
		for ( int by = y / 4; by <= (y + high - 1) / 4; by++ )
			for ( int bx = x / 4; bx <= (x + wide - 1) / 4; bx++ )
			{
				Block( format, from, (by * across + bx) * size, block );
				for ( int n = 0; n < 16; n++ )
				{
					int column = bx * 4 + n % 4 - x, row = by * 4 + n / 4 - y;
					if ( column < 0 || row < 0 || column >= wide || row >= high ) continue;
					for ( int k = 0; k < 4; k++ ) pixels[(row * wide + column) * 4 + k] = block[n * 4 + k];
				}
			}
		return pixels;
	}

	/// <summary>The 16 pixels of a block.</summary>
	static void Block( int format, byte[] from, int at, byte[] to )
	{
		int colors = format == TextureEntry.Dxt1 ? at : at + 8;
		int first = Bytes.U16( from, colors ), second = Bytes.U16( from, colors + 2 );
		bool clear = format == TextureEntry.Dxt1 && first <= second;
		uint which = Bytes.U32( from, colors + 4 );
		for ( int n = 0; n < 16; n++, which >>= 2 )
		{
			int c = (int)(which & 3);
			for ( int k = 0; k < 3; k++ )
			{
				int a = Channel( first, k ), b = Channel( second, k );
				to[n * 4 + k] = (byte)(c == 0 ? a : c == 1 ? b : clear ? (c == 2 ? (a + b) / 2 : 0) : c == 2 ? (2 * a + b) / 3 : (a + 2 * b) / 3);
			}
			to[n * 4 + 3] = (byte)(clear && c == 3 ? 0 : 255);
		}
		if ( format == TextureEntry.Dxt3 )
		{
			for ( int n = 0; n < 16; n++ ) to[n * 4 + 3] = (byte)((from[at + n / 2] >> (n % 2 * 4) & 15) * 17);
		}
		else if ( format == TextureEntry.Dxt5 )
		{
			int a = from[at], b = from[at + 1];
			ulong bits = Bytes.U32( from, at + 2 ) | (ulong)Bytes.U16( from, at + 6 ) << 32;
			for ( int n = 0; n < 16; n++, bits >>= 3 )
			{
				int c = (int)(bits & 7);
				to[n * 4 + 3] = (byte)(c == 0 ? a : c == 1 ? b : a > b ? ((8 - c) * a + (c - 1) * b) / 7 : c == 6 ? 0 : c == 7 ? 255 : ((6 - c) * a + (c - 1) * b) / 5);
			}
		}
	}

	/// <summary>Red, green or blue of a colour of 5, 6 and 5 bits.</summary>
	static int Channel( int color, int which ) => which switch
	{
		0 => (color >> 11 & 31) * 255 / 31,
		1 => (color >> 5 & 63) * 255 / 63,
		_ => (color & 31) * 255 / 31,
	};
}
