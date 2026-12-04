using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Which of Guerrilla's two editions the world, people and sounds are from.</summary>
public static class Edition
{
	/// <summary>"rfg" is the Steam Edition, "rfgr" Re-Mars-tered.</summary>
	public static string Ident { get; private set; } = "rfg";

	/// <summary>Changes the edition. A walk goes on in it where it was.</summary>
	[ConCmd( "rfg_edition" )]
	public static void Change( string edition ) => _ = ChangeTo( edition );

	static async Task ChangeTo( string edition )
	{
		if ( edition is not ("rfg" or "rfgr") )
		{
			Log.Warning( "rfg_edition: rfg (the Steam Edition) or rfgr (Re-Mars-tered)" );
			return;
		}
		if ( edition == Ident ) return;
		if ( await Sandbox.Mounting.Directory.Mount( edition ) is null )
		{
			Log.Warning( $"{edition} isn't there" );
			return;
		}
		Ident = edition;
		GuerrillaSounds.Forget();
		EffectLists.Forget();
		Explosions.Forget();
		HitEffectLists.Forget();

		var scene = Game.ActiveScene;
		if ( !Game.IsPlaying || !scene.IsValid() ) return;
		var player = scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		var world = scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		if ( world.IsValid() ) world.GameObject.DestroyImmediate();
		if ( !player.IsValid() ) return;
		var place = player.WorldPosition;
		float heading = player.GetComponent<GuerrillaCamera>()?.Heading ?? 0;
		player.GameObject.Destroy();
		WalkStart.Begin( scene, place + Vector3.Up * 0.2f * GuerrillaPlayer.M, heading );
	}
}
