using System.Text.RegularExpressions;

namespace GeoMod.Guerrilla;

/// <summary>A clip of a score: a cue (a sound of foley.aud_pc's, in a mus_* bank) played in a state, and what may follow it.</summary>
public sealed class MusicClip
{
	public string Name { get; set; } = "";
	public string Cue { get; set; } = "";
	public string State { get; set; } = "";
	public string Tempo { get; set; } = "";
	public string Beats { get; set; } = "";
	public string Loop { get; set; } = "";
	/// <summary>The clips that may follow it, "weight:clip".</summary>
	public List<string> Next { get; } = new();
	/// <summary>The lulls it may go quiet with, "weight:clip".</summary>
	public List<string> Lulls { get; } = new();
	/// <summary>Anything else it has, "TAG=value".</summary>
	public List<string> Other { get; } = new();
}

/// <summary>A state of a score (ambience, awareness, light or heavy combat, ...): the clips it may start with, and those it starts with coming from another state.</summary>
public sealed class MusicState
{
	public string Name { get; set; } = "";
	public List<string> FirstClips { get; } = new();
	public List<(string From, List<string> Clips)> Transitions { get; } = new();
	public List<string> Other { get; } = new();
}

/// <summary>
/// One of Guerrilla's scores (a .mtbl, rfg_music.xtbl names which plays where and when): its states and its clips. XML, in capitals:
/// &lt;SCORE&gt; with NAME, FIRST_STATE, STATEs (NAME, FIRST_CLIPs, TRANSITIONs: FROM and CLIPs, EXIT_TRACKS) and CLIPs (NAME, TEMPO,
/// INTEGRAL_BEATS, CUE_NAME, STATE, LOOP, WEIGHTED and LULL_NAME as "weight:clip"). A clip's STATE and a transition's CLIP are names, not
/// elements, so the tags are read in order with what each is inside.
/// </summary>
public sealed class MusicScore
{
	public string Name { get; set; } = "";
	public string File { get; set; } = "";
	public string FirstState { get; set; } = "";
	public List<MusicState> States { get; } = new();
	public List<MusicClip> Clips { get; } = new();

	static readonly Regex s_tag = new( @"<(/?)([A-Za-z_]+)>([^<]*)" );

	public static List<MusicScore> Read( string text, string file )
	{
		var scores = new List<MusicScore>();
		var open = new List<string>();
		MusicScore score = null;
		MusicState state = null;
		MusicClip clip = null;
		(string From, List<string> Clips)? transition = null;
		var tags = s_tag.Matches( text ?? "" );
		for ( int i = 0; i < tags.Count; i++ )
		{
			var tag = tags[i];
			string name = tag.Groups[2].Value.ToUpperInvariant();
			if ( tag.Groups[1].Value == "/" )
			{
				if ( open.Count > 0 ) open.RemoveAt( open.Count - 1 );
				switch ( name )
				{
					case "SCORE": score = null; break;
					case "STATE" when state is not null && open.LastOrDefault() == "SCORE": state = null; break;
					case "CLIP" when clip is not null && open.LastOrDefault() == "SCORE": clip = null; break;
					case "TRANSITION" when transition is { } t:
						state?.Transitions.Add( t );
						transition = null;
						break;
				}
				continue;
			}
			// A value: the tag, its text, and its end right after
			string value = tag.Groups[3].Value.Trim();
			if ( i + 1 < tags.Count && tags[i + 1].Groups[1].Value == "/" && tags[i + 1].Groups[2].Value.ToUpperInvariant() == name && value.Length > 0 )
			{
				Value( open.LastOrDefault(), name, value );
				i++;
				continue;
			}
			string parent = open.LastOrDefault();
			open.Add( name );
			switch ( name )
			{
				case "SCORE":
					score = new MusicScore { File = file };
					scores.Add( score );
					break;
				case "STATE" when parent == "SCORE" && score is not null:
					state = new MusicState();
					score.States.Add( state );
					break;
				case "CLIP" when parent == "SCORE" && score is not null:
					clip = new MusicClip();
					score.Clips.Add( clip );
					break;
				case "TRANSITION":
					transition = ("", new List<string>());
					break;
			}
		}
		return scores;

		void Value( string parent, string name, string value )
		{
			switch ( parent )
			{
				case "SCORE" when score is not null:
					if ( name == "NAME" ) score.Name = value;
					else if ( name == "FIRST_STATE" ) score.FirstState = value;
					break;
				case "TRANSITION" when transition is { } t:
					if ( name == "FROM" ) transition = (value, t.Clips);
					else t.Clips.Add( value );
					break;
				case "STATE" when state is not null:
					if ( name == "NAME" ) state.Name = value;
					else if ( name == "FIRST_CLIP" ) state.FirstClips.Add( value );
					else state.Other.Add( $"{name}={value}" );
					break;
				case "CLIP" when clip is not null:
					switch ( name )
					{
						case "NAME": clip.Name = value; break;
						case "CUE_NAME": clip.Cue = value; break;
						case "STATE": clip.State = value; break;
						case "TEMPO": clip.Tempo = value; break;
						case "INTEGRAL_BEATS": clip.Beats = value; break;
						case "LOOP": clip.Loop = value; break;
						case "WEIGHTED": clip.Next.Add( value ); break;
						case "LULL_NAME": clip.Lulls.Add( value ); break;
						default: clip.Other.Add( $"{name}={value}" ); break;
					}
					break;
				default:
					// Inside something of a state or clip (EXIT_TRACKS, ...)
					if ( clip is not null ) clip.Other.Add( $"{parent}.{name}={value}" );
					else state?.Other.Add( $"{parent}.{name}={value}" );
					break;
			}
		}
	}

	/// <summary>
	/// Scores as lines with tabs between their parts:
	/// score, its name, its file, its first state;
	/// state, the score, its name, the clips it starts with (commas between), its transitions (FROM&gt;clip,clip; ...), anything else;
	/// clip, the score, its name, its state, its cue, 1 if there is such a sound (sounds/&lt;cue&gt;) else 0, tempo, beats, loop, what may follow, lulls, anything else.
	/// </summary>
	public static string Listing( IEnumerable<MusicScore> scores, Func<string, bool> isSound )
	{
		var lines = new List<string>();
		foreach ( var score in scores )
		{
			lines.Add( string.Join( '\t', "score", score.Name, score.File, score.FirstState ) );
			foreach ( var state in score.States )
				lines.Add( string.Join( '\t', "state", score.Name, state.Name, string.Join( ',', state.FirstClips ),
					string.Join( "; ", state.Transitions.Select( x => $"{x.From}>{string.Join( ',', x.Clips )}" ) ), string.Join( ' ', state.Other ) ) );
			foreach ( var clip in score.Clips )
				lines.Add( string.Join( '\t', "clip", score.Name, clip.Name, clip.State, clip.Cue.ToLowerInvariant(), isSound( clip.Cue.ToLowerInvariant() ) ? "1" : "0", clip.Tempo, clip.Beats, clip.Loop,
					string.Join( ',', clip.Next ), string.Join( ',', clip.Lulls ), string.Join( ' ', clip.Other ) ) );
		}
		return string.Join( '\n', lines );
	}
}
