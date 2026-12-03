namespace RfgMountTest;

/// <summary>What there is to know of a clip apart from how it moves the bones (from the mount's AnimationSets.Listing).</summary>
public sealed class ClipNotes
{
	/// <summary>Something at a time in the clip.</summary>
	/// <param name="Kind">trigger, prop or ik.</param>
	/// <param name="What">The trigger's name; what is done with the prop; the hand.</param>
	/// <param name="More">The prop's: whose it is, what, to whom, the place. The hand's: whether it holds on (1 or 0), how much of that a second.</param>
	public sealed record Mark( string Kind, float Time, string What, string[] More );

	public HashSet<string> Flags { get; } = new();
	public List<Mark> Marks { get; } = new();
	/// <summary>The clips it can be instead, by when.</summary>
	public Dictionary<string, string> Variants { get; } = new();

	public bool Additive => Flags.Contains( "additive" );
	public bool NoSpineBend => Flags.Contains( "no_spinebending" );

	/// <summary>When a trigger is, in seconds; below 0: never.</summary>
	public float TimeOf( string trigger )
	{
		foreach ( var mark in Marks )
			if ( mark.Kind == "trigger" && mark.What == trigger ) return mark.Time;
		return -1;
	}

	/// <summary>A line of the listing. False if it is of another kind.</summary>
	public bool Read( string[] line )
	{
		float At( int n ) => int.TryParse( line[n], out int frame ) ? frame / 30f : 0;
		switch ( line[0] )
		{
			case "flag": Flags.Add( line[2] ); break;
			case "trigger": Marks.Add( new Mark( "trigger", At( 3 ), line[2], Array.Empty<string>() ) ); break;
			case "prop": Marks.Add( new Mark( "prop", At( 2 ), line[3], line.Skip( 4 ).ToArray() ) ); break;
			case "ik": Marks.Add( new Mark( "ik", At( 4 ), line[3], new[] { line[2], line[5] } ) ); break;
			case "variant": Variants.TryAdd( line[2], line[3] ); break;
			default: return false;
		}
		return true;
	}
}
