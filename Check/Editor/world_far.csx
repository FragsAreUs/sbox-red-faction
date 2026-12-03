// Ground traces against the heights, and boxes resting here and 4 km out: how much they shake
var scene = Game.ActiveScene; var w = scene.GetAllComponents<RfgMountTest.WorldStreamer>().First(); float M = 39.37f;
var at = scene.Camera.WorldPosition; int hits = 0, tried = 0; double worst = 0, sum = 0;
for ( int x = -5; x <= 5; x++ ) for ( int y = -5; y <= 5; y++ )
{
    var p = at + new Vector3( x * 12 * M + 7, y * 12 * M + 5, 0 ); if ( w.HeightAt( p ) is not { } h ) continue; tried++;
    var tr = scene.Trace.Ray( p.WithZ( h + 3000 ), p.WithZ( h - 3000 ) ).Run(); if ( !tr.Hit ) continue; hits++; double d = System.Math.Abs( tr.HitPosition.z - h ) / M; sum += d; worst = System.Math.Max( worst, d );
}
async Task<string> Shake( Vector3 centre )
{
    var floor = new PhysicsBody( scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Static, Position = centre }; floor.AddBoxShape( new Vector3( 0, 0, -20 ), Rotation.Identity, new Vector3( 600, 600, 20 ), false );
    var boxes = new System.Collections.Generic.List<PhysicsBody>();
    for ( int i = 0; i < 60; i++ ) { var b = new PhysicsBody( scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Dynamic, Position = centre + new Vector3( ( i % 5 ) * 45 - 90, ( i / 5 % 3 ) * 45 - 45, 20 + ( i / 15 ) * 32 ) }; b.AddBoxShape( Vector3.Zero, Rotation.Identity, new Vector3( 15, 15, 15 ) ); b.AutoSleep = false; boxes.Add( b ); }
    await Task.Delay( 5000 ); var min = boxes.Select( b => b.Position ).ToArray(); var max = min.ToArray();
    for ( int k = 0; k < 200; k++ ) { await Task.Delay( 10 ); for ( int i = 0; i < boxes.Count; i++ ) { min[i] = Vector3.Min( min[i], boxes[i].Position ); max[i] = Vector3.Max( max[i], boxes[i].Position ); } }
    var spread = boxes.Select( ( b, i ) => (double)( max[i] - min[i] ).Length ).OrderBy( x => x ).ToList(); double low = boxes.Min( b => b.Position.z - centre.z );
    foreach ( var b in boxes ) b.Remove(); floor.Remove();
    return $"moved while resting 2 s: median {spread[30]:0.0000}, worst {spread[^1]:0.0000} units; lowest {low:0.00} above the floor";
}
return new { traces = $"{hits} of {tried} hit, off by {sum / System.Math.Max( 1, hits ):0.000} m on average, worst {worst:0.00}", origin = await Shake( new Vector3( 0, 0, 20000 ) ), fourKm = await Shake( new Vector3( 160000, 160000, 20000 ) ) };
