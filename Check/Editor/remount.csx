// Reads Armageddon again after the mount's code changes: the editor keeps the models it has loaded
var scene = Game.ActiveScene; foreach ( var old in scene.GetAllObjects( false ).Where( x => x.Tags.Has( "rfgtest" ) ).ToArray() ) old.Destroy(); await Task.Delay( 300 );
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic; var m = Sandbox.Mounting.Directory.Get( "rfa" );
m.GetType().BaseType.GetMethod( "ShutdownInternal", flags ).Invoke( m, null ); await Sandbox.Mounting.Directory.Mount( "rfa" );
var t = System.Diagnostics.Stopwatch.StartNew(); var model = await Model.LoadAsync( "mount://rfa/characters/ch_leg_ass_grunt.vmdl" ); return new { ms = t.ElapsedMilliseconds, knee = model.Bones.AllBones.First( b => b.Name == "LeftKnee" ).LocalTransform.Position.ToString() };
