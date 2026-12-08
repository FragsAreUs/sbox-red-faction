using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's weapons lying about: what the zones place as objects of class weapon (their weapon_type), the propane tanks most of all. Each is its weapon's
/// Item_3d, the row of items_3d.xtbl of that name: its model, its Mass, and its Damage_Info (Hitpoints, and what damages it), and it goes off with its
/// Explosion once those are gone. Mason picks one up with the use key (WeaponPicker); one he sets down lies where he put it.
/// </summary>
public sealed class LooseWeapons : GameObjectSystem<LooseWeapons>
{
	const float M = 39.37f;

	/// <summary>One of items_3d.xtbl's rows, what a weapon lying about is.</summary>
	/// <param name="Damaged">Its Damage_Info flags: damaged_by_bullets, damaged_by_explosions, damaged_by_melee, damaged_by_vehicles, can_explode.</param>
	/// <param name="Touch">Its Touch_Script: ask_pickup (the use key picks it up), give_item (touching it gives it).</param>
	/// <param name="Spin">With its flag spin, the seconds it takes to turn once (Spin_Time); else 0.</param>
	public sealed record Item( string Name, float Mass, int Health, string Explosion, HashSet<string> Damaged, string Touch, float Spin, string TouchSound )
	{
		/// <summary>Touching it gives it (item_touch_give_item, 0xABA110).</summary>
		public bool Gives => Touch == "give_item";
	}

	/// <summary>A weapon lying about.</summary>
	public sealed class Loose
	{
		public string Key;
		public WeaponData Weapon;
		public Item Item;
		public Transform Place;
		public GameObject Made;
		public int Health;
		/// <summary>Mason has it in his hands.</summary>
		public bool Carried;
		/// <summary>He was told he is full while he touches it (item flag 0x200, set at 0xA911D0, cleared at 0xADE311 once he is out of reach).</summary>
		public bool ToldFull;
		/// <summary>One he threw away (PlayerWeapons.ThrowAway): the rounds it keeps, and whether he has been out of its reach since.</summary>
		public bool Dropped, Left;
		public int Magazine = -1, Reserve;
	}

	/// <summary>Those thrown or gone off, by their keys: they don't come again. Ours: kept for as long as the game runs.</summary>
	static readonly HashSet<string> s_gone = new();
	/// <summary>Those set down somewhere else, by their keys.</summary>
	static readonly Dictionary<string, Transform> s_moved = new();

	static Task<Dictionary<string, Item>> s_items;

	/// <summary>
	/// Mason was given one by touching it, with the rounds it gave, or -1 for FULL: what Guerrilla's touch hands its pickup message
	/// (hud_ui_add_item_pickup_message, item_pickup_info's num_picked_up). The HUD sets it.
	/// </summary>
	public static Action<Loose, int> Picked { get; set; }

	readonly Dictionary<string, (ZoneData Data, List<Loose> Lying)> _zones = new();
	readonly List<Loose> _setDown = new();
	float _since;

	public LooseWeapons( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 8, Update, "Guerrilla's weapons lying about" );
	}

	/// <summary>Those there are now, those set down too.</summary>
	public IEnumerable<Loose> All
	{
		get
		{
			foreach ( var zone in _zones.Values )
				foreach ( var loose in zone.Lying ?? new() ) yield return loose;
			foreach ( var loose in _setDown ) yield return loose;
		}
	}

	/// <summary>The one a thing is, if it is one.</summary>
	public Loose Of( GameObject thing ) => thing.IsValid() ? All.FirstOrDefault( x => x.Made.IsValid() && (x.Made == thing || thing.IsDescendant( x.Made )) ) : null;

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		Spin();
		Touch();
		_since += Time.Delta;
		if ( _since < 0.5f ) return;
		_since = 0;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>().ToList() ) player.GetOrAddComponent<WeaponPicker>();
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var there = world.IsValid() ? world.Zones.ToList() : new();
		foreach ( var (name, zone) in _zones.ToList() )
		{
			if ( there.Any( x => x.Name == name && x.Data == zone.Data ) ) continue;
			foreach ( var loose in zone.Lying ?? new() )
				if ( !loose.Carried ) loose.Made?.Destroy();
			_zones.Remove( name );
		}
		foreach ( var (name, data) in there )
			if ( !_zones.ContainsKey( name ) )
			{
				_zones[name] = (data, null);
				_ = Begin( name, data );
			}
	}

	async Task Begin( string name, ZoneData data )
	{
		var items = await (s_items ??= Items());
		var weapons = await WeaponData.Load();
		var things = await ZoneSpawns.Read( name );
		if ( weapons is null || !_zones.TryGetValue( name, out var zone ) || zone.Data != data ) return;
		var lying = new List<Loose>();
		for ( int n = 0; n < things.Count; n++ )
		{
			var thing = things[n];
			var key = $"{name}/{n}";
			if ( !thing.Kind.Equals( "weapon", StringComparison.OrdinalIgnoreCase ) || s_gone.Contains( key ) ) continue;
			if ( thing.Text( "weapon_type" )?.Trim().ToLowerInvariant() is not { } type || !weapons.Weapons.TryGetValue( type, out var weapon ) ) continue;
			// Its thing is its Item_3d (WeaponTable.Weapons)
			var itemName = weapon.Thing;
			if ( !items.TryGetValue( itemName, out var item ) ) continue;
			lying.Add( new Loose { Key = key, Weapon = weapon, Item = item, Place = s_moved.GetValueOrDefault( key, thing.Place ), Health = item.Health } );
		}
		_zones[name] = (data, lying);
		foreach ( var loose in lying ) await Make( loose );
	}

	/// <summary>
	/// Those with the flag spin turn about their up once every Spin_Time, each from its own start (object_item_spin, 0xA90CF0: 2π times the time since the
	/// game began, plus its handle times 200 ms, within Spin_Time). Ours: its key stands for its handle.
	/// </summary>
	void Spin()
	{
		foreach ( var loose in All )
		{
			if ( loose.Item.Spin <= 0 || loose.Dropped || !loose.Made.IsValid() ) continue;
			float at = (Time.Now + (loose.Key.GetHashCode() & 0xFFFF) * 0.2f) % loose.Item.Spin / loose.Item.Spin;
			loose.Made.WorldRotation = loose.Place.Rotation * Rotation.FromAxis( Vector3.Up, at * 360 );
		}
	}

	/// <summary>
	/// Mason touching one that gives (object_item_player_close_enough_to_touch, 0xA90E80; item_touch_give_item, 0xABA110). Not while he carries one in
	/// his hands (player_has_non_inventory). With its weapon already his: not when it is full (weapon::is_fully_loaded), else it fills it. Without:
	/// only with room for it among his weapons (player_has_room_in_inventory). Then it is his, its Touch_Sound plays, and it is gone: the zones' have
	/// respawns 0. Ours: it fills the weapon whole, as one given; what Guerrilla's item holds isn't read, nor the upgrade singularity increase (+2).
	/// </summary>
	void Touch()
	{
		foreach ( var weapons in Scene.GetAllComponents<PlayerWeapons>() )
		{
			if ( weapons.Carrying || weapons.Away ) continue;
			foreach ( var loose in All.ToList() )
			{
				if ( !loose.Item.Gives || !loose.Made.IsValid() ) continue;
				if ( !AmmoCrates.CloseEnough( loose.Made, weapons.WorldPosition ) )
				{
					loose.ToldFull = false;
					loose.Left = true;
					continue;
				}
				if ( loose.Dropped && !loose.Left ) continue;
				var name = loose.Weapon.Name;
				var data = loose.Weapon;
				// What it holds. Ours: as much as a weapon given has (PlayerWeapons.Give); what Guerrilla's item holds isn't read. One thrown away, its own
				int holds = loose.Magazine >= 0 ? loose.Magazine + loose.Reserve : data.Magazine + Math.Min( data.Reserve, data.Magazine * Math.Max( 0, data.Magazines - 1 ) );
				var slot = weapons.Slots.FirstOrDefault( x => x.Data.Name == name );
				if ( slot is null && weapons.Slots.Count >= PlayerWeapons.Most ) continue;
				// Full: magazine and reserve at its Max_Rounds (weapon::is_fully_loaded, 0xABA2F6; reserve against get_max_rounds less the magazine, 0xABA311).
				// He is told so once while he touches it (0xABA39A)
				if ( slot is not null && slot.Total >= data.Reserve )
				{
					if ( !loose.ToldFull ) Picked?.Invoke( loose, -1 );
					loose.ToldFull = true;
					continue;
				}
				int added;
				if ( slot is not null )
				{
					// Its rounds are added, up to Max_Rounds (human_add_item_to_inventory, 0xABA454); an empty magazine is loaded again by itself
					added = Math.Min( holds, data.Reserve - slot.Total );
					slot.Reserve += added;
				}
				else
				{
					added = holds;
					_ = Hand( weapons, loose, false );
				}
				if ( loose.Item.TouchSound.Length > 0 ) _ = GuerrillaSounds.Play( loose.Item.TouchSound, loose.Made.WorldPosition );
				if ( PlayerWeapons.Tells ) Log.Info( $"{loose.Item.Name} touched: {name}, {added} rounds" );
				// The pickup message: the rounds it added (0xABA571); a new weapon's own rounds, or -1 when they are its Max_Rounds (0xABA4B8)
				Picked?.Invoke( loose, slot is not null || added < data.Reserve ? added : -1 );
				Thrown( loose );
			}
		}
	}

	/// <summary>
	/// Whether one that touching gives is for the use key instead: its weapon isn't his and he has no room for it, so he swaps the weapon in hand for it
	/// (the HUD's swap prompt shows only then: player_process_usable_items 0xADDF30, item_touch_give_item's player_has_room_in_inventory at 0xABA3F3).
	/// </summary>
	public static bool Swaps( PlayerWeapons weapons, Loose loose ) => loose.Item.Gives && weapons.Slots.Count >= PlayerWeapons.Most && !weapons.Slots.Any( x => x.Data.Name == loose.Weapon.Name );

	/// <summary>items_3d.xtbl's rows by name in lower case.</summary>
	static async Task<Dictionary<string, Item>> Items()
	{
		var items = new Dictionary<string, Item>();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/tables/items_3d.xtbl" ) is not { } loader || await loader.GetOrCreate() is not string text ) return items;
		foreach ( var row in Table.Elements( Table.Rows( text ), "Item" ) )
		{
			var name = Table.First( row, "Name" ).Trim().ToLowerInvariant();
			var damage = Table.First( row, "Damage_Info" );
			int.TryParse( Table.First( damage, "Hitpoints" ).Trim(), out int health );
			float.TryParse( Table.First( row, "Mass" ).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float mass );
			var flags = Table.Elements( Table.First( damage, "Flags" ), "Flag" ).Select( x => x.Trim() ).ToHashSet();
			bool spins = Table.Elements( Table.First( row, "Item_Flags" ), "Flag" ).Any( x => x.Trim() == "spin" );
			float.TryParse( Table.First( row, "Spin_Time" ).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float spin );
			items.TryAdd( name, new Item( name, mass, health, Table.First( row, "Explosion" ).Trim(), flags, Table.First( row, "Touch_Script" ).Trim().ToLowerInvariant(),
				spins ? spin / 1000 : 0, Table.First( row, "Touch_Sound" ).Trim() ) );
		}
		return items;
	}

	/// <summary>
	/// Its model where it lies, that falls and is pushed: its flags collide_as_mover. Ours: it collides as a box of its model's size (Guerrilla's
	/// collide_as_cylinder is a cylinder), and weighs its Mass.
	/// </summary>
	/// <remarks>
	/// One touching gives stays where the zone puts it, turning if it spins, and nothing collides with it (Ours: its collide_as_box is left out, so Mason
	/// walks into it rather than against it).
	/// </remarks>
	async Task Make( Loose loose, Vector3 velocity = default, Vector3 spin = default )
	{
		var model = await Model.LoadAsync( $"mount://{Edition.Ident}/items/{loose.Item.Name}.vmdl" );
		if ( model is null || model.IsError || !All.Contains( loose ) || loose.Carried ) return;
		var made = new GameObject( true, loose.Item.Name );
		made.WorldTransform = loose.Place;
		if ( loose.Item.Gives && !loose.Dropped )
		{
			made.AddComponent<SkinnedModelRenderer>().Model = model;
			loose.Made = made;
			return;
		}
		made.AddComponent<ModelRenderer>().Model = model;
		var box = made.AddComponent<BoxCollider>();
		box.Center = model.Bounds.Center;
		box.Scale = model.Bounds.Size;
		made.Tags.Add( WorldBuilding.LooseTag );
		var body = made.AddComponent<Rigidbody>();
		// Ours: a weapon thrown away without a Mass weighs 10 kg
		body.MassOverride = loose.Item.Mass > 0 ? loose.Item.Mass : loose.Dropped ? 10 : body.MassOverride;
		body.Velocity = velocity;
		body.AngularVelocity = spin;
		if ( loose.Dropped && velocity.LengthSquared > 0 ) made.AddComponent<ThrownAway>();
		loose.Made = made;
	}

	static int s_thrownAway;

	/// <summary>Whether a weapon can be thrown away: its Item_3d is known.</summary>
	public static bool Has( WeaponData weapon ) => s_items is { IsCompletedSuccessfully: true } && s_items.Result.ContainsKey( weapon.Thing );

	/// <summary>Ours: a weapon Mason threw away (PlayerWeapons.ThrowAway) flies from his hand as its Item_3d, keeping its rounds, tumbling end over end.</summary>
	/// <param name="velocity">In inches a second.</param>
	public void ThrowAway( WeaponData weapon, int magazine, int reserve, Transform from, Vector3 velocity )
	{
		if ( !Has( weapon ) ) return;
		var item = s_items.Result[weapon.Thing];
		var loose = new Loose { Key = $"thrown away/{++s_thrownAway}", Weapon = weapon, Item = item, Place = from, Health = item.Health, Dropped = true, Magazine = magazine, Reserve = reserve };
		_setDown.Add( loose );
		_ = Make( loose, velocity, from.Rotation.Right * 6 );
	}

	/// <summary>Gives him its weapon (taken in hand, or not), and one he threw away with the rounds it kept.</summary>
	public static async Task Hand( PlayerWeapons weapons, Loose loose, bool take )
	{
		if ( take ) await weapons.Take( loose.Weapon.Name );
		else await weapons.Give( new[] { loose.Weapon.Name } );
		if ( loose.Magazine < 0 || !weapons.IsValid() || weapons.Slots.FirstOrDefault( x => x.Data.Name == loose.Weapon.Name ) is not { } slot ) return;
		(slot.Magazine, slot.Reserve) = (loose.Magazine, loose.Reserve);
		slot.Model.Loaded = slot.Magazine > 0;
	}

	/// <summary>Mason has taken it in his hands: what lay there goes.</summary>
	public static void Taken( Loose loose )
	{
		loose.Carried = true;
		loose.Made?.Destroy();
		loose.Made = null;
	}

	/// <summary>Taken as a weapon: it doesn't come again.</summary>
	public void Thrown( Loose loose )
	{
		s_gone.Add( loose.Key );
		Forget( loose );
	}

	/// <summary>
	/// Mason threw it: it flies from his hand as itself, spinning by its Projectile_Info's Angular_Velocity (radians a second, about his right), and lies
	/// where it ends up, to go off only once its hit points are gone. Ours: its Projectile_Flags say detonate on impact, but in Guerrilla a thrown tank
	/// lands whole (the user's word); where it lands is remembered as where it was thrown from.
	/// </summary>
	public void Toss( Loose loose, Transform from, Vector3 velocity, Vector3 spin )
	{
		loose.Carried = false;
		loose.Place = from;
		s_moved[loose.Key] = from;
		if ( !All.Contains( loose ) ) _setDown.Add( loose );
		_ = Make( loose, velocity, spin );
	}

	/// <summary>Mason set it down: it lies there now, and comes again there.</summary>
	public void SetDown( Loose loose, Transform place )
	{
		loose.Carried = false;
		loose.Place = place;
		s_moved[loose.Key] = place;
		if ( !All.Contains( loose ) ) _setDown.Add( loose );
		_ = Make( loose );
	}

	void Forget( Loose loose )
	{
		loose.Made?.Destroy();
		loose.Made = null;
		_setDown.Remove( loose );
		foreach ( var zone in _zones.Values ) zone.Lying?.Remove( loose );
	}

	/// <summary>
	/// Takes damage off one, if what it is damaged by is among its Damage_Info flags; with its hit points gone one that can_explode goes off with its Explosion
	/// where it is. Ours: one that can't explode only goes.
	/// </summary>
	void Damage( Loose loose, float damage, string by, GameObject from )
	{
		if ( !loose.Made.IsValid() || damage <= 0 || !loose.Item.Damaged.Contains( $"damaged_by_{by}" ) ) return;
		loose.Health -= (int)MathF.Ceiling( damage );
		if ( PlayerWeapons.Tells ) Log.Info( $"{loose.Item.Name} takes {damage:0} by {by}: {Math.Max( 0, loose.Health )} of {loose.Item.Health} left" );
		if ( loose.Health > 0 ) return;
		var place = new Transform( loose.Made.GetBounds().Center, Rotation.Identity );
		s_gone.Add( loose.Key );
		Forget( loose );
		if ( loose.Item.Damaged.Contains( "can_explode" ) && loose.Item.Explosion.Length > 0 ) _ = Scene.GetSystem<Explosions>()?.Explode( loose.Item.Explosion, place, from );
	}

	/// <summary>A shot hit something: whether it was one. It takes the shot's damage to people (BodyDamage.ShotDamage), as props do; what flies does its damage by its explosion.</summary>
	public static bool Shot( Scene scene, WeaponHit hit )
	{
		if ( scene.GetSystem<LooseWeapons>() is not { } all || all.Of( hit.Object ) is not { } loose ) return false;
		if ( hit.Weapon.HasProjectile || hit.Weapon.IsThrown ) return true;
		all.Damage( loose, BodyDamage.ShotDamage( hit, false ), "bullets", null );
		return true;
	}

	/// <summary>A blow hit something: one takes the blow's damage and is pushed as props are (PropDamage.Blow).</summary>
	/// <param name="facing">The striker's forward.</param>
	public static void Blow( Scene scene, WeaponHit hit, Vector3 facing, GameObject from )
	{
		if ( scene.GetSystem<LooseWeapons>() is not { } all || all.Of( hit.Object ) is not { } loose || hit.Blow is null ) return;
		var row = hit.Blow.Row;
		float force = row.Number( "set/impactforce", row.Number( "impactforce" ) ), away = row.Number( "set/awayimpulsescale", row.Number( "awayimpulsescale" ) );
		loose.Made.GetComponent<Rigidbody>()?.ApplyImpulseAt( hit.Place, (hit.Way + facing * away) * force * M );
		all.Damage( loose, row.Number( "set/damage/structuredamage", row.Number( "set/damage/defaultdamage", row.Number( "defaultdamage/playerdamage" ) ) ) * hit.Times, "melee", from );
	}

	/// <summary>
	/// An explosion damages those within its crumble radius as it does props, vehicle_damage_max at its middle down to vehicle_damage_min at the edge
	/// (explosion_get_damage_and_impulse 0x6E76E0), and pushes them as WorldDamage.Push does what lies about.
	/// </summary>
	public static void Explode( Scene scene, Vector3 at, Explosions.Kind kind, GameObject owner )
	{
		if ( scene.GetSystem<LooseWeapons>() is not { } all ) return;
		foreach ( var loose in all.All.ToList() )
		{
			if ( !loose.Made.IsValid() ) continue;
			var box = loose.Made.GetBounds();
			var near = box.ClosestPoint( at );
			float away = near.Distance( at ) / M;
			if ( away > kind.Crumble ) continue;
			if ( away < kind.Radius && loose.Made.GetComponent<Rigidbody>() is { } body )
			{
				var way = away > 0.01f ? (near - at).Normal : (box.Center - at).Normal;
				if ( way.z > 0 ) way.z += (1 - way.z) * 0.5f;
				float falls = (1 - away / kind.Crumble).Clamp( 0, 1 );
				body.Velocity += way * MathF.Min( 20, kind.Impulse * falls / MathF.Max( 1, loose.Item.Mass ) ) * M;
			}
			all.Damage( loose, MathF.Round( MathX.Lerp( kind.VehicleMost, kind.VehicleLeast, kind.Crumble > 0 ? away / kind.Crumble : 0 ) ), "explosions", owner );
		}
	}
}

/// <summary>
/// Mason picking up weapons that lie about (player_pickup_weapon, 0xAD6420): with the use key, one he can touch (object_item_player_close_enough_to_touch,
/// 0xA90E80) and looks at: the camera's forward's dot with the way from the camera to it is at least Usable_object_facing_dot_prod_min for one that isn't
/// carried in the inventory (player_process_usable_items, 0xADDF30). Of those the one looked at most, then the nearest; an ammo crate Mason faces more
/// takes the key instead. One with the flag non-inventory he carries in his hands (PlayerWeapons.PickUp); the others he takes as any weapon given.
/// While he carries one the use key sets it down (control_gameplay_just_pressed_action, 0x6F7317), and nothing else is picked up.
/// </summary>
public sealed class WeaponPicker : Component
{
	const float M = 39.37f;

	GuerrillaPlayer _player;
	GuerrillaCamera _camera;
	PlayerWeapons _weapons;

	bool CanAsk => _player.IsValid() && _player.Enabled && !_player.Flying && !_player.Waiting && !_player.Down && _player.State == GuerrillaPlayer.States.Standard
		&& _weapons.IsValid() && !_weapons.Away && GetComponent<VehicleDriver>() is not { Uses: true } && GetComponent<CrateOpener>() is not { Busy: true };

	/// <summary>Whether the use key is his: he carries one, or there is one to pick up that no crate beats.</summary>
	public bool Uses => CanAsk && (_weapons.Carrying || Usable( out float facing ) is not null && !CrateBeats( facing ));

	bool CrateBeats( float facing ) => GetComponent<CrateOpener>() is { } opener && opener.Usable( out float crate ) is not null && crate > facing;

	/// <summary>Whether one he could pick up now beats a crate he faces so much.</summary>
	public bool Beats( float facing ) => CanAsk && !_weapons.Carrying && Usable( out float mine ) is not null && mine >= facing;

	/// <summary>The one he can pick up now, if there is one, and how much he looks at it.</summary>
	public LooseWeapons.Loose Usable( out float facing )
	{
		LooseWeapons.Loose best = null;
		float most = -1, least = 0;
		facing = -1;
		if ( !_camera.IsValid() || !_weapons.IsValid() || Scene.GetSystem<LooseWeapons>() is not { } all ) return null;
		var eye = _camera.WorldPosition;
		foreach ( var loose in all.All )
		{
			if ( !loose.Made.IsValid() || loose.Carried || loose.Item.Gives && !LooseWeapons.Swaps( _weapons, loose ) || !AmmoCrates.CloseEnough( loose.Made, WorldPosition ) ) continue;
			var middle = loose.Made.GetBounds().Center;
			float looks = _camera.WorldRotation.Forward.Dot( (middle - eye).Normal ), away = (middle - WorldPosition).LengthSquared;
			if ( loose.Weapon.Flag( "non-inventory" ) && looks < AmmoCrates.FacingLeast ) continue;
			if ( looks < most || looks == most && away >= least ) continue;
			(best, most, least) = (loose, looks, away);
		}
		facing = most;
		return best;
	}

	protected override void OnUpdate()
	{
		_player ??= GetComponent<GuerrillaPlayer>();
		_weapons ??= GetComponent<PlayerWeapons>();
		_camera ??= GetComponent<GuerrillaCamera>();
		if ( !Input.Pressed( "use" ) || !CanAsk ) return;
		if ( _weapons.Carrying )
		{
			_weapons.SetDown();
			return;
		}
		if ( Usable( out float facing ) is not { } loose || CrateBeats( facing ) ) return;
		if ( loose.Weapon.Flag( "non-inventory" ) ) _weapons.PickUp( loose );
		else
		{
			LooseWeapons.Taken( loose );
			Scene.GetSystem<LooseWeapons>()?.Thrown( loose );
			_ = LooseWeapons.Hand( _weapons, loose, true );
		}
	}
}

/// <summary>
/// Ours: a weapon Mason threw away (PlayerWeapons.ThrowAway) staggers the person it first hits while it flies faster than 4 m/s: it plays
/// Guerrilla's explosion flinch away from the way the weapon flew (Person.Flinch). What it hits first ends it.
/// </summary>
public sealed class ThrownAway : Component, Component.ICollisionListener
{
	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( GetComponent<Rigidbody>() is { } body && body.Velocity.Length > 4 * 39.37f && collision.Other.GameObject?.Components.GetInAncestorsOrSelf<Person>() is { } person )
		{
			person.Flinch( body.Velocity );
			if ( PlayerWeapons.Tells ) Log.Info( $"{GameObject.Name} thrown away staggers {person.GameObject.Name}" );
		}
		Destroy();
	}

	void ICollisionListener.OnCollisionUpdate( Collision collision ) { }
	void ICollisionListener.OnCollisionStop( CollisionStop collision ) { }
}
