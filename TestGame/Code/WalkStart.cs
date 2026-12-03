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
			foreach ( var sun in scene.GetAllComponents<DirectionalLight>() )
			{
				sun.LightColor = new Color( 1f, 0.9f, 0.78f ) * 4f;
				sun.SkyColor = new Color( 0.7f, 0.75f, 0.8f );
				sun.WorldRotation = Rotation.From( 40, 35, 0 );
			}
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
