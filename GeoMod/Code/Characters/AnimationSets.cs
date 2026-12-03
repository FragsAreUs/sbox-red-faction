using System.Globalization;
using System.Text.RegularExpressions;
using GeoMod.Formats;

namespace GeoMod.Characters;

/// <summary>
/// The games' tables of animation sets. A set (npc_table.xtbl, legion_heavy.xtbl, ...) has groups, a group for each kind of weapon and "Default", and
/// a group the file of each state (what a character is doing: those go on and on) and each action (what it does once). What a set doesn't have,
/// the set it comes from has.
/// </summary>
public sealed class AnimationSets
{
	/// <summary>A clip of a character's.</summary>
	/// <param name="Name">What it is called.</param>
	/// <param name="File">Its file.</param>
	/// <param name="Loops">Whether it goes on and on.</param>
	/// <param name="Mirrored">Whether left and right change places.</param>
	/// <param name="Under">The file of the clip for the bones this one leaves alone: how the character stands.</param>
	public sealed record Clip( string Name, string File, bool Loops, bool Mirrored, string Under );

	/// <summary>An entry of a set's.</summary>
	sealed record Entry( string Group, string Id, string File, bool IsState, bool Mirrored );

	sealed record Set( string Parent, List<Entry> Entries );

	/// <summary>
	/// The clips a character gets, of the hundreds its set can have: a name and the states or actions it can be, the first of them that the set has.
	/// The names are the same for every character, so that what moves one moves the others; with a rifle they start with "rifle".
	/// </summary>
	static readonly (string Name, string[] Ids)[] s_wanted =
	{
		("stand", new[] { "stand" }),
		("stand ready", new[] { "stand ready", "stand aim" }),
		("walk", new[] { "walk", "walk forward", "walk ready" }),
		("walk back", new[] { "walk back", "walk ready back", "walk back left" }),
		("walk left", new[] { "walk left", "walk ready left" }),
		("walk right", new[] { "walk right", "walk ready right" }),
		("run", new[] { "run", "run forward", "run ready" }),
		("run back", new[] { "run back", "run ready back", "run back left" }),
		("run left", new[] { "run left", "run ready left" }),
		("run right", new[] { "run right", "run ready right" }),
		("sprint", new[] { "sprint", "sprint forward" }),
		("crouch", new[] { "crouch" }),
		("crouch walk", new[] { "crouch walk" }),
		("cower", new[] { "cower stand", "cower crouch" }),
		("sit", new[] { "sitting" }),
		("talk", new[] { "talk" }),
		("mine", new[] { "ambient mining a" }),
		("fall", new[] { "calm fall state", "fall state" }),
		("panic", new[] { "run panicked" }),
		("turn left", new[] { "stand shuffle left", "stand ready shuffle left" }),
		("turn right", new[] { "stand shuffle right", "stand ready shuffle right" }),
		("jump", new[] { "jump start", "stand jump start", "jump" }),
		("land", new[] { "land normal", "land" }),
		("melee", new[] { "melee", "stand melee", "stand melee 1" }),
		("melee 2", new[] { "melee2", "melee move", "run melee 1" }),
		("fire", new[] { "stand fire", "fire" }),
		("reload", new[] { "reload" }),
		("taunt", new[] { "taunt", "aggro" }),
		("idle", new[] { "idle a" }),
		("idle 2", new[] { "idle b" }),
		("knocked down", new[] { "explosion knockdown backwards" }),
		("get up", new[] { "back getup" }),
		("get up from front", new[] { "fwd getup" }),
		("death", new[] { "death", "death body back", "death torso back" }),
		("death front", new[] { "death torso front", "death body front" }),
		("death back", new[] { "death torso back", "death body back" }),
		("death left", new[] { "death torso left" }),
		("death right", new[] { "death torso right" }),
		("death head", new[] { "death headshot back", "death head back" }),
		("death fire", new[] { "death fire" }),
	};

	/// <summary>What a set with none of the wanted ones gives: that many of those it has.</summary>
	const int Otherwise = 8;

	/// <summary>A dodge that stands where the player's deaths would be: the game has none.</summary>
	const string NoDeath = "pc_hmr_dge_l";

	/// <summary>In the names of clips of Guerrilla's that move only a face.</summary>
	const string FaceOnly = "_fcl_";

	readonly Func<string, string> _read;
	readonly (string Group, string Start)[] _groups;
	readonly Dictionary<string, Set> _sets = new();
	readonly Dictionary<string, string> _blends = new();
	readonly Dictionary<string, string> _parents = new();

	/// <param name="read">A table's text by its file name, or null.</param>
	/// <param name="groups">The groups read, with what their clips' names start with. Those with the same start are as one.</param>
	public AnimationSets( Func<string, string> read, params (string Group, string Start)[] groups )
	{
		_read = read;
		_groups = groups;
		foreach ( var blend in Table.Elements( Table.Rows( read( "anim_blend_trees.xtbl" ) ), "Blend_trees" ) )
			_blends.TryAdd( Table.First( blend, "Name" ).ToLowerInvariant(), blend );
		foreach ( var one in Table.Elements( Table.Rows( read( "anim_groups.xtbl" ) ), "Anim_Group" ) )
			_parents.TryAdd( Table.First( one, "Name" ).ToLowerInvariant(), Table.First( one, "Parent" ).ToLowerInvariant() );
	}

	/// <summary>A group and those it comes from, "default" last.</summary>
	List<string> Groups( string group )
	{
		var groups = new List<string>();
		for ( group = group.ToLowerInvariant(); group.Length > 0 && group != "default" && !groups.Contains( group ); group = _parents.GetValueOrDefault( group, "" ) ) groups.Add( group );
		groups.Add( "default" );
		return groups;
	}

	/// <summary>The clips of a set of animations, "stand" first if it has that. Empty if there is no such set.</summary>
	/// <param name="name">The set's file.</param>
	/// <param name="exists">Whether the game has an animation's file.</param>
	public List<Clip> Clips( string name, Func<string, bool> exists )
	{
		var entries = new List<Entry>();
		foreach ( var entry in Entries( name ) )
		{
			var file = exists( entry.File ) ? entry.File : Blended( entry );
			if ( file is not null && exists( file ) ) entries.Add( entry with { File = file } );
		}

		var clips = new List<Clip>();
		foreach ( var start in _groups.Select( x => x.Start ).Distinct() )
		{
			Entry Named( string id ) => entries.FirstOrDefault( x => x.Id == id && _groups.Any( y => y.Group == x.Group && y.Start == start ) );
			foreach ( var (own, ids) in s_wanted )
			{
				if ( ids.Select( Named ).FirstOrDefault( x => x is not null ) is not { } entry ) continue;
				// The same with a rifle as without one, or only with one: then it is what it is called without
				var plain = clips.FirstOrDefault( x => x.Name == own );
				if ( plain?.File == entry.File && plain.Mirrored == entry.Mirrored ) continue;
				clips.Add( new Clip( plain is null ? own : start + own, entry.File, entry.IsState, entry.Mirrored, Named( "stand" )?.File ?? clips.FirstOrDefault()?.File ?? entry.File ) );
			}
		}
		if ( clips.Count > 0 ) return clips;

		foreach ( var entry in entries )
			if ( clips.Count < Otherwise && clips.All( x => x.File != entry.File ) )
				clips.Add( new Clip( Table.WithoutEnding( entry.File ), entry.File, entry.IsState, entry.Mirrored, entry.File ) );
		return clips;
	}

	/// <summary>A set's own entries, then those of the sets it comes from.</summary>
	List<Entry> Entries( string name )
	{
		var sets = new List<Set>();
		var entries = new List<Entry>();
		for ( var set = Find( name ); set is not null && !sets.Contains( set ); set = set.Parent.Length > 0 ? Find( set.Parent + ".xtbl" ) : null )
		{
			sets.Add( set );
			entries.AddRange( set.Entries );
		}
		return entries;
	}

	/// <summary>
	/// What a set has for a kind of weapon, where it has nothing for that for the kind that comes from, for game code to blend by; empty if it has nothing. A line each,
	/// its parts with tabs between:
	///   state or action, its name, its clip or blend, 1 if left and right change places
	///   blend, its name, its input's low and high, how fast that changes a second; then for each clip of it
	///   part, the clip, how many seconds its share takes to change, and the points of the input:share curve
	///   feet, a clip, the frames (at 30 a second) the left foot and the right first come down; -1: never
	///   step, a clip, the frame a foot comes down (each time of each), 1 for the left one
	///   sound, a clip, the frame it starts, the sound, 1 if it goes on until the clip is over
	/// and what else there is to know of a clip, all names in lower case and frames at 30 a second:
	///   flag, the clip, additive or no_spinebending or zero_input ...
	///   trigger, the clip, its name, its frame: impact start, release movement, reload give ammo ...
	///   ik, the clip, 1 if a hand is to hold on from then or 0 if not, left hand or right hand, the frame, how much of that a second (0: at once)
	///   prop, the clip, the frame, create or move or delete, whose (item: the weapon's; self), what (clip, ammo), to whom (self, item, world), mainhand or
	///   offhand or the place's name
	///   variant, the clip, when it is another instead (forward, air ...), that clip
	/// </summary>
	public string Listing( string name, string group, Func<string, bool> exists )
	{
		var lines = new List<string>();
		var known = new HashSet<string>();
		var clips = new List<string>();
		var entries = Entries( name );
		foreach ( var from in Groups( group ) )
			foreach ( var entry in entries )
			{
				var file = Table.WithoutEnding( entry.File );
				bool clip = exists( entry.File );
				var kind = entry.IsState ? "state" : "action";
				if ( entry.Group != from || !clip && !_blends.ContainsKey( file ) || !known.Add( kind + entry.Id ) ) continue;
				lines.Add( string.Join( '\t', kind, entry.Id, file, entry.Mirrored ? 1 : 0 ) );
				if ( clip )
				{
					clips.Add( file );
					continue;
				}
				if ( !known.Add( file ) ) continue;
				var blend = _blends[file];
				lines.Add( string.Join( '\t', "blend", file, Table.First( blend, "Control_input_low" ), Table.First( blend, "Control_input_high" ), Table.First( blend, "Ramp_speed" ) ) );
				foreach ( var state in Table.Elements( blend, "State" ) )
				{
					var part = Table.WithoutEnding( Table.First( state, "Filename" ) );
					if ( !exists( part + ".anim_pc" ) ) continue;
					clips.Add( part );
					var points = Table.Elements( state, "Control_point" ).Select( x => $"{Table.First( x, "Range" )}:{Table.First( x, "Value" )}" );
					lines.Add( $"part\t{part}\t{Table.First( state, "Blend_time" )}\t{string.Join( '\t', points )}" );
				}
			}
		foreach ( var clip in clips.Distinct() ) AddTiming( lines, clip );
		AddDetails( lines, clips, exists );
		return string.Join( '\n', lines );
	}

	/// <summary>The clips' own lines, and those of the clips they can be instead.</summary>
	void AddDetails( List<string> lines, List<string> clips, Func<string, bool> exists )
	{
		if ( _details is null )
		{
			_details = new();
			foreach ( var file in Table.Elements( Table.Rows( _read( "anim_files.xtbl" ) ), "Anim_file" ) )
				_details.TryAdd( Table.WithoutEnding( Table.First( file, "Filename" ) ), file );
		}
		var known = new HashSet<string>( clips );
		for ( var left = new List<string>( known ); left.Count > 0; )
		{
			var clip = left[^1];
			left.RemoveAt( left.Count - 1 );
			if ( !_details.TryGetValue( clip, out var file ) ) continue;
			void Add( string kind, params string[] parts ) => lines.Add( $"{kind}\t{clip}\t{string.Join( '\t', parts ).ToLowerInvariant()}" );
			foreach ( var flag in Table.Elements( Table.First( file, "Flags" ), "Flag" ) ) Add( "flag", flag );
			foreach ( var x in Table.Elements( file, "Trigger" ) ) Add( "trigger", Table.First( x, "Name" ), Table.First( x, "Frame" ) );
			foreach ( var x in Table.Elements( file, "IK" ) )
				Add( "ik", Table.First( x, "Enable" ).ToLowerInvariant() == "true" ? "1" : "0", Table.First( x, "Location" ), Table.First( x, "Frame" ), Table.First( x, "Blend" ) );
			foreach ( var x in Table.Elements( Table.First( file, "Props" ), "Prop" ) )
			{
				string place = Table.First( x, "Dest_Tag" ), named = Table.First( x, "Dest_Tag_Name" );
				Add( "prop", Table.First( x, "Frame" ), Table.First( x, "Action" ), Table.First( x, "Owner" ), Table.First( x, "Type" ), Table.First( x, "Dest_Owner" ), named.Length > 0 ? named : place );
			}
			foreach ( var x in Table.Elements( file, "Variant" ) )
			{
				var other = Table.WithoutEnding( Table.First( x, "File" ) );
				if ( !exists( other + ".anim_pc" ) ) continue;
				Add( "variant", Table.First( x, "Anim_Tag" ), other );
				if ( !known.Add( other ) ) continue;
				left.Add( other );
				AddTiming( lines, other );
			}
		}
	}

	/// <summary>The clips' rows in anim_files.xtbl.</summary>
	Dictionary<string, string> _details;

	/// <summary>When a clip's feet come down, and its sounds.</summary>
	void AddTiming( List<string> lines, string clip )
	{
		if ( !Feet.TryGetValue( clip, out var feet ) ) return;
		if ( feet.Left >= 0 || feet.Right >= 0 ) lines.Add( $"feet	{clip}	{feet.Left}	{feet.Right}" );
		foreach ( var (frame, left) in feet.Steps ) lines.Add( $"step	{clip}	{frame}	{(left ? 1 : 0)}" );
		foreach ( var (frame, sound, loops) in feet.Sounds ) lines.Add( $"sound	{clip}	{frame}	{sound}	{(loops ? 1 : 0)}" );
	}

	/// <summary>What a clip has at some of its frames: when its feet come down, and the sounds it makes.</summary>
	sealed record Timing( int Left, int Right, List<(int Frame, bool Left)> Steps, List<(int Frame, string Sound, bool Loops)> Sounds );

	Dictionary<string, Timing> Feet
	{
		get
		{
			if ( _feet is not null ) return _feet;
			_feet = new();
			foreach ( var file in Table.Elements( Table.Rows( _read( "anim_files.xtbl" ) ), "Anim_file" ) )
			{
				int left = -1, right = -1;
				var steps = new List<(int, bool)>();
				var sounds = new List<(int, string, bool)>();
				foreach ( var trigger in Table.Elements( file, "Trigger" ) )
				{
					if ( !int.TryParse( Table.First( trigger, "Frame" ), out int frame ) ) continue;
					var what = Table.First( trigger, "Name" ).ToLowerInvariant();
					if ( what is "left-foot" or "right-foot" ) steps.Add( (frame, what == "left-foot") );
					if ( what == "left-foot" && left < 0 ) left = frame;
					if ( what == "right-foot" && right < 0 ) right = frame;
				}
				foreach ( var sound in Table.Elements( Table.First( file, "Sounds" ), "Sound" ) )
					if ( int.TryParse( Table.First( sound, "Frame" ), out int frame ) && Table.First( sound, "Foley" ) is { Length: > 0 } foley )
						sounds.Add( (frame, foley.ToLowerInvariant(), Table.First( sound, "Looping" ).Equals( "true", StringComparison.OrdinalIgnoreCase )) );
				if ( steps.Count > 0 || sounds.Count > 0 ) _feet.TryAdd( Table.WithoutEnding( Table.First( file, "Filename" ) ), new Timing( left, right, steps, sounds ) );
			}
			return _feet;
		}
	}

	Dictionary<string, Timing> _feet;

	/// <summary>
	/// The file played most by an entry that names a blend of several instead, or null: at the speed the entry is for, or on the flat for those blended by
	/// the ground's slope.
	/// </summary>
	string Blended( Entry entry )
	{
		if ( !_blends.TryGetValue( Table.WithoutEnding( entry.File ), out var blend ) ) return null;
		float.TryParse( Table.First( blend, "Control_input_low" ), CultureInfo.InvariantCulture, out float low );
		float input = low < 0 || !s_moves.IsMatch( entry.Id ) ? 0 : entry.Id.StartsWith( "walk" ) ? 0.2f : entry.Id.StartsWith( "run" ) ? 1 : 1.5f;
		string best = null;
		float most = 0;
		foreach ( var state in Table.Elements( blend, "State" ) )
		{
			float share = ShareAt( input, state );
			if ( share > most ) (best, most) = (Table.First( state, "Filename" ), share);
		}
		return best is null ? null : Table.WithoutEnding( best ) + ".anim_pc";
	}

	static readonly Regex s_moves = new( "^(walk|run|sprint)" );

	/// <summary>How much of a file is played in a blend: between its control points, in line; beyond them, none.</summary>
	static float ShareAt( float input, string state )
	{
		(float At, float Share)? before = null;
		foreach ( var point in Table.Elements( state, "Control_point" ) )
		{
			float.TryParse( Table.First( point, "Range" ), CultureInfo.InvariantCulture, out float at );
			float.TryParse( Table.First( point, "Value" ), CultureInfo.InvariantCulture, out float share );
			if ( at == input ) return share;
			if ( at > input ) return before is var (from, had) ? had + (share - had) * (input - from) / (at - from) : 0;
			before = (at, share);
		}
		return 0;
	}

	Set Find( string name )
	{
		name = name.ToLowerInvariant();
		if ( _sets.TryGetValue( name, out var set ) ) return set;
		return _sets[name] = _read( name ) is { } text ? Read( text ) : null;
	}

	static Set Read( string text )
	{
		text = Table.First( text, "Skeleton_Set" );
		var entries = new List<Entry>();
		foreach ( var group in Table.Elements( text, "Group" ) )
		{
			var name = Table.First( group, "group" ).ToLowerInvariant();
			foreach ( Match match in Regex.Matches( group, "<(State|Action)>(.*?)</\\1>", RegexOptions.Singleline ) )
			{
				var entry = match.Groups[2].Value;
				string id = Table.First( entry, "ID" ).ToLowerInvariant(), file = Table.First( Table.First( entry, "Animation" ), "Filename" );
				if ( id.Length == 0 || file.Length == 0 || file.Contains( FaceOnly ) || Table.WithoutEnding( file ) == NoDeath && id.StartsWith( "death" ) ) continue;
				bool mirrored = Table.Elements( entry, "Flag" ).Contains( "Mirror" );
				entries.Add( new Entry( name, id, Table.WithoutEnding( file ) + ".anim_pc", match.Groups[1].Value == "State", mirrored ) );
			}
		}
		return new Set( Table.First( text, "Parent_Skeleton" ), entries );
	}
}
