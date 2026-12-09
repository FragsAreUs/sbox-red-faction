using Sandbox.ModelEditor;

namespace RedFaction;

/// <summary>How a piece of clothing on one of Armageddon's characters swings, as the mount gives it with the model (its meaning is in the mount's ClothData.cs).</summary>
[GameData( "rf_cloth", AllowMultiple = true )]
public sealed class ClothShape
{
	public sealed record Node( string Bone, string Body, Vector3 Place, int Parent, int Link, int Capsules, float Wind );
	public sealed record Link( int A, int B, int Capsules, float Length, float Stretch );
	public sealed record Capsule( string Bone, bool Rounded, float Radius, Vector3 From, Vector3 To );
	public sealed record Follower( string Bone, int Node, Vector3 Place );

	public string Name { get; set; }
	public int Passes { get; set; }
	public float Air { get; set; }
	public float WindMultiplier { get; set; }
	public float WindAdded { get; set; }
	public float Gravity { get; set; }
	public float Motion { get; set; }
	[Hide] public List<Node> Nodes { get; set; } = new();
	[Hide] public List<Link> Links { get; set; } = new();
	[Hide] public List<Capsule> Capsules { get; set; } = new();
	[Hide] public List<Follower> Followers { get; set; } = new();
}

/// <summary>
/// A piece of clothing swinging: points falling, blown and dragged along, held together by links that give a little, and kept out of the wearer's
/// body. The numbers are the game's; the stepping is our own.
/// </summary>
public sealed class ClothSimulation
{
	/// <summary>The longest step, in seconds: the game's clothes were made for 30 a second.</summary>
	const float LongestStep = 1 / 60f;
	const float LongestFrame = 1 / 15f;
	/// <summary>
	/// Ours: the shortest time it steps over, so it steps at most 72 times a second however fast the frames come (each step took 0.3 ms for
	/// Mason's coat at 500 frames a second). Between steps each point is carried along with the place on the body it hangs from.
	/// </summary>
	const float ShortestStep = 1 / 72f;
	/// <summary>The game passes over some clothes only once, which leaves them trembling where they lie on the body.</summary>
	const int FewestPasses = 4;
	/// <summary>Cloth that moves this far in a frame, in inches, was put somewhere else and starts again.</summary>
	const float Jump = 80;
	/// <summary>How far off a capsule points stay, in inches.</summary>
	const float Gap = 1.2f;
	/// <summary>In inches.</summary>
	const float EndFade = 3;
	const float InchesAMetre = 39.37f;

	readonly ClothShape _shape;
	readonly int[] _nodeBones, _bodyBones, _capsuleBones, _followerBones;
	/// <summary>The first node hanging from each, which its bone points to; -1 for none.</summary>
	readonly int[] _child;
	/// <summary>The node that hangs on each link: -1 for a link that only ties two together.</summary>
	readonly int[] _hangs;
	/// <summary>The way to each node from the one it hangs from.</summary>
	readonly Vector3[] _direction;

	readonly Vector3[] _at, _speed, _before, _still, _stillBefore;
	/// <summary>Where each point is drawn: where it was at the last step, carried along with the body since; and how far that was from the body then.</summary>
	readonly Vector3[] _shown, _offset;
	float _waiting;
	readonly bool[] _touching;
	/// <summary>The way out of what each touches.</summary>
	readonly Vector3[] _out;
	readonly Vector3[] _from, _to, _fromBefore, _toBefore;
	Vector3 _rootBefore;
	float _gust, _gustStrength;
	bool _started;

	public ClothShape Shape => _shape;
	public IReadOnlyList<Vector3> Points => _shown;
	/// <summary>Where each point would be if the cloth were stiff.</summary>
	public IReadOnlyList<Vector3> Still => _still;

	/// <param name="shape">The cloth.</param>
	/// <param name="bone">A bone's number, by its name; -1 for none.</param>
	public ClothSimulation( ClothShape shape, Func<string, int> bone )
	{
		_shape = shape;
		int Number( string name ) => string.IsNullOrEmpty( name ) ? -1 : bone( name );
		_nodeBones = shape.Nodes.Select( x => Number( x.Bone ) ).ToArray();
		_bodyBones = shape.Nodes.Select( x => Number( x.Body ) ).ToArray();
		_capsuleBones = shape.Capsules.Select( x => Number( x.Bone ) ).ToArray();
		_followerBones = shape.Followers.Select( x => Number( x.Bone ) ).ToArray();

		int nodes = shape.Nodes.Count, capsules = shape.Capsules.Count;
		_child = new int[nodes];
		_hangs = new int[shape.Links.Count];
		Array.Fill( _child, -1 );
		Array.Fill( _hangs, -1 );
		for ( int i = 0; i < nodes; i++ )
		{
			var node = shape.Nodes[i];
			if ( node.Parent < 0 ) continue;
			if ( _child[node.Parent] < 0 ) _child[node.Parent] = i;
			if ( node.Link >= 0 ) _hangs[node.Link] = i;
		}
		_direction = new Vector3[nodes];
		_at = new Vector3[nodes];
		_speed = new Vector3[nodes];
		_before = new Vector3[nodes];
		_still = new Vector3[nodes];
		_stillBefore = new Vector3[nodes];
		_shown = new Vector3[nodes];
		_offset = new Vector3[nodes];
		_touching = new bool[nodes];
		_out = new Vector3[nodes];
		_from = new Vector3[capsules];
		_to = new Vector3[capsules];
		_fromBefore = new Vector3[capsules];
		_toBefore = new Vector3[capsules];
	}

	/// <summary>Moves the cloth on.</summary>
	/// <param name="root">Where the wearer is.</param>
	/// <param name="bones">Where the wearer's bones are, in the world.</param>
	/// <param name="seconds">How long it has been.</param>
	/// <param name="gravity">In inches a second a second.</param>
	/// <param name="wind">Where it blows to, as long as it is strong, in miles an hour.</param>
	public void Update( Transform root, ReadOnlySpan<Transform> bones, float seconds, Vector3 gravity, Vector3 wind )
	{
		float scale = root.Scale.x;
		for ( int i = 0; i < _at.Length; i++ ) _still[i] = On( root, bones, _bodyBones[i], _shape.Nodes[i].Place, scale );
		for ( int i = 0; i < _from.Length; i++ )
		{
			_from[i] = On( root, bones, _capsuleBones[i], _shape.Capsules[i].From, scale );
			_to[i] = On( root, bones, _capsuleBones[i], _shape.Capsules[i].To, scale );
		}
		// A body nowhere this frame (a bone not a number) isn't taken in: the cloth stays as it was
		if ( !Finite( _still ) || !Finite( _from ) || !Finite( _to ) || !float.IsFinite( root.Position.x + root.Position.y + root.Position.z ) ) return;

		bool jumped = !_started || root.Position.Distance( _rootBefore ) > Jump * scale;
		if ( jumped )
		{
			_started = true;
			_still.CopyTo( _at, 0 );
			Array.Clear( _speed );
			Remember( root );
		}

		_waiting += seconds;
		if ( !jumped && _waiting < ShortestStep )
		{
			for ( int i = 0; i < _at.Length; i++ ) _shown[i] = _still[i] + _offset[i];
			return;
		}
		seconds = MathF.Min( _waiting, LongestFrame );
		_waiting = 0;
		if ( seconds > 0 )
		{
			Blow( seconds );
			int steps = Math.Max( 1, (int)MathF.Ceiling( seconds / LongestStep - 0.01f ) );
			var moved = root.Position - _rootBefore;
			for ( int step = 0; step < steps; step++ )
				Step( seconds / steps, (float)step / steps, (float)(step + 1) / steps, moved / steps, moved / seconds, gravity, wind, scale );
		}
		Remember( root );
		// A step that went wrong left points nowhere, and the cloth was gone for good (Mason's coat, its bones not numbers): it starts again
		// where it hangs, as after a jump (ours)
		if ( !Finite( _at ) )
		{
			if ( !_warned ) Log.Warning( $"cloth went wrong after {seconds:0.000} s of steps: started again" );
			_warned = true;
			_still.CopyTo( _at, 0 );
			Array.Clear( _speed );
			Array.Clear( _direction );
		}
		for ( int i = 0; i < _at.Length; i++ ) (_shown[i], _offset[i]) = (_at[i], _at[i] - _still[i]);
	}

	bool _warned;

	static bool Finite( Vector3[] points )
	{
		foreach ( var p in points )
			if ( !float.IsFinite( p.x + p.y + p.z ) ) return false;
		return true;
	}

	static Vector3 On( Transform root, ReadOnlySpan<Transform> bones, int bone, Vector3 place, float scale )
	{
		var from = bone >= 0 && bone < bones.Length ? bones[bone] : root;
		return from.Position + from.Rotation * (place * scale);
	}

	void Remember( Transform root )
	{
		_rootBefore = root.Position;
		_still.CopyTo( _stillBefore, 0 );
		_from.CopyTo( _fromBefore, 0 );
		_to.CopyTo( _toBefore, 0 );
	}

	/// <summary>The wind comes in gusts.</summary>
	void Blow( float seconds )
	{
		_gust -= seconds;
		if ( _gust > 0 ) return;
		_gust = Random.Shared.Float( 0.3f, 1.5f );
		_gustStrength = Random.Shared.Float( 0, 1.5f );
	}

	void Step( float seconds, float from, float to, Vector3 moved, Vector3 speed, Vector3 gravity, Vector3 wind, float scale )
	{
		// The faster the wearer, the less the air holds the cloth up
		float fast = ((speed.Length / (InchesAMetre * scale) - 5) * 0.5f).Clamp( 0, 1 );
		float keep = MathF.Pow( MathX.Lerp( _shape.Air, 1 - _shape.Motion, fast ).Clamp( 0, 1 ), seconds * 30 );
		float keepUp = MathF.Pow( 0.75f, seconds * 30 ), keepTouching = MathF.Pow( 0.65f, seconds * 30 );
		var pull = gravity * (_shape.Gravity * scale);
		// The game blows a cloth less the more passes it has
		var push = wind * (_gustStrength * Random.Shared.Float( 0, 1 ) * _shape.WindMultiplier * 0.1f * 30 * InchesAMetre * scale / _shape.Passes);

		for ( int i = 0; i < _at.Length; i++ )
		{
			if ( _shape.Nodes[i].Parent < 0 )
			{
				_at[i] = Vector3.Lerp( _stillBefore[i], _still[i], to );
				continue;
			}
			_before[i] = _at[i];
			var v = _touching[i] ? speed + (_speed[i] - speed) * keepTouching : _speed[i];
			v *= keep;
			if ( v.z > 0 ) v.z *= keepUp;
			v += (pull + push * _shape.Nodes[i].Wind) * seconds;
			_at[i] += v * seconds + moved * _shape.Motion;
			_touching[i] = false;
		}

		int passes = Math.Max( _shape.Passes, FewestPasses );
		for ( int pass = 0; pass < passes; pass++ )
		{
			KeepOut( MathX.Lerp( from, to, (pass + 1f) / passes ), scale );
			HoldTogether( scale );
		}
		for ( int i = 0; i < _at.Length; i++ )
		{
			if ( _shape.Nodes[i].Parent < 0 ) continue;
			var v = (_at[i] - _before[i] - moved * _shape.Motion) / seconds;
			// What pushed it out doesn't throw it off
			if ( _touching[i] ) v -= _out[i] * MathF.Max( Vector3.Dot( v - speed, _out[i] ), 0 );
			_speed[i] = v;
		}
	}

	void KeepOut( float share, float scale )
	{
		for ( int c = 0; c < _from.Length; c++ )
		{
			var capsule = _shape.Capsules[c];
			Vector3 a = Vector3.Lerp( _fromBefore[c], _from[c], share ), b = Vector3.Lerp( _toBefore[c], _to[c], share );
			float radius = capsule.Radius * scale, off = radius + Gap * scale;
			int bit = 1 << c;
			for ( int i = 0; i < _at.Length; i++ )
			{
				if ( _shape.Nodes[i].Parent < 0 || (_shape.Nodes[i].Capsules & bit) == 0 ) continue;
				float along = Along( _at[i], a, b );
				float there = There( capsule, along, a, b );
				if ( there <= 0 ) continue;
				var away = _at[i] - Vector3.Lerp( a, b, along );
				float distance = away.Length;
				if ( distance >= off || distance < 0.001f ) continue;
				_at[i] += away * ((off - distance) / distance * there);
				_touching[i] = true;
				_out[i] = away / distance;
			}
			foreach ( var link in _shape.Links )
			{
				if ( (link.Capsules & bit) == 0 ) continue;
				var (p, q) = Nearest( a, b, _at[link.A], _at[link.B] );
				float there = There( capsule, p, a, b );
				if ( there <= 0 ) continue;
				var away = Vector3.Lerp( _at[link.A], _at[link.B], q ) - Vector3.Lerp( a, b, p );
				float distance = away.Length;
				if ( distance >= radius || distance < 0.001f ) continue;
				Share( link, away * ((radius - distance) / distance * there), q );
			}
		}
	}

	/// <summary>How much of a capsule there is at a place along it: one whose ends aren't round fades out at them, or what lies there would tremble.</summary>
	static float There( ClothShape.Capsule capsule, float along, Vector3 a, Vector3 b ) =>
		capsule.Rounded ? 1 : (MathF.Min( along, 1 - along ) * a.Distance( b ) / EndFade).Clamp( 0, 1 );

	/// <summary>Pushes a link away at a place along it: its ends move so that the place does, but not those fixed to the body.</summary>
	void Share( ClothShape.Link link, Vector3 by, float at )
	{
		bool fixedA = _shape.Nodes[link.A].Parent < 0, fixedB = _shape.Nodes[link.B].Parent < 0;
		float a = fixedA ? 0 : 1 - at, b = fixedB ? 0 : at, whole = a * a + b * b;
		// Near an end that is fixed there is little to push by
		if ( whole < 0.05f ) return;
		_at[link.A] += by * (a / whole);
		_at[link.B] += by * (b / whole);
		if ( !fixedA ) (_touching[link.A], _out[link.A]) = (true, by.Normal);
		if ( !fixedB ) (_touching[link.B], _out[link.B]) = (true, by.Normal);
	}

	void HoldTogether( float scale )
	{
		for ( int k = 0; k < _hangs.Length; k++ )
		{
			var link = _shape.Links[k];
			bool fixedA = _shape.Nodes[link.A].Parent < 0, fixedB = _shape.Nodes[link.B].Parent < 0;
			if ( fixedA && fixedB ) continue;
			int hangs = _hangs[k], holds = hangs == link.A ? link.B : link.A;
			var way = _at[link.B] - _at[link.A];
			float length = way.Length, wanted = link.Length * scale;
			if ( length < 0.001f ) continue;
			way /= length;

			float off = length - wanted, give = link.Stretch * wanted;
			float share = give > 0 ? (MathF.Abs( off ) / give).Clamp( 0, 1 ) : 1;
			// Cloth folds more easily than it stretches
			if ( off < 0 ) share *= hangs >= 0 ? 0.05f : 0.25f;

			float a = 0.5f;
			if ( fixedA ) a = 0;
			else if ( fixedB ) a = 1;
			else if ( hangs >= 0 )
			{
				// What hangs follows what holds it, which is moved only where the cloth bends
				var down = hangs == link.B ? way : -way;
				float bend = _direction[holds] == Vector3.Zero ? 0 : (1 - Vector3.Dot( _direction[holds], down )).Clamp( 0, 0.5f );
				a = holds == link.A ? bend : 1 - bend;
			}
			if ( hangs >= 0 ) _direction[hangs] = hangs == link.B ? way : -way;
			_at[link.A] += way * (off * share * a);
			_at[link.B] -= way * (off * share * (1 - a));
		}
	}

	static float Along( Vector3 point, Vector3 a, Vector3 b )
	{
		var way = b - a;
		float square = way.LengthSquared;
		return square < 0.0001f ? 0 : (Vector3.Dot( point - a, way ) / square).Clamp( 0, 1 );
	}

	/// <summary>How far along each of two lines, from a to b and from c to d, they are nearest to each other.</summary>
	static (float, float) Nearest( Vector3 a, Vector3 b, Vector3 c, Vector3 d )
	{
		Vector3 u = b - a, v = d - c, w = a - c;
		float uu = u.LengthSquared, uv = Vector3.Dot( u, v ), vv = v.LengthSquared, uw = Vector3.Dot( u, w ), vw = Vector3.Dot( v, w );
		float flat = uu * vv - uv * uv;
		float p = flat < 0.0001f * uu * vv ? 0.5f : ((uv * vw - vv * uw) / flat).Clamp( 0, 1 );
		float q = vv < 0.0001f ? 0 : ((uv * p + vw) / vv).Clamp( 0, 1 );
		return (uu < 0.0001f ? 0 : ((uv * q - uw) / uu).Clamp( 0, 1 ), q);
	}

	Rotation[] _turns;

	/// <summary>Where the cloth's bones are now, in the world.</summary>
	public void Pose( Transform root, ReadOnlySpan<Transform> bones, Action<int, Transform> set )
	{
		float scale = root.Scale.x;
		var turns = _turns ??= new Rotation[_at.Length];
		for ( int i = 0; i < _at.Length; i++ ) turns[i] = TurnOf( i, root, bones );
		for ( int i = 0; i < _at.Length; i++ )
			if ( _nodeBones[i] >= 0 ) set( _nodeBones[i], new Transform( _shown[i], turns[i], scale ) );
		for ( int i = 0; i < _followerBones.Length; i++ )
		{
			var follower = _shape.Followers[i];
			if ( _followerBones[i] >= 0 ) set( _followerBones[i], new Transform( _shown[follower.Node] + turns[follower.Node] * (follower.Place * scale), turns[follower.Node], scale ) );
		}
	}

	/// <summary>A node's bone is turned as the body's is, and then so that it points to what hangs from it; the last one as the one before.</summary>
	Rotation TurnOf( int node, Transform root, ReadOnlySpan<Transform> bones )
	{
		int end = _child[node];
		if ( end < 0 )
		{
			if ( _shape.Nodes[node].Parent < 0 ) return Turn( node, root, bones );
			(node, end) = (_shape.Nodes[node].Parent, node);
		}
		var body = Turn( node, root, bones );
		Vector3 still = _still[end] - _still[node], now = _shown[end] - _shown[node];
		if ( still.Length < 0.01f || now.Length < 0.01f ) return body;
		return Between( still.Normal, now.Normal ) * body;
	}

	Rotation Turn( int node, Transform root, ReadOnlySpan<Transform> bones ) =>
		_bodyBones[node] >= 0 && _bodyBones[node] < bones.Length ? bones[_bodyBones[node]].Rotation : root.Rotation;

	/// <summary>The smallest turn from one direction to another.</summary>
	static Rotation Between( Vector3 from, Vector3 to )
	{
		float dot = Vector3.Dot( from, to );
		if ( dot < -0.9999f ) return Rotation.FromAxis( Vector3.Cross( from, MathF.Abs( from.x ) < 0.9f ? Vector3.Forward : Vector3.Left ).Normal, 180 );
		var cross = Vector3.Cross( from, to );
		return new Rotation( cross.x, cross.y, cross.z, 1 + dot ).Normal;
	}
}
