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
			list.Add( new TextureEntry( text, Bytes.U16( file, e + 4 ), Bytes.U16( file, e + 6 ), Bytes.U16( file, e + 8 ), Math.Max( 1, (int)Bytes.U8( file, e + 27 ) ), Bytes.I32( file, e ), Bytes.I32( file, e + 28 ) ) );
		}
		return list;
	}

	/// <summary>
	/// A texture's pixels as s&amp;box takes them: the smallest mip level first. (The games store the largest first.) Null for a format not known.
	/// </summary>
	public static byte[] SmallestFirst( byte[] pixels, TextureEntry entry, int levels )
	{
		int total = SizeOf( entry.Format, entry.Width, entry.Height, levels );
		if ( total < 0 ) return null;
		var turned = new byte[total];
		for ( int level = 0, from = 0; level < levels; level++ )
		{
			int size = SizeOf( entry.Format, Math.Max( 1, entry.Width >> level ), Math.Max( 1, entry.Height >> level ), 1 );
			Array.Copy( pixels, entry.At + from, turned, total - from - size, size );
			from += size;
		}
		return turned;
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
	public const int Dxt1 = 400, Dxt3 = 401, Dxt5 = 402, Argb8888 = 407;
}
