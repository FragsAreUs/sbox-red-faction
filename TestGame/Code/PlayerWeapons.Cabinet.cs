using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// What Guerrilla's weapon cabinet (<see cref="WeaponCabinet"/>) does to the weapons carried. Guerrilla's inventory has four slots: three the
/// cabinet fills, and the fourth is Mason's sledgehammer, which it never changes. Here the slots are a list, so the cabinet's three are the
/// weapons other than the sledgehammer, in their order.
/// </summary>
public sealed partial class PlayerWeapons
{
	/// <summary>How many slots the cabinet fills: its plates 1 to 3 (0x1661174's 0, 1, 2).</summary>
	public const int CabinetSlotCount = 3;

	/// <summary>Mason's sledgehammer (weapon class melee_sledgehammer): its fourth plate. Null if he has none.</summary>
	public Slot Sledgehammer => Slots.FirstOrDefault( x => x.Data.Class == "melee_sledgehammer" );

	/// <summary>The weapons in the cabinet's three slots, in their order; null for an empty one.</summary>
	public Slot[] CabinetSlots()
	{
		var hammer = Sledgehammer;
		var others = Slots.Where( x => x != hammer ).ToList();
		return Enumerable.Range( 0, CabinetSlotCount ).Select( n => n < others.Count ? others[n] : null ).ToArray();
	}

	/// <summary>
	/// Puts a weapon into one of the cabinet's three slots (process_input, Re-Mars-tered 0x85A300): if he carries it in another of them,
	/// it and the slot's weapon swap places; otherwise the slot's weapon is taken from him and this one given in its place. False if it is
	/// in that slot already. The rounds don't matter here: the cabinet sets them all as it closes.
	/// </summary>
	public async Task<bool> PutInCabinetSlot( string name, int slot )
	{
		var slots = CabinetSlots();
		if ( slot < 0 || slot >= CabinetSlotCount ) return false;
		var target = slots[slot];
		int from = Array.FindIndex( slots, x => x?.Data.Name == name );
		if ( from == slot ) return false;
		if ( from >= 0 )
		{
			// A swap: the two change places in the list
			var moving = slots[from];
			if ( target is null )
			{
				Slots.Remove( moving );
				Slots.Add( moving );
			}
			else
			{
				int a = Slots.IndexOf( moving ), b = Slots.IndexOf( target );
				(Slots[a], Slots[b]) = (Slots[b], Slots[a]);
			}
			return true;
		}
		bool held = target is not null && target == Current;
		int at = target is null ? -1 : Slots.IndexOf( target );
		await Give( new[] { name }, false );
		if ( !this.IsValid() || Slots.FirstOrDefault( x => x.Data.Name == name ) is not { } given ) return false;
		if ( target is not null )
		{
			Drop( target );
			Slots.Remove( given );
			Slots.Insert( Math.Min( at, Slots.Count ), given );
		}
		// The one in his hand went: the new one takes its place there
		if ( held ) Equip( given );
		return true;
	}
}
