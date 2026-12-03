// Waits until it runs in the open, then looks at it from the side with time slowed, so a picture can be taken
var scene = Game.ActiveScene; var w = scene.GetAllComponents<RfgMountTest.AlienWalker>().First();
for ( int i = 0; i < 400; i++ ) { await Task.Delay( 30 ); if ( w.Playing == w.Run && w.Agent.Velocity.Length > 250 && w.WorldPosition.WithZ( 0 ).Length > 320 ) break; }
scene.TimeScale = 0.02f; var mid = w.WorldPosition + Vector3.Up * 42; var cam = scene.Camera; cam.WorldPosition = mid + w.WorldRotation * new Vector3( 90, 150, 25 ); cam.WorldRotation = Rotation.LookAt( mid - cam.WorldPosition );
return new { w.Playing, at = w.WorldPosition.ToString(), yaw = w.WorldRotation.Angles().yaw, goes = w.Agent.Velocity.EulerAngles.yaw, speed = w.Agent.Velocity.Length / 39.37f };
