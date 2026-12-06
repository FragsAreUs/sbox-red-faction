namespace RfgMountTest;

/// <summary>
/// Connects the engine (Engine/Code) to Guerrilla's gameplay in every scene, before anything in it runs: the effects of what happens to
/// buildings, the loose props its people push, and the walks the fly camera starts.
/// </summary>
public sealed class GuerrillaHooks : GameObjectSystem
{
	public GuerrillaHooks( Scene scene ) : base( scene )
	{
		WorldBuilding.HitEffectsOf = x => x.GetSystem<HitEffects>();
		WorldStreamer.LooseProp = PushedProp.Add;
		WorldStreamer.RockPieces = FracturedRocks.Pieces;
		FlyCamera.PlayerHasCamera = x => x.GetAllComponents<GuerrillaPlayer>().FirstOrDefault() is { Flying: false };
		FlyCamera.Keys = WalkStart.FlyKeys;
		FlyCameraSystem.Begin = x => WalkStart.Walk();
	}
}
