namespace GeoMod.Guerrilla;

/// <summary>
/// One of Guerrilla's weapons that strike, as the sledgehammer: each button a blow of melee.xtbl's, the player's own (its "set/" values). The
/// mount's <see cref="WeaponPrefabLoader"/> sets its blows.
/// </summary>
public sealed class GuerrillaMelee : GuerrillaWeapon
{
	/// <summary>A blow: how far it reaches and how wide it is, in inches, how much it hurts and how hard it pushes.</summary>
	public struct Blow
	{
		public float Reach { get; set; }
		public float Radius { get; set; }
		public float Damage { get; set; }
		public float Force { get; set; }
	}

	/// <summary>The blow of the primary button (melee.xtbl's StandingPrimary) and of the secondary (StandingSecondary, else StandingTertiary).</summary>
	[Property] public Blow First { get; set; }
	[Property] public Blow Second { get; set; }

	/// <summary>From the eye, as Guerrilla's blows are aimed where the player looks.</summary>
	public override Ray AimRay => Owner is { } player ? player.EyeTransform.ForwardRay : base.AimRay;

	public override void PrimaryAttack() => Strike( First, "melee" );

	public override void SecondaryAttack() => Strike( Second.Reach > 0 ? Second : First, "melee2" );

	/// <param name="action">The player's action for it, which his arms play.</param>
	void Strike( Blow blow, string action )
	{
		Act( 0, action, "melee" );
		var hit = ShootBullet( blow.Reach, blow.Radius, blow.Damage, blow.Force );
		TimeSinceShoot = 0;
		ShootEffects( new ShotEffect( hit.EndPosition, hit.Hit, hit.Normal, hit.GameObject, hit.Surface ) );
	}

	/// <summary>No muzzle flash, brass or tracer.</summary>
	protected override void Dress( BaseWeaponModel shown )
	{
		shown.MuzzleEffect = null;
		shown.EjectBrass = null;
		shown.TracerEffect = null;
	}
}
