using System.Globalization;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's backpacks (multi_object_backpack, mp_backpacks.xtbl), which Re-Mars-tered gives its single player too: a pack lies about until the player
/// touches it and wears it (<see cref="WornBackpack"/>). Its models are its items_3d.xtbl item's; the character model packs follow his bones
/// (inherit_bone_transforms), the others hang on him where rfg_pc's Backpack prop in character.xtbl puts them (Thrust and Heal: his spine2 by their own tag).
/// Ours: there are no backpack racks, so a pack is laid before him with rfg_backpack; mp_backpack_overrides.xtbl isn't read, as only multiplayer applies it
/// (apply_backpack_overrides RM 0x9817B0, from multi_game_init and multi_game_overrides_apply_overrides).
/// </summary>
public sealed class Backpacks : GameObjectSystem<Backpacks>
{
	const float M = 39.37f;

	/// <summary>One of mp_backpacks.xtbl's packs (multi_backpack_info), with what the player's game reads of it here.</summary>
	public sealed class Pack
	{
		/// <summary>Its Name (internal_name): Jetpack, Thrust, Fleetfoot, Stealth, Vision, Commando, Shockwave, Heal, Rhino or Tremor.</summary>
		public string Name;
		/// <summary>Unique_ID: one of each is worn.</summary>
		public int Id;
		/// <summary>item_name: its items_3d.xtbl item, whose model it is.</summary>
		public string Item;
		/// <summary>Its item's MaterialEffect (item_info +0x2C, item_create_asset RM 0xA663A1); null for none.</summary>
		public string Effect;
		/// <summary>Whether its item is a character model, following the wearer's bones; else it hangs on <see cref="Place"/> by <see cref="Tag"/>.</summary>
		public bool Follows;
		/// <summary>rfg_pc's Backpack prop in character.xtbl: the place on him it hangs on (Character_Prop, a tag of his or a bone) and its own tag it hangs by (Item_Prop).</summary>
		public string Place = "", Tag = "";
		/// <summary>What it comes with (that prop's Sub_Items): the jetpack's straps.</summary>
		public List<string> With = new();

		/// <summary>activatable (+0x6EE): it has an activatable block. The jetpack hasn't: it pushes while jump is held instead.</summary>
		public bool Activatable;
		/// <summary>deactivatable (+0x6EF): its activatable block has a deactivatable block; without one it goes off again as it goes on (activate RM 0x9F2668).</summary>
		public bool Deactivatable;
		/// <summary>player_deactivatable (+0x6F0): its key switches it off again (can_deactivate RM 0x958930).</summary>
		public bool PlayerDeactivatable;
		/// <summary>uses_fuel (+0x6F1) and its block's numbers: fuel spent a second while on, taken as it goes on, and needed to go on.</summary>
		public bool UsesFuel;
		public float FuelUse, ActivationCost, LeastFuel;
		/// <summary>material_effects (+0x708, +0x709, +0x70A): where its effect goes while it is on.</summary>
		public bool OnBackpack, OnHuman, OnWeapon;
		/// <summary>Its active_abilities' stealth block (abilities +0x34): stealth_time_ms and restealth_time_ms, in seconds.</summary>
		public bool Stealth;
		public float StealthTime, RestealthTime;

		public string ItemPath => $"mount://{Edition.Ident}/items/{Item}.vmdl";
	}

	static Task<Dictionary<string, Pack>> s_packs;

	/// <summary>The packs by their Name, once read.</summary>
	public static Task<Dictionary<string, Pack>> Packs() => s_packs ??= Read();

	static async Task<Dictionary<string, Pack>> Read()
	{
		var packs = new Dictionary<string, Pack>( StringComparer.OrdinalIgnoreCase );
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		async Task<string> Text( string table ) =>
			mount?.GetByPath( $"mount://{Edition.Ident}/tables/{table}" ) is { } loader && await loader.GetOrCreate() is string text ? text : null;

		// Each item's MaterialEffect and whether it is a character model
		var effects = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var follows = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var row in Table.Elements( Table.Rows( await Text( "items_3d.xtbl" ) ), "Item" ) )
		{
			var name = Table.First( row, "Name" ).Trim();
			if ( Table.First( row, "MaterialEffect" ).Trim() is { Length: > 0 } effect ) effects[name] = effect;
			if ( Table.First( row, "character_mesh" ).Length > 0 ) follows.Add( name );
		}

		// Where each is worn, and what with: as rfg_PC wears it (his Backpack prop), else as the first character that does (the Steam Edition's rfg_PC
		// hasn't Heal; its multiplayer characters have, in their Torso prop)
		var worn = new Dictionary<string, (string Place, string Tag, List<string> With)>( StringComparer.OrdinalIgnoreCase );
		foreach ( var row in Table.Elements( Table.Rows( await Text( "character.xtbl" ) ), "Character" ) )
		{
			bool his = Table.First( Table.Without( Table.Without( row, "Props" ), "Heads" ), "Name" ).Trim().Equals( "rfg_pc", StringComparison.OrdinalIgnoreCase );
			foreach ( var prop in Table.Elements( Table.First( row, "Props" ), "Prop" ) )
			{
				if ( his && Table.First( prop, "Prop_Name" ).Trim() != "Backpack" ) continue;
				foreach ( var item in Table.Elements( Table.First( prop, "Items" ), "Item" ) )
				{
					var own = Table.Without( item, "Sub_Items" );
					var name = Table.First( own, "Name" ).Trim();
					if ( !his && worn.ContainsKey( name ) ) continue;
					worn[name] = (Table.First( own, "Character_Prop" ).Trim(), Table.First( own, "Item_Prop" ).Trim(),
						Table.Elements( Table.First( item, "Sub_Items" ), "Sub_Item" ).Select( x => Table.First( x, "Name" ).Trim() ).Where( x => x.Length > 0 ).ToList());
				}
			}
		}

		foreach ( var row in Table.Elements( Table.Rows( await Text( "mp_backpacks.xtbl" ) ), "mp_backpacks" ) )
		{
			var pack = new Pack { Name = Table.First( row, "Name" ).Trim(), Item = Table.First( row, "item_name" ).Trim() };
			if ( pack.Name.Length == 0 || pack.Item.Length == 0 ) continue;
			pack.Id = int.TryParse( Table.First( row, "Unique_ID" ).Trim(), out int id ) ? id : -1;
			pack.Effect = effects.GetValueOrDefault( pack.Item );
			pack.Follows = follows.Contains( pack.Item );
			if ( worn.TryGetValue( pack.Item, out var on ) ) (pack.Place, pack.Tag, pack.With) = on;

			// The activatable block (parse_backpacks_table RM 0x9AFFD0). The numbers at the top of an entry are read by nothing
			var active = Table.First( row, "activatable" );
			pack.Activatable = row.Contains( "<activatable>" );
			pack.Deactivatable = active.Contains( "<deactivatable>" );
			pack.PlayerDeactivatable = Yes( Table.First( active, "player_deactivatable" ) );
			pack.UsesFuel = active.Contains( "<uses_fuel>" );
			var fuel = Table.First( active, "uses_fuel" );
			pack.FuelUse = Number( Table.First( fuel, "fuel_use_per_second" ) );
			pack.ActivationCost = Number( Table.First( fuel, "fuel_activation_cost" ) );
			pack.LeastFuel = Number( Table.First( fuel, "minimum_fuel_to_activate" ) );
			var targets = Table.First( active, "material_effects" );
			pack.OnBackpack = Yes( Table.First( targets, "on_backpack" ) );
			pack.OnHuman = Yes( Table.First( targets, "on_human" ) );
			pack.OnWeapon = Yes( Table.First( targets, "on_weapon" ) );
			var abilities = Table.First( active, "active_abilities" );
			pack.Stealth = abilities.Contains( "<stealth>" );
			var stealth = Table.First( abilities, "stealth" );
			pack.StealthTime = Number( Table.First( stealth, "stealth_time_ms" ) ) / 1000;
			pack.RestealthTime = Number( Table.First( stealth, "restealth_time_ms" ) ) / 1000;
			packs[pack.Name] = pack;
		}
		if ( packs.Count == 0 ) Log.Warning( "backpacks: the mount has no mp_backpacks.xtbl" );
		return packs;
	}

	static bool Yes( string text ) => text.Trim().Equals( "True", StringComparison.OrdinalIgnoreCase );

	static float Number( string text ) => float.TryParse( text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;

	/// <summary>One lying about.</summary>
	sealed class Lying
	{
		public Pack Pack;
		public GameObject Made;
	}

	readonly List<Lying> _lying = new();

	public Backpacks( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 6, Touch, "Guerrilla's backpacks" );
		// After the characters' animations (40) and their clothes (50)
		Listen( Stage.UpdateBones, 60, Pose, "Worn backpacks" );
	}

	/// <summary>Lays one where it falls from.</summary>
	public async Task Lay( Pack pack, Vector3 at, Rotation turn )
	{
		var model = await Model.LoadAsync( pack.ItemPath );
		if ( model is null || model.IsError || !Scene.IsValid() )
		{
			Log.Warning( $"backpacks: {pack.ItemPath} isn't in the mount" );
			return;
		}
		var made = Scene.CreateObject();
		made.Name = pack.Item;
		made.WorldPosition = at;
		made.WorldRotation = turn;
		var shown = made.AddComponent<SkinnedModelRenderer>();
		shown.Model = model;
		shown.UseAnimGraph = false;
		// items_3d.xtbl: collide_as_box
		var box = made.AddComponent<BoxCollider>();
		box.Center = model.Bounds.Center;
		box.Scale = model.Bounds.Size;
		made.AddComponent<Rigidbody>();
		_lying.Add( new Lying { Pack = pack, Made = made } );
	}

	/// <summary>
	/// The player picks up one he touches (multi_object_backpack::event_player_touched RM 0x9F8570, item_touch_give_backpack 0xA3B6C0), unless he wears one of
	/// its kind already; one he wears goes (event_player_picked_up 0x9F26A0: event_player_dropped). Off a rack, a pack needs no key. Ours: touching is being
	/// within reach of it, as salvage is (AmmoCrates.CloseEnough), alive and on his feet.
	/// </summary>
	void Touch()
	{
		if ( _lying.Count == 0 || Scene.IsEditor ) return;
		for ( int n = _lying.Count - 1; n >= 0; n-- )
		{
			var lying = _lying[n];
			if ( !lying.Made.IsValid() )
			{
				_lying.RemoveAt( n );
				continue;
			}
			foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>() )
			{
				if ( player.Thing is not { Dead: false } || player.Down || player.Flying || !AmmoCrates.CloseEnough( lying.Made, player.WorldPosition ) ) continue;
				var worn = player.GetOrAddComponent<WornBackpack>();
				if ( worn.Pack?.Id == lying.Pack.Id ) continue;
				lying.Made.Destroy();
				_lying.RemoveAt( n );
				worn.PickUp( lying.Pack );
				break;
			}
		}
	}

	void Pose()
	{
		if ( Scene.IsEditor ) return;
		foreach ( var worn in Scene.GetAllComponents<WornBackpack>() ) worn.Pose();
	}

	/// <summary>Lays a backpack before the player, to pick up: rfg_backpack name; without one it lists them and says which he wears.</summary>
	[ConCmd( "rfg_backpack" )]
	public static void Give( string name = "" )
	{
		if ( !Game.IsPlaying || Game.ActiveScene is not { } scene || !scene.IsValid() ) return;
		_ = GiveOne( scene, name );
	}

	static async Task GiveOne( Scene scene, string name )
	{
		var packs = await Packs();
		var player = scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		var pack = packs.Values.FirstOrDefault( x => x.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) || x.Item.Equals( name, StringComparison.OrdinalIgnoreCase ) );
		if ( pack is null || !player.IsValid() )
		{
			var worn = player?.GetComponent<WornBackpack>();
			Log.Info( $"rfg_backpack: {string.Join( ", ", packs.Values.OrderBy( x => x.Id ).Select( x => x.Name ) )}" +
				(worn?.Pack is { } on ? $"; worn: {on.Name}, {(worn.Activated ? "on" : "off")}, fuel {worn.Fuel:0.00}" : "; none worn") );
			return;
		}
		if ( scene.GetSystem<Backpacks>() is not { } system ) return;
		var ahead = player.WorldRotation.Forward.WithZ( 0 ).Normal;
		await system.Lay( pack, player.WorldPosition + ahead * 2 * M + Vector3.Up * 0.5f * M, Rotation.LookAt( -ahead ) );
	}

	/// <summary>Drops the backpack the player wears, which goes as Guerrilla's does without a rack to go back to (event_player_dropped RM 0x9DF480).</summary>
	[ConCmd( "rfg_backpack_drop" )]
	public static void Drop()
	{
		var player = Game.ActiveScene?.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		player?.GetComponent<WornBackpack>()?.Dropped();
	}
}
