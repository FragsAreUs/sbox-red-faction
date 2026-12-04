using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// What the weapon shows on the screen: Guerrilla's reticle and icon of it, and its ammunition. Where they are is this game's own; sizes are for a screen
/// 720 high, as Guerrilla's pictures are. Its reticles don't widen with the spread on foot, so that is only shown for testing.
/// </summary>
public sealed class WeaponHud : Component
{
	public PlayerWeapons Weapons { get; set; }

	/// <summary>Shows how far shots stray as a ring.</summary>
	[ConVar( "rfg_spread" )]
	public static bool ShowSpread { get; set; }

	/// <summary>Below this share of a magazine it is low.</summary>
	const float Low = 0.25f;

	readonly Dictionary<string, Texture> _pictures = new();
	string _edition;

	Texture Picture( string name )
	{
		if ( string.IsNullOrEmpty( name ) || name == "none" ) return null;
		if ( _edition != Edition.Ident ) _pictures.Clear();
		_edition = Edition.Ident;
		if ( _pictures.TryGetValue( name, out var picture ) ) return picture;
		_pictures[name] = null;
		_ = Load( name );
		return null;
	}

	async Task Load( string name )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/pictures/{name.ToLowerInvariant()}.vtex" ) is { } loader && await loader.GetOrCreate() is Texture picture ) _pictures[name] = picture;
	}

	protected override void OnUpdate()
	{
		if ( !Weapons.IsValid() || Weapons.Away || Weapons.Current is not { } slot || !Scene.Camera.IsValid() ) return;
		var hud = Scene.Camera.Hud;
		float scale = Screen.Height / 720, width = Screen.Width, height = Screen.Height;
		var data = slot.Data;
		var centre = new Vector2( width / 2, height / 2 );

		if ( !Weapons.Equipping && Picture( Weapons.Stance.Fine ? data.FineReticle : data.Reticle ) is { } reticle )
		{
			// Re-Mars-tered's pictures are larger for the same size on the screen
			var size = reticle.Size * scale / (Edition.Ident == "rfgr" ? 4 : 1);
			hud.DrawTexture( reticle, new Rect( centre - size / 2, size ), Color.White );
		}
		if ( ShowSpread && data.IsFirearm )
		{
			float focal = height / 2 / MathF.Tan( Scene.Camera.FieldOfView.DegreeToRadian() / 2 );
			float ring = focal * MathF.Tan( Weapons.Spread.Now.DegreeToRadian() );
			for ( int n = 0; n < 32; n++ ) hud.DrawLine( centre + At( n, ring ), centre + At( n + 1, ring ), 1, Color.Yellow );
		}

		float right = width - 40 * scale, bottom = height - 40 * scale;
		if ( Picture( data.Icon ) is { } icon )
		{
			var size = new Vector2( 78, 78 ) * scale;
			hud.DrawTexture( icon, new Rect( new Vector2( right - size.x, bottom - size.y ), size ), Color.White );
		}
		if ( data.IsMelee || slot.Endless ) return;
		// What is thrown has no magazine: all of it is shown
		int shown = data.IsThrown ? slot.Total : slot.Magazine;
		bool low = data.IsThrown ? shown == 0 : shown < data.Magazine * Low;
		var at = new Rect( right - 260 * scale, bottom - 64 * scale, 170 * scale, 40 * scale );
		hud.DrawText( shown.ToString(), 36 * scale, low ? Color.Red : Color.White, at, TextFlag.RightCenter );
		if ( data.IsThrown ) return;
		at.Top += 36 * scale;
		at.Bottom += 24 * scale;
		hud.DrawText( slot.Reserve.ToString(), 20 * scale, Color.White.WithAlpha( 0.8f ), at, TextFlag.RightCenter );
	}

	static Vector2 At( int n, float ring ) => new Vector2( MathF.Cos( n * MathF.PI / 16 ), MathF.Sin( n * MathF.PI / 16 ) ) * ring;
}
