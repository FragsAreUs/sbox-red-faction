using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>Something a zone places: a building or prop (a .cchk_pc's object, by its uid) or a rock (a .cstch_pc).</summary>
/// <param name="Right">Its turn: where its own right, up and forward point in the world (Guerrilla's axes).</param>
public readonly record struct Placement( string File, uint Uid, bool Rock, Vec3 Position, Vec3 Right, Vec3 Up, Vec3 Forward );

/// <summary>The objects of one of Guerrilla's zones (.rfgzone_pc, "ZONE" version 36) that are drawn from chunk files.</summary>
/// <remarks>
/// Object count +8, handle count +12, flags +20 (1: no relation table); then the handles, the relation table (87,368 bytes), and
/// the objects: 56 bytes (size u16 +34, property count u16 +52), then each property: type u16, size u16, name hash, value, padding to 4.
/// </remarks>
public static class ZoneFile
{
	const int RelationTable = 87368, Header = 56;
	static readonly uint ChunkName = Bytes.Hash( "chunk_name" ), Uid = Bytes.Hash( "uid" ), Place = Bytes.Hash( "op" );

	public static List<Placement> Read( byte[] zone )
	{
		if ( Bytes.U32( zone, 0 ) != 0x454E4F5A || Bytes.U32( zone, 4 ) != 36 ) throw new InvalidDataException( "not a zone (version 36)" );
		int count = Bytes.I32( zone, 8 ), at = 24 + Bytes.I32( zone, 12 ) * 4 + ((Bytes.U32( zone, 20 ) & 1) == 0 ? RelationTable : 0);
		var list = new List<Placement>();
		for ( int i = 0; i < count; i++ )
		{
			int size = Bytes.U16( zone, at + 34 ), properties = Bytes.U16( zone, at + 52 ), p = at + Header, place = -1;
			string file = null;
			uint uid = 0;
			for ( int k = 0; k < properties; k++ )
			{
				int length = Bytes.U16( zone, p + 2 );
				uint name = Bytes.U32( zone, p + 4 );
				if ( name == ChunkName ) file = Bytes.Name( zone, p + 8, length );
				else if ( name == Uid && length == 4 ) uid = Bytes.U32( zone, p + 8 );
				else if ( name == Place && length == 48 ) place = p + 8;
				p = Bytes.Align( p + 8 + length, 4 );
			}
			if ( file is not null && place >= 0 )
				list.Add( new Placement( ChunkFileName( file ), uid, false, V( zone, place ), V( zone, place + 12 ), V( zone, place + 24 ), V( zone, place + 36 ) ) );
			if ( size < Header ) throw new InvalidDataException( $"object {i} is {size} bytes" );
			at += size;
		}
		return list;
	}

	/// <summary>A few of Guerrilla's zones name a .rfgchunk_pc where they mean its .cchk_pc.</summary>
	static string ChunkFileName( string name )
	{
		int dot = name.LastIndexOf( '.' );
		return (dot < 0 ? name : name.Substring( 0, dot )).ToLowerInvariant() + ".cchk_pc";
	}

	public static Vec3 V( byte[] b, int at ) => new( Bytes.F32( b, at ), Bytes.F32( b, at + 4 ), Bytes.F32( b, at + 8 ) );
}

/// <summary>What one of Guerrilla's terrain files (.cterrain_pc, "TERR" version 31) holds: the rocks it places, and the heights people and cars stand on.</summary>
public static class TerrainFile
{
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
	/// The zone's height field (a Havok 5.5 hkpSampledHeightFieldShape), in metres, row by row along z from its lowest x and z; null for the
	/// scenery zones round the map, which have none.
	/// </summary>
	public static float[] Heights( byte[] t, out int samples, out float step )
	{
		Check( t );
		samples = 0;
		step = 0;
		int section = -1;
		for ( int i = 0; i + 20 <= t.Length && section < 0; i++ )
			if ( t[i] == 'M' && t[i + 1] == 'C' && t[i + 2] == 'K' && t[i + 3] == 'H' && Bytes.U32( t, i + 16 ) == 0x57E0E057 ) section = i;
		if ( section < 0 ) return null;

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

	/// <summary>
	/// Whether a terrain file of this size can hold a zone's heights: two bytes for each of 512 × 512. The scenery zones' files are much smaller.
	/// </summary>
	public static bool HasHeights( int size ) => size > 512 * 512 * 2;

	static void Check( byte[] t )
	{
		if ( Bytes.U32( t, 0 ) != 0x52524554 || Bytes.I32( t, 4 ) != 31 ) throw new InvalidDataException( "not a terrain file (version 31)" );
	}
}

/// <summary>Where a zone of Guerrilla's campaign map lies: terr01_XX_YY is a 511 m square.</summary>
public static class ZoneGrid
{
	public const float Size = 511f;

	/// <summary>The zone's lowest x and z, in metres. False if the name isn't a zone's.</summary>
	public static bool Corner( string zone, out float x, out float z )
	{
		x = z = 0;
		var parts = zone.Split( '_' );
		if ( parts.Length != 3 || !int.TryParse( parts[1], out int column ) || !int.TryParse( parts[2], out int row ) ) return false;
		x = (column - 8) * Size;
		z = (7 - row) * Size;  // rows count the other way
		return true;
	}
}
