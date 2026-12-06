namespace RfgMountTest;

/// <summary>How a character holds its weapon, and which of its animations that is, by Guerrilla's rules.</summary>
/// <param name="Running">Faster than a walk.</param>
/// <param name="Ready">It has fired or been about to a while ago.</param>
/// <param name="Aims">It fires.</param>
/// <param name="Fine">It looks along the weapon.</param>
/// <param name="Empty">What it throws isn't in its hand.</param>
public readonly record struct WeaponStance( string Group, bool Crouching, bool Moving, bool Running, bool Ready, bool Aims, bool Fine, bool Empty, WeaponStance.Ways Way )
{
	/// <summary>Where it goes, from where it looks.</summary>
	public enum Ways { Forward, Left, Right, Back, Backpedal }

	static readonly string[] s_aiming = { "ak", "revolver", "shotgun", "sniper", "nano", "enforcer", "railgun" };

	/// <summary>Whether a kind of weapon has animations for firing it, besides those for being ready to.</summary>
	public static bool HasAim( string group ) => s_aiming.Contains( group );

	static bool IsLauncher( string group ) => group is "rpg" or "arc" or "rocket launcher" or "grinder";

	/// <param name="angle">From where it looks to where it goes, in radians; right is more.</param>
	public static Ways WayOf( float angle, bool crouching )
	{
		if ( angle < (crouching ? -1.91983f : -2.391061f) || angle > MathF.PI ) return Ways.Backpedal;
		if ( angle < -0.820291f ) return Ways.Left;
		if ( angle > 2.391061f ) return Ways.Back;
		return angle > 0.820291f ? Ways.Right : Ways.Forward;
	}

	/// <summary>Whether its back is to where it goes: the clips for that go backwards.</summary>
	public bool TurnsAround => Way switch
	{
		Ways.Left => Fine || IsLauncher( Group ),
		Ways.Right or Ways.Forward => false,
		Ways.Backpedal => Crouching || Fine || !Running && IsLauncher( Group ),
		_ => Crouching || Fine,
	};

	string Side => Way switch { Ways.Left => " left", Ways.Right => " right", Ways.Forward => "", _ => " back" };

	/// <summary>The state, or null: it is as if there were no fight.</summary>
	public string State
	{
		get
		{
			if ( Crouching )
			{
				if ( !Moving ) return Fine ? "fine aim crouch" : Aims ? "crouch aim" : Ready ? "crouch ready" : Empty ? "crouch no ammo" : null;
				if ( Fine ) return "fine aim crouch walk" + Side;
				var side = Way == Ways.Forward ? " fwd" : Side;
				return Aims ? "crouch wlk aim" + side : Ready ? "crouch wlk rdy" + side : null;
			}
			if ( !Moving ) return Fine ? "fine aim" : Aims ? "stand aim" : Ready ? "stand ready" : Empty ? "stand no ammo" : null;
			if ( Fine ) return "fine aim walk" + Side;
			if ( Aims ) return "run aim" + Side;
			if ( Ready ) return (Running ? "run ready" : "walk ready") + (Way == Ways.Backpedal ? " backpedal" : Side);
			return Empty ? Running ? "run no ammo" : "walk no ammo" : null;
		}
	}

	/// <summary>How long it takes to get into it.</summary>
	public float Fade => Crouching ? 0.3f : Moving ? 0.25f : 0.4f;

	/// <summary>What it does for a shot.</summary>
	public string Fire
	{
		get
		{
			if ( Fine ) return (Crouching ? "fine aim crouch fire" : "fine aim fire") + (Moving ? Side : "");
			if ( Crouching ) return Moving ? "crouch walk fire" + Side : "crouch fire";
			return Moving ? (Running ? "run fire" : "walk fire") + Side : "stand fire";
		}
	}

	public string Reload => Crouching ? Moving ? "crouch walk reload" : "crouch reload" : Moving ? Running ? "run reload" : "walk reload" : "reload";

	public string Throw => Crouching ? "crouch throw" : !Moving ? "throw item" : "move throw" + (Way == Ways.Forward ? " forward" : Side);

	/// <summary>What it does to turn where it stands.</summary>
	/// <param name="far">Whether it is a half turn.</param>
	public string Shuffle( bool right, bool far )
	{
		var side = right ? " right" : " left";
		if ( far ) return (Crouching ? "crouch shuffle" : "shuffle") + side + " 180";
		return (Crouching ? "crouch" : "stand") + (Ready ? " ready" : "") + " shuffle" + side;
	}

	/// <summary>All it may need of a kind of weapon soon, to have it loaded.</summary>
	public static IEnumerable<string> States
	{
		get
		{
			foreach ( var side in new[] { "", " left", " right", " back" } )
			{
				yield return "fine aim crouch walk" + side;
				yield return "fine aim walk" + side;
				yield return "run aim" + side;
				yield return "run ready" + side;
				yield return "walk ready" + side;
			}
			foreach ( var side in new[] { " fwd", " left", " right", " back" } )
			{
				yield return "crouch wlk aim" + side;
				yield return "crouch wlk rdy" + side;
			}
			foreach ( var name in new[] { "fine aim crouch", "crouch aim", "crouch ready", "crouch no ammo", "fine aim", "stand aim", "stand ready", "stand no ammo", "run ready backpedal", "walk ready backpedal", "run no ammo", "walk no ammo" } )
				yield return name;
		}
	}

	public static IEnumerable<string> Actions
	{
		get
		{
			foreach ( var side in new[] { "", " left", " right", " back" } )
				foreach ( var name in new[] { "fine aim crouch fire", "fine aim fire", "crouch walk fire", "run fire", "walk fire" } ) yield return name + side;
			foreach ( var side in new[] { " left", " right" } )
				foreach ( var name in new[] { "shuffle", "crouch shuffle" } ) yield return name + side + " 180";
			foreach ( var side in new[] { " left", " right" } )
				foreach ( var name in new[] { "stand", "stand ready", "crouch", "crouch ready" } ) yield return name + " shuffle" + side;
			foreach ( var side in new[] { " forward", " left", " right", " back" } ) yield return "move throw" + side;
			foreach ( var name in new[] { "crouch fire", "stand fire", "reload", "walk reload", "run reload", "crouch reload", "crouch walk reload", "throw item", "crouch throw", "place item", "melee", "melee2", "equip", "move equip", "unequip", "impact from front" } )
				yield return name;
		}
	}
}
