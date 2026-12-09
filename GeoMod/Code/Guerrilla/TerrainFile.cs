using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;
using Vec4 = System.Numerics.Vector4;

namespace GeoMod.Guerrilla;

/// <summary>
/// What one of Guerrilla's terrain files (.cterrain_pc, "TERR" version 31) holds: the rocks it places, the heights people and cars stand
/// on, what its ground and cliffs are drawn with, and its ground as seen from afar.
/// </summary>
public static class TerrainFile
{
	const uint HavokSection = 0x484B434D, HavokPackfile = 0x57E0E057;

	/// <summary>The rocks ("stitch pieces"): names after the texture names, 20 bytes each where its name is (+16), and elsewhere 56 bytes each: position, turn, -1, its name.</summary>
	public static List<Placement> Rocks( byte[] t )
	{
		Check( t );
		int textures = Bytes.I32( t, 0x0C ), namesSize = Bytes.I32( t, 0x18 ), count = Bytes.I32( t, 0x20 );
		int names = Bytes.Align( 0x24 + textures, 4 ), areas = names + namesSize;
		var list = new List<Placement>();
		if ( count <= 0 || count > 100_000 ) return list;
		var nameAt = new int[count];
		for ( int k = 0; k < count; k++ ) nameAt[k] = Bytes.I32( t, areas + k * 20 + 16 );

		// The records lie in the same order further on: found by their names
		bool Is( int p, int k ) => Bytes.I32( t, p + 48 ) == -1 && Bytes.I32( t, p + 52 ) == nameAt[k] && MathF.Abs( ZoneFile.V( t, p + 12 ).Length() - 1 ) < 0.01f;
		int start = -1;
		for ( int p = areas + count * 20; p + count * 56 <= t.Length && start < 0; p += 2 )
		{
			if ( !Is( p, 0 ) ) continue;
			int k = 1;
			while ( k < count && Is( p + k * 56, k ) ) k++;
			if ( k == count ) start = p;
		}
		if ( start < 0 ) throw new InvalidDataException( $"the {count} rocks' places weren't found" );
		for ( int k = 0; k < count; k++ )
		{
			int p = start + k * 56;
			list.Add( new Placement( Bytes.Name( t, names + nameAt[k] ).ToLowerInvariant() + ".cstch_pc", 0, true, ZoneFile.V( t, p ), ZoneFile.V( t, p + 12 ), ZoneFile.V( t, p + 24 ), ZoneFile.V( t, p + 36 ) ) );
		}
		return list;
	}

	/// <summary>
	/// The zone's height field (a Havok 5.5 hkpSampledHeightFieldShape; Re-Mars-tered's is a 2014 one), in metres, row by row along z from its
	/// lowest x and z; null for the scenery zones round the map, which have none.
	/// </summary>
	public static float[] Heights( byte[] t, out int samples, out float step )
	{
		Check( t );
		samples = 0;
		step = 0;
		int section = -1;
		for ( int i = 0; i + 20 <= t.Length && section < 0; i++ )
			if ( t[i] == 'M' && Bytes.U32( t, i ) == HavokSection && (Bytes.U32( t, i + 16 ) == HavokPackfile || HavokFile.Is( t, i + 16 )) ) section = i;
		if ( section < 0 ) return null;
		if ( HavokFile.Is( t, section + 16 ) ) return HeightsIn( new HavokFile( t, section + 16 ), out samples, out step );

		int pack = section + 16, names = -1, data = -1;
		for ( int s = 0; s < Bytes.I32( t, pack + 0x14 ); s++ )
		{
			int h = pack + 0x40 + s * 0x30;
			var name = Bytes.Name( t, h );
			if ( name == "__classnames__" ) names = pack + Bytes.I32( t, h + 20 );
			if ( name == "__data__" ) data = h;
		}
		if ( names < 0 || data < 0 ) return null;
		int begin = pack + Bytes.I32( t, data + 20 ), local = begin + Bytes.I32( t, data + 24 ), classes = begin + Bytes.I32( t, data + 32 ), end = begin + Bytes.I32( t, data + 36 );
		int shape = -1, from = -1;
		for ( int v = classes; v + 12 <= end && Bytes.I32( t, v ) != -1; v += 12 )
			if ( Bytes.Name( t, names + Bytes.I32( t, v + 8 ) ) == "hkpSampledHeightFieldShape" ) shape = Bytes.I32( t, v );
		if ( shape < 0 ) return null;
		for ( int l = local; l + 8 <= classes && Bytes.I32( t, l ) != -1; l += 8 )
			if ( Bytes.I32( t, l ) == shape + 0x60 ) from = begin + Bytes.I32( t, l + 4 );
		int across = Bytes.I32( t, begin + shape + 0x10 ), along = Bytes.I32( t, begin + shape + 0x14 );
		if ( from < 0 || across != along || across < 2 || across > 4096 ) return null;
		samples = across;
		step = Bytes.F32( t, begin + shape + 0x20 );
		var heights = new float[across * along];
		for ( int k = 0; k < heights.Length; k++ ) heights[k] = Bytes.I16( t, from + k * 2 ) / 64f;
		return heights;
	}

	static float[] HeightsIn( HavokFile havok, out int samples, out float step )
	{
		samples = 0;
		step = 0;
		var shape = havok.Objects.FirstOrDefault( x => x.Class == "hkpStorageSampledHeightFieldShape" );
		if ( shape is null ) return null;
		long across = shape.Get<long>( "xRes" ), along = shape.Get<long>( "zRes" );
		var scale = shape.Get<float[]>( "intToFloatScale" );
		var heights = shape.Get<float[]>( "storage" );
		if ( across != along || across is < 2 or > 4096 || scale is null || scale[0] <= 0 || heights is null || heights.Length != across * along ) return null;
		samples = (int)across;
		step = scale[0];
		var metres = new float[heights.Length];
		for ( int k = 0; k < metres.Length; k++ ) metres[k] = heights[k] * scale[1];
		return metres;
	}

	/// <summary>A Havok section's size: its header is 16 bytes, and from version 3 (Re-Mars-tered) on its size is the sum of two numbers.</summary>
	static int HavokSize( byte[] t, int at )
	{
		if ( Bytes.U32( t, at ) != HavokSection ) throw new InvalidDataException( "no Havok section" );
		return Bytes.I32( t, at + 8 ) + (Bytes.U16( t, at + 4 ) >= 3 ? Bytes.U16( t, at + 6 ) : 0);
	}

	/// <summary>A zone's ground and cliffs: what its four layers and its cliffs are drawn with.</summary>
	/// <param name="cliffs">The sub-zones' render blocks of material 3 + n are drawn with the nth. Many zones have none.</param>
	public static TerrainMaterial Materials( byte[] t, out List<TerrainMaterial> cliffs ) => Materials( t, out cliffs, out _ );

	/// <summary>Where its own 1,064 bytes are: after the names of its textures, its rocks and its undergrowth.</summary>
	static int DataAt( byte[] t )
	{
		int data = Bytes.Align( 0x24 + Bytes.I32( t, 12 ), 4 );
		data = Bytes.Align( data + Bytes.I32( t, 24 ) + Bytes.I32( t, 32 ) * 20, 4 );
		return Bytes.Align( data + Bytes.I32( t, 20 ), 4 );
	}

	static TerrainMaterial Materials( byte[] t, out List<TerrainMaterial> cliffs, out int end )
	{
		Check( t );
		int data = DataAt( t ), names = data + 0x428 + 4, at = Bytes.Align( names + Bytes.I32( t, names - 4 ), 4 ), words = Bytes.I32( t, at );
		at = Bytes.Align( at + 4, 16 );
		int many = Count( Bytes.I32( t, at + 4 ) );
		at = Bytes.Align( at + 8 + (many + words) * 4, 16 ) + many * 4;
		TerrainMaterial ground = null;
		for ( int k = 0; k < many; k++ )
		{
			at = Bytes.Align( at, 16 );
			int size = Bytes.I32( t, at );
			if ( size > 0 )
			{
				var material = TerrainMaterial.Read( t, at, names );
				if ( ground is null && material.Texture( "Alpha_Map_0" ) is not null ) ground = material;
			}
			at += Math.Max( size, 4 );
		}

		// Its height field, a word for each sub-zone, then the cliffs' materials, each with names of its own
		if ( Bytes.I32( t, data + 0x98 ) != -1 ) at += HavokSize( t, at );
		at = Bytes.Align( at, 4 ) + Bytes.I32( t, data + 0x48 ) * 4;
		cliffs = new();
		many = Count( Bytes.I32( t, data + 0x9C ) );
		if ( many > 0 ) at += 8 + many * 8;
		for ( int k = 0; k < many; k++ )
		{
			names = Bytes.Align( at, 4 ) + 4;
			at = Bytes.Align( names + Bytes.I32( t, names - 4 ), 16 );
			int size = Bytes.I32( t, at );
			if ( size > 0 ) cliffs.Add( TerrainMaterial.Read( t, at, names ) );
			at += Math.Max( size, 4 );
		}
		end = at;
		return ground;
	}

	/// <summary>
	/// The zone's navigation meshes (terrain_pf_data), right after the cliffs' materials; null if it has none (the scenery around the map). Offsets
	/// in it are from the file's start.
	/// </summary>
	public static NavigationFile Navigation( byte[] t )
	{
		Materials( t, out _, out int at );
		at = Bytes.Align( at, 4 );
		if ( at + 12 > t.Length || Bytes.I32( t, at ) != 1 || Bytes.I32( t, at + 8 ) is not (> 0 and var layer) || layer > t.Length - 4 || Bytes.U32( t, layer ) != NavigationFile.Layer )
			return null;
		return NavigationFile.FromBlock( t, at, NavigationFile.GuerrillaCell );
	}

	/// <summary>The zone's undergrowth, null if it has none.</summary>
	/// <param name="low">The zone's lowest x and z.</param>
	public static UndergrowthFile Undergrowth( byte[] t, Vec3 low )
	{
		Check( t );
		int data = DataAt( t ), layers = Bytes.I32( t, data + 0x74 );
		if ( layers <= 0 ) return null;

		int at = LayerMapAt( t, data ), many = Bytes.I32( t, data + 0x68 );
		at += Bytes.I32( t, data + 0x60 ) + many * 4;
		for ( int k = 0; k < many; k++ ) at += Bytes.Name( t, at ).Length + 1;
		at = Bytes.Align( Bytes.Align( at, 4 ) + many * 4, 4 );
		return new UndergrowthFile( t, at, layers, Bytes.I32( t, data + 0x80 ), low );
	}

	/// <summary>
	/// Where the zone's layer map is. After the cliffs' materials: a block (its size at +4, counted from there), the zone's invisible walls (an empty header,
	/// 8 bytes for each, their shapes), then its layer map (its cells, a word for each of its materials, their names, a word for each again).
	/// </summary>
	static int LayerMapAt( byte[] t, int data )
	{
		Materials( t, out _, out int at );
		at = Bytes.Align( at, 4 );
		at = Bytes.Align( at + 4 + Bytes.I32( t, at + 4 ), 16 );
		at = Bytes.Align( at + 16 + Bytes.I32( t, data + 0x90 ) * 8, 16 );
		return Bytes.Align( at + HavokSize( t, at ), 4 );
	}

	/// <summary>What the ground is made of, for sounds and effects: 512 rows along z of 512 cells along x, a metre each, two bits for the number of one of the (up to four) materials. Null if it has no such map.</summary>
	public static (byte[] Cells, List<string> Materials) LayerMap( byte[] t )
	{
		Check( t );
		int data = DataAt( t ), size = Bytes.I32( t, data + 0x60 ), many = Bytes.I32( t, data + 0x68 );
		if ( size != 0x10000 || many <= 0 ) return (null, null);
		int at = LayerMapAt( t, data );
		var cells = new byte[size];
		Array.Copy( t, at, cells, 0, size );
		at += size + many * 4;
		var names = new List<string>();
		for ( int k = 0; k < many; k++ )
		{
			names.Add( Bytes.Name( t, at ).ToLowerInvariant() );
			at += names[k].Length + 1;
		}
		return (cells, names);
	}

	/// <summary>
	/// The zone's nine far meshes, one a sub-zone, in metres from the zone's lowest corner: nine mesh blocks of version 6 one after another, whose
	/// buffers are the .gterrain_pc's first bytes. A vertex: x and z as metres × 128 - 32,704, the height × 64, the normal's x and z.
	/// </summary>
	public static List<(Vec3[] Positions, Vec3[] Normals, List<int> Triangles)> FarMeshes( byte[] t, byte[] g )
	{
		Check( t );
		bool Is( int p ) => p + 0x30 <= t.Length && Bytes.I32( t, p ) == 6 && t[p + 0x1C] == 8 && t[p + 0x1D] == 15;
		int first = -1;
		for ( int p = 0; p + 0x30 <= t.Length && first < 0; p += 4 )
		{
			int next = p, k = 0;
			while ( k < 9 && Is( next ) ) { next += Math.Max( Bytes.I32( t, next + 8 ), 4 ); k++; }
			if ( k == 9 ) first = p;
		}
		if ( first < 0 ) throw new InvalidDataException( "no far meshes" );

		var list = new List<(Vec3[], Vec3[], List<int>)>();
		for ( int k = 0, at = first, data = 0; k < 9; k++ )
		{
			var block = new MeshBlock( t, at, g, data );
			var positions = new Vec3[block.Vertices];
			var normals = new Vec3[block.Vertices];
			for ( int v = 0; v < positions.Length; v++ )
			{
				int p = block.VertexAt( v );
				positions[v] = new Vec3( (Bytes.I16( g, p ) + 32704) / 128f, Bytes.I16( g, p + 2 ) / 64f, (Bytes.I16( g, p + 4 ) + 32704) / 128f );
				float x = Bytes.U8( g, p + 6 ) / 127.5f - 1, z = (Bytes.U8( g, p + 7 ) ^ 0x80) / 127.5f - 1;
				normals[v] = Vec3.Normalize( new Vec3( x, MathF.Sqrt( MathF.Max( 1 - x * x - z * z, 0 ) ), z ) );
			}
			var triangles = new List<int>();
			foreach ( var part in block.Parts() ) triangles.AddRange( part.Triangles );
			list.Add( (positions, normals, triangles) );
			at += block.Size;
			data += block.DataSize;
		}
		return list;
	}

	static int Count( int value ) => value is >= 0 and <= 64 ? value : throw new InvalidDataException( $"{value} terrain materials" );

	static void Check( byte[] t )
	{
		if ( Bytes.U32( t, 0 ) != 0x52524554 || Bytes.I32( t, 4 ) != 31 ) throw new InvalidDataException( "not a terrain file (version 31)" );
	}
}

/// <summary>A material of Guerrilla's terrain: its textures by slot (their names without .tga; "" where it has none), and its constants, four numbers a row.</summary>
public sealed class TerrainMaterial
{
	public uint Shader { get; private set; }
	public List<(uint Slot, string Name)> Textures { get; } = new();

	readonly Dictionary<uint, Vec4[]> _constants = new();

	/// <summary>A slot's texture, null if it has none.</summary>
	public string Texture( string slot )
	{
		uint hash = Bytes.Hash( slot );
		foreach ( var (known, name) in Textures )
			if ( known == hash && name != "" ) return name;
		return null;
	}

	public Vec4 Constant( string name, int row = 0 ) => Constant( Bytes.Hash( name ), row );
	public Vec4 Constant( uint hash, int row = 0 ) => _constants.TryGetValue( hash, out var rows ) && row < rows.Length ? rows[row] : Vec4.Zero;

	/// <param name="at">Where it is.</param>
	/// <param name="names">Where its textures' names are counted from.</param>
	/// <param name="armageddon">Whether it is Armageddon's, whose textures are listed a word further on.</param>
	public static TerrainMaterial Read( byte[] b, int at, int names, bool armageddon = false )
	{
		var material = new TerrainMaterial { Shader = Bytes.U32( b, at + 4 ) };
		int textures = Bytes.U16( b, at + 0x10 ), constants = Bytes.U8( b, at + 0x12 ), first = armageddon ? 0x24 : 0x20;
		for ( int k = 0; k < textures; k++ )
		{
			var name = Bytes.Name( b, names + Bytes.I32( b, at + first + k * 12 ) );
			if ( name.EndsWith( ".tga", StringComparison.OrdinalIgnoreCase ) ) name = name.Substring( 0, name.Length - 4 );
			material.Textures.Add( (Bytes.U32( b, at + first + 4 + k * 12 ), name) );
		}
		int hashes = at + first + textures * 12, values = at + Bytes.Align( first + textures * 12 + constants * 4, 16 );
		for ( int k = 0; k < constants; )
		{
			// A matrix's further rows have no name
			int rows = 1;
			while ( k + rows < constants && Bytes.U32( b, hashes + (k + rows) * 4 ) == uint.MaxValue ) rows++;
			var value = new Vec4[rows];
			for ( int r = 0; r < rows; r++ )
			{
				int p = values + (k + r) * 16;
				value[r] = new Vec4( Bytes.F32( b, p ), Bytes.F32( b, p + 4 ), Bytes.F32( b, p + 8 ), Bytes.F32( b, p + 12 ) );
			}
			material._constants[Bytes.U32( b, hashes + k * 4 )] = value;
			k += rows;
		}
		return material;
	}
}

/// <summary>A zone's height field, a sample a metre, in metres from the zone's lowest corner.</summary>
public sealed class ZoneHeights
{
	readonly float[] _heights;
	readonly int _samples;
	readonly float _step;

	public ZoneHeights( byte[] terrain ) => _heights = TerrainFile.Heights( terrain, out _samples, out _step );

	/// <summary>The ground's height and which way it faces; false where there is none.</summary>
	public bool At( float x, float z, out float height, out Vec3 normal )
	{
		height = 0;
		normal = Vec3.UnitY;
		if ( _heights is null || x < 0 || z < 0 ) return false;
		x /= _step;
		z /= _step;
		int column = (int)x, row = (int)z;
		if ( column > _samples - 2 || row > _samples - 2 ) return false;
		float u = x - column, v = z - row;
		int at = row * _samples + column;
		float a = _heights[at], b = _heights[at + 1], c = _heights[at + _samples], d = _heights[at + _samples + 1];
		float low = a + (b - a) * u, high = c + (d - c) * u;
		height = low + (high - low) * v;
		float alongX = ((b - a) * (1 - v) + (d - c) * v) / _step, alongZ = (high - low) / _step;
		normal = Vec3.Normalize( new Vec3( -alongX, 1, -alongZ ) );
		return true;
	}
}
