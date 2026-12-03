var scene = Game.ActiveScene; var b = scene.GetAllComponents<RfgMountTest.BreakableBuilding>().First(); b.ShowLinks = false; foreach ( var sun in scene.GetAllComponents<DirectionalLight>() ) { sun.LightColor = Color.White * 2f; sun.SkyColor = new Color( 0.5f, 0.55f, 0.6f ); sun.WorldRotation = Rotation.From( 45, 200, 0 ); }
var outs = new System.Collections.Generic.List<string>();
async Task<string> Frames( int n ) { var l = new System.Collections.Generic.List<double>(); for ( int i = 0; i < n; i++ ) { await Task.Delay( 5 ); l.Add( Sandbox.Diagnostics.PerformanceStats.FrameTime * 1000.0 ); } return $"frame mean {l.Average():0.0} ms, worst {l.Max():0.0}"; }
outs.Add( "before: " + await Frames( 60 ) );
foreach ( var (at, r) in new[] { (new Vector3( 150, 120, 60 ), 45f), (new Vector3( 130, -120, 70 ), 50f) } )
{
    int reached = b.Blast( at, r );
    outs.Add( $"blast {at} r {r}: reached {reached}, parts {b.Parts.Count}, loose pieces {b.Parts.Sum( x => x.PieceCount )}, biggest {b.Parts.Max( x => x.PieceCount )}, cut {b.CutMs:0.00} ms ({b.CutParts})" );
    outs.Add( await Frames( 90 ) );
}
return outs;
