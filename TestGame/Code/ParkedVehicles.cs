using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's parked vehicles: each object_vehicle_spawn_node of a zone that has come makes an empty vehicle of its spawn_set (a
/// spawn_group_vehicle.xtbl entry) as the player comes within 250 m, by its chance (object_vehicle_spawn_node serialize RM 0xAABB30,
/// evaluate_spawn 0xA3E620, do_node_spawning 0xA79940, spawn_child_object 0xA6CF20). The vehicle stays when he goes; it is taken away with its
/// zone unless it is within 400 m of him (0xA3E6B0).
/// </summary>
public sealed class ParkedVehicles : GameObjectSystem<ParkedVehicles>
{
	const float M = 39.37f;

	/// <summary>Within how many metres of the player a node rolls its chance, once each time he comes (in_spawn_range RM 0xA1C860).</summary>
	const float Range = 250;

	/// <summary>Within how many metres of the player a node's vehicle stays when its zone goes (0xA3E6B0).</summary>
	const float Keep = 400;

	/// <summary>No vehicle is made within 6 m of the one the player last got into (0xA3E590: distance squared below 36).</summary>
	const float NearLast = 6;

	/// <summary>"rfg_parked 0" makes no parked vehicles.</summary>
	[ConVar( "rfg_parked" )]
	public static bool Makes { get; set; } = true;

	/// <summary>A node and the vehicle it made.</summary>
	sealed class Node
	{
		public ZoneSpawns.Thing Thing;
		public bool Rolled;
		public bool Making;
		public GuerrillaVehicle Vehicle;
	}

	sealed class Zone
	{
		public ZoneData Data;
		public List<Node> Nodes;
	}

	readonly Dictionary<string, Zone> _zones = new();
	float _since;

	static Task<Dictionary<string, List<string>>> s_groups;
	static string s_edition;

	public ParkedVehicles( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 7, Update, "Guerrilla's parked vehicles" );
	}

	/// <summary>spawn_group_vehicle.xtbl: each group's vehicle_list, by its name.</summary>
	static Task<Dictionary<string, List<string>>> Groups()
	{
		if ( s_groups is null || s_edition != Edition.Ident )
		{
			s_edition = Edition.Ident;
			s_groups = ReadGroups();
		}
		return s_groups;
	}

	static async Task<Dictionary<string, List<string>>> ReadGroups()
	{
		var groups = new Dictionary<string, List<string>>();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		string text = mount?.GetByPath( $"mount://{Edition.Ident}/tables/spawn_group_vehicle.xtbl" ) is { } loader && await loader.GetOrCreate() is string read ? read : "";
		foreach ( var row in Table.Elements( Table.Rows( text ), "spawn_group_vehicle" ) )
		{
			string name = Table.First( row, "Name" ).Trim();
			if ( name.Length == 0 ) continue;
			groups[name] = Table.Elements( Table.First( row, "vehicle_list" ), "vehicle_type" ).Select( x => x.Trim() ).Where( x => x.Length > 0 ).ToList();
		}
		return groups;
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		_since += Time.Delta;
		if ( _since < 0.5f ) return;
		_since = 0;
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var player = Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		var there = world.IsValid() ? world.Zones.ToList() : new();
		foreach ( var (name, zone) in _zones.ToList() )
		{
			if ( there.Any( x => x.Name == name && x.Data == zone.Data ) ) continue;
			foreach ( var node in zone.Nodes ?? new() )
				if ( node.Vehicle.IsValid() && !(player.IsValid() && node.Vehicle.WorldPosition.Distance( player.WorldPosition ) < Keep * M) && !node.Vehicle.Driver.IsValid() )
					node.Vehicle.GameObject.Destroy();
			_zones.Remove( name );
		}
		foreach ( var (name, data) in there )
			if ( !_zones.ContainsKey( name ) ) _ = Begin( _zones[name] = new Zone { Data = data }, name );
		if ( !player.IsValid() || Groups() is not { IsCompletedSuccessfully: true } groups || VehicleData.Load() is not { IsCompletedSuccessfully: true, Result: { } list } ) return;

		var at = player.WorldPosition;
		var last = player.GetComponent<VehicleDriver>()?.Last;
		foreach ( var zone in _zones.Values )
			foreach ( var node in zone.Nodes ?? new() )
			{
				if ( node.Thing.Place.Position.Distance( at ) > Range * M )
				{
					node.Rolled = false;
					continue;
				}
				if ( node.Rolled || !Makes ) continue;
				node.Rolled = true;
				if ( node.Making || node.Vehicle.IsValid() ) continue;
				if ( last.IsValid() && last.WorldPosition.Distance( node.Thing.Place.Position ) < NearLast * M ) continue;
				bool night = Scene.GetSystem<EffectSystem>()?.Night ?? false;
				if ( Game.Random.Float() >= node.Thing.Number( night ? "night_spawn_prob" : "spawn_prob", 1 ) ) continue;
				// One of the group's vehicles, each as likely (srm_pick_loaded_vehicle_info RM 0xB58510, int_rand_range at 0xB585FD). Ours: of all of
				// them, as every vehicle can be loaded; Guerrilla's picks among those streamed in
				if ( groups.Result.GetValueOrDefault( node.Thing.Text( "spawn_set" ) ?? "" ) is not { Count: > 0 } kinds ) continue;
				if ( list.Vehicles.GetValueOrDefault( kinds[Game.Random.Int( 0, kinds.Count - 1 )].ToLowerInvariant() ) is not { } data ) continue;
				_ = Spawn( node, data );
			}
	}

	async Task Begin( Zone zone, string name )
	{
		var things = await ZoneSpawns.Read( name );
		var parents = things.Where( x => x.Handle != uint.MaxValue ).GroupBy( x => x.Handle ).ToDictionary( x => x.Key, x => x.First().Kind );
		// Not the special vehicles (pick_special_vehicle_info, the player's), nor where his chosen vehicle comes (player_vehicle_respawn), nor Guerrilla
		// Express's (under an object_delivery_node: its activity makes them). Ours: those are still to come
		zone.Nodes = things.Where( x => x.Kind == "object_vehicle_spawn_node" && x.Number( "special_vehicle" ) == 0 && x.Number( "player_vehicle_respawn" ) == 0
			&& parents.GetValueOrDefault( x.Parent ) != "object_delivery_node" ).Select( x => new Node { Thing = x } ).ToList();
	}

	/// <summary>An empty vehicle at the node: no crew, no orders (vehicle_spawn_params flags 0x143, object_spawn_vehicle RM 0xB57F40).</summary>
	async Task Spawn( Node node, VehicleData data )
	{
		node.Making = true;
		var place = node.Thing.Place;
		var made = await GuerrillaVehicle.Make( Scene, data, place.Position, place.Rotation.Yaw() );
		node.Making = false;
		if ( made is null ) return;
		made.GameObject.WorldRotation = place.Rotation;
		made.GameObject.Name = $"{data.Name} ({node.Thing.Text( "spawn_set" )})";
		node.Vehicle = made;
	}
}
