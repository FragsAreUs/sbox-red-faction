using System.Globalization;
using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's decals: the holes shots leave (rfg_bullet_groups.xtbl's Bullet_Hole) and the marks of explosions (rfg_effect_materials.xtbl's
/// blast_decal of what it is on, explosions.xtbl's Blast_decal_radius), as decal_info.xtbl has them: each its material (Material/Filename,
/// the mount's materials/(it).txt, of which the colour, normal map and Diffuse_Color are used), its Width and Length, and Depth, in metres.
/// Every one of them stays (Life_Time -1); s&amp;box takes away the oldest when there are too many.
/// A blast's mark is only made if its radius is Blast_decal_min_radius or more, and on what is Blast_decal_min_bbox_dim across (tweak_table.xtbl).
/// Ours: a blast without Blast_decal_radius has its explosion's radius; its mark is Width by Length times its radius; each is turned at random
/// about where it faces; one on something that moves goes with it, and people get none.
/// </summary>
public sealed class Decals : GameObjectSystem
{
	const float M = 39.37f;

	/// <summary>
	/// How much of a bullet hole's colour covers the ground. Ours, matched by eye: Guerrilla's holes show their whole colour on
	/// buildings and things (the metal one's silver rim, dark dots on walls) but are faint on the ground, though the dirt one's colour
	/// is dark brown and nearly opaque (vfx_dirt_bullet_decal); how its ground shader takes decals isn't known.
	/// </summary>
	const float GroundColour = 0.35f;

	/// <summary>Whether shots and explosions leave marks. Ours.</summary>
	[ConVar( "rfg_decals", ConVarFlags.Saved )]
	public static bool Shown { get; set; } = true;

	/// <summary>One of decal_info.xtbl.</summary>
	sealed record Info( string Material, float Width, float Length, float Depth );

	sealed class Tables
	{
		public readonly Dictionary<string, Info> Infos = new( StringComparer.OrdinalIgnoreCase );
		/// <summary>The blast decal of each material.</summary>
		public readonly Dictionary<string, string> Blasts = new( StringComparer.OrdinalIgnoreCase );
		/// <summary>The blast decal radius of explosions that have one.</summary>
		public readonly Dictionary<string, float> Radii = new( StringComparer.OrdinalIgnoreCase );
		public float LeastRadius, LeastSize;
		public Sandbox.Mounting.BaseGameMount Mount;
	}

	static Task<Tables> s_tables;
	static readonly Dictionary<string, Task<DecalDefinition>> s_looks = new( StringComparer.OrdinalIgnoreCase );

	public Decals( Scene scene ) : base( scene ) { }

	/// <summary>Forgets what was read, for a mount that was read again.</summary>
	public static void Forget()
	{
		s_tables = null;
		s_looks.Clear();
	}

	static float Number( string text, float without ) =>
		float.TryParse( text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : without;

	static async Task<Tables> Read()
	{
		var tables = new Tables();
		tables.LeastRadius = await PlayerWeapons.Tweak( "Blast_decal_min_radius", 0.5f );
		tables.LeastSize = await PlayerWeapons.Tweak( "Blast_decal_min_bbox_dim", 2 );
		tables.Mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		async Task<string> Text( string table ) =>
			tables.Mount?.GetByPath( $"mount://{Edition.Ident}/tables/{table}" ) is { } loader && await loader.GetOrCreate() is string text ? text : null;
		foreach ( var row in Table.Elements( Table.Rows( await Text( "decal_info.xtbl" ) ), "Decal_Info" ) )
		{
			var file = Table.First( Table.First( row, "Material" ), "Filename" ).Trim();
			if ( file == "" ) continue;
			tables.Infos[Table.First( row, "Name" ).Trim()] = new Info( file[..file.LastIndexOf( '.' )],
				Number( Table.First( row, "Width" ), 0.1f ), Number( Table.First( row, "Length" ), 0.1f ), Number( Table.First( row, "Depth" ), 0.2f ) );
		}
		foreach ( var row in Table.Elements( Table.Rows( await Text( "rfg_effect_materials.xtbl" ) ), "Material" ) )
			if ( Table.First( row, "blast_decal" ).Trim() is { Length: > 0 } decal ) tables.Blasts[Table.First( row, "Name" ).Trim()] = decal;
		foreach ( var table in new[] { "explosions.xtbl", "dlc01_explosions.xtbl" } )
			foreach ( var row in Table.Elements( Table.Rows( await Text( table ) ), "Explosion" ) )
				if ( Table.First( row, "Blast_decal_radius" ).Trim() is { Length: > 0 } radius )
					tables.Radii.TryAdd( Table.First( row, "Name" ).Trim(), Number( radius, 0 ) );
		return tables;
	}

	/// <summary>How a decal looks, from its material: its colour texture, normal map and colour.</summary>
	/// <param name="mix">How much of its colour covers what it is on.</param>
	static async Task<DecalDefinition> Look( Tables tables, Info info, float mix )
	{
		if ( tables.Mount?.GetByPath( $"mount://{Edition.Ident}/materials/{info.Material}.txt" ) is not { } loader || await loader.GetOrCreate() is not string text )
			return null;
		string color = null, normal = null;
		var tint = Color.White;
		foreach ( var line in text.Split( '\n' ) )
		{
			var p = line.Trim().Split( '\t' );
			if ( p.Length < 3 ) continue;
			if ( p[0] == "texture" && p[1].Equals( "Normal_Map", StringComparison.OrdinalIgnoreCase ) ) normal ??= p[2];
			// The other one that isn't a layer: its slot's name isn't known, as its hash isn't
			else if ( p[0] == "texture" && !p[1].StartsWith( "Decal_Map", StringComparison.OrdinalIgnoreCase ) ) color ??= p[2];
			else if ( p[0] == "constant" && p[1].Equals( "Diffuse_Color", StringComparison.OrdinalIgnoreCase ) && p[2].Split( ' ' ) is { Length: 3 } c )
				tint = new Color( Number( c[0], 1 ), Number( c[1], 1 ), Number( c[2], 1 ) );
		}
		if ( Texture( tables, color ) is not { } colour ) return null;
		// A definition's Width and Height (16 unless set) multiply the Decal's Size: ours give it in world units
		return new DecalDefinition { ColorTexture = colour, NormalTexture = Texture( tables, normal ), Tint = tint, Width = 1, Height = 1, ColorMix = mix };
	}

	static Texture Texture( Tables tables, string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return null;
		var path = $"mount://{Edition.Ident}/textures/{name}.vtex";
		var texture = tables.Mount?.GetByPath( path ) is null ? null : Sandbox.Texture.Load( path, false );
		return texture is { IsValid: true } ? texture : null;
	}

	/// <summary>Puts a decal on what is at a place.</summary>
	/// <param name="normal">Which way the surface faces.</param>
	/// <param name="on">What it is on, if it is an object: it goes with it.</param>
	/// <param name="times">How much bigger than decal_info.xtbl has it.</param>
	/// <param name="mix">How much of its colour covers what it is on.</param>
	static async void Put( Scene scene, string name, Vector3 place, Vector3 normal, GameObject on, float times = 1, float mix = 1 )
	{
		if ( !Shown || string.IsNullOrEmpty( name ) ) return;
		var tables = await (s_tables ??= Read());
		if ( !tables.Infos.TryGetValue( name, out var info ) ) return;
		string key = mix < 1 ? $"{name} {mix}" : name;
		if ( !s_looks.TryGetValue( key, out var task ) ) s_looks[key] = task = Look( tables, info, mix );
		if ( await task is not { } look || !scene.IsValid() ) return;
		// Here too, as one kept from before (the looks outlive a hotload) may still be 16 by 16
		if ( look.Width != 1 || look.Height != 1 ) (look.Width, look.Height) = (1, 1);
		if ( look.ColorMix != mix ) look.ColorMix = mix;
		if ( on.IsValid() && (!on.Active || on.Components.Get<SkinnedModelRenderer>( FindMode.EverythingInSelfAndAncestors ) is not null) ) return;
		var decal = scene.CreateObject();
		decal.Name = name;
		decal.WorldPosition = place;
		decal.WorldRotation = Rotation.LookAt( -normal ) * Rotation.FromRoll( Game.Random.Float( 0, 360 ) );
		if ( on.IsValid() ) decal.SetParent( on, true );
		var made = decal.AddComponent<Decal>();
		made.Decals = new List<DecalDefinition> { look };
		made.Size = new Vector2( info.Width, info.Length ) * times * M;
		made.Depth = info.Depth * times * M;
		made.Transient = true;
		// s&box fades one by the angle to the surface's normal-mapped normal; it faces the surface already (Guerrilla's slope fade,
		// Slope_Fade_Start and _End, isn't used)
		made.AttenuationAngle = 0;
	}

	/// <summary>A shot leaves its hole.</summary>
	public static void Shot( Scene scene, WeaponHit hit, (string Material, string Shape) on )
	{
		if ( HitEffectLists.Now?.HoleOn( hit.Weapon.Values.Text( "bullet_group" ), on.Material, on.Shape ) is not { } hole ) return;
		// The ground: not a building's piece nor a thing that says what it is made of
		bool ground = scene.GetAllComponents<WorldStreamer>().FirstOrDefault()?.PieceOf( hit.Shape ) is null
			&& (!hit.Object.IsValid() || hit.Object.Components.Get<IWorldSurface>( FindMode.EverythingInSelfAndAncestors ) is null);
		Put( scene, hole, hit.Place, hit.Normal, hit.Object, 1, ground ? GroundColour : 1 );
	}

	/// <summary>An explosion leaves its mark on what it is on.</summary>
	/// <param name="place">Where it is, its forward away from what it is on.</param>
	/// <param name="material">What it is on, if that is known.</param>
	public static async void Blast( Scene scene, Explosions.Kind kind, Transform place, string material )
	{
		if ( !Shown ) return;
		var tables = await (s_tables ??= Read());
		float radius = tables.Radii.GetValueOrDefault( kind.Name, kind.Radius );
		if ( radius < tables.LeastRadius || !scene.IsValid() ) return;
		var at = place.Position + place.Rotation.Forward * 0.1f * M;
		var hit = scene.Trace.Ray( at, at - place.Rotation.Forward * radius * M ).IgnoreDynamic().Run();
		if ( !hit.Hit ) hit = scene.Trace.Ray( place.Position + Vector3.Up * 0.1f * M, place.Position - Vector3.Up * radius * M ).IgnoreDynamic().Run();
		if ( !hit.Hit ) return;
		if ( hit.GameObject.IsValid() && hit.GameObject.GetBounds().Size is var size && MathF.Max( size.x, MathF.Max( size.y, size.z ) ) < tables.LeastSize * M ) return;
		var decal = tables.Blasts.GetValueOrDefault( material ?? "", "blast_decal" );
		Put( scene, decal, hit.HitPosition, hit.Normal, hit.GameObject, radius );
	}
}
