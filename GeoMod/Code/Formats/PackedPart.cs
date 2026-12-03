using System.IO.Compression;

namespace GeoMod.Formats;

/// <summary>
/// A zlib stream that is part of an archive, unpacked as it is read. The streams are never finished and other data follows, which the unpacking must
/// not see; so it reads from a window of the archive that ends where the part does.
/// </summary>
sealed class PackedPart : IDisposable
{
	const int WindowSize = 256 * 1024, Least = 128 * 1024, Step = 32 * 1024;

	readonly Stream _archive;
	readonly byte[] _bytes = new byte[WindowSize];
	readonly MemoryStream _window;
	readonly DeflateStream _unpacked;
	long _left;

	/// <param name="archive">At the part's start.</param>
	/// <param name="size">Its packed size.</param>
	public PackedPart( Stream archive, long size )
	{
		_archive = archive;
		// s&box allows DeflateStream, which is zlib without its first 2 bytes
		_archive.Seek( 2, SeekOrigin.Current );
		_left = Math.Max( size - 2, 0 );
		_window = new MemoryStream( _bytes );
		_window.SetLength( 0 );
		_unpacked = new DeflateStream( _window, CompressionMode.Decompress );
	}

	public int Read( byte[] to, int at, int length )
	{
		MoveWindow();
		return _unpacked.Read( to, at, Math.Min( length, Step ) );
	}

	/// <summary>Far more is always in the window than a step takes.</summary>
	void MoveWindow()
	{
		int unread = (int)(_window.Length - _window.Position), more = (int)Math.Min( WindowSize - unread, _left );
		if ( unread >= Least || more == 0 ) return;
		Array.Copy( _bytes, (int)_window.Position, _bytes, 0, unread );
		_window.SetLength( unread + more );
		_window.Position = 0;
		Archive.Fill( _archive.Read, _bytes, unread, more );
		_left -= more;
	}

	public void Dispose()
	{
		_unpacked.Dispose();
		_window.Dispose();
	}
}
