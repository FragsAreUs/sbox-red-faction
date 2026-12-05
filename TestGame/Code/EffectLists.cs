using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Guerrilla's effects and what they run on, as the mount gives them (mount://rfg/effects.txt; see the mount's EffectListLoader).</summary>
public sealed class EffectLists
{
	/// <param name="Visual">What it looks like, Sound what it sounds like, and Loop the same of one that goes on; empty for none.</param>
	/// <param name="SoundEnds">Whether its sound ends with it.</param>
	/// <param name="KillsParticles">Whether its particles go when it is stopped, fading over <paramref name="KillFade"/> seconds, instead of dying out:
	/// effects.xtbl's vfx_kill_particles, "for computer screens", and Guerrilla's object_effect::stop (RM 0x7465A0, its do frame 0x74A39D).</param>
	public sealed record Kind( string Name, string Visual, string Sound, string Loop, bool SoundEnds, bool SoundFollows, bool EndsWithHost,
		bool KillsParticles = false, float KillFade = 0 );

	[Flags]
	public enum PointFlags
	{
		StopOnDetach = 1, KillOnDetach = 2, PrefixOnce = 4, NoBullets = 8, NoMelee = 0x10, LargeScreen = 0x20, SmallScreen = 0x40, NightOnly = 0x80, KillOnMove = 0x100
	}

	/// <summary>An effect on something.</summary>
	/// <param name="Point">The named place it is at, empty for the thing's own.</param>
	/// <param name="IsPoint">Whether that place can be destroyed by itself: then the effect before that, its delay's least and most in seconds, the one at its end and its hit points.</param>
	public sealed record On( string Effect, string Point, bool IsPoint = false, PointFlags Flags = 0, string Prefix = "", float Least = 0, float Most = 0, string Death = "", float Health = 0 );

	public sealed record Screen( string Large, string Small );

	/// <summary>A line of the kiosks' news.</summary>
	/// <param name="Known">Whether it is from the start.</param>
	/// <param name="Wait">The seconds until its screen is shown.</param>
	public sealed record Line( string Name, bool Known, int Plays, string Screen, float Wait );

	public Dictionary<string, Kind> Kinds { get; } = new();
	/// <summary>What is on the things of level_objects.xtbl.</summary>
	public Dictionary<string, List<On>> Things { get; } = new();
	public Dictionary<string, Screen> Screens { get; } = new();
	public List<Line> Lines { get; } = new();
	public Dictionary<string, string> Kiosk { get; } = new();

	public float KioskNumber( string name, float otherwise ) => float.TryParse( Kiosk.GetValueOrDefault( name ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : otherwise;

	static Task<EffectLists> s_read;
	static readonly Dictionary<string, Task<Dictionary<string, Transform>>> s_points = new();

	/// <summary>The lists, read once.</summary>
	public static Task<EffectLists> Read() => s_read ??= ReadOnce();

	/// <summary>Reads them again: they are another edition's.</summary>
	public static void Forget()
	{
		s_read = null;
		s_points.Clear();
	}

	static async Task<EffectLists> ReadOnce()
	{
		var lists = new EffectLists();
		if ( await Text( "effects.txt" ) is not { } text ) return lists;
		foreach ( var line in text.Split( '\n' ) )
		{
			var parts = line.Split( '\t' );
			float F( int n ) => float.TryParse( parts[n], NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;
			void Add( string thing, On on )
			{
				if ( !lists.Things.TryGetValue( thing, out var list ) ) lists.Things[thing] = list = new();
				list.Add( on );
			}
			switch ( parts[0] )
			{
				case "effect":
					lists.Kinds.TryAdd( parts[1], new Kind( parts[1], parts[2], parts[3], parts[4], ((int)F( 5 ) & 1) != 0, ((int)F( 5 ) & 2) != 0, ((int)F( 5 ) & 4) != 0,
						((int)F( 5 ) & 8) != 0, parts.Length > 6 ? F( 6 ) : 0 ) );
					break;
				case "object":
					Add( parts[1], new On( parts[2], parts[3] ) );
					break;
				case "point":
					Add( parts[1], new On( parts[3], parts[2], true, (PointFlags)(int)F( 9 ), parts[4], F( 5 ) / 1000, F( 6 ) / 1000, parts[7], F( 8 ) ) );
					break;
				case "screen":
					lists.Screens.TryAdd( parts[1], new Screen( parts[2], parts[3] ) );
					break;
				case "line":
					lists.Lines.Add( new Line( parts[1], parts[2] == "1", (int)F( 3 ), parts[4], F( 5 ) / 1000 ) );
					break;
				case "kiosk":
					lists.Kiosk.TryAdd( parts[1], parts[2] );
					break;
			}
		}
		return lists;
	}

	/// <summary>A building's named places, by their names in lower case, from its own origin.</summary>
	public static Task<Dictionary<string, Transform>> PointsOf( string building ) =>
		s_points.TryGetValue( building, out var points ) ? points : s_points[building] = ReadPoints( building );

	static async Task<Dictionary<string, Transform>> ReadPoints( string building )
	{
		var points = new Dictionary<string, Transform>();
		if ( await Text( $"buildings/{building}.vmdl/points.txt" ) is not { Length: > 0 } text ) return points;
		foreach ( var line in text.Split( '\n' ) )
		{
			var parts = line.Split( '\t' );
			var n = parts[2].Split( ' ' ).Select( x => float.Parse( x, CultureInfo.InvariantCulture ) ).ToArray();
			points.TryAdd( parts[0].ToLowerInvariant(), new Transform( new Vector3( n[0], n[1], n[2] ), Rotation.LookAt( new Vector3( n[3], n[4], n[5] ), new Vector3( n[6], n[7], n[8] ) ) ) );
		}
		return points;
	}

	static async Task<string> Text( string path )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/{path}" ) is not { } loader ) return null;
		var text = await GameTask.RunInThreadAsync( async () => await loader.GetOrCreate() as string );
		await GameTask.MainThread();
		return text;
	}
}
