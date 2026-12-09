using System.Diagnostics;
using Sandbox.Diagnostics;

namespace RedFaction;

/// <summary>
/// For testing: tells in the log what slow frames went on, rfg_slow 1. Each timing is also a profiler scope ("rfg " and its name), so a
/// capture of s&amp;box's profiler (F11, or the editor's profiler tools) shows our steps beside the engine's, with GPU time and allocations.
/// </summary>
public static class Slow
{
	/// <summary>From how many milliseconds a frame is slow; the time between two of them.</summary>
	const double From = 30;

	[ConVar( "rfg_slow" )]
	public static bool On { get; set; } = true;

	static readonly Dictionary<string, (double Time, int Times)> s_spent = new();
	static readonly Stopwatch s_frame = Stopwatch.StartNew(), s_clock = Stopwatch.StartNew();

	/// <summary>A profiler scope for each timing's name, made once: one made each time is registered each time.</summary>
	static readonly Dictionary<string, ProfileScope> s_scopes = new();

	/// <summary>Times one thing the frame goes on. Dispose it before awaiting: its profiler scope may not outlive the thread's turn.</summary>
	public static Timing Time( string what )
	{
		if ( !s_scopes.TryGetValue( what, out var scope ) ) s_scopes[what] = scope = new ProfileScope( "rfg " + what );
		return new Timing( what, s_clock.Elapsed.TotalMilliseconds, scope.Start() );
	}

	public ref struct Timing
	{
		readonly string _what;
		readonly double _from;
		ProfileScope.Instance _scope;

		internal Timing( string what, double from, ProfileScope.Instance scope )
		{
			_what = what;
			_from = from;
			_scope = scope;
		}

		public void Dispose()
		{
			_scope.Dispose();
			var (time, times) = s_spent.GetValueOrDefault( _what );
			s_spent[_what] = (time + s_clock.Elapsed.TotalMilliseconds - _from, times + 1);
		}
	}

	/// <summary>
	/// Adds what was timed apart, in <see cref="Stopwatch"/> ticks, so many times: a loop over thousands of loose parts that times each step of
	/// each with its own <see cref="Time"/> spent milliseconds a frame on the timings alone. Not a profiler scope: it covers no one stretch.
	/// </summary>
	public static void Add( string what, long ticks, int times )
	{
		if ( times == 0 ) return;
		var (time, count) = s_spent.GetValueOrDefault( what );
		s_spent[what] = (time + ticks * 1000.0 / Stopwatch.Frequency, count + times);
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
