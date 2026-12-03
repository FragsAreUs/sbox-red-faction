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
/// between, gain, pitch in cents, the metres it is heard in full at and not at all, how many at once (0: any), rank, 1 if it loops, how often it is
/// skipped, flags and group (SoundCue's). Other lines start with what they are:
///   group, its number, then SoundGroup's in their order; pair, a sound of the player's own and the one the others make for it;
///   far, a sound and the one played for it from that one's nearest distance on; setting, a name of foley_settings.xtbl's and its number;
///   loop, the name of one that goes on until it is stopped (foley_alr.xtbl), what it starts with, goes on with and ends with, those three for far away,
///     how many shots its loop has, the milliseconds between them, 1 if it is placed
/// </summary>
public class SoundListLoader : ResourceLoader<GuerrillaMount>
{
	/// <summary>The settings game code needs, all but the groups' and the distances'.</summary>
	static readonly string[] s_settings =
	{
		"speed_of_sound", "DopplerScale", "FrontAngle", "MinimumVolume", "Reverb_Minimum_Distance", "Reverb_Maximum_Distance", "Reverb_Maximum_Effect", "volume_factor",
		"max_vol_occlusion", "minimum_reverb_fov", "maximum_wind_fov", "maximum_wind_lowpass", "Duck_volume", "Duck_fade_time", "distance_lpf_min"
	};

	static readonly string[] s_loop = { "Name", "Near_Attack", "Near_Loop", "Near_Release", "Far_Attack", "Far_Loop", "Far_Release", "Num_Shots", "Repeat_Rate" };

	protected override object Load()
	{
		var lines = new List<string>();
		foreach ( var cue in Host.Sounds )
			if ( Line( cue, Host.SoundOf( cue ) ) is { } line ) lines.Add( line );
		for ( int n = 0; n < Host.SoundGroups.Count; n++ )
		{
			var group = Host.SoundGroups[n];
			lines.Add( string.Join( '\t', "group", n, group.MostAtOnce, group.Straight ? 1 : 0, group.Volume, group.Placed ? 1 : 0, Number( group.ConeAngle ), Number( group.ConeLeast ) ) );
		}
		foreach ( var pair in Table.Elements( Table.First( Table.Rows( Host.TableText( "game_audio.xtbl" ) ), "two_d_three_d" ), "Entry" ) )
			lines.Add( $"pair\t{Table.First( pair, "Two" )}\t{Table.First( pair, "Three" )}".ToLowerInvariant() );
		var settings = Table.Rows( Host.TableText( "foley_settings.xtbl" ) );
		foreach ( var name in s_settings )
			if ( Table.First( settings, name ) is { Length: > 0 } value ) lines.Add( $"setting\t{name}\t{value}" );
		foreach ( var far in Table.Elements( Table.First( settings, "FarVariants" ), "NearFarVariants" ) )
			lines.Add( $"far\t{Table.First( far, "NearFoley" )}\t{Table.First( far, "FarFoley" )}".ToLowerInvariant() );
		foreach ( var loop in Table.Elements( Table.Rows( Host.TableText( "foley_alr.xtbl" ) ), "Attack_Loop_Release" ) )
			lines.Add( $"loop\t{string.Join( '\t', s_loop.Select( x => Table.First( loop, x ) ) )}\t{(Table.First( loop, "IS_3D" ).ToLowerInvariant() == "true" ? 1 : 0)}".ToLowerInvariant() );
		return string.Join( '\n', lines );
	}

	static string Line( SoundCue cue, BankSound sound ) => sound is null ? null : string.Join( '\t', new[]
	{
		cue.Name, sound.Waves.Count.ToString(), Number( cue.Gain * MathF.Pow( 10, sound.Decibels / 20 ) ), Number( sound.Cents ), Number( cue.Min ), Number( cue.Max ),
		cue.MostAtOnce.ToString(), cue.Rank.ToString(), cue.Loops ? "1" : "0", cue.Skips.ToString(), cue.Flags.ToString(), cue.Group.ToString()
	} );

	static string Number( float value ) => value.ToString( "0.####", CultureInfo.InvariantCulture );
}
