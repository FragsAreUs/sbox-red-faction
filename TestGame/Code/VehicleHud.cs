namespace RfgMountTest;

/// <summary>
/// What Guerrilla's HUD shows of the gun the player aims while he drives (rfg_ui_hud_reticles.lua's fire_change, fed by
/// hud_ui_weapons_process_weapon_fire_info, RM 0x8B3090, from human::get_equipped_weapon: the manned turret's). A gun that aims by itself shows
/// nothing (0x8B3443): turret::should_autoaim (RM 0xA72610) is true for a player in the driver's seat of anything but a tank (vehicle_is_tank), so
/// of what he drives only a tank's gun has a reticle. Its ammunition has no end (has_unlimited_magazine_ammo), so no rounds are shown. Ours: with
/// rfg_vehicle_gunner he aims every gun himself, so the first of his has its reticle too.
/// Not shown: the overheat meter (our turrets' guns have no heat yet: a tank's is its second gun's, use_secondary_weapon_heat), the reticle's
/// coming in (reticule_scale from 1.5, reticule_alpha) and the targeting tints (green at a friend, red at an enemy).
/// </summary>
public static class VehicleHud
{
	/// <summary>reticle_main's and the reticles' tint.</summary>
	static readonly Color Yellow = new( 0.92157f, 0.80392f, 0 );

	/// <summary>The gun he aims himself in what he drives, or null.</summary>
	public static VehicleTurret Aimed( VehicleDriver driver )
	{
		if ( driver?.Vehicle is not { } vehicle || !driver.Drives ) return null;
		if ( !vehicle.Data.IsTank && !GuerrillaVehicle.Gunner ) return null;
		return vehicle.Turrets.FirstOrDefault( x => x.Seat == "driver" ) ?? (GuerrillaVehicle.Gunner ? vehicle.Turrets.FirstOrDefault() : null);
	}

	public static void Draw( ref Painter painter, VehicleDriver driver )
	{
		if ( Aimed( driver ) is not { } turret || VehicleGuns.Data( turret.Weapon ) is not { } data ) return;
		string name = turret.Weapon, reticle = data.Reticle, second = null;
		float secondScale = 1;
		bool tank = name is "turret_mediumtank" or "turret_heavytank";
		// fire_change's own pictures for three guns: the tanks' and the jetter's, each with a second reticle for its second gun
		if ( tank ) (reticle, second) = ("ui_hud_reti_tank", "ui_hud_reti_tankturret");
		else if ( name == "turret_jetter_rocket" ) (reticle, second, secondScale) = ("ui_hud_reti_rockets", "ui_hud_reti_assault2", 0.8f);
		if ( string.IsNullOrEmpty( reticle ) ) return;
		var middle = GuerrillaHud.AtMiddle( new Vector2( 640, 360 ) );
		// Its reload meter: the grinder's, under the reticle (FUDGE: 10 lower for a tank, 50 for the jetter)
		if ( tank || name == "turret_jetter_rocket" ) DrawReload( ref painter, middle, Reloaded( turret, data ), tank ? 10 : 50 );
		// can_fire: our turrets' guns always can (no heat), so at ALPHA_MAX_RETIC
		WeaponHud.DrawReticle( ref painter, reticle, true );
		// reticule_target_ridingshotgun: at alpha 1 while the second gun can fire, else 0.33 (secondary_can_fire); ours: always can
		if ( second is not null ) DrawPicture( ref painter, second, middle, secondScale, Yellow );
	}

	/// <summary>
	/// accuracy_percent for these guns (0x8B3621-0x8B36A5): time_since_fired in ms over the refire delay x 1000, x 100, at most 100; 0 if it never fired.
	/// </summary>
	static float Reloaded( VehicleTurret turret, WeaponData data )
	{
		if ( turret.Owner.Scene?.GetSystem<VehicleGuns>()?.SinceFired( turret, turret.Weapon ) is not { } since ) return 0;
		return data.RefireTime > 0 ? MathF.Min( 100, since / data.RefireTime * 100 ) : 100;
	}

	/// <summary>
	/// The grinder meter (grinder_meter in reticle_main, at -61 43, alpha 0.67): two bars 3 high growing toward each other as accuracy_percent x 0.32
	/// (screen_size; reticle_main's scale is 1 at 1280 x 720), left_fill from 28 -24 and right_fill from 92 -24, each over a black shadow 1 down
	/// (left_fill_shadow at 28 -23, right_fill_shadow at 93 -23, alpha 0.5, depth 2). Its white takes reticle_main's yellow and alpha 0.9.
	/// </summary>
	static void DrawReload( ref Painter painter, Vector2 middle, float percent, float fudge )
	{
		float width = percent * 0.32f;
		if ( width <= 0 ) return;
		var group = middle + new Vector2( -61, 43 + fudge ) * GuerrillaHud.Unit;
		const float alpha = 0.67f * 0.9f;
		var shadow = Color.Black.WithAlpha( 0.5f * alpha );
		Bar( ref painter, group, new Vector2( 28, -23 ), width, true, shadow );
		Bar( ref painter, group, new Vector2( 93, -23 ), width, false, shadow );
		Bar( ref painter, group, new Vector2( 28, -24 ), width, true, Yellow.WithAlpha( alpha ) );
		Bar( ref painter, group, new Vector2( 92, -24 ), width, false, Yellow.WithAlpha( alpha ) );
	}

	/// <summary>One of the meter's bars, 3 high, from its anchor rightwards (auto_offset w) or leftwards (e).</summary>
	static void Bar( ref Painter painter, Vector2 group, Vector2 anchor, float width, bool fromLeft, Color colour )
	{
		float unit = GuerrillaHud.Unit;
		var at = group + (anchor + new Vector2( fromLeft ? 0 : -width, -1.5f )) * unit;
		GuerrillaHud.Fill( ref painter, new Rect( at, new Vector2( width, 3 ) * unit ), colour );
	}

	/// <summary>A reticle's picture by its middle at its size as WeaponHud draws them (Re-Mars-tered's are four times larger), scaled.</summary>
	static void DrawPicture( ref Painter painter, string name, Vector2 middle, float scale, Color tint )
	{
		if ( GuerrillaHud.Picture( name ) is not { } picture ) return;
		var size = picture.Size * GuerrillaHud.Unit * scale / (Edition.Ident == "rfgr" ? 4 : 1);
		painter.Texture( picture, new Rect( middle - size / 2, size ), tint );
	}
}
