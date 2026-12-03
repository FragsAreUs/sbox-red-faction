using System.Globalization;
using System.Text.RegularExpressions;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>One of Guerrilla's sounds, as its game code asks for it.</summary>
/// <param name="Bank">Its sound bank (.xsb_pc), and Index its cue there.</param>
/// <param name="WaveBank">The wave bank (.xwb_pc) its waves are in, if its sound bank doesn't say; null if there is none.</param>
/// <param name="Gain">How loud it is, times what its sound in the bank says.</param>
/// <param name="Min">It is heard in full this near, in metres, and not at all at Max.</param>
/// <param name="MostAtOnce">How many may play at once; 0 for any.</param>
/// <param name="Rank">How much it matters: 0 footsteps, 4 middling things, 7 large destruction, 10 the player's own guns, 11 music.</param>
/// <param name="Skips">How often it isn't played when it is asked for, in hundredths; never twice running.</param>
/// <param name="Flags">1 it is never placed, 2 nothing in the way makes it quieter, 4 its pitch may be changed.</param>
/// <param name="Group">The number of its group in Groups.</param>
public sealed record SoundCue( string Name, string Bank, int Index, string WaveBank, float Gain, float Min, float Max, int MostAtOnce, int Rank, bool Loops, int Skips, int Flags, int Group );

/// <summary>A group of sounds ("category").</summary>
/// <param name="MostAtOnce">How many of all of its sounds may play at once; 255 for any.</param>
/// <param name="Straight">Whether they get quieter in a straight line with the distance, not faster at first.</param>
/// <param name="Volume">Which of the player's volumes: 0 surroundings, 1 music, 2 voices, 3 the radio, 4 effects, 5 the menus.</param>
/// <param name="Placed">Whether distance and surroundings change them.</param>
/// <param name="ConeAngle">How far from where they face they are heard in full, in radians (0: all round), and ConeLeast how loud behind.</param>
public sealed record SoundGroup( int MostAtOnce, bool Straight, int Volume, bool Placed, float ConeAngle, float ConeLeast );

/// <summary>Guerrilla's list of sounds (foley.aud_pc, "VFD PC" version 6).</summary>
/// <remarks>
/// Cue count u16 +0x1C, the cues' start +0x24, 228 bytes each: name CRC +0, group CRC +8, sound bank CRC +12, wave bank CRC +16, gain +20, number in the bank u16 +24,
/// rank +26, distances' number in foley_settings.xtbl +27, most at once +28, skips +29, loop count +30 (255 for ever), flags +33 (2 never placed, 8 nothing in the way
/// counts, 16 pitch may change). Group count u16 +0x10, start +0x14, 20 bytes each: name CRC +4, cone +8 and +12, most at once +16, how they fade +17 (1: straight),
/// volume +18, flags +19 (2: placed). Names are kept as CRCs only (of the name
/// in capitals; a bank's in lower case), so they come from the tables that use them; a cue no table names is called by its bank and number.
/// </remarks>
public static class SoundCues
{
	const int CueSize = 228, GroupSize = 20, Forever = 255;

	/// <summary>The tables that name cues, all but a handful of them.</summary>
	static readonly string[] s_tables =
	{
		"foley_markers.xtbl", "effects.xtbl", "foley_engine.xtbl", "game_audio.xtbl", "anim_files.xtbl", "foley_alr.xtbl", "vehicles.xtbl", "weapons.xtbl",
		"vehicle_interactions.xtbl", "foley_settings.xtbl", "items_3d.xtbl", "pa_defaults.xtbl", "turrets.xtbl", "vehicle_defaults.xtbl", "vfx.xtbl", "footsteps.xtbl"
	};

	/// <param name="table">A table's text by its name, null if there is none.</param>
	/// <param name="banks">The sound banks' names.</param>
	/// <param name="waveBanks">The wave banks' names.</param>
	public static List<SoundCue> Read( byte[] foley, Func<string, string> table, IEnumerable<string> banks, IEnumerable<string> waveBanks )
	{
		if ( Bytes.Name( foley, 0, 6 ) != "VFD PC" ) throw new InvalidDataException( "not a list of sounds" );
		int count = Bytes.U16( foley, 0x1C ), start = Bytes.I32( foley, 0x24 );
		Dictionary<uint, string> bankOf = ByCrc( banks ), waveBankOf = ByCrc( waveBanks );
		var wanted = new HashSet<uint>();
		for ( int n = 0; n < count; n++ ) wanted.Add( Bytes.U32( foley, start + n * CueSize ) );
		var names = new Dictionary<uint, string>();
		foreach ( var name in s_tables )
			if ( table( name ) is { } text ) FindNames( text, wanted, names );
		var distances = Distances( table( "foley_settings.xtbl" ) ?? "" );

		var groupOf = GroupNumbers( foley );

		var cues = new List<SoundCue>( count );
		for ( int n = 0; n < count; n++ )
		{
			int c = start + n * CueSize, distance = Bytes.U8( foley, c + 27 ), index = Bytes.U16( foley, c + 24 );
			if ( !bankOf.TryGetValue( Bytes.U32( foley, c + 12 ), out var bank ) ) continue;
			var (min, max) = distance < distances.Count ? distances[distance] : (0, 0);
			var name = names.GetValueOrDefault( Bytes.U32( foley, c ) ) ?? $"{bank}_{index}";
			cues.Add( new SoundCue( name.ToLowerInvariant(), bank, index, waveBankOf.GetValueOrDefault( Bytes.U32( foley, c + 16 ) ), Bytes.F32( foley, c + 20 ), min, max, Bytes.U8( foley, c + 28 ), Bytes.U8( foley, c + 26 ), Bytes.U8( foley, c + 30 ) == Forever,
				Bytes.U8( foley, c + 29 ), Bytes.U8( foley, c + 33 ) >> 1 & 1 | Bytes.U8( foley, c + 33 ) >> 2 & 6, groupOf( Bytes.U32( foley, c + 8 ) ) ) );
		}
		return cues;
	}

	/// <summary>The groups of sounds, in the order of their numbers.</summary>
	public static List<SoundGroup> Groups( byte[] foley )
	{
		var groups = new List<SoundGroup>();
		for ( int n = 0, g = Bytes.I32( foley, 0x14 ); n < Bytes.U16( foley, 0x10 ); n++, g += GroupSize )
			groups.Add( new SoundGroup( Bytes.U8( foley, g + 16 ), Bytes.U8( foley, g + 17 ) == 1, Bytes.U8( foley, g + 18 ), (Bytes.U8( foley, g + 19 ) & 2) != 0, Bytes.F32( foley, g + 8 ), Bytes.F32( foley, g + 12 ) ) );
		return groups;
	}

	/// <summary>The number of a group by its name's CRC, -1 for none.</summary>
	public static Func<uint, int> GroupNumbers( byte[] foley )
	{
		var groupOf = new Dictionary<uint, int>();
		for ( int n = 0; n < Bytes.U16( foley, 0x10 ); n++ ) groupOf.TryAdd( Bytes.U32( foley, Bytes.I32( foley, 0x14 ) + n * GroupSize + 4 ), n );
		return crc => groupOf.GetValueOrDefault( crc, -1 );
	}

	/// <summary>Banks' names by their CRCs.</summary>
	public static Dictionary<uint, string> ByCrc( IEnumerable<string> banks )
	{
		var of = new Dictionary<uint, string>();
		foreach ( var bank in banks ) of[Bytes.HashAsWritten( bank.ToLowerInvariant() )] = bank;
		return of;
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

	/// <summary>foley_settings.xtbl's: how near each is heard in full and how far not at all, in metres.</summary>
	public static List<(float Min, float Max)> Distances( string settings )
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
