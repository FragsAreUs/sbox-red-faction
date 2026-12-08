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

	/// <summary>
	/// How far a safehouse's vehicle may be from its node, or the player from it, and still be kept when he comes in: the square root of
	/// Safehouse_respawn_vehicle_dist_squared, 4000 (object_safehouse_try_vehicle_spawn RM 0xA931C0).
	/// </summary>
	const float RefillKeep = 63.25f;

	/// <summary>No vehicle is made at a safehouse's node with a vehicle or the player within 5 m of it (0xA931C0).</summary>
	const float RefillClear = 5;

	/// <summary>
	/// A node lets its vehicle go once it is this far from the node, and takes as its own an empty one of its group this near (distance squared 16:
	/// evaluate_abandon_child RM 0xA1C8E0, evaluate_adopt_child 0xA6CE30).
	/// </summary>
	const float Holds = 4;

	/// <summary>"rfg_parked 0" makes no parked vehicles.</summary>
	[ConVar( "rfg_parked" )]
	public static bool Makes { get; set; } = true;

	/// <summary>A node and the vehicle it made.</summary>
	sealed class Node
	{
		public ZoneSpawns.Thing Thing;
		/// <summary>Whether it lets its vehicle go and takes others: not under a safehouse, nor with disable_ambient_parking (evaluate_child_relation RM 0xA94110).</summary>
		public bool Free;
		public bool Rolled;
		public bool Making;
		public GuerrillaVehicle Vehicle;
	}

	/// <summary>A safehouse: its areas (its trigger_regions) and its vehicle nodes, its children (object_safehouse::stream RM 0xAB4570).</summary>
	sealed class House
	{
		public uint Handle;
		public readonly List<ZoneRegions.Region> Areas = new();
		public readonly List<Node> Nodes = new();
	}

	sealed class Zone
	{
		public ZoneData Data;
		public List<Node> Nodes;
		public List<House> Houses;
	}

	readonly Dictionary<string, Zone> _zones = new();
	readonly HashSet<GuerrillaVehicle> _held = new();
	/// <summary>The safehouse the player is in, if any (global 0x1694678): its handle, as a p_ zone holds it again.</summary>
	uint _house = uint.MaxValue;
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
		Relate( groups.Result );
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
				if ( Pick( node, groups.Result, list ) is { } data ) _ = Spawn( node, data );
			}
		if ( Makes ) Refill( player, last, groups.Result, list );
	}

	/// <summary>
	/// Each free node lets its vehicle go once it is 4 m off, or, with none, takes an empty vehicle of its group within 4 m that is no other node's
	/// (evaluate_child_relation RM 0xA94110). A vehicle let go is no longer taken away with the node's zone. Ours: each half second, not each frame.
	/// </summary>
	void Relate( Dictionary<string, List<string>> groups )
	{
		_held.Clear();
		foreach ( var zone in _zones.Values )
			foreach ( var node in zone.Nodes ?? new() )
				if ( node.Vehicle.IsValid() ) _held.Add( node.Vehicle );
		foreach ( var zone in _zones.Values )
			foreach ( var node in zone.Nodes ?? new() )
			{
				if ( !node.Free || node.Making ) continue;
				var spot = node.Thing.Place.Position;
				if ( node.Vehicle.IsValid() )
				{
					if ( node.Vehicle.WorldPosition.Distance( spot ) >= Holds * M ) node.Vehicle = null;
					continue;
				}
				if ( groups.GetValueOrDefault( node.Thing.Text( "spawn_set" ) ?? "" ) is not { Count: > 0 } kinds ) continue;
				foreach ( var vehicle in Scene.GetAllComponents<GuerrillaVehicle>() )
				{
					if ( _held.Contains( vehicle ) || vehicle.Driver.IsValid() || vehicle.Data is null || vehicle.GetComponent<VehicleHealth>() is { Wrecked: true } || vehicle.WorldPosition.Distance( spot ) >= Holds * M ) continue;
					bool ours = false;
					foreach ( var kind in kinds )
						if ( string.Equals( kind, vehicle.Data.Name, StringComparison.OrdinalIgnoreCase ) ) ours = true;
					if ( !ours ) continue;
					node.Vehicle = vehicle;
					_held.Add( vehicle );
					break;
				}
			}
	}

	/// <summary>
	/// The safehouse the player is in now; coming into one from none, its nodes are filled again (safehouse_do_frame_postsim RM 0xA93B40,
	/// respawn_vehicles 0xA93AF0). Ours: looked at each half second, not each frame.
	/// </summary>
	void Refill( GuerrillaPlayer player, GuerrillaVehicle last, Dictionary<string, List<string>> groups, VehicleData.List list )
	{
		var at = player.WorldPosition;
		uint now = uint.MaxValue;
		foreach ( var zone in _zones.Values )
			foreach ( var house in zone.Houses ?? new() )
				foreach ( var area in house.Areas )
					if ( area.Holds( at ) ) now = house.Handle;
		bool came = now != uint.MaxValue && _house == uint.MaxValue;
		_house = now;
		if ( !came ) return;
		foreach ( var zone in _zones.Values )
			foreach ( var house in zone.Houses ?? new() )
				if ( house.Handle == now )
					foreach ( var node in house.Nodes ) Refill( node, at, last, groups, list );
	}

	/// <summary>One of the safehouse's nodes as he comes in.</summary>
	void Refill( Node node, Vector3 at, GuerrillaVehicle last, Dictionary<string, List<string>> groups, VehicleData.List list )
	{
		var spot = node.Thing.Place.Position;
		// Its vehicle is kept near the node, or near him; else it goes and another comes (object_safehouse_try_vehicle_spawn RM 0xA931C0)
		if ( node.Vehicle.IsValid() )
		{
			if ( node.Vehicle.WorldPosition.Distance( spot ) < RefillKeep * M || node.Vehicle.WorldPosition.Distance( at ) < RefillKeep * M ) return;
			node.Vehicle.GameObject.Destroy();
			node.Vehicle = null;
		}
		if ( node.Making || at.Distance( spot ) < RefillClear * M ) return;
		bool clear = true;
		foreach ( var vehicle in Scene.GetAllComponents<GuerrillaVehicle>() )
			if ( vehicle.WorldPosition.Distance( spot ) < RefillClear * M ) clear = false;
		if ( !clear ) return;
		// spawn_child_object 0xA6CF20: not by the vehicle he last got into, and no chance rolled
		if ( last.IsValid() && last.WorldPosition.Distance( spot ) < NearLast * M ) return;
		if ( Pick( node, groups, list ) is { } data ) _ = Spawn( node, data );
	}

	/// <summary>
	/// One of the node's group's vehicles, each as likely (srm_pick_loaded_vehicle_info RM 0xB58510, int_rand_range at 0xB585FD). Ours: of all of
	/// them, as every vehicle can be loaded; Guerrilla's picks among those streamed in.
	/// </summary>
	static VehicleData Pick( Node node, Dictionary<string, List<string>> groups, VehicleData.List list )
	{
		if ( groups.GetValueOrDefault( node.Thing.Text( "spawn_set" ) ?? "" ) is not { Count: > 0 } kinds ) return null;
		return list.Vehicles.GetValueOrDefault( kinds[Game.Random.Int( 0, kinds.Count - 1 )].ToLowerInvariant() );
	}

	async Task Begin( Zone zone, string name )
	{
		var things = await ZoneSpawns.Read( name );
		var parents = things.Where( x => x.Handle != uint.MaxValue ).GroupBy( x => x.Handle ).ToDictionary( x => x.Key, x => x.First().Kind );
		// Not the special vehicles (pick_special_vehicle_info, the player's), nor where his chosen vehicle comes (player_vehicle_respawn), nor Guerrilla
		// Express's (under an object_delivery_node: its activity makes them). Ours: those are still to come
		zone.Nodes = things.Where( x => x.Kind == "object_vehicle_spawn_node" && x.Number( "special_vehicle" ) == 0 && x.Number( "player_vehicle_respawn" ) == 0
			&& parents.GetValueOrDefault( x.Parent ) != "object_delivery_node" ).Select( x => new Node { Thing = x } ).ToList();
		// The safehouses, those not disabled, with their areas and the nodes kept above
		var houses = new List<House>();
		foreach ( var thing in things )
			if ( thing.Kind == "object_safehouse" && thing.Number( "enabled", 1 ) != 0 ) houses.Add( new House { Handle = thing.Handle } );
		foreach ( var node in zone.Nodes )
			node.Free = parents.GetValueOrDefault( node.Thing.Parent ) != "object_safehouse" && node.Thing.Number( "disable_ambient_parking" ) == 0;
		foreach ( var house in houses )
		{
			foreach ( var thing in things )
				if ( thing.Kind == "trigger_region" && thing.Parent == house.Handle && ZoneRegions.Region.Of( thing ) is { } area ) house.Areas.Add( area );
			foreach ( var node in zone.Nodes )
				if ( node.Thing.Parent == house.Handle ) house.Nodes.Add( node );
		}
		zone.Houses = houses;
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
