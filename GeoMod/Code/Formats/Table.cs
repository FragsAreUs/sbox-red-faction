using System.Text.RegularExpressions;

namespace GeoMod.Formats;

/// <summary>Reading the games' tables (.xtbl), which are XML.</summary>
public static class Table
{
	/// <summary>A table's rows, without the description of its columns after them.</summary>
	public static string Rows( string table ) => table is null ? "" : First( table, "Table" );

	/// <summary>The contents of the elements with this name.</summary>
	public static IEnumerable<string> Elements( string text, string name ) =>
		Regex.Matches( text, $"<{name}>(.*?)</{name}>", RegexOptions.Singleline ).Select( x => x.Groups[1].Value.Trim() );

	/// <summary>The contents of the first element with this name, as <see cref="Elements"/> finds it, without a regular expression: it is asked for often.</summary>
	public static string First( string text, string name )
	{
		if ( string.IsNullOrEmpty( text ) ) return "";
		string open = $"<{name}>", close = $"</{name}>";
		int start = text.IndexOf( open, StringComparison.Ordinal );
		if ( start < 0 ) return "";
		start += open.Length;
		int end = text.IndexOf( close, start, StringComparison.Ordinal );
		return end < 0 ? "" : text.Substring( start, end - start ).Trim();
	}

	/// <summary>The text without the elements with this name.</summary>
	public static string Without( string text, string name ) => Regex.Replace( text, $"<{name}>.*?</{name}>", "", RegexOptions.Singleline );

	public static string WithoutEnding( string file ) => (file.Contains( '.' ) ? file.Substring( 0, file.LastIndexOf( '.' ) ) : file).ToLowerInvariant();
}
