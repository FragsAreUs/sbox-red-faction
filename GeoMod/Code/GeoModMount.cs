using GeoMod.Formats;

namespace GeoMod;

/// <summary>
/// What the two Geo-Mod games share: their archives (build/pc/cache/*.vpp_pc), found through Steam, with every file in them
/// by its name. Files are read when a resource needs them; opening an archive reads its list only.
/// </summary>
/// <remarks>Code here must pass s&amp;box's code rules: no StringBuilder, FileStream or ZLibStream, for some.</remarks>
public abstract class GeoModMount : BaseGameMount
{
	const string Cache = "build/pc/cache";

	/// <summary>Steam app this game is installed with.</summary>
	protected abstract long AppId { get; }

	public override long? SteamAppId => AppId;

	BaseFileSystem _files;

	/// <summary>Every file in the archives, by lower-case name; the first archive that has a name keeps it.</summary>
	readonly Dictionary<string, (Archive Archive, ArchiveFile File)> _index = new();

	protected override void Initialize( InitializeContext context )
	{
		if ( !context.IsAppInstalled( AppId ) ) return;
		_files = context.GetFileSystem( AppId );
		IsInstalled = _files is not null && _files.DirectoryExists( Cache );
	}

	/// <summary>Whether an archive's containers are looked into as well: files in the others can't be found by name.</summary>
	protected abstract bool HasContainers( string archive );

	/// <summary>A file was found, under a name no archive before had.</summary>
	protected abstract void Found( string name );

	/// <summary>Lists every archive's files. Returns how many archives were read and how many couldn't be.</summary>
	protected (int Read, int Failed) ReadArchives()
	{
		_index.Clear();
		int read = 0, failed = 0;
		foreach ( var file in _files.FindFile( Cache, "*.vpp_pc" ).OrderBy( x => x ) )
		{
			try
			{
				var path = $"{Cache}/{file}";
				var archive = new Archive( () => _files.OpenRead( path ) );
				Index( archive );
				if ( HasContainers( file.ToLowerInvariant() ) )
					foreach ( var container in archive.Files )
						if ( container.Name.EndsWith( ".str2_pc", StringComparison.OrdinalIgnoreCase ) ) Index( archive.Container( container ) );
				read++;
			}
			catch ( Exception e )
			{
				failed++;
				Log.Warning( $"{file}: {e.Message}" );
			}
		}
		return (read, failed);
	}

	void Index( Archive archive )
	{
		foreach ( var entry in archive.Files )
		{
			var name = entry.Name.ToLowerInvariant();
			if ( _index.TryAdd( name, (archive, entry) ) ) Found( name );
		}
	}

	/// <summary>A file's bytes, or null if no archive has it.</summary>
	public byte[] ReadFile( string name ) =>
		_index.TryGetValue( name.ToLowerInvariant(), out var found ) ? found.Archive.Read( found.File ) : null;

	/// <summary>Where a file is. False if no archive has it.</summary>
	public bool Find( string name, out Archive archive, out ArchiveFile file )
	{
		bool known = _index.TryGetValue( name.ToLowerInvariant(), out var found );
		(archive, file) = found;
		return known;
	}

	public bool HasFile( string name ) => _index.ContainsKey( name.ToLowerInvariant() );

	/// <summary>A file's size in bytes, 0 if no archive has it.</summary>
	public int SizeOf( string name ) => _index.TryGetValue( name.ToLowerInvariant(), out var found ) ? found.File.Size : 0;

	/// <summary>The archive or container a file is in, or null.</summary>
	public Archive ArchiveOf( string name ) => _index.TryGetValue( name.ToLowerInvariant(), out var found ) ? found.Archive : null;

	/// <summary>The files whose names start and end so, in order.</summary>
	public List<string> FilesNamed( string start, string end ) =>
		_index.Keys.Where( x => x.StartsWith( start ) && x.EndsWith( end ) ).OrderBy( x => x ).ToList();

	protected static string BaseName( string file ) => file.Substring( 0, file.LastIndexOf( '.' ) );
}

/// <summary>A text made while mounting.</summary>
public class TextLoader : ResourceLoader<GeoModMount>
{
	readonly string _text;

	public TextLoader( string text ) => _text = text;

	protected override object Load() => _text;
}
