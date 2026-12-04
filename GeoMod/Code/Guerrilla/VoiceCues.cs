using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>Someone's voice: what is said for each of their lines (a .rfgvp_pc, "0JXo" version 3, and a .vfdvp_pc, "VFDPPC  " version 1, in &lt;name&gt;.rfgvpx.str2_pc).</summary>
/// <remarks>
/// The first: lines +0x48 and where they are +0x54, 12 bytes each: name hash, the first way it is said u16 +4, how many ways +8; those +0x4C and +0x58, 12 bytes each: cue's hash,
/// subtitle's hash, lip movement; its end +0x5C. Re-Mars-tered's has 8 bytes where that has 4 for these: +0x58, +0x60 and +0x68 (their upper halves 0; more may follow that end). The second: cue count u16 +0xA, from +0x10 48 bytes each, in the order of foley.aud_pc's: hash, group CRC +8, sound bank CRC +12, wave bank
/// CRC +16, gain +20, number in the bank u16 +24, rank +26, distances' number +27, most at once +28, flags +32 (2 never placed).
/// </remarks>
public static class VoiceCues
{
	const int CueSize = 48;

	/// <summary>The sounds of the lines named: the first way each is said by its name, the others with _2, _3, ... after it.</summary>
	/// <param name="waveBanks">The wave banks' names, and Banks the sound banks'.</param>
	/// <param name="distances">foley_settings.xtbl's.</param>
	/// <param name="groupOf">The number of a group by its CRC, -1 for none.</param>
	public static List<SoundCue> Read( byte[] lines, byte[] cues, IEnumerable<string> names, Dictionary<uint, string> banks, Dictionary<uint, string> waveBanks, List<(float Min, float Max)> distances, Func<uint, int> groupOf )
	{
		var named = new Dictionary<uint, string>();
		foreach ( var name in names ) named.TryAdd( Bytes.Hash( name ), name );
		return ReadAll( lines, cues, named, banks, waveBanks, distances, groupOf, false );
	}

	/// <summary>
	/// The sounds of all someone's lines, or only those <paramref name="names"/> has (by their hashes) without <paramref name="unnamed"/>: a line no name
	/// is known for as line_&lt;its hash&gt;.
	/// </summary>
	public static List<SoundCue> ReadAll( byte[] lines, byte[] cues, IReadOnlyDictionary<uint, string> names, Dictionary<uint, string> banks, Dictionary<uint, string> waveBanks,
		List<(float Min, float Max)> distances, Func<uint, int> groupOf, bool unnamed = true )
	{
		if ( Bytes.Name( lines, 0, 4 ) != "0JXo" || Bytes.Name( cues, 0, 6 ) != "VFDPPC" ) throw new InvalidDataException( "not a voice" );
		bool wide = Bytes.I32( lines, 0x5C ) == 0 && Bytes.I32( lines, 0x64 ) == 0 && Bytes.I32( lines, 0x6C ) == 0 && Bytes.I32( lines, 0x58 ) > 0;
		int linesAt = Bytes.I32( lines, wide ? 0x58 : 0x54 ), waysAt = Bytes.I32( lines, wide ? 0x60 : 0x58 );
		int lineCount = Bytes.I32( lines, 0x48 ), wayCount = Bytes.I32( lines, 0x4C );
		if ( linesAt < 0 || waysAt < 0 || linesAt + 12L * lineCount > lines.Length || waysAt + 12L * wayCount > lines.Length ) throw new InvalidDataException( "the lines aren't in the file" );
		var cueOf = new Dictionary<uint, int>();
		for ( int n = 0, c = 0x10; n < Bytes.U16( cues, 0xA ); n++, c += CueSize ) cueOf.TryAdd( Bytes.U32( cues, c ), c );

		var list = new List<SoundCue>();
		for ( int l = 0, line = linesAt; l < lineCount; l++, line += 12 )
		{
			uint hash = Bytes.U32( lines, line );
			if ( !names.TryGetValue( hash, out var name ) )
			{
				if ( !unnamed ) continue;
				name = $"line_{hash:x8}";
			}
			for ( int n = 0; n < Math.Max( 1, Bytes.I32( lines, line + 8 ) ); n++ )
			{
				int way = Bytes.U16( lines, line + 4 ) + n;
				if ( way >= wayCount || !cueOf.TryGetValue( Bytes.U32( lines, waysAt + way * 12 ), out int c ) || !banks.TryGetValue( Bytes.U32( cues, c + 12 ), out var bank ) ) continue;
				int distance = Bytes.U8( cues, c + 27 );
				var (min, max) = distance < distances.Count ? distances[distance] : (0, 0);
				list.Add( new SoundCue( name.ToLowerInvariant() + (n > 0 ? $"_{n + 1}" : ""), bank, Bytes.U16( cues, c + 24 ), waveBanks.GetValueOrDefault( Bytes.U32( cues, c + 16 ) ), Bytes.F32( cues, c + 20 ), min, max,
					Bytes.U8( cues, c + 28 ), Bytes.U8( cues, c + 26 ), false, 0, Bytes.U8( cues, c + 32 ) >> 1 & 1, groupOf( Bytes.U32( cues, c + 8 ) ) ) );
			}
		}
		return list;
	}

	/// <summary>The voice lines' names: every line of rfg_voice_lines.xtbl and rfg_lines_scripted.xtbl, by their hashes.</summary>
	/// <param name="table">A table's text by its name, null if there is none.</param>
	public static Dictionary<uint, string> LineNames( Func<string, string> table )
	{
		var names = new Dictionary<uint, string>();
		foreach ( var (file, row) in new[] { ("rfg_voice_lines.xtbl", "Voice_Line"), ("rfg_lines_scripted.xtbl", "voice_line_data") } )
			foreach ( var line in Table.Elements( Table.Rows( table( file ) ), row ) )
				if ( Table.First( line, "Name" ).Trim() is { Length: > 0 } name ) names.TryAdd( Bytes.Hash( name ), name );
		return names;
	}

	/// <summary>The personas whose voices there are, by rfg_voice_personas.xtbl: their files' names without .rfgvpx, in lower case.</summary>
	public static List<string> Personas( Func<string, string> table ) =>
		Table.Elements( Table.Rows( table( "rfg_voice_personas.xtbl" ) ), "Persona" ).Select( x => Table.WithoutEnding( Table.First( Table.First( x, "PersonaFile" ), "Filename" ).Trim() ).ToLowerInvariant() )
			.Where( x => x.Length > 0 ).Distinct().ToList();

	/// <summary>Re-Mars-tered has its voices in several languages, and that in their files' names.</summary>
	const string Language = "en_us";

	/// <summary>The names someone's file may have.</summary>
	public static string[] FilesOf( string voice ) => new[] { $"{voice}.rfgvpx.str2_pc", $"{voice}_{Language}.rfgvpx.str2_pc" };

	/// <summary>Voices' banks by the CRCs of their names, which are the files' without a language.</summary>
	public static Dictionary<uint, string> Banks( IEnumerable<string> names )
	{
		var of = new Dictionary<uint, string>();
		foreach ( var name in names )
			if ( !name.Contains( '.' ) || name.EndsWith( "." + Language ) ) of[Bytes.HashAsWritten( name.Split( '.' )[0].ToLowerInvariant() )] = name;
		return of;
	}

	/// <summary>The news kiosks' voice.</summary>
	public const string Kiosk = "kiosk";

	/// <param name="table">A table's text by its name, null if there is none.</param>
	public static IEnumerable<string> KioskLines( Func<string, string> table ) =>
		Table.Elements( Table.Rows( table( "kiosk_lines.xtbl" ) ), "Name" ).Append( Table.First( Table.Rows( table( "pa_defaults.xtbl" ) ), "Kiosk_Station_ID" ) );
}
