namespace GeoMod.Formats;

/// <summary>
/// The textures in a texture file: a small one that lists them (.cvbm_pc, .cpeg_pc), and
/// one with their pixels (.gvbm_pc, .gpeg_pc).
/// </summary>
/// <remarks>
/// "GEKV", version 10 (u16), ..., 0x10: how many; 0x18: 48 bytes a texture (where its pixels are, width +4,
/// height +6, format +8, mip levels +27, size of its pixels +28), then their names.
/// </remarks>
public static class TextureFile
{
	const uint Magic = 0x564B4547;
	const int HeaderSize = 0x18, EntrySize = 48;

	public static List<TextureEntry> Read( byte[] file )
	{
		if ( Bytes.U32( file, 0 ) != Magic || Bytes.U16( file, 4 ) != 10 ) throw new InvalidDataException( "not a texture file (GEKV version 10)" );
		int count = Bytes.U16( file, 0x10 ), name = HeaderSize + count * EntrySize;
		var list = new List<TextureEntry>( count );
		for ( int i = 0; i < count; i++ )
		{
			int e = HeaderSize + i * EntrySize;
			var text = Bytes.Name( file, name );
			name += text.Length + 1;
			list.Add( new TextureEntry( text, Bytes.U16( file, e + 4 ), Bytes.U16( file, e + 6 ), Bytes.U16( file, e + 8 ), Math.Max( 1, (int)Bytes.U8( file, e + 27 ) ), Bytes.I32( file, e ), Bytes.I32( file, e + 28 ) )
			{
				Across = Math.Max( 1, (int)Bytes.U16( file, e + 12 ) ),
				Down = Math.Max( 1, (int)Bytes.U16( file, e + 14 ) ),
			} );
		}
		return list;
	}

	/// <summary>
	/// A texture's pixels as s&amp;box takes them: the smallest mip level first. (The games store the largest first.)
	/// </summary>
	/// <param name="pixels">The texture's own, all levels of them.</param>
	public static byte[] SmallestFirst( byte[] pixels, TextureEntry entry, int levels )
	{
		int total = pixels.Length;
		var turned = new byte[total];
		for ( int level = 0, from = 0; level < levels; level++ )
		{
			int size = SizeOf( entry.Format, Math.Max( 1, entry.Width >> level ), Math.Max( 1, entry.Height >> level ), 1 );
			Array.Copy( pixels, from, turned, total - from - size, size );
			from += size;
		}
		return turned;
	}

	/// <summary>Whether a format's pixels are 16 or 24 bits, which s&amp;box takes as 32: see <see cref="Widened"/>.</summary>
	public static bool IsNarrow( int format ) => format is TextureEntry.Rgb565 or TextureEntry.Argb1555 or TextureEntry.Argb4444 or TextureEntry.Rgb888;

	/// <summary>Pixels of 16 or 24 bits as 32: blue, green, red and alpha, a byte each, as <see cref="TextureEntry.Argb8888"/>'s are.</summary>
	public static byte[] Widened( byte[] pixels, int format )
	{
		int size = format == TextureEntry.Rgb888 ? 3 : 2, many = pixels.Length / size;
		var wide = new byte[many * 4];
		static byte Of( int value, int bits ) => (byte)(value * 255 / ((1 << bits) - 1));
		for ( int i = 0; i < many; i++ )
		{
			int p = i * size, v = size == 2 ? pixels[p] | pixels[p + 1] << 8 : 0;
			var (b, g, r, a) = format switch
			{
				TextureEntry.Rgb565 => (Of( v & 31, 5 ), Of( v >> 5 & 63, 6 ), Of( v >> 11 & 31, 5 ), (byte)255),
				TextureEntry.Argb1555 => (Of( v & 31, 5 ), Of( v >> 5 & 31, 5 ), Of( v >> 10 & 31, 5 ), (byte)(v >> 15 != 0 ? 255 : 0)),
				TextureEntry.Argb4444 => (Of( v & 15, 4 ), Of( v >> 4 & 15, 4 ), Of( v >> 8 & 15, 4 ), Of( v >> 12 & 15, 4 )),
				_ => (pixels[p], pixels[p + 1], pixels[p + 2], (byte)255),
			};
			(wide[i * 4], wide[i * 4 + 1], wide[i * 4 + 2], wide[i * 4 + 3]) = (b, g, r, a);
		}
		return wide;
	}

	/// <summary>The bytes of all of a texture's mip levels, or -1 for a format not known.</summary>
	public static int SizeOf( int format, int width, int height, int levels )
	{
		int total = 0;
		for ( int level = 0; level < levels; level++ )
		{
			int w = Math.Max( 1, width >> level ), h = Math.Max( 1, height >> level ), blocks = (w + 3) / 4 * ((h + 3) / 4);
			int size = format switch
			{
				TextureEntry.Dxt1 => blocks * 8,
				TextureEntry.Dxt3 or TextureEntry.Dxt5 => blocks * 16,
				TextureEntry.Argb8888 => w * h * 4,
				TextureEntry.Rgb565 or TextureEntry.Argb1555 or TextureEntry.Argb4444 => w * h * 2,
				TextureEntry.Rgb888 => w * h * 3,
				_ => -1,
			};
			if ( size < 0 ) return -1;
			total += size;
		}
		return total;
	}
}

public readonly record struct TextureEntry( string Name, int Width, int Height, int Format, int Levels, int At, int Size )
{
	public const int Dxt1 = 400, Dxt3 = 401, Dxt5 = 402, Rgb565 = 403, Argb1555 = 404, Argb4444 = 405, Rgb888 = 406, Argb8888 = 407;

	/// <summary>How many tiles across and down it is (+12, +14): an effect's flip book's frames, read left to right, then down.</summary>
	public int Across { get; init; } = 1;
	public int Down { get; init; } = 1;
}
