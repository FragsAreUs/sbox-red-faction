using System.Globalization;
using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>Runs the effects of what happens to Guerrilla's materials, no more of them than it would.</summary>
public sealed class HitEffects : GameObjectSystem<HitEffects>, IHitEffects
{
	const float M = 39.37f;
	/// <summary>All that is nearer is heard; small ones aren't beyond the second, nor any there that isn't seen. In metres.</summary>
	const float Near = 20, SmallWithin = 75;
	/// <summary>How far one covers others, in metres; Guerrilla has this of how big the effect looks.</summary>
	const float Covers = 1;
	/// <summary>How far a building coming down shakes the camera, in metres. Ours.</summary>
	const float CollapseShakeFalloff = 60;
	/// <summary>The seconds one that goes on does after the last touch.</summary>
	const float GoesOn = 0.5f;
	/// <summary>So many start in a frame.</summary>
	const int EachFrame = 5;

	/// <summary>How many there may be at once of those of a kind, small to large.</summary>
	static readonly int[] s_collisions = { 30, 10, 10 }, s_stress = { 10, 10, 10 }, s_load = { 10, 15, 20 };

	sealed class One
	{
		public string Effect, What;
		public int Size;
		public int[] Kind;
		public Vector3 Place;
		public Rotation? Goes;
		public float Volume, At, Until;
		/// <summary>How big it is, in metres: its visual's (<see cref="EffectLook.RadiusOf"/>).</summary>
		public float Radius = 1;
		public bool Started, First;
		public object Owner;
		public GuerrillaEffect Runs;
		public Vector3 Tint = Vector3.One;
	}

	readonly List<One> _all = new();

	public HitEffects( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 4, Update, "Guerrilla's hits" );
		s_glass ??= ReadGlass();
	}

	static bool Loops( string what ) => what is "roll" or "slide";

	static int[] KindOf( string what ) => what switch
	{
		"explode" or "load_balance" => s_load,
		"stress" or "detach" or "groan" => s_stress,
		_ => s_collisions
	};

	/// <summary>Something happens to a material.</summary>
	/// <param name="size">0 small to 2 large.</param>
	/// <param name="first">Whether it goes before others.</param>
	/// <param name="after">In how many seconds.</param>
	/// <param name="owner">What it happens to, for what goes on.</param>
	/// <param name="its">Its own effect, instead of its material's.</param>
	public bool Happens( string material, string what, int size, string shape, Vector3 place, string other = null, float volume = 1, bool first = false, float after = 0, object owner = null, Rotation? goes = null, string its = null, string texture = null )
	{
		// A building coming down shakes the camera, to nothing CollapseShakeFalloff metres away (ours: the table has no distance for it)
		if ( what == "collapse" ) CameraShakes.Near( Scene, "building_collapse", place, 1, CollapseShakeFalloff );
		if ( HitEffectLists.Now is not { } lists || (its ?? lists.EffectOf( material, what, size, shape, other )) is not { } effect ) return false;
		return Add( new One
		{
			Effect = effect,
			What = what,
			Size = size,
			Kind = KindOf( what ),
			Place = place,
			Goes = goes,
			Volume = volume,
			First = first,
			At = Time.Now + after,
			Owner = owner,
			Tint = what == "shatter" ? GlassTint( texture ) : Vector3.One,
			Radius = EffectLook.RadiusOf( Scene.GetSystem<EffectSystem>()?.VisualOf( effect ) )
		} );
	}

	static Task<Dictionary<string, Vector3>> s_glass;

	/// <summary>
	/// The tint of glass that shatters: glass.xtbl's Color (0 to 255) of its Bitmap_name, as rfg_dyn_shardify_setup (0x7393D9) has glass_get_tint
	/// (0x6ED300) look for the pane's textures in it and sets what it finds on the shatter effect; white for any other.
	/// </summary>
	static Vector3 GlassTint( string texture )
	{
		s_glass ??= ReadGlass();
		return texture is not null && s_glass.IsCompletedSuccessfully && s_glass.Result.TryGetValue( texture, out var tint ) ? tint : Vector3.One;
	}

	static async Task<Dictionary<string, Vector3>> ReadGlass()
	{
		var tints = new Dictionary<string, Vector3>( StringComparer.OrdinalIgnoreCase );
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/tables/glass.xtbl" ) is not { } loader || await loader.GetOrCreate() is not string text ) return tints;
		float C( string row, string name ) => float.TryParse( Table.First( Table.First( row, "Color" ), name ).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float x ) ? x / 255 : 1;
		foreach ( var row in Table.Elements( Table.Rows( text ), "Glass" ) )
		{
			var bitmap = Table.First( row, "Bitmap_name" ).Trim();
			int dot = bitmap.LastIndexOf( '.' );
			if ( dot > 0 ) bitmap = bitmap[..dot];
			if ( bitmap != "" ) tints.TryAdd( bitmap, new Vector3( C( row, "R" ), C( row, "G" ), C( row, "B" ) ) );
		}
		return tints;
	}

	/// <summary>
	/// What a shot or a blow hit counts as: the material Guerrilla's raycast finds on what it hit (raycast_output::add_hit RM 0x835790: an
	/// object's own get_effect_material, else its body's). A person is flesh (human::get_effect_material 0xA07EF0); a vehicle, a turret or a
	/// loose prop is what it says it is of (<see cref="IWorldSurface"/>); else what the world has there: a building's piece, a rock, the ground.
	/// </summary>
	public static (string Material, string Shape) Struck( WorldStreamer world, SceneTraceResult hit ) =>
		hit.GameObject.IsValid() && hit.GameObject.GetComponentInParent<IWorldSurface>() is null && hit.GameObject.GetComponentInParent<SkinnedModelRenderer>() is not null
			? ("flesh", "solid")
			: world?.SurfaceOf( hit ) ?? ("terrain", "solid");

	/// <summary>
	/// What a vehicle or a turret is of: Steel-Normal, each shaped by its box (rfg_material_get_shape_type 0x725810). Guerrilla's vehicles are
	/// (DEFAULT_VEHICLE_PHYSICAL_MATERIAL_NAME, vehicle_system_init 0xBB362A), and its turrets (DEFAULT_TURRET_PHYSICAL_MATERIAL_NAME,
	/// turret_system_init 0xA43C00, which set_material_properties gives each, 0xA20A8A). Null until the lists are read.
	/// </summary>
	public static (string Material, string Shape)? Steel( Model model ) =>
		HitEffectLists.Now?.OfPhysical( "Steel-Normal" ) is { } steel ? (steel, model is null ? "solid" : PieceFile.ShapeOf( model.Bounds.Size )) : null;

	/// <summary>A weapon's shot hits something.</summary>
	public void Shot( WeaponHit hit, (string Material, string Shape) on )
	{
		if ( HitEffectLists.Now?.BulletOn( hit.Weapon.Values.Text( "bullet_group" ), on.Material, on.Shape ) is { } effect )
			Scene.GetSystem<EffectSystem>()?.Run( effect, new Transform( hit.Place, EffectSystem.Upward( hit.Normal ) ) );
		Decals.Shot( Scene, hit, on );
	}

	/// <summary>Its blow does.</summary>
	public void Blow( WeaponHit hit, (string Material, string Shape) on )
	{
		if ( HitEffectLists.Now?.BlowOn( hit.Weapon.Values.Text( "melee_group" ), on.Material, on.Shape ) is { } effect )
			Scene.GetSystem<EffectSystem>()?.Run( effect, new Transform( hit.Place, EffectSystem.Upward( hit.Normal ) ) );
	}

	/// <summary>Something that moves hits something.</summary>
	/// <param name="largest">The longest side of it, in metres.</param>
	/// <param name="speed">How fast it goes against that, along it, and how it turns (the squares of them, in metres and in turns a second).</param>
	/// <param name="atRest">Whether what it hit is at rest; otherwise the energy is of both.</param>
	/// <param name="hasHit">Whether it has hit something before: it doesn't roll or slide until it has.</param>
	/// <param name="least">The least size that counts.</param>
	public bool Collide( (string Material, string Shape) a, (string Material, string Shape) b, Vector3 place, float mass, float largest, float speed, float along, float turns, bool atRest, float energy, bool hasHit, int least, object owner, HitEffectLists.Thing thing = null )
	{
		if ( HitEffectLists.Now is not { } lists ) return false;
		string what = "impact";
		int size = 0;
		if ( atRest )
		{
			if ( speed < turns ) (what, speed) = ("roll", along);
			else if ( speed < along ) (what, speed) = ("slide", along);
			if ( speed < 1 ) (what, speed) = ("shift", speed * 20);
			if ( !hasHit && Loops( what ) ) what = "impact";
			energy = mass * speed * 0.5f;
			size = lists.SizeOf( a.Material, "load_balance", largest );
		}
		int its = lists.SizeOf( a.Material, what, energy );
		if ( its < 0 && thing is { Least: >= 0 } && energy >= thing.Least ) its = 0;
		if ( its < 0 ) return false;
		size = Math.Max( size, its );
		if ( size < least ) return false;
		bool made = Happens( a.Material, what, size, a.Shape, place, b.Material, (speed / 100).Clamp( 0, 1 ), owner: owner, its: what is "impact" or "roll" or "slide" ? thing?.Impact : null );
		return made && what == "impact";
	}

	bool Add( One one )
	{
		int there = _all.Count( x => x.Kind == one.Kind && x.Size == one.Size );
		if ( there >= one.Kind[one.Size] )
		{
			if ( !one.First ) return false;
			if ( _all.Where( x => !x.Started && !x.First ).MinBy( x => x.Size ) is { } other ) _all.Remove( other );
		}
		return Seen( one ) && !Covered( one ) && Keep( one );
	}

	bool Keep( One one )
	{
		_all.Add( one );
		return true;
	}

	bool Seen( One one )
	{
		if ( !Scene.Camera.IsValid() ) return true;
		var way = one.Place - Scene.Camera.WorldPosition;
		float away = way.Length / M;
		// Any of it, by its radius (ours): a building's collapse is 10 m round, and seen beside the picture's middle
		if ( away - one.Radius < Near ) return true;
		if ( away > SmallWithin && one.Size < 1 ) return false;
		// About what the picture shows: within 60 degrees of where the camera looks, less the angle it takes up
		float off = MathF.Acos( way.Normal.Dot( Scene.Camera.WorldRotation.Forward ).Clamp( -1, 1 ) ), wide = MathF.Asin( MathF.Min( 1, one.Radius / away ) );
		return off - wide < MathF.PI / 3;
	}

	/// <summary>Whether another is so near that this one isn't needed.</summary>
	bool Covered( One one )
	{
		foreach ( var other in _all.ToList() )
		{
			if ( other.Place.Distance( one.Place ) > Covers * M ) continue;
			if ( one.First && !other.First )
			{
				if ( !other.Started ) _all.Remove( other );
				continue;
			}
			if ( one.First ) continue;
			if ( other.Started && Loops( other.What ) && other.What == one.What && other.Owner == one.Owner )
			{
				if ( other.Runs is not null ) other.Runs.Place = new Transform( one.Place );
				other.Place = one.Place;
				other.Until = Time.Now + GoesOn;
			}
			return true;
		}
		return false;
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		int begun = 0;
		foreach ( var one in _all.ToList() )
		{
			if ( one.Started )
			{
				if ( Time.Now < one.Until ) continue;
				if ( Loops( one.What ) ) one.Runs?.Stop();
				_all.Remove( one );
			}
			else if ( Time.Now >= one.At && begun < EachFrame )
			{
				begun++;
				one.Started = true;
				one.Runs = Scene.GetSystem<EffectSystem>()?.Run( one.Effect, new Transform( one.Place, one.Goes ?? Rotation.FromYaw( Game.Random.Float( 0, 360 ) ) * EffectSystem.Upward( Vector3.Up ) ), one.Volume, Loops( one.What ) );
				if ( one.Runs is not null ) one.Runs.Tint = one.Tint;
				// One played keeps its place for its radius × 0.5 s, as Guerrilla's candidate does (effect_candidate::do_frame, RM 0x72BDA8)
				one.Until = Time.Now + (Loops( one.What ) ? GoesOn : one.Radius * 0.5f);
				if ( one.Runs is null ) _all.Remove( one );
			}
		}
	}
}
