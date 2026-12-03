// The streamer round the middle of terr01_08_10 (Guerrilla's x 0-511, z -1533 - -1022)
var scene = Game.ActiveScene;
foreach ( var old in scene.GetAllObjects( false ).Where( x => x.Tags.Has( "rfgtest" ) ).ToArray() ) old.Destroy();
foreach ( var sun in scene.GetAllComponents<DirectionalLight>() ) { sun.LightColor = new Color( 1f, 0.9f, 0.78f ) * 4f; sun.SkyColor = new Color( 0.7f, 0.75f, 0.8f ); sun.WorldRotation = Rotation.From( 40, 35, 0 ); }
var go = new GameObject( true, "world" ); go.Tags.Add( "rfgtest" );
var w = go.AddComponent<RfgMountTest.WorldStreamer>();
float M = 39.37f; var cam = scene.Camera; cam.ZFar = 80000; cam.WorldPosition = new Vector3( -1277 * M, -255 * M, 120 * M ); cam.WorldRotation = Rotation.From( 25, 0, 0 );
var watch = System.Diagnostics.Stopwatch.StartNew(); var first = 0L; double worst = 0;
while ( watch.ElapsedMilliseconds < 27000 && !( watch.ElapsedMilliseconds > 3000 && w.ThingsDrawn > 0 && w.Waiting == 0 ) ) { await Task.Delay( 20 ); worst = System.Math.Max( worst, Sandbox.Diagnostics.PerformanceStats.FrameTime * 1000 ); if ( first == 0 && w.ThingsDrawn > 0 ) first = watch.ElapsedMilliseconds; }
var h = w.HeightAt( cam.WorldPosition );
return new { seconds = watch.Elapsed.TotalSeconds, firstThingMs = first, w.ZonesLoaded, w.ThingsDrawn, w.Waiting, w.Solid, w.Failed, worstFrameMs = worst, longest = w.Longest.What + " " + w.Longest.Ms.ToString( "0.0" ), groundMetres = h / M, memoryMB = Sandbox.Diagnostics.PerformanceStats.ApproximateProcessMemoryUsage / 1048576 };
