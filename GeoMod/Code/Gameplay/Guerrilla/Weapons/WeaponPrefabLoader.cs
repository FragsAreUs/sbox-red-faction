using System.Globalization;

namespace GeoMod.Guerrilla;

/// <summary>
/// One of Guerrilla's guns or weapons that strike as a prefab for games that hold s&amp;box's weapons, such as Sandbox (which lists those tagged
/// "weapon"): entities/weapons/(name).prefab. It lies about with its model and a box around it, and is a <see cref="GuerrillaWeapon"/> or
/// <see cref="GuerrillaMelee"/> with weapons.xtbl's values. What it throws, launches, welds or mends isn't here yet.
/// </summary>
public class WeaponPrefabLoader : ResourceLoader<GuerrillaMount>
{
	/// <summary>
	/// Guerrilla's damage in s&amp;box's: most of Guerrilla's people have 400 hit points (character.xtbl's max_hit_points, 95 of its 152 rows), and
	/// s&amp;box's players and Sandbox's NPCs 100.
	/// </summary>
	const float Damage = 100f / 400;

	readonly WeaponTable.Weapon _weapon;
	readonly WeaponLoader _model;
	readonly Dictionary<string, string> _values;
	PrefabFile _prefab;

	/// <param name="model">The loader of its model, weapons/(thing).vmdl, whose places (tags.txt) it is held by.</param>
	public WeaponPrefabLoader( WeaponTable.Weapon weapon, WeaponLoader model )
	{
		_weapon = weapon;
		_model = model;
		_values = WeaponTable.Values( weapon.Row );
	}

	/// <summary>Whether it is a weapon this can make: a gun (Ammo_Type bullet) or one that strikes (melee).</summary>
	public static bool Makes( WeaponTable.Weapon weapon ) => WeaponTable.Values( weapon.Row ).GetValueOrDefault( "ammo_type" )?.Trim().ToLowerInvariant() is "bullet" or "melee";

	bool IsMelee => Text( "ammo_type" ) == "melee";

	string Text( string path ) => _values.GetValueOrDefault( path )?.Trim().ToLowerInvariant();

	float Number( string path, float without = 0 ) =>
		float.TryParse( _values.GetValueOrDefault( path ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : without;

	string ModelPath => $"mount://{Host.Ident}/weapons/{_weapon.Thing.Name}.vmdl";

	/// <summary>Its name in the menus: its own, in words.</summary>
	string Title => CultureInfo.InvariantCulture.TextInfo.ToTitleCase( _weapon.Name.Replace( '_', ' ' ) );

	protected override object Load()
	{
		var model = Model.Load( ModelPath );
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", Title ).WithMetadata( "PreviewModel", ModelPath );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, Title );
			root.NetworkMode = NetworkMode.Object;
			root.Tags.Add( "removable" );
			var renderer = root.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = false;
			GuerrillaWeapon weapon = IsMelee ? root.AddComponent<GuerrillaMelee>() : root.AddComponent<GuerrillaWeapon>();
			Set( weapon, model );
			if ( weapon is GuerrillaMelee melee ) SetBlows( melee );
			else SetShots( weapon );
			var box = root.AddComponent<BoxCollider>();
			box.Scale = model.Bounds.Size;
			box.Center = model.Bounds.Center;
			root.AddComponent<Rigidbody>();
		}
		return _prefab = builder.Create();
	}

	/// <summary>What all of them have: their model and where it is held, how they are held, their picture and their sound.</summary>
	void Set( GuerrillaWeapon weapon, Model model )
	{
		weapon.Mount = Host.Ident;
		weapon.ModelPath = ModelPath;
		weapon.DisplayName = Title;
		if ( Text( "icon_name" ) is { Length: > 0 } icon && Texture.Load( $"mount://{Host.Ident}/pictures/{icon}.vtex" ) is { IsError: false } picture )
			weapon.DisplayIcon = picture;
		// Its reticle (Reticule_Name; Fine_Aim_Reticule is for aiming down, which Sandbox's weapons don't)
		if ( Text( "reticule_name" ) is { Length: > 0 } reticle && Texture.Load( $"mount://{Host.Ident}/pictures/{reticle}.vtex" ) is { IsError: false } shape )
			weapon.Reticle = shape;
		// Range_Red: "Range in which the target must be for the reticle to appear red." (its description in weapons.xtbl)
		weapon.ReticleReach = Number( "range_red" ) * Units.Inches;
		weapon.FlashesThrice = _weapon.Name == "shotgun";

		var places = Places( model );
		weapon.Grip = places.GetValueOrDefault( "weapon_handle", Transform.Zero );
		weapon.Muzzle = places.GetValueOrDefault( "muzzle_flash", new Transform( weapon.Grip.Position + Vector3.Forward * model.Bounds.Maxs.x ) );

		// Its Animation_Group is how Guerrilla's people hold it: s&box's names for the same
		weapon.HoldBone = "hold_r";
		(weapon.HoldType, weapon.Handedness) = Text( "animation_group" ) switch
		{
			"revolver" => (WeaponHolds.Pistol, BaseCombatWeapon.WeaponHandedness.Right),
			"shotgun" => (WeaponHolds.Shotgun, BaseCombatWeapon.WeaponHandedness.Both),
			"hammer" or "gutter" => (WeaponHolds.MeleeTwoHanded, BaseCombatWeapon.WeaponHandedness.Both),
			_ => (WeaponHolds.Rifle, BaseCombatWeapon.WeaponHandedness.Both),
		};
		// Ours: how long it takes to take it out
		weapon.DeployTime = 0.3f;
		weapon.AnimationGroup = Text( "animation_group" );
		weapon.InLeftHand = _values.ContainsKey( "flags/flag:held in left hand" );

		// Where Sandbox's hotbar has it: with Sandbox's own of the same kind (their prefabs' PreferredSlot: 0 the crowbar and fists, 1 the
		// pistols, 2 the M4 and MP5, 3 the shotgun and sniper rifle), after them
		weapon.PreferredSlot = IsMelee ? 0 : Text( "animation_group" ) switch
		{
			"revolver" => 1,
			"shotgun" => 3,
			_ => _values.ContainsKey( "flags/flag:can scope" ) ? 3 : 2,
		};
		weapon.SlotOrder = 10;

		// Guerrilla's player hears his own shots' sound, never placed; everyone else hears another from the gun
		weapon.OwnSound = Cue( "sounds/fire_sound" );
		weapon.OthersSound = Cue( "sounds/npc_fire_sounds/npc_fire_sound" );
	}

	/// <summary>The sound one of its values names, as a shot plays it; none if it names none the mount has.</summary>
	GuerrillaWeapon.Cue Cue( string path )
	{
		if ( Text( path ) is not { Length: > 0 } name ) return default;
		if ( Host.Sounds.FirstOrDefault( x => string.Equals( x.Name, name, StringComparison.OrdinalIgnoreCase ) ) is not { } cue )
		{
			Log.Warning( $"{_weapon.Name}: no sound {name}" );
			return default;
		}
		var sound = Host.SoundOf( cue );
		return new GuerrillaWeapon.Cue
		{
			Name = cue.Name,
			Waves = Math.Max( 1, sound?.Waves.Count ?? 1 ),
			Volume = Math.Clamp( cue.Gain * MathF.Pow( 10, (sound?.Decibels ?? 0) / 20 ), 0, 1 ),
			Pitch = MathF.Pow( 2, (sound?.Cents ?? 0) / 1200 ),
			// Flag 1: never placed (SoundCue's); its distances are then 1 m and 1 m
			Reach = (cue.Flags & 1) != 0 ? 0 : cue.Max > 0 ? cue.Max : Number( "sounds/sound_radius", 50 ),
			Loops = cue.Loops,
		};
	}

	/// <summary>A gun's magazine, rate and bullets.</summary>
	void SetShots( GuerrillaWeapon gun )
	{
		gun.UsesAmmo = true;
		gun.UsesClips = true;
		gun.ClipMaxSize = Math.Max( 1, (int)Number( "magazine_size", 1 ) );
		// No ammunition type: what it has besides its magazine never runs out
		gun.PrimaryAutomatic = Text( "trigger_type" ) == "automatic";
		gun.PrimaryDelay = Number( "default_refire_delay" ) / 1000;
		// Ours: Guerrilla's reloads last as long as their animations
		gun.ReloadTime = 2;
		int pellets = Math.Max( 1, (int)Number( "shots_per_round", 1 ) );
		// Damage at its nearest (Damage_Scaling_Min's), to anyone but the player; spread in degrees: a volley's pellets in its Fire_Cone_Angle, a
		// bullet from Spread_Min to Spread_Max as it fires and back in To_Spread_Min milliseconds
		float least = Number( "spread_min" ), most = Number( "spread_max", least );
		gun.Ballistics = new BaseCombatWeapon.BallisticConfig
		{
			Damage = Number( "damage_scaling_min/npc_damage", Number( "damage_scaling_max/npc_damage" ) ) * Damage,
			Pellets = pellets,
			Range = Number( "range_max", 100 ) * Units.Inches,
			Radius = 1,
			// Sandbox's own rifle's push
			Force = 300,
			SpreadBase = new Vector2( pellets > 1 ? Number( "fire_cone_angle", least ) : least ),
			SpreadGrowth = new Vector2( pellets > 1 ? 0 : MathF.Max( 0, most - least ) ),
			SpreadRecovery = Number( "to_spread_min", 500 ) / 1000,
		};

		// NPCs fight with it between its Min_ and Max_Engagement_Distance
		gun.UsableByNpcs = true;
		var npc = gun.Npc;
		npc.MinRange = Number( "min_engagement_distance" ) * Units.Inches;
		npc.MaxRange = Number( "max_engagement_distance", 20 ) * Units.Inches;
		// Ours: bursts as long as its trigger lets it, with a rest between
		(npc.BurstMin, npc.BurstMax) = gun.PrimaryAutomatic ? (3, 8) : (1, 2);
		(npc.RestMin, npc.RestMax) = (0.4f, 1.2f);
		if ( npc.SpreadScale <= 0 ) npc.SpreadScale = 1;
		gun.Npc = npc;
	}

	/// <summary>The blows it strikes, standing, with each button.</summary>
	void SetBlows( GuerrillaMelee melee )
	{
		melee.UsesAmmo = false;
		melee.UsesClips = false;
		// Ours: a swing of Guerrilla's lasts as long as its animation
		melee.PrimaryDelay = melee.SecondaryDelay = 0.9f;
		melee.First = Blow( Text( "meleeattacks/standingprimary" ) );
		melee.Second = Blow( Text( "meleeattacks/standingsecondary" ) ?? Text( "meleeattacks/standingtertiary" ) );
		melee.AttackDamageTags = new TagSet();
		melee.AttackDamageTags.Add( "melee" );
	}

	/// <summary>A blow of melee.xtbl's as the player strikes it: its own values, those of the player's set first.</summary>
	GuerrillaMelee.Blow Blow( string name )
	{
		if ( string.IsNullOrEmpty( name ) || WeaponTable.Blow( Host.TableText, name ) is not { } row ) return default;
		float Value( string path, float without = 0 )
		{
			foreach ( var at in new[] { "set/" + path, path } )
				if ( float.TryParse( row.GetValueOrDefault( at ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ) return value;
			return without;
		}
		return new GuerrillaMelee.Blow
		{
			Reach = Value( "hitrange", 1.5f ) * Units.Inches,
			Radius = Value( "hitradius", 0.25f ) * Units.Inches,
			Damage = Value( "damage/npcdamage", Value( "damage/defaultdamage", Value( "defaultdamage/npcdamage" ) ) ) * Damage,
			Force = Value( "impactforce" ),
		};
	}

	/// <summary>Where the places on its model are on the model as it is made (as tags.txt lists them, each from its bone).</summary>
	Dictionary<string, Transform> Places( Model model )
	{
		var bones = model.Bones?.AllBones ?? (IReadOnlyList<BoneCollection.Bone>)Array.Empty<BoneCollection.Bone>();
		Transform Rest( int bone ) => bone < 0 || bone >= bones.Count ? Transform.Zero : Rest( bones[bone].Parent?.Index ?? -1 ).ToWorld( bones[bone].LocalTransform );
		var places = new Dictionary<string, Transform>();
		foreach ( var line in (_model.ReadTags() ?? "").Split( '\n' ) )
		{
			var parts = line.Split( '\t' );
			if ( parts.Length < 9 ) continue;
			float F( int n ) => float.Parse( parts[n], CultureInfo.InvariantCulture );
			var place = new Transform( new Vector3( F( 2 ), F( 3 ), F( 4 ) ), new Rotation( F( 5 ), F( 6 ), F( 7 ), F( 8 ) ) );
			places.TryAdd( parts[0], Rest( int.Parse( parts[1], CultureInfo.InvariantCulture ) ).ToWorld( place ) );
		}
		return places;
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( _prefab );
		_prefab = null;
		base.Shutdown();
	}
}
