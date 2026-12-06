namespace RedFaction;

/// <summary>A clip's data, as the mount gives it (its layout is in the mount's ClipData.cs).</summary>
public sealed class AnimationClip
{
	/// <param name="Rest">Where it is from its parent when nothing moves it.</param>
	/// <param name="Turns">A frame each, or one; none: the clip leaves the bone alone.</param>
	sealed record Bone( Vector3 Rest, Rotation[] Turns, Vector3[] Places, float[] Shares );

	public string Name { get; }
	/// <summary>How many seconds it takes.</summary>
	public float Length { get; }
	public float BlendIn { get; }
	public float BlendOut { get; }
	/// <summary>How far the whole character moves over it, in s&amp;box's units.</summary>
	public Vector3 Movement { get; }
	/// <summary>When the feet first come down, as a share of the clip; below 0: never.</summary>
	public float LeftFoot { get; set; } = -1;
	public float RightFoot { get; set; } = -1;
	/// <summary>Each time a foot comes down, as a share of the clip.</summary>
	public List<(float At, bool Left)> Steps { get; } = new();
	/// <summary>The sounds it makes; one that loops goes on until the clip is over.</summary>
	public List<(float At, string Sound, bool Loops)> Sounds { get; } = new();
	/// <summary>Each bone's parent, or -1, and where it is from that at rest.</summary>
	public int[] Parents { get; }
	public Vector3[] Rest { get; }
	public int Bones => _bones.Length;

	readonly Bone[] _bones;
	readonly int _frames;
	readonly float _rate;
	readonly byte[] _bytes;
	int _at;

	public AnimationClip( string name, byte[] bytes )
	{
		Name = name;
		_bytes = bytes;
		if ( I() != 0x43474652 || I() != 1 ) throw new Exception( "not a version 1 clip" );
		_frames = I();
		_rate = F();
		_bones = new Bone[I()];
		Length = MathF.Max( (_frames - 1) / _rate, 1 / _rate );
		BlendIn = F();
		BlendOut = F();
		Movement = V();
		Parents = new int[_bones.Length];
		Rest = new Vector3[_bones.Length];
		for ( int b = 0; b < _bones.Length; b++ )
		{
			Parents[b] = I();
			Rest[b] = V();
			int flags = I();
			if ( flags == 0 ) continue;
			var turns = new Rotation[(flags & 2) != 0 ? _frames : 1];
			for ( int n = 0; n < turns.Length; n++ ) turns[n] = new Rotation( F(), F(), F(), F() );
			var places = new Vector3[(flags & 4) != 0 ? _frames : 1];
			for ( int n = 0; n < places.Length; n++ ) places[n] = V();
			var shares = new float[(flags & 8) != 0 ? _frames : 1];
			for ( int n = 0; n < shares.Length; n++ ) shares[n] = F();
			_bones[b] = new Bone( Rest[b], turns, places, shares );
		}
		if ( _at + 4 <= _bytes.Length )
		{
			int flags = I();
			var turns = new Rotation[(flags & 2) != 0 ? _frames : 1];
			for ( int n = 0; n < turns.Length; n++ ) turns[n] = new Rotation( F(), F(), F(), F() );
			var places = new Vector3[(flags & 4) != 0 ? _frames : 1];
			for ( int n = 0; n < places.Length; n++ ) places[n] = V();
			_root = new Bone( Vector3.Zero, turns, places, new[] { 1f } );
		}
		_bytes = null;
	}

	Bone _root;

	/// <summary>Whether it has a root track: the character's own movement over it, which RootAt gives.</summary>
	public bool HasRoot => _root is not null;

	/// <summary>Where its root track has the character at a time, from where the clip starts, in its own axes.</summary>
	public void RootAt( float seconds, out Vector3 place, out Rotation turn )
	{
		place = Vector3.Zero;
		turn = Rotation.Identity;
		if ( _root is null ) return;
		float at = (seconds * _rate).Clamp( 0, _frames - 1 );
		int a = (int)at, b = Math.Min( a + 1, _frames - 1 );
		float part = at - a;
		turn = _root.Turns.Length > 1 ? Rotation.Lerp( _root.Turns[a], _root.Turns[b], part ) : _root.Turns[0];
		place = _root.Places.Length > 1 ? Vector3.Lerp( _root.Places[a], _root.Places[b], part ) : _root.Places[0];
	}

	int I() => BitConverter.ToInt32( _bytes, (_at += 4) - 4 );
	float F() => BitConverter.ToSingle( _bytes, (_at += 4) - 4 );
	Vector3 V() => new( F(), F(), F() );

	/// <summary>How a bone is at a time, and how much of it the clip has: 0 where it leaves it alone.</summary>
	public float At( int bone, float seconds, out Vector3 place, out Rotation turn )
	{
		place = default;
		turn = Rotation.Identity;
		if ( _bones[bone] is not { } moved ) return 0;
		float at = (seconds * _rate).Clamp( 0, _frames - 1 );
		int a = (int)at, b = Math.Min( a + 1, _frames - 1 );
		float part = at - a;
		turn = moved.Turns.Length > 1 ? Rotation.Lerp( moved.Turns[a], moved.Turns[b], part ) : moved.Turns[0];
		place = moved.Places.Length > 1 ? Vector3.Lerp( moved.Places[a], moved.Places[b], part ) : moved.Places[0];
		return moved.Shares.Length > 1 ? MathX.Lerp( moved.Shares[a], moved.Shares[b], part ) : moved.Shares[0];
	}
}
