using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>What animations a character has for a kind of weapon, and their clips (the mount's AnimationSets.Listing is the list).</summary>
public sealed class AnimationSet
{
	/// <summary>A clip of a blend.</summary>
	/// <param name="Time">How many seconds its share takes to change.</param>
	/// <param name="Points">Its share by the blend's input: in line between them, none beyond.</param>
	public sealed record Part( string Clip, float Time, List<(float At, float Share)> Points )
	{
		public float ShareAt( float input )
		{
			for ( int n = 0; n < Points.Count; n++ )
			{
				if ( Points[n].At == input ) return Points[n].Share;
				if ( Points[n].At < input ) continue;
				if ( n == 0 ) return 0;
				var (from, had) = Points[n - 1];
				return MathX.Lerp( had, Points[n].Share, (input - from) / (Points[n].At - from) );
			}
			return 0;
		}
	}

	/// <param name="Rate">How fast its input changes, a second.</param>
	public sealed record Blend( float Low, float High, float Rate, List<Part> Parts );

	/// <summary>One of what a character can do: it goes on and on (a state) or is done once over that (an action).</summary>
	public sealed record Entry( string Id, Blend Blend );

	readonly Dictionary<string, Entry> _states = new(), _actions = new();
	readonly Dictionary<string, (int Left, int Right)> _feet = new();
	readonly List<(string Clip, int Frame, bool Left)> _steps = new();
	readonly List<(string Clip, int Frame, string Sound, bool Loops)> _sounds = new();
	readonly Dictionary<string, ClipNotes> _notes = new();
	Dictionary<string, AnimationClip> _clips = new();
	string _path;

	/// <param name="model">The character's model.</param>
	/// <param name="group">The kind of weapon.</param>
	/// <param name="other">The model's animations for another kind, whose clips are shared.</param>
	public static async Task<AnimationSet> Load( string model, string group, AnimationSet other = null )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"{model}/{group}.set" ) is not { } loader || await loader.GetOrCreate() is not string list ) return null;
		var set = new AnimationSet { _path = model };
		if ( other is not null ) set._clips = other._clips;
		set.Read( list );
		return set;
	}

	void Read( string list )
	{
		static float F( string text ) => float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;
		var blends = new Dictionary<string, Blend>();
		var entries = new List<(bool State, string Id, string Of, bool Mirrored)>();
		Blend last = null;
		foreach ( var line in list.Split( '\n' ) )
		{
			var parts = line.Split( '\t' );
			if ( parts[0] is "state" or "action" ) entries.Add( (parts[0] == "state", parts[1], parts[2], parts[3] == "1") );
			else if ( parts[0] == "blend" ) blends[parts[1]] = last = new Blend( F( parts[2] ), F( parts[3] ), F( parts[4] ), new() );
			else if ( parts[0] == "part" ) last.Parts.Add( new Part( parts[1], F( parts[2] ), parts.Skip( 3 ).Select( x => x.Split( ':' ) ).Select( x => (F( x[0] ), F( x[1] )) ).ToList() ) );
			else if ( parts[0] == "feet" ) _feet[parts[1]] = (int.Parse( parts[2] ), int.Parse( parts[3] ));
			else if ( parts[0] == "step" ) _steps.Add( (parts[1], int.Parse( parts[2] ), parts[3] == "1") );
			else if ( parts[0] == "sound" ) _sounds.Add( (parts[1], int.Parse( parts[2] ), parts[3], parts[4] == "1") );
			else if ( parts.Length > 2 )
			{
				if ( !_notes.TryGetValue( parts[1], out var notes ) ) notes = new();
				if ( notes.Read( parts ) ) _notes[parts[1]] = notes;
			}
		}
		foreach ( var (state, id, of, mirrored) in entries )
		{
			// A clip is a blend of just that
			if ( !blends.TryGetValue( of, out var blend ) ) blend = new Blend( 0, 1, 0, new() { new Part( mirrored ? of + ".mirror" : of, 0, new() { (0, 1), (1, 1) } ) } );
			(state ? _states : _actions)[id] = new Entry( id, blend );
		}
	}

	public Entry State( string id ) => _states.GetValueOrDefault( id );
	public Entry Action( string id ) => _actions.GetValueOrDefault( id );

	/// <summary>A clip that is loaded, or null.</summary>
	public AnimationClip Clip( string name ) => _clips.GetValueOrDefault( name );

	static readonly ClipNotes s_none = new();

	/// <summary>What else there is to know of a clip.</summary>
	public ClipNotes Notes( string clip ) => _notes.GetValueOrDefault( clip.EndsWith( ".mirror" ) ? clip.Substring( 0, clip.Length - 7 ) : clip, s_none );

	/// <summary>Whether all of an entry's clips are loaded; if not, they are asked for, with those they can be instead.</summary>
	public bool Ready( Entry entry )
	{
		bool ready = true;
		foreach ( var part in entry.Blend.Parts )
		{
			ready &= Ready( part.Clip );
			foreach ( var other in Notes( part.Clip ).Variants.Values ) Ready( other );
		}
		return ready;
	}

	bool Ready( string name )
	{
		if ( !_clips.TryGetValue( name, out var clip ) ) _ = LoadClip( name );
		return clip is not null;
	}

	async Task LoadClip( string name )
	{
		_clips[name] = null;
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"{_path}/{name}.clip" ) is not { } loader || await loader.GetOrCreate() is not byte[] bytes )
		{
			Log.Warning( $"{_path}/{name}.clip didn't load" );
			return;
		}
		var clip = new AnimationClip( name, bytes );
		// The frames are at 30 a second, and what is played mirrored has the other foot
		var own = name.EndsWith( ".mirror" ) ? name.Substring( 0, name.Length - 7 ) : name;
		float At( int frame ) => (frame / 30f / clip.Length).Clamp( 0, 1 );
		foreach ( var step in _steps )
			if ( step.Clip == own ) clip.Steps.Add( (At( step.Frame ), step.Left == (own == name)) );
		foreach ( var sound in _sounds )
			if ( sound.Clip == own ) clip.Sounds.Add( (At( sound.Frame ), sound.Sound, sound.Loops) );
		if ( _feet.TryGetValue( name, out var feet ) )
		{
			if ( feet.Left >= 0 ) clip.LeftFoot = feet.Left / 30f / clip.Length;
			if ( feet.Right >= 0 ) clip.RightFoot = feet.Right / 30f / clip.Length;
		}
		_clips[name] = clip;
	}
}
