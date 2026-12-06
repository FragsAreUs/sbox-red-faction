using GeoMod.Formats;
using System.Globalization;

namespace GeoMod.Guerrilla;

/// <summary>
/// One of Guerrilla's effects (.cefct_pc, "71BW", versions 21 to 26; Armageddon's are version 36, see <see cref="ReadArmageddon"/>; its meshes' vertices and indices in the .gefct_pc), read for what it
/// is made of. The file is one block the game loads whole: every reference is an offset from its start (−1 or 0 for none). The header:
/// +0x04 version, +0x08 expressions (count, offset), +0x10 the name's offset ("&lt;name&gt;.effectx"), +0x14 duration, +0x18 radius,
/// +0x1C bitmaps (count, offset of a list of the textures' names' offsets), +0x24 the meshes' texture names, +0x28 meshes (0x78 bytes each),
/// +0x30 emitters (0x2D4), +0x38 lights (0x3C), +0x40 filters (0x40), +0x48 coronas (0x108, from version 23). An emitter: +0x00 its name,
/// +0x04 its particle material (0x30 bytes: +0x00 the shader's hash, +0x06 the textures' count, +0x08 their list, 12 bytes each: a
/// sampler's hash, the effect's bitmap number, a slot), +0x38 the shape's class id, +0x3E half res, quarter res, on top, soft,
/// +0x184 tails, +0x188 the particle type, +0x198 most particles, +0x1A0 lifetime and its variance, +0x2C8 its parent. A light: +0x00
/// its name, +0x06 1 for a point light, else a spot. A mesh: +0x00 its name, +0x04 its type, +0x28 its mesh block (+0x0C the size of its
/// part of the g-file), +0x34 its materials' count. Layouts from RFA-Mod's editor (GuerrillaEffects, which writes them as Armageddon's). Re-Mars-tered's
/// (all version 26) have 8-byte offsets, and the parts grow to match: see <see cref="s_remastered"/>.
/// </summary>
public sealed class Effect
{
	public const uint Signature = 0x57423137; // "71BW"
	const int MeshSize = 0x78, EmitterSize = 0x2D4, LightSize = 0x3C, FilterSize = 0x40, CoronaSize = 0x108;

	public sealed record Emitter( string Name, string Shape, int Type, int Most, float Lifetime, float LifetimeVariance, string Flags, int Parent, uint Shader, List<int> Bitmaps );
	public sealed record Light( string Name, bool Point );
	public sealed record Mesh( string Name, int Type, int Materials, int GSize );

	public int Version { get; private set; }
	public string Name { get; private set; } = "";
	public float Duration { get; private set; }
	public float Radius { get; private set; }
	public int Expressions { get; private set; }
	public List<string> Bitmaps { get; } = new();
	public List<Emitter> Emitters { get; } = new();
	public List<Light> Lights { get; } = new();
	public List<string> Filters { get; } = new();
	public List<string> Coronas { get; } = new();
	public List<Mesh> Meshes { get; } = new();

	/// <summary>The bytes of the g-file its meshes need, in their parts (each from a multiple of 16).</summary>
	public int GSize => Meshes.Aggregate( 0, ( at, x ) => Bytes.Align( at, 16 ) + x.GSize );

	/// <summary>Where things are in one of the two layouts: Guerrilla's (4-byte offsets) and Re-Mars-tered's (8-byte, all its effects version 26).</summary>
	sealed record Layout( int Pointer, int Expressions, int Name, int Duration, int Bitmaps, int Meshes, int Emitters, int Lights, int Filters, int Coronas,
		int MeshSize, int EmitterSize, int LightSize, int FilterSize, int CoronaSize,
		int Material, int Shape, int Flags, int Tails, int Type, int Most, int Lifetime, int Parent, int LightType, int MeshType, int MeshBlock, int MeshMaterials );

	static readonly Layout s_guerrilla = new( 4, 0x08, 0x10, 0x14, 0x1C, 0x28, 0x30, 0x38, 0x40, 0x48, MeshSize, EmitterSize, LightSize, FilterSize, CoronaSize,
		0x04, 0x38, 0x3E, 0x184, 0x188, 0x198, 0x1A0, 0x2C8, 0x06, 0x04, 0x28, 0x34 );

	/// <summary>Re-Mars-tered's: every offset 8 bytes, a count before one 8 bytes too; its places found by matching Guerrilla's version-26 effects field by field.</summary>
	static readonly Layout s_remastered = new( 8, 0x08, 0x18, 0x20, 0x28, 0x40, 0x50, 0x60, 0x70, 0x80, 0xB0, 0x3C8, 0x60, 0x70, 0x1D8,
		0x08, 0x3C, 0x42, 0x198, 0x19C, 0x1AC, 0x1B4, 0x3B8, 0x0A, 0x08, 0x50, 0x60 );

	/// <summary>Whether an effect is Re-Mars-tered's: its name follows a header of 0x90 bytes, not 0x50.</summary>
	public static bool IsWide( byte[] c ) => Bytes.I32( c, 0x10 ) != 0x50 && Bytes.I32( c, 0x18 ) == 0x90 && Bytes.I32( c, 0x1C ) == 0;

	public static Effect Read( byte[] c )
	{
		if ( c.Length < 0x90 || Bytes.U32( c, 0 ) != Signature ) throw new InvalidDataException( "not an effect" );
		var effect = new Effect { Version = Bytes.I32( c, 4 ) };
		if ( effect.Version == 36 ) return ReadArmageddon( c, effect );
		if ( effect.Version is < 21 or > 26 ) throw new InvalidDataException( $"an effect of version {effect.Version}" );
		var l = IsWide( c ) ? s_remastered : s_guerrilla;
		long Offset( int at ) => l.Pointer == 8 ? BitConverter.ToInt64( c, at ) : Bytes.U32( c, at );
		string Text( int at )
		{
			long offset = Offset( at );
			return offset is 0 or 0xFFFFFFFF or -1 ? "" : offset < 0 || offset >= c.Length ? throw new InvalidDataException( $"a name past the end at 0x{at:X}" ) : Bytes.Name( c, (int)offset, 256 );
		}
		// A list's places, each inside the file
		IEnumerable<int> List( int countAt, int size )
		{
			int count = Bytes.I32( c, countAt );
			if ( count <= 0 ) yield break;
			long at = Offset( countAt + l.Pointer );
			if ( count > 4096 || at < 0 || at + (long)count * size > c.Length ) throw new InvalidDataException( $"the list at 0x{countAt:X} ({count}) runs past the end" );
			for ( int k = 0; k < count; k++ ) yield return (int)at + k * size;
		}

		effect.Name = Text( l.Name );
		if ( effect.Name.EndsWith( ".effectx", StringComparison.OrdinalIgnoreCase ) ) effect.Name = effect.Name[..^8];
		effect.Duration = Bytes.F32( c, l.Duration );
		effect.Radius = Bytes.F32( c, l.Duration + 4 );
		effect.Expressions = Math.Max( 0, Bytes.I32( c, l.Expressions ) );
		foreach ( int at in List( l.Bitmaps, l.Pointer ) ) effect.Bitmaps.Add( Text( at ) );
		foreach ( int e in List( l.Emitters, l.EmitterSize ) )
		{
			var bitmaps = new List<int>();
			int m = e + l.Material, count = Bytes.U16( c, m + 0x06 );
			long list = Offset( m + 0x08 );
			for ( int k = 0; k < count && list is not (0 or 0xFFFFFFFF or -1) && list > 0 && list + 12L * (k + 1) <= c.Length; k++ ) bitmaps.Add( Bytes.I32( c, (int)list + k * 12 + 4 ) );
			string flags = string.Join( ' ', new[] { "half", "quarter", "top", "soft" }.Where( ( _, k ) => c[e + l.Flags + k] != 0 ) );
			effect.Emitters.Add( new Emitter( Text( e ), ShapeOf( Bytes.U32( c, e + l.Shape ) ), Bytes.I32( c, e + l.Type ), Bytes.I32( c, e + l.Most ), Bytes.F32( c, e + l.Lifetime ),
				Bytes.F32( c, e + l.Lifetime + 4 ), flags, Bytes.I32( c, e + l.Parent ), Bytes.U32( c, m ), bitmaps ) );
		}
		foreach ( int at in List( l.Lights, l.LightSize ) ) effect.Lights.Add( new Light( Text( at ), Bytes.U16( c, at + l.LightType ) == 1 ) );
		foreach ( int at in List( l.Filters, l.FilterSize ) ) effect.Filters.Add( Text( at ) );
		if ( effect.Version >= 23 ) foreach ( int at in List( l.Coronas, l.CoronaSize ) ) effect.Coronas.Add( Text( at ) );
		foreach ( int at in List( l.Meshes, l.MeshSize ) )
		{
			long block = Offset( at + l.MeshBlock );
			if ( block < 0 || block + 0x10L > c.Length ) throw new InvalidDataException( "a mesh's block past the end" );
			effect.Meshes.Add( new Mesh( Text( at ), Bytes.I32( c, at + l.MeshType ), Bytes.I32( c, at + l.MeshMaterials ), Bytes.I32( c, (int)block + 0x0C ) ) );
		}
		return effect;
	}

	/// <summary>
	/// Armageddon's (version 36): the same header, but an emitter is a 0x40-byte head (+0x00 name, +0x08 the shape's class id, +0x0C half res,
	/// quarter res, on top, soft, +0x10 its parent, +0x18 its data block, +0x1C its particle material) with a 0x2E8-byte block (+0x02 the
	/// particle type, its nodes 6 and radial 5 the other way round from Guerrilla's, +0x1CC lifetime and its variance, +0x1D4 most particles);
	/// lights 0x94 (+0x04 0 for a point light, 1 for a spot), meshes 0x80 (+0x04 type, +0x30 its mesh block, +0x3C its materials' count),
	/// filters 0x40, coronas 0x108. From RFA-Mod's editor (EffectFile, EffectSummary).
	/// </summary>
	static Effect ReadArmageddon( byte[] c, Effect effect )
	{
		string Text( int at )
		{
			uint offset = Bytes.U32( c, at );
			return offset is 0 or 0xFFFFFFFF ? "" : offset >= c.Length ? throw new InvalidDataException( $"a name past the end at 0x{at:X}" ) : Bytes.Name( c, (int)offset, 256 );
		}
		IEnumerable<int> List( int countAt, int size )
		{
			int count = Bytes.I32( c, countAt );
			if ( count <= 0 ) yield break;
			uint at = Bytes.U32( c, countAt + 4 );
			if ( count > 4096 || at + (long)count * size > c.Length ) throw new InvalidDataException( $"the list at 0x{countAt:X} ({count}) runs past the end" );
			for ( int k = 0; k < count; k++ ) yield return (int)at + k * size;
		}
		bool Inside( uint at, int size ) => at != 0xFFFFFFFF && at + (long)size <= c.Length;

		effect.Name = Text( 0x10 );
		if ( effect.Name.EndsWith( ".effectx", StringComparison.OrdinalIgnoreCase ) ) effect.Name = effect.Name[..^8];
		effect.Duration = Bytes.F32( c, 0x14 );
		effect.Radius = Bytes.F32( c, 0x18 );
		effect.Expressions = Math.Max( 0, Bytes.I32( c, 0x08 ) );
		foreach ( int at in List( 0x1C, 4 ) ) effect.Bitmaps.Add( Text( at ) );
		foreach ( int e in List( 0x30, 0x40 ) )
		{
			uint block = Bytes.U32( c, e + 0x18 ), material = Bytes.U32( c, e + 0x1C );
			bool hasBlock = Inside( block, 0x2E8 );
			int b = (int)block;
			int type = hasBlock ? c[b + 0x02] switch { 5 => 6, 6 => 5, var t => t } : -1;
			var bitmaps = new List<int>();
			uint shader = 0;
			if ( Inside( material, 0x30 ) )
			{
				int m = (int)material, count = Bytes.U16( c, m + 0x06 );
				uint list = Bytes.U32( c, m + 0x08 );
				shader = Bytes.U32( c, m );
				for ( int k = 0; k < count && Inside( list, 12 * (k + 1) ); k++ ) bitmaps.Add( Bytes.I32( c, (int)list + k * 12 + 4 ) );
			}
			string flags = string.Join( ' ', new[] { "half", "quarter", "top", "soft" }.Where( ( _, k ) => c[e + 0x0C + k] != 0 ) );
			effect.Emitters.Add( new Emitter( Text( e ), ShapeOf( Bytes.U32( c, e + 0x08 ) ), type, hasBlock ? Bytes.I32( c, b + 0x1D4 ) : 0, hasBlock ? Bytes.F32( c, b + 0x1CC ) : 0,
				hasBlock ? Bytes.F32( c, b + 0x1D0 ) : 0, flags, Bytes.I32( c, e + 0x10 ), shader, bitmaps ) );
		}
		foreach ( int at in List( 0x38, 0x94 ) ) effect.Lights.Add( new Light( Text( at ), Bytes.I16( c, at + 0x04 ) == 0 ) );
		foreach ( int at in List( 0x40, 0x40 ) ) effect.Filters.Add( Text( at ) );
		foreach ( int at in List( 0x48, 0x108 ) ) effect.Coronas.Add( Text( at ) );
		foreach ( int at in List( 0x28, 0x80 ) )
		{
			uint block = Bytes.U32( c, at + 0x30 );
			if ( !Inside( block, 0x10 ) ) throw new InvalidDataException( "a mesh's block past the end" );
			effect.Meshes.Add( new Mesh( Text( at ), Bytes.I32( c, at + 0x04 ), Bytes.I32( c, at + 0x3C ), Bytes.I32( c, (int)block + 0x0C ) ) );
		}
		return effect;
	}

	/// <summary>Where an emitter sends its particles from, by its class id.</summary>
	public static string ShapeOf( uint id ) => id switch
	{
		0xEC276F11 => "point",
		0x1D815E4A => "sphere",
		0xB3269ACC => "box",
		0xFAA8D302 => "cylinder",
		0xA1CC7F44 => "plane",
		_ => id.ToString( "X8" ),
	};

	/// <summary>How a particle is drawn, by Guerrilla's type (its nodes 5 and radial 6 are Armageddon's other way round).</summary>
	public static string TypeOf( int type ) => type switch
	{
		0 => "billboard",
		1 => "point sprite",
		2 => "ribbon",
		3 => "point",
		4 => "line",
		5 => "node trail",
		6 => "radial",
		7 => "drop",
		8 => "oriented",
		9 => "corona",
		10 => "mesh",
		_ => $"type {type}",
	};

	static string F( float x ) => x.ToString( "0.###", CultureInfo.InvariantCulture );

	/// <summary>The effect as lines: what it is, then a line for each part, tabs between.</summary>
	public string Listing()
	{
		var lines = new List<string>
		{
			string.Join( '\t', "effect", Name, $"version {Version}", $"lasts {F( Duration )} s", $"radius {F( Radius )} m", $"{Expressions} expressions" ),
		};
		for ( int k = 0; k < Bitmaps.Count; k++ ) lines.Add( string.Join( '\t', "bitmap", k, Bitmaps[k] ) );
		foreach ( var x in Emitters )
			lines.Add( string.Join( '\t', "emitter", x.Name, x.Shape, TypeOf( x.Type ), $"up to {x.Most}", $"lives {F( x.Lifetime )} ± {F( x.LifetimeVariance )} s", x.Flags, $"parent {x.Parent}",
				$"shader {x.Shader:X8}", "bitmaps " + string.Join( ',', x.Bitmaps ) ) );
		foreach ( var x in Lights ) lines.Add( string.Join( '\t', "light", x.Name, x.Point ? "point" : "spot" ) );
		foreach ( var x in Filters ) lines.Add( string.Join( '\t', "filter", x ) );
		foreach ( var x in Coronas ) lines.Add( string.Join( '\t', "corona", x ) );
		foreach ( var x in Meshes ) lines.Add( string.Join( '\t', "mesh", x.Name, $"type {x.Type}", $"{x.Materials} materials", $"{x.GSize} bytes" ) );
		return string.Join( '\n', lines );
	}
}
