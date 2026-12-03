using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Plays Guerrilla's sounds by their names, as loud, as far and as many at once as its own list says.</summary>
public static class GuerrillaSounds
{
	const float M = 39.37f;

	public sealed record Cue( string Name, int Waves, float Gain, float Cents, float Min, float Max, int MostAtOnce, int Rank, bool Loops );

	static Task<Dictionary<string, Cue>> s_cues;
	static readonly Dictionary<string, SoundFile> s_files = new();
	static readonly Dictionary<string, List<SoundHandle>> s_playing = new();

	/// <summary>The list, read once (see the mount's SoundListLoader).</summary>
	public static Task<Dictionary<string, Cue>> Cues() => s_cues ??= Read();

	static async Task<Dictionary<string, Cue>> Read()
	{
		var mount = await Sandbox.Mounting.Directory.Mount( "rfg" );
		var cues = new Dictionary<string, Cue>();
		if ( mount?.GetByPath( "mount://rfg/sounds.txt" ) is not { } loader || await loader.GetOrCreate() is not string list ) return cues;
		foreach ( var line in list.Split( '\n' ) )
		{
			var parts = line.Split( '\t' );
			if ( parts.Length < 9 ) continue;
			float F( int n ) => float.Parse( parts[n], CultureInfo.InvariantCulture );
			cues[parts[0]] = new Cue( parts[0], int.Parse( parts[1] ), F( 2 ), F( 3 ), F( 4 ), F( 5 ), int.Parse( parts[6] ), int.Parse( parts[7] ), parts[8] == "1" );
		}
		return cues;
	}

	/// <summary>Plays a sound at a place, or flat without one. Null if there is none of that name or too many of it play.</summary>
	public static async Task<SoundHandle> Play( string name, Vector3? place )
	{
		if ( !(await Cues()).TryGetValue( name.ToLowerInvariant(), out var cue ) ) return null;
		if ( !s_playing.TryGetValue( cue.Name, out var playing ) ) s_playing[cue.Name] = playing = new();
		playing.RemoveAll( x => !x.IsValid() || !x.IsPlaying );
		if ( cue.MostAtOnce > 0 && playing.Count >= cue.MostAtOnce ) return null;

		var path = $"mount://rfg/sounds/{cue.Name}.vsnd";
		if ( Game.Random.Int( 0, cue.Waves - 1 ) is > 0 and var wave ) path += $"/wave_{wave}.vsnd";
		if ( !s_files.TryGetValue( path, out var file ) || !file.IsValid() )
		{
			file = SoundFile.Load( path );
			if ( file is null || !await file.LoadAsync() ) return null;
			s_files[path] = file;
		}
		var handle = Sound.PlayFile( file, cue.Gain, MathF.Pow( 2, cue.Cents / 1200 ) );
		if ( !handle.IsValid() ) return null;
		if ( place is { } at )
		{
			handle.Position = at;
			handle.SpacialBlend = 1;
			handle.FalloffMode = SoundFalloffMode.Physical;
			handle.MinDistance = cue.Min * M;
			handle.Distance = cue.Max * M;
		}
		else handle.ListenLocal = true;
		playing.Add( handle );
		return handle;
	}

	/// <summary>"rfg_sound mov_male_jump" plays a sound five metres before the camera; without a name it stops them all.</summary>
	[ConCmd( "rfg_sound" )]
	public static void Try( string name = "" )
	{
		foreach ( var playing in s_playing.Values )
		{
			foreach ( var handle in playing )
				if ( handle.IsValid() ) handle.Stop();
			playing.Clear();
		}
		if ( name != "" ) _ = TryOne( name );
	}

	static async Task TryOne( string name )
	{
		var camera = Game.ActiveScene?.Camera;
		if ( !camera.IsValid() ) return;
		var handle = await Play( name, camera.WorldPosition + camera.WorldRotation.Forward * 5 * M );
		if ( handle is not null )
		{
			Log.Info( $"{name}: {handle.SoundFile?.Duration:0.0} s, volume {handle.Volume:0.00}" );
			return;
		}
		var like = (await Cues()).Keys.Where( x => x.Contains( name.ToLowerInvariant() ) ).Take( 30 );
		Log.Info( $"no sound plays as {name}; like it: {string.Join( ", ", like )}" );
	}
}
