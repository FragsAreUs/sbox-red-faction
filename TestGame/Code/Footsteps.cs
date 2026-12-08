using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>What people's feet and gear sound like (the mount's FootstepLoader is the list).</summary>
public sealed class Footsteps
{
	readonly record struct Step( string LeftWalk, string RightWalk, string LeftRun, string RightRun );
	readonly record struct Jump( string Off, string Down );

	/// <summary>What gear sounds like; "" for nothing.</summary>
	public string Walking { get; private init; }
	public string Running { get; private init; }
	public string Jumping { get; private init; }
	public string Landing { get; private init; }

	/// <summary>By material and shape; the shape "" for all others.</summary>
	readonly Dictionary<(string Material, string Shape), Step> _steps = new();
	readonly Dictionary<(string Material, string Shape), Jump> _jumps = new();

	/// <summary>A row of footsteps.xtbl by its name, as a vehicle's Rig/Footsteps names it (Walker_Civ_PC), or null.</summary>
	public static Task<Footsteps> Named( string set ) => Of( null, set );

	/// <summary>A character's, or null.</summary>
	public static async Task<Footsteps> Of( string character, string set = null )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/footsteps.txt" ) is not { } loader || await loader.GetOrCreate() is not string list ) return null;
		string wanted = set?.ToLowerInvariant();
		Footsteps found = null;
		foreach ( var line in list.Split( '\n' ) )
		{
			var parts = line.Split( '\t' );
			if ( parts[0] == "person" && character is not null && parts[1] == character.ToLowerInvariant() ) wanted ??= parts[2];
			else if ( parts[0] == "set" )
			{
				if ( found is not null ) break;
				if ( string.Equals( parts[1], wanted, StringComparison.OrdinalIgnoreCase ) ) found = new Footsteps { Walking = parts[2], Running = parts[3], Jumping = parts[4], Landing = parts[5] };
			}
			else if ( found is null ) continue;
			else if ( parts[0] == "step" ) Add( found._steps, parts[1], parts[2], new Step( parts[3], parts[4], parts[5], parts[6] ) );
			else if ( parts[0] == "jump" ) Add( found._jumps, parts[1], parts[2], new Jump( parts[3], parts[4] ) );
		}
		return found;
	}

	/// <summary>A material's first is for all shapes.</summary>
	static void Add<T>( Dictionary<(string, string), T> to, string material, string shape, T value )
	{
		if ( !to.TryAdd( (material, ""), value ) ) to[(material, shape)] = value;
	}

	static T Find<T>( Dictionary<(string, string), T> from, (string Material, string Shape) surface )
	{
		foreach ( var material in new[] { surface.Material, "terrain" } )
			if ( from.TryGetValue( (material, surface.Shape), out var found ) || from.TryGetValue( (material, ""), out found ) ) return found;
		return default;
	}

	public string StepOn( (string Material, string Shape) surface, bool left, bool running )
	{
		var step = Find( _steps, surface );
		return running ? left ? step.LeftRun : step.RightRun : left ? step.LeftWalk : step.RightWalk;
	}

	public string JumpOff( (string Material, string Shape) surface ) => Find( _jumps, surface ).Off;
	public string LandOn( (string Material, string Shape) surface ) => Find( _jumps, surface ).Down;
}
