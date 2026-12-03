// Moves at 30 m/s for 22 s, 8 m over the ground, and measures the frames
var scene = Game.ActiveScene; var w = scene.GetAllComponents<RfgMountTest.WorldStreamer>().First(); var cam = scene.Camera; float M = 39.37f;
w.Longest = (0, ""); var frames = new System.Collections.Generic.List<double>(); var start = cam.WorldPosition; var t = System.Diagnostics.Stopwatch.StartNew(); double last = 0; int most = 0; float noGround = 0;
var dir = new Vector3( 0.94f, 0.34f, 0 );
while ( t.Elapsed.TotalSeconds < 22 )
{
    cancellationToken.ThrowIfCancellationRequested();
    var p = start + dir * ( (float)t.Elapsed.TotalSeconds * 30 * M );
    if ( w.HeightAt( p ) is { } h ) p = p.WithZ( h + 8 * M ); else noGround++;
    cam.WorldPosition = p; cam.WorldRotation = Rotation.LookAt( dir + Vector3.Down * 0.1f );
    await Task.Delay( 4 ); double f = Sandbox.Diagnostics.PerformanceStats.FrameTime * 1000; frames.Add( f ); most = System.Math.Max( most, w.ZonesLoaded );
}
frames.Sort();
return new { moved = (cam.WorldPosition - start).Length / M, mean = frames.Average(), p50 = frames[frames.Count / 2], p99 = frames[frames.Count * 99 / 100], worst = frames[^1], over33 = frames.Count( x => x > 33 ), samples = frames.Count, w.ZonesLoaded, w.ThingsDrawn, w.Solid, w.Waiting, w.Failed, noGround, longest = w.Longest.What + " " + w.Longest.Ms.ToString( "0.0" ), memoryMB = Sandbox.Diagnostics.PerformanceStats.ApproximateProcessMemoryUsage / 1048576 };
