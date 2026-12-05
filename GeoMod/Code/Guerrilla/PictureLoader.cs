using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// The pictures of the game's screens (weapons' icons, reticles), each a piece of one of its bigger textures: bitmap_sheets.xtbl says where.
/// </summary>
/// <param name="Sheet">The texture's name.</param>
/// <param name="SheetSize">How far across its sheet's pictures reach, in the numbers' units: the texture is at least this wide.</param>
/// <param name="SheetHeight">And how far down.</param>
public sealed record Picture( string Sheet, int SheetSize, int X, int Y, int Width, int Height, int SheetHeight )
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
			all.RemoveAll( x => x.Width <= 0 || x.Height <= 0 );
			if ( all.Count == 0 ) continue;
			// Nothing says how big the sheet is, and it needn't be a power of two (the Steam Edition's ui_bms_maps is 384 x 512,
			// ui_bms_fend_00 768 x 384): how far its pictures reach, which the texture holds at some scale (see PictureLoader.Scale)
			int across = all.Max( x => x.X + x.Width ), down = all.Max( x => x.Y + x.Height );
			foreach ( var (name, x, y, width, height) in all )
				pictures.TryAdd( name, new Picture( Table.First( sheet, "Name" ).ToLowerInvariant(), across, x, y, width, height, down ) );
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

	/// <summary>
	/// How many of the texture's pixels a unit of the sheet's numbers is: the most of 1, 2, 4, ... at which all of its pictures still fit in
	/// it across and down; 0 if they don't fit at all. The numbers are the Steam Edition's pixels, so it is 1 there for every sheet, and 4 for
	/// those Re-Mars-tered made four times as big (all of bitmap_sheets.xtbl's but ui_bms_demo, checked over both editions' files).
	/// </summary>
	public static int Scale( Picture picture, TextureEntry sheet )
	{
		if ( picture.SheetSize > sheet.Width || picture.SheetHeight > sheet.Height ) return 0;
		int scale = 1;
		while ( picture.SheetSize * scale * 2 <= sheet.Width && picture.SheetHeight * scale * 2 <= sheet.Height ) scale *= 2;
		return scale;
	}

	protected override object Load()
	{
		int times = Scale( _picture, _sheet );
		if ( times == 0 || !Host.Find( _file.Replace( ".cpeg_pc", ".gpeg_pc" ), out var archive, out var file ) ) return null;
		int width = _picture.Width * times, height = _picture.Height * times;
		// Only the rows of 4 × 4 blocks it is in
		int first = _picture.Y * times / 4 * 4, rows = Math.Min( Bytes.Align( _picture.Y * times + height, 4 ), _sheet.Height ) - first;
		var part = _sheet with { At = _sheet.At + TextureFile.SizeOf( _sheet.Format, _sheet.Width, first, 1 ) * (first > 0 ? 1 : 0), Height = rows, Levels = 1 };
		int size = TextureFile.SizeOf( part.Format, part.Width, part.Height, 1 );
		if ( size < 0 || part.At + size > file.Size ) return null;
		var pixels = PixelBlocks.Read( part.Format, archive.Read( file, part.At, size ), part.Width, part.Height, _picture.X * times, _picture.Y * times - first, width, height );
		return Texture.Create( width, height, ImageFormat.RGBA8888 ).WithName( Path ).WithData( pixels ).Finish();
	}
}
