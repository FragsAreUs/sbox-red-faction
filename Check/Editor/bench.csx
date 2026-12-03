await RfgMountTest.Bench.Run( "edfpillbox_a", new[] { 200 } );  // once first, so the code is compiled
var results = new System.Collections.Generic.List<object>();
foreach ( var b in new[] { "edfpillbox_a", "0204office_councilor_a", "0102ia" } )
{
    cancellationToken.ThrowIfCancellationRequested();
    results.Add( await RfgMountTest.Bench.Run( b, new[] { 200, 500, 1000 } ) );
    await System.Threading.Tasks.Task.Yield();
}
return Json.Serialize( results );
