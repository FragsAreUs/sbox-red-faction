namespace RfgMountTest;

/// <summary>
/// What Guerrilla's HUD shows of the gun the player aims while he drives (rfg_ui_hud_reticles.lua's fire_change, fed by
/// hud_ui_weapons_process_weapon_fire_info, RM 0x8B3090, from human::get_equipped_weapon: the manned turret's). A gun that aims by itself shows
/// nothing (0x8B3443): turret::should_autoaim (RM 0xA72610) is true for a player in the driver's seat of anything but a tank (vehicle_is_tank), so
/// of what he drives only a tank's gun has a reticle. Its ammunition has no end (has_unlimited_magazine_ammo), so no rounds are shown. Ours: with
/// rfg_vehicle_gunner he aims every gun himself, so the first of his has its reticle too.
/// The overheat meter (<see cref="DrawOverheat"/>) is of the gun he operates, its reticle shown or not. Not shown: the reticle's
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
		// A gunner aims his seat's gun himself. Ours: its reticle as a standing turret's (a gunner's HUD is unread)
		if ( driver.Manned is { } manned ) return manned;
		if ( !driver.AtWheel ) return null;
		if ( !vehicle.Data.IsTank && !GuerrillaVehicle.Gunner ) return null;
		return vehicle.Turrets.FirstOrDefault( x => x.Seat == "driver" ) ?? (GuerrillaVehicle.Gunner ? vehicle.Turrets.FirstOrDefault() : null);
	}

	public static void Draw( ref Painter painter, VehicleDriver driver )
	{
		var reticle = Reticle( ref painter, driver );
		if ( driver?.Operated is { } operated ) DrawOverheat( ref painter, operated, reticle );
	}

	/// <summary>Draws the reticle of the gun he aims himself, if he does; its picture's name.</summary>
	static string Reticle( ref Painter painter, VehicleDriver driver )
	{
		if ( Aimed( driver ) is not { } turret || VehicleGuns.Data( turret.Weapon ) is not { } data ) return null;
		string name = turret.Weapon, reticle = data.Reticle, second = null;
		float secondScale = 1;
		bool tank = name is "turret_mediumtank" or "turret_heavytank";
		// fire_change's own pictures for three guns: the tanks' and the jetter's, each with a second reticle for its second gun
		if ( tank ) (reticle, second) = ("ui_hud_reti_tank", "ui_hud_reti_tankturret");
		else if ( name == "turret_jetter_rocket" ) (reticle, second, secondScale) = ("ui_hud_reti_rockets", "ui_hud_reti_assault2", 0.8f);
		if ( string.IsNullOrEmpty( reticle ) ) return null;
		var middle = GuerrillaHud.AtMiddle( new Vector2( 640, 360 ) );
		// Its reload meter: the grinder's, under the reticle (FUDGE: 10 lower for a tank, 50 for the jetter)
		if ( tank || name == "turret_jetter_rocket" ) DrawReload( ref painter, middle, Reloaded( turret, data ), tank ? 10 : 50 );
		// can_fire: not while it is overheated (weapon::can_fire); then at ALPHA_MIN_RETIC
		WeaponHud.DrawReticle( ref painter, reticle, !Hot( turret, data ).Overheated );
		// reticule_target_ridingshotgun: at alpha 1 while the second gun can fire, else 0.33 (secondary_can_fire); ours: always can
		if ( second is not null ) DrawPicture( ref painter, second, middle, secondScale, Yellow );
		return reticle;
	}

	/// <summary>Whose heat the meter shows: a gun flagged use_secondary_weapon_heat (the tanks' cannons, the jetter's rockets) shows its second gun's
	/// (hud_ui_weapons_process_weapon_fire_info RM 0x8B33F8: the coaxial machine gun's).</summary>
	static (float Percent, bool Overheated) Hot( VehicleTurret turret, WeaponData data )
	{
		var name = data.Flag( "use secondary weapon heat" ) && turret.SecondWeapon is not null ? turret.SecondWeapon : turret.Weapon;
		return turret.Owner.Scene?.GetSystem<VehicleGuns>()?.HeatOf( turret, name ) ?? (0, false);
	}

	/// <summary>The overheat meter's blink: ammo_main's alpha from 1 to 0 in this long, over and over (overheat_tween1).</summary>
	const float Blink = 0.403729f;

	/// <summary>
	/// rfg_ui_hud_reticles.lua's overheat meter (fire_change), of the gun he operates, whoever's turret it is (human::get_equipped_weapon RM 0xA7B390:
	/// the manned turret's), shown while overheat_percent, its heat x 100 cut to a whole number, is over 0, whether or not its reticle is: overheat_fill
	/// (a 1 x 1 square) over its black shadow (0.667, 1 off, behind) is overheat_percent x 0.7 wide and 5 high from its left, in the 81 x 14
	/// ui_hud_overheatbox at (-4.29, -2.93); the meter (overheat_meter) at (8.05, 5.67) in ammo_main, which sits at y 350.51 and the reticle's x plus
	/// half its width (702.18 without one), alpha 0.80. Tinted yellow (0.92, 0.80, 0) under 50, towards red from 50 to 100 (green 0.8 x (1 - (p - 50) / 50)),
	/// red (0.92, 0, 0) overheated, when ammo_main blinks (<see cref="Blink"/>). Ours: the blink starts again from 1 (loop_mode "cycle" unread);
	/// ammo_main's own yellow isn't laid over the meter's (how Vint mixes a group's tint into its children's is unread).
	/// </summary>
	public static void DrawOverheat( ref Painter painter, VehicleTurret turret, string reticle )
	{
		if ( VehicleGuns.Data( turret.Weapon ) is not { } data ) return;
		var (heat, overheated) = Hot( turret, data );
		DrawOverheat( ref painter, heat, overheated, reticle, Vector2.Zero );
	}

	/// <summary>The overheat meter of how hot a gun is; <paramref name="nudge"/> moves it from its place (fire_change's 14 right, 5 up for the repair tool).</summary>
	public static void DrawOverheat( ref Painter painter, float heat, bool overheated, string reticle, Vector2 nudge )
	{
		int percent = (int)(heat * 100);
		if ( percent <= 0 ) return;
		var tint = overheated ? new Color( 0.92f, 0, 0 ) : percent < 50 ? Yellow : new Color( 0.92f, 0.8f * (1 - (percent - 50) / 50f), 0 );
		float alpha = 0.8f;
		if ( overheated ) alpha *= 1 - Time.Now % Blink / Blink;
		float x = 702.18f;
		if ( GuerrillaHud.Picture( reticle ) is { } picture ) x = 640 + picture.Size.x / (Edition.Ident == "rfgr" ? 4 : 1) / 2;
		float unit = GuerrillaHud.Unit;
		var meter = GuerrillaHud.AtMiddle( new Vector2( x, 350.51f ) ) + (new Vector2( 8.05f, 5.67f ) + nudge) * unit;
		var fill = new Vector2( percent * 0.7f, 5 ) * unit;
		GuerrillaHud.Fill( ref painter, new Rect( meter + new Vector2( 0.667f, 1 ) * unit, fill ), Color.Black.WithAlpha( alpha ) );
		GuerrillaHud.Fill( ref painter, new Rect( meter, fill ), tint.WithAlpha( alpha ) );
		GuerrillaHud.Texture( ref painter, GuerrillaHud.Picture( "ui_hud_overheatbox" ), new Rect( meter + new Vector2( -4.29f, -2.93f ) * unit, new Vector2( 81, 14 ) * unit ), tint.WithAlpha( alpha ) );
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
