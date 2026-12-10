namespace RfgMountTest;

/// <summary>
/// Ours: Mason's pose firing a gun blind from cover (<see cref="PlayerCover.BlindFire"/>). Guerrilla has no blind-fire clips for the guns: their sets'
/// "cover crouch blind left/right" blends have no parts and there is no "cover stand/crouch left/right blind idle"; only the remote charge has
/// "cover crouch/stand left/right blind shoot". So the pose is made from the clips there are. The body stays hidden, as the cover state has it. The gun
/// hand reaches by its arm to where the clip of peeking out puts it: over low cover "cover crouch X leanup idle", raised to clear the wall, and round an
/// edge "cover stand/crouch X leaning idle". The gun is turned toward where he aims, the other hand stays on it, and each shot kicks it up and back.
/// </summary>
public sealed class CoverBlindPose
{
	const float M = GuerrillaPlayer.M;
	/// <summary>Seconds to raise the gun and to take it down again; the kick's, and how far it kicks: metres back and degrees up.</summary>
	const float RaiseFor = 0.15f, LowerFor = 0.25f, KickFor = 0.12f, KickBack = 0.05f, KickUp = 8;
	/// <summary>How far the gun turns from the peeking clip's way toward where he aims, and how far it is turned out at least round an edge, in degrees.</summary>
	const float MostTurn = 60, LeastOut = 20;

	/// <summary>
	/// The peeking clip's state, its blend's input, how far it is turned from how he faces (degrees), how high the gun's grip goes at least (metres up
	/// from his feet, 0 for no less than the clip has it) and how much further to his left (metres, to his right below 0): that way the gun is turned
	/// out round the edge.
	/// </summary>
	public readonly record struct Peek( string State, float Input, float Yaw, float Above, float Aside );

	/// <summary>An arm's bones: the hand's prop bone, which the clips move on their own and what it holds goes on, the hand, the upper and lower arm.</summary>
	public readonly record struct Arm( int Prop, int Hand, int Upper, int Lower )
	{
		public bool Found => Prop >= 0 && Hand >= 0 && Upper >= 0 && Lower >= 0;
	}

	/// <summary>How far the pose is made, 0 to 1.</summary>
	public float Weight { get; private set; }
	/// <summary>The gun is up: blind shots may go.</summary>
	public bool Raised => Weight >= 1;

	Peek _peek;
	float _kick;
	readonly List<int> _chain = new();

	/// <summary>A shot: the gun kicks.</summary>
	public void Kick() => _kick = 1;

	/// <summary>
	/// Poses the gun arm, the bones in the model's space; once a frame, before the weapon is put in the hand.
	/// </summary>
	/// <param name="peek">What to reach to, or null to take the gun down.</param>
	/// <param name="holding">The arm that holds the gun, and the place on its prop bone that does.</param>
	/// <param name="other">The other arm: its prop bone is put in its hand as the peek has it, for it to take the gun's other handle.</param>
	/// <param name="weapon">The gun, for where its muzzle is.</param>
	/// <param name="aim">Where he aims, in the model's space.</param>
	public void Apply( Transform[] bones, int[] parents, AnimationMixer mixer, Peek? peek, Arm holding, Transform place, Arm other, HeldWeapon weapon,
		Vector3 aim, float delta )
	{
		if ( peek is { } now ) _peek = now;
		Weight = peek is null ? MathF.Max( 0, Weight - delta / LowerFor ) : MathF.Min( 1, Weight + delta / RaiseFor );
		_kick = MathF.Max( 0, _kick - delta / KickFor );
		if ( Weight <= 0 || !holding.Found || _peek.State is null ) return;
		if ( mixer.Set.State( _peek.State ) is not { } entry || entry.Blend.Parts.Count == 0 || !mixer.Set.Ready( entry ) ) return;
		if ( !Reference( mixer, entry, parents, holding.Prop, holding.Hand, out var held, out var heldHand ) ) return;

		// The holding hand as the peek has it, turned as he is turned for it
		var turned = Rotation.FromYaw( _peek.Yaw );
		var grip = held.ToWorld( place );
		grip = new Transform( turned * grip.Position + Vector3.Left * _peek.Aside * M, turned * grip.Rotation );
		grip.Position = grip.Position.WithZ( MathF.Max( grip.Position.z, _peek.Above * M ) );

		// The gun turned toward where he aims, so far at most
		var gun = weapon.TagIn( grip, "muzzle_flash", out var muzzle ) && (muzzle.Position - grip.Position).Length > 0.01f ? (muzzle.Position - grip.Position).Normal : grip.Rotation.Forward;
		var toward = Between( gun, aim.Normal );
		float angle = MathF.Acos( gun.Dot( aim.Normal ).Clamp( -1, 1 ) ).RadianToDegree();
		if ( angle > MostTurn ) toward = Rotation.Slerp( Rotation.Identity, toward, MostTurn / angle );
		grip.Rotation = toward * grip.Rotation;
		gun = toward * gun;
		// Round an edge it points out from the wall's side, not back into it
		float side = MathF.Sign( _peek.Aside ), least = MathF.Sin( LeastOut.DegreeToRadian() );
		if ( side != 0 && gun.y * side < least )
		{
			var flat = gun.WithY( 0 );
			var outward = ((flat.Length > 0.01f ? flat.Normal : Vector3.Backward) * MathF.Sqrt( 1 - least * least ) + Vector3.Left * side * least).Normal;
			grip.Rotation = Between( gun, outward ) * grip.Rotation;
			gun = outward;
		}
		// The kick: back along the gun and its front up
		if ( _kick > 0 )
		{
			float kick = MathF.Sin( _kick * MathF.PI * 0.5f );
			var up = Vector3.Up - gun * gun.Dot( Vector3.Up );
			if ( up.Length > 0.01f ) grip.Rotation = Between( gun, (gun + up.Normal * MathF.Tan( (KickUp * kick).DegreeToRadian() )).Normal ) * grip.Rotation;
			grip.Position -= gun * KickBack * kick * M;
		}

		// The prop bone in the hand as the peek has it; the wrist reaches to where that holds the gun there, and the hand turns about it
		var inHand = heldHand.ToLocal( held );
		var wrist = grip.ToWorld( place.ToLocal( Transform.Zero ) ).ToWorld( inHand.ToLocal( Transform.Zero ) );
		// Beyond the arm's reach (the hidden body is turned from the peeking one) it comes in level toward the shoulder, as high as it was
		var shoulder = bones[holding.Upper].Position;
		float reach = 0.98f * ((bones[holding.Lower].Position - shoulder).Length + (bones[holding.Hand].Position - bones[holding.Lower].Position).Length);
		var off = wrist.Position - shoulder;
		if ( off.Length > reach && MathF.Abs( off.z ) < reach && off.WithZ( 0 ).Length > 0.001f )
			wrist.Position = shoulder + off.WithZ( 0 ).Normal * MathF.Sqrt( reach * reach - off.z * off.z ) + Vector3.Up * off.z;
		HandIk.Reach( bones, parents, holding.Upper, holding.Lower, bones[holding.Hand].Position, wrist.Position, Weight );
		Turn( bones, parents, holding.Hand, bones[holding.Hand].Position, Rotation.Slerp( Rotation.Identity, wrist.Rotation * bones[holding.Hand].Rotation.Inverse, Weight ) );
		InHand( bones, parents, holding, inHand );
		// The cover states have the other prop bone away from the hand: as the peek has it, the hand closes on the gun's other handle
		if ( other.Found && Reference( mixer, entry, parents, other.Prop, other.Hand, out var otherHeld, out var otherHand ) )
			InHand( bones, parents, other, otherHand.ToLocal( otherHeld ) );
	}

	/// <summary>Puts an arm's prop bone as far as the pose is made to where it is in the hand.</summary>
	void InHand( Transform[] bones, int[] parents, Arm arm, Transform inHand )
	{
		if ( arm.Prop == arm.Hand ) return;
		var was = bones[arm.Prop];
		var wanted = bones[arm.Hand].ToWorld( inHand );
		Turn( bones, parents, arm.Prop, was.Position, Rotation.Slerp( Rotation.Identity, wanted.Rotation * was.Rotation.Inverse, Weight ), (wanted.Position - was.Position) * Weight );
	}

	/// <summary>
	/// How far the other hand lets go of the gun, 0 to 1: as the gun is up, all of it once the gun is 0.1 m beyond its arm's reach (the gun up on its far
	/// side), so the arm stays as the cover state has it rather than stretched out across him.
	/// </summary>
	/// <param name="end">The place on its prop bone that holds on.</param>
	public float LetsGo( Transform[] bones, Arm arm, Vector3 end, Vector3 grip )
	{
		if ( Weight <= 0 || !arm.Found ) return 0;
		float reach = (bones[arm.Lower].Position - bones[arm.Upper].Position).Length + (end - bones[arm.Lower].Position).Length;
		return Weight * (((grip - bones[arm.Upper].Position).Length - reach) / (0.1f * M)).Clamp( 0, 1 );
	}

	/// <summary>Turns a bone and those on it about a place, and moves them.</summary>
	static void Turn( Transform[] bones, int[] parents, int bone, Vector3 round, Rotation by, Vector3 move = default )
	{
		for ( int b = bone; b < bones.Length; b++ )
		{
			int up = b;
			while ( up > bone ) up = parents[up];
			if ( up != bone ) continue;
			bones[b] = new Transform( round + by * (bones[b].Position - round) + move, by * bones[b].Rotation, bones[b].Scale );
		}
	}

	/// <summary>
	/// The prop bone and the hand where the peeking state has them, in the model's space: their bones from the root down, each blended as the mixer
	/// does. False if a clip isn't there.
	/// </summary>
	bool Reference( AnimationMixer mixer, AnimationSet.Entry entry, int[] parents, int prop, int hand, out Transform held, out Transform heldHand )
	{
		held = heldHand = Transform.Zero;
		var chain = _chain;
		chain.Clear();
		for ( int b = prop; b >= 0; b = parents[b] ) chain.Add( b );
		var blend = entry.Blend;
		float input = _peek.Input.Clamp( blend.Low, MathF.Max( blend.Low, blend.High ) );
		var place = Transform.Zero;
		bool first = true;
		for ( int n = chain.Count - 1; n >= 0; n-- )
		{
			int b = chain[n];
			float all = 0;
			var at = Vector3.Zero;
			float x = 0, y = 0, z = 0, w = 0;
			AnimationClip any = null;
			foreach ( var part in blend.Parts )
			{
				if ( mixer.Set.Clip( part.Clip ) is not { } clip || b >= clip.Bones ) return false;
				any = clip;
				float share = part.ShareAt( input );
				if ( share <= 0 ) continue;
				share *= clip.At( b, mixer.Phase * clip.Length, out var where, out var turn );
				if ( share <= 0 ) continue;
				all += share;
				at += where * share;
				if ( x * turn.x + y * turn.y + z * turn.z + w * turn.w < 0 ) share = -share;
				x += turn.x * share;
				y += turn.y * share;
				z += turn.z * share;
				w += turn.w * share;
			}
			if ( any is null ) return false;
			var local = all > 0 ? new Transform( at / all, new Rotation( x, y, z, w ).Normal ) : new Transform( any.Rest[b], Rotation.Identity );
			place = first ? local : place.ToWorld( local );
			first = false;
			if ( b == hand ) heldHand = place;
		}
		held = place;
		return chain.Contains( hand );
	}

	/// <summary>The shortest turn from one way to another.</summary>
	static Rotation Between( Vector3 from, Vector3 to )
	{
		var axis = Vector3.Cross( from, to );
		float angle = MathF.Atan2( axis.Length, from.Dot( to ) );
		return axis.Length < 0.00001f ? Rotation.Identity : Rotation.FromAxis( axis.Normal, angle.RadianToDegree() );
	}
}
