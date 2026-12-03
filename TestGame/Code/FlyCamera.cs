namespace RfgMountTest;

/// <summary>Looking round and flying about in play mode: the mouse looks, the move keys fly where it looks, run is faster, jump and duck go up and
/// down. The keys 1 and 2 start a walk in Parker and in Dust; on foot they are the weapons'.</summary>
public sealed class FlyCamera : Component
{
	/// <summary>In s&amp;box's units a second (39.37 to a metre).</summary>
	[Property] public float Speed { get; set; } = 350;

	protected override void OnUpdate()
	{
		if ( Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault() is { Flying: false } ) return;
		if ( Input.Pressed( "slot1" ) ) WalkStart.Walk( "parker" );
		else if ( Input.Pressed( "slot2" ) ) WalkStart.Walk( "dust" );

		var look = Input.AnalogLook;
		var angles = WorldRotation.Angles() + look;
		angles.pitch = angles.pitch.Clamp( -89, 89 );
		angles.roll = 0;
		if ( look.pitch != 0 || look.yaw != 0 ) WorldRotation = angles.ToRotation();

		var move = WorldRotation * Input.AnalogMove;
		if ( Input.Down( "jump" ) ) move += Vector3.Up;
		if ( Input.Down( "duck" ) ) move += Vector3.Down;
		// Real time, so that it still flies while the scene's time is stopped
		WorldPosition += move * Speed * (Input.Down( "run" ) ? 5 : 1) * RealTime.Delta;
	}
}

/// <summary>Puts a <see cref="FlyCamera"/> on the scene's camera when it's played, and starts in Guerrilla's world.</summary>
public sealed class FlyCameraSystem : GameObjectSystem
{
	bool _started;

	public FlyCameraSystem( Scene scene ) : base( scene ) => Listen( Stage.StartUpdate, 0, Attach, "FlyCamera" );

	void Attach()
	{
		if ( !Game.IsPlaying || Scene.IsEditor || !Scene.Camera.IsValid() ) return;
		Scene.Camera.GameObject.GetOrAddComponent<FlyCamera>();
		if ( _started ) return;
		_started = true;
		if ( !Scene.GetAllComponents<WorldStreamer>().Any() ) WalkStart.Walk();
	}
}
