namespace RfgMountTest;

/// <summary>
/// Connects the engine (Engine/Code) to Guerrilla's gameplay in every scene, before anything in it runs: the effects of what happens to
/// buildings and of the nano swarm on their pieces, the loose props its people push, the walks the fly camera starts, and our voxel
/// terrain's ground in place of a zone's.
/// </summary>
public sealed class GuerrillaHooks : GameObjectSystem
{
	public GuerrillaHooks( Scene scene ) : base( scene )
	{
		WorldBuilding.HitEffectsOf = x => x.GetSystem<HitEffects>();
		WorldBuilding.Dissolves = MaterialEffects.Dissolves;
		WorldStreamer.LooseProp = PushedProp.Add;
		WorldStreamer.RockPieces = FracturedRocks.Pieces;
		WorldStreamer.GroundReplaced = VoxelTerrain.Replaces;
		WorldStreamer.GroundLowered = VoxelTerrain.Lowered;
		FlyCamera.PlayerHasCamera = x => x.GetAllComponents<GuerrillaPlayer>().FirstOrDefault() is { Flying: false };
		FlyCamera.Keys = WalkStart.FlyKeys;
		FlyCameraSystem.Begin = x => WalkStart.Walk();
	}
}
