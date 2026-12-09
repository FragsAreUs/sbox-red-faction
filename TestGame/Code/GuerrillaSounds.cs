using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Plays Guerrilla's sounds by their names, as loud, as far and as many at once as its own lists say.</summary>
public static class GuerrillaSounds
{
	const float M = 39.37f;

	/// <param name="Skips">How often it isn't played when it is asked for, in hundredths.</param>
	/// <param name="Flat">Whether it is never placed.</param>
	/// <param name="Open">Whether nothing in the way makes it quieter.</param>
	public sealed record Cue( string Name, int Waves, float Gain, float Cents, float Min, float Max, int MostAtOnce, int Rank, bool Loops, int Skips, bool Flat, bool Open, int Group )
	{
		/// <summary>The wave it played last.</summary>
		public int Last { get; set; } = -1;
		public bool Skipped { get; set; }
	}

	/// <param name="Straight">Whether its sounds get quieter in a straight line with the distance, not faster at first.</param>
	/// <param name="Volume">Which of Volumes.</param>
	/// <param name="Placed">Whether distance and surroundings change them.</param>
	public sealed record Group( int MostAtOnce, bool Straight, int Volume, bool Placed );

	/// <summary>One that goes on until it is stopped: what it starts, goes on and ends with, near by and far away.</summary>
	/// <param name="Shots">How many shots its loop has: it goes on from any of them.</param>
	/// <param name="Between">The seconds between them.</param>
	public sealed record Loop( string Attack, string Goes, string Release, string FarAttack, string FarGoes, string FarRelease, int Shots, float Between, bool Placed );

	sealed class Lists
	{
		public readonly Dictionary<string, Loop> Loops = new();
		public readonly Dictionary<string, string> Far = new();
		public readonly Dictionary<string, Cue> Cues = new();
		public readonly Dictionary<int, Group> Groups = new();
		/// <summary>What a sound of the player's own is when others make it, and the other way.</summary>
		public readonly Dictionary<string, string> Placed = new(), Own = new();
		public readonly Dictionary<string, float> Settings = new();
	}

	static Task<Lists> s_lists;
	static Lists s_known = new();
	static readonly Dictionary<string, SoundFile> s_files = new();

	/// <summary>All that plays.</summary>
	public static List<GuerrillaSound> Playing { get; } = new();

	/// <summary>The player's volumes: surroundings, music, voices, the radio, effects, the menus.</summary>
	public static float[] Volumes { get; } = { 1, 1, 1, 1, 1, 1 };

	/// <summary>One of foley_settings.xtbl's.</summary>
	public static float Setting( string name, float otherwise ) => s_known.Settings.GetValueOrDefault( name, otherwise );

	/// <summary>Stops them all and reads the lists again: they are another edition's.</summary>
	public static void Forget()
	{
		StopAll();
		s_lists = null;
		s_voices = null;
		s_known = new();
		s_files.Clear();
	}

	public static void StopAll()
	{
		foreach ( var sound in Playing ) sound.Handle.Stop();
		Playing.Clear();
	}

	/// <summary>The list, read once (see the mount's SoundListLoader).</summary>
	public static async Task<Dictionary<string, Cue>> Cues() => (await (s_lists ??= Read())).Cues;

	/// <summary>One that goes on until it is stopped, or null (see GuerrillaLoop).</summary>
	public static async Task<Loop> LoopOf( string name ) => (await (s_lists ??= Read())).Loops.GetValueOrDefault( name.ToLowerInvariant() );

	/// <summary>The one a sound is part of. Without any, just that sound for as long as it goes on.</summary>
	public static async Task<Loop> LoopWith( string sound )
	{
		var lists = await (s_lists ??= Read());
		sound = sound.ToLowerInvariant();
		return lists.Loops.Values.FirstOrDefault( x => x.Attack == sound || x.Goes == sound ) ?? (lists.Cues.ContainsKey( sound ) ? new Loop( "", sound, "", "", "", "", 0, 0, true ) : null);
	}

	static async Task<Lists> Read()
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		var lists = new Lists();
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/sounds.txt" ) is not { } loader || await loader.GetOrCreate() is not string text ) return lists;
		foreach ( var line in text.Split( '\n' ) )
		{
			var parts = line.Split( '\t' );
			float F( int n ) => float.TryParse( parts[n], NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;
			int I( int n ) => int.Parse( parts[n] );
			if ( parts[0] == "group" ) lists.Groups[I( 1 )] = new Group( I( 2 ), I( 3 ) == 1, I( 4 ), I( 5 ) == 1 );
			else if ( parts[0] == "pair" )
			{
				lists.Placed.TryAdd( parts[1], parts[2] );
				lists.Own.TryAdd( parts[2], parts[1] );
			}
			else if ( parts[0] == "far" ) lists.Far.TryAdd( parts[1], parts[2] );
			else if ( parts[0] == "loop" ) lists.Loops.TryAdd( parts[1], new Loop( parts[2], parts[3], parts[4], parts[5], parts[6], parts[7], (int)F( 8 ), F( 9 ) / 1000, I( 10 ) == 1 ) );
			else if ( parts[0] == "setting" ) lists.Settings[parts[1]] = F( 2 );
			else if ( parts.Length >= 12 )
				lists.Cues[parts[0]] = new Cue( parts[0], I( 1 ), F( 2 ), F( 3 ), F( 4 ), F( 5 ), I( 6 ), I( 7 ), I( 8 ) == 1, I( 9 ), (I( 10 ) & 1) != 0, (I( 10 ) & 2) != 0, I( 11 ) );
		}
		return s_known = lists;
	}

	static readonly Group s_noGroup = new( 255, false, 4, true );

	/// <summary>Plays a sound at a place, or flat without one. Null if there is none of that name, it is too far away or too many of it play.</summary>
	/// <param name="follow">What it moves with.</param>
	/// <param name="own">Whether the player himself makes it: it is played flat, and may be another for it.</param>
	/// <param name="volume">How loud, times what the lists say.</param>
	/// <param name="after">In how many seconds.</param>
	/// <param name="from">From how many seconds into it.</param>
	/// <param name="rises">The metres it is loudest at, from nothing at its nearest; 0 for none.</param>
	public static async Task<GuerrillaSound> Play( string name, Vector3? place, GameObject follow = null, bool own = false, float volume = 1, float after = 0, float from = 0, float rises = 0 )
	{
		if ( string.IsNullOrEmpty( name ) ) return null;
		var lists = await (s_lists ??= Read());
		name = name.ToLowerInvariant();
		name = (own ? lists.Own : lists.Placed).GetValueOrDefault( name, name );
		if ( !lists.Cues.TryGetValue( name, out var cue ) ) return null;
		var group = lists.Groups.GetValueOrDefault( cue.Group, s_noGroup );
		if ( own || cue.Flat ) place = null;

		float away = place is { } there ? there.Distance( SoundSystem.Ear ) / M : 0;
		// From some way off it is another
		if ( place is not null && lists.Far.TryGetValue( name, out var far ) && lists.Cues.TryGetValue( far, out var other ) && other.Min > 0 && away > other.Min )
		{
			cue = other;
			group = lists.Groups.GetValueOrDefault( cue.Group, s_noGroup );
		}
		if ( place is not null && cue.Max > 0 && away > cue.Max ) return null;
		Playing.RemoveAll( x => x.Over );
		if ( cue.MostAtOnce > 0 && Playing.Count( x => x.Cue == cue ) >= cue.MostAtOnce ) return null;
		if ( group.MostAtOnce < 255 && Playing.Count( x => x.Cue.Group == cue.Group ) >= group.MostAtOnce ) return null;
		if ( cue.Skips > 0 && Game.Random.Int( 0, 99 ) < cue.Skips )
		{
			cue.Skipped = !cue.Skipped;
			if ( cue.Skipped ) return null;
		}

		// Any but the last
		int wave = 0;
		if ( cue.Waves > 1 )
		{
			wave = Game.Random.Int( 0, cue.Waves - 1 - (cue.Last >= 0 ? 1 : 0) );
			if ( cue.Last >= 0 && wave >= cue.Last ) wave++;
		}
		cue.Last = wave;
		var path = $"mount://{Edition.Ident}/sounds/{cue.Name}.vsnd";
		if ( wave > 0 ) path += $"/wave_{wave}.vsnd";
		return await Start( cue, group, path, place, follow, volume, after, from, rises, away );
	}

	static async Task<GuerrillaSound> Start( Cue cue, Group group, string path, Vector3? place, GameObject follow, float volume, float after, float from, float rises, float away )
	{
		if ( !s_files.TryGetValue( path, out var file ) || !file.IsValid() )
		{
			file = SoundFile.Load( path );
			if ( file is null || !await file.LoadAsync() ) return null;
			s_files[path] = file;
		}

		// It takes the sound a while to get here
		float late = away / Setting( "speed_of_sound", 343.5f ) + after;
		if ( late > 0.02f ) await GameTask.DelaySeconds( late );
		if ( !Game.IsPlaying ) return null;
		// What it would follow went while it was loaded or on its way
		if ( cue.Loops && follow is not null && !follow.IsValid() ) return null;

		var sound = new GuerrillaSound { Cue = cue, Group = group, Follow = follow, Place = follow.IsValid() && place is not null ? follow.WorldPosition : place, Volume = volume, Rises = rises };
		sound.Update( 0 );
		var handle = Sound.PlayFile( file, sound.Level, MathF.Pow( 2, cue.Cents / 1200 ) );
		if ( !handle.IsValid() ) return null;
		sound.Handle = handle;
		if ( from > 0 ) handle.Time = from;
		// Distance, what is in the way and the surroundings are Guerrilla's own here
		handle.DistanceAttenuation = false;
		handle.OcclusionEnabled = false;
		handle.ReverbEnabled = false;
		if ( sound.Place is { } at )
		{
			handle.Position = at;
			handle.SpacialBlend = 1;
			handle.Distance = MathF.Max( cue.Max, 1 ) * M;
		}
		else
		{
			handle.ListenLocal = true;
			handle.SpacialBlend = 0;
		}
		Playing.Add( sound );
		return sound;
	}

	static Task<Dictionary<string, List<(string Name, Cue Cue)>>> s_voices;

	/// <summary>
	/// Says one of a persona's lines (rfg_voice_lines.xtbl's, as voc_pain), one of the ways it has at random, at a place and following something.
	/// Null if it has none. The mount's voices.txt lists them: persona, the way's name (the line, then _2, _3 for the others), its gain, distances and group.
	/// </summary>
	public static async Task<GuerrillaSound> Say( string persona, string line, Vector3 place, GameObject follow = null )
	{
		if ( string.IsNullOrEmpty( persona ) || string.IsNullOrEmpty( line ) ) return null;
		var voices = await (s_voices ??= ReadVoices());
		if ( !voices.TryGetValue( $"{persona}/{line}".ToLowerInvariant(), out var ways ) || ways.Count == 0 ) return null;
		var (name, cue) = ways[Game.Random.Int( 0, ways.Count - 1 )];
		var lists = await (s_lists ??= Read());
		float away = place.Distance( SoundSystem.Ear ) / M;
		if ( cue.Max > 0 && away > cue.Max ) return null;
		return await Start( cue, lists.Groups.GetValueOrDefault( cue.Group, s_noGroup ), $"mount://{Edition.Ident}/voices/{persona}/{name}.vsnd", place, follow, 1, 0, 0, 0, away );
	}

	static async Task<Dictionary<string, List<(string Name, Cue Cue)>>> ReadVoices()
	{
		var voices = new Dictionary<string, List<(string, Cue)>>();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/voices.txt" ) is not { } loader || await loader.GetOrCreate() is not string text ) return voices;
		var all = new List<(string Persona, string Name, Cue Cue)>();
		foreach ( var line in text.Split( '\n' ) )
		{
			var parts = line.TrimEnd( '\r' ).Split( '\t' );
			if ( parts.Length < 6 ) continue;
			float F( int n ) => float.TryParse( parts[n], NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;
			all.Add( (parts[0], parts[1], new Cue( parts[1], 1, F( 2 ), 0, F( 3 ), F( 4 ), 0, 0, false, 0, false, false, (int)F( 5 ) )) );
		}
		var names = all.Select( x => $"{x.Persona}/{x.Name}" ).ToHashSet();
		foreach ( var (persona, name, cue) in all )
		{
			// The other ways of a line are it with _2, _3, ...
			var key = $"{persona}/{name}";
			int under = name.LastIndexOf( '_' );
			if ( under > 0 && int.TryParse( name.AsSpan( under + 1 ), out int n ) && n > 1 && names.Contains( $"{persona}/{name[..under]}" ) ) key = $"{persona}/{name[..under]}";
			if ( !voices.TryGetValue( key, out var ways ) ) voices[key] = ways = new();
			ways.Add( (name, cue) );
		}
		return voices;
	}

	/// <summary>"rfg_sound mov_male_jump" plays a sound five metres before the camera; without a name it stops them all.</summary>
	[ConCmd( "rfg_sound" )]
	public static void Try( string name = "" )
	{
		StopAll();
		if ( name != "" ) _ = TryOne( name );
	}

	static async Task TryOne( string name )
	{
		var camera = Game.ActiveScene?.Camera;
		if ( !camera.IsValid() ) return;
		var sound = await Play( name, camera.WorldPosition + camera.WorldRotation.Forward * 5 * M );
		if ( sound is not null )
		{
			Log.Info( $"{name}: {sound.Handle.SoundFile?.Duration:0.0} s, volume {sound.Level:0.00}, {(sound.Place is null ? "flat" : $"from {sound.Cue.Min:0} to {sound.Cue.Max:0} m")}" );
			return;
		}
		var like = (await Cues()).Keys.Where( x => x.Contains( name.ToLowerInvariant() ) ).Take( 30 );
		Log.Info( $"no sound plays as {name}; like it: {string.Join( ", ", like )}" );
	}
}
