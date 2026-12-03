using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// The pictures of the game's screens (weapons' icons, reticles), each a piece of one of its bigger textures: bitmap_sheets.xtbl says where.
/// </summary>
/// <param name="Sheet">The texture's name.</param>
/// <param name="SheetSize">How wide the texture is that the numbers are for: Re-Mars-tered's is four times as wide, with the Steam Edition's numbers.</param>
public sealed record Picture( string Sheet, int SheetSize, int X, int Y, int Width, int Height )
{
	/// <summary>All of them, by name in lower case.</summary>
	public static Dictionary<string, Picture> Read( string table )
	{
		var pictures = new Dictionary<string, Picture>();
		foreach ( var sheet in Table.Elements( Table.Rows( table ), "BitmapSheets" ) )
		{
			var all = new List<(string Name, int X, int Y, int Width, int Height)>();
			foreach ( var one in Table.Elements( sheet, "Properties" ) )
			{
				int N( string name ) => int.TryParse( Table.First( one, name ), out int value ) ? value : 0;
				all.Add( (Table.First( one, "Name" ).ToLowerInvariant(), N( "StartX" ), N( "StartY" ), N( "ImageWidth" ), N( "ImageHeight" )) );
			}
			if ( all.Count == 0 ) continue;
			// Nothing says how wide the sheet is: the next of 64, 128, ... that all of them fit in
			int size = 64, most = all.Max( x => x.X + x.Width );
			while ( size < most ) size *= 2;
			foreach ( var (name, x, y, width, height) in all )
				if ( width > 0 && height > 0 ) pictures.TryAdd( name, new Picture( Table.First( sheet, "Name" ).ToLowerInvariant(), size, x, y, width, height ) );
		}
		return pictures;
	}
}

/// <summary>One of the pictures, as a texture of its own.</summary>
public class PictureLoader : ResourceLoader<GuerrillaMount>
{
	readonly Picture _picture;
	readonly string _file;
	readonly TextureEntry _sheet;

	/// <param name="file">The .cpeg_pc that has its sheet.</param>
	public PictureLoader( Picture picture, string file, TextureEntry sheet )
	{
		_picture = picture;
		_file = file;
		_sheet = sheet;
	}

	protected override object Load()
	{
		if ( !Host.Find( _file.Replace( ".cpeg_pc", ".gpeg_pc" ), out var archive, out var file ) ) return null;
		int times = _sheet.Width / _picture.SheetSize, width = _picture.Width * times, height = _picture.Height * times;
		// Only the rows of 4 × 4 blocks it is in
		int first = _picture.Y * times / 4 * 4, rows = Math.Min( Bytes.Align( _picture.Y * times + height, 4 ), _sheet.Height ) - first;
		var part = _sheet with { At = _sheet.At + TextureFile.SizeOf( _sheet.Format, _sheet.Width, first, 1 ) * (first > 0 ? 1 : 0), Height = rows, Levels = 1 };
		int size = TextureFile.SizeOf( part.Format, part.Width, part.Height, 1 );
		if ( size < 0 || part.At + size > file.Size ) return null;
		var pixels = PixelBlocks.Read( part.Format, archive.Read( file, part.At, size ), part.Width, part.Height, _picture.X * times, _picture.Y * times - first, width, height );
		return Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( Path ).WithData( pixels ).Finish();
	}
}
