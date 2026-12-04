using System.Globalization;
using System.Text;

namespace GeoMod.Formats;

/// <summary>
/// A screen of the games' interface (.vint_doc): a tree of elements (groups, bitmaps, texts, ...) with their properties, the
/// animations played on them, and the script (lua_script_file) that drives it. Guerrilla, Re-Mars-tered and Armageddon write it
/// the same; some of Guerrilla's (the *_backup ones) are XML instead, as the game also reads. Binary, little-endian:
/// <list type="bullet">
/// <item>+0x00 0x3027 (u32), 0 (u32), version 1 (u16), a float, the metadata count (u32), the dependency count (u32), where the
/// strings are (u32), the root element count (u16), the animation count (u16);</item>
/// <item>+0x1E the dependencies: a kind (u8, 0 a texture file), a name; the metadata: a key and a value; then the elements depth
/// first: a name, a type, the child count (u16), a byte, where its own properties are (u32), the variant count (u8) and per variant
/// a resolution's name and where its properties are (u32); a property list is a value type (u8, 0 ends it), the name's hash
/// (u32, <see cref="Bytes.Hash"/>) and the value (1 an int, 2 an unsigned int, 3 a float, 4 a string: 4 bytes; 5 a byte; 6 three
/// floats; 7 two floats); the animations follow;</item>
/// <item>the strings: their count (u32), the text's size (u32), each one's offset (u32), the text (NUL after each).</item>
/// </list>
/// Every name above is a string's number in that table.
/// </summary>
public sealed class InterfaceDocument
{
	public const uint Signature = 0x3027;

	public sealed record Property( int Type, uint Hash, string Resolution, string Text, float[] Numbers );
	public sealed record Element( string Name, string Type, List<Property> Properties, List<Element> Children );

	public List<string> Strings { get; } = new();
	public List<(int Kind, string Name)> Dependencies { get; } = new();
	public List<(string Key, string Value)> Metadata { get; } = new();
	public List<Element> Roots { get; } = new();
	public int Animations { get; private set; }

	/// <summary>
	/// The properties' names, as Guerrilla's XML documents write them, and clip_enabled (as Armageddon's scripts set it): every name
	/// the binary documents of both editions use but four (e4e85795, 93ef6703, 7f0b2a26, 080c1ab0).
	/// </summary>
	public static readonly string[] PropertyNames =
	{
		"alpha", "anchor", "app_visible", "auto_offset", "clip_enabled", "clip_size", "custom_source_coords", "depth", "font", "horz_align", "image",
		"leading", "line_frame_e", "line_frame_m", "line_frame_w", "mask", "offset", "render_mode", "rotation", "scale", "source_nw", "source_se",
		"text_scale", "text_tag", "tint", "vert_align", "visible", "word_wrap", "wrap_width",
	};

	public static bool IsBinary( byte[] data ) => data.Length >= 4 && BitConverter.ToUInt32( data, 0 ) == Signature;

	public static InterfaceDocument Read( byte[] data )
	{
		if ( !IsBinary( data ) || data.Length < 0x1E ) throw new InvalidDataException( "not a binary interface document" );
		int version = BitConverter.ToUInt16( data, 8 );
		if ( version != 1 ) throw new InvalidDataException( $"interface document version {version}; only version 1 is known" );
		var document = new InterfaceDocument { Animations = BitConverter.ToUInt16( data, 0x1C ) };
		int metadata = (int)BitConverter.ToUInt32( data, 0x0E ), dependencies = (int)BitConverter.ToUInt32( data, 0x12 );
		int stringsAt = (int)BitConverter.ToUInt32( data, 0x16 ), roots = BitConverter.ToUInt16( data, 0x1A );

		int count = (int)BitConverter.ToUInt32( data, stringsAt ), textAt = stringsAt + 8 + 4 * count;
		for ( int i = 0; i < count; i++ )
		{
			int start = textAt + (int)BitConverter.ToUInt32( data, stringsAt + 8 + 4 * i ), end = Array.IndexOf( data, (byte)0, start );
			document.Strings.Add( Encoding.Latin1.GetString( data, start, end - start ) );
		}
		string String( int at ) => document.Strings[(int)BitConverter.ToUInt32( data, at )];

		int p = 0x1E;
		for ( int i = 0; i < dependencies; i++, p += 5 ) document.Dependencies.Add( (data[p], String( p + 1 )) );
		for ( int i = 0; i < metadata; i++, p += 8 ) document.Metadata.Add( (String( p ), String( p + 4 )) );

		int Properties( int at, string resolution, List<Property> into )
		{
			while ( true )
			{
				int type = data[at++];
				if ( type == 0 ) return at;
				uint hash = BitConverter.ToUInt32( data, at );
				at += 4;
				float Float( int k ) => BitConverter.ToSingle( data, at + 4 * k );
				into.Add( type switch
				{
					1 => new Property( type, hash, resolution, null, new float[] { BitConverter.ToInt32( data, at ) } ),
					2 => new Property( type, hash, resolution, null, new float[] { BitConverter.ToUInt32( data, at ) } ),
					3 => new Property( type, hash, resolution, null, new[] { Float( 0 ) } ),
					4 => new Property( type, hash, resolution, String( at ), null ),
					5 => new Property( type, hash, resolution, null, new float[] { data[at] } ),
					6 => new Property( type, hash, resolution, null, new[] { Float( 0 ), Float( 1 ), Float( 2 ) } ),
					7 => new Property( type, hash, resolution, null, new[] { Float( 0 ), Float( 1 ) } ),
					_ => throw new InvalidDataException( $"a property of a type not known ({type}) at 0x{at - 5:X}" ),
				} );
				at += type switch { 5 => 1, 6 => 12, 7 => 8, _ => 4 };
			}
		}
		Element Next()
		{
			string name = String( p ), type = String( p + 4 );
			int children = BitConverter.ToUInt16( data, p + 8 ), ownAt = (int)BitConverter.ToUInt32( data, p + 11 ), variants = data[p + 15];
			p += 16;
			var properties = new List<Property>();
			for ( int v = 0; v < variants; v++, p += 8 ) Properties( (int)BitConverter.ToUInt32( data, p + 4 ), String( p ), properties );
			// Its own properties come last, and its children after them
			p = Properties( ownAt, null, properties );
			var element = new Element( name, type, properties, new List<Element>( children ) );
			for ( int c = 0; c < children; c++ ) element.Children.Add( Next() );
			return element;
		}
		for ( int i = 0; i < roots; i++ ) document.Roots.Add( Next() );
		return document;
	}

	/// <summary>The document as text: what it needs, its metadata, then its elements as an indented tree, each property on a line under its element.</summary>
	public string Listing( IReadOnlyDictionary<uint, string> names, out int unnamed )
	{
		int missing = 0;
		var text = new List<string>();
		foreach ( var (kind, name) in Dependencies ) text.Add( $"needs {(kind == 0 ? "textures" : $"({kind})")} {name}" );
		foreach ( var (key, value) in Metadata ) text.Add( $"{key} = {value}" );
		if ( Animations > 0 ) text.Add( $"{Animations} animations (not listed)" );
		void Write( Element element, int depth )
		{
			string indent = new( '\t', depth );
			text.Add( $"{indent}{element.Type} {element.Name}" );
			foreach ( var property in element.Properties )
			{
				if ( !names.TryGetValue( property.Hash, out var name ) )
				{
					name = $"#{property.Hash:x8}";
					missing++;
				}
				string value = property.Text is { } s ? $"\"{s}\"" : string.Join( " ", property.Numbers.Select( x => x.ToString( "0.####", CultureInfo.InvariantCulture ) ) );
				text.Add( $"{indent}\t{name}{(property.Resolution is null ? "" : $" [{property.Resolution}]")} = {value}" );
			}
			foreach ( var child in element.Children ) Write( child, depth + 1 );
		}
		foreach ( var root in Roots ) Write( root, 0 );
		unnamed = missing;
		return string.Join( '\n', text );
	}

	/// <summary>Every element, depth first.</summary>
	public IEnumerable<Element> Elements()
	{
		var stack = new Stack<Element>( Enumerable.Reverse( Roots ) );
		while ( stack.Count > 0 )
		{
			var element = stack.Pop();
			yield return element;
			for ( int i = element.Children.Count - 1; i >= 0; i-- ) stack.Push( element.Children[i] );
		}
	}
}
