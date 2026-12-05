namespace RfgMountTest;

/// <summary>
/// What the weapon shows on the screen, as Guerrilla's HUD does (drawn by <see cref="GuerrillaHud"/>):
/// - its reticle in the middle, in Guerrilla's yellow (rfg_ui_hud_reticles: reticle_main at 640 360, reticule_target), faint when it is
///   out of ammunition; its reticles don't widen with the spread on foot, so that is only shown for testing;
/// - its ammunition just right of the reticle (ammo_main): what is in the magazine, and the rest in a box (ui_hud_reti_ammobox1 to 3 by
///   its digits), in Guerrilla's font_numbers with black shadows, red and pulsing when the magazine is low; Guerrilla's "8" turned for
///   no limit; for what is thrown only how many are left;
/// - Guerrilla's weapon select at the bottom right (rfg_ui_hud_weapon_sel): four plates in a cross, slot 1 left, 2 up, 3 right,
///   4 down, each with its weapon's icon and ammunition, the chosen one lit and larger, shown for a moment after the weapon changes.
/// </summary>
public sealed class WeaponHud : Component
{
	public PlayerWeapons Weapons { get; set; }

	/// <summary>Shows how far shots stray as a ring.</summary>
	[ConVar( "rfg_spread" )]
	public static bool ShowSpread { get; set; }

	/// <summary>Below this share of a magazine it is low (Guerrilla's reload warning comes from its game code, not read yet).</summary>
	const float Low = 0.25f;

	/// <summary>Guerrilla's yellow and its warning red (ammo_main's tints), the reticle's alpha and its alpha when it can't fire (ALPHA_MAX_RETIC, ALPHA_INACTIVE_RETIC).</summary>
	static readonly Color Yellow = new( 0.92f, 0.80f, 0 ), Warning = new( 0.75f, 0, 0 );
	const float ReticleAlpha = 0.67f, ReticleInactive = 0.15f;

	/// <summary>The weapon select's place (weapons_main, scaled 0.8) and how long it stays after a change (Guerrilla's game code decides it; ours).</summary>
	static readonly Vector2 SelectAt = new( 1064.4f, 571.201f );
	const float SelectScale = 0.8f, SelectShown = 2, SelectFade = 0.4f;

	/// <summary>The select's plates (weapon_plate_01 to 04 in weapon_plates_main at -6.2 -8), their icons, and their ammunition's backgrounds and texts (weapon_ammo_group_n + weapon_ammo_count's anchors).</summary>
	static readonly (Vector2 At, float Turn)[] Plates = { (new( -76.4f, 3.8f ), 1.5533f), (new( 0.1714f, -75.4f ), 3.1241f), (new( 79, 1.6f ), -1.5708f), (new( 2, 72 ), 0) };
	static readonly Vector2[] Icons = { new( -78.1909f, 5.2087f ), new( 0, -76 ), new( 82.4f, 2.4f ), new( 4, 76 ) };
	static readonly (Vector2 Text, Vector2 Back, float Turn, Vector2 Scale)[] Counts =
	{
		(new( -193.692f + 58.8808f, -1.8346f + 62.6628f ), new( -193.692f + 46.7801f, -1.8346f + 68.5625f ), -2.4435f, new( 1.1629f, 1.1594f )),
		(new( -131.27f + 62.723f, -179.081f + 58.5942f ), new( -131.27f + 51.9667f, -179.081f + 50.9215f ), -0.925f, new( 1.0795f, 1.1955f )),
		(new( 53.0512f + 51.0011f, -125.824f + 68.8014f ), new( 53.0512f + 59.5674f, -125.824f + 55.7009f ), 0.5934f, new( 1.0547f, 1.2059f )),
		(new( -6.0796f + 42.8352f, 57.1877f + 47.6353f ), new( -6.0796f + 60.5674f, 57.1877f + 56.7013f ), -4.119f, Vector2.One),
	};
	static readonly Vector2 PlatesAt = new( -6.2f, -8 ), CountsAt = new( 5.6664f, -4.6667f ), BackAt = new( -3.132f, -9.8312f );
	static readonly (Vector2 At, float Turn, Vector2 Scale)[] Backs =
	{
		(new( -71.336f, -47.961f ), 0, Vector2.One), (new( 56.933f, -59.9922f ), 1.5708f, Vector2.One),
		(new( -67.467f, 70.008f ), -1.5708f, new( 1.2731f, 1.2642f )), (new( 70.799f, 68.008f ), 3.1416f, Vector2.One),
	};

	PlayerWeapons.Slot _shown, _before;
	float _selectFor;

	protected override void OnUpdate()
	{
		if ( !Weapons.IsValid() ) return;
		var current = Weapons.Current;
		if ( current != _shown )
		{
			if ( _shown is not null && current is not null )
			{
				if ( _selectFor <= 0 ) _ = GuerrillaSounds.Play( "SYS_WEP_SELECT_OPEN", null );
				_selectFor = SelectShown;
				_before = _shown;
			}
			_shown = current;
		}
		else if ( _selectFor > 0 )
		{
			_selectFor -= Time.Delta;
			if ( _selectFor <= 0 ) _ = GuerrillaSounds.Play( "SYS_WEP_SELECT_CLOSE", null );
		}
	}

	public void Draw( ref Painter painter )
	{
		if ( !Weapons.IsValid() || !Scene.Camera.IsValid() ) return;
		if ( _selectFor > 0 ) DrawSelect( ref painter, (_selectFor / SelectFade).Clamp( 0, 1 ) );
		if ( Weapons.Away || Weapons.Current is not { } slot ) return;
		float unit = GuerrillaHud.Unit;
		var middle = GuerrillaHud.At( new Vector2( 640, 360 ) );
		var data = slot.Data;
		bool empty = !slot.Endless && slot.Total == 0;

		if ( !Weapons.Equipping && Picture( Weapons.Stance.Fine ? data.FineReticle : data.Reticle ) is { } reticle )
		{
			// Re-Mars-tered's pictures are larger for the same size on the screen
			var size = reticle.Size * unit / (Edition.Ident == "rfgr" ? 4 : 1);
			painter.Texture( reticle, new Rect( middle - size / 2, size ), Yellow.WithAlpha( empty ? ReticleInactive : ReticleAlpha ) );
		}
		if ( ShowSpread && data.IsFirearm )
		{
			float focal = Screen.Height / 2 / MathF.Tan( Scene.Camera.FieldOfView.DegreeToRadian() / 2 );
			float ring = focal * MathF.Tan( Weapons.Spread.Now.DegreeToRadian() );
			using ( painter.Scope() )
			{
				painter.Stroke = Stroke.Solid( Color.Yellow, 1 );
				painter.Fill = Fill.None;
				painter.Circle( middle, ring );
			}
		}
		if ( data.IsMelee ) return;
		DrawAmmo( ref painter, slot, middle );
	}

	/// <summary>The ammunition by the reticle (ammo_main at 702.185 350.506; its texts at 0.9 x 0.7, shadows 1, 1.5 down right).</summary>
	void DrawAmmo( ref Painter painter, PlayerWeapons.Slot slot, Vector2 middle )
	{
		float unit = GuerrillaHud.Unit;
		var main = middle + new Vector2( 62.185f, -9.494f ) * unit;
		var data = slot.Data;
		var textScale = new Vector2( 0.9f, 0.7f );
		var shadow = new Vector2( 1, 1.5f );
		bool low = data.IsThrown ? slot.Total == 0 : !slot.Endless && slot.Magazine < data.Magazine * Low;
		// Guerrilla pulses its reload warning; the alpha 0.875 otherwise (0.8 in its script)
		var tint = low ? Warning.WithAlpha( 0.6f + 0.4f * MathF.Cos( RealTime.Now * MathF.Tau * 2 ) ) : Yellow.WithAlpha( 0.8f );

		if ( slot.Endless )
		{
			// No limit: its "8" turned a quarter (ammo_text_nolimit)
			using ( painter.Scope() )
			{
				var at = main + new Vector2( 18.5317f, 8.5106f ) * unit;
				painter.Transform = Matrix.CreateRotationZ( 90, new Vector3( at.x, at.y, 0 ) );
				GuerrillaHud.Text( ref painter, "font_numbers", "8", at, 0, Vector2.One, tint, new Vector2( 0, 1.7f ) );
			}
			return;
		}
		int rest = data.IsThrown ? slot.Total : slot.Reserve;
		if ( data.IsThrown )
		{
			GuerrillaHud.Text( ref painter, "font_numbers", rest.ToString(), main + new Vector2( 40, 7.47f ) * unit, 1, textScale, tint, shadow );
			return;
		}
		// The box by the rest's digits, and where the magazine's count ends left of it (rfg_ui_hud_reticles.lua, fire_change)
		var (box, width, magazineRight, restAt) = rest < 10 ? ("ui_hud_reti_ammobox1", 23f, 40f, 0f) : rest < 100 ? ("ui_hud_reti_ammobox2", 37f, 36f, 0f) : rest < 200 ? ("ui_hud_reti_ammobox3", 45f, 33f, -3f) : ("ui_hud_reti_ammobox3", 45f, 30f, 0f);
		GuerrillaHud.Text( ref painter, "font_numbers", slot.Magazine.ToString(), main + new Vector2( magazineRight, 7.47f ) * unit, 1, textScale, tint, shadow );
		var boxAt = main + new Vector2( 60.066f, 8 ) * unit;
		var boxSize = new Vector2( width, 26 ) * unit;
		if ( Picture( box ) is { } picture ) painter.Texture( picture, new Rect( boxAt - boxSize / 2, boxSize ), tint );
		GuerrillaHud.Text( ref painter, "font_numbers", rest.ToString(), boxAt + new Vector2( restAt + 1, -0.5f ) * unit, 0, textScale, tint, shadow );
	}

	/// <summary>Guerrilla's weapon select: its backgrounds, the plates dim (0.5) but the chosen one lit and 1.1 times as big, its highlight behind it, the icons at 0.7 (0.9 chosen, 0.8 the one before) and each slot's ammunition in its colour.</summary>
	void DrawSelect( ref Painter painter, float alpha )
	{
		float unit = GuerrillaHud.Unit * SelectScale;
		var main = GuerrillaHud.At( SelectAt, true );
		Vector2 At( Vector2 at ) => main + at * unit;
		var white = Color.White.WithAlpha( alpha );
		if ( Picture( "ui_hud_weapon_bg" ) is { } back )
			foreach ( var (at, turn, scale) in Backs )
				GuerrillaHud.Picture( ref painter, back, At( BackAt + at ), new Vector2( 143, 118 ) * scale * unit, turn, white );

		int chosen = Weapons.Slots.IndexOf( Weapons.Current ), before = Weapons.Slots.IndexOf( _before );
		var plate = Picture( "ui_hud_weapon_plate" );
		if ( chosen is >= 0 and < 4 && plate is not null )
		{
			float pulse = 0.6f + 0.4f * MathF.Cos( RealTime.Now * MathF.Tau );
			// The highlight turned for its slot (handle_highlight: 90, 180, 270 degrees, 0 for the fourth)
			GuerrillaHud.Picture( ref painter, plate, At( PlatesAt + Plates[chosen].At ), new Vector2( 106, 121 ) * 1.2167f * 1.1f * unit, (chosen + 1) % 4 * MathF.PI / 2, white.WithAlpha( alpha * pulse ) );
		}
		for ( int n = 0; n < 4; n++ )
		{
			bool lit = n == chosen;
			var tint = (lit ? Color.White : new Color( 0.5f, 0.5f, 0.5f )).WithAlpha( alpha );
			GuerrillaHud.Picture( ref painter, plate, At( PlatesAt + Plates[n].At ), new Vector2( 106, 121 ) * (lit ? 1.1f : 1) * unit, Plates[n].Turn, tint );
			if ( n >= Weapons.Slots.Count ) continue;
			var slot = Weapons.Slots[n];
			if ( Picture( slot.Data.Icon ) is { } icon )
			{
				float scale = lit ? 0.9f : n == before ? 0.8f : 0.7f;
				GuerrillaHud.Picture( ref painter, icon, At( PlatesAt + Icons[n] ), 78 * scale * unit, 0, tint );
			}
			var (text, behind, turn, stretch) = Counts[n];
			if ( slot.Data.IsMelee ) continue;
			GuerrillaHud.Picture( ref painter, Picture( "ui_hud_weapon_number_bg" ), At( CountsAt + behind ), new Vector2( 70, 96 ) * stretch * unit, turn, white );
			var colour = new Color( 0.7843f, 0.6039f, 0.0196f, alpha );
			if ( slot.Endless )
			{
				using ( painter.Scope() )
				{
					var at = At( CountsAt + text );
					painter.Transform = Matrix.CreateRotationZ( 90, new Vector3( at.x, at.y, 0 ) );
					GuerrillaHud.Text( ref painter, "font_numbers", "8", at, 0, new Vector2( SelectScale ), colour );
				}
			}
			else GuerrillaHud.Text( ref painter, "font_numbers", slot.Total.ToString(), At( CountsAt + text ), 0, new Vector2( SelectScale ), colour );
		}
	}

	static Texture Picture( string name ) => string.IsNullOrEmpty( name ) || name == "none" ? null : HudPictures.Get( $"pictures/{name.ToLowerInvariant()}" );
}
