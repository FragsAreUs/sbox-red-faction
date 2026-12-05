namespace RfgMountTest;

/// <summary>Starts a walk in Guerrilla's world: Parker's first zone for small tests, Dust's safehouse for big ones.</summary>
public static class WalkStart
{
	const float M = GuerrillaPlayer.M;

	static readonly Dictionary<string, (Vector3 Place, float Heading)> s_places = new()
	{
		["parker"] = (new( -2318, 2328, 25 ), 0),
		["dust"] = (new( -810, 408, 34 ), 0),
	};

	/// <summary>While the camera flies, 1 and 2 start a walk in Parker and in Dust (on foot they are the weapons').</summary>
	public static void FlyKeys()
	{
		if ( Input.Pressed( "slot1" ) ) Walk( "parker" );
		else if ( Input.Pressed( "slot2" ) ) Walk( "dust" );
	}

	/// <summary>"parker" or "dust" starts a walk there, "off" flies again.</summary>
	[ConCmd( "rfg_walk" )]
	public static void Walk( string place = "parker" )
	{
		var scene = Game.ActiveScene;
		if ( !Game.IsPlaying || !scene.IsValid() ) return;
		foreach ( var old in scene.GetAllComponents<GuerrillaPlayer>().ToList() ) old.GameObject.Destroy();
		if ( place == "off" )
		{
			foreach ( var world in scene.GetAllComponents<WorldStreamer>() ) world.Viewer = null;
			return;
		}
		if ( s_places.TryGetValue( place, out var start ) ) Begin( scene, start.Place * M, start.Heading );
		else Log.Warning( $"rfg_walk: {string.Join( ", ", s_places.Keys )} or off" );
	}

	public static GuerrillaPlayer Begin( Scene scene, Vector3 place, float heading )
	{
		var world = scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		if ( !world.IsValid() )
		{
			var made = new GameObject( true, "world" );
			made.Tags.Add( "rfgtest" );
			world = made.AddComponent<WorldStreamer>();
			// The sun, the sky and the haze, from Guerrilla's time of day
			made.AddComponent<WorldLook>();
		}
		var body = new GameObject( true, "player" );
		body.Tags.Add( "rfgtest" );
		body.WorldPosition = place;
		body.WorldRotation = Rotation.FromYaw( heading );
		var player = body.AddComponent<GuerrillaPlayer>();
		body.GetOrAddComponent<GuerrillaCamera>().Heading = heading;
		world.Viewer = body;
		return player;
	}
}
