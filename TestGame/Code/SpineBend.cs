namespace RfgMountTest;

/// <summary>
/// Turns a character's upper body to where it aims, or only its head, the way Guerrilla does: each bone takes a part, within limits that count from how
/// the animation has it, and gets there at its own speed. Angles are in radians here, right and down are more.
/// </summary>
public sealed class SpineBend
{
	/// <param name="Down">How far it goes down; up and to the sides likewise.</param>
	/// <param name="Share">How much of it compared to the bones that are on it.</param>
	/// <param name="Turns">For which ways to bend it turns, a bit each, and for which it nods.</param>
	sealed record Limit( string Name, float Down, float Up, float Right, float Left, float Share, int Turns, int Nods, int[] Children );

	static readonly Limit[] s_limits =
	{
		new( "spine", 0.610855f, -0.401419f, 0.34906f, -0.34906f, 0.02f, 0x3F, 0x3F, new[] { 1 } ),
		new( "spine1", 0.436325f, -0.401419f, 0.34906f, -0.34906f, 0.025f, 0x3F, 0x3F, new[] { 2 } ),
		new( "spine2", 0.69812f, -0.471231f, 0.34906f, -0.34906f, 0.03f, 0x3F, 0x3F, new[] { 3, 5, 6 } ),
		new( "neck", 0.087265f, -0.436325f, 0.34906f, -0.34906f, 0.03f, 0x81, 0x81, new[] { 4 } ),
		new( "head", 0.436325f, -0.959915f, 1.134445f, -1.134445f, 0.895f, 0x81, 0x81, Array.Empty<int>() ),
		new( "r-upperarmtwist1", 0.69812f, -1.22171f, 1.57077f, -1.04718f, 0.6f, 0x2, 0x8, Array.Empty<int>() ),
		new( "l-upperarmtwist1", 0.69812f, -1.22171f, 1.04718f, -1.57077f, 0.6f, 0x4, 0x10, Array.Empty<int>() ),
		new( "r-eye", 0.34906f, -0.139624f, 0.436325f, -0.436325f, 1, 0x40, 0x40, Array.Empty<int>() ),
		new( "l-eye", 0.34906f, -0.139624f, 0.436325f, -0.436325f, 1, 0x40, 0x40, Array.Empty<int>() ),
	};
	const int RightEye = 7, LeftEye = 8;

	/// <summary>The ways to bend.</summary>
	public const int None = 0, Head = 1, OneHand = 0xB, TwoHands = 0x20;
	const int Eyes = 0x40;

	struct Bone
	{
		public int Index, Parent;
		public float Heading, Pitch, Turning, Nodding, WantedHeading, WantedPitch, LastHeading, LastPitch;
		public float Right, Left, Down, Up;
		/// <summary>The same of what is on it, and how much of the share that has.</summary>
		public float OnRight, OnLeft, OnDown, OnUp, OnShare;
		public float Chain, ChainNod, Moved, Nodded;
		public bool Fast;
	}

	readonly Bone[] _bones = new Bone[s_limits.Length];
	readonly int _facing, _pelvis;
	float _delta, _lastFacing, _facingMoved, _rootHeading, _rootMoved;
	bool _had;

	/// <summary>The way to look, of the character's own: forward is its x. It is level and straight ahead when it doesn't aim.</summary>
	public Vector3 Look { get; set; } = Vector3.Forward;
	/// <summary>Whether it aims; if not it only looks, with its head, and more slowly.</summary>
	public bool Aims { get; set; }
	public bool FineAim { get; set; }
	public int Way { get; set; } = Head;
	/// <summary>How much further than the table the bones may go.</summary>
	public float Further { get; set; } = 1.1f;
	/// <summary>Whether its states are fading into each other.</summary>
	public bool Fading { get; set; }
	/// <summary>Whether it keeps from looking up and down.</summary>
	public bool Level { get; set; }
	/// <summary>How far the whole character has turned this frame.</summary>
	public float BodyTurned { get; set; }
	/// <summary>Set to be there at once the next time.</summary>
	public bool AtOnce { get; set; }
	/// <summary>What of the turn no bone could take.</summary>
	public float Left { get; private set; }
	/// <summary>How far the spine itself is turned, for testing.</summary>
	public float Turned => _bones[0].Heading + _bones[1].Heading + _bones[2].Heading;

	/// <param name="find">A bone's place in the model by its name, or -1.</param>
	public SpineBend( Func<string, int> find, int[] parents )
	{
		for ( int n = 0; n < _bones.Length; n++ )
		{
			int index = find( s_limits[n].Name );
			_bones[n].Index = index;
			_bones[n].Parent = index < 0 ? -1 : parents[index];
		}
		_facing = find( "spinebend" );
		_pelvis = find( "pelvis" );
		if ( _bones[0].Parent == 0 ) _bones[0].Parent = _pelvis;
	}

	static float HeadingOf( Rotation turn ) => HeadingOf( turn.Forward );
	static float HeadingOf( Vector3 way ) => way.WithZ( 0 ).IsNearZeroLength ? 0 : MathF.Atan2( -way.y, way.x );
	static float PitchOf( Vector3 way ) => -MathF.Asin( way.z.Clamp( -1, 1 ) );

	/// <summary>The bend for how the animations have the bones, each from its parent.</summary>
	public void Update( Transform[] local, float delta )
	{
		_delta = MathF.Max( delta, 0.0001f );
		float facing = _facing < 0 ? 0 : HeadingOf( local[_facing].Rotation );
		_facingMoved = _lastFacing != 0 ? facing - _lastFacing : 0;
		_lastFacing = facing;

		// Guerrilla's clips for going sideways and back have a bone that says where ahead is
		var look = Aims && _facing >= 0 ? local[_facing].Rotation.Inverse * Look : Look;
		float heading = HeadingOf( look ), pitch = Level ? 0 : PitchOf( look.Normal );
		float eyeHeading = HeadingOf( Look ), eyePitch = PitchOf( Look.Normal );

		SetLimits( local );
		Together( 0 );
		Left = Divide( heading, pitch, 0, Way );
		float turned = 0, nodded = 0;
		for ( int n = 0; n < 5; n++ )
		{
			turned += _bones[n].Heading;
			nodded += _bones[n].Pitch;
		}
		Divide( eyeHeading - turned, eyePitch - nodded, LeftEye, Eyes );
		Divide( eyeHeading - turned, eyePitch - nodded, RightEye, Eyes );
		_axis = Approach( 0 ).Heading + facing;
		Approach( LeftEye );
		Approach( RightEye );
		AtOnce = false;
		_had = true;
	}

	float _axis;

	/// <summary>Bends a model's bones, each in the model's own space.</summary>
	/// <param name="local">Each from its parent.</param>
	public void Apply( Transform[] local, int[] parents, Transform[] model )
	{
		for ( int b = 0; b < local.Length; b++ )
		{
			model[b] = parents[b] < 0 ? local[b] : model[parents[b]].ToWorld( local[b] );
			for ( int n = 0; n < _bones.Length; n++ )
			{
				if ( _bones[n].Index != b || (_bones[n].Heading == 0 && _bones[n].Pitch == 0) ) continue;
				var axis = Rotation.FromYaw( -_axis.RadianToDegree() ) * Vector3.Left;
				var bend = Rotation.FromAxis( axis, _bones[n].Pitch.RadianToDegree() ) * Rotation.FromYaw( -_bones[n].Heading.RadianToDegree() );
				model[b].Rotation = bend * model[b].Rotation;
			}
		}
	}

	/// <summary>How far each bone may go from how the animation has it.</summary>
	void SetLimits( Transform[] local )
	{
		float root = _pelvis < 0 ? 0 : HeadingOf( local[_pelvis].Rotation );
		_rootMoved = _had ? root - _rootHeading : 0;
		_rootHeading = root;
		for ( int n = 0; n < _bones.Length; n++ )
		{
			ref var bone = ref _bones[n];
			if ( bone.Index < 0 ) continue;
			var limit = s_limits[n];
			var forward = local[bone.Index].Rotation.Forward;
			float heading = HeadingOf( forward ), pitch = PitchOf( forward );
			if ( n == 0 && bone.Parent >= 0 )
			{
				var under = local[bone.Parent].Rotation.Forward;
				heading -= HeadingOf( under );
				pitch -= PitchOf( under );
			}
			bone.Right = MathF.Min( MathF.PI, MathF.Max( 0, limit.Right * Further - heading ) );
			bone.Left = MathF.Max( -MathF.PI, MathF.Min( 0, limit.Left * Further - heading ) );
			// The player's may nod twice as far
			bone.Down = MathF.Max( 0, limit.Down * Further * 2 - pitch );
			bone.Up = MathF.Min( 0, limit.Up * Further * 2 - pitch );

			int on = n is 0 ? -1 : n is 5 or 6 ? 2 : n >= RightEye ? 4 : n - 1;
			float chain = heading + (on < 0 ? 0 : _bones[on].Chain), nod = pitch + (on < 0 ? 0 : _bones[on].ChainNod);
			bone.Moved = _had ? chain - bone.Chain : 0;
			bone.Nodded = _had ? nod - bone.ChainNod : 0;
			bone.Chain = chain;
			bone.ChainNod = nod;
		}
	}

	/// <summary>How far a bone and what is on it may go together. False: it doesn't bend this way.</summary>
	(bool Bends, float Right, float Left, float Down, float Up, float Share) Together( int n )
	{
		var limit = s_limits[n];
		if ( (Way & (limit.Turns | limit.Nods)) == 0 ) return default;
		float right = 2 * MathF.PI, left = -right, down = right, up = -right, share = 1;
		int counted = 0;
		foreach ( int child in limit.Children )
		{
			var on = Together( child );
			if ( !on.Bends ) continue;
			right = MathF.Min( right, on.Right );
			left = MathF.Max( left, on.Left );
			down = MathF.Min( down, on.Down );
			// The lowest, not the tightest: so it is in Guerrilla
			up = MathF.Min( up, on.Up );
			share = MathF.Min( share, on.Share );
			counted++;
		}
		if ( counted == 0 ) right = left = down = up = share = 0;
		ref var bone = ref _bones[n];
		(bone.OnRight, bone.OnLeft, bone.OnDown, bone.OnUp, bone.OnShare) = (right, left, down, up, share);

		bool nods = (Way & limit.Nods) != 0;
		down = nods ? bone.Down + down : 0;
		up = nods ? bone.Up + up : 0;
		if ( (Way & limit.Turns) == 0 ) return (true, 0, 0, down, up, 0);
		// One that nods far turns less far
		float part = 1, pitch = bone.WantedPitch;
		if ( pitch < 0 && bone.Up < -0.1f ) part = (bone.Up - pitch) / bone.Up * 1.5f;
		else if ( pitch > 0 && bone.Down > 0.1f ) part = (bone.Down - pitch) / bone.Down * 1.5f;
		part = n >= RightEye ? 1 : part.Clamp( 0.5f, 1 );
		return (true, bone.Right * part + right, bone.Left * part + left, down, up, limit.Share + share);
	}

	/// <summary>Divides a turn between a bone and what is on it. What of it neither can take.</summary>
	float Divide( float heading, float pitch, int n, int way )
	{
		var limit = s_limits[n];
		ref var bone = ref _bones[n];
		bool turns = (way & limit.Turns) != 0, nods = (way & limit.Nods) != 0;
		if ( !turns && !nods )
		{
			bone.WantedHeading = bone.WantedPitch = 0;
			foreach ( int child in limit.Children ) Divide( heading, pitch, child, way );
			return 0;
		}
		float share = limit.Share / (bone.OnShare + limit.Share);
		float onHeading = 0, onPitch = 0;
		bone.WantedHeading = turns ? Own( heading, bone.Left, bone.Right, bone.OnLeft, bone.OnRight, share, out onHeading ) : 0;
		bone.WantedPitch = nods ? Own( pitch, bone.Up, bone.Down, bone.OnUp, bone.OnDown, share, out onPitch ) : 0;
		float wanted = bone.WantedHeading;
		foreach ( int child in limit.Children ) Divide( onHeading, onPitch, child, way );
		return heading - wanted - onHeading;
	}

	static float Own( float wanted, float least, float most, float onLeast, float onMost, float share, out float on )
	{
		on = MathF.Min( MathF.Max( wanted, onLeast ), onMost );
		float own = wanted - on, within = MathF.Min( MathF.Max( own, least ), most );
		float has = MathF.Min( MathF.Max( share * on + own, least ), most );
		on -= has - within;
		return has;
	}

	/// <summary>A bone and what is on it go on towards where they are to be. How far they are turned together.</summary>
	(float Heading, float Pitch) Approach( int n )
	{
		ref var bone = ref _bones[n];
		float most = 3 * MathF.PI, gain = most, nodGain = Aims ? most : most / 3;
		if ( n is 3 or 4 )
		{
			gain *= 2;
			nodGain *= 2;
		}
		else if ( n >= RightEye ) gain = nodGain = 8;

		float wanted = bone.WantedHeading, wantedNow = MathF.Abs( wanted - bone.LastHeading ) / _delta;
		if ( bone.Heading == wanted ) bone.Fast = false;
		else if ( wantedNow >= MathF.PI ) bone.Fast = true;
		else if ( MathF.Abs( bone.Heading - wanted ) < 0.05f && !bone.Fast ) gain *= 0.75f;
		if ( MathF.Abs( bone.WantedPitch - bone.LastPitch ) / _delta < 0.9f * MathF.PI && wantedNow > 0.01f * MathF.PI && MathF.Abs( bone.Pitch - bone.WantedPitch ) < 0.05f && !bone.Fast ) nodGain *= 0.75f;

		// What the body turns the other way is taken off at once
		float body = _facingMoved + BodyTurned;
		if ( Fading ) body += bone.Moved * 1.1f + _rootMoved;
		TakeOff( ref bone.Heading, ref bone.Turning, wanted, body );
		if ( Fading )
		{
			float before = bone.Heading;
			bone.Heading = Towards( before, wanted, 2 * _delta );
			if ( bone.Heading == wanted ) bone.Turning *= 0.25f;
		}
		if ( FineAim ) bone.Heading = Towards( bone.Heading, wanted, 2 * MathF.PI * _delta );
		else if ( AtOnce ) (bone.Heading, bone.Turning) = (wanted, 0);
		else
		{
			bone.Heading = Ramp( bone.Heading, wanted, gain, ref bone.Turning, Aims, _delta );
			bone.Heading = MathF.Min( MathF.Max( bone.Heading, bone.Left ), bone.Right );
			bone.Turning = bone.Turning.Clamp( -gain * _delta, gain * _delta );
		}
		if ( bone.Heading == wanted ) bone.Turning = 0;

		float nodded = bone.Nodded;
		if ( Fading ) nodded += (s_limits[n].Share + 0.2f) * nodded;
		TakeOff( ref bone.Pitch, ref bone.Nodding, bone.WantedPitch, nodded );
		if ( AtOnce ) (bone.Pitch, bone.Nodding) = (bone.WantedPitch, 0);
		else
		{
			bone.Pitch = Ramp( bone.Pitch, bone.WantedPitch, nodGain, ref bone.Nodding, Aims, _delta );
			bone.Nodding = bone.Pitch == bone.WantedPitch ? 0 : bone.Nodding.Clamp( -nodGain * _delta, nodGain * _delta );
		}
		bone.LastHeading = wanted;
		bone.LastPitch = bone.WantedPitch;

		float onHeading = 0, onPitch = 0;
		foreach ( int child in s_limits[n].Children )
		{
			var on = Approach( child );
			if ( MathF.Abs( on.Heading ) > MathF.Abs( onHeading ) ) onHeading = on.Heading;
			if ( MathF.Abs( on.Pitch ) > MathF.Abs( onPitch ) ) onPitch = on.Pitch;
		}
		return (bone.Heading + onHeading, bone.Pitch + onPitch);
	}

	static void TakeOff( ref float at, ref float speed, float wanted, float moved )
	{
		float gap = wanted - at;
		if ( MathF.Abs( gap ) < 0.0001f || moved / gap >= 0 ) return;
		if ( MathF.Abs( gap ) < MathF.Abs( moved ) )
		{
			at = wanted;
			speed *= 0.25f;
		}
		else at -= moved;
	}

	static float Towards( float from, float to, float by ) => from < to ? MathF.Min( to, from + by ) : MathF.Max( to, from - by );

	/// <summary>An angle goes on towards another: in a fight by so much a second, otherwise it speeds up and brakes to stop there.</summary>
	public static float Ramp( float at, float to, float gain, ref float speed, bool fighting, float delta )
	{
		if ( at == to && speed == 0 ) return to;
		if ( fighting )
		{
			float reached = Towards( at, to, delta * gain * 0.15f );
			speed = (reached - at) / delta * 0.2f;
			return reached;
		}
		float stops = MathF.Max( MathF.Abs( speed / gain ), delta );
		float braking = speed > 0 ? -gain : gain, stopsIn = braking * 0.5f * stops * stops + speed * stops;
		float left = to - at, by;
		if ( delta * 1.5f > stops ) by = ((left / delta - speed) / delta).Clamp( -gain * 2, gain * 2 );
		else if ( stopsIn != 0 && left / stopsIn is > 0 and < 1.5f ) by = ((left - stopsIn) / stops / delta + braking).Clamp( -gain * 1.25f, gain * 1.25f );
		else by = left < 0 ? -gain : gain;
		float step = (delta * by + speed) * delta;
		if ( MathF.Abs( step ) > 0.01f )
		{
			float part = left / step;
			if ( part is >= 0 and < 1 ) by *= part;
			else if ( part is < 0 and > -0.5f ) by *= 0.1f;
			else if ( part < -0.5f ) by *= (MathF.Abs( part ) * 0.5f).Clamp( 1.5f, 3 );
		}
		speed += delta * by;
		return speed * delta + at;
	}
}
