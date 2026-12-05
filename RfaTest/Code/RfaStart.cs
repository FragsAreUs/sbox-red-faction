namespace RfaTest;

/// <summary>
/// Armageddon's first level, Mission_01A ("Armageddon"), in every scene that is played: the engine's world streams Armageddon's zones round the
/// camera by how far they are, as the game does (not by mission), and the fly camera starts where the mission's player does.
/// </summary>
public sealed class RfaStart : GameObjectSystem
{
	/// <summary>
	/// Mission_01A's player start (checkpoint 0, player_start 0x83800007 in world_08_03_128.layer_pc) and which way it faces, in the game's metres
	/// and axes (right, up, forward). The mission's zones are world_08_02 and world_08_03; world_09_02 and world_09_03 lie beside them.
	/// </summary>
	static readonly System.Numerics.Vector3 s_start = new( 138.5f, -3.9f, 1076.96f ), s_facing = new( 0.995f, 0, 0.101f );

	/// <summary>How far above the player's feet the camera starts, in metres.</summary>
	const float EyeHeight = 1.6f;

	public RfaStart( Scene scene ) : base( scene )
	{
		Edition.Use( "rfa" );
		FlyCameraSystem.Begin = Begin;
	}

	/// <summary>Makes the world and puts the camera at the start.</summary>
	static void Begin( Scene scene )
	{
		var made = new GameObject( true, "world" );
		var world = made.AddComponent<WorldStreamer>();
		// Armageddon's buildings have no pieces yet, so they are drawn whole; its loose props stay where their zone has them
		world.WholeBuildings = true;
		world.LooseWithin = 0;
		ToStart( scene );
	}

	/// <summary>Puts the camera back at the start.</summary>
	[ConCmd( "rfa_start" )]
	public static void Restart()
	{
		if ( Game.IsPlaying && Game.ActiveScene is { } scene && scene.IsValid() ) ToStart( scene );
	}

	static void ToStart( Scene scene )
	{
		var camera = scene.Camera;
		if ( !camera.IsValid() ) return;
		camera.WorldPosition = GeoMod.Units.Point( s_start ) + Vector3.Up * EyeHeight * GeoMod.Units.Inches;
		camera.WorldRotation = Rotation.LookAt( GeoMod.Units.Direction( s_facing ).WithZ( 0 ) );
	}
}
