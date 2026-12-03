var scene = Game.ActiveScene; var b = scene.GetAllComponents<RfgMountTest.BreakableBuilding>().First();
var outs = new System.Collections.Generic.List<string>();
async Task<string> Frames( int n ) { var l = new System.Collections.Generic.List<double>(); for ( int i = 0; i < n; i++ ) { await Task.Delay( 5 ); l.Add( Sandbox.Diagnostics.PerformanceStats.FrameTime * 1000.0 ); } return $"frame mean {l.Average():0.0} ms, worst {l.Max():0.0}"; }
// Every piece standing on the ground or touching the slab, all round
int reached = 0; float cut = 0, worst = 0;
for ( int x = -170; x <= 170; x += 40 ) for ( int y = -200; y <= 200; y += 40 ) { reached += b.Blast( new Vector3( x, y, 20 ), 34f ); cut += b.CutMs; worst = MathF.Max( worst, b.CutMs ); }
outs.Add( $"collapse: reached {reached}, parts {b.Parts.Count}, loose pieces {b.Parts.Sum( p => p.PieceCount )} of {b.Structure.File.Pieces.Count}, biggest part {b.Parts.Max( p => p.PieceCount )}, cuts {cut:0.0} ms in all (worst {worst:0.0})" );
outs.Add( await Frames( 30 ) );
outs.Add( await Frames( 240 ) );
outs.Add( $"awake {b.Parts.Count( p => !p.Body.Sleeping )}, fell through {b.Parts.Count( p => p.Body.MassCenter.z < -60 )}" );
return outs;
