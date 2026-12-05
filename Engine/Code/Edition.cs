namespace RedFaction;

/// <summary>Which game the world and its things are from, or which of Guerrilla's two editions, by its mount's ident.</summary>
public static class Edition
{
	/// <summary>"rfg" is Guerrilla's Steam Edition, "rfgr" its Re-Mars-tered, "rfa" Armageddon.</summary>
	public static string Ident { get; private set; } = "rfg";

	/// <summary>Whether the files are Armageddon's.</summary>
	public static bool IsArmageddon => Ident == "rfa";

	/// <summary>The width of a zone in s&amp;box's units: Guerrilla's are 511 m, Armageddon's 255 m.</summary>
	public const float GuerrillaZoneSize = 511f * 39.37f, ArmageddonZoneSize = 255f * 39.37f;

	/// <summary>The width of this game's zones, in s&amp;box's units.</summary>
	public static float ZoneSize => IsArmageddon ? ArmageddonZoneSize : GuerrillaZoneSize;

	/// <summary>Uses another game's or edition's files from now on. What was read of the last one is the caller's to forget. False for an ident that isn't one of the three.</summary>
	public static bool Use( string ident )
	{
		if ( ident is not ("rfg" or "rfgr" or "rfa") ) return false;
		Ident = ident;
		return true;
	}
}
