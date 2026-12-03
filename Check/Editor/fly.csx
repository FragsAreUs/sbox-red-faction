// Puts the fly camera where it sees the pillbox, with time running
var s = Game.ActiveScene; s.TimeScale = 1; var cam = s.Camera; cam.WorldPosition = new Vector3( 560, 360, 190 ); cam.WorldRotation = Rotation.LookAt( new Vector3( 60, 0, 60 ) - cam.WorldPosition );
return new { Game.IsPlaying, fly = cam.GameObject.GetComponent<RfgMountTest.FlyCamera>() is not null };
