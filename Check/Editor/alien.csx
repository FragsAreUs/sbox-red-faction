// A floor, a pillbox to walk round, navigation over both, and an alien that walks
var scene = Game.ActiveScene;
foreach ( var old in scene.GetAllObjects( false ).Where( x => x.Tags.Has( "rfgtest" ) ).ToArray() ) old.Destroy();
foreach ( var sun in scene.GetAllComponents<DirectionalLight>() ) { sun.LightColor = new Color( 1f, 0.92f, 0.82f ) * 4f; sun.SkyColor = new Color( 0.7f, 0.75f, 0.8f ); sun.WorldRotation = Rotation.From( 45, 200, 0 ); }
var ground = new GameObject( true, "ground" ); ground.Tags.Add( "rfgtest" ); ground.WorldScale = new Vector3( 100, 100, 1 ); ground.WorldPosition = new Vector3( 0, 0, -25 );
ground.AddComponent<ModelRenderer>().Model = Model.Load( "models/dev/box.vmdl" ); var col = ground.AddComponent<BoxCollider>(); col.Scale = 50; col.Static = true;
var bgo = new GameObject( true, "building" ); bgo.Tags.Add( "rfgtest" ); bgo.WorldPosition = new Vector3( 0, 0, 0 ); var b = bgo.AddComponent<RfgMountTest.BreakableBuilding>(); b.Building = "edfpillbox_a";
for ( int i = 0; i < 100 && !b.Ready; i++ ) await Task.Delay( 50 );
scene.NavMesh.IsEnabled = true; scene.NavMesh.IncludeStaticBodies = true; scene.NavMesh.AgentHeight = 80; scene.NavMesh.AgentRadius = 20;
var t = System.Diagnostics.Stopwatch.StartNew(); bool made = await scene.NavMesh.Generate( scene.PhysicsWorld ); var navMs = t.ElapsedMilliseconds;
t.Restart(); var model = await Model.LoadAsync( "mount://rfa/characters/ch_leg_ass_grunt.vmdl" ); var modelMs = t.ElapsedMilliseconds;
var a = new GameObject( true, "alien" ); a.Tags.Add( "rfgtest" ); a.WorldPosition = scene.NavMesh.GetClosestPoint( new Vector3( 350, 350, 0 ) ) ?? new Vector3( 350, 350, 0 ); var w = a.AddComponent<RfgMountTest.AlienWalker>();
for ( int i = 0; i < 200 && !w.Ready; i++ ) await Task.Delay( 50 );
var cam = scene.Camera; cam.ZFar = 20000; cam.WorldPosition = a.WorldPosition + new Vector3( 130, 60, 60 ); cam.WorldRotation = Rotation.LookAt( a.WorldPosition + new Vector3( 0, 0, 42 ) - cam.WorldPosition );
return new { made, navMs, modelMs, w.Ready, Bones = model?.BoneCount, Anims = model?.AnimationCount, Meshes = model?.MeshCount, Size = ( model.Bounds.Size / 39.37f ).ToString(), Names = w.Renderer?.Sequence.SequenceNames?.Take( 30 ).ToArray(), At = a.WorldPosition.ToString() };
