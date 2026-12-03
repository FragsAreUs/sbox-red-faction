using System.Globalization;
using System.Text.RegularExpressions;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>One of Guerrilla's sounds, as its game code asks for it.</summary>
/// <param name="Bank">Its sound bank (.xsb_pc), and Index its cue there.</param>
/// <param name="Gain">How loud it is, times what its sound in the bank says.</param>
/// <param name="Min">It is heard in full this near, in metres, and not at all at Max.</param>
/// <param name="MostAtOnce">How many may play at once; 0 for any.</param>
/// <param name="Rank">How much it matters: 0 footsteps, 4 middling things, 7 large destruction, 10 the player's own guns, 11 music.</param>
public sealed record SoundCue( string Name, string Bank, int Index, float Gain, float Min, float Max, int MostAtOnce, int Rank, bool Loops );

/// <summary>Guerrilla's list of sounds (foley.aud_pc, "VFD PC" version 6).</summary>
/// <remarks>
/// Cue count u16 +0x1C, the cues' start +0x24, 228 bytes each: name CRC +0, sound bank CRC +12, gain +20, number in the bank u16 +24, rank +26,
/// distances' number in foley_settings.xtbl +27, most at once +28, loop count +30 (255 for ever). Names are kept as CRCs only (of the name
/// in capitals; a bank's in lower case), so they come from the tables that use them; a cue no table names is called by its bank and number.
/// </remarks>
public static class SoundCues
{
	const int CueSize = 228, Forever = 255;

	/// <summary>The tables that name cues, all but a handful of them.</summary>
	static readonly string[] s_tables =
	{
		"foley_markers.xtbl", "effects.xtbl", "foley_engine.xtbl", "game_audio.xtbl", "anim_files.xtbl", "foley_alr.xtbl", "vehicles.xtbl", "weapons.xtbl",
		"vehicle_interactions.xtbl", "foley_settings.xtbl", "items_3d.xtbl", "pa_defaults.xtbl", "turrets.xtbl", "vehicle_defaults.xtbl", "vfx.xtbl", "footsteps.xtbl"
	};

	/// <param name="table">A table's text by its name, null if there is none.</param>
	/// <param name="banks">The sound banks' names.</param>
	public static List<SoundCue> Read( byte[] foley, Func<string, string> table, IEnumerable<string> banks )
	{
		if ( Bytes.Name( foley, 0, 6 ) != "VFD PC" ) throw new InvalidDataException( "not a list of sounds" );
		int count = Bytes.U16( foley, 0x1C ), start = Bytes.I32( foley, 0x24 );
		var bankOf = new Dictionary<uint, string>();
		foreach ( var bank in banks ) bankOf[Bytes.HashAsWritten( bank.ToLowerInvariant() )] = bank;
		var wanted = new HashSet<uint>();
		for ( int n = 0; n < count; n++ ) wanted.Add( Bytes.U32( foley, start + n * CueSize ) );
		var names = new Dictionary<uint, string>();
		foreach ( var name in s_tables )
			if ( table( name ) is { } text ) FindNames( text, wanted, names );
		var distances = Distances( table( "foley_settings.xtbl" ) ?? "" );

		var cues = new List<SoundCue>( count );
		for ( int n = 0; n < count; n++ )
		{
			int c = start + n * CueSize, distance = Bytes.U8( foley, c + 27 ), index = Bytes.U16( foley, c + 24 );
			if ( !bankOf.TryGetValue( Bytes.U32( foley, c + 12 ), out var bank ) ) continue;
			var (min, max) = distance < distances.Count ? distances[distance] : (0, 0);
			var name = names.GetValueOrDefault( Bytes.U32( foley, c ) ) ?? $"{bank}_{index}";
			cues.Add( new SoundCue( name.ToLowerInvariant(), bank, index, Bytes.F32( foley, c + 20 ), min, max, Bytes.U8( foley, c + 28 ), Bytes.U8( foley, c + 26 ), Bytes.U8( foley, c + 30 ) == Forever ) );
		}
		return cues;
	}

	/// <summary>The words of a table that are wanted cues' names.</summary>
	static void FindNames( string text, HashSet<uint> wanted, Dictionary<uint, string> names )
	{
		for ( int at = 0; at < text.Length; )
		{
			int from = at;
			uint crc = 0;
			for ( ; at < text.Length && (char.IsAsciiLetterOrDigit( text[at] ) || text[at] == '_'); at++ ) crc = Bytes.HashNext( crc, (byte)char.ToUpperInvariant( text[at] ) );
			if ( at - from > 3 && wanted.Contains( crc ) ) names.TryAdd( crc, text.Substring( from, at - from ) );
			if ( at == from ) at++;
		}
	}

	static List<(float Min, float Max)> Distances( string settings )
	{
		float Value( string row, string field )
		{
			var match = Regex.Match( row, $"<{field}>(.*?)</{field}>" );
			return match.Success && float.TryParse( match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;
		}
		var list = new List<(float, float)>();
		foreach ( Match m in Regex.Matches( settings, "<Min_Max>(.*?)</Min_Max>", RegexOptions.Singleline ) )
			list.Add( (Value( m.Groups[1].Value, "Min_Distance" ), Value( m.Groups[1].Value, "Max_Distance" )) );
		return list;
	}
}
