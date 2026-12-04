using GeoMod.Formats;

namespace GeoMod;

/// <summary>
/// What the Geo-Mod games share: their archives (*.vpp_pc in one folder), found through Steam, with every file in them
/// by its name. Files are read when a resource needs them; opening an archive reads its list only.
/// </summary>
/// <remarks>Code here must pass s&amp;box's code rules: no StringBuilder, FileStream or ZLibStream, for some.</remarks>
public abstract class GeoModMount : BaseGameMount
{
	/// <summary>Steam app this game is installed with.</summary>
	protected abstract long AppId { get; }

	/// <summary>The folder its archives are in.</summary>
	protected virtual string Archives => "build/pc/cache";

	public override long? SteamAppId => AppId;

	BaseFileSystem _files;

	/// <summary>Every file in the archives, by lower-case name; the first archive that has a name keeps it, unless it is in a big container.</summary>
	readonly Dictionary<string, (Archive Archive, ArchiveFile File)> _index = new();

	protected override void Initialize( InitializeContext context )
	{
		if ( !context.IsAppInstalled( AppId ) ) return;
		_files = context.GetFileSystem( AppId );
		IsInstalled = _files is not null && _files.DirectoryExists( Archives );
	}

	/// <summary>Whether an archive's containers are looked into as well: files in the others can't be found by name.</summary>
	protected abstract bool HasContainers( string archive );

	/// <summary>A file was found, under a name no archive before had.</summary>
	protected abstract void Found( string name );

	/// <summary>Lists every archive's files. Returns how many archives were read and how many couldn't be.</summary>
	protected (int Read, int Failed) ReadArchives()
	{
		_index.Clear();
		lock ( _ahead )
		{
			_ahead.Clear();
			_used.Clear();
		}
		int read = 0, failed = 0;
		var all = _files.FindFile( Archives, "*.vpp_pc" ).OrderBy( x => x ).ToList();
		var stems = all.Select( Stem ).ToHashSet();
		foreach ( var file in all )
		{
			if ( IsOtherLanguage( Stem( file ), stems ) ) continue;
			try
			{
				var path = $"{Archives}/{file}";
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
		foreach ( var big in _index.Values.Where( x => x.Archive.IsBig ).GroupBy( x => x.Archive ) )
			big.Key.Want( big.Select( x => x.File.Name.ToLowerInvariant() ).ToHashSet() );
		return (read, failed);
	}

	static readonly string[] s_languages = { "_fr", "_de", "_es", "_it", "_ru", "_pl", "_cz" };

	static string Stem( string file ) => file.ToLowerInvariant().Replace( ".vpp_pc", "" );

	/// <summary>Whether an archive has the same files as another in another language: the one without a language is English.</summary>
	static bool IsOtherLanguage( string stem, HashSet<string> all ) => s_languages.Any( x => stem.EndsWith( x ) && all.Contains( stem[..^x.Length] ) );

	void Index( Archive archive )
	{
		foreach ( var entry in archive.Files )
		{
			var name = entry.Name.ToLowerInvariant();
			if ( _index.TryAdd( name, (archive, entry) ) ) Found( name );
			else if ( _index[name].Archive.IsBig && archive.Unpacks < _index[name].Archive.Unpacks ) _index[name] = (archive, entry);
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

	/// <summary>A texture file's first texture and what there is of its pixels.</summary>
	public sealed record StoredTexture( TextureEntry Entry, byte[] Pixels, int Levels );

	/// <summary>The most bytes of textures read ahead that wait to be used.</summary>
	const long MostAhead = 256 * 1024 * 1024;

	/// <summary>The oldest first.</summary>
	readonly List<(string File, StoredTexture Read)> _ahead = new();
	readonly HashSet<string> _used = new();

	/// <summary>Reads textures that will be needed soon, on whichever thread that is called on.</summary>
	/// <param name="files">Their .cvbm_pc, in lower case.</param>
	public void ReadAhead( IEnumerable<string> files )
	{
		foreach ( var file in files.Distinct() )
		{
			lock ( _ahead )
				if ( _used.Contains( file ) || _ahead.Any( x => x.File == file ) || !HasFile( file ) ) continue;
			StoredTexture read;
			try
			{
				read = TextureLoader.ReadStored( this, file );
			}
			catch ( Exception e )
			{
				Log.Warning( $"{file}: {e.Message}" );
				continue;
			}
			if ( read?.Pixels is null ) continue;
			lock ( _ahead )
			{
				if ( _used.Contains( file ) || _ahead.Any( x => x.File == file ) ) continue;
				_ahead.Add( (file, read) );
				while ( _ahead.Count > 1 && _ahead.Sum( x => (long)x.Read.Pixels.Length ) > MostAhead ) _ahead.RemoveAt( 0 );
			}
		}
	}

	/// <summary>A texture that was read ahead, or null. From now on it isn't.</summary>
	public StoredTexture TakeRead( string file )
	{
		lock ( _ahead )
		{
			_used.Add( file );
			int at = _ahead.FindIndex( x => x.File == file );
			if ( at < 0 ) return null;
			var read = _ahead[at].Read;
			_ahead.RemoveAt( at );
			return read;
		}
	}

	protected static string BaseName( string file ) => file.Substring( 0, file.LastIndexOf( '.' ) );
}

/// <summary>A text made while mounting.</summary>
public class TextLoader : ResourceLoader<GeoModMount>
{
	readonly string _text;

	public TextLoader( string text ) => _text = text;

	protected override object Load() => _text;
}
