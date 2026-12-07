using System.Globalization;

namespace RedFaction;

/// <summary>
/// Guerrilla's shape cutters (shape_cutter): the damage its zones are made with, the Mohole's broken pipes and its ruins, from the mount's
/// listing of a zone's objects (zones/&lt;zone&gt;.objects, ZoneObjects.Listing). A cutter is a sphere: "op", where it is (48 bytes, a place in
/// the world then a turn, in Guerrilla's metres and axes), and "outer_radius"; the zones have nothing else of it (shape_cutter::serialize
/// RM 0x728820 reads flags, the source, the owner and an explosion too, which only blasts set). Once its zone streams in it cuts once
/// (shape_cutter_do_frame RM 0x7302C0, shape_cutter::do_cut RM 0x728400): every rfg_mover whose box its sphere reaches
/// (world::collect_objects&lt;object_mover&gt;), whatever it is a child of, has the pieces it reaches cut off (rfg_dyn_apply_shape_cutter RM
/// 0x733C40, <see cref="Structure.ShapeCut"/>); a general_mover it reaches takes 50,000 damage (RM 0x7287C4). It is made again, and cuts
/// again, each time its zone streams in, and what it cut stays so as Guerrilla keeps its buildings' state.
/// Checked over the 102 world zones of both editions: 319 cutters in 14 zones (60 at most, terr01_07_10; the Mohole's terr01_10_09 54).
/// 280 reach the rfg_mover they are children of (5 children don't), 110 times another, never one of another zone; one reaches a
/// general_mover (tank_empty01_a, terr01_03_12), which isn't damaged here.
/// </summary>
public static class ZoneShapeCutters
{
	/// <summary>A cutter: where it is in the world, and how far it reaches, in inches.</summary>
	public readonly record struct Cutter( Vector3 At, float Radius );

	const float M = 39.37f;

	/// <summary>The cutters that reach each rfg_mover of a zone, by the mover's handle (ZoneData.Thing.Handle); each in the order the zone has them.</summary>
	public static Dictionary<uint, List<Cutter>> Read( string listing )
	{
		var movers = new List<(uint Handle, Vector3 Min, Vector3 Max)>();
		var cutters = new List<(Vector3 At, float Radius)>();
		string[] head = null;
		byte[] op = null, radius = null;
		foreach ( var line in listing.Split( '\n' ) )
		{
			if ( line.Length == 0 ) continue;
			if ( !line.StartsWith( '\t' ) )
			{
				Take( head, op, radius, movers, cutters );
				head = line.TrimEnd( '\r' ).Split( ' ' );
				op = radius = null;
				continue;
			}
			if ( head is null || head[0] != "shape_cutter" ) continue;
			// A property: its name, its type, its value (hex for what isn't text)
			var parts = line.Substring( 1 ).TrimEnd( '\r' ).Split( ' ', 3 );
			if ( parts.Length < 3 ) continue;
			if ( parts[0] == "op" ) op = Convert.FromHexString( parts[2] );
			else if ( parts[0] == "outer_radius" ) radius = Convert.FromHexString( parts[2] );
		}
		Take( head, op, radius, movers, cutters );

		var reached = new Dictionary<uint, List<Cutter>>();
		foreach ( var (at, r) in cutters )
			foreach ( var (handle, min, max) in movers )
			{
				// The nearest point of the mover's box, as world::collect_objects tests a sphere against what it holds
				var near = new Vector3( at.x.Clamp( min.x, max.x ), at.y.Clamp( min.y, max.y ), at.z.Clamp( min.z, max.z ) );
				if ( near.Distance( at ) > r ) continue;
				if ( !reached.TryGetValue( handle, out var list ) ) reached[handle] = list = new();
				// Guerrilla's x is s&box's -y, its z s&box's x
				list.Add( new Cutter( new Vector3( at.z, -at.x, at.y ) * M, r * M ) );
			}
		return reached;
	}

	/// <summary>An object of the listing read to its end: a mover's box, or a cutter's sphere, both in Guerrilla's metres and axes.</summary>
	/// <param name="head">Its line: class, handle, parent, sibling, child, number, flags, then its box.</param>
	static void Take( string[] head, byte[] op, byte[] radius, List<(uint, Vector3, Vector3)> movers, List<(Vector3, float)> cutters )
	{
		if ( head is null || head.Length < 13 ) return;
		if ( head[0] == "rfg_mover" && uint.TryParse( head[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint handle ) )
			movers.Add( (handle, new Vector3( F( head[7] ), F( head[8] ), F( head[9] ) ), new Vector3( F( head[10] ), F( head[11] ), F( head[12] ) )) );
		else if ( head[0] == "shape_cutter" && op is { Length: >= 12 } && radius is { Length: 4 } )
			cutters.Add( (new Vector3( BitConverter.ToSingle( op, 0 ), BitConverter.ToSingle( op, 4 ), BitConverter.ToSingle( op, 8 ) ), BitConverter.ToSingle( radius, 0 )) );
	}

	static float F( string text ) => float.Parse( text, CultureInfo.InvariantCulture );

	/// <summary>
	/// A building's cutters cut it, once, as its zone has it whole. What that leaves without a way to the ground is gone at once rather
	/// than falling (ours): Guerrilla cuts as the zone streams in, far from the player, where what comes loose falls out of sight
	/// (rfg_dyn_shardify_setup RM 0x7380C0 fades out the small pieces past its debris budget), and a building streamed in again is cut
	/// already, with no debris round it. What is in its sphere and still holds on to the ground stands, as in Guerrilla.
	/// </summary>
	/// <param name="place">Where the building is.</param>
	public static void Apply( Structure structure, Transform place, List<Cutter> cutters )
	{
		foreach ( var cutter in cutters ) structure.ShapeCut( place.PointToLocal( cutter.At ), cutter.Radius );
		foreach ( var (part, _, _) in structure.Settle() ) structure.Remove( part );
		structure.StandsAsCut();
	}
}
