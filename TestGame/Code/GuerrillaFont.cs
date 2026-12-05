using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// One of Guerrilla's interface fonts (font_numbers, font_body, font_header, font_hudsmall), drawn from its own sheet: the mount's
/// fonts/&lt;font&gt;.txt says where each letter is on it (GeoMod's FontLoader). A letter is cut from the sheet by clipping. Its kerning
/// isn't used yet.
/// </summary>
public sealed class GuerrillaFont
{
	/// <summary>Its sheet in the mount, its letters' height and each letter's place on the sheet and how far it moves on.</summary>
	public string Sheet { get; private init; }
	public float Height { get; private init; }
	readonly Dictionary<char, (int X, int Y, int Width, int Advance)> _letters = new();

	static readonly Dictionary<string, GuerrillaFont> s_fonts = new();
	static string s_edition;

	/// <summary>A font by its name, null until it is read.</summary>
	public static GuerrillaFont Get( string name )
	{
		if ( s_edition != Edition.Ident )
		{
			s_fonts.Clear();
			s_edition = Edition.Ident;
		}
		if ( s_fonts.TryGetValue( name, out var font ) ) return font;
		s_fonts[name] = null;
		_ = Load( name, s_edition );
		return null;
	}

	static async Task Load( string name, string edition )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( edition );
		if ( mount?.GetByPath( $"mount://{edition}/fonts/{name}.txt" ) is not { } loader || await loader.GetOrCreate() is not string listing || s_edition != edition ) return;
		s_fonts[name] = Read( listing );
	}

	/// <summary>
	/// Reads the listing: its first line "VFNT version 2: sheet font_numbers.peg (font_numbers_nobdr.tga), height 33, ...", then a
	/// line a letter: the letter, its code, x, y, width and advance, tab-separated.
	/// </summary>
	static GuerrillaFont Read( string listing )
	{
		var lines = listing.Split( '\n' );
		string first = lines[0];
		int open = first.IndexOf( '(' ), close = first.IndexOf( ')', Math.Max( open, 0 ) );
		string sheet = open >= 0 && close > open ? first[(open + 1)..close] : "";
		if ( sheet.Contains( '.' ) ) sheet = sheet[..sheet.LastIndexOf( '.' )];
		int at = first.IndexOf( "height ", StringComparison.Ordinal );
		float height = at >= 0 && float.TryParse( new string( first[(at + 7)..].TakeWhile( char.IsDigit ).ToArray() ), NumberStyles.Integer, CultureInfo.InvariantCulture, out float value ) ? value : 32;
		var font = new GuerrillaFont { Sheet = $"textures/{sheet.ToLowerInvariant()}", Height = height };
		foreach ( var line in lines.Skip( 2 ) )
		{
			var parts = line.Split( '\t' );
			if ( parts.Length < 6 || !int.TryParse( parts[1], out int code ) ) continue;
			int N( int n ) => int.TryParse( parts[n], out int number ) ? number : 0;
			font._letters.TryAdd( (char)code, (N( 2 ), N( 3 ), N( 4 ), N( 5 )) );
		}
		return font;
	}

	/// <summary>How wide a text is, in the sheet's pixels.</summary>
	public float Width( string text )
	{
		float width = 0;
		foreach ( char letter in text )
			if ( _letters.TryGetValue( letter, out var one ) ) width += one.Advance;
		return width;
	}

	/// <summary>Draws a text with its top left at a point, each sheet pixel this many screen pixels across and down.</summary>
	public void Draw( ref Painter painter, string text, Vector2 topLeft, Vector2 scale, Color tint )
	{
		if ( HudPictures.Get( Sheet ) is not { } sheet ) return;
		var size = new Vector2( sheet.Width, sheet.Height ) * scale;
		float x = topLeft.x;
		foreach ( char letter in text )
		{
			if ( !_letters.TryGetValue( letter, out var one ) ) continue;
			var box = new Rect( x, topLeft.y, one.Width * scale.x, Height * scale.y );
			using ( painter.Scope() )
			{
				painter.Clip( box, default );
				painter.Texture( sheet, new Rect( box.Position - new Vector2( one.X, one.Y ) * scale, size ), tint );
			}
			x += one.Advance * scale.x;
		}
	}

	/// <summary>Draws a text by a point of it: its left, middle or right (align -1, 0, 1) and its middle across its height.</summary>
	public void Draw( ref Painter painter, string text, Vector2 at, float align, Vector2 scale, Color tint )
	{
		float width = Width( text ) * scale.x;
		Draw( ref painter, text, new Vector2( at.x - width * (align + 1) / 2, at.y - Height * scale.y / 2 ), scale, tint );
	}
}
