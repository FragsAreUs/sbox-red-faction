using System.Text.RegularExpressions;

namespace GeoMod.Armageddon;

/// <summary>
/// The game's tables of animation sets. A set (npc_table.xtbl, legion_heavy.xtbl, ...) has groups, a group for each kind of weapon and "Default", and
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

	/// <summary>The groups read, with what their clips' names start with.</summary>
	static readonly (string Group, string Start)[] s_groups = { ("default", ""), ("rifle", "rifle ") };

	/// <summary>What a set with none of the wanted ones gives: that many of those it has.</summary>
	const int Otherwise = 8;

	/// <summary>A dodge that stands where the player's deaths would be: the game has none.</summary>
	const string NoDeath = "pc_hmr_dge_l";

	readonly Func<string, string> _read;
	readonly Dictionary<string, Set> _sets = new();

	/// <param name="read">A table's text by its file name, or null.</param>
	public AnimationSets( Func<string, string> read ) => _read = read;

	/// <summary>The clips of a set of animations, "stand" first if it has that. Empty if there is no such set.</summary>
	/// <param name="name">The set's file.</param>
	/// <param name="exists">Whether the game has an animation's file.</param>
	public List<Clip> Clips( string name, Func<string, bool> exists )
	{
		// Its own entries, then those of the sets it comes from
		var sets = new List<Set>();
		var entries = new List<Entry>();
		for ( var set = Find( name ); set is not null && !sets.Contains( set ); set = set.Parent.Length > 0 ? Find( set.Parent + ".xtbl" ) : null )
		{
			sets.Add( set );
			entries.AddRange( set.Entries.Where( x => exists( x.File ) ) );
		}

		var clips = new List<Clip>();
		foreach ( var (group, start) in s_groups )
		{
			Entry Named( string id ) => entries.FirstOrDefault( x => x.Group == group && x.Id == id );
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
				clips.Add( new Clip( CharacterTable.WithoutEnding( entry.File ), entry.File, entry.IsState, entry.Mirrored, entry.File ) );
		return clips;
	}

	Set Find( string name )
	{
		name = name.ToLowerInvariant();
		if ( _sets.TryGetValue( name, out var set ) ) return set;
		return _sets[name] = _read( name ) is { } text ? Read( text ) : null;
	}

	static Set Read( string text )
	{
		text = CharacterTable.First( text, "Skeleton_Set" );
		var entries = new List<Entry>();
		foreach ( var group in CharacterTable.Elements( text, "Group" ) )
		{
			var name = CharacterTable.First( group, "group" ).ToLowerInvariant();
			foreach ( Match match in Regex.Matches( group, "<(State|Action)>(.*?)</\\1>", RegexOptions.Singleline ) )
			{
				var entry = match.Groups[2].Value;
				string id = CharacterTable.First( entry, "ID" ).ToLowerInvariant(), file = CharacterTable.First( CharacterTable.First( entry, "Animation" ), "Filename" );
				if ( id.Length == 0 || file.Length == 0 || CharacterTable.WithoutEnding( file ) == NoDeath && id.StartsWith( "death" ) ) continue;
				bool mirrored = CharacterTable.Elements( entry, "Flag" ).Contains( "Mirror" );
				entries.Add( new Entry( name, id, CharacterTable.WithoutEnding( file ) + ".anim_pc", match.Groups[1].Value == "State", mirrored ) );
			}
		}
		return new Set( CharacterTable.First( text, "Parent_Skeleton" ), entries );
	}
}
