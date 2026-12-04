using System.Text;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// Guerrilla's texts, fonts and screens, readable: texts/&lt;file&gt;.txt (a line a text: its tag, a tab, the text, in Unicode),
/// fonts/&lt;font&gt;.txt (its letters and where they are on its sheet, textures/&lt;font's texture&gt;) and interface/&lt;screen&gt;.txt
/// (its elements as an indented tree with their properties). The files as they are stay under data/. texts.txt lists them.
/// </summary>
public static class InterfaceFiles
{
	/// <summary>Lists them in a mount. Returns how many texts files, fonts and screens there are.</summary>
	public static (int Texts, int Fonts, int Screens) Add( GeoModMount mount, MountContext context )
	{
		lock ( s_names ) s_names.Remove( mount );
		var listed = new List<string>();
		int texts = 0, fonts = 0, screens = 0;
		var textFiles = mount.FilesNamed( "", ".le_strings" );
		textFiles.AddRange( mount.FilesNamed( "", ".rfglocatext" ) );
		foreach ( var file in textFiles )
		{
			// One has no name
			if ( file.StartsWith( '.' ) ) continue;
			context.Add( ResourceType.Text, $"texts/{Base( file )}.txt", new TextsLoader( file ) );
			listed.Add( $"texts/{Base( file )}.txt" );
			texts++;
		}
		foreach ( var file in mount.FilesNamed( "", ".vf3_pc" ) )
		{
			context.Add( ResourceType.Text, $"fonts/{Base( file )}.txt", new FontLoader( file ) );
			listed.Add( $"fonts/{Base( file )}.txt" );
			fonts++;
		}
		foreach ( var file in mount.FilesNamed( "", ".vint_doc" ) )
		{
			context.Add( ResourceType.Text, $"interface/{Base( file )}.txt", new ScreenLoader( file ) );
			listed.Add( $"interface/{Base( file )}.txt" );
			screens++;
		}
		context.Add( ResourceType.Text, "texts.txt", new TextLoader( string.Join( '\n', listed.OrderBy( x => x ) ) ) );
		return (texts, fonts, screens);
	}

	static string Base( string file ) => file[..file.LastIndexOf( '.' )];

	static readonly Dictionary<GeoModMount, (Dictionary<uint, string> Old, Dictionary<uint, string> Zip)> s_names = new();

	/// <summary>
	/// Names by their hashes, as the texts' tags (both ways of hashing, <see cref="GameText.HashOf"/>) and screens' properties are
	/// kept: every word of the tables, scripts and Guerrilla's XML screens, and the properties' names. Made once a mount, when first
	/// asked for.
	/// </summary>
	public static Dictionary<uint, string> Names( GeoModMount mount, int version )
	{
		lock ( s_names )
		{
			if ( !s_names.TryGetValue( mount, out var names ) )
			{
				names = (new(), new());
				void Add( string word )
				{
					names.Old.TryAdd( GameText.HashOf( word, 2 ), word );
					names.Zip.TryAdd( GameText.HashOf( word, 3 ), word );
				}
				foreach ( var name in InterfaceDocument.PropertyNames ) Add( name );
				foreach ( var end in new[] { ".xtbl", ".lua", ".vint_proj", ".scriptx", ".vint_doc" } )
					foreach ( var file in mount.FilesNamed( "", end ) )
					{
						var bytes = mount.ReadFile( file );
						if ( bytes is null || InterfaceDocument.IsBinary( bytes ) ) continue;
						foreach ( var word in GameText.Words( Encoding.Latin1.GetString( bytes ) ) ) Add( word );
					}
				s_names[mount] = names;
			}
			return version == 3 ? names.Zip : names.Old;
		}
	}
}

/// <summary>A file of texts as lines of a tag (or its hash, #xxxxxxxx, where no word names it), a tab and the text, line breaks as \n.</summary>
public class TextsLoader : ResourceLoader<GeoModMount>
{
	readonly string _file;

	public TextsLoader( string file ) => _file = file;

	protected override object Load()
	{
		var texts = GameText.Read( Host.ReadFile( _file ) );
		var names = InterfaceFiles.Names( Host, texts.Version );
		var (_, language) = GameText.Split( _file );
		// Guerrilla's and Armageddon's own are in their fonts' codes; Re-Mars-tered's are Unicode
		bool codes = texts.Version == 2 && Host is not GuerrillaRemasteredMount;
		var text = new List<string>();
		text.Add( $"{_file}: version {texts.Version}, {texts.Entries.Count} texts{(texts.Missing > 0 ? $" ({texts.Missing} more counted but not in the file)" : "")}, language {language ?? "none"}" );
		foreach ( var (hash, said) in texts.Entries )
		{
			string tag = names.TryGetValue( hash, out var name ) ? name : $"#{hash:x8}";
			string shown = codes ? GameText.Readable( said, language, Host is GeoMod.Armageddon.ArmageddonMount ) : said;
			text.Add( $"{tag}\t{shown.Replace( "\r", "" ).Replace( "\n", "\\n" )}" );
		}
		return string.Join( '\n', text );
	}
}

/// <summary>A font as text (<see cref="GameFont.Listing"/>).</summary>
public class FontLoader : ResourceLoader<GeoModMount>
{
	readonly string _file;

	public FontLoader( string file ) => _file = file;

	protected override object Load() => GameFont.Read( Host.ReadFile( _file ) ).Listing();
}

/// <summary>A screen as text (<see cref="InterfaceDocument.Listing"/>); one kept as XML, as it is.</summary>
public class ScreenLoader : ResourceLoader<GeoModMount>
{
	readonly string _file;

	public ScreenLoader( string file ) => _file = file;

	protected override object Load()
	{
		var bytes = Host.ReadFile( _file );
		if ( !InterfaceDocument.IsBinary( bytes ) ) return DataFiles.Text( bytes );
		var listing = InterfaceDocument.Read( bytes ).Listing( InterfaceFiles.Names( Host, 2 ), out int unnamed );
		return unnamed > 0 ? $"{listing}\n({unnamed} properties' names not known: #hash)\n" : listing;
	}
}
