using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>Something a zone places: a building or prop (a .cchk_pc's object, by its uid) or a rock (a .cstch_pc).</summary>
/// <param name="Right">Its turn: where its own right, up and forward point in the world (Guerrilla's axes).</param>
/// <param name="Prop">What it is in level_objects.xtbl, and Use what it is in gameplay_properties.xtbl; empty if it is in neither.</param>
/// <param name="Loose">Whether it is a loose prop.</param>
/// <param name="Handle">Its handle in the zone (an object's +4), which other objects name it by, as its dynamic links do; 0 for a rock. Its uid isn't
/// its own: it is which object of its chunk file it is, and many share it (83 of terr01_03_12's 167 movers have A1DF327E).</param>
public readonly record struct Placement( string File, uint Uid, bool Rock, Vec3 Position, Vec3 Right, Vec3 Up, Vec3 Forward, string Prop = "", string Use = "", bool Loose = false, uint Handle = 0 );

/// <summary>An effect a zone places by itself.</summary>
/// <param name="Visual">What it looks like (vfx.xtbl), Sound what it sounds like, and Loop the same of one that goes on (foley_alr.xtbl); empty for none.</param>
public readonly record struct PlacedEffect( string Visual, string Sound, string Loop, bool Goes, Vec3 Position, Vec3 Right, Vec3 Up, Vec3 Forward );

/// <summary>The objects of one of Guerrilla's zones (.rfgzone_pc, "ZONE" version 36) or Armageddon's (version 46) that are drawn from chunk files.</summary>
/// <remarks>
/// Guerrilla's: object count +8, handle count +12, flags +20 (1: no relation table); then the handles, the relation table (87,368 bytes), and
/// the objects: 56 bytes (size u16 +34, property count u16 +52), then each property: type u16, size u16, name hash, value, padding to 4.
/// Armageddon's: object count +8, the objects' size +0x10, the size of what follows them (its destruction links, 40 bytes each) +0x18, its district
/// and mission (class hashes) +0x1C and +0x20, flags +0x24 (4: no relation table, as in every mission layer); from 0x28 the relation table, then
/// the objects, as Guerrilla's.
/// </remarks>
public static class ZoneFile
{
	const int RelationTable = 87368, Header = 56;
	static readonly uint ChunkName = Bytes.Hash( "chunk_name" ), Uid = Bytes.Hash( "uid" ), Place = Bytes.Hash( "op" );
	static readonly uint Props = Bytes.Hash( "props" ), GameplayProps = Bytes.Hash( "gameplay_props" );

	/// <summary>The class of what is a loose prop: a file's general object.</summary>
	const uint LooseClass = 0x55889D77;

	public static List<Placement> Read( byte[] zone )
	{
		Check( zone );
		int count = Bytes.I32( zone, 8 ), at = Objects( zone );
		var list = new List<Placement>();
		for ( int i = 0; i < count; i++ )
		{
			int size = Bytes.U16( zone, at + 34 ), properties = Bytes.U16( zone, at + 52 ), p = at + Header, place = -1;
			string file = null, prop = "", use = "";
			uint uid = 0;
			for ( int k = 0; k < properties; k++ )
			{
				int length = Bytes.U16( zone, p + 2 );
				uint name = Bytes.U32( zone, p + 4 );
				if ( name == ChunkName ) file = Bytes.Name( zone, p + 8, length );
				else if ( name == Uid && length == 4 ) uid = Bytes.U32( zone, p + 8 );
				else if ( name == Place && length == 48 ) place = p + 8;
				else if ( name == Props ) prop = Bytes.Name( zone, p + 8, length );
				else if ( name == GameplayProps ) use = Bytes.Name( zone, p + 8, length );
				p = Bytes.Align( p + 8 + length, 4 );
			}
			bool loose = Bytes.U32( zone, at ) == LooseClass;
			if ( file is not null && place >= 0 )
				list.Add( new Placement( ChunkFileName( file ), uid, false, V( zone, place ), V( zone, place + 12 ), V( zone, place + 24 ), V( zone, place + 36 ), prop, use, loose, Bytes.U32( zone, at + 4 ) ) );
			if ( size < Header ) throw new InvalidDataException( $"object {i} is {size} bytes" );
			at += size;
		}
		return list;
	}

	/// <summary>The class of an effect by itself.</summary>
	const uint EffectClass = 0x9EBCF3D3;

	static readonly uint Visual = Bytes.Hash( "visual" ), EffectSound = Bytes.Hash( "sound" ), EffectLoop = Bytes.Hash( "sound_alr" ), Looping = Bytes.Hash( "looping" );

	/// <summary>The effects it places by themselves.</summary>
	public static List<PlacedEffect> Effects( byte[] zone )
	{
		var list = new List<PlacedEffect>();
		int count = Bytes.I32( zone, 8 ), at = Objects( zone );
		for ( int i = 0; i < count; i++, at += Bytes.U16( zone, at + 34 ) )
		{
			if ( Bytes.U32( zone, at ) != EffectClass ) continue;
			int properties = Bytes.U16( zone, at + 52 ), p = at + Header, place = -1;
			string visual = "", sound = "", loop = "";
			bool goes = false;
			string Text( int length ) => Bytes.Name( zone, p + 8, length ) is var text && text == "none" ? "" : text;
			for ( int k = 0; k < properties; k++ )
			{
				int length = Bytes.U16( zone, p + 2 );
				uint name = Bytes.U32( zone, p + 4 );
				if ( name == Visual ) visual = Text( length );
				else if ( name == EffectSound ) sound = Text( length );
				else if ( name == EffectLoop ) loop = Text( length );
				else if ( name == Looping ) goes = zone[p + 8] != 0;
				else if ( name == Place && length == 48 ) place = p + 8;
				p = Bytes.Align( p + 8 + length, 4 );
			}
			if ( place >= 0 ) list.Add( new PlacedEffect( visual, sound, loop, goes, V( zone, place ), V( zone, place + 12 ), V( zone, place + 24 ), V( zone, place + 36 ) ) );
		}
		return list;
	}

	/// <summary>Where a zone's objects begin.</summary>
	internal static int Objects( byte[] zone ) => IsArmageddon( zone )
		? ArmageddonHeader + ((Bytes.U32( zone, 0x24 ) & 4) == 0 ? RelationTable : 0)
		: 24 + Bytes.I32( zone, 12 ) * 4 + ((Bytes.U32( zone, 20 ) & 1) == 0 ? RelationTable : 0);

	const int ArmageddonHeader = 0x28;

	/// <summary>Whether it is one of Armageddon's zones or layers (version 46), not Guerrilla's (36).</summary>
	public static bool IsArmageddon( byte[] zone ) => Bytes.U32( zone, 4 ) == 46;

	/// <summary>Throws if it isn't a zone or layer of either game.</summary>
	internal static void Check( byte[] zone )
	{
		if ( Bytes.U32( zone, 0 ) != 0x454E4F5A || Bytes.U32( zone, 4 ) is not (36 or 46) ) throw new InvalidDataException( "not a zone (version 36 or 46)" );
		if ( IsArmageddon( zone ) && ArmageddonHeader + (long)Bytes.I32( zone, 0x10 ) + Bytes.I32( zone, 0x18 ) + ((Bytes.U32( zone, 0x24 ) & 4) == 0 ? RelationTable : 0) != zone.Length )
			throw new InvalidDataException( "the zone's parts don't add up to its size" );
	}

	/// <summary>An Armageddon zone's destruction links: what joins its breakable objects' pieces, 40 bytes each after the objects.</summary>
	public static int DestructionLinks( byte[] zone ) => IsArmageddon( zone ) ? Bytes.I32( zone, 0x18 ) / 40 : 0;

	/// <summary>The wind of a zone that has none of its own, in miles an hour.</summary>
	public const float LeastWind = 75, MostWind = 85;

	/// <summary>A zone's wind: its least and most speed.</summary>
	public static (float Least, float Most) Wind( byte[] zone )
	{
		var (least, most) = (LeastWind, MostWind);
		Each( zone, ( name, length, p ) =>
		{
			if ( name == WindLeast && length == 4 ) least = Bytes.F32( zone, p );
			else if ( name == WindMost && length == 4 ) most = Bytes.F32( zone, p );
		} );
		return (least, most);
	}

	static readonly uint WindLeast = Bytes.Hash( "wind_min_speed" ), WindMost = Bytes.Hash( "wind_max_speed" );

	/// <summary>All its objects' properties: name hash, length, where the value is.</summary>
	static void Each( byte[] zone, Action<uint, int, int> found )
	{
		int count = Bytes.I32( zone, 8 ), at = Objects( zone );
		for ( int i = 0; i < count; i++ )
		{
			int properties = Bytes.U16( zone, at + 52 ), p = at + Header;
			for ( int k = 0; k < properties; k++ )
			{
				int length = Bytes.U16( zone, p + 2 );
				found( Bytes.U32( zone, p + 4 ), length, p + 8 );
				p = Bytes.Align( p + 8 + length, 4 );
			}
			at += Bytes.U16( zone, at + 34 );
		}
	}

	/// <summary>A few of Guerrilla's zones name a .rfgchunk_pc where they mean its .cchk_pc.</summary>
	static string ChunkFileName( string name )
	{
		int dot = name.LastIndexOf( '.' );
		return (dot < 0 ? name : name.Substring( 0, dot )).ToLowerInvariant() + ".cchk_pc";
	}

	public static Vec3 V( byte[] b, int at ) => new( Bytes.F32( b, at ), Bytes.F32( b, at + 4 ), Bytes.F32( b, at + 8 ) );
}

/// <summary>Where a zone of Guerrilla's campaign map lies: terr01_XX_YY is a 511 m square. Armageddon's world_XX_YY are 255 m squares on the same plan.</summary>
public static class ZoneGrid
{
	public const float Size = 511f;

	/// <summary>The width of one of Armageddon's zones, in metres.</summary>
	public const float ArmageddonSize = 255f;

	/// <summary>An Armageddon zone's lowest x and z (world_XX_YY, also dlc04_XX_YY), in metres. False if the name isn't on its grid.</summary>
	public static bool ArmageddonCorner( string zone, out float x, out float z )
	{
		x = z = 0;
		var parts = zone.Split( '_' );
		if ( parts.Length != 3 || !int.TryParse( parts[1], out int column ) || !int.TryParse( parts[2], out int row ) ) return false;
		x = (column - 8) * ArmageddonSize;
		z = (7 - row) * ArmageddonSize;
		return true;
	}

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
