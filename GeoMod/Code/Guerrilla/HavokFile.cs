using System.Text;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>An object in a <see cref="HavokFile"/>: its class, and those of its members that are there.</summary>
/// <remarks>
/// A member is an int (a byte), long, float, string, float[] (a vector), HavokObject (one within it) or HavokLink; of several of those byte[], long[],
/// float[] (vectors one after another), string[], HavokLink[]; of several objects one HavokObject, each of whose members is of several in turn.
/// </remarks>
public sealed record HavokObject( string Class, Dictionary<string, object> Members )
{
	public T Get<T>( string member ) => Members.TryGetValue( member, out var value ) && value is T known ? known : default;
}

/// <summary>An object elsewhere in the file, by its number; 0 is none.</summary>
public readonly record struct HavokLink( int Number );

/// <summary>The objects of a Havok 2014 tagfile, as Re-Mars-tered's collision is in: each class is described before its first object.</summary>
/// <remarks>
/// Two magic numbers, then records: 1 the version, 2 a class (name, version, parent, members: name, type, how many, class), 3 an object, 4 an object others
/// link to, 7 the end. Whole numbers are 6 bits with their sign first, then 7 bits a byte. Names are kept: a number below 0 is an earlier one. An object
/// is a bit for each of its class's members, its parents' first, then the values of those that are there. A list of objects is member by member.
/// </remarks>
public sealed class HavokFile
{
	const uint Magic0 = 0xCAB00D1E, Magic1 = 0xD011FACE;
	const int Byte = 1, Int = 2, Real = 3, Vector4 = 4, Vector8 = 5, Vector12 = 6, Vector16 = 7, Link = 8, Struct = 9, Text = 10;
	const int BasicTypes = 15, Array = 16, Tuple = 32;

	/// <summary>Far above anything the game has, so a damaged file can't ask for a huge list.</summary>
	const int Most = 16_000_000;

	/// <param name="Many">How many it is, if its type has Tuple.</param>
	sealed record Member( string Name, int Type, int Many, string Class );
	sealed record Description( string Name, List<Member> Members );

	readonly byte[] _b;
	int _at;
	int _version;
	readonly List<string> _names = new() { "", null };
	readonly List<Description> _classes = new() { null };
	readonly Dictionary<string, Description> _classOf = new();
	readonly List<HavokObject> _objects = new() { null };

	/// <summary>Whether a tagfile starts here.</summary>
	public static bool Is( byte[] b, int at ) => at + 8 <= b.Length && Bytes.U32( b, at ) == Magic0 && Bytes.U32( b, at + 4 ) == Magic1;

	public HavokFile( byte[] b, int at )
	{
		_b = b;
		_at = at + 8;
		if ( !Is( b, at ) ) throw new InvalidDataException( "not a Havok tagfile" );
		for ( int tag = ReadInt(); tag != 7; tag = ReadInt() )
		{
			if ( tag == 1 ) ReadVersion();
			else if ( tag == 2 ) ReadClass();
			else if ( tag is 3 or 4 ) ReadObject( ClassAt( ReadInt() ), tag == 4 );
			else throw new InvalidDataException( $"a Havok record of kind {tag}" );
		}
	}

	/// <summary>The object all the others belong to.</summary>
	public HavokObject Top => _objects.Count > 1 ? _objects[1] : throw new InvalidDataException( "no Havok objects" );

	/// <summary>The object a link leads to, null for none.</summary>
	public HavokObject At( HavokLink link ) => link.Number >= 0 && link.Number < _objects.Count ? _objects[link.Number] : throw new InvalidDataException( $"Havok object {link.Number} of {_objects.Count}" );

	/// <summary>The objects that others link to.</summary>
	public IEnumerable<HavokObject> Objects => _objects.Skip( 1 );

	void ReadVersion()
	{
		_version = ReadInt();
		if ( _version is < 2 or > 5 ) throw new InvalidDataException( $"a Havok tagfile of version {_version}" );
		if ( _version > 3 ) ReadName();
		if ( _version > 4 )
		{
			int predicates = Bytes.U16( _b, _at + 2 );
			_at += 4 + predicates * 2;
		}
	}

	void ReadClass()
	{
		var name = ReadName();
		ReadInt();  // its version
		int parent = ReadInt(), many = Count( ReadInt() );
		var members = new List<Member>();
		if ( parent > 0 ) members.AddRange( ClassAt( parent ).Members );
		for ( int k = 0; k < many; k++ )
		{
			var member = ReadName();
			int type = ReadInt(), tuple = (type & Tuple) != 0 ? Count( ReadInt() ) : 0;
			members.Add( new Member( member, type, tuple, (type & BasicTypes) is Link or Struct ? ReadName() : null ) );
		}
		var made = new Description( name, members );
		_classes.Add( made );
		_classOf[name] = made;
	}

	Description ClassAt( int number ) => number > 0 && number < _classes.Count ? _classes[number] : throw new InvalidDataException( $"Havok class {number} of {_classes.Count}" );
	Description ClassOf( string name ) => _classOf.GetValueOrDefault( name ?? "" ) ?? throw new InvalidDataException( $"no Havok class {name}" );

	HavokObject ReadObject( Description of, bool linked )
	{
		var made = new HavokObject( of.Name, new() );
		if ( linked ) _objects.Add( made );
		foreach ( var member in MembersHere( of ) ) made.Members[member.Name] = ReadValue( member );
		return made;
	}

	List<Member> MembersHere( Description of )
	{
		int bits = _at;
		_at += (of.Members.Count + 7) / 8;
		return of.Members.Where( ( _, k ) => (Bytes.U8( _b, bits + k / 8 ) >> k % 8 & 1) != 0 ).ToList();
	}

	object ReadValue( Member member )
	{
		int basic = member.Type & BasicTypes;
		if ( (member.Type & Array) != 0 ) return ReadArray( member );
		if ( (member.Type & Tuple) != 0 ) return IsVector( member ) ? ReadFloats( member.Many ) : ReadItems( basic, member.Class, member.Many );
		switch ( basic )
		{
			case Byte: return (int)Bytes.U8( _b, _at++ );
			case Int: return ReadLong();
			case Real: return ReadFloats( 1 )[0];
			case Vector4: case Vector8: case Vector12: case Vector16: return ReadFloats( SizeOf( basic ) );
			case Link: return new HavokLink( ReadInt() );
			case Struct: return ReadObject( ClassOf( member.Class ), false );
			case Text: return ReadName();
			default: throw new InvalidDataException( $"a Havok member of type {member.Type}" );
		}
	}

	object ReadArray( Member member )
	{
		int many = Count( ReadInt() ), basic = member.Type & BasicTypes;
		return ReadItems( basic, basic == Struct && member.Class is null ? ClassAt( ReadInt() ).Name : member.Class, many );
	}

	/// <summary>Several values of a type.</summary>
	object ReadItems( int basic, string of, int many )
	{
		switch ( basic )
		{
			case Byte:
				{
					Bytes.U8( _b, _at + Math.Max( many, 1 ) - 1 );
					var bytes = new byte[many];
					System.Array.Copy( _b, _at, bytes, 0, many );
					_at += many;
					return bytes;
				}
			case Int:
				{
					if ( _version >= 3 ) ReadInt();  // their size
					var numbers = new long[many];
					for ( int k = 0; k < many; k++ ) numbers[k] = ReadLong();
					return numbers;
				}
			case Real: return ReadFloats( many );
			case Vector4:
				{
					// The fourth numbers may have been left out
					int stored = ReadInt();
					if ( stored is not (3 or 4) ) throw new InvalidDataException( $"vectors of {stored}" );
					var read = ReadFloats( many * stored );
					if ( stored == 4 ) return read;
					var all = new float[many * 4];
					for ( int k = 0; k < many * 3; k++ ) all[k / 3 * 4 + k % 3] = read[k];
					return all;
				}
			case Vector8: case Vector12: case Vector16: return ReadFloats( many * SizeOf( basic ) );
			case Link:
				{
					var links = new HavokLink[many];
					for ( int k = 0; k < many; k++ ) links[k] = new HavokLink( ReadInt() );
					return links;
				}
			case Struct:
				{
					var made = new HavokObject( of, new() );
					foreach ( var member in MembersHere( ClassOf( of ) ) ) made.Members[member.Name] = ReadColumn( member, many );
					return made;
				}
			case Text:
				{
					var names = new string[many];
					for ( int k = 0; k < many; k++ ) names[k] = ReadName();
					return names;
				}
			default: throw new InvalidDataException( $"Havok values of type {basic}" );
		}
	}

	/// <summary>One member of several objects.</summary>
	object ReadColumn( Member member, int many )
	{
		bool array = (member.Type & Array) != 0;
		if ( !array && (member.Type & Tuple) == 0 ) return ReadItems( member.Type & BasicTypes, member.Class, many );
		if ( !array && IsVector( member ) ) return ReadItems( member.Many switch { 4 => Vector4, 8 => Vector8, 12 => Vector12, _ => Vector16 }, null, many );
		var lists = new object[many];
		for ( int k = 0; k < many; k++ ) lists[k] = ReadItems( member.Type & BasicTypes, member.Class, array ? Count( ReadInt() ) : member.Many );
		return lists;
	}

	static bool IsVector( Member member ) => (member.Type & BasicTypes) == Real && member.Many is 4 or 8 or 12 or 16;

	static int SizeOf( int vector ) => vector switch { Vector4 => 4, Vector8 => 8, Vector12 => 12, _ => 16 };

	float[] ReadFloats( int many )
	{
		if ( many > 0 ) Bytes.F32( _b, _at + (many - 1) * 4 );
		var values = new float[many];
		Buffer.BlockCopy( _b, _at, values, 0, many * 4 );
		_at += many * 4;
		return values;
	}

	long ReadLong()
	{
		int b = Bytes.U8( _b, _at++ );
		bool below = (b & 1) != 0;
		ulong value = (ulong)(b >> 1 & 63);
		for ( int shift = 6; (b & 0x80) != 0 && shift < 64; shift += 7 )
		{
			b = Bytes.U8( _b, _at++ );
			value |= (ulong)(b & 0x7F) << shift;
		}
		return below ? -(long)value : (long)value;
	}

	int ReadInt() => unchecked((int)ReadLong());

	string ReadName()
	{
		int length = ReadInt();
		if ( length <= 0 ) return -length < _names.Count ? _names[-length] : throw new InvalidDataException( $"Havok name {-length} of {_names.Count}" );
		Bytes.U8( _b, _at + length - 1 );
		var name = Encoding.ASCII.GetString( _b, _at, length );
		_at += length;
		_names.Add( name );
		return name;
	}

	static int Count( int value ) => value is >= 0 and <= Most ? value : throw new InvalidDataException( $"a Havok list of {value}" );
}
