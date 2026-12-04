using GeoMod.Formats;

namespace GeoMod;

/// <summary>The first texture of a .cvbm_pc, with its pixels as they are stored.</summary>
public class TextureLoader : ResourceLoader<GeoModMount>
{
	readonly string _file;

	public TextureLoader( string file ) => _file = file;

	protected override object Load() => Read( Host, _file, Path );

	public static Texture Read( GeoModMount mount, string file, string name )
	{
		var read = mount.TakeRead( file.ToLowerInvariant() ) ?? ReadStored( mount, file );
		return read is null ? null : Make( name, read.Entry, read.Pixels, read.Levels );
	}

	public static GeoModMount.StoredTexture ReadStored( GeoModMount mount, string file )
	{
		var entries = TextureFile.Read( mount.ReadFile( file ) );
		return entries.Count > 0 && mount.Find( file.Replace( ".cvbm_pc", ".gvbm_pc" ), out var archive, out var pixels )
			? new( entries[0], Pixels( entries[0], archive, pixels, out int levels ), levels )
			: null;
	}

	/// <summary>A texture's pixels as they are stored, or null if it can't be read.</summary>
	/// <param name="file">The file they are in.</param>
	/// <param name="levels">How many of its mip levels are there: the last may be missing.</param>
	public static byte[] Pixels( TextureEntry entry, Archive archive, ArchiveFile file, out int levels )
	{
		levels = entry.Levels;
		int size = TextureFile.SizeOf( entry.Format, entry.Width, entry.Height, levels );
		while ( size > 0 && levels > 1 && entry.At + size > file.Size )
			size = TextureFile.SizeOf( entry.Format, entry.Width, entry.Height, --levels );
		return size < 0 || entry.At < 0 || entry.At + size > file.Size ? null : archive.Read( file, entry.At, size );
	}

	public static Texture Make( string name, TextureEntry entry, byte[] pixels, int levels )
	{
		if ( pixels is not null && TextureFile.IsNarrow( entry.Format ) )
		{
			pixels = TextureFile.Widened( pixels, entry.Format );
			entry = entry with { Format = TextureEntry.Argb8888 };
		}
		ImageFormat? format = entry.Format switch
		{
			TextureEntry.Dxt1 => ImageFormat.DXT1,
			TextureEntry.Dxt3 => ImageFormat.DXT3,
			TextureEntry.Dxt5 => ImageFormat.DXT5,
			TextureEntry.Argb8888 => ImageFormat.BGRA8888,
			_ => null,
		};
		if ( format is null || pixels is null ) return null;
		return Texture.Create( entry.Width, entry.Height, format.Value )
			.WithName( name )
			.WithData( TextureFile.SmallestFirst( pixels, entry, levels ) )
			.WithMips( levels )
			.WithStaticUsage()  // without this, Finish gives null for a texture with mip levels
			.Finish();
	}
}
