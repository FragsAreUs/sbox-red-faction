using System.Text;
using System.Text.RegularExpressions;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// Every object in a zone (.rfgzone_pc) or in an activity's or mission's layer (.layer_pc) with all its properties, for game code to make what it
/// knows of.
/// </summary>
public static class ZoneObjects
{
	const int Header = 56, Text = 4;

	/// <summary>The kinds of things there are.</summary>
	const string Classes =
		"cover_node rfg_mover navpoint general_mover player_start multi_object_marker multi_object_flag multi_object_backpack object_action_node weapon " +
		"object_squad_spawn_node object_guard_node object_dummy object_path_road object_vehicle_spawn_node object_spawn_region shape_cutter " +
		"object_bounding_box trigger_region object_patrol ladder item constraint object_bftp_node object_turret_spawn_node obj_zone object_raid_node " +
		"object_npc_spawn_node object_delivery_node object_activity_spawn marauder_ambush_region object_restricted_area object_mission_start_node " +
		"object_effect effect_streaming_node object_roadblock_node object_demolitions_master_node object_house_arrest_node object_courier_end_point " +
		"object_area_defense_node object_convoy object_convoy_end_point object_safehouse object_riding_shotgun_node object_upgrade_node " +
		"object_ambient_behavior_region object_air_strike_defense_node obj_light";

	/// <summary>The properties that the game's description of them (rfg_zonex_format.txt) leaves out.</summary>
	const string Properties =
		"op just_pos obj_links path_road_data path_road_struct chunk_name props dest_checksum uid gameplay_props covernode_data mtype world_anchors navpoint_data gm_flags dynamic_links chunk_flags " +
		"path_road_flags template warning_num_triangles warning_num_points yellow_triangles warning_triangles yellow_num_points yellow_num_triangles " +
		"yellow_polygon warning_polygon nav_orient";

	/// <summary>Armageddon's kinds that its description of them names otherwise: buildings and props (its obj_chunk_ref) are written as these.</summary>
	const string ArmageddonClasses = "rfg_mover general_mover constraint object_squad_spawn_node";

	/// <summary>The properties Armageddon's tools wrote that its description leaves out, besides Guerrilla's.</summary>
	const string ArmageddonProperties =
		"lod_props anchor_data logic_handler_buffer anim_rig_fine_aim_snap anim_rig_child_essential bone_strength anim_rig_children " +
		"object_space_bounding_box_min object_space_bounding_box_max object_spline_data object_spline_flags object_spline_struct";

	/// <summary>The names by their hashes: files have the hashes only. Kinds and properties are hashed in different ways.</summary>
	/// <param name="armageddon">Whether the description is Armageddon's: its kinds are named from it too (Guerrilla's are listed here).</param>
	public static Dictionary<uint, string> Names( string description, bool armageddon = false )
	{
		var names = new Dictionary<uint, string>();
		foreach ( var name in Classes.Split( ' ' ) ) names.TryAdd( ClassHash( name ), name );
		foreach ( var name in Properties.Split( ' ' ) ) names.TryAdd( Bytes.Hash( name ), name );
		if ( armageddon )
		{
			foreach ( var name in ArmageddonClasses.Split( ' ' ) ) names.TryAdd( ClassHash( name ), name );
			foreach ( var name in ArmageddonProperties.Split( ' ' ) ) names.TryAdd( Bytes.Hash( name ), name );
		}
		foreach ( Match word in Regex.Matches( description ?? "", "[A-Za-z_][A-Za-z0-9_]*" ) )
		{
			names.TryAdd( Bytes.Hash( word.Value ), word.Value.ToLowerInvariant() );
			if ( armageddon ) names.TryAdd( ClassHash( word.Value.ToLowerInvariant() ), word.Value.ToLowerInvariant() );
		}
		return names;
	}

	/// <summary>A kind's hash: each letter after turning the hash 6 bits.</summary>
	public static uint KindHash( string name ) => ClassHash( name.ToLowerInvariant() );

	static uint ClassHash( string name )
	{
		uint hash = 0;
		foreach ( char c in name ) hash = hash << 6 ^ hash >> 26 ^ c;
		return hash;
	}

	/// <summary>Where the objects begin: in a layer right after the header (Armageddon's say so in their flags).</summary>
	static int First( byte[] zone, bool layer )
	{
		ZoneFile.Check( zone );
		return layer && !ZoneFile.IsArmageddon( zone ) ? 24 : ZoneFile.Objects( zone );
	}

	/// <summary>
	/// They are written a line each: class, handle, parent, sibling, child, number, flags and the box in Guerrilla's metres and axes; and a line for
	/// each property, that begins with a tab: name, type and value. A text (type 4) is written as it is, anything else as its bytes in hexadecimal.
	/// A name that isn't known is its hash after a #.
	/// </summary>
	public static string Listing( byte[] zone, bool layer, Dictionary<uint, string> names, out int objects, out int unknown )
	{
		int at = First( zone, layer ), missing = 0;
		objects = Bytes.I32( zone, 8 );
		var lines = new List<string>();
		string Name( uint hash )
		{
			if ( names.TryGetValue( hash, out var name ) ) return name;
			missing++;
			return $"#{hash:x8}";
		}
		float F( int from ) => BitConverter.ToSingle( zone, from );
		for ( int i = 0; i < objects; i++ )
		{
			uint U( int from ) => Bytes.U32( zone, at + from );
			int size = Bytes.U16( zone, at + 34 ), properties = Bytes.U16( zone, at + 52 );
			lines.Add( FormattableString.Invariant( $"{Name( U( 0 ) )} {U( 4 ):x8} {U( 36 ):x8} {U( 40 ):x8} {U( 44 ):x8} {U( 48 ):x8} {Bytes.U16( zone, at + 32 ):x4} {F( at + 8 )} {F( at + 12 )} {F( at + 16 )} {F( at + 20 )} {F( at + 24 )} {F( at + 28 )}" ) );
			int p = at + Header;
			for ( int k = 0; k < properties; k++ )
			{
				int type = Bytes.U16( zone, p ), length = Bytes.U16( zone, p + 2 );
				var value = type == Text ? Encoding.UTF8.GetString( zone, p + 8, length ).TrimEnd( '\0' ) : Convert.ToHexString( zone, p + 8, length );
				lines.Add( $"\t{Name( Bytes.U32( zone, p + 4 ) )} {type} {value}" );
				p = (p + 8 + length + 3) & ~3;
			}
			at += size;
		}
		unknown = missing;
		return string.Join( '\n', lines );
	}
}
