using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>The EDF's news kiosks: their screens, and now and then, near the player, music and a few pieces of news.</summary>
public sealed class Kiosks
{
	const float M = 39.37f;
	const float Reach = 50 * M;
	/// <summary>So many lines stay, however often they have been played.</summary>
	const int FewestLines = 5;

	readonly Dictionary<string, int> _plays = new();
	readonly HashSet<string> _played = new();
	readonly List<GuerrillaSound> _music = new();
	readonly List<EffectLists.Line> _known = new();
	GuerrillaSound _voice;
	EffectLists _lists;
	EffectHost _current;
	bool _active, _ending, _busy, _disposed;
	int _said, _most;
	/// <summary>The seconds until it starts, until its next line, and until its next screen.</summary>
	float _quiet = -1, _next, _screenIn;
	string _screen = "", _nextScreen;

	public override string ToString() => _active ? $"{_said} of {_most} lines, screen {_screen}" : $"quiet for {_quiet:0} s";

	public void Update( EffectLists lists, List<EffectHost> all, Scene scene )
	{
		if ( _lists != lists )
		{
			_lists = lists;
			_known.Clear();
			_known.AddRange( lists.Lines.Where( x => x.Known ) );
		}
		string screen = _active ? _screen : lists.Kiosk.GetValueOrDefault( "idle_screen", "" );
		foreach ( var kiosk in all )
			foreach ( var slot in kiosk.Slots ) Show( kiosk, slot, screen );

		var player = scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		var near = player.IsValid() ? all.FirstOrDefault( x => (x.Place.Position - player.WorldPosition).WithZ( 0 ).Length < Reach ) : null;
		if ( _busy ) return;
		if ( !_active ) Wait( near );
		else if ( _current is not null && !all.Contains( _current ) ) End( Delay( "kiosk_inactive_delay", 15000 ) );
		else Go( near );
	}

	float Delay( string name, float otherwise ) => _lists.KioskNumber( name, otherwise ) / 1000;

	void Show( EffectHost kiosk, EffectHost.Slot slot, string screen )
	{
		if ( slot.Dead || slot.Screen == screen && slot.Effect is not null || !_lists.Screens.TryGetValue( screen, out var its ) ) return;
		bool large = (slot.On.Flags & EffectLists.PointFlags.LargeScreen) != 0;
		if ( !large && (slot.On.Flags & EffectLists.PointFlags.SmallScreen) == 0 ) return;
		var effect = large ? its.Large : its.Small;
		if ( effect == "" || !_lists.Kinds.ContainsKey( effect ) ) return;
		slot.Screen = screen;
		kiosk.Run( slot, effect );
	}

	void Wait( EffectHost near )
	{
		float quiet = Delay( "kiosk_inactive_delay", 15000 );
		if ( _quiet < 0 ) _quiet = Game.Random.Float( quiet, quiet * 2 );
		_quiet -= Time.Delta;
		if ( _quiet > 0 ) return;
		_quiet = quiet;
		if ( near is null ) return;

		_active = true;
		_ending = false;
		_current = near;
		_said = 0;
		_most = Game.Random.Int( (int)_lists.KioskNumber( "kiosk_session_min_lines", 3 ), (int)_lists.KioskNumber( "kiosk_session_max_lines", 5 ) );
		_played.Clear();
		_screen = _lists.Kiosk.GetValueOrDefault( "active_screen", "" );
		_nextScreen = null;
		float loop = Delay( "kiosk_music_loop_delay", 2360 );
		_next = loop + Delay( "kiosk_line_delay", 1500 );
		_ = Music( "kiosk_music_stinger", 0 );
		_ = Music( "kiosk_music_loop", loop );
	}

	void Go( EffectHost near )
	{
		_next -= Time.Delta;
		if ( _nextScreen is not null && (_screenIn -= Time.Delta) <= 0 )
		{
			_screen = _nextScreen;
			_nextScreen = null;
		}
		if ( _next > 0 ) return;
		if ( _ending )
		{
			End( Delay( "kiosk_inactive_delay_long", 120000 ) );
			return;
		}
		var line = _said < _most && near is not null ? Pick() : null;
		if ( line is null ) _ = Close();
		else _ = Say( line );
	}

	/// <summary>One of those played least that hasn't been this time.</summary>
	EffectLists.Line Pick()
	{
		var left = _known.Where( x => !_played.Contains( x.Name ) ).ToList();
		if ( left.Count == 0 ) return null;
		int least = left.Min( x => _plays.GetValueOrDefault( x.Name ) );
		left = left.Where( x => _plays.GetValueOrDefault( x.Name ) == least ).ToList();
		return Game.Random.FromList( left );
	}

	async Task Say( EffectLists.Line line )
	{
		_busy = true;
		_voice = await GuerrillaSounds.Play( line.Name, _current.Place.Position );
		_busy = false;
		if ( _disposed ) _voice?.Stop();
		if ( !_active || _disposed ) return;
		if ( _voice is null )
		{
			End( Delay( "kiosk_inactive_delay", 15000 ) );
			return;
		}
		_next = Length( _voice, 10 ) + Delay( "kiosk_line_delay", 1500 );
		_said++;
		_played.Add( line.Name );
		int plays = _plays[line.Name] = _plays.GetValueOrDefault( line.Name ) + 1;
		_screen = _lists.Kiosk.GetValueOrDefault( "active_screen", "" );
		if ( line.Screen != "" ) (_nextScreen, _screenIn) = (line.Screen, line.Wait);
		if ( plays >= line.Plays && _known.Count > FewestLines ) _known.Remove( line );
	}

	/// <summary>The station's name and the music's end.</summary>
	async Task Close()
	{
		_busy = true;
		_ending = true;
		foreach ( var music in _music ) music.Stop();
		_music.Clear();
		_voice = await GuerrillaSounds.Play( _lists.Kiosk.GetValueOrDefault( "kiosk_station_id" ), _current.Place.Position );
		float outro = _disposed ? 0 : await Music( "kiosk_music_out", Length( _voice, 0 ) );
		if ( _disposed ) _voice?.Stop();
		_next = outro;
		_busy = false;
	}

	/// <summary>Returns how long it is, in seconds.</summary>
	async Task<float> Music( string name, float after )
	{
		// Waited for here, so that one that has ended by then doesn't start
		var session = _current;
		float length = 0;
		if ( after > 0 ) await GameTask.DelaySeconds( after );
		if ( !_active || _disposed || _current != session || name == "kiosk_music_loop" && _ending ) return 0;
		if ( await GuerrillaSounds.Play( _lists.Kiosk.GetValueOrDefault( name ), session.Place.Position ) is { } sound )
		{
			_music.Add( sound );
			length = Length( sound, 0 );
			if ( !_active || _disposed ) sound.Stop();
		}
		return length;
	}

	static float Length( GuerrillaSound sound, float otherwise ) => sound?.Handle.SoundFile is { } file ? file.Duration : otherwise;

	void End( float quiet )
	{
		_active = false;
		_quiet = quiet;
		_nextScreen = null;
		_current = null;
		_voice?.Stop();
		foreach ( var music in _music ) music.Stop();
		_music.Clear();
	}

	public void Dispose()
	{
		_disposed = true;
		_active = false;
	}
}
