using GeoMod.Formats;
using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Armageddon;

/// <summary>
/// An animation (.anim_pc, version 10): how each bone turns (in its parent's space) and moves from its rest offset, at 60 frames a second, and
/// how far the whole character moves.
/// </summary>
/// <remarks>
/// 0x05 flags (0x02 wide times, 0x10 an 8-byte extension, 0x20 scale keys, 0x40 weight curves, 0x80 wide counts), 0x06 frames, 0x0A bones
/// animated, 0x0B the skeleton's, 0x1C the movement, 0x28 the list of bones (0: all of them), 0x2C the root track. Then the weights, and a block a
/// bone: rotation and position (and scale) key counts, rotation runs (4 bytes) and keys (3 bytes) and times, position runs (8) and keys (3) and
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
	/// <summary>How far the character moves over the clip.</summary>
	public Vec3 Movement { get; }
	public List<Track> Tracks { get; } = new();

	readonly byte[] _d;
	readonly int _flags;
	int _at;

	public Animation( byte[] file )
	{
		_d = file;
		if ( Bytes.U32( _d, 0 ) != 0x4D494E41 || Bytes.U8( _d, 4 ) != 10 ) throw new InvalidDataException( "not an animation (version 10)" );
		_flags = Bytes.U8( _d, 5 );
		Frames = Bytes.U16( _d, 6 );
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

		int runs = _at;
		for ( int covered = 0; covered < rotations; _at += 4 ) covered += (Bytes.U8( _d, _at + 3 ) & 0x0F) + 1;
		int keys = _at;
		_at += rotations * 3;
		track.Rotations = Rotations( runs, keys, rotations );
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
	/// Runs of keys: a 4-byte header (for x, y, z: bits 0-6 where it starts, signed, × 256, bit 7 whether its steps are big; byte 3: key count - 1, bit 4 w is
	/// negative, bits 7, 6, 5 doubled steps), then 3 signed steps a key. The game's rotations turn the other way from System.Numerics': kept turned round.
	/// </summary>
	Quat[] Rotations( int runs, int keys, int count )
	{
		var rotations = new Quat[count];
		int key = 0;
		int[] start = new int[3], step = new int[3], steps = new int[3];
		var value = new float[3];
		for ( int run = runs; key < count; run += 4 )
		{
			int last = Bytes.U8( _d, run + 3 ), keysInRun = (last & 0x0F) + 1;
			for ( int axis = 0; axis < 3; axis++ )
			{
				int b = Bytes.U8( _d, run + axis );
				start[axis] = (sbyte)(b << 1) >> 1;
				bool big = (b & 0x80) != 0, doubled = (last & (0x80 >> axis)) != 0;
				step[axis] = big ? (doubled ? 32 : 4) : (doubled ? 2 : 1);
				steps[axis] = 0;
			}
			for ( int k = 0; k < keysInRun && key < count; k++, key++ )
			{
				for ( int axis = 0; axis < 3; axis++ )
				{
					steps[axis] += (sbyte)Bytes.U8( _d, keys + key * 3 + axis );
					value[axis] = (short)(start[axis] * 256 + steps[axis] * step[axis]) / 16383f;
				}
				float w = MathF.Sqrt( 1 - MathF.Min( 1, value[0] * value[0] + value[1] * value[1] + value[2] * value[2] ) );
				rotations[key] = new Quat( -value[0], -value[1], -value[2], (last & 0x10) != 0 ? -w : w );
			}
		}
		return rotations;
	}
}
