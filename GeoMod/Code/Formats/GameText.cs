using System.Text;
using System.Text.RegularExpressions;

namespace GeoMod.Formats;

/// <summary>
/// A file of the game's texts, each under its tag's hash (<see cref="HashOf"/>). All start with the signature 0xA84C7F73 and a
/// version (u16):
/// <list type="bullet">
/// <item>version 2 (.le_strings: Guerrilla's 244, Re-Mars-tered's 7, Armageddon's): the count (u32), then each text: its hash
/// (u32), its length in bytes (u16) and the text (UTF-16 to a NUL), the next on a 4-byte boundary. Guerrilla's platform_pc_cz and
/// platform_pc_pl end after 41 of the 112 they count;</item>
/// <item>version 1 (Armageddon's mpanc, mpedf, mpgur): the bucket count (u16), the count (u32), each bucket's count and offset
/// (u32 each), the texts' offsets (u32), and at each its hash (u32) and its text (UTF-16 to a NUL);</item>
/// <item>version 3 (.rfglocatext: Re-Mars-tered's, one a language, locatexts_&lt;language&gt;_&lt;country&gt;): 0 (u16), the count
/// (u32), then each text's hash, offset from the file's start and length in bytes (u32 each), then the texts (UTF-16, each with a
/// NUL), one after another.</item>
/// </list>
/// Guerrilla's texts of version 2 are in its fonts' codes past plain ASCII (<see cref="Readable"/>); Re-Mars-tered's are Unicode.
/// </summary>
public sealed class GameText
{
	public const uint Signature = 0xA84C7F73;

	public int Version { get; }
	public IReadOnlyList<(uint Hash, string Text)> Entries { get; }

	/// <summary>How many texts the file counts but doesn't have.</summary>
	public int Missing { get; }

	GameText( int version, List<(uint, string)> entries, int missing = 0 )
	{
		Version = version;
		Entries = entries;
		Missing = missing;
	}

	public static GameText Read( byte[] data )
	{
		if ( data.Length < 10 || BitConverter.ToUInt32( data, 0 ) != Signature ) throw new InvalidDataException( "not a file of texts (no signature)" );
		int version = BitConverter.ToUInt16( data, 4 );
		switch ( version )
		{
			case 1: return new GameText( 1, ReadTable( data ) );
			case 2:
				var list = ReadList( data, out int count );
				return new GameText( 2, list, count - list.Count );
			case 3: return new GameText( 3, ReadIndexed( data ) );
			default: throw new InvalidDataException( $"texts version {version}; versions 1 to 3 are known" );
		}
	}

	/// <summary>
	/// A tag's hash as a version's files keep it: version 3's is CRC-32 as zip's (started at all ones, inverted at the end), the
	/// others' <see cref="Bytes.Hash"/>; both of the tag in lower case.
	/// </summary>
	public static uint HashOf( string tag, int version )
	{
		if ( version != 3 ) return Bytes.Hash( tag );
		uint hash = 0xFFFFFFFF;
		foreach ( char c in tag.ToLowerInvariant() ) hash = Bytes.HashNext( hash, (byte)c );
		return ~hash;
	}

	static List<(uint, string)> ReadList( byte[] data, out int count )
	{
		count = (int)BitConverter.ToUInt32( data, 6 );
		var entries = new List<(uint, string)>( Math.Min( count, 100_000 ) );
		int at = 10;
		for ( int i = 0; i < count && Fits( data, at ); i++ )
		{
			int length = BitConverter.ToUInt16( data, at + 4 );
			entries.Add( (BitConverter.ToUInt32( data, at ), Encoding.Unicode.GetString( data, at + 6, length ).TrimEnd( '\0' )) );
			int next = (at + 6 + length + 3) & ~3;
			// Where the 4-byte step lands on something that can't be a text, the nearest place just after it that can
			if ( i + 1 < count && !Fits( data, next ) )
				for ( int k = at + 6 + length; k <= at + 6 + length + 8; k++ )
					if ( Fits( data, k ) )
					{
						next = k;
						break;
					}
			at = next;
		}
		return entries;
	}

	/// <summary>Whether a text (hash, length, text) can start at a place: it fits, its length is whole letters, and it has no NUL before its end.</summary>
	static bool Fits( byte[] data, int at )
	{
		if ( at < 0 || at + 6 > data.Length ) return false;
		int length = BitConverter.ToUInt16( data, at + 4 );
		if ( length < 2 || length % 2 != 0 || at + 6 + length > data.Length ) return false;
		for ( int c = at + 6; c + 3 < at + 6 + length; c += 2 )
			if ( data[c] == 0 && data[c + 1] == 0 ) return false;
		return true;
	}

	static List<(uint, string)> ReadTable( byte[] data )
	{
		int buckets = BitConverter.ToUInt16( data, 6 ), count = (int)BitConverter.ToUInt32( data, 8 );
		int offsets = 12 + buckets * 8;
		var entries = new List<(uint, string)>( Math.Min( count, 100_000 ) );
		for ( int i = 0; i < count && offsets + 4 * i + 4 <= data.Length; i++ )
		{
			int at = (int)BitConverter.ToUInt32( data, offsets + 4 * i );
			if ( at < 0 || at + 6 > data.Length ) continue;
			int end = at + 4;
			while ( end + 1 < data.Length && (data[end] != 0 || data[end + 1] != 0) ) end += 2;
			entries.Add( (BitConverter.ToUInt32( data, at ), Encoding.Unicode.GetString( data, at + 4, end - at - 4 )) );
		}
		return entries;
	}

	static List<(uint, string)> ReadIndexed( byte[] data )
	{
		int count = (int)BitConverter.ToUInt32( data, 8 );
		if ( count < 0 || 12 + 12L * count > data.Length ) throw new InvalidDataException( "the index doesn't fit in the file" );
		var entries = new List<(uint, string)>( count );
		for ( int i = 0; i < count; i++ )
		{
			int at = 12 + 12 * i, offset = (int)BitConverter.ToUInt32( data, at + 4 ), length = (int)BitConverter.ToUInt32( data, at + 8 );
			if ( offset < 12 + 12 * count || length < 0 || length % 2 != 0 || offset + (long)length > data.Length ) throw new InvalidDataException( $"text {i} isn't in the file" );
			entries.Add( (BitConverter.ToUInt32( data, at ), Encoding.Unicode.GetString( data, offset, length ).TrimEnd( '\0' )) );
		}
		return entries;
	}

	/// <summary>
	/// A file's name without its language and ending, and its language (Guerrilla's "us", "de", ...; Re-Mars-tered's "en_us", ...),
	/// or null if it has none (the personas' and a few others).
	/// </summary>
	public static (string Name, string Language) Split( string file )
	{
		string name = file;
		int dot = name.LastIndexOf( '.' );
		if ( dot > 0 ) name = name[..dot];
		var m = Regex.Match( name, @"^(.*?)_([a-z]{2}_[a-z]{2})$" );
		if ( m.Success ) return (m.Groups[1].Value, m.Groups[2].Value);
		m = Regex.Match( name, @"^(.+)_(us|de|es|fr|it|jp|pl|ru|cz|ar)$" );
		return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : (name, null);
	}

	/// <summary>
	/// One of Guerrilla's texts (version 2) in readable letters. Its fonts don't follow Unicode past plain ASCII: each language's font
	/// (font_body for us, de, es, fr and it; polish_body, czech_body, russian_body) has its own letters from 0x80, and its texts name
	/// them by those codes, so a German Ö is 0x81. Read off the texts Re-Mars-tered (Unicode) shares with it, letter by letter where
	/// the rest of a text is the same; for Russian, which Re-Mars-tered writes in capitals, small letters follow the capitals in the
	/// font's order. Codes not known stay as they are (Japanese's and Arabic's).
	/// </summary>
	public static string Readable( string text, string language ) => Readable( text, language, false );

	/// <summary>
	/// A text in readable letters, Guerrilla's or Armageddon's (<paramref name="armageddon"/>). Armageddon's fonts have their own codes too
	/// (font_general, font_polish, font_cyrillic in interface.vpp_pc): western languages share one table from 0x80 (a non-breaking space,
	/// ¡, ®, ¿, then the accented letters in Unicode's order with a few left out, then œ, —, ’ “ ” …), Polish has its own, and Russian's
	/// Cyrillic letters are 0x345 below Unicode's (Ё at 0xBC to ё at 0x10C). From RFA-Mod's editor (GameStrings), pinned on the words of
	/// all its texts.
	/// </summary>
	public static string Readable( string text, string language, bool armageddon )
	{
		if ( armageddon )
		{
			var its = language switch
			{
				"us" or "de" or "es" or "fr" or "it" => s_armageddonWestern,
				"pl" => s_armageddonPolish,
				"ru" => s_armageddonRussian,
				_ => null,
			};
			if ( its is null ) return text;
			var codes = text.ToCharArray();
			for ( int i = 0; i < codes.Length; i++ )
			{
				if ( language == "ru" && codes[i] >= 0xBC && codes[i] <= 0x10C ) codes[i] = (char)(codes[i] + 0x345);
				else if ( codes[i] >= 0x80 && its.TryGetValue( codes[i], out char letter ) ) codes[i] = letter;
			}
			return new string( codes );
		}
		var table = language switch
		{
			"us" or "de" or "es" or "fr" or "it" => s_western,
			"pl" => s_polish,
			"cz" => s_czech,
			"ru" => s_russian,
			_ => null,
		};
		if ( table is null ) return text;
		var letters = text.ToCharArray();
		for ( int i = 0; i < letters.Length; i++ )
			if ( letters[i] >= 0x80 && table.TryGetValue( letters[i], out char letter ) ) letters[i] = letter;
		return new string( letters );
	}

	static Dictionary<char, char> Letters( int first, string letters )
	{
		var table = new Dictionary<char, char>();
		for ( int i = 0; i < letters.Length; i++ )
			if ( letters[i] != ' ' ) table[(char)(first + i)] = letters[i];
		return table;
	}

	// Ñ's small ñ (0x9D) sits where the other small letters say; „ (0x99, and Czech's 0xA2), â è ê ù (0xA4 to 0xA7), a non-breaking
	// space (0xAB), î ô (0xAC, 0xAD), ç û ì (0xB0 to 0xB2) are read off the words they're in (dég_ts, crit_res, _tre, o_,
	// TIRO_AL_PIATTELLO, accro_tre, c_ne, _a, br_lait, cos_), as no text Re-Mars-tered shares has them. Every code the texts use is here.
	static readonly Dictionary<char, char> s_western = Letters( 0x80, "ÄÖÜ¡¿ÁÉÍÑÓÚÀÂÈÊÔÙ   ßäöü „áéíñóúÇÎÛàâèêùÌÒ  îô® çûì" );
	static readonly Dictionary<char, char> s_polish = Letters( 0x80, "®ÓóĄąĆćĘęŁłŃńŚśŹźŻż" );
	static readonly Dictionary<char, char> s_czech = Letters( 0x80, "®ÁÉÍÓÚÝáéíóúýČčĎďĚěŇňŘřŠšŤťŮůŽž   „" );
	static readonly Dictionary<char, char> s_russian = Letters( 0x80, "®АБВГДЕЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдежзийклмнопрстуфхцчшщъыьэюя" );

	static readonly Dictionary<char, char> s_armageddonWestern = new()
	{
		['\x80'] = '\u00A0',
		['\x81'] = '¡',
		['\x86'] = '®',
		['\x8A'] = '¿',
		['\x8B'] = 'À',
		['\x8C'] = 'Á',
		['\x8D'] = 'Â',
		['\x8E'] = 'Ä',
		['\x90'] = 'Ç',
		['\x91'] = 'È',
		['\x92'] = 'É',
		['\x93'] = 'Ê',
		['\x94'] = 'Ë',
		['\x95'] = 'Ì',
		['\x96'] = 'Í',
		['\x97'] = 'Î',
		['\x98'] = 'Ï',
		['\x99'] = 'Ñ',
		['\x9A'] = 'Ò',
		['\x9B'] = 'Ó',
		['\x9C'] = 'Ô',
		['\x9D'] = 'Ö',
		['\x9E'] = 'Ù',
		['\x9F'] = 'Ú',
		['\xA0'] = 'Û',
		['\xA1'] = 'Ü',
		['\xA2'] = 'ß',
		['\xA3'] = 'à',
		['\xA4'] = 'á',
		['\xA5'] = 'â',
		['\xA6'] = 'ä',
		['\xA8'] = 'ç',
		['\xA9'] = 'è',
		['\xAA'] = 'é',
		['\xAB'] = 'ê',
		['\xAC'] = 'ë',
		['\xAD'] = 'ì',
		['\xAE'] = 'í',
		['\xAF'] = 'î',
		['\xB0'] = 'ï',
		['\xB1'] = 'ñ',
		['\xB2'] = 'ò',
		['\xB3'] = 'ó',
		['\xB4'] = 'ô',
		['\xB5'] = 'ö',
		['\xB6'] = 'ù',
		['\xB7'] = 'ú',
		['\xB8'] = 'û',
		['\xB9'] = 'ü',
		['\xBB'] = 'œ',
		['\xBE'] = '—',
		['\xC0'] = '’',
		['\xC2'] = '“',
		['\xC3'] = '”',
		['\xC5'] = '…',
	};

	// Russian's own, below its Cyrillic letters (those are a shift)
	static readonly Dictionary<char, char> s_armageddonRussian = new() { ['\x84'] = '®' };

	static readonly Dictionary<char, char> s_armageddonPolish = new()
	{
		['\x84'] = '®',
		['\x99'] = 'Ó',
		['\xB1'] = 'ó',
		['\xB8'] = 'Ą',
		['\xB9'] = 'ą',
		['\xBA'] = 'Ć',
		['\xBB'] = 'ć',
		['\xBC'] = 'Ę',
		['\xBD'] = 'ę',
		['\xBE'] = 'Ł',
		['\xBF'] = 'ł',
		['\xC0'] = 'Ń',
		['\xC1'] = 'ń',
		['\xC4'] = 'Ś',
		['\xC5'] = 'ś',
		['\xC6'] = 'Ź',
		['\xC7'] = 'ź',
		['\xC8'] = 'Ż',
		['\xC9'] = 'ż',
		['\u0114'] = '…',
	};

	/// <summary>Words that may be names: tags, properties' names. Hashing every word of the tables and scripts names nearly all of them.</summary>
	public static IEnumerable<string> Words( string text ) => s_word.Matches( text ?? "" ).Select( m => m.Value );

	static readonly Regex s_word = new( @"[A-Za-z_][A-Za-z0-9_]{1,}" );
}
