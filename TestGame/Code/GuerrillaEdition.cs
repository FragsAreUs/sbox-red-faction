using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Changes which of Guerrilla's two editions the world, people and sounds are from (see <see cref="Edition"/>).</summary>
public static class GuerrillaEdition
{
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
		if ( edition == Edition.Ident ) return;
		if ( await Sandbox.Mounting.Directory.Mount( edition ) is null )
		{
			Log.Warning( $"{edition} isn't there" );
			return;
		}
		Edition.Use( edition );
		GuerrillaSounds.Forget();
		EffectLists.Forget();
		Explosions.Forget();
		Decals.Forget();
		Salvage.Forget();
		PropDamage.Forget();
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
