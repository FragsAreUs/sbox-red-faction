using Sandbox.Physics;

namespace RedFaction;

/// <summary>
/// Guerrilla's hinges (<see cref="ZoneJoints"/>) as s&amp;box's physics joints between the buildings they join: the wind turbines' blades, the
/// cranes' arms and hooks, the mining machine's blade. What hangs on one is let go once what it hangs on is solid (<see cref="WorldBuilding.Hangs"/>),
/// so it swings or turns; the joint is made once it is loose, and kept while both are solid. As constraint::stream (RM 0xA39690): at the place and about the axis
/// of the child's frame as the child stands then, the child and its host not colliding with each other (ours: Guerrilla's world filter leaves
/// out what a constraint joins, havok_constraint_create RM 0x83CD40 updating it once it is added), limited, with friction, or turned by a motor.
/// It holds by the piece of each that is nearest its place (rfg_mover::attach_index RM 0x73C8F0; ours: the nearest of all, Guerrilla's within a
/// metre or the whole mover) and goes with that piece when it comes off (transfer_attached_objects RM 0x71BB40, object_constraint_transfer):
/// here it is made again on the body that holds that piece now, its limits counted from where it had turned to. Gone with the piece, or with
/// either building's solidity; taken apart when its zone streams out. None of Guerrilla's breaks by force (every threshold is -1).
/// </summary>
public sealed partial class WorldStreamer
{
	/// <summary>A hinge as it is made: the joint and the bodies it joins, the pieces it holds by, how far it has turned since it was first made.</summary>
	sealed class Made
	{
		public Sandbox.Physics.HingeJoint Joint;
		public PhysicsBody Child, Host;
		/// <summary>The building that hangs, as it was when its pieces were found: made anew when its zone streams in again.</summary>
		public WorldBuilding Of;
		public bool Found;
		public int ChildPiece, HostPiece;
		/// <summary>In degrees: how far it had turned when it was last made, and since then.</summary>
		public float Turned, Angle;
		/// <summary>
		/// A motor's: in degrees, how far what hangs, drawn whole, is turned from where its file has it, until it comes loose and is turned so
		/// (<see cref="TurnFar"/>). A turbine's starts anywhere in a turn, as windmill_blade_stream_in_callback (RM 0xA52380, given to
		/// 0101windmill_a_blades by custom_object_set_callbacks RM 0xAD9670) turns the blades by fl_rand_range( 0, 2π ) as they stream in (ours:
		/// once, about the hinge; Guerrilla's about the blades' own z). Null until it is first turned.
		/// </summary>
		public float? Whole;
		/// <summary>Whether what hangs was turned by hand since its motor last turned it.</summary>
		public bool ByHand;
	}

	/// <summary>By zone and hinge; kept while its building is (what it had turned to).</summary>
	readonly Dictionary<(string Zone, uint Hinge), Made> _joints = new();
	/// <summary>The bodies joined now: their loose parts aren't tidied away.</summary>
	readonly HashSet<PhysicsBody> _joinedBodies = new();
	/// <summary>
	/// What hangs, loose already, while what it hangs on isn't solid yet: held still until it is (ours: a zone that streams in again lays its
	/// loose parts where they were, and its buildings are made solid one by one; it would fall, and its joint pull it back into its host).
	/// </summary>
	readonly HashSet<WorldBuilding> _waiting = new();

	/// <summary>Ours: s&amp;box's torques are in kilograms × inches² a second², Guerrilla's (Havok's) in newton metres.</summary>
	const float Torque = 39.37f * 39.37f;

	/// <summary>Whether one of a zone's buildings hangs on a hinge: nothing holds it to the world.</summary>
	bool Hangs( Zone zone, ZoneData.Thing thing ) => !WholeBuildings && !thing.Rock && thing.Handle != 0 && zone.Hung.Contains( thing.Handle );

	bool Joined( WorldBuilding.Chunk chunk ) => _joinedBodies.Contains( chunk.Body );

	bool Waits( WorldBuilding building ) => _waiting.Contains( building );

	WorldBuilding BuildingOf( Zone zone, uint handle ) => zone.Index.TryGetValue( handle, out int index ) ? zone.Buildings.GetValueOrDefault( index ) : null;

	void UpdateJoints()
	{
		_joinedBodies.Clear();
		_waiting.Clear();
		foreach ( var zone in _zones.Values )
		{
			if ( !zone.Ready ) continue;
			foreach ( var hinge in zone.Hinges )
			{
				UpdateJoint( zone, hinge );
				if ( hinge.Torque > 0 ) TurnFar( zone, hinge );
			}
		}
	}

	/// <summary>
	/// A motor's hinge turns what hangs on it while its joint can't: Guerrilla's world is solid in every zone it has loaded, so its turbines'
	/// blades turn as far as they are seen (nothing in windmill_blade_do_frame_callback RM 0xA51C70, windmill_motor_do_frame_callback RM 0xA2C7D0
	/// or the stream-in callbacks RM 0xA52380, 0xA2CB50 looks at how far they are). Ours: here a joint is made only while both are solid
	/// (<see cref="SolidWithin"/>) and what hangs is held still farther than <see cref="UpdateBuildings"/> lets it move, so it is turned by hand
	/// then, at the motor's speed (constraint::stream's motor, havok_constraint_add_motor RM 0x817E10: its target speed), with no physics:
	/// drawn whole while it never came loose, else the part held still that the joint holds. The joint takes over where it was turned to, at
	/// that speed. Turned the way our joint's motor turns it (<see cref="MotorTurns"/>).
	/// </summary>
	void TurnFar( Zone zone, ZoneJoints.Hinge hinge )
	{
		var joined = _joints[(zone.Name, hinge.Handle)];
		if ( !zone.Index.TryGetValue( hinge.Child, out int index ) ) return;
		float step = MotorTurns * MathX.RadianToDegree( hinge.Speed ) * Time.Delta;
		joined.Whole ??= string.Equals( zone.Data.Things[index].Name, "0101windmill_a_blades", StringComparison.OrdinalIgnoreCase ) ? Random.Shared.Float( 0, 360 ) : 0;
		if ( zone.Drawn.TryGetValue( index, out var drawn ) && drawn.IsValid() )
		{
			joined.Whole = (joined.Whole.Value + step) % 360;
			drawn.Transform = Turned( zone.Data.Things[index].Place, hinge, joined.Whole.Value );
			joined.ByHand = true;
			return;
		}
		if ( TakeOver( zone, hinge ) is { } child && child.Turn( joined.ChildPiece, hinge.Place, hinge.Axis, step, true ) ) joined.ByHand = true;
	}

	/// <summary>
	/// What hangs on a motor's hinge, once it is loose: come loose where its file has it, it is turned as far as it was drawn; once its joint
	/// may turn it, it turns as fast as it was turned by hand. Done as it comes loose too (<see cref="Loosened"/>): that is between frames, and
	/// it would be drawn a frame where its file has it. The building that hangs, if it is the one its joint holds.
	/// </summary>
	WorldBuilding TakeOver( Zone zone, ZoneJoints.Hinge hinge )
	{
		var joined = _joints[(zone.Name, hinge.Handle)];
		var child = BuildingOf( zone, hinge.Child );
		if ( child is null || !joined.Found || joined.Of != child ) return null;
		if ( joined.Whole is { } whole && whole != 0 && child.Turn( joined.ChildPiece, hinge.Place, hinge.Axis, whole, false ) ) joined.Whole = 0;
		if ( joined.ByHand && joined.Joint.IsValid() && joined.Child is { MotionEnabled: true } body )
		{
			body.AngularVelocity = body.Transform.NormalToWorld( hinge.Axis ) * MotorTurns * hinge.Speed;
			body.Sleeping = false;
			joined.ByHand = false;
		}
		return child;
	}

	/// <summary>
	/// Which way about the hinge's axis our joint's motor turns what hangs, as s&amp;box's hinge motor does (<see cref="Join"/>): measured in the
	/// editor, the turbines' blades turn at -21 radians a second about it with a speed of 25. Which way Guerrilla's turn wasn't compared.
	/// </summary>
	const float MotorTurns = -1;

	/// <summary>A place turned about a hinge (its place and axis in the place's own space) by so many degrees.</summary>
	static Transform Turned( Transform place, ZoneJoints.Hinge hinge, float degrees )
	{
		var pivot = place.PointToWorld( hinge.Place );
		var turn = Rotation.FromAxis( place.NormalToWorld( hinge.Axis ), degrees );
		return place.WithPosition( pivot + turn * (place.Position - pivot) ).WithRotation( (turn * place.Rotation).Normal );
	}

	/// <summary>What hangs came loose: its joints are made now, before the physics are stepped.</summary>
	void Loosened( WorldBuilding building )
	{
		foreach ( var zone in _zones.Values )
		{
			if ( !zone.Ready || !zone.Index.TryGetValue( building.Thing.Handle, out int index ) || zone.Buildings.GetValueOrDefault( index ) != building ) continue;
			foreach ( var hinge in zone.Hinges )
			{
				if ( hinge.Child != building.Thing.Handle ) continue;
				UpdateJoint( zone, hinge );
				if ( hinge.Torque > 0 ) TakeOver( zone, hinge );
			}
		}
	}

	void UpdateJoint( Zone zone, ZoneJoints.Hinge hinge )
	{
		if ( !_joints.TryGetValue( (zone.Name, hinge.Handle), out var joined ) ) _joints[(zone.Name, hinge.Handle)] = joined = new Made();
		var child = BuildingOf( zone, hinge.Child );
		var host = BuildingOf( zone, hinge.Host );
		if ( child is null || host is null )
		{
			if ( child is not null ) _waiting.Add( child );
			TakeApart( joined );
			return;
		}
		if ( !joined.Found || joined.Of != child )
		{
			// Where the pieces are in their file's places, as Guerrilla's are when they stream in; one laid where it was loose has turned as far as it had
			joined.ChildPiece = child.PieceNearest( hinge.Place ).Piece;
			joined.HostPiece = host.PieceNearest( host.Place.PointToLocal( child.Place.PointToWorld( hinge.Place ) ) ).Piece;
			if ( child.Structure.PartOf( joined.ChildPiece ) == 0 ) joined.Turned = 0;
			(joined.Of, joined.Angle, joined.Found) = (child, 0, true);
		}
		var childBody = child.BodyOf( joined.ChildPiece );
		var hostBody = host.BodyOf( joined.HostPiece );
		int childPart = child.Structure.PartOf( joined.ChildPiece ), hostPart = host.Structure.PartOf( joined.HostPiece );
		if ( childPart != 0 && hostPart == 0 && hostBody is null ) _waiting.Add( child );
		// What hangs comes loose once what it hangs on is there
		if ( childBody is not null && hostBody is not null ) child.LetGo();
		// Nothing to join while neither can move (what hangs is being made loose); one held still is joined all the same
		if ( childBody is null || hostBody is null || childBody == hostBody || childPart == 0 && hostPart == 0 )
		{
			TakeApart( joined );
			return;
		}
		_joinedBodies.Add( childBody );
		_joinedBodies.Add( hostBody );
		// What lies isn't looked at by UpdateBuildings till it is woken
		child.Wake( joined.ChildPiece );
		host.Wake( joined.HostPiece );
		if ( joined.Joint.IsValid() && joined.Child == childBody && joined.Host == hostBody )
		{
			joined.Angle = joined.Joint.Angle;
			// A motor turns on: what was laid asleep, or held still, wakes once it may move
			if ( hinge.Torque > 0 && childBody.Sleeping && childBody.MotionEnabled ) childBody.Sleeping = false;
			return;
		}
		TakeApart( joined );
		Join( joined, hinge, childBody, hostBody );
	}

	/// <summary>The joint made where the child is now: its place and axis are the child's, in the space its pieces have in their building.</summary>
	static void Join( Made joined, ZoneJoints.Hinge hinge, PhysicsBody child, PhysicsBody host )
	{
		var at = child.Transform.PointToWorld( hinge.Place );
		// s&box's hinge turns about its frame's up
		var frame = Rotation.FromToRotation( Vector3.Up, child.Transform.NormalToWorld( hinge.Axis ) );
		var joint = PhysicsJoint.CreateHinge( PhysicsPoint.World( child, at, frame ), PhysicsPoint.World( host, at, frame ) );
		if ( !joint.IsValid() ) return;
		joint.Collisions = false;
		if ( hinge.Limited )
		{
			joint.MinAngle = hinge.Least - joined.Turned;
			joint.MaxAngle = hinge.Most - joined.Turned;
		}
		if ( hinge.Torque > 0 ) joint.SetAngularMotor( hinge.Speed, hinge.Torque * Torque );
		else if ( hinge.Friction > 0 ) joint.Friction = hinge.Friction * Torque;
		child.Sleeping = false;
		(joined.Joint, joined.Child, joined.Host) = (joint, child, host);
	}

	/// <summary>Takes a joint apart, keeping how far it had turned.</summary>
	static void TakeApart( Made joined )
	{
		if ( joined.Joint is null ) return;
		if ( joined.Joint.IsValid() ) joined.Joint.Remove();
		joined.Turned += joined.Angle;
		(joined.Joint, joined.Child, joined.Host, joined.Angle) = (null, null, null, 0);
	}

	/// <summary>A zone streams out: its joints go before its buildings do.</summary>
	void RemoveJoints( Zone zone )
	{
		foreach ( var ((name, _), joined) in _joints )
			if ( name == zone.Name ) TakeApart( joined );
	}
}
