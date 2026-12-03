namespace RfgMountTest;

/// <summary>Brings a hand to a place by its upper and lower arm, as Guerrilla does: the elbow stays in the plane it is in.</summary>
public static class HandIk
{
	/// <summary>How strongly a hand holds on, by the marks of what is done and else of the state. Without any it holds on fully.</summary>
	public static float Strength( float before, string hand, AnimationMixer mixer, float delta )
	{
		ClipNotes.Mark mark = null;
		foreach ( var action in mixer.Actions )
		{
			foreach ( var one in action.Notes.Marks )
				if ( one.Kind == "ik" && one.What == hand && one.Time <= action.Time ) mark = one;
			if ( mark is not null ) break;
		}
		if ( mark is null && mixer.StateNotes is { } notes )
			foreach ( var one in notes.Marks )
				if ( one.Kind == "ik" && one.What == hand )
				{
					mark = one;
					break;
				}
		if ( mark is null ) return 1;
		bool holds = mark.More[0] == "1";
		if ( !float.TryParse( mark.More[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rate ) || rate == 0 ) return holds ? 1 : 0;
		return (before + (holds ? rate : -rate) * delta).Clamp( 0, 1 );
	}

	/// <param name="upper">The bones that turn, and where the end is.</param>
	/// <param name="parents">Each bone's parent, or -1; parents come first.</param>
	public static void Reach( Transform[] bones, int[] parents, int upper, int lower, Vector3 end, Vector3 target, float strength )
	{
		if ( strength <= 0 || upper < 0 || lower < 0 ) return;
		Vector3 shoulder = bones[upper].Position, elbow = bones[lower].Position;
		float above = (elbow - shoulder).Length, below = (end - elbow).Length;
		if ( above < 0.01f || below < 0.01f ) return;
		var to = target - shoulder;
		float far = to.Length;
		if ( far < 0.01f ) return;
		// Too far: the arm is straight
		float reach = far.Clamp( MathF.Abs( above - below ) + 0.001f, above + below - 0.001f );
		to /= far;
		var side = elbow - shoulder;
		side -= to * side.Dot( to );
		if ( side.Length < 0.001f ) side = Vector3.Cross( to, Vector3.Up ) is { IsNearZeroLength: false } other ? other : Vector3.Left;
		float along = (above * above - below * below + reach * reach) / (2 * reach);
		var newElbow = shoulder + to * along + side.Normal * MathF.Sqrt( MathF.Max( 0, above * above - along * along ) );
		var newEnd = shoulder + to * reach;

		var first = Between( elbow - shoulder, newElbow - shoulder );
		Turn( bones, parents, upper, shoulder, Rotation.Slerp( Rotation.Identity, first, strength ) );
		var second = Between( first * (end - elbow), newEnd - newElbow );
		Turn( bones, parents, lower, bones[lower].Position, Rotation.Slerp( Rotation.Identity, second, strength ) );
	}

	/// <summary>The shortest turn from one way to another.</summary>
	static Rotation Between( Vector3 from, Vector3 to )
	{
		from = from.Normal;
		to = to.Normal;
		var axis = Vector3.Cross( from, to );
		float angle = MathF.Atan2( axis.Length, from.Dot( to ) );
		return axis.Length < 0.00001f ? Rotation.Identity : Rotation.FromAxis( axis.Normal, angle.RadianToDegree() );
	}

	static void Turn( Transform[] bones, int[] parents, int bone, Vector3 round, Rotation by )
	{
		for ( int b = bone; b < bones.Length; b++ )
		{
			int up = b;
			while ( up > bone ) up = parents[up];
			if ( up != bone ) continue;
			bones[b] = new Transform( round + by * (bones[b].Position - round), by * bones[b].Rotation, bones[b].Scale );
		}
	}
}
