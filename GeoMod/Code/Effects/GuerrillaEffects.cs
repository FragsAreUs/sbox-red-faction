using System.Text;

namespace GeoMod.Effects;

/// <summary>
/// Red Faction: Guerrilla's effects (.cefct_pc versions 21 to 26) written
/// as Armageddon's (version 36, read by <see cref="EffectFile"/>). Both are one block of parts and
/// their data, every reference an offset from the file's start. The file is rebuilt from pieces: a
/// piece starts wherever an offset points and runs to the next such place; the pieces still used are
/// copied, each from a multiple of 16 as in both games' files, and every offset set to where its piece
/// lands. An offset counts only where its list isn't empty (Guerrilla's empty lists often keep an
/// offset into other data) and isn't −1 or 0 (none to Guerrilla's loader); none is written −1. What
/// changes:
///   the header      version 36; the lists pointed at their new places
///   texture names   the effect's bitmaps' names renamed as asked
///   emitters        0x2D4 bytes each → a 0x40-byte head, a 0x2E8-byte data block and the particle
///                   material (inline in Guerrilla's, pointed to in Armageddon's, and 0x78 bytes longer
///                   there); see <see cref="Emitter"/>
///   lights          0x3C → 0x94: Guerrilla's first, the type numbered as Armageddon does, then
///                   Armageddon's commonest values and two key lists of its own (one key: 0 and 1)
///   meshes          not converted yet (effect meshes come later): none are written, their count is 0
///   coronas         the same, but for Guerrilla's loader's fixes below
///   expressions, filters, keys and the rest: as they are
/// Guerrilla's loader takes some values otherwise in older files, which Armageddon's (refusing anything
/// under 36) doesn't, so this does: under 23 no coronas; under
/// 26 each corona's position offset one key of 0 (and in 26 a single key of 1 made 0); under 22 the
/// emitters' self-illumination 1 and ambient and diffuse colours black (Armageddon keeps them after
/// the emitter's material; see <see cref="MaterialTail"/>).
/// </summary>
public static class GuerrillaEffects
{
	const uint None = 0xFFFFFFFF;
	const int GuerrillaEmitterSize = 0x2D4, EmitterHeadSize = 0x40, EmitterBlockSize = 0x2E8;
	const int GuerrillaLightSize = 0x3C, LightSize = 0x94, FilterSize = 0x40, CoronaSize = 0x108;

	/// <summary>The particle material's offsets (rl_particle_material_data, 0x30 bytes): each with where its count is and the count's size.</summary>
	static readonly (int At, int Count, int Size)[] MaterialOffsets = [(0x08, 0x06, 2), (0x10, 0x0C, 2), (0x14, 0x18, 2), (0x1C, 0x1A, 2), (0x20, 0x24, 2), (0x28, 0x26, 2)];
	static readonly (int At, int Count, int Size)[] CoronaOffsets =
		[(0x00, 0, 0), (0x38, 0x3C, 4), (0x48, 0x40, 4), .. Enumerable.Range( 0, 23 ).Select( k => (0x50 + k * 8, 0x4C + k * 8, 4) )];
	static readonly (int At, int Count, int Size)[] FilterOffsets = [(0x00, 0, 0), (0x18, 0x14, 4), (0x20, 0x1C, 4), (0x28, 0x24, 4), (0x30, 0x2C, 4), (0x3C, 0x38, 4)];
	static readonly (int At, int Count, int Size)[] LightOffsets = [(0x00, 0, 0), (0x0C, 0x08, 4), (0x14, 0x10, 4), (0x1C, 0x18, 4), (0x24, 0x20, 4)];

	/// <summary>
	/// The Armageddon effect for a Guerrilla one: its c-file, its g-file (always null for now: no meshes are
	/// converted) and the textures it uses by Guerrilla's names (without ".tga"). <paramref name="rename"/> gives each
	/// texture's name as the converted textures will be called; <paramref name="effectName"/>, if
	/// given, is the effect's own (without ".effectx"; as its file and its visual effect entry name it).
	/// </summary>
	public static (byte[] C, byte[]? G, IReadOnlyList<string> Textures) Convert( byte[] c, byte[]? g, Func<string, string> rename, string? effectName = null )
	{
		if ( c.Length < 0x50 || BitConverter.ToUInt32( c, 0 ) != EffectFile.Signature ) throw new InvalidDataException( "not an effect file" );
		int version = BitConverter.ToInt32( c, 4 );
		if ( version is < 21 or > 26 ) throw new NotSupportedException( $"a Guerrilla effect of version {version}" );
		int I( int at ) => BitConverter.ToInt32( c, at );
		uint U( int at ) => BitConverter.ToUInt32( c, at );
		var used = new List<string>();
		string Name( string texture )
		{
			string stem = texture.EndsWith( ".tga", StringComparison.OrdinalIgnoreCase ) ? texture[..^4] : texture;
			if ( !used.Contains( stem, StringComparer.OrdinalIgnoreCase ) ) used.Add( stem );
			return Renamed( texture, rename );
		}

		var source = new Source( c, version );
		var header = new Piece( c[..0x50] );
		BitConverter.TryWriteBytes( header.Bytes.AsSpan( 4 ), EffectFile.Version );
		var name = effectName != null ? new Piece( [.. Encoding.ASCII.GetBytes( effectName + ".effectx" ), 0] )
			: source.Field( 0x10 ) ?? throw new InvalidDataException( "the effect has no name" );
		header.Link( 0x10, name );
		void List( int countAt, int count, Piece? piece )
		{
			BitConverter.TryWriteBytes( header.Bytes.AsSpan( countAt ), count );
			header.Link( countAt + 4, count > 0 ? piece : null );
		}
		List( 0x08, Math.Max( I( 0x08 ), 0 ), source.Field( 0x0C ) );
		List( 0x40, Math.Max( I( 0x40 ), 0 ), source.Field( 0x44 ) );

		// The bitmaps (particle textures), renamed.
		int bitmapCount = Math.Max( I( 0x1C ), 0 );
		var bitmaps = new Piece( new byte[bitmapCount * 4] );
		for ( int k = 0; k < bitmapCount; k++ )
			bitmaps.Link( k * 4, new Piece( [.. Encoding.ASCII.GetBytes( Name( source.Text( U( (int)U( 0x20 ) + k * 4 ) ) ) ), 0] ) );
		List( 0x1C, bitmapCount, bitmaps );

		// Emitters.
		int emitterCount = Math.Max( I( 0x30 ), 0 );
		var heads = new Piece( new byte[emitterCount * EmitterHeadSize] );
		for ( int k = 0; k < emitterCount; k++ ) Emitter( source, (int)U( 0x34 ) + k * GuerrillaEmitterSize, heads, k * EmitterHeadSize );
		List( 0x30, emitterCount, heads );

		// Lights.
		int lightCount = Math.Max( I( 0x38 ), 0 );
		var lights = new Piece( new byte[lightCount * LightSize] );
		Piece? zeroKey = null, oneKey = null;
		for ( int k = 0; k < lightCount; k++ )
		{
			int from = (int)U( 0x3C ) + k * GuerrillaLightSize, to = k * LightSize;
			Array.Copy( c, from, lights.Bytes, to, GuerrillaLightSize );
			foreach ( var (o, _, _) in LightOffsets ) lights.Link( to + o, source.Field( from + o ) );
			// Guerrilla's type (+0x06): 1 a point light, 0 a spot (its loader); Armageddon's (+0x04): 0
			// for lights as Guerrilla's points, 1 for its spots (all with cone angles). Guerrilla's flags
			// (+0x04: 0, or 0xF00 in two lights) have no place.
			BitConverter.TryWriteBytes( lights.Bytes.AsSpan( to + 0x04 ), BitConverter.ToUInt16( c, from + 0x06 ) == 1 ? 0 : 1 );
			BitConverter.TryWriteBytes( lights.Bytes.AsSpan( to + 0x3C ), 1f );
			// The fall-off's power: Armageddon's lamp shader lights by (1 − the way from the reach's
			// start to its end)^power, Guerrilla's falls off in a straight line (sat((end − d) ÷ (end − start))).
			BitConverter.TryWriteBytes( lights.Bytes.AsSpan( to + 0x40 ), 1f );
			lights.Link( to + 0x4C, null );
			BitConverter.TryWriteBytes( lights.Bytes.AsSpan( to + 0x64 ), 1 );
			lights.Link( to + 0x68, zeroKey ??= Key( 0, 0 ) );
			BitConverter.TryWriteBytes( lights.Bytes.AsSpan( to + 0x6C ), 1 );
			lights.Link( to + 0x70, oneKey ??= Key( 0, 1 ) );
		}
		List( 0x38, lightCount, lights );

		// Coronas (none under version 23).
		int coronaCount = version < 23 ? 0 : Math.Max( I( 0x48 ), 0 );
		var coronas = new Piece( new byte[coronaCount * CoronaSize] );
		for ( int k = 0; k < coronaCount; k++ )
		{
			int from = (int)U( 0x4C ) + k * CoronaSize, to = k * CoronaSize;
			Array.Copy( c, from, coronas.Bytes, to, CoronaSize );
			// The position offset: its count at +0x8C, keys at +0x90 (a time and a value each).
			int keys = I( from + 0x8C );
			var keysAt = source.Field( from + 0x90 );
			bool oneKeyOfOne = keys == 1 && keysAt != null && BitConverter.ToSingle( keysAt.Bytes, 4 ) == 1;
			foreach ( var (o, _, _) in CoronaOffsets )
				if ( o != 0x90 || !(version < 26 || oneKeyOfOne) ) coronas.Link( to + o, source.Field( from + o ) );
			foreach ( var (o, _, _) in MaterialOffsets ) coronas.Link( to + 0x04 + o, source.Field( from + 0x04 + o ) );
			if ( version < 26 || oneKeyOfOne )
			{
				BitConverter.TryWriteBytes( coronas.Bytes.AsSpan( to + 0x8C ), 1 );
				coronas.Link( to + 0x90, Key( keysAt != null && keys > 0 ? BitConverter.ToSingle( keysAt.Bytes, 0 ) : 0, 0 ) );
			}
		}
		List( 0x48, coronaCount, coronas );

		// Meshes (and the g-file) come later: none are written, so the count is 0 and the list offset is -1.
		var meshes = new Piece( [] );
		List( 0x28, 0, meshes );

		byte[] file = Layout( header, name, null, out int end );
		BitConverter.TryWriteBytes( file.AsSpan( 0x24 ), end );  // no meshes: the file's end, as Armageddon's
		try { EffectFile.Read( file ); }  // every offset inside the file, every list fitting
		catch ( InvalidDataException x )
		{
			string Where( int at, string what ) => $"{what} {BitConverter.ToInt32( file, at - 4 )} at 0x{BitConverter.ToUInt32( file, at ):X}";
			throw new InvalidDataException( $"{x.Message} (a file of 0x{file.Length:X} bytes: {Where( 0x2C, "meshes" )}, {Where( 0x34, "emitters" )}, {Where( 0x3C, "lights" )}, {Where( 0x4C, "coronas" )})", x );
		}
		return (file, null, used);
	}

	/// <summary>
	/// One emitter: Guerrilla's (at <paramref name="e"/>) as Armageddon's head (in <paramref name="heads"/>
	/// at <paramref name="head"/>), data block and particle material. Head: +0x00 name, +0x04 a mesh
	/// particle's data (Armageddon's own; none), +0x08 the shape's class id, +0x0C..+0x0F half res,
	/// quarter res (made half res), always on top, soft, +0x10 parent index, +0x18 the block, +0x1C the material. The
	/// block as <see cref="BlockCopy"/> says, its 28 key curves (count, offset) from +0x200 (Guerrilla's
	/// 27 with the texture animation rate after speed), emit-node emitters (+0x1D8, +0x1DC), unique
	/// data (+0x2E0 size, +0x2E4 offset: the shape's; Armageddon's cylinder-or-plane 0xFAA8D302 has a
	/// third float, 0 in all of its own), and Armageddon's own values where Guerrilla has none.
	/// </summary>
	static void Emitter( Source source, int e, Piece heads, int head )
	{
		byte[] c = source.File;
		int I( int at ) => BitConverter.ToInt32( c, at );
		heads.Link( head + 0x00, source.Field( e ) );
		heads.Link( head + 0x04, null );
		Array.Copy( c, e + 0x38, heads.Bytes, head + 0x08, 4 );
		Array.Copy( c, e + 0x3E, heads.Bytes, head + 0x0C, 4 );
		// Armageddon's renderer has no quarter-res particle pass (Guerrilla's draws those at a quarter
		// and composites them onto the half-res one; none of Armageddon's own emitters sets it), so a
		// quarter-res emitter is drawn at half res, the nearest it has.
		if ( heads.Bytes[head + 0x0D] != 0 ) (heads.Bytes[head + 0x0C], heads.Bytes[head + 0x0D]) = (1, 0);
		Array.Copy( c, e + 0x2C8, heads.Bytes, head + 0x10, 4 );

		var material = new Piece( [.. c.AsSpan( e + 0x04, 0x30 ), .. MaterialTail( c, e )] );
		foreach ( var (o, _, _) in MaterialOffsets ) material.Link( o, source.Field( e + 0x04 + o ) );
		heads.Link( head + 0x1C, material );

		var block = new Piece( new byte[EmitterBlockSize] );
		var b = block.Bytes;
		foreach ( var (to, from, size) in BlockCopy ) Array.Copy( c, e + from, b, to, size );
		float[] scale = ColourScale( c, e );
		void Scaled( byte[] bytes, int at )
		{
			for ( int k = 0; k < 3; k++ )
				BitConverter.TryWriteBytes( bytes.AsSpan( at + k * 4 ), BitConverter.ToSingle( bytes, at + k * 4 ) * scale[k] );
		}
		foreach ( int at in KeyColours ) Scaled( b, at );
		Scaled( material.Bytes, 0x44 );  // the ambient colour
		Scaled( material.Bytes, 0x50 );  // and the diffuse
		b[0x02] = (byte)(I( e + 0x188 ) switch { 5 => 6, 6 => 5, var t => t });  // particle type: Guerrilla's nodes 5 and radial 6 swapped
		b[0x10] = (byte)Math.Clamp( I( e + 0x184 ), 0, 255 );                       // tails
																					// Guerrilla's loader turns on every emitter's size and colour variances (its files have no
																					// flag for them); Armageddon reads them from +0x20 and +0x22 (both 0 in its own files).
		b[0x20] = 1;  // use_size_variance
		b[0x22] = 1;  // use_color_variance
		foreach ( var (at, value) in Fixed ) BitConverter.TryWriteBytes( b.AsSpan( at ), value );
		for ( int k = 0; k < 5; k++ )
		{
			BitConverter.TryWriteBytes( b.AsSpan( 0xE4 + k * 24 + 0x08 ), 0.33f );
			BitConverter.TryWriteBytes( b.AsSpan( 0xE4 + k * 24 + 0x10 ), 0.66f );
		}
		for ( int k = 0; k < 28; k++ )
		{
			int from = k < 7 ? 0x1EC + k * 8 : k == 7 ? 0x160 : 0x1EC + (k - 1) * 8;
			Array.Copy( c, e + from, b, 0x200 + k * 8, 4 );
			block.Link( 0x204 + k * 8, source.Field( e + from + 4 ) );
		}
		block.Link( 0x1DC, source.Field( e + 0x180 ) );
		int uniqueSize = Math.Max( I( e + 0x2CC ), 0 ), extra = BitConverter.ToUInt32( c, e + 0x38 ) == 0xFAA8D302 ? 4 : 0;
		BitConverter.TryWriteBytes( b.AsSpan( 0x2E0 ), uniqueSize + extra );
		var unique = source.Field( e + 0x2D0 );
		block.Link( 0x2E4, extra == 0 ? unique : new Piece( [.. unique?.Bytes.AsSpan( 0, uniqueSize ).ToArray() ?? new byte[uniqueSize], .. new byte[extra]] ) );
		heads.Link( head + 0x18, block );
	}

	/// <summary>Guerrilla's tint on every particle: its scene renderer draws them with (1.6, 1.6, 1.6, 1) (render_scene_part2, into Tint_color).</summary>
	const float ParticleTint = 1.6f;

	/// <summary>The emitter block's key colours and their variances (rgba each), in Armageddon's layout.</summary>
	static readonly int[] KeyColours = [0x54, 0x64, 0x78, 0x8C, 0x9C, 0xAC, 0xBC, 0xCC];

	/// <summary>
	/// How much brighter Guerrilla draws an emitter's particles than its colours say, per channel.
	/// Guerrilla multiplies each particle's colour (its key colour plus the material's ambient and
	/// diffuse, then the texture) by its emitter's own colour-correction matrix (a 3 × 3 at the file
	/// offset in +0x15C, 0 or −1 for none; vfx_effect_template::init sets it on the emitter's
	/// renderable, rl_particle_renderer::render hands it to the shader each draw), and by the tint its
	/// renderer passes for particles (<see cref="ParticleTint"/>). Armageddon's particle shader takes one
	/// matrix for the whole frame and its renderer no tint, so the converter bakes both into the colours
	/// they multiply: the matrix's diagonal (the rest of it is small in all of Guerrilla's: a uniform
	/// scale in most, mostly 2 to 6, up to 21 on a barrel's flash) times the tint. Without it four in ten
	/// of Guerrilla's emitters drew 2 to 20 times too dark (dull sparks, brown-black debris).
	/// </summary>
	static float[] ColourScale( byte[] c, int e )
	{
		uint at = BitConverter.ToUInt32( c, e + 0x15C );
		float[] scale = [ParticleTint, ParticleTint, ParticleTint];
		if ( at != 0 && at != uint.MaxValue && at + 36 <= c.Length )
			for ( int k = 0; k < 3; k++ ) scale[k] *= BitConverter.ToSingle( c, (int)at + k * 16 );  // its 1st, 5th and 9th entries
		return scale;
	}

	/// <summary>The emitter block's values copied from Guerrilla's emitter: (Armageddon's block offset, Guerrilla's offset, size).</summary>
	static readonly (int To, int From, int Size)[] BlockCopy =
	[
		(0x00, 0x3C, 1),   // is_iterative
		(0x04, 0x44, 4),   // iterations per second
		(0x08, 0x16C, 4),  // weight start
		(0x0C, 0x170, 4),  // weight end
		(0x12, 0x168, 1),  // rotation_enabled
		(0x13, 0x1B4, 1),  // is_random_start_rotation
		(0x14, 0x19E, 1),  // use_length
		(0x15, 0x19D, 1),  // use_length_mid_value
		(0x16, 0x4B, 1),   // local_space_emission
		(0x17, 0x4A, 1),   // inherit_velocity
		(0x18, 0x19C, 1),  // use_size_mid_value
		(0x19, 0x84, 1),   // use_color_mid_value
		(0x1A, 0x86, 1),   // use_color_saturation_value
		(0x1B, 0x138, 1),  // use_additive_key_value
		(0x1C, 0x3D, 1),   // is_reverse_render
		(0x1D, 0x4C, 1),   // acceleration_enabled
		(0x1E, 0x68, 1),   // acceleration_variance_enabled
		(0x1F, 0x19F, 1),  // use_lifetime_variance
		(0x23, 0x85, 1),   // is_color_variance_by_value
		(0x24, 0x50, 12),  // acceleration start
		(0x30, 0x6C, 12),  // acceleration start variance
		(0x3C, 0x5C, 12),  // acceleration end
		(0x48, 0x78, 12),  // acceleration end variance
		(0x54, 0x88, 16),  // colour start
		(0x64, 0xC8, 16),  // colour mid A
		(0x74, 0xE8, 4),   // colour mid A offset
		(0x78, 0xEC, 16),  // colour mid B
		(0x88, 0x10C, 4),  // colour mid B offset
		(0x8C, 0xA8, 16),  // colour end
		(0x9C, 0x98, 16),  // colour start variance
		(0xAC, 0xD8, 16),  // colour mid A variance
		(0xBC, 0xFC, 16),  // colour mid B variance
		(0xCC, 0xB8, 16),  // colour end variance
		(0xDC, 0x110, 4),  // alpha mid A offset
		(0xE0, 0x114, 4),  // alpha mid B offset
		(0x160, 0x118, 4), // saturation start
		(0x164, 0x128, 4), // saturation mid A
		(0x16C, 0x130, 4), // saturation mid B
		(0x174, 0x120, 4), // saturation end
		(0x178, 0x11C, 4), // saturation start variance
		(0x17C, 0x12C, 4), // saturation mid A variance
		(0x180, 0x134, 4), // saturation mid B variance
		(0x184, 0x124, 4), // saturation end variance
		(0x188, 0x13C, 4), // additive start
		(0x18C, 0x14C, 4), // additive mid A
		(0x194, 0x154, 4), // additive mid B
		(0x19C, 0x144, 4), // additive end
		(0x1A0, 0x140, 4), // additive start variance
		(0x1A4, 0x150, 4), // additive mid A variance
		(0x1A8, 0x158, 4), // additive mid B variance
		(0x1AC, 0x148, 4), // additive end variance
		(0x1B0, 0x174, 4), // density
		(0x1B4, 0x178, 4), // density variance
		(0x1B8, 0x190, 4), // yaw variance
		(0x1BC, 0x194, 4), // pitch variance
		(0x1C0, 0x1A8, 4), // speed variance
		(0x1C4, 0x1AC, 4), // angular speed start variance
		(0x1C8, 0x1B0, 4), // angular speed end variance
		(0x1CC, 0x1A0, 4), // lifetime
		(0x1D0, 0x1A4, 4), // lifetime variance
		(0x1D4, 0x198, 4), // max particles
		(0x1D8, 0x17C, 4), // emit-node emitters' count
		(0x1FC, 0x1C0, 4), // LOD emission distance
	];

	/// <summary>
	/// Armageddon's values where Guerrilla has none: the saturation and additive keys' mid offsets (0.25
	/// and 0.75, Guerrilla's fixed ones), +0x15C and +0x1F0 (1, as in nearly all of its own); and its own
	/// five keyed groups from +0xE4 (start, mid A, mid A offset, mid B, mid B offset, end: 0 0 0.33 0 0.66
	/// 0, written in <see cref="Emitter"/>).
	/// </summary>
	static readonly (int At, float Value)[] Fixed = [(0x168, 0.25f), (0x170, 0.75f), (0x190, 0.25f), (0x198, 0.75f), (0x15C, 1f), (0x1F0, 1f)];

	/// <summary>
	/// The 0x78 bytes that follow an emitter's material in Armageddon's files (its materials lie 0xA8
	/// apart; the game reads them as part of the material), from Guerrilla's emitter at <paramref name="e"/>,
	/// which keeps the same values (equal in nearly all the emitters both games have): +0x38 and +0x3C
	/// (Guerrilla's +0x1B8, +0x1BC; −1 for none), +0x40 the self-illumination (+0x1C4), the ambient and
	/// diffuse colours at +0x44 and +0x50 (+0x1C8, +0x1D4), +0x5C and +0x60 (+0x1E0, +0x1E4; the latter
	/// new in version 25, 0.8 in Armageddon's ports of older ones). Under version 22 Guerrilla's loader
	/// takes the self-illumination as 1 and the colours as black. +0x30 a count and +0x34 the offset of
	/// a list of Armageddon's own: none (0, as in most of its own); then zeros. Without these the game
	/// took the texture list after Guerrilla's 0x30 bytes for them, and turned a texture's handle into
	/// a pointer as an offset.
	/// </summary>
	static byte[] MaterialTail( byte[] c, int e )
	{
		var tail = new byte[0x78];
		int version = BitConverter.ToInt32( c, 4 );
		void Copy( int at, int from, int size ) => Array.Copy( c, e + from, tail, at - 0x30, size );
		Copy( 0x38, 0x1B8, 8 );
		if ( version < 22 ) BitConverter.TryWriteBytes( tail.AsSpan( 0x40 - 0x30 ), 1f );
		else Copy( 0x40, 0x1C4, 0x1C );  // the self-illumination, ambient and diffuse colours
		Copy( 0x5C, 0x1E0, 4 );
		if ( version < 25 ) BitConverter.TryWriteBytes( tail.AsSpan( 0x60 - 0x30 ), 0.8f );
		else Copy( 0x60, 0x1E4, 4 );
		return tail;
	}

	/// <summary>A key list of one float key: its time and value.</summary>
	static Piece Key( float time, float value ) => new( [.. BitConverter.GetBytes( time ), .. BitConverter.GetBytes( value )] );

	/// <summary>A texture's name renamed (a ".tga" kept on it).</summary>
	static string Renamed( string texture, Func<string, string> rename ) =>
		texture.EndsWith( ".tga", StringComparison.OrdinalIgnoreCase ) ? rename( texture[..^4] ) + ".tga" : rename( texture );

	/// <summary>
	/// The file: the header at 0, the name after it, then every piece reachable from them, each the first
	/// time it is met (parts before their data) and from a multiple of 16; <paramref name="last"/> (the
	/// meshes' name list) at the end. <paramref name="end"/> is the file's length.
	/// </summary>
	static byte[] Layout( Piece header, Piece name, Piece? last, out int end )
	{
		var order = new List<Piece>();
		int at = 0;
		void Place( Piece p )
		{
			at = (at + 15) / 16 * 16;
			p.Place = at;
			at += p.Bytes.Length;
			order.Add( p );
		}
		Place( header );
		Place( name );
		var stack = new Stack<(Piece Piece, int Next)>();
		stack.Push( (header, 0) );
		while ( stack.Count > 0 )
		{
			var (piece, next) = stack.Pop();
			if ( next >= piece.Links.Count ) continue;
			stack.Push( (piece, next + 1) );
			var to = piece.Links[next].To;
			if ( to.Place >= 0 || to == last ) continue;
			Place( to );
			stack.Push( (to, 0) );
		}
		if ( last != null ) Place( last );
		end = at;
		var file = new byte[end];
		foreach ( var p in order )
		{
			p.Bytes.CopyTo( file, p.Place );
			foreach ( var (link, to) in p.Links ) BitConverter.TryWriteBytes( file.AsSpan( p.Place + link ), (uint)to.Place );
		}
		return file;
	}

	/// <summary>Part of the new file: its bytes, the offsets in it to other pieces, and where it lands.</summary>
	sealed class Piece( byte[] bytes )
	{
		public readonly byte[] Bytes = bytes;
		public readonly List<(int At, Piece To)> Links = [];
		public int Place = -1;

		/// <summary>An offset at <paramref name="at"/> to another piece, or none (−1).</summary>
		public void Link( int at, Piece? to )
		{
			Links.RemoveAll( l => l.At == at );
			if ( to == null ) BitConverter.TryWriteBytes( Bytes.AsSpan( at ), None );
			else Links.Add( (at, to) );
		}
	}

	/// <summary>
	/// The Guerrilla file cut into pieces: every offset in it that counts (as version 26's parts lay
	/// them out, which all of 21 to 26 share), and a piece starting at each place one points to.
	/// </summary>
	sealed class Source
	{
		public readonly byte[] File;
		readonly int[] starts;
		readonly int[] fields;   // every offset field, counting or not
		readonly HashSet<int> live;
		readonly Dictionary<int, Piece> pieces = [];

		public Source( byte[] file, int version )
		{
			File = file;
			var list = new List<int>();
			var all = new List<int>();
			uint U( int at ) => BitConverter.ToUInt32( file, at );
			int I( int at ) => BitConverter.ToInt32( file, at );
			// An offset field; it counts when its list isn't empty (where it has a count) and it isn't none.
			void Add( int at, int countAt = 0, int countSize = 0 )
			{
				all.Add( at );
				int count = countSize switch { 0 => 1, 1 => file[countAt], 2 => BitConverter.ToUInt16( file, countAt ), _ => I( countAt ) };
				if ( count > 0 && U( at ) is var v && v != None && v != 0 )
				{
					if ( v > file.Length ) throw new InvalidDataException( $"the offset at 0x{at:X} points past the file's end" );
					list.Add( at );
				}
			}
			void AddAll( int element, (int At, int Count, int Size)[] offsets )
			{
				foreach ( var (at, count, size) in offsets ) Add( element + at, element + count, size );
			}
			void Each( int countAt, int size, Action<int> element )
			{
				int count = I( countAt );
				uint at = U( countAt + 4 );
				if ( count <= 0 || at == None || at == 0 ) return;
				if ( at + (long)count * size > file.Length ) throw new InvalidDataException( $"a list at 0x{at:X} runs past the file's end" );
				for ( int k = 0; k < count; k++ ) element( (int)at + k * size );
			}
			void Material( int m )
			{
				AddAll( m, MaterialOffsets );
				int constants = BitConverter.ToUInt16( file, m + 0x0C );
				uint at = U( m + 0x10 );
				if ( constants > 0 && at != None && at != 0 && at + (long)constants * 32 <= file.Length )
					for ( int k = 0; k < constants; k++ ) Add( (int)at + k * 32 + 0x18, (int)at + k * 32 + 0x1C, 1 );
			}
			Add( 0x10 );
			foreach ( int at in new[] { 0x0C, 0x20, 0x2C, 0x34, 0x3C, 0x44, 0x4C } ) Add( at, at - 4, 4 );
			Each( 0x08, 0x14, x =>
			{
				Add( x + 0x10, x + 0x0C, 4 );
				int count = I( x + 0x0C );
				uint at = U( x + 0x10 );
				if ( count > 0 && at != None && at != 0 ) for ( int k = 0; k < count; k++ ) Add( (int)at + k * 0x0C + 0x08 );
			} );
			Each( 0x1C, 4, x => Add( x ) );
			Each( 0x30, GuerrillaEmitterSize, x =>
			{
				Add( x + 0x00 );
				Add( x + 0x164, x + 0x160, 4 );
				Add( x + 0x180, x + 0x17C, 4 );
				for ( int k = 0; k < 27; k++ ) Add( x + 0x1F0 + k * 8, x + 0x1EC + k * 8, 4 );
				Add( x + 0x2D0, x + 0x2CC, 4 );
				Material( x + 0x04 );
			} );
			Each( 0x38, GuerrillaLightSize, x => AddAll( x, LightOffsets ) );
			Each( 0x40, FilterSize, x => AddAll( x, FilterOffsets ) );
			if ( version >= 23 ) Each( 0x48, CoronaSize, x => { AddAll( x, CoronaOffsets ); Material( x + 0x04 ); } );
			live = [.. list];
			fields = [.. all.Distinct().Order()];
			var startSet = new SortedSet<int> { file.Length };
			foreach ( int f in live ) startSet.Add( (int)U( f ) );
			starts = [.. startSet];
		}

		/// <summary>The piece the offset at <paramref name="at"/> points to, or null where it doesn't count.</summary>
		public Piece? Field( int at ) => live.Contains( at ) ? At( BitConverter.ToUInt32( File, at ) ) : null;

		/// <summary>The piece starting at <paramref name="offset"/>, its own offsets linked in turn (those that don't count made −1).</summary>
		Piece At( uint offset )
		{
			if ( pieces.TryGetValue( (int)offset, out var piece ) ) return piece;
			int start = (int)offset, index = Array.BinarySearch( starts, start );
			if ( index < 0 || index + 1 >= starts.Length ) throw new InvalidDataException( $"no piece starts at 0x{offset:X}" );
			int end = starts[index + 1];
			piece = new Piece( File[start..end] );
			pieces[start] = piece;
			int f = Array.BinarySearch( fields, start );
			for ( f = f < 0 ? ~f : f; f < fields.Length && fields[f] < end; f++ )
				piece.Link( fields[f] - start, Field( fields[f] ) );
			return piece;
		}

		/// <summary>The text an offset points to.</summary>
		public string Text( uint offset )
		{
			int end = Array.IndexOf( File, (byte)0, (int)offset );
			return Encoding.ASCII.GetString( File, (int)offset, (end < 0 ? File.Length : end) - (int)offset );
		}
	}
}
