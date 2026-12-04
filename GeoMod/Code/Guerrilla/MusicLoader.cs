namespace GeoMod.Guerrilla;

/// <summary>
/// All the scores for game code to play them by: mount://rfg/music.txt (<see cref="MusicScore.Listing"/>). The clips' cues are sounds (sounds/&lt;cue&gt;); which
/// score plays where and when is rfg_music.xtbl's (tables/rfg_music.xtbl).
/// </summary>
public class MusicListLoader : ResourceLoader<GuerrillaMount>
{
	protected override object Load()
	{
		var sounds = Host.Sounds.Select( x => x.Name ).ToHashSet();
		var scores = new List<MusicScore>();
		foreach ( var file in Host.FilesNamed( "", ".mtbl" ) ) scores.AddRange( MusicScore.Read( DataFiles.Text( Host.ReadFile( file ) ), file ) );
		return MusicScore.Listing( scores, sounds.Contains );
	}
}
