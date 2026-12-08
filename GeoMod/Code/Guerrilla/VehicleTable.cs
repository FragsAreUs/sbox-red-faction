using System.Text.RegularExpressions;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>One of vehicles.xtbl's vehicles with everything it has from its group and the defaults.</summary>
/// <param name="Mesh">Its .ccar_pc, without ending.</param>
/// <param name="Values">Its numbers and names by their place in the table, in lower case with slashes between; axles, cameras and turrets have their number in theirs.</param>
public sealed record Vehicle( string Name, string Mesh, List<(string Path, string Value)> Values )
{
	public string Value( string path ) => Values.Find( x => x.Path == path ).Value;
}

/// <summary>Guerrilla's vehicles as its tables have them (vehicles.xtbl, vehicle_groups.xtbl, vehicle_defaults.xtbl).</summary>
public static class VehicleTable
{
	/// <summary>What the game doesn't need of them here.</summary>
	static readonly string[] s_left = { "_Editor", "LODs", "Anim_Offsets", "VT_Curve", "Description" };

	/// <summary>The defaults' names for what axles have under others.</summary>
	static readonly Dictionary<string, string> s_axleNames = new()
	{
		["spring_strength"] = "wheel_spring_strength",
		["spring_damp_comp"] = "wheel_damp_comp",
		["spring_damp_exp"] = "wheel_damp_exp",
	};

	/// <summary>The defaults a camera has.</summary>
	static readonly string[] s_cameraNames = { "lookat_offset", "lookat_vehicle_offset", "follow_distance", "follow_height", "camera_steer_angle", "camera_steer_speed" };

	/// <param name="read">A table's text by its name.</param>
	public static List<Vehicle> Read( Func<string, string> read )
	{
		// What the others have as Foley the defaults have as Foleys
		var defaults = Row.Of( Table.First( Table.Rows( read( "vehicle_defaults.xtbl" ) ), "Defaults" ).Replace( "Foleys>", "Foley>" ) );
		var groups = new Dictionary<string, Row>();
		foreach ( var group in Table.Elements( Table.Rows( read( "vehicle_groups.xtbl" ) ), "Vehicle_Group" ) )
			groups.TryAdd( Table.First( group, "Name" ).ToLowerInvariant(), Row.Of( group ) );

		var vehicles = new List<Vehicle>();
		foreach ( var text in Table.Elements( Table.Rows( read( "vehicles.xtbl" ) ), "Vehicle" ) )
		{
			var row = Row.Of( text );
			string name = row.Text( "name" ), mesh = row.Text( "mesh_name/filename" ), group = row.Text( "group" );
			if ( name is null || mesh is null || group is null || !groups.TryGetValue( group.ToLowerInvariant(), out var from ) ) continue;
			vehicles.Add( new Vehicle( name.ToLowerInvariant(), Table.WithoutEnding( mesh ), Merged( row, from, defaults ) ) );
		}
		return vehicles;
	}

	static List<(string Path, string Value)> Merged( Row row, Row group, Row defaults )
	{
		var values = new List<(string, string)>();
		// A list is the vehicle's, or its group's, or the defaults': never some of each
		var plain = new Dictionary<string, List<string>>();
		foreach ( var from in new[] { defaults, group, row } )
			foreach ( var (path, list) in from.Plain )
				if ( !(from == defaults && path.StartsWith( "axles/" )) && path is not ("name" or "group") ) plain[path] = list;
		foreach ( var (path, list) in plain )
			foreach ( var value in list ) values.Add( (path, value) );

		for ( int k = 0; k < Math.Max( row.Axles.Count, group.Axles.Count ); k++ )
		{
			var axle = new Dictionary<string, string> { ["wheel_does_steer"] = "false", ["wheel_does_handbrake"] = "false", ["wheel_engine_torque"] = "0", ["wheel_spring_power"] = "1" };
			foreach ( var (path, list) in defaults.Plain )
				if ( path.StartsWith( "axles/" ) ) axle[s_axleNames.GetValueOrDefault( path.Substring( 6 ), path.Substring( 6 ) )] = list[0];
			foreach ( var from in new[] { group, row } )
				if ( k < from.Axles.Count )
					foreach ( var (path, value) in from.Axles[k] ) axle[path] = value;
			foreach ( var (path, value) in axle ) values.Add( ($"axles/{k}/{path}", value) );
		}

		// A camera has what the group's of the same number has, past those what the defaults have; the group's others follow
		var ofDefaults = new Dictionary<string, string>();
		foreach ( var (path, list) in defaults.Plain )
			if ( s_cameraNames.Contains( path.Split( '/' )[0] ) ) ofDefaults[path] = list[0];
		var cameras = new List<Dictionary<string, string>>();
		void AddCamera( Dictionary<string, string> under, Dictionary<string, string> own )
		{
			var camera = new Dictionary<string, string>( under );
			foreach ( var (path, value) in own ) camera[path] = value;
			cameras.Add( camera );
		}
		var ofGroup = new List<Dictionary<string, string>>();
		foreach ( var own in group.Cameras )
		{
			AddCamera( ofDefaults, own );
			ofGroup.Add( cameras[^1] );
		}
		cameras.Clear();
		for ( int k = 0; k < row.Cameras.Count; k++ )
		{
			var under = k < ofGroup.Count ? ofGroup[k].Where( x => s_cameraNames.Contains( x.Key.Split( '/' )[0] ) ).ToDictionary( x => x.Key, x => x.Value ) : ofDefaults;
			AddCamera( under, row.Cameras[k] );
		}
		bool Turrets( Dictionary<string, string> camera ) => camera.GetValueOrDefault( "turret_camera", "" ).Equals( "true", StringComparison.OrdinalIgnoreCase );
		for ( int k = 0, own = cameras.Count; k < Math.Min( own, ofGroup.Count ) && cameras.Count <= 2; k++ )
			if ( Turrets( cameras[k] ) && !Turrets( ofGroup[k] ) ) cameras.Add( ofGroup[k] );
		for ( int k = cameras.Count; k < ofGroup.Count; k++ ) cameras.Add( ofGroup[k] );
		if ( cameras.Count == 0 || cameras.Count <= 2 && cameras.All( Turrets ) ) cameras.Add( ofDefaults );
		for ( int k = 0; k < cameras.Count; k++ )
			foreach ( var (path, value) in cameras[k] ) values.Add( ($"cameras/{k}/{path}", value) );

		var mounts = row.Mounts.Count > 0 ? row.Mounts : group.Mounts;
		for ( int k = 0; k < mounts.Count; k++ )
			foreach ( var (path, value) in mounts[k] ) values.Add( ($"turrets/{k}/{path}", value) );
		return values;
	}

	/// <summary>A row of one of the tables.</summary>
	sealed class Row
	{
		public Dictionary<string, List<string>> Plain { get; } = new();
		public List<List<(string Path, string Value)>> Axles { get; } = new();
		public List<Dictionary<string, string>> Cameras { get; } = new();
		public List<List<(string Path, string Value)>> Mounts { get; } = new();

		public string Text( string path ) => Plain.TryGetValue( path, out var list ) ? list[0] : null;

		public static Row Of( string text )
		{
			foreach ( var name in s_left ) text = Table.Without( text, name );
			var row = new Row();
			foreach ( var axle in Table.Elements( Table.First( text, "Axles" ), "Axle" ) ) row.Axles.Add( Leaves( axle ).ToList() );
			foreach ( var camera in Table.Elements( Table.First( text, "Cameras" ), "Camera" ) )
			{
				var values = new Dictionary<string, string>();
				foreach ( var (path, value) in Leaves( camera ) ) values[path] = value;
				row.Cameras.Add( values );
			}
			foreach ( var mount in Table.Elements( Table.First( text, "Turrets" ), "Mount" ) ) row.Mounts.Add( Leaves( mount ).ToList() );
			if ( row.Axles.Count > 0 ) text = Table.Without( text, "Axles" );
			foreach ( var (path, value) in Leaves( Table.Without( Table.Without( text, "Cameras" ), "Turrets" ) ) )
			{
				if ( !row.Plain.TryGetValue( path, out var list ) ) row.Plain[path] = list = new();
				list.Add( value );
			}
			return row;
		}
	}

	/// <summary>
	/// The vehicles for game code. A line each, its parts with tabs between: "vehicle" and its name, "mesh" and what its model is called, then each of its
	/// values. After them every turret, the vehicles' and the standing ones, the engines' and tyres' sounds and ways of getting in they have ("turret",
	/// "engine", "tires", "interaction", each with its name) and the game's settings ("tweaks"). A turret has its weapon's thing (weapon_thing) and what it sounds like
	/// turning (turning_loop), a vehicle its horn (horn_loop), both by the names of sounds that go on until they are stopped, and an interaction of each of its animations the frames
	/// (30 a second) of what happens in it (door start, door end, camera, ...).
	/// </summary>
	public static string Listing( Func<string, string> read, IEnumerable<Vehicle> vehicles )
	{
		var lines = new List<string>();
		var used = new HashSet<string>();
		// What goes on until it is stopped is named by what it starts with
		var loops = new Dictionary<string, string>();
		foreach ( var loop in Table.Elements( Table.Rows( read( "foley_alr.xtbl" ) ), "Attack_Loop_Release" ) )
			if ( Table.First( loop, "Near_Attack" ) is { Length: > 0 } attack ) loops.TryAdd( attack.ToLowerInvariant(), Table.First( loop, "Name" ).ToLowerInvariant() );
		foreach ( var vehicle in vehicles )
		{
			lines.Add( $"vehicle\t{vehicle.Name}" );
			lines.Add( $"mesh\t{vehicle.Mesh}" );
			foreach ( var (path, value) in vehicle.Values )
			{
				lines.Add( $"{path}\t{value}" );
				if ( path == "foley/horn" && loops.TryGetValue( value.ToLowerInvariant(), out var horn ) ) lines.Add( $"foley/horn_loop\t{horn}" );
				if ( path.EndsWith( "/attachedturret" ) || path is "foley/engine" or "vehicle_interaction" ) used.Add( value.ToLowerInvariant() );
			}
		}
		var things = new Dictionary<string, string>();
		foreach ( var weapon in Table.Elements( Table.Rows( read( "weapons.xtbl" ) ), "Weapon" ) )
			if ( Table.First( weapon, "Item_3d" ) is { Length: > 0 } thing ) things.TryAdd( Table.First( weapon, "Name" ).ToLowerInvariant(), thing.ToLowerInvariant() );
		void Add( string table, string element, string kind, bool all = false )
		{
			foreach ( var text in Table.Elements( Table.Rows( read( table ) ), element ) )
			{
				var name = Table.First( text, "Name" ).ToLowerInvariant();
				if ( !all && !used.Contains( name ) ) continue;
				lines.Add( $"{kind}\t{name}" );
				foreach ( var (path, value) in Leaves( Table.Without( Table.Without( text, "_Editor" ), "Description" ) ) )
				{
					lines.Add( $"{path}\t{value}" );
					if ( kind == "turret" && path == "weapon" && things.TryGetValue( value.ToLowerInvariant(), out var thing ) ) lines.Add( $"weapon_thing\t{thing}" );
					if ( kind == "turret" && path == "turning_loop_cue" && loops.TryGetValue( value.ToLowerInvariant(), out var loop ) ) lines.Add( $"turning_loop\t{loop}" );
				}
			}
		}
		// Every turret: the zones' standing ones (object_turret_spawn_node turret_type) too
		Add( "turrets.xtbl", "Turret", "turret", true );
		Add( "foley_engine.xtbl", "Engine", "engine" );
		Add( "foley_tires.xtbl", "Tires", "tires", true );
		Add( "vehicle_wheel_surface_effects.xtbl", "Vehicle_wheel_surface_effect", "surface", true );
		var triggers = new Dictionary<string, string>();
		foreach ( var file in Table.Elements( Table.Rows( read( "anim_files.xtbl" ) ), "Anim_file" ) )
			triggers.TryAdd( Table.WithoutEnding( Table.First( file, "Filename" ) ), Table.First( file, "Triggers" ) );
		foreach ( var text in Table.Elements( Table.Rows( read( "vehicle_interactions.xtbl" ) ), "Vehicle" ) )
		{
			var name = Table.First( text, "Name" ).ToLowerInvariant();
			if ( !used.Contains( name ) ) continue;
			lines.Add( $"interaction\t{name}" );
			int number = 0;
			foreach ( var waypoint in Table.Elements( Table.First( text, "Waypoints" ), "Waypoint" ) )
			{
				foreach ( var (path, value) in Leaves( waypoint ) ) lines.Add( $"waypoints/{number}/{path}\t{value}" );
				number++;
			}
			number = 0;
			foreach ( var way in Table.Elements( Table.First( text, "Waypoint_transitions" ), "Waypoint_transition" ) )
			{
				foreach ( var (path, value) in Leaves( way ) ) lines.Add( $"transitions/{number}/{path}\t{value}" );
				number++;
			}
			// Player_prompt_only_at_entry and the like
			foreach ( var flag in Table.Elements( Table.First( text, "Vehicle_Interaction_Flags" ), "Flag" ) ) lines.Add( $"vehicle_interaction_flags/flag\t{flag.Trim()}" );
			if ( Table.First( text, "Anim_Set" ).ToLowerInvariant() is not { Length: > 0 } set ) continue;
			lines.Add( $"anim_set\t{set}" );
			if ( read( set + ".xtbl" ) is not { } animations ) continue;
			foreach ( Match match in Regex.Matches( animations, "<Action>(.*?)</Action>", RegexOptions.Singleline ) )
			{
				string action = Table.First( match.Groups[1].Value, "ID" ).ToLowerInvariant(), clip = Table.WithoutEnding( Table.First( match.Groups[1].Value, "Filename" ) );
				foreach ( var trigger in Table.Elements( triggers.GetValueOrDefault( clip, "" ), "Trigger" ) )
					if ( Table.First( trigger, "Name" ).ToLowerInvariant() is var what && !what.EndsWith( "-foot" ) ) lines.Add( $"frames/{action}/{what}\t{Table.First( trigger, "Frame" )}" );
			}
		}
		lines.Add( "tweaks\t" );
		foreach ( var text in Table.Elements( Table.Rows( read( "tweak_table.xtbl" ) ), "Tweak_Table_Entry" ) )
			if ( Table.First( text, "Category" ).StartsWith( "Vehicles" ) || Table.First( text, "Name" ).StartsWith( "Vehicle_" ) )
				lines.Add( $"{Table.First( text, "Name" ).ToLowerInvariant()}\t{Table.First( text, "Value" )}" );
		return string.Join( '\n', lines );
	}

	/// <summary>Those that there are several of, each with more in it.</summary>
	static readonly string[] s_numbered = { "Entry", "Foley_Set", "Material_Foley_Set", "Interaction" };

	/// <summary>The elements that have no others in them, with those they are in.</summary>
	static IEnumerable<(string Path, string Value)> Leaves( string text, string under = "" )
	{
		var numbers = new Dictionary<string, int>();
		foreach ( Match match in Regex.Matches( text, "<(\\w+)>(.*?)</\\1>", RegexOptions.Singleline ) )
		{
			string path = under + match.Groups[1].Value.ToLowerInvariant(), value = match.Groups[2].Value.Trim();
			if ( s_numbered.Contains( match.Groups[1].Value ) )
			{
				int number = numbers.GetValueOrDefault( path );
				numbers[path] = number + 1;
				path += $"/{number}";
			}
			if ( !value.Contains( '<' ) )
			{
				if ( value.Length > 0 ) yield return (path, value);
				continue;
			}
			foreach ( var leaf in Leaves( value, path + "/" ) ) yield return leaf;
		}
	}
}
