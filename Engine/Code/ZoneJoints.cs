using System.Globalization;

namespace RedFaction;

/// <summary>
/// Guerrilla's constraints (class constraint): the joints that hold one of a zone's objects to another, from the mount's listing of a zone's
/// objects (zones/&lt;zone&gt;.objects, ZoneObjects.Listing). A constraint names its host and its child (host_handle, child_handle) and a
/// template (constraint_template, 156 bytes, Guerrilla's PDB): +0x00 its type, +0x10 the child's frame (body_a_transform, a matrix43: three
/// rows then a place, in the child's own metres and axes), +0x48 the host's (body_b_transform, unused), +0x78 the threshold it breaks at, +0x7C
/// the type's data. constraint::stream (RM 0xA39690) makes it once both are there, in Havok, by type (its jump table at 0xA39AD0):
/// <list type="bullet">
/// <item>0, a point (havok_create_point_constraint RM 0x83D350, a ball and socket);</item>
/// <item>1, a hinge (havok_create_hinge_constraint RM 0x83D1C0, a limited hinge): its data limited (int), the least and most angle in radians
/// (-1e14, 1e14 when not limited), and friction (havok_constraint_set_friction RM 0x80E620, set when above 0: the hinge's most friction torque);</item>
/// <item>2, a slide (havok_create_slide_constraint RM 0x83D090, a prismatic joint along the axis, always limited by the least and most);</item>
/// <item>3, a ragdoll joint (it warns "Int3 critical function" first);</item>
/// <item>4, a motor: its child is the hinge it turns, its data a speed in radians a second and a gain (havok_constraint_add_motor RM 0x817E10:
/// a velocity motor of most torque gain × 10,000, tau 0.8); its host may be missing.</item>
/// </list>
/// The joint is at the child's place moved by its frame's place, about its frame's second row (up), both turned as the child stands
/// (0xA39734-0xA397AD); the attach pieces are those nearest that place, within a metre (rfg_mover::attach_index RM 0x73C8F0,
/// query_closest_subpiece_sphere). A threshold above 0 makes it breakable at that solver impulse (havok_constraint_create RM 0x83CD40,
/// hkpBreakableConstraintData); -1 never breaks.
/// Checked over the 102 world zones of Re-Mars-tered (the Steam Edition's are the same): 186 constraints in 19 zones. 92 hinges, all between two
/// rfg_movers, the child never anchored to the world: the 19 wind turbines' blades on their towers and the big mining machine's blade, free, and
/// 72 parts of the cranes (0101crane_a), 36 free, 18 within ±70° and 18 within ±40°; all with friction 10. 20 motors: the turbines' (speed 25,
/// gain 750) and the mining machine's (3, 100,000, with no host). 74 slides with both limits 0, holding banners and flags (items) to buildings.
/// No point or ragdoll joint; every threshold is -1, every attach index and body index -1. The joint's place is the constraint's own "op" to
/// 0.1 mm in all 92 hinges.
/// Here: the hinges, with their motors. The slides wait for the banners, which the test game doesn't place yet.
/// </summary>
public static class ZoneJoints
{
	/// <summary>A hinge: the handles it joins; where it is and its axis in the child's own space (its building's, in inches); its limits in degrees
	/// (none if not <paramref name="Limited"/>); its friction and its motor's speed (radians a second) and most torque, in Guerrilla's newton metres (0: none).</summary>
	public sealed record Hinge( uint Handle, uint Host, uint Child, Vector3 Place, Vector3 Axis, bool Limited, float Least, float Most, float Friction, float Speed, float Torque );

	const int TemplateSize = 156, HingeType = 1, MotorType = 4, ChildFrame = 0x10, Data = 0x7C;

	/// <summary>havok_constraint_add_motor's force: the gain times this.</summary>
	const float GainTorque = 10000;

	/// <summary>A zone's hinges, with what their motors give them.</summary>
	public static List<Hinge> Read( string listing )
	{
		var hinges = new List<(uint Handle, uint Host, uint Child, byte[] Template)>();
		var motors = new Dictionary<uint, (float Speed, float Gain)>();
		uint handle = 0;
		bool constraint = false;
		byte[] template = null, host = null, child = null;
		var lines = listing.Split( '\n' );
		for ( int n = 0; n <= lines.Length; n++ )
		{
			string line = n < lines.Length ? lines[n] : "";
			if ( n < lines.Length && (line.Length == 0 || line.StartsWith( '\t' )) )
			{
				if ( !constraint || line.Length == 0 ) continue;
				// A property: its name, its type, its value (hex for what isn't text)
				var parts = line.Substring( 1 ).TrimEnd( '\r' ).Split( ' ', 3 );
				if ( parts.Length < 3 ) continue;
				if ( parts[0] == "template" ) template = Convert.FromHexString( parts[2] );
				else if ( parts[0] == "host_handle" ) host = Convert.FromHexString( parts[2] );
				else if ( parts[0] == "child_handle" ) child = Convert.FromHexString( parts[2] );
				continue;
			}
			// An object's line, or the listing's end: the object before it is done
			if ( constraint && template is { Length: TemplateSize } && child is { Length: 4 } )
			{
				int type = BitConverter.ToInt32( template, 0 );
				uint to = BitConverter.ToUInt32( child, 0 );
				if ( type == HingeType && host is { Length: 4 } ) hinges.Add( (handle, BitConverter.ToUInt32( host, 0 ), to, template) );
				else if ( type == MotorType ) motors[to] = (BitConverter.ToSingle( template, Data ), BitConverter.ToSingle( template, Data + 4 ));
			}
			template = host = child = null;
			var words = line.Split( ' ', 3 );
			constraint = words[0] == "constraint" && words.Length > 1 && uint.TryParse( words[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out handle );
		}

		var read = new List<Hinge>();
		foreach ( var (each, from, to, data) in hinges )
		{
			bool limited = BitConverter.ToInt32( data, Data ) != 0;
			var (speed, gain) = motors.GetValueOrDefault( each );
			// Turns are the other way round in s&box's axes, as they are the other hand (GeoMod.Units.Turn)
			read.Add( new Hinge( each, from, to, GeoMod.Units.Point( Vector( data, ChildFrame + 36 ) ), -GeoMod.Units.Direction( Vector( data, ChildFrame + 12 ) ).Normal, limited,
				limited ? MathX.RadianToDegree( BitConverter.ToSingle( data, Data + 4 ) ) : 0, limited ? MathX.RadianToDegree( BitConverter.ToSingle( data, Data + 8 ) ) : 0,
				MathF.Max( 0, BitConverter.ToSingle( data, Data + 12 ) ), speed > 0 && gain > 0 ? speed : 0, speed > 0 && gain > 0 ? gain * GainTorque : 0 ) );
		}
		return read;
	}

	static System.Numerics.Vector3 Vector( byte[] data, int at ) => new( BitConverter.ToSingle( data, at ), BitConverter.ToSingle( data, at + 4 ), BitConverter.ToSingle( data, at + 8 ) );
}
