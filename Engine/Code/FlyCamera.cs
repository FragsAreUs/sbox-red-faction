namespace RedFaction;

/// <summary>Looking round and flying about in play mode: the mouse looks, the move keys fly where it looks, run is faster, jump and duck go up and
/// down. The game may have keys of its own meanwhile (Guerrilla's 1 and 2 start a walk in Parker and in Dust).</summary>
public sealed class FlyCamera : Component
{
	/// <summary>In s&amp;box's units a second (39.37 to a metre).</summary>
	[Property] public float Speed { get; set; } = 350;

	/// <summary>Whether the game's player has the camera now, on foot: it doesn't fly then. Set by the game; never, if it isn't.</summary>
	public static Func<Scene, bool> PlayerHasCamera { get; set; }

	/// <summary>What the game does with keys of its own while it flies, before it moves. Set by the game.</summary>
	public static Action Keys { get; set; }

	protected override void OnUpdate()
	{
		if ( PlayerHasCamera?.Invoke( Scene ) == true ) return;
		Keys?.Invoke();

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

/// <summary>Puts a <see cref="FlyCamera"/> on the scene's camera when it's played, and has the game start its world.</summary>
public sealed class FlyCameraSystem : GameObjectSystem
{
	bool _started;

	/// <summary>What the game starts once the scene is played, if it has no world yet (Guerrilla's walk from Parker). Set by the game.</summary>
	public static Action<Scene> Begin { get; set; }

	public FlyCameraSystem( Scene scene ) : base( scene ) => Listen( Stage.StartUpdate, 0, Attach, "FlyCamera" );

	void Attach()
	{
		if ( !Game.IsPlaying || Scene.IsEditor || !Scene.Camera.IsValid() ) return;
		Scene.Camera.GameObject.GetOrAddComponent<FlyCamera>();
		if ( _started ) return;
		_started = true;
		if ( !Scene.GetAllComponents<WorldStreamer>().Any() ) Begin?.Invoke( Scene );
	}
}
