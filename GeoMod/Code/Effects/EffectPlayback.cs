using System.Text;
using Quat = System.Numerics.Quaternion;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;
using Vec4 = System.Numerics.Vector4;

namespace GeoMod.Effects;

/// <summary>
/// A key curve of an emitter: values over the effect's time (its keys' times in seconds), each value 1 to 4 numbers
/// (Guerrilla's PDB: vfx_float_key {time, value}, vfx_vector_key {time, vector}, vfx_quat_key {time, quaternion}).
/// Between keys the value is blended in a straight line; before the first and after the last it holds.
/// </summary>
public sealed class KeyCurve
{
	readonly float[] times;
	readonly float[][] values;

	public KeyCurve( float[] times, float[][] values )
	{
		this.times = times;
		this.values = values;
	}

	public static readonly KeyCurve Zero = new( [0], [[0, 0, 0, 0]] );

	public int Count => times.Length;

	public float[] At( float time )
	{
		if ( times.Length == 0 ) return [0, 0, 0, 0];
		if ( time <= times[0] || times.Length == 1 ) return values[0];
		for ( int k = 1; k < times.Length; k++ )
		{
			if ( time > times[k] ) continue;
			float span = times[k] - times[k - 1];
			float f = span <= 0 ? 1 : (time - times[k - 1]) / span;
			var blended = new float[values[k].Length];
			for ( int i = 0; i < blended.Length; i++ ) blended[i] = values[k - 1][i] + (values[k][i] - values[k - 1][i]) * f;
			return blended;
		}
		return values[^1];
	}

	/// <summary>Its first number at a time, as <see cref="At"/> but making nothing.</summary>
	public float Number( float time )
	{
		if ( times.Length == 0 || values[0].Length == 0 ) return 0;
		if ( time <= times[0] || times.Length == 1 ) return values[0][0];
		for ( int k = 1; k < times.Length; k++ )
		{
			if ( time > times[k] ) continue;
			float span = times[k] - times[k - 1];
			float f = span <= 0 ? 1 : (time - times[k - 1]) / span;
			return values[k - 1][0] + (values[k][0] - values[k - 1][0]) * f;
		}
		return values[^1][0];
	}

	/// <summary>
	/// One of its numbers at a part (0 to 1) of the effect's time, its keys spread evenly over it whatever their times say: Guerrilla's
	/// vfx_interpolate_float (RM 0xC9B890) takes part × (keys − 1) and blends the keys below and above it in a straight line, one key
	/// as it is. Its lights' keys are read so (vfx_effect::update_dynamic_lights, RM 0xCA3E60), and their times are all 0.
	/// </summary>
	public float Across( float part, int number = 0 )
	{
		if ( times.Length == 0 ) return 0;
		if ( times.Length == 1 ) return number < values[0].Length ? values[0][number] : 0;
		float at = Math.Clamp( part, 0, 1 ) * (times.Length - 1);
		int below = (int)MathF.Floor( at ), above = (int)MathF.Ceiling( at );
		if ( number >= values[below].Length || number >= values[above].Length ) return 0;
		return values[below][number] + (values[above][number] - values[below][number]) * (at - below);
	}

	/// <summary>Its first three numbers as <see cref="Across"/> reads them (vfx_interpolate_vector, taken to work alike).</summary>
	public Vec3 VectorAcross( float part ) => new( Across( part, 0 ), Across( part, 1 ), Across( part, 2 ) );

	/// <summary>
	/// Reads <paramref name="count"/> keys at <paramref name="at"/> (an offset from the file's start, −1 for none), each
	/// <paramref name="keySize"/> bytes: its time first, its <paramref name="numbers"/> values at <paramref name="valueAt"/>
	/// in it. <paramref name="fallback"/> when there are none.
	/// </summary>
	public static KeyCurve Read( byte[] bytes, int count, uint at, int numbers, int keySize, int valueAt, KeyCurve fallback )
	{
		if ( count <= 0 || count > 100_000 || at == 0xFFFFFFFF || at + (long)count * keySize > bytes.Length ) return fallback;
		var times = new float[count];
		var values = new float[count][];
		for ( int k = 0; k < count; k++ )
		{
			int key = (int)at + k * keySize;
			times[k] = BitConverter.ToSingle( bytes, key );
			values[k] = new float[numbers];
			for ( int i = 0; i < numbers; i++ ) values[k][i] = BitConverter.ToSingle( bytes, key + valueAt + 4 * i );
		}
		return new KeyCurve( times, values );
	}

	public static KeyCurve Constant( params float[] value ) => new( [0], [value] );
	public Vec4 Vector4( float time ) => At( time ) is var v && v.Length >= 4 ? new Vec4( v[0], v[1], v[2], v[3] ) : Vec4.One;
	public Vec3 Vector( float time ) => At( time ) is var v && v.Length >= 3 ? new Vec3( v[0], v[1], v[2] ) : Vec3.Zero;

	/// <summary>
	/// A rotation key's turn as Guerrilla applies it: the conjugate of System.Numerics' turn by the key's (x, y, z, w).
	/// quaternion::extract_matrix (RM 0x57ECF0) writes the usual matrix of a quaternion, row by row, and Guerrilla's matrix
	/// rows are its axes (rvec, uvec, fvec) turning a vector as x·rvec + y·uvec + z·fvec, which is that matrix transposed.
	/// So an emitter's (update_internal_transforms RM 0xC9FCB0) sends its particles up its rows
	/// (vfx_particle_system_emitter::initiate_velocity RM 0xC9F0C0) and places them in its shape by them (the box's
	/// spawn_particle RM 0xC9F350), and an orientor's (update_instance RM 0xCA0830) is the view its billboards are laid
	/// against (process_emitter RM 0xCA07B0). Over Guerrilla's 86 muzzle-flash emitters that move, this sends 58 forward
	/// and 14 back (the thermobaric launcher's backblast, from 0.87 m behind); System.Numerics' turn sent 41 back.
	/// </summary>
	public Quat Rotation( float time )
	{
		float[] v = At( time );
		if ( v.Length < 4 ) return Quat.Identity;
		var q = new Quat( v[0], v[1], v[2], v[3] );
		return q.LengthSquared() < 1e-6f ? Quat.Identity : Quat.Conjugate( Quat.Normalize( q ) );
	}
}

/// <summary>
/// A value over a particle's life (0 at its birth, 1 at its end): start, then mid A and mid B at their offsets, then end;
/// without the mid values, straight from start to end.
/// </summary>
public readonly record struct LifeCurve( float Start, float MidA, float MidAOffset, float MidB, float MidBOffset, float End, bool UseMid )
{
	public float At( float life )
	{
		if ( !UseMid ) return Start + (End - Start) * life;
		float a = Math.Clamp( MidAOffset, 0, 1 ), b = Math.Clamp( MidBOffset, a, 1 );
		if ( life <= a ) return a <= 0 ? MidA : Start + (MidA - Start) * (life / a);
		if ( life <= b ) return b <= a ? MidB : MidA + (MidB - MidA) * ((life - a) / (b - a));
		return b >= 1 ? End : MidB + (End - MidB) * ((life - b) / (1 - b));
	}
}

/// <summary>
/// Everything an emitter's block says about how its particles are made and move, as far as it is known (the block's
/// fields placed against Guerrilla's emitter in docs\game-notes.md, "Effects"; the curves in the PDB's order).
/// Distances in metres, times in seconds, Y up.
/// </summary>
public sealed class EmitterSettings
{
	// The 28 curves at +0x200: (count, offset) each; the first three are a vector, a rotation and a vector.
	const int Position = 0, RotationCurve = 1, Scale = 2, EmissionRate = 3, AngularStart = 4, AngularEnd = 5, Speed = 6,
			  TextureAnimationRate = 7, SizeStart = 8, SizeStartVar = 9, SizeMidA = 10, SizeMidAVar = 11, SizeMidAOffset = 12, SizeMidB = 13, SizeMidBVar = 14,
			  SizeMidBOffset = 15, SizeEnd = 16, SizeEndVar = 17, LengthStart = 18, LengthStartVar = 19, LengthMidA = 20,
			  LengthMidAVar = 21, LengthMidAOffset = 22, LengthMidB = 23, LengthMidBVar = 24, LengthMidBOffset = 25, LengthEnd = 26,
			  LengthEndVar = 27;

	public required string Name { get; init; }
	public required int ParticleType { get; init; }
	public required string Shape { get; init; }
	public required float[] ShapeSize { get; init; }  // sphere: radius; box: x y z; cylinder: radius, height; plane: x z
	public required int Parent { get; init; }
	public required KeyCurve[] Curves { get; init; }
	public required float WeightStart { get; init; }
	public required float WeightEnd { get; init; }
	public required bool RotationEnabled { get; init; }
	public required bool RandomStartRotation { get; init; }
	public required bool UseLength { get; init; }
	public required bool UseLengthMid { get; init; }
	public required bool UseSizeMid { get; init; }
	public required bool UseColourMid { get; init; }
	public required bool UseSaturation { get; init; }
	public required bool UseAdditive { get; init; }
	public required bool AccelerationEnabled { get; init; }
	public required bool AccelerationVariance { get; init; }
	public required bool UseLifetimeVariance { get; init; }
	public required bool UseSizeVariance { get; init; }
	public required bool UseLengthVariance { get; init; }
	public required Vec3 AccelerationStart { get; init; }
	public required Vec3 AccelerationStartVariance { get; init; }
	public required Vec3 AccelerationEnd { get; init; }
	public required Vec3 AccelerationEndVariance { get; init; }
	public required Vec4 ColourStart { get; init; }
	public required Vec4 ColourMidA { get; init; }
	public required float ColourMidAOffset { get; init; }
	public required Vec4 ColourMidB { get; init; }
	public required float ColourMidBOffset { get; init; }
	public required Vec4 ColourEnd { get; init; }
	public required float AlphaMidAOffset { get; init; }
	public required float AlphaMidBOffset { get; init; }
	public required LifeCurve Saturation { get; init; }
	public required LifeCurve Additive { get; init; }
	public required float YawVariance { get; init; }
	public required float PitchVariance { get; init; }
	public required float SpeedVariance { get; init; }
	public required float AngularStartVariance { get; init; }
	public required float AngularEndVariance { get; init; }
	public required float Lifetime { get; init; }
	public required float LifetimeVariance { get; init; }
	public required int MaxParticles { get; init; }

	/// <summary>For a node emitter (particle type 6, its particles not drawn): the emitters that send their particles
	/// from its particles as they fly (block +0x1D8 count, +0x1DC offset of their numbers). A ribbon among them strings
	/// the particles from each node into a trail.</summary>
	public required int[] Carries { get; init; }

	/// <summary>For mesh particles (type 10): the effect's own mesh each particle is (head +0x04 points to data starting
	/// with its name), or null.</summary>
	public required string? MeshName { get; init; }
	/// <summary>How many places a ribbon's particle keeps of where it has been (+0x10): a tracer's head draws its trail through them. 0: the ribbon runs through its particles.</summary>
	public int Tails { get; init; }
	/// <summary>How many times a second it is worked out (+0x04): its tails are kept that often.</summary>
	public float PerSecond { get; init; }
	/// <summary>
	/// Whether its particles go with the effect as it moves (+0x16; local_space_emission, vfx_particle_system_emitter +0x1E in Guerrilla's PDB,
	/// whose flags the file keeps in the same order): a muzzle flash's core, a kiosk screen's pictures. Else they stay where they were sent.
	/// </summary>
	public bool LocalSpace { get; init; }

	public KeyCurve PositionKeys => Curves[Position];
	public KeyCurve RotationKeys => Curves[RotationCurve];
	public KeyCurve ScaleKeys => Curves[Scale];
	public KeyCurve EmissionRateKeys => Curves[EmissionRate];
	public KeyCurve SpeedKeys => Curves[Speed];
	public KeyCurve AngularStartKeys => Curves[AngularStart];
	public KeyCurve AngularEndKeys => Curves[AngularEnd];

	/// <summary>How a flip-book texture plays: 1 through its frames once over a particle's life, 2 twice, ...; 0 one
	/// frame, picked at random for each particle.</summary>
	public KeyCurve TextureAnimationRateKeys => Curves[TextureAnimationRate];

	/// <summary>A particle's size over its life as the curves give it at <paramref name="time"/> (the effect's), with
	/// each value moved by up to its variance (<paramref name="random"/>: −1 to 1, four of them).</summary>
	public LifeCurve SizeAt( float time, ReadOnlySpan<float> random ) => new(
		Varied( SizeStart, SizeStartVar, time, random[0], UseSizeVariance ), Varied( SizeMidA, SizeMidAVar, time, random[1], UseSizeVariance ),
		Curves[SizeMidAOffset].Number( time ), Varied( SizeMidB, SizeMidBVar, time, random[2], UseSizeVariance ),
		Curves[SizeMidBOffset].Number( time ), Varied( SizeEnd, SizeEndVar, time, random[3], UseSizeVariance ), UseSizeMid );

	public LifeCurve LengthAt( float time, ReadOnlySpan<float> random ) => new(
		Varied( LengthStart, LengthStartVar, time, random[0], UseLengthVariance ), Varied( LengthMidA, LengthMidAVar, time, random[1], UseLengthVariance ),
		Curves[LengthMidAOffset].Number( time ), Varied( LengthMidB, LengthMidBVar, time, random[2], UseLengthVariance ),
		Curves[LengthMidBOffset].Number( time ), Varied( LengthEnd, LengthEndVar, time, random[3], UseLengthVariance ), UseLengthMid );

	float Varied( int curve, int variance, float time, float random, bool use ) =>
		Math.Max( 0, Curves[curve].Number( time ) + (use ? Curves[variance].Number( time ) * random : 0) );

	/// <summary>
	/// The material's ambient and diffuse colours (its tail's +0x44 and +0x50, Guerrilla's emitter +0x1C8 and +0x1D4). Guerrilla's
	/// particle shader (rl_particle_standard_billboard.fxo_d3d10 in misc.vpp_pc: Ambient_color, cb0[62]) adds the ambient to each
	/// particle's key colour in the vertex shader, and its pixel shader adds saturate(normal · Light_vec) times the diffuse before the
	/// texture. Smoke and dust are keyed nearly black (0.02 to 0.06) with ambients of 0.2 to 0.5: without it they drew dark and faint.
	/// The diffuse isn't drawn yet (it needs each corner's normal against the light).
	/// </summary>
	public Vec3 Ambient { get; init; }
	public Vec3 Diffuse { get; init; }

	/// <summary>The colour (red, green, blue) and alpha over a particle's life, its material's ambient added: alpha keeps its own mid offsets.</summary>
	public Vec4 ColourAt( float life )
	{
		static float Channel( float s, float a, float aOff, float b, float bOff, float e, bool mid, float life ) =>
			new LifeCurve( s, a, aOff, b, bOff, e, mid ).At( life );
		return new Vec4(
			Channel( ColourStart.X, ColourMidA.X, ColourMidAOffset, ColourMidB.X, ColourMidBOffset, ColourEnd.X, UseColourMid, life ) + Ambient.X,
			Channel( ColourStart.Y, ColourMidA.Y, ColourMidAOffset, ColourMidB.Y, ColourMidBOffset, ColourEnd.Y, UseColourMid, life ) + Ambient.Y,
			Channel( ColourStart.Z, ColourMidA.Z, ColourMidAOffset, ColourMidB.Z, ColourMidBOffset, ColourEnd.Z, UseColourMid, life ) + Ambient.Z,
			Channel( ColourStart.W, ColourMidA.W, AlphaMidAOffset, ColourMidB.W, AlphaMidBOffset, ColourEnd.W, UseColourMid, life ) );
	}

	const uint None = 0xFFFFFFFF;

	/// <summary>Reads emitter number <paramref name="index"/> of a version-36 effect (check it with <see cref="EffectFile.Read"/> first).</summary>
	public static EmitterSettings Read( byte[] bytes, int index )
	{
		int head = (int)U( bytes, 0x34 ) + index * 0x40;
		int b = (int)U( bytes, head + 0x18 );
		float F( int at ) => BitConverter.ToSingle( bytes, b + at );
		bool Flag( int at ) => bytes[b + at] != 0;
		Vec3 V3( int at ) => new( F( at ), F( at + 4 ), F( at + 8 ) );
		Vec4 V4( int at ) => new( F( at ), F( at + 4 ), F( at + 8 ), F( at + 12 ) );
		LifeCurve Life( int at, bool mid ) => new( F( at ), F( at + 4 ), F( at + 8 ), F( at + 12 ), F( at + 16 ), F( at + 20 ), mid );

		var curves = new KeyCurve[28];
		for ( int c = 0; c < 28; c++ )
		{
			int count = (int)U( bytes, b + 0x200 + 8 * c );
			uint at = U( bytes, b + 0x204 + 8 * c );
			int numbers = c is Position or Scale ? 3 : c == RotationCurve ? 4 : 1;
			KeyCurve fallback = c == RotationCurve ? KeyCurve.Constant( 0, 0, 0, 1 ) : c == Scale ? KeyCurve.Constant( 1, 1, 1 ) : KeyCurve.Zero;
			curves[c] = KeyCurve.Read( bytes, count, at, numbers, 4 + 4 * numbers, 4, fallback );
		}

		uint shapeSize = U( bytes, b + 0x2E0 ), shapeAt = U( bytes, b + 0x2E4 );
		var shape = new List<float>();
		for ( int i = 0; shapeAt != None && i + 4 <= shapeSize && shapeAt + i + 4 <= bytes.Length; i += 4 )
			shape.Add( BitConverter.ToSingle( bytes, (int)shapeAt + i ) );

		// The material's lighting colours, in the tail after its 0x30 bytes (GuerrillaEffects.MaterialTail)
		int material = (int)U( bytes, head + 0x1C );
		bool lit = material > 0 && (uint)material != None && material + 0x5C <= bytes.Length;
		Vec3 Colour3( int at ) => lit ? new( BitConverter.ToSingle( bytes, material + at ), BitConverter.ToSingle( bytes, material + at + 4 ), BitConverter.ToSingle( bytes, material + at + 8 ) ) : default;

		return new EmitterSettings
		{
			Ambient = Colour3( 0x44 ),
			Diffuse = Colour3( 0x50 ),
			Name = Text( bytes, U( bytes, head ) ),
			ParticleType = bytes[b + 0x02],
			Shape = EffectSummary.ShapeOf( U( bytes, head + 0x08 ) ),
			ShapeSize = [.. shape],
			Parent = (int)U( bytes, head + 0x10 ),
			Curves = curves,
			WeightStart = F( 0x08 ),
			WeightEnd = F( 0x0C ),
			RotationEnabled = Flag( 0x12 ),
			RandomStartRotation = Flag( 0x13 ),
			UseLength = Flag( 0x14 ),
			UseLengthMid = Flag( 0x15 ),
			UseSizeMid = Flag( 0x18 ),
			UseColourMid = Flag( 0x19 ),
			UseSaturation = Flag( 0x1A ),
			UseAdditive = Flag( 0x1B ),
			AccelerationEnabled = Flag( 0x1D ),
			AccelerationVariance = Flag( 0x1E ),
			UseLifetimeVariance = Flag( 0x1F ),
			UseSizeVariance = Flag( 0x20 ),
			UseLengthVariance = Flag( 0x21 ),
			AccelerationStart = V3( 0x24 ),
			AccelerationStartVariance = V3( 0x30 ),
			AccelerationEnd = V3( 0x3C ),
			AccelerationEndVariance = V3( 0x48 ),
			ColourStart = V4( 0x54 ),
			ColourMidA = V4( 0x64 ),
			ColourMidAOffset = F( 0x74 ),
			ColourMidB = V4( 0x78 ),
			ColourMidBOffset = F( 0x88 ),
			ColourEnd = V4( 0x8C ),
			AlphaMidAOffset = F( 0xDC ),
			AlphaMidBOffset = F( 0xE0 ),
			Saturation = Life( 0x160, true ),
			Additive = Life( 0x188, true ),
			YawVariance = F( 0x1B8 ),
			PitchVariance = F( 0x1BC ),
			SpeedVariance = F( 0x1C0 ),
			AngularStartVariance = F( 0x1C4 ),
			AngularEndVariance = F( 0x1C8 ),
			Lifetime = F( 0x1CC ),
			LifetimeVariance = F( 0x1D0 ),
			MaxParticles = (int)U( bytes, b + 0x1D4 ),
			Carries = ReadNumbers( bytes, (int)U( bytes, b + 0x1D8 ), U( bytes, b + 0x1DC ) ),
			MeshName = U( bytes, head + 0x04 ) is var meshAt && meshAt != None ? Text( bytes, meshAt ) : null,
			Tails = bytes[b + 0x10],
			PerSecond = F( 0x04 ),
			LocalSpace = Flag( 0x16 ),
		};
	}

	static uint U( byte[] bytes, int at ) => at >= 0 && at + 4 <= bytes.Length ? BitConverter.ToUInt32( bytes, at ) : None;

	static int[] ReadNumbers( byte[] bytes, int count, uint at )
	{
		if ( count <= 0 || count > 64 || at == None || at + 4L * count > bytes.Length ) return [];
		return [.. Enumerable.Range( 0, count ).Select( k => (int)BitConverter.ToUInt32( bytes, (int)at + 4 * k ) )];
	}

	static string Text( byte[] bytes, uint at )
	{
		if ( at == None || at >= bytes.Length ) return "";
		int end = Array.IndexOf( bytes, (byte)0, (int)at );
		return System.Text.Encoding.Latin1.GetString( bytes, (int)at, (end < 0 ? bytes.Length : end) - (int)at );
	}
}

/// <summary>One particle as it flies.</summary>
public sealed class Particle
{
	public int Emitter;
	public int Id;    // in the order they were made
	public int Node;  // the node particle it was sent from (its Id), or 0
	public Vec3 Position, Velocity, AccelerationStartOffset, AccelerationEndOffset;
	public float Age, Lifetime, Angle, AngularStart, AngularEnd, TextureAnimationRate;
	public int RandomFrame;  // the frame of a flip-book texture that doesn't play (its rate 0)
	public LifeCurve Size, Length;

	/// <summary>Which frame of a flip book with <paramref name="frames"/> frames it shows now.</summary>
	public int Frame( int frames )
	{
		if ( frames <= 1 ) return 0;
		if ( TextureAnimationRate <= 0 ) return RandomFrame % frames;
		return (int)(Life * TextureAnimationRate * frames) % frames;
	}

	public float Life => Lifetime <= 0 ? 1 : Math.Clamp( Age / Lifetime, 0, 1 );
}

/// <summary>
/// An effect's particles over time, as far as the files say how: each emitter sends particles from its shape (placed
/// and turned by its position, rotation and scale keys) at its emission rate, upward (the emitter's Y) with its speed,
/// spread by its yaw and pitch variances; they fall by their weight, speed up by their acceleration, turn, and die at
/// the end of their lifetime. An emitter with a parent sends its particles from the parent's living particles.
/// Not the game's own code: what it shows is close, not exact.
/// </summary>
public sealed class EffectSimulation
{
	const float Gravity = 9.81f;

	readonly Random random;
	readonly float[] emitDebt;  // particles owed to each emitter, carried between steps
	readonly int[] carrier;     // for each emitter, the node emitter it rides on, or -1
	readonly int[] nextNode;    // which of the carrier's particles it sends from next
	int lastId;

	public IReadOnlyList<EmitterSettings> Emitters { get; }
	public IReadOnlyList<FilterSettings> Filters { get; }

	/// <summary>Which filters act (all, at first); one switched off leaves its emitters' particles alone.</summary>
	public bool[] FiltersOn { get; }

	public float Duration { get; }
	public List<Particle> Particles { get; } = [];

	/// <summary>The effect's time: from 0, to its duration (and again from 0, when looping).</summary>
	public float Time { get; private set; }

	/// <summary>Whether its emitters are still sending (false once a one-off play has passed its duration).</summary>
	public bool Emitting { get; private set; } = true;

	public bool Loop { get; set; } = true;

	/// <param name="seed">What its random numbers start from: two of one effect with different ones differ.</param>
	public EffectSimulation( byte[] effect, int seed = 1 )
	{
		random = new Random( seed );
		EffectFile.Read( effect );  // the offsets checked
		int count = BitConverter.ToInt32( effect, 0x30 );
		Emitters = [.. Enumerable.Range( 0, Math.Max( 0, count ) ).Select( i => EmitterSettings.Read( effect, i ) )];
		Duration = BitConverter.ToSingle( effect, 0x14 );
		Filters = FilterSettings.ReadAll( effect );
		FiltersOn = [.. Enumerable.Repeat( true, Filters.Count )];
		emitDebt = new float[Emitters.Count];
		nextNode = new int[Emitters.Count];
		carrier = [.. Enumerable.Repeat( -1, Emitters.Count )];
		for ( int n = 0; n < Emitters.Count; n++ )
			foreach ( int carried in Emitters[n].Carries )
				if ( carried >= 0 && carried < Emitters.Count && carried != n && carrier[carried] < 0 ) carrier[carried] = n;
	}

	/// <summary>The node emitter an emitter rides on (its particles sent from that one's), or −1.</summary>
	public int CarrierOf( int emitter ) => carrier[emitter];

	/// <summary>Its emitters send no more; what they sent lives on.</summary>
	public void StopEmitting() => Emitting = false;

	public void Restart()
	{
		Particles.Clear();
		Array.Clear( emitDebt );
		Time = 0;
		Emitting = true;
	}

	/// <summary>Moves everything on by <paramref name="seconds"/>.</summary>
	public void Step( float seconds )
	{
		if ( seconds <= 0 ) return;
		// The living age and move.
		for ( int i = Particles.Count - 1; i >= 0; i-- )
		{
			Particle p = Particles[i];
			p.Age += seconds;
			if ( p.Age >= p.Lifetime )
			{
				Particles.RemoveAt( i );
				continue;
			}
			EmitterSettings e = Emitters[p.Emitter];
			float life = p.Life;
			Vec3 acceleration = new( 0, -Gravity * (e.WeightStart + (e.WeightEnd - e.WeightStart) * life), 0 );
			if ( e.AccelerationEnabled )
				acceleration += Vec3.Lerp( e.AccelerationStart + p.AccelerationStartOffset, e.AccelerationEnd + p.AccelerationEndOffset, life );
			acceleration += FilterPush( p );
			p.Velocity += acceleration * seconds;
			p.Position += p.Velocity * seconds;
			if ( e.RotationEnabled ) p.Angle += (p.AngularStart + (p.AngularEnd - p.AngularStart) * life) * MathF.PI / 180 * seconds;
		}

		// New ones, at each emitter's rate at this time.
		if ( Emitting )
		{
			for ( int e = 0; e < Emitters.Count; e++ )
			{
				EmitterSettings settings = Emitters[e];
				// One riding on node particles sends from each of them at its rate.
				List<Particle>? nodes = carrier[e] >= 0 ? Particles.Where( p => p.Emitter == carrier[e] ).ToList() : null;
				if ( nodes is { Count: 0 } )
				{
					emitDebt[e] = 0;
					continue;
				}
				emitDebt[e] += Math.Max( 0, settings.EmissionRateKeys.Number( Time ) ) * seconds * (nodes?.Count ?? 1);
				int alive = Particles.Count( p => p.Emitter == e );
				while ( emitDebt[e] >= 1 )
				{
					emitDebt[e] -= 1;
					if ( settings.MaxParticles > 0 && alive >= settings.MaxParticles ) continue;
					Particle? node = nodes?[nextNode[e]++ % nodes.Count];
					if ( Emit( e, node ) ) alive++;
				}
			}
		}

		Time += seconds;
		if ( Duration > 0 && Time >= Duration )
		{
			if ( Loop ) Time %= Duration;
			else
			{
				Time = Duration;
				Emitting = false;
			}
		}
	}

	float Signed() => (float)(random.NextDouble() * 2 - 1);

	/// <summary>
	/// How much the filters (forces) acting on a particle's emitter speed it up: a magnet toward its place (away, when
	/// its force is below 0; only within its radius, when it has one), a vortex around its axis (its scale's X along,
	/// Y inward, Z along the axis), turbulence a random push of its force. Their strength is the files' number taken
	/// as metres a second each second: a guess.
	/// </summary>
	Vec3 FilterPush( Particle p )
	{
		Vec3 push = Vec3.Zero;
		for ( int f = 0; f < Filters.Count; f++ )
		{
			FilterSettings filter = Filters[f];
			if ( !FiltersOn[f] || !filter.Affects.Contains( p.Emitter ) ) continue;
			Vec3 place = filter.Position.Vector( Time );
			Vec3 toward = place - p.Position;
			float distance = toward.Length();
			switch ( filter.Type )
			{
				case FilterSettings.Magnet:
					float radius = filter.Radius.Number( Time );
					if ( distance > 1e-4f && (radius <= 0 || distance <= radius) ) push += toward / distance * filter.Force.Number( Time );
					break;
				case FilterSettings.Vortex:
					Vec3 axis = Vec3.Transform( Vec3.UnitY, filter.Rotation.Rotation( Time ) );
					Vec3 fromAxis = -toward - Vec3.Dot( -toward, axis ) * axis;  // from the axis to the particle
					if ( fromAxis.LengthSquared() < 1e-8f ) break;
					Vec3 outward = Vec3.Normalize( fromAxis );
					Vec3 scale = filter.VortexScale.Vector( Time );
					push += Vec3.Cross( axis, outward ) * scale.X - outward * scale.Y + axis * scale.Z;
					break;
				case FilterSettings.Turbulence:
					push += new Vec3( Signed(), Signed(), Signed() ) * filter.Force.Number( Time );
					break;
			}
		}
		return push;
	}

	/// <summary>An orientor acting on an emitter: the way its particles lie (their face turned by it), or null when none
	/// does; its particles then lie in a plane in the world instead of facing the camera.</summary>
	public Quat? OrientorOf( int emitter )
	{
		for ( int f = 0; f < Filters.Count; f++ )
			if ( FiltersOn[f] && Filters[f].Type == FilterSettings.Orientor && Filters[f].Affects.Contains( emitter ) ) return Filters[f].Rotation.Rotation( Time );
		return null;
	}

	bool Emit( int index, Particle? node )
	{
		EmitterSettings e = Emitters[index];
		Vec3 origin = e.PositionKeys.Vector( Time );
		Quat turn = e.RotationKeys.Rotation( Time );
		Vec3 scale = e.ScaleKeys.Vector( Time );
		if ( scale == Vec3.Zero ) scale = Vec3.One;

		// From a node particle it rides on; from the parent's particles, if it has one (and some are alive).
		if ( node != null )
			origin = node.Position;
		else if ( e.Parent >= 0 && e.Parent < Emitters.Count && e.Parent != index )
		{
			var parents = Particles.Where( p => p.Emitter == e.Parent ).ToList();
			if ( parents.Count == 0 ) return false;
			origin = parents[random.Next( parents.Count )].Position;
		}
		else
			origin += Vec3.Transform( InShape( e ) * scale, turn );

		// Upward along the emitter, spread by the yaw and pitch variances.
		float tilt = Math.Abs( e.PitchVariance ) * Signed(), sideways = Math.Abs( e.YawVariance ) * Signed();
		Vec3 direction = Vec3.Transform( Vec3.UnitY, Quat.CreateFromYawPitchRoll( 0, tilt, sideways ) );
		direction = Vec3.Transform( direction, turn );
		float speed = Math.Max( 0, e.SpeedKeys.Number( Time ) + e.SpeedVariance * Signed() );

		Span<float> sizeRandom = [Signed(), Signed(), Signed(), Signed()];
		Span<float> lengthRandom = [Signed(), Signed(), Signed(), Signed()];
		float lifetime = e.Lifetime + (e.UseLifetimeVariance ? e.LifetimeVariance * Signed() : 0);
		if ( lifetime <= 0.01f ) return false;
		Vec3 Vary( Vec3 v ) => new( v.X * Signed(), v.Y * Signed(), v.Z * Signed() );
		Particles.Add( new Particle
		{
			Emitter = index,
			Id = ++lastId,
			Node = node?.Id ?? 0,
			Position = origin,
			Velocity = direction * speed,
			AccelerationStartOffset = e.AccelerationVariance ? Vary( e.AccelerationStartVariance ) : Vec3.Zero,
			AccelerationEndOffset = e.AccelerationVariance ? Vary( e.AccelerationEndVariance ) : Vec3.Zero,
			Lifetime = lifetime,
			Angle = e.RandomStartRotation ? (float)(random.NextDouble() * Math.PI * 2) : 0,
			AngularStart = e.AngularStartKeys.Number( Time ) + e.AngularStartVariance * Signed(),
			AngularEnd = e.AngularEndKeys.Number( Time ) + e.AngularEndVariance * Signed(),
			TextureAnimationRate = e.TextureAnimationRateKeys.Number( Time ),
			RandomFrame = random.Next( 1 << 20 ),
			Size = e.SizeAt( Time, sizeRandom ),
			Length = e.LengthAt( Time, lengthRandom ),
		} );
		return true;
	}

	// A place in the emitter's shape: a point; in a sphere; in a box (its sizes, around its middle); in a cylinder
	// standing on Y (radius, height); on a plane lying in X and Z.
	Vec3 InShape( EmitterSettings e )
	{
		float[] s = e.ShapeSize;
		float Size( int i ) => i < s.Length ? Math.Abs( s[i] ) : 0;
		switch ( e.Shape )
		{
			case "sphere":
				Vec3 v;
				do v = new Vec3( Signed(), Signed(), Signed() ); while ( v.LengthSquared() > 1 );
				return v * Size( 0 );
			case "box":
				return new Vec3( Signed() * Size( 0 ), Signed() * Size( 1 ), Signed() * Size( 2 ) ) * 0.5f;
			case "cylinder":
				float angle = (float)(random.NextDouble() * Math.PI * 2), r = Size( 0 ) * MathF.Sqrt( (float)random.NextDouble() );
				return new Vec3( MathF.Cos( angle ) * r, Signed() * Size( 1 ) * 0.5f, MathF.Sin( angle ) * r );
			case "plane":
				return new Vec3( Signed() * Size( 0 ) * 0.5f, 0, Signed() * Size( 1 ) * 0.5f );
			default:
				return Vec3.Zero;
		}
	}
}

/// <summary>
/// A corona: a glow facing the camera, added to what is behind it (Guerrilla's PDB: vfx_effect_template::corona, laid out with
/// 4-byte offsets: 0x108 bytes). Type 0 is laid on the screen, its sizes parts of half the screen's width; type 1 lies in the
/// world, its sizes in metres (rl_corona's vertex shader: a type over 0.5 is placed in the world). Its numbers are keyed by the
/// effect's seconds, each two keys blended by their times (vfx_effect::update_render, RM 0xCB3B9C on); its place and colours by
/// the part of the effect's time gone, their keys spread evenly whatever their times say (vfx_interpolate_vector and
/// vfx_interpolate_vector4, RM 0xC9B990, as <see cref="KeyCurve.Across"/>). How they are drawn: rl_corona's shaders.
/// +0x00 name, +0x04 material (0x30), +0x34 type, then (offset, count) of the rotation offset's keys at +0x38, and (count, offset)
/// pairs: +0x40 position (+0x44 two flags), +0x4C rotation, +0x54 scale, +0x5C radius at near, +0x64 at far, +0x6C width scale,
/// +0x74 visibility radius, +0x7C colour at near, +0x84 at far, +0x8C position offset, +0x94 saturation, +0x9C rotation scale,
/// +0xA4 intensity scale, +0xAC intensity's exponential decay, +0xB4 opacity's (unused by the shader), +0xBC/+0xC4 the radius's
/// distances, +0xCC/+0xD4 the colour's, +0xDC radius exponential decay, +0xE4 view fade scale, +0xEC its decay, +0xF4 opacity's
/// and +0xFC radius's visibility decays; +0x104 whether the view fade changes its intensity, opacity and radius. Distances in metres.
/// </summary>
public sealed class CoronaSettings
{
	public const int OnScreen = 0, InWorld = 1;

	public required string Name { get; init; }
	public required int Type { get; init; }
	public required KeyCurve Position { get; init; }
	public required KeyCurve RadiusNear { get; init; }
	public required KeyCurve RadiusFar { get; init; }
	public required KeyCurve WidthScale { get; init; }
	public required KeyCurve VisibilityRadius { get; init; }
	public required KeyCurve ColourNear { get; init; }
	public required KeyCurve ColourFar { get; init; }
	public required KeyCurve PositionOffset { get; init; }
	public required KeyCurve Saturation { get; init; }
	public required KeyCurve RotationScale { get; init; }
	public required KeyCurve RotationOffset { get; init; }
	public required KeyCurve Intensity { get; init; }
	public required KeyCurve IntensityDecay { get; init; }
	public required KeyCurve RadiusDistanceNear { get; init; }
	public required KeyCurve RadiusDistanceFar { get; init; }
	public required KeyCurve ColourDistanceNear { get; init; }
	public required KeyCurve ColourDistanceFar { get; init; }
	public required KeyCurve ViewFadeScale { get; init; }
	public required KeyCurve ViewFadeDecay { get; init; }
	public required KeyCurve OpacityVisibilityDecay { get; init; }
	public required KeyCurve RadiusVisibilityDecay { get; init; }
	public required bool ViewFadeIntensity { get; init; }
	public required bool ViewFadeOpacity { get; init; }
	public required bool ViewFadeRadius { get; init; }

	public static IReadOnlyList<CoronaSettings> ReadAll( byte[] bytes )
	{
		int count = BitConverter.ToInt32( bytes, 0x48 );
		uint list = BitConverter.ToUInt32( bytes, 0x4C );
		var coronas = new List<CoronaSettings>();
		for ( int i = 0; i < count && list != 0xFFFFFFFF && list + 0x108L * (i + 1) <= bytes.Length; i++ )
		{
			int c = (int)list + 0x108 * i;
			// A float curve: (count, offset) at +at, 8-byte keys (time, value); a 4-number one has 32-byte keys (time, 12 bytes of padding, the colour).
			KeyCurve Float( int at, float fallback ) =>
				KeyCurve.Read( bytes, BitConverter.ToInt32( bytes, c + at ), BitConverter.ToUInt32( bytes, c + at + 4 ), 1, 8, 4, KeyCurve.Constant( fallback ) );
			KeyCurve Colour( int at ) =>
				KeyCurve.Read( bytes, BitConverter.ToInt32( bytes, c + at ), BitConverter.ToUInt32( bytes, c + at + 4 ), 4, 32, 16, KeyCurve.Constant( 1, 1, 1, 1 ) );
			uint nameAt = BitConverter.ToUInt32( bytes, c );
			coronas.Add( new CoronaSettings
			{
				Name = nameAt < bytes.Length ? System.Text.Encoding.Latin1.GetString( bytes, (int)nameAt, Math.Max( 0, Array.IndexOf( bytes, (byte)0, (int)nameAt ) - (int)nameAt ) ) : "",
				Type = BitConverter.ToInt32( bytes, c + 0x34 ),
				// The position's count is at +0x40, its keys' offset at +0x48 (+0x44 holds two flags).
				Position = KeyCurve.Read( bytes, BitConverter.ToInt32( bytes, c + 0x40 ), BitConverter.ToUInt32( bytes, c + 0x48 ), 3, 16, 4, KeyCurve.Constant( 0, 0, 0 ) ),
				// The rotation offset's offset comes before its count.
				RotationOffset = KeyCurve.Read( bytes, BitConverter.ToInt32( bytes, c + 0x3C ), BitConverter.ToUInt32( bytes, c + 0x38 ), 1, 8, 4, KeyCurve.Constant( 0 ) ),
				RadiusNear = Float( 0x5C, 1 ),
				RadiusFar = Float( 0x64, 1 ),
				WidthScale = Float( 0x6C, 1 ),
				VisibilityRadius = Float( 0x74, 0 ),
				ColourNear = Colour( 0x7C ),
				ColourFar = Colour( 0x84 ),
				PositionOffset = Float( 0x8C, 0 ),
				Saturation = Float( 0x94, 1 ),
				RotationScale = Float( 0x9C, 0 ),
				Intensity = Float( 0xA4, 0 ),
				IntensityDecay = Float( 0xAC, 1 ),
				RadiusDistanceNear = Float( 0xBC, 0 ),
				RadiusDistanceFar = Float( 0xC4, 100 ),
				ColourDistanceNear = Float( 0xCC, 0 ),
				ColourDistanceFar = Float( 0xD4, 100 ),
				ViewFadeScale = Float( 0xE4, 0 ),
				ViewFadeDecay = Float( 0xEC, 1 ),
				OpacityVisibilityDecay = Float( 0xF4, 1 ),
				RadiusVisibilityDecay = Float( 0xFC, 1 ),
				ViewFadeIntensity = bytes[c + 0x104] != 0,
				ViewFadeOpacity = bytes[c + 0x105] != 0,
				ViewFadeRadius = bytes[c + 0x106] != 0,
			} );
		}
		return coronas;
	}
}

// Effect meshes (glows, light cones, rings; their vertices in the .gefct_pc) come later.

/// <summary>
/// A filter of an effect: a force on the particles of the emitters it lists (Guerrilla's PDB: vfx_effect_template::filter,
/// laid out with 4-byte offsets: 0x40 bytes). +0x00 name, +0x04 type (0 gravity, 1 wind, 2 magnet, 3 turbulence, 4 vortex,
/// 5 orientor), +0x08 flags (1 per emitter in all 19), +0x0C class id, +0x10 parent, +0x14/+0x18 the emitters it acts on
/// (count, offset of u32s), +0x1C/+0x20 meshes, +0x24/+0x28 position keys, +0x2C/+0x30 rotation keys, +0x34 run-time,
/// +0x38/+0x3C its own data (size, offset): magnet force and radius keys, turbulence force and noise keys, wind force,
/// noise and angular velocity keys (with its variance), vortex scale keys (vectors), each a (count, offset) pair.
/// </summary>
public sealed class FilterSettings
{
	public const int Gravity = 0, Wind = 1, Magnet = 2, Turbulence = 3, Vortex = 4, Orientor = 5;

	public required string Name { get; init; }
	public required int Type { get; init; }
	public required int[] Affects { get; init; }
	public required KeyCurve Position { get; init; }
	public required KeyCurve Rotation { get; init; }
	public required KeyCurve Force { get; init; }
	public required KeyCurve Radius { get; init; }
	public required KeyCurve VortexScale { get; init; }

	public string TypeName => Type switch
	{
		Gravity => "gravity",
		Wind => "wind",
		Magnet => "magnet",
		Turbulence => "turbulence",
		Vortex => "vortex",
		Orientor => "orientor",
		_ => $"type {Type}",
	};

	public static IReadOnlyList<FilterSettings> ReadAll( byte[] bytes )
	{
		int count = BitConverter.ToInt32( bytes, 0x40 );
		uint list = BitConverter.ToUInt32( bytes, 0x44 );
		var filters = new List<FilterSettings>();
		for ( int i = 0; i < count && list != 0xFFFFFFFF && list + 0x40L * (i + 1) <= bytes.Length; i++ )
		{
			int f = (int)list + 0x40 * i;
			uint U( int at ) => at >= 0 && at + 4 <= bytes.Length ? BitConverter.ToUInt32( bytes, at ) : 0xFFFFFFFF;
			int type = (int)U( f + 0x04 );
			int dataSize = (int)U( f + 0x38 );
			uint data = U( f + 0x3C );
			// One of its own data's (count, offset) pairs.
			KeyCurve Own( int pair, int numbers, KeyCurve fallback ) =>
				data == 0xFFFFFFFF || pair * 8 + 8 > dataSize ? fallback
				: KeyCurve.Read( bytes, (int)U( (int)data + pair * 8 ), U( (int)data + pair * 8 + 4 ), numbers, 4 + 4 * numbers, 4, fallback );
			int affected = (int)U( f + 0x14 );
			uint affectedAt = U( f + 0x18 );
			uint nameAt = U( f );
			filters.Add( new FilterSettings
			{
				Name = nameAt < bytes.Length ? System.Text.Encoding.Latin1.GetString( bytes, (int)nameAt, Math.Max( 0, Array.IndexOf( bytes, (byte)0, (int)nameAt ) - (int)nameAt ) ) : "",
				Type = type,
				Affects = affected is > 0 and < 64 && affectedAt != 0xFFFFFFFF && affectedAt + 4L * affected <= bytes.Length
					? [.. Enumerable.Range( 0, affected ).Select( k => (int)U( (int)affectedAt + 4 * k ) )]
					: [],
				Position = KeyCurve.Read( bytes, (int)U( f + 0x24 ), U( f + 0x28 ), 3, 16, 4, KeyCurve.Constant( 0, 0, 0 ) ),
				Rotation = KeyCurve.Read( bytes, (int)U( f + 0x2C ), U( f + 0x30 ), 4, 20, 4, KeyCurve.Constant( 0, 0, 0, 1 ) ),
				Force = type == Vortex ? KeyCurve.Constant( 0 ) : Own( 0, 1, KeyCurve.Constant( 0 ) ),
				Radius = type == Magnet ? Own( 1, 1, KeyCurve.Constant( 0 ) ) : KeyCurve.Constant( 0 ),
				VortexScale = type == Vortex ? Own( 0, 3, KeyCurve.Constant( 0, 0, 0 ) ) : KeyCurve.Constant( 0, 0, 0 ),
			} );
		}
		return filters;
	}
}

/// <summary>
/// A light of an effect (0x94 bytes; the first 0x3C as Guerrilla's vfx_effect_template::light): +0x00 name, +0x04 type
/// (0 point: 509 of 598; 1 spot: 48; 2: 41, taken as a point), key curves (count, offset) +0x08 colour, +0x10 intensity,
/// +0x18 position, +0x20 forward (the spot's way), then +0x28 the spot's inner and +0x2C outer half-angle (radians), +0x30
/// the distance its light starts to fade and +0x34 where it is gone (metres). Intensities run 1 to 100.
/// </summary>
public sealed class LightSettings
{
	public required string Name { get; init; }
	public required int Type { get; init; }
	public required KeyCurve Colour { get; init; }
	public required KeyCurve Intensity { get; init; }
	public required KeyCurve Position { get; init; }
	public required KeyCurve Forward { get; init; }
	public required float Hotspot { get; init; }
	public required float Falloff { get; init; }
	public required float FadeStart { get; init; }
	public required float FadeEnd { get; init; }

	public bool Spot => Type == 1;

	public static IReadOnlyList<LightSettings> ReadAll( byte[] bytes )
	{
		int count = BitConverter.ToInt32( bytes, 0x38 );
		uint list = BitConverter.ToUInt32( bytes, 0x3C );
		var lights = new List<LightSettings>();
		for ( int i = 0; i < count && list != 0xFFFFFFFF && list + 0x94L * (i + 1) <= bytes.Length; i++ )
		{
			int l = (int)list + 0x94 * i;
			KeyCurve Curve( int at, int numbers, KeyCurve fallback ) =>
				KeyCurve.Read( bytes, BitConverter.ToInt32( bytes, l + at ), BitConverter.ToUInt32( bytes, l + at + 4 ), numbers, 4 + 4 * numbers, 4, fallback );
			uint nameAt = BitConverter.ToUInt32( bytes, l );
			lights.Add( new LightSettings
			{
				Name = nameAt < bytes.Length ? System.Text.Encoding.Latin1.GetString( bytes, (int)nameAt, Math.Max( 0, Array.IndexOf( bytes, (byte)0, (int)nameAt ) - (int)nameAt ) ) : "",
				Type = BitConverter.ToInt16( bytes, l + 0x04 ),
				Colour = Curve( 0x08, 3, KeyCurve.Constant( 1, 1, 1 ) ),
				Intensity = Curve( 0x10, 1, KeyCurve.Constant( 1 ) ),
				Position = Curve( 0x18, 3, KeyCurve.Constant( 0, 0, 0 ) ),
				Forward = Curve( 0x20, 3, KeyCurve.Constant( 0, -1, 0 ) ),
				Hotspot = BitConverter.ToSingle( bytes, l + 0x28 ),
				Falloff = BitConverter.ToSingle( bytes, l + 0x2C ),
				FadeStart = BitConverter.ToSingle( bytes, l + 0x30 ),
				FadeEnd = BitConverter.ToSingle( bytes, l + 0x34 ),
			} );
		}
		return lights;
	}

	/// <summary>How much of its light reaches a point (0 to 1) at a part of the effect's time (its keys spread evenly over it,
	/// <see cref="KeyCurve.Across"/>): full up to its fade start, gone at its fade end, and for a spot, full inside its inner
	/// angle and gone past its outer one.</summary>
	public float Reach( float part, Vec3 point )
	{
		Vec3 from = Position.VectorAcross( part );
		Vec3 to = point - from;
		float distance = to.Length();
		float reach = FadeEnd <= FadeStart ? (distance <= FadeEnd ? 1 : 0) : 1 - Math.Clamp( (distance - FadeStart) / (FadeEnd - FadeStart), 0, 1 );
		if ( reach <= 0 || !Spot || distance < 1e-4f ) return reach;
		Vec3 way = Forward.VectorAcross( part );
		if ( way.LengthSquared() < 1e-8f ) return reach;
		float angle = MathF.Acos( Math.Clamp( Vec3.Dot( Vec3.Normalize( way ), to / distance ), -1, 1 ) );
		float inner = Math.Max( 0, Hotspot ), outer = Math.Max( inner + 1e-3f, Falloff );
		return reach * (1 - Math.Clamp( (angle - inner) / (outer - inner), 0, 1 ));
	}
}
