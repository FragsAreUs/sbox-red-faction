using System.Text;

namespace GeoMod.Formats;

/// <summary>
/// One of the games' fonts (.vf3_pc): where its letters are on its sheet (a texture: &lt;font&gt;.tga in &lt;font&gt;.cvbm_pc), how wide each
/// is, and how pairs of letters close up. "VFNT", then a version (u32):
/// <list type="bullet">
/// <item>version 2 (Guerrilla's 15, Armageddon's): the letter count (+0x08), the first letter (+0x0C: letter i is first + i), the
/// baseline and the height (u16s at +0x14), the space put between letters (+0x1C), the kerning pair count (+0x20), the sheet's .peg
/// and texture names (64 bytes each at +0x28 and +0x68); at +0xBC the kerning pairs (4 bytes: first letter, second, a signed move,
/// a pad byte), then per letter 16 bytes (advance u32, width u32, 0, its first kerning pair s16, 0), then the xs, then the ys (u32);
/// the letters are the game's codes (<see cref="GameText.Readable"/>);</item>
/// <item>version 3 (Re-Mars-tered's 39, font_body_&lt;language&gt;_&lt;country&gt; and others): +0x08 the sheet count, +0x0C the letter count,
/// +0x10 a number not known (22 for font_body, 41 Japanese's), u16s at +0x14 the baseline and height, +0x20 the kerning pair count, the names as version 2's;
/// a float at +0xD0 (0.5, 0.6, 1: not known); at +0xD8 the kerning pairs (12 bytes: first letter u32, second u32, a signed move byte, 3 bytes), then per
/// letter 20 bytes (its Unicode letter u32, advance u32, width u32, 0, its first kerning pair s16, u16), then the xs, then the ys
/// (u32). The sizes add up to the file's.</item>
/// </list>
/// </summary>
public sealed class GameFont
{
	public readonly record struct Glyph( int Letter, int Advance, int Width, int X, int Y, int FirstKerning );

	public int Version { get; private init; }
	public int Baseline { get; private init; }
	public int Height { get; private init; }
	public int Spacing { get; private init; }
	public int Sheets { get; private init; } = 1;
	/// <summary>Numbers of version 3's not known yet, as they are.</summary>
	public string Unknown { get; private init; } = "";
	public string Sheet { get; private init; }
	public string Texture { get; private init; }
	public IReadOnlyList<Glyph> Glyphs { get; private init; }
	public IReadOnlyList<(int First, int Second, int Move)> Kerning { get; private init; }

	public static GameFont Read( byte[] data )
	{
		if ( data.Length < 0xBC || Encoding.ASCII.GetString( data, 0, 4 ) != "VFNT" ) throw new InvalidDataException( "not a font (no VFNT)" );
		int version = (int)BitConverter.ToUInt32( data, 4 );
		return version switch
		{
			2 => Read2( data ),
			3 => Read3( data ),
			_ => throw new InvalidDataException( $"font version {version}; versions 2 and 3 are known" ),
		};
	}

	static GameFont Read2( byte[] data )
	{
		int count = (int)BitConverter.ToUInt32( data, 0x08 ), first = (int)BitConverter.ToUInt32( data, 0x0C ), pairs = (int)BitConverter.ToUInt32( data, 0x20 );
		int glyphsAt = 0xBC + 4 * pairs, xsAt = glyphsAt + 16 * count, ysAt = xsAt + 4 * count;
		if ( count <= 0 || pairs < 0 || ysAt + 4L * count != data.Length ) throw new InvalidDataException( "the font's tables don't add up to its size" );
		var kerning = new (int, int, int)[pairs];
		for ( int k = 0; k < pairs; k++ ) kerning[k] = (data[0xBC + 4 * k], data[0xBD + 4 * k], (sbyte)data[0xBE + 4 * k]);
		var glyphs = new Glyph[count];
		for ( int i = 0; i < count; i++ )
		{
			int at = glyphsAt + 16 * i;
			glyphs[i] = new Glyph( first + i, BitConverter.ToInt32( data, at ), BitConverter.ToInt32( data, at + 4 ),
				BitConverter.ToInt32( data, xsAt + 4 * i ), BitConverter.ToInt32( data, ysAt + 4 * i ), BitConverter.ToInt16( data, at + 12 ) );
		}
		return new GameFont
		{
			Version = 2,
			Baseline = BitConverter.ToUInt16( data, 0x14 ),
			Height = BitConverter.ToUInt16( data, 0x16 ),
			Spacing = BitConverter.ToInt32( data, 0x1C ),
			Sheet = Name( data, 0x28 ),
			Texture = Name( data, 0x68 ),
			Glyphs = glyphs,
			Kerning = kerning,
		};
	}

	static GameFont Read3( byte[] data )
	{
		int count = (int)BitConverter.ToUInt32( data, 0x0C ), pairs = (int)BitConverter.ToUInt32( data, 0x20 );
		int glyphsAt = 0xD8 + 12 * pairs, xsAt = glyphsAt + 20 * count, ysAt = xsAt + 4 * count;
		if ( data.Length < 0xD8 || count <= 0 || pairs < 0 || ysAt + 4L * count != data.Length ) throw new InvalidDataException( "the font's tables don't add up to its size" );
		var kerning = new (int, int, int)[pairs];
		for ( int k = 0; k < pairs; k++ ) kerning[k] = (BitConverter.ToInt32( data, 0xD8 + 12 * k ), BitConverter.ToInt32( data, 0xDC + 12 * k ), (sbyte)data[0xE0 + 12 * k]);
		var glyphs = new Glyph[count];
		for ( int i = 0; i < count; i++ )
		{
			int at = glyphsAt + 20 * i;
			glyphs[i] = new Glyph( BitConverter.ToInt32( data, at ), BitConverter.ToInt32( data, at + 4 ), BitConverter.ToInt32( data, at + 8 ),
				BitConverter.ToInt32( data, xsAt + 4 * i ), BitConverter.ToInt32( data, ysAt + 4 * i ), BitConverter.ToInt16( data, at + 16 ) );
		}
		return new GameFont
		{
			Version = 3,
			Sheets = (int)BitConverter.ToUInt32( data, 0x08 ),
			Unknown = $"; +0x10 {BitConverter.ToInt32( data, 0x10 )}, +0xD0 {BitConverter.ToSingle( data, 0xD0 )}",
			Baseline = BitConverter.ToUInt16( data, 0x14 ),
			Height = BitConverter.ToUInt16( data, 0x16 ),
			Sheet = Name( data, 0x28 ),
			Texture = Name( data, 0x68 ),
			Glyphs = glyphs,
			Kerning = kerning,
		};
	}

	static string Name( byte[] data, int at )
	{
		int end = Array.IndexOf( data, (byte)0, at, 0x40 );
		return Encoding.Latin1.GetString( data, at, (end < 0 ? at + 0x40 : end) - at );
	}

	/// <summary>The font as text: its sheet, sizes, and a line a letter (its letter, where it is on the sheet, its width and advance), then the kerning pairs.</summary>
	public string Listing()
	{
		var text = new List<string>();
		text.Add( $"VFNT version {Version}: sheet {Sheet} ({Texture}{(Sheets > 1 ? $", {Sheets} sheets" : "")}), height {Height}, baseline {Baseline}, spacing {Spacing}, {Glyphs.Count} letters, {Kerning.Count} kerning pairs{Unknown}" );
		text.Add( "letter\tcode\tx\ty\twidth\tadvance" );
		foreach ( var g in Glyphs )
			text.Add( $"{Shown( g.Letter )}\t{g.Letter}\t{g.X}\t{g.Y}\t{g.Width}\t{g.Advance}" );
		if ( Kerning.Count > 0 ) text.Add( "kerning\tfirst\tsecond\tmove" );
		foreach ( var (first, second, move) in Kerning ) text.Add( $"\t{first}\t{second}\t{move}" );
		return string.Join( '\n', text );
	}

	static string Shown( int letter ) => letter > 32 && letter < 0xD800 && letter != 0x7F ? ((char)letter).ToString() : "";
}
