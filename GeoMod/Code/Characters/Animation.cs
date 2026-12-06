using GeoMod.Formats;
using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Characters;

/// <summary>
/// An animation (.anim_pc, version 10): how each bone turns (in its parent's space) and moves from its rest offset, at 60 frames a second, and
/// how far the whole character moves.
/// </summary>
/// <remarks>
/// 0x05 flags (0x02 wide times, 0x10 an 8-byte extension, 0x20 scale keys, 0x40 weight curves, 0x80 wide counts), 0x06 frames, 0x08 frames (at 30 a
/// second) to blend in and 0x09 out, 0x0A bones animated, 0x0B the skeleton's, 0x1C the movement, 0x28 the list of bones (0: all of them), 0x2C the root track. Then the weights, and a block a
/// bone: rotation and position (and scale) key counts, rotation runs (4 bytes; 5 in Guerrilla) and keys (3 bytes; 4) and times, position runs (8) and keys (3) and
/// times, scale keys and times.
/// </remarks>
public sealed class Animation
{
	public const float FramesPerSecond = 60;

	public sealed class Track
	{
		public int Bone;
		public Quat[] Rotations = Array.Empty<Quat>();
		public int[] RotationTimes = Array.Empty<int>();
		public Vec3[] Positions = Array.Empty<Vec3>();
		public int[] PositionTimes = Array.Empty<int>();
		public float[] Weights = Array.Empty<float>();
		public int[] WeightTimes = Array.Empty<int>();

		/// <summary>How much the clip moves the bone, 0 to 1: the rest is left to what the character is doing besides.</summary>
		public float WeightAt( float frame )
		{
			if ( Weights.Length == 0 ) return 1;
			Between( WeightTimes, frame, out int a, out int b, out float t );
			return Weights[a] + (Weights[b] - Weights[a]) * t;
		}

		public Quat RotationAt( float frame )
		{
			if ( Rotations.Length == 0 ) return Quat.Identity;
			Between( RotationTimes, frame, out int a, out int b, out float t );
			return Quat.Slerp( Rotations[a], Rotations[b], t );
		}

		public Vec3 PositionAt( float frame )
		{
			if ( Positions.Length == 0 ) return Vec3.Zero;
			Between( PositionTimes, frame, out int a, out int b, out float t );
			return Vec3.Lerp( Positions[a], Positions[b], t );
		}

		static void Between( int[] times, float frame, out int a, out int b, out float t )
		{
			a = b = 0;
			t = 0;
			if ( frame <= times[0] ) return;
			a = b = times.Length - 1;
			if ( frame >= times[a] ) return;
			a = 0;
			while ( b - a > 1 )
			{
				int middle = (a + b) / 2;
				if ( times[middle] <= frame ) a = middle;
				else b = middle;
			}
			t = (frame - times[a]) / (times[b] - times[a]);
		}
	}

	public int Frames { get; }
	public int SkeletonBones { get; }
	/// <summary>How many seconds it takes to blend in over what else is played, and out.</summary>
	public float BlendIn { get; }
	public float BlendOut { get; }
	/// <summary>How far the character moves over the clip.</summary>
	public Vec3 Movement { get; }
	public List<Track> Tracks { get; } = new();
	/// <summary>The root track (header 0x2C, bone -1): the character's own movement and turning over the clip, from where it starts; null if it has none.</summary>
	public Track Root { get; }

	readonly byte[] _d;
	readonly int _flags;
	readonly bool _guerrilla;
	int _at;

	/// <param name="guerrilla">Whether it is Guerrilla's: its rotations' four parts are all written.</param>
	public Animation( byte[] file, bool guerrilla )
	{
		_d = file;
		_guerrilla = guerrilla;
		if ( Bytes.U32( _d, 0 ) != 0x4D494E41 || Bytes.U8( _d, 4 ) != 10 ) throw new InvalidDataException( "not an animation (version 10)" );
		_flags = Bytes.U8( _d, 5 );
		Frames = Bytes.U16( _d, 6 );
		BlendIn = Bytes.U8( _d, 8 ) / 30f;
		BlendOut = Bytes.U8( _d, 9 ) / 30f;
		int animated = Bytes.U8( _d, 0x0A );
		SkeletonBones = Bytes.U8( _d, 0x0B );
		Movement = new Vec3( Bytes.F32( _d, 0x1C ), Bytes.F32( _d, 0x20 ), Bytes.F32( _d, 0x24 ) );
		int bones = Bytes.I32( _d, 0x28 ), root = Bytes.I32( _d, 0x2C );
		_at = bones != 0 ? bones + animated : (_flags & 0x10) != 0 ? 0x38 : 0x30;
		var weights = ReadWeights( animated );
		for ( int i = 0; i < animated; i++ )
		{
			var track = Block( bones != 0 ? Bytes.U8( _d, bones + i ) : i );
			if ( weights is not null ) (track.Weights, track.WeightTimes) = weights[i];
			Tracks.Add( track );
		}
		if ( _at != root ) throw new InvalidDataException( $"the bones' keys end at 0x{_at:X}, not at the root track, 0x{root:X}" );
		if ( root > 0 && root < _d.Length )
		{
			try
			{
				Root = Block( -1 );
			}
			catch ( Exception )
			{
				Root = null;
			}
		}
	}

	void Align( int to ) => _at = Bytes.Align( _at, to );

	int Count()
	{
		if ( (_flags & 0x80) == 0 ) return Bytes.U8( _d, _at++ );
		_at += 2;
		return Bytes.U16( _d, _at - 2 );
	}

	int[] Times( int count )
	{
		bool wide = (_flags & 0x02) != 0;
		if ( wide ) Align( 2 );
		var times = new int[count];
		for ( int i = 0; i < count; i++ ) times[i] = wide ? Bytes.U16( _d, _at + 2 * i ) : Bytes.U8( _d, _at + i );
		_at += count * (wide ? 2 : 1);
		return times;
	}

	/// <summary>Each track's weights and their times, or null: how many each has, then all their values, then all their times.</summary>
	(float[], int[])[] ReadWeights( int tracks )
	{
		if ( (_flags & 0x40) == 0 ) return null;
		var counts = new int[tracks];
		for ( int i = 0; i < tracks; i++ ) counts[i] = Count();
		Align( 4 );
		int total = counts.Sum();
		var values = new float[total];
		for ( int i = 0; i < total; i++ ) values[i] = Bytes.F32( _d, _at + 4 * i );
		_at += 4 * total;
		var times = Times( total );

		var weights = new (float[], int[])[tracks];
		for ( int i = 0, from = 0; i < tracks; from += counts[i], i++ )
			weights[i] = (values.Skip( from ).Take( counts[i] ).ToArray(), times.Skip( from ).Take( counts[i] ).ToArray());
		return weights;
	}

	Track Block( int bone )
	{
		if ( (_flags & 0x80) != 0 ) Align( 2 );
		int rotations = Count(), positions = Count(), scales = (_flags & 0x20) != 0 ? Count() : 0;
		var track = new Track { Bone = bone };

		int parts = _guerrilla ? 4 : 3, runs = _at;
		for ( int covered = 0; covered < rotations; _at += parts + 1 ) covered += (Bytes.U8( _d, _at + parts ) & 0x0F) + 1;
		int keys = _at;
		_at += rotations * parts;
		track.Rotations = Rotations( runs, keys, rotations, parts );
		track.RotationTimes = Times( rotations );

		Align( 2 );
		var starts = new List<(int Count, Vec3 Start)>();
		for ( int covered = 0; covered < positions; _at += 8 )
		{
			int count = Bytes.U16( _d, _at );
			if ( count == 0 ) throw new InvalidDataException( "an empty run of positions" );
			starts.Add( (count, new Vec3( Bytes.I16( _d, _at + 2 ), Bytes.I16( _d, _at + 4 ), Bytes.I16( _d, _at + 6 ) ) / 64f) );
			covered += count;
		}
		track.Positions = new Vec3[positions];
		int key = 0;
		foreach ( var (count, start) in starts )
			for ( int k = 0; k < count && key < positions; k++, key++ )
				track.Positions[key] = start + new Vec3( (sbyte)Bytes.U8( _d, _at + key * 3 ), (sbyte)Bytes.U8( _d, _at + key * 3 + 1 ), (sbyte)Bytes.U8( _d, _at + key * 3 + 2 ) ) / 4000f;
		_at += positions * 3;
		track.PositionTimes = Times( positions );

		if ( scales > 0 )
		{
			Align( 4 );
			_at += 12 * scales;
			Times( scales );
		}
		return track;
	}

	/// <summary>
	/// Runs of keys: a header (a byte for x, y, z and in Guerrilla w: bits 0-6 where it starts, signed, × 256, bit 7 whether its steps are big; then a byte:
	/// key count - 1, bit 4 w is negative (in Armageddon, which works w out), bits 7, 6, 5 (and 4) doubled steps), then a signed step a part a key. The
	/// games' rotations turn the other way from System.Numerics': kept turned round.
	/// </summary>
	Quat[] Rotations( int runs, int keys, int count, int parts )
	{
		var rotations = new Quat[count];
		int key = 0;
		int[] start = new int[4], step = new int[4], steps = new int[4];
		var value = new float[4];
		for ( int run = runs; key < count; run += parts + 1 )
		{
			int last = Bytes.U8( _d, run + parts ), keysInRun = (last & 0x0F) + 1;
			for ( int axis = 0; axis < parts; axis++ )
			{
				int b = Bytes.U8( _d, run + axis );
				start[axis] = (sbyte)(b << 1) >> 1;
				bool big = (b & 0x80) != 0, doubled = (last & (0x80 >> axis)) != 0;
				step[axis] = big ? (doubled ? 32 : 4) : (doubled ? 2 : 1);
				steps[axis] = 0;
			}
			for ( int k = 0; k < keysInRun && key < count; k++, key++ )
			{
				for ( int axis = 0; axis < parts; axis++ )
				{
					steps[axis] += (sbyte)Bytes.U8( _d, keys + key * parts + axis );
					value[axis] = (short)(start[axis] * 256 + steps[axis] * step[axis]) / 16383f;
				}
				float w = parts == 4 ? value[3] : MathF.Sqrt( 1 - MathF.Min( 1, value[0] * value[0] + value[1] * value[1] + value[2] * value[2] ) );
				rotations[key] = Quat.Normalize( new Quat( -value[0], -value[1], -value[2], parts == 3 && (last & 0x10) != 0 ? -w : w ) );
			}
		}
		return rotations;
	}
}
