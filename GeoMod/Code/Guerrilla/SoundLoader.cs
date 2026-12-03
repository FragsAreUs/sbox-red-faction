using System.Globalization;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>A sound: its first wave, and below it (wave_n.vsnd) each of those it picks between.</summary>
public class SoundLoader : ResourceLoader<GuerrillaMount>
{
	readonly SoundCue _cue;
	readonly int _wave;

	public SoundLoader( SoundCue cue, int wave = 0 )
	{
		_cue = cue;
		_wave = wave;
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Sound;
		int dot = name.LastIndexOf( '.' );
		return name.StartsWith( "wave_" ) && int.TryParse( name.Substring( 5, (dot < 5 ? name.Length : dot) - 5 ), out int wave ) ? new SoundLoader( _cue, wave ) : null;
	}

	protected override object Load()
	{
		var waves = Host.SoundOf( _cue )?.Waves;
		if ( waves is null || _wave < 0 || _wave >= waves.Count ) return null;
		var wave = Host.ReadWave( waves[_wave].Bank, waves[_wave].Wave );
		var bytes = new byte[wave.Samples.Length * 2];
		Buffer.BlockCopy( wave.Samples, 0, bytes, 0, bytes.Length );
		return SoundFile.FromPcm( Path, bytes, new SoundFile.PcmOptions { Channels = wave.Channels, Rate = (uint)wave.Rate, Bits = 16, Loop = _cue.Loops } );
	}
}

/// <summary>
/// All the sounds for game code to play them by: mount://rfg/sounds.txt. A line each, its parts with tabs between: the name, how many waves it picks
/// between, gain, pitch in cents, the metres it is heard in full at and not at all, how many at once (0: any), rank, 1 if it loops.
/// </summary>
public class SoundListLoader : ResourceLoader<GuerrillaMount>
{
	protected override object Load() => string.Join( '\n', Host.Sounds.Select( x => Line( x, Host.SoundOf( x ) ) ).Where( x => x is not null ) );

	static string Line( SoundCue cue, BankSound sound ) => sound is null ? null : string.Join( '\t', new[]
	{
		cue.Name, sound.Waves.Count.ToString(), Number( cue.Gain * MathF.Pow( 10, sound.Decibels / 20 ) ), Number( sound.Cents ), Number( cue.Min ), Number( cue.Max ),
		cue.MostAtOnce.ToString(), cue.Rank.ToString(), cue.Loops ? "1" : "0"
	} );

	static string Number( float value ) => value.ToString( "0.####", CultureInfo.InvariantCulture );
}
