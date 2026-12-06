namespace RfgMountTest;

/// <summary>
/// Ours, a convenience Guerrilla doesn't have: the Drop key (G) throws away the weapon in hand, toward where he looks, so a slot is free for what lies
/// about. It flies as its Item_3d, keeps its rounds, staggers a person it hits (LooseWeapons.ThrownAway), and lies there to be picked up again.
/// The sledgehammer stays: Guerrilla's slot 4 is always the hammer's. "rfg_throw_away 0" turns it off.
/// </summary>
public sealed partial class PlayerWeapons
{
	[ConVar( "rfg_throw_away", ConVarFlags.Saved )]
	public static bool ThrowsAway { get; set; } = true;

	/// <summary>How fast it leaves his hand, in metres a second. Ours.</summary>
	const float ThrowAwaySpeed = 12;

	void ThrowAway()
	{
		if ( !ThrowsAway || !Input.Pressed( "drop" ) ) return;
		var slot = Current;
		if ( slot is null || Carrying || Striking || Throwing || Equipping || Reloading || slot.Data.Class == "melee_sledgehammer" ) return;
		if ( Scene.GetSystem<LooseWeapons>() is not { } all || !LooseWeapons.Has( slot.Data ) ) return;
		// Twelve degrees above where he looks, as what he throws (Release)
		var turn = Ahead;
		var way = turn.Forward * MathF.Cos( 0.2094395f ) + turn.Up * MathF.Sin( 0.2094395f );
		all.ThrowAway( slot.Data, slot.Magazine, slot.Reserve, new Transform( ThrowingHand, Rotation.LookAt( way ) ), (way * ThrowAwaySpeed + _player.Velocity) * M );
		Drop( slot );
		if ( Slots.FirstOrDefault() is { } next ) Equip( next );
	}
}
