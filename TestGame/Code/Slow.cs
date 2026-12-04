using System.Diagnostics;

namespace RfgMountTest;

/// <summary>For testing: tells in the log what slow frames went on, rfg_slow 1.</summary>
public static class Slow
{
	/// <summary>From how many milliseconds a frame is slow; the time between two of them.</summary>
	const double From = 30;

	[ConVar( "rfg_slow" )]
	public static bool On { get; set; } = true;

	static readonly Dictionary<string, (double Time, int Times)> s_spent = new();
	static readonly Stopwatch s_frame = Stopwatch.StartNew(), s_clock = Stopwatch.StartNew();

	/// <summary>Times one thing the frame goes on.</summary>
	public static Timing Time( string what ) => new( what, s_clock.Elapsed.TotalMilliseconds );

	public readonly struct Timing( string what, double from ) : System.IDisposable
	{
		public void Dispose()
		{
			var (time, times) = s_spent.GetValueOrDefault( what );
			s_spent[what] = (time + s_clock.Elapsed.TotalMilliseconds - from, times + 1);
		}
	}

	/// <summary>Once a frame.</summary>
	public static void Tell()
	{
		double took = s_frame.Elapsed.TotalMilliseconds;
		s_frame.Restart();
		// What none of the timings cover: the engine's own work, garbage collection, and what isn't timed yet
		double rest = Math.Max( 0, took - s_spent.Values.Sum( x => x.Time ) );
		if ( On && took >= From ) Log.Info( $"slow frame: {took:0} ms; {string.Join( ", ", s_spent.Where( x => x.Value.Time >= 0.1 ).Select( x => $"{x.Key} {x.Value.Time:0.0} ({x.Value.Times})" ) )}; untimed {rest:0}" );
		s_spent.Clear();
	}
}
