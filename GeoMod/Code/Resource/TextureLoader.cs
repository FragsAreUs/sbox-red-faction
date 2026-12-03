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
		var entries = TextureFile.Read( mount.ReadFile( file ) );
		return entries.Count > 0 ? Make( name, entries[0], mount.ReadFile( file.Replace( ".cvbm_pc", ".gvbm_pc" ) ) ) : null;
	}

	public static Texture Make( string name, TextureEntry entry, byte[] pixels )
	{
		ImageFormat? format = entry.Format switch
		{
			TextureEntry.Dxt1 => ImageFormat.DXT1,
			TextureEntry.Dxt3 => ImageFormat.DXT3,
			TextureEntry.Dxt5 => ImageFormat.DXT5,
			TextureEntry.Argb8888 => ImageFormat.BGRA8888,
			_ => null,
		};
		int levels = entry.Levels, size = TextureFile.SizeOf( entry.Format, entry.Width, entry.Height, levels );
		while ( pixels is not null && size > 0 && levels > 1 && entry.At + size > pixels.Length )
			size = TextureFile.SizeOf( entry.Format, entry.Width, entry.Height, --levels );
		if ( format is null || pixels is null || size < 0 || entry.At < 0 || entry.At + size > pixels.Length ) return null;
		return Texture.Create( entry.Width, entry.Height, format.Value )
			.WithName( name )
			.WithData( TextureFile.SmallestFirst( pixels, entry, levels ) )
			.WithMips( levels )
			.WithStaticUsage()  // without this, Finish gives null for a texture with mip levels
			.Finish();
	}
}
