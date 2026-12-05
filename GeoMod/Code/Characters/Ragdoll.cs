using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Characters;

/// <summary>
/// Guerrilla's ragdoll of a person, as bodies and joints of the model. Guerrilla has no file for it: create_ragdoll (Re-Mars-tered 0x82DEC0) builds
/// the same 12 parts for every human from constants, finding the bones by a part of their names (0xC95920), and get_ragdoll_info (0x811C00) gives
/// their sizes and masses (91.6 kg in all). RFA-Mod's notes on porting it (game-notes.md, "People: Guerrilla's ragdoll") hold the numbers.
/// </summary>
public static class Ragdoll
{
	/// <summary>One of the parts: from one bone to another, joined to its parent.</summary>
	/// <param name="Radius">In metres.</param>
	/// <param name="Mass">In kilograms.</param>
	/// <param name="Friction">The joint's max_friction_torque.</param>
	/// <param name="Low">The cone's least, or a hinge's least bend, in degrees.</param>
	/// <param name="High">The most.</param>
	/// <param name="Twist">The axis it twists about, in the base pose (right, up, forward); zero for along the part.</param>
	/// <param name="Toward">Which way its cone leans (by the middle of Low and High), or for a hinge which way it bends.</param>
	/// <param name="Hinge">Whether it only bends one way: knees and elbows.</param>
	sealed record Part( string Start, string End, int Parent, float Radius, float Mass, float Friction, float Low, float High, float TwistLow, float TwistHigh, Vec3 Twist, Vec3 Toward, bool Hinge );

	static readonly Vec3 Up = new( 0, 1, 0 ), Down = new( 0, -1, 0 ), Ahead = new( 0, 0, 1 ), Back = new( 0, 0, -1 );

	/// <summary>In Guerrilla's order (enum ragdoll_part): head, body, spine, upper body, upper and lower legs, upper and lower arms, right first.</summary>
	static readonly Part[] s_parts =
	{
		new( "head", "head", 3, 0.125f, 4, 0.3f, -15, 15, -35, 35, Up, default, false ),
		new( "root", "spine1", -1, 0.16f, 20, 0.7f, 0, 0, 0, 0, default, default, false ),
		new( "spine1", "spine2", 1, 0.17f, 20, 0.7f, -25, 25, -5, 5, Ahead, default, false ),
		new( "spine2", "head", 2, 0.17f, 20, 0.7f, -25, 25, -5, 5, Ahead, default, false ),
		new( "r-thigh", "r-calf", 1, 0.12f, 5.5f, 0.7f, -85, -1, -15, 15, Down, Ahead, false ),
		new( "l-thigh", "l-calf", 1, 0.12f, 5.5f, 0.7f, -85, -1, -15, 15, Down, Ahead, false ),
		new( "r-calf", "r-foot", 4, 0.1f, 4.5f, 0.5f, 0, 110, 0, 0, default, Back, true ),
		new( "l-calf", "l-foot", 5, 0.1f, 4.5f, 0.5f, 0, 110, 0, 0, default, Back, true ),
		new( "r-upperarm", "r-foretwist", 3, 0.08f, 2, 0.7f, -45, 10, -20, 20, default, Down, false ),
		new( "l-upperarm", "l-foretwist", 3, 0.08f, 2, 0.7f, -10, 45, -20, 20, default, Down, false ),
		new( "r-foretwist", "r-hand", 8, 0.07f, 1.8f, 0.1f, 10, 80, 0, 0, default, Ahead, true ),
		new( "l-foretwist", "l-hand", 9, 0.07f, 1.8f, 0.1f, 10, 80, 0, 0, default, Ahead, true ),
	};

	/// <summary>Guerrilla's damping of every part, linear and turning, and its inertia times 4.</summary>
	const float Damping = 0.2f, TurnDamping = 2, Inertia = 4;

	/// <summary>Adds the parts to a person's model; nothing if its skeleton lacks a bone of them (Armageddon's people).</summary>
	/// <param name="names">Each bone's name in the model.</param>
	/// <param name="point">Where a place of the skeleton is in the model.</param>
	/// <param name="scale">The person's size.</param>
	public static bool Add( ModelBuilder builder, IReadOnlyList<RigBone> bones, IReadOnlyList<string> names, Func<Vec3, Vector3> point, float scale )
	{
		int Find( string name )
		{
			for ( int b = 0; b < bones.Count; b++ )
				if ( bones[b].Name.Contains( name, StringComparison.OrdinalIgnoreCase ) ) return b;
			return -1;
		}
		var ends = s_parts.Select( x => (Find( x.Start ), Find( x.End )) ).ToArray();
		if ( ends.Any( x => x.Item1 < 0 || x.Item2 < 0 ) ) return false;

		var surface = Surface.FindByName( "flesh" ) ?? Surface.FindByName( "default" );
		var starts = new Vector3[s_parts.Length];
		var right = Units.Direction( new Vec3( 1, 0, 0 ) );
		for ( int p = 0; p < s_parts.Length; p++ )
		{
			var part = s_parts[p];
			Vector3 a = point( bones[ends[p].Item1].Position ), b = point( bones[ends[p].Item2].Position );
			starts[p] = a;
			float radius = part.Radius * Units.Inches * scale;
			var body = builder.AddBody( part.Mass, surface, names[ends[p].Item1] );
			body.SetBindPose( new Transform( a ) ).SetDamping( Damping, TurnDamping ).SetInertiaScale( Inertia );
			if ( a.Distance( b ) < radius ) body.AddSphere( new Sphere( Vector3.Zero, radius ), null );
			else body.AddCapsule( new Capsule( Vector3.Zero, b - a, radius ), null );
		}
		// Each joint where its part begins, its twist about its frame's x (create_ragdoll_contraint 0x82DB10; the notes' "ragdoll.md" has its table)
		var forward = Units.Direction( Ahead );
		for ( int p = 0; p < s_parts.Length; p++ )
		{
			var part = s_parts[p];
			if ( part.Parent < 0 ) continue;
			var along = point( bones[ends[p].Item2].Position ) - starts[p];
			along = along.Length > 0.01f ? along.Normal : Vector3.Up;
			var toward = part.Toward == default ? Vector3.Zero : Units.Direction( part.Toward ).Normal;
			var its = starts[p] - starts[part.Parent];
			if ( part.Hinge )
			{
				// About what is square to the part and the way it bends: Guerrilla's cross of its parent's and its own directions, knees across, elbows
				// in the plane of the arm and the front
				var axis = Vector3.Cross( toward, along );
				axis = axis.Length > 0.1f ? axis.Normal : right;
				var turn = Rotation.LookAt( axis, MathF.Abs( axis.Dot( forward ) ) > 0.9f ? Vector3.Up : forward );
				builder.AddHingeJoint( part.Parent, p, new Transform( its, turn ), new Transform( Vector3.Zero, turn ), false ).WithTwistLimit( part.Low, part.High ).WithFriction( part.Friction );
				continue;
			}
			var twist = part.Twist == default ? along : Units.Direction( part.Twist ).Normal;
			var up = MathF.Abs( twist.Dot( Vector3.Up ) ) > 0.9f ? forward : Vector3.Up;
			var rest = Rotation.LookAt( twist, up );
			// The cone is half as wide as its limits and its middle leans by their middle (Guerrilla turns twist A about the plane axis by it)
			var middle = rest;
			float lean = MathF.Abs( part.Low + part.High ) / 2;
			var side = toward - twist * twist.Dot( toward );
			if ( lean > 0 && side.Length > 0.01f ) middle = Rotation.LookAt( Lean( twist, twist, side.Normal, lean ), Lean( up, twist, side.Normal, lean ) );
			builder.AddBallJoint( part.Parent, p, new Transform( its, middle ), new Transform( Vector3.Zero, rest ), false )
				.WithSwingLimit( (part.High - part.Low) / 2 ).WithTwistLimit( part.TwistLow, part.TwistHigh ).WithFriction( part.Friction );
		}
		return true;
	}

	/// <summary>Turns a direction in the plane of a and b, from a toward b, by so many degrees.</summary>
	static Vector3 Lean( Vector3 v, Vector3 a, Vector3 b, float degrees )
	{
		float c = MathF.Cos( degrees * MathF.PI / 180 ), s = MathF.Sin( degrees * MathF.PI / 180 );
		float va = v.Dot( a ), vb = v.Dot( b );
		return v - a * va - b * vb + (a * c + b * s) * va + (b * c - a * s) * vb;
	}
}
