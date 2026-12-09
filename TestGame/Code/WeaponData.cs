using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>One of Guerrilla's weapons, in its own numbers (the mount's WeaponTable.Listing is the list).</summary>
public sealed class WeaponData
{
	/// <summary>Values by their path, one after the other where there are more.</summary>
	public sealed class Row
	{
		readonly Dictionary<string, List<string>> _values = new();

		public void Add( string path, string value )
		{
			if ( !_values.TryGetValue( path, out var list ) ) _values[path] = list = new();
			list.Add( value );
		}

		public string Text( string path ) => _values.TryGetValue( path, out var list ) ? list[0] : null;
		/// <summary>Whether a path has a value. A loop, no lambda: flags are asked of each held weapon each frame.</summary>
		public bool Has( string path, string value )
		{
			if ( !_values.TryGetValue( path, out var list ) ) return false;
			foreach ( var each in list )
				if ( string.Equals( each, value, StringComparison.OrdinalIgnoreCase ) ) return true;
			return false;
		}
		public float Number( string path, float without = 0 ) => float.TryParse( Text( path ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : without;

		/// <summary>All the numbers at a path, in order; what isn't one is 0.</summary>
		public List<float> Numbers( string path )
		{
			var numbers = new List<float>();
			if ( !_values.TryGetValue( path, out var list ) ) return numbers;
			foreach ( var text in list ) numbers.Add( float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0 );
			return numbers;
		}
	}

	/// <summary>Something that hangs on it, or that a hand takes while reloading.</summary>
	/// <param name="Tag">Where on the weapon; empty: nowhere until then.</param>
	public sealed record Part( string Thing, string Tag, string Type );

	/// <summary>A way to strike with it.</summary>
	public sealed class Blow
	{
		public string Name { get; init; }
		/// <summary>The move's own numbers; the player's are under set/.</summary>
		public Row Row { get; init; }

		string Players( string path ) => Row.Text( $"set/{path}" ) ?? Row.Text( path );
		float Number( string path ) => float.TryParse( Players( path ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;
		public string Action => Players( "attackanim" );
		/// <summary>How it shakes the camera when it hits (CameraShake).</summary>
		public string Shake => Players( "camerashake" );
		/// <summary>In metres.</summary>
		public float Radius => Number( "hitradius" );
		public float SecondRange => Number( "secondaryimpact/hitrange" );
		public float SecondHeight => Number( "secondaryimpact/hitheight" );
		public bool KeepsFacing => Row.Has( "flags/flag", "no orient correction" );
	}

	public string Name { get; init; }
	public string Thing { get; private set; }
	public List<Part> Parts { get; } = new();
	public Row Values { get; } = new();

	public bool Flag( string name ) => Values.Has( "flags/flag", name );
	public string Class => Values.Text( "weapon_class" ) ?? "";
	public string Trigger => Values.Text( "trigger_type" ) ?? "single";
	public string Ammo => Values.Text( "ammo_type" ) ?? "";
	/// <summary>The kind of weapon its animations are for.</summary>
	public string Group => (Values.Text( "animation_group" ) ?? "default").ToLowerInvariant();
	public bool IsMelee => Ammo == "melee";
	public bool IsThrown => Ammo == "thrown";
	public bool IsFirearm => !IsMelee && !IsThrown;
	/// <summary>Whether what it fires flies; otherwise it hits at once.</summary>
	public bool HasProjectile => Ammo == "projectile";
	public bool InLeftHand => Flag( "held in left hand" );
	public bool ProjectileInOtherHand => Flag( "draw projectile in opposite hand" );
	public bool MayAim => Flag( "can fine aim" ) || Flag( "can scope" );
	public bool MayScope => Flag( "can scope" );
	public bool IsLauncher => Group is "rpg" or "arc" or "rocket launcher" or "grinder";

	public int Magazine => (int)Values.Number( "magazine_size", 1 );
	/// <summary>What there is besides the magazine, at most.</summary>
	public int Reserve => (int)Values.Number( "max_rounds" );
	/// <summary>Magazines it comes with, the one in it too.</summary>
	public int Magazines => (int)Values.Number( "num_magazines", 1 );
	/// <summary>In seconds.</summary>
	public float RefireTime => Values.Number( "default_refire_delay" ) / 1000;
	public float ReloadDelay => Values.Number( "reload_delay" ) / 1000;
	public int ShotsAtOnce => Math.Max( 1, (int)Values.Number( "shots_per_round", 1 ) );
	public float SpeedTimes => Values.Number( "player_move_speed", 1 );
	public float Zoom => Values.Number( "zoom_magnification", 1 );
	public string Explosion => Values.Text( "explosion" );
	public string Icon => Values.Text( "icon_name" );
	public string Reticle => Values.Text( "reticule_name" );
	public string FineReticle => Values.Text( "fine_aim_reticule" ) ?? Reticle;
	public string FireSound => Values.Text( "sounds/fire_sound" );
	public string DrySound => Values.Text( "sounds/no_ammo_sound" );
	/// <summary>The shake of the camera, and how far it kicks.</summary>
	public string Shake => Values.Text( "visuals/fire_camera_shake" );
	public float Kick => Values.Number( "recoil_kick" );
	public string Projectile => Values.Text( "projectile_info/model" );
	public bool ProjectileFlag( string name ) => Values.Has( "projectile_info/projectile_flags/flag", name );

	/// <summary>Its blows by when: StandingPrimary, MovingSecondary and so on.</summary>
	public Blow BlowFor( string when ) => Values.Text( $"meleeattacks/{when.ToLowerInvariant()}" ) is { } name ? Of?.Blows.GetValueOrDefault( name.ToLowerInvariant() ) : null;

	/// <summary>The list it is in.</summary>
	public List Of { get; private init; }

	/// <summary>All of them.</summary>
	public sealed class List
	{
		public Dictionary<string, WeaponData> Weapons { get; } = new();
		public Dictionary<string, Blow> Blows { get; } = new();
		public Dictionary<string, Row> Shakes { get; } = new();

		public List( string text )
		{
			Row row = null;
			WeaponData weapon = null;
			foreach ( var line in text.Split( '\n' ) )
			{
				var parts = line.TrimEnd( '\r' ).Split( '\t' );
				if ( parts.Length < 2 ) continue;
				if ( parts[0] is "weapon" or "melee" or "shake" )
				{
					weapon = null;
					row = new Row();
					if ( parts[0] == "weapon" )
					{
						Weapons[parts[1]] = weapon = new WeaponData { Name = parts[1], Thing = parts[1], Of = this };
						row = weapon.Values;
					}
					else if ( parts[0] == "melee" ) Blows[parts[1].ToLowerInvariant()] = new Blow { Name = parts[1], Row = row };
					else Shakes[parts[1].ToLowerInvariant()] = row;
				}
				else if ( weapon is not null && parts[0] == "model" ) weapon.Thing = parts[1];
				else if ( weapon is not null && parts[0] == "part" && parts.Length > 3 ) weapon.Parts.Add( new Part( parts[1], parts[2], parts[3] ) );
				else row?.Add( parts[0], parts[1] );
			}
		}
	}

	static Task<List> s_list;
	static string s_edition;

	/// <summary>The edition's, read once. Null if the mount has none.</summary>
	public static Task<List> Load()
	{
		if ( s_edition != Edition.Ident ) s_list = null;
		s_edition = Edition.Ident;
		return s_list ??= Read( Edition.Ident );
	}

	static async Task<List> Read( string edition )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( edition );
		return mount?.GetByPath( $"mount://{edition}/weapons.txt" ) is { } loader && await loader.GetOrCreate() is string list ? new List( list ) : null;
	}
}
