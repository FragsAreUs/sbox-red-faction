using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>What a cue plays: one of these waves, picked at random.</summary>
/// <param name="Decibels">How loud, with the cue's own gain on top.</param>
/// <param name="Cents">How much higher.</param>
public sealed record BankSound( List<(string Bank, int Wave)> Waves, float Decibels, float Cents );

/// <summary>One of Guerrilla's sound banks (.xsb_pc: XACT's "SDBK", version 44; Re-Mars-tered's are only lists of waves).</summary>
/// <remarks>
/// Re-Mars-tered's: for each cue where its list is, u32, and how many waves are in it, u32; then the lists, a u32 each. They are of the wave bank the
/// cue names, and how loud and high they are isn't there. XACT's:
/// Simple cues u16 +19, complex ones u16 +21, wave banks u8 +27; where they are: simple cues +34 (5 bytes: flags, sound), complex +38
/// (15 bytes: flags, 4 for a single sound, sound), wave banks' names +58 (64 bytes each). A sound: flags (1: tracks), category u16,
/// volume u8, pitch i16, priority u8, size u16; then a wave u16 and its bank u8, or a count of tracks (9 bytes: volume, events, filter).
/// </remarks>
public sealed class SoundBank
{
	const uint Magic = 0x4B424453;

	readonly byte[] _b;
	readonly List<string> _waveBanks = new();
	readonly bool _lists;

	public SoundBank( byte[] bank )
	{
		_b = bank;
		_lists = Bytes.U32( bank, 0 ) != Magic;
		// The first list starts where the cues end
		if ( _lists && (Bytes.U32( bank, 0 ) > bank.Length || Bytes.U32( bank, 0 ) % 8 != 0) ) throw new InvalidDataException( "not a sound bank" );
		if ( _lists ) return;
		for ( int n = 0; n < Bytes.U8( bank, 27 ); n++ ) _waveBanks.Add( Bytes.Name( bank, Bytes.I32( bank, 58 ) + n * 64, 64 ) );
	}

	/// <summary>A cue's sound, null if it picks between several sounds, as none of Guerrilla's list does.</summary>
	public BankSound SoundOf( SoundCue of )
	{
		int cue = of.Index;
		if ( _lists )
		{
			if ( cue >= Bytes.I32( _b, 0 ) / 8 ) throw new InvalidDataException( $"cue {cue} of {Bytes.I32( _b, 0 ) / 8}" );
			int list = Bytes.I32( _b, cue * 8 );
			var waves = new List<(string, int)>();
			for ( int n = 0; n < Bytes.I32( _b, cue * 8 + 4 ); n++ ) waves.Add( (of.WaveBank, Bytes.I32( _b, list + n * 4 )) );
			return waves.Count > 0 ? new BankSound( waves, 0, 0 ) : null;
		}
		int simple = Bytes.U16( _b, 19 ), complex = Bytes.U16( _b, 21 );
		if ( cue < simple ) return Sound( Bytes.I32( _b, Bytes.I32( _b, 34 ) + cue * 5 + 1 ) );
		if ( cue >= simple + complex ) throw new InvalidDataException( $"cue {cue} of {simple + complex}" );
		int at = Bytes.I32( _b, 38 ) + (cue - simple) * 15;
		return (Bytes.U8( _b, at ) & 4) != 0 ? Sound( Bytes.I32( _b, at + 1 ) ) : null;
	}

	BankSound Sound( int at )
	{
		int flags = Bytes.U8( _b, at ), p = at + 9;
		float volume = Decibels( Bytes.U8( _b, at + 3 ) ), cents = Bytes.I16( _b, at + 4 ) / 10f;
		if ( (flags & 1) == 0 ) return new BankSound( new() { Wave( p ) }, volume, cents );
		if ( Bytes.U8( _b, p++ ) < 1 ) throw new InvalidDataException( "a sound without a track" );
		if ( (flags & 0x0E) != 0 ) p += Bytes.U16( _b, p );
		if ( (flags & 0x10) != 0 ) p += 3 + 4 * Bytes.U8( _b, p + 2 );
		// Its first track: only a Marauder's step has another, the gear that rattles with it
		return new BankSound( Waves( Bytes.I32( _b, p + 1 ) ), volume + Decibels( Bytes.U8( _b, p ) ), cents );
	}

	/// <summary>The waves of a track's one event: type 1 or 4 plays one, 3 one of several.</summary>
	List<(string, int)> Waves( int events )
	{
		if ( Bytes.U8( _b, events ) != 1 ) throw new InvalidDataException( $"{Bytes.U8( _b, events )} events in a track" );
		uint type = Bytes.U32( _b, events + 1 ) & 0x1F;
		int e = events + 8;
		if ( type is 1 or 4 ) return new() { Wave( e + 1 ) };
		if ( type != 3 ) throw new InvalidDataException( $"an event of type {type}" );
		var waves = new List<(string, int)>();
		for ( int n = 0; n < Bytes.U16( _b, e + 6 ); n++ ) waves.Add( Wave( e + 14 + n * 5 ) );
		return waves;
	}

	(string, int) Wave( int at )
	{
		int bank = Bytes.U8( _b, at + 2 );
		return bank < _waveBanks.Count ? (_waveBanks[bank], Bytes.U16( _b, at )) : throw new InvalidDataException( $"wave bank {bank} of {_waveBanks.Count}" );
	}

	/// <summary>XACT's volumes: 180 is 0 dB, 255 is 6, 0 is -96.</summary>
	static float Decibels( int volume ) => (float)(-163.7385212334047 / (1 + Math.Pow( volume / 80.1748600297963, 0.432254984608615 )) + 67.7385212334047);
}
