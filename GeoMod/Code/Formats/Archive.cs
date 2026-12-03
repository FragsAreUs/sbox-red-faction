using System.IO.Compression;

namespace GeoMod.Formats;

/// <summary>
/// A .vpp_pc archive, or a .str2_pc container inside one (version 3 is Guerrilla's, 6 is Armageddon's). Opening it reads its
/// list of files only; each file is read when asked for.
/// </summary>
/// <remarks>
/// 0x000: magic, version; 0x14C: flags (1 compressed, 2 condensed); 0x154: file count; 0x15C: directory
/// size; 0x160: names size; 0x168: compressed data size. 0x800: the directory, a row a file: where its
/// name is, 0, where its data is, a name hash (version 3 only), size, compressed size, 0. Then the names and the data, each
/// on a 2 KB boundary. In a compressed archive each file is a zlib stream of its own on a 2 KB boundary; in
/// a condensed one the whole data is one stream, or none. The streams are never finished, so they are read by size.
/// </remarks>
public sealed class Archive
{
	const uint Magic = 0x51890ACE;
	const uint GuerrillaVersion = 3, ArmageddonVersion = 6;
	const int BlockSize = 0x800;
	const uint Compressed = 1, Condensed = 2;

	// Far above anything the games have, so a damaged archive can't ask for a huge read
	const int MostFiles = 100_000;
	const int MostNameBytes = 16 * 1024 * 1024;
	const int MostFileBytes = 256 * 1024 * 1024;

	/// <summary>How much unpacked data of containers is kept, all together. Of a container with more (Re-Mars-tered's have up to 350 MB) only the textures that are nowhere else are.</summary>
	const long MostKept = 96 * 1024 * 1024;

	static readonly List<Archive> Kept = new();

	readonly Func<Stream> _open;
	readonly long _start;
	readonly uint _dataSize;
	byte[] _unpacked;
	/// <summary>Where the files of a big container are that are kept, one after another.</summary>
	Dictionary<string, long> _keptAt;
	HashSet<string> _textures = new();
	readonly uint _flags;
	readonly long _dataAt;
	readonly int _condensedSize;

	public IReadOnlyList<ArchiveFile> Files { get; }

	/// <summary>How many bytes may have to be unpacked to read one of its files; 0 if each is by itself.</summary>
	public long Unpacks => (_flags & Compressed) != 0 && (_flags & Condensed) != 0 ? _dataSize : 0;

	/// <summary>Whether that is too much to keep: anything that is elsewhere too is better read there.</summary>
	public bool IsBig => Unpacks > MostKept;

	/// <summary>Says which of a big container's textures are wanted from it, by their lower-case names: one unpacking does for them all.</summary>
	public void Want( HashSet<string> textures )
	{
		lock ( Kept )
		{
			_textures = textures;
			_keptAt = null;
			_unpacked = null;
			Kept.Remove( this );
		}
	}

	/// <param name="open">Opens the archive; called again for each file read.</param>
	/// <param name="start">Where it starts, for a container inside an uncompressed archive.</param>
	public Archive( Func<Stream> open, long start = 0 )
	{
		_open = open;
		_start = start;
		using var archive = open();

		var header = Read( archive, 0, BlockSize );
		if ( Bytes.U32( header, 0 ) != Magic ) throw new InvalidDataException( "not a packfile" );
		uint version = Bytes.U32( header, 4 );
		if ( version is not (GuerrillaVersion or ArmageddonVersion) ) throw new InvalidDataException( $"packfile version {version}" );
		int entrySize = version == GuerrillaVersion ? 28 : 24;
		int sizeAt = version == GuerrillaVersion ? 16 : 12;

		_flags = Bytes.U32( header, 0x14C );
		_dataSize = Bytes.U32( header, 0x164 );
		_condensedSize = Bytes.I32( header, 0x168 );
		int count = Bytes.I32( header, 0x154 );
		int directorySize = Bytes.I32( header, 0x15C );
		int namesSize = Bytes.I32( header, 0x160 );
		if ( count < 0 || count > MostFiles || directorySize < count * entrySize || directorySize > MostFiles * entrySize + BlockSize )
			throw new InvalidDataException( $"{count} files in a directory of {directorySize} bytes" );
		if ( namesSize < 0 || namesSize > MostNameBytes )
			throw new InvalidDataException( $"{namesSize} bytes of names" );

		var directory = Read( archive, BlockSize, directorySize );
		long namesAt = BlockSize + Bytes.Align( (long)directorySize, BlockSize );
		var names = Read( archive, namesAt, namesSize );
		_dataAt = namesAt + Bytes.Align( (long)namesSize, BlockSize );

		var files = new List<ArchiveFile>( count );
		long stored = _dataAt, started = 0;
		bool separate = (_flags & (Compressed | Condensed)) == Compressed;
		for ( int i = 0; i < count; i++ )
		{
			int e = i * entrySize;
			long offset = started + Bytes.U32( directory, e + 8 );
			if ( files.Count > 0 && files[^1].At - offset > int.MaxValue )
			{
				// Past 4 GB the places start from 0 again
				started += 1L << 32;
				offset += 1L << 32;
			}
			int size = Bytes.I32( directory, e + sizeAt ), compressed = Bytes.I32( directory, e + sizeAt + 4 );
			files.Add( new ArchiveFile( Bytes.Name( names, Bytes.I32( directory, e ) ), size, compressed, separate ? stored : offset ) );
			if ( separate ) stored += Bytes.Align( (long)compressed, BlockSize );
		}
		Files = files;
	}

	/// <summary>A file's bytes.</summary>
	public byte[] Read( ArchiveFile file ) => Read( file, 0, file.Size );

	/// <summary>Part of a file's bytes: some files are far larger than what is wanted of them.</summary>
	public byte[] Read( ArchiveFile file, int from, int length )
	{
		if ( file.Size < 0 || length > MostFileBytes ) throw new InvalidDataException( $"{file.Name} is {file.Size} bytes" );
		if ( from < 0 || length < 0 || from > file.Size - length ) throw new InvalidDataException( $"{file.Name} has no {length} bytes at {from}" );
		using var archive = _open();

		if ( (_flags & Compressed) == 0 ) return Read( archive, _dataAt + file.At + from, length );
		if ( (_flags & Condensed) == 0 ) return Unpack( Read( archive, file.At, Within( file.Compressed ) ), from, length );
		return ReadCondensed( archive, file, from, length );
	}

	/// <summary>The container a file of this archive is, read where it lies.</summary>
	public Archive Container( ArchiveFile file ) =>
		(_flags & Compressed) == 0 ? new Archive( _open, _start + _dataAt + file.At ) : throw new InvalidDataException( $"{file.Name} is in a compressed archive" );

	/// <summary>A file of a condensed archive. All its data is unpacked at once, and kept for the next files for a while.</summary>
	byte[] ReadCondensed( Stream archive, ArchiveFile file, int from, int length )
	{
		if ( IsBig && !IsKept( file ) )
		{
			using var packed = Packed( archive );
			return Unpack( packed.Read, file.At + from, length );
		}
		byte[] all;
		// Whoever wants it while another thread unpacks it waits for that
		lock ( _turn )
		{
			lock ( Kept ) all = _unpacked;
			all ??= IsBig ? UnpackKept( archive ) : Unpack( Read( archive, _dataAt, Within( _condensedSize ) ), 0, (int)_dataSize );
			lock ( Kept )
			{
				_unpacked = all;
				Kept.Remove( this );
				Kept.Add( this );
				while ( Kept.Count > 1 && Kept.Sum( x => (long)x._unpacked.Length ) > MostKept )
				{
					Kept[0]._unpacked = null;
					Kept.RemoveAt( 0 );
				}
			}
		}
		long at = !IsBig ? file.At : KeptAt.TryGetValue( file.Name, out long to ) ? to : -1;
		if ( at < 0 || at + file.Size > all.Length ) throw new InvalidDataException( $"{file.Name} runs past its container's end" );
		var bytes = new byte[length];
		Array.Copy( all, at + from, bytes, 0, length );
		return bytes;
	}

	static bool IsTexture( ArchiveFile file ) => file.Name.EndsWith( ".gvbm_pc", StringComparison.OrdinalIgnoreCase ) || file.Name.EndsWith( ".gpeg_pc", StringComparison.OrdinalIgnoreCase );

	readonly object _turn = new();

	bool IsKept( ArchiveFile file ) => !IsTexture( file ) || _textures.Contains( file.Name.ToLowerInvariant() );

	Dictionary<string, long> KeptAt
	{
		get
		{
			if ( _keptAt is { } known ) return known;
			var places = new Dictionary<string, long>();
			long at = 0;
			foreach ( var file in Files.Where( IsKept ) )
			{
				places.TryAdd( file.Name, at );
				at += file.Size;
			}
			return _keptAt = places;
		}
	}

	/// <summary>The files of a big container that are kept, one after another.</summary>
	byte[] UnpackKept( Stream archive )
	{
		var files = Files.Where( IsKept ).ToList();
		var bytes = new byte[Within( (int)Math.Min( files.Sum( x => (long)x.Size ), int.MaxValue ) )];
		using var packed = Packed( archive );
		long done = 0;
		int to = 0;
		foreach ( var file in files )
		{
			if ( file.At < done || file.Size < 0 ) throw new InvalidDataException( $"{file.Name} isn't after the file before" );
			Skip( packed.Read, file.At - done );
			Fill( packed.Read, bytes, to, file.Size );
			done = file.At + file.Size;
			to += file.Size;
		}
		return bytes;
	}

	/// <summary>A container's data.</summary>
	PackedPart Packed( Stream archive )
	{
		archive.Seek( _start + _dataAt, SeekOrigin.Begin );
		return new PackedPart( archive, _condensedSize );
	}

	static int Within( int size ) =>
		size >= 0 && size <= MostFileBytes ? size : throw new InvalidDataException( $"{size} compressed bytes" );

	/// <summary>Part of a zlib stream: s&amp;box allows DeflateStream, which is zlib without its first 2 bytes.</summary>
	static byte[] Unpack( byte[] packed, long skip, int size )
	{
		if ( packed.Length < 2 ) throw new InvalidDataException( "no compressed data" );
		using var memory = new MemoryStream( packed, 2, packed.Length - 2 );
		using var stream = new DeflateStream( memory, CompressionMode.Decompress );
		return Unpack( stream.Read, skip, size );
	}

	/// <summary>Reads some of what is asked for; 0 at the end.</summary>
	internal delegate int Reader( byte[] to, int at, int length );

	static byte[] Unpack( Reader packed, long skip, int size )
	{
		Skip( packed, skip );
		var bytes = new byte[size];
		Fill( packed, bytes, 0, size );
		return bytes;
	}

	static void Skip( Reader read, long skip )
	{
		if ( skip <= 0 ) return;
		var passed = new byte[0x8000];
		while ( skip > 0 )
		{
			int some = read( passed, 0, (int)Math.Min( skip, passed.Length ) );
			if ( some <= 0 ) throw new InvalidDataException( "the compressed data ends early" );
			skip -= some;
		}
	}

	byte[] Read( Stream stream, long at, int length )
	{
		stream.Seek( _start + at, SeekOrigin.Begin );
		var bytes = new byte[length];
		Fill( stream.Read, bytes, 0, length );
		return bytes;
	}

	internal static void Fill( Reader read, byte[] bytes, int to, int length )
	{
		int done = 0;
		while ( done < length )
		{
			int some = read( bytes, to + done, length - done );
			if ( some <= 0 ) throw new InvalidDataException( $"the data ends after {done} of {length} bytes" );
			done += some;
		}
	}
}

/// <param name="At">Where its data is: in the archive if it is compressed on its own, else in the data.</param>
public readonly record struct ArchiveFile( string Name, int Size, int Compressed, long At );
