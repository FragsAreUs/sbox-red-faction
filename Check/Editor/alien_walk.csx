// Watches it for 14 s: how far it goes, that it stays on the ground and out of the pillbox, and how its feet move
var scene = Game.ActiveScene; var w = scene.GetAllComponents<RfgMountTest.AlienWalker>().First(); var start = w.Walked; var lows = new System.Collections.Generic.List<float>(); int inside = 0, samples = 0; var clips = new System.Collections.Generic.HashSet<string>(); float zmin = 9999, zmax = -9999;
var box = scene.GetAllComponents<RfgMountTest.BreakableBuilding>().First(); var t = System.Diagnostics.Stopwatch.StartNew(); double worst = 0;
while ( t.Elapsed.TotalSeconds < 14 )
{
    await Task.Delay( 30 ); samples++; clips.Add( w.Playing ); var p = w.WorldPosition; zmin = MathF.Min( zmin, p.z ); zmax = MathF.Max( zmax, p.z ); worst = System.Math.Max( worst, Sandbox.Diagnostics.PerformanceStats.FrameTime * 1000 );
    if ( w.Renderer.TryGetBoneTransform( "LeftFoot", out var foot ) ) lows.Add( foot.Position.z - p.z );
    if ( box.Structure.File.Pieces.Any( x => x.Box.Grow( -8 ).Contains( p + Vector3.Up * 30 ) ) ) inside++;
}
var cam = scene.Camera; cam.WorldPosition = w.WorldPosition + new Vector3( 150, 110, 70 ); cam.WorldRotation = Rotation.LookAt( w.WorldPosition + new Vector3( 0, 0, 40 ) - cam.WorldPosition );
return new { walkedMetres = w.Walked - start, w.Trips, clips, zmin, zmax, insideSamples = $"{inside} of {samples}", leftFootHeight = lows.Count > 0 ? $"{lows.Min():0.0} to {lows.Max():0.0} units" : "no bone", worstFrameMs = worst };
