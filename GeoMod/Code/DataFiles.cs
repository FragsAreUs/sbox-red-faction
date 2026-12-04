using System.Text;
using GeoMod.Formats;

namespace GeoMod;

/// <summary>
/// What a game's rules, places, texts and screens are made of, as it is: every table (mount://&lt;game&gt;/tables/&lt;name&gt;.xtbl), and the files game
/// code reads by itself (mount://&lt;game&gt;/data/&lt;name&gt;). data.txt lists them all.
/// </summary>
public static class DataFiles
{
	/// <summary>Files that are text: scripts, music, times of day and lists.</summary>
	static readonly string[] s_texts = { ".scriptx", ".lua", ".mtbl", ".dtodx", ".gtodx", ".vint_proj", ".blend_treex", ".txt" };

	/// <summary>Activities' and missions' places, zones' objects and which district is where, texts, screens and fonts, effects, decals' materials, skeletons, animations and how cloth swings, ways.</summary>
	static readonly string[] s_others =
	{
		".layer_pc", ".rfgzone_pc", ".smsk_pc", ".fsmib", ".le_strings", ".rfglocatext", ".vint_doc", ".vf3_pc", ".cefct_pc", ".gefct_pc", ".mat_pc",
		".rig_pc", ".anim_pc", ".sim_pc", ".morph_pc", ".cmorph_pc", ".gmorph_pc", ".xgs_pc", ".navdata_pc", ".vad_pc", ".ctdg_pc",
	};

	/// <summary>Lists them in a mount. Returns how many tables and how many others there are.</summary>
	public static (int Tables, int Files) Add( GeoModMount mount, MountContext context )
	{
		var tables = mount.FilesNamed( "", ".xtbl" );
		foreach ( var table in tables ) context.Add( ResourceType.Text, $"tables/{table}", new DataTextLoader( table ) );
		var listed = tables.Select( x => "tables/" + x ).ToList();
		int files = 0;
		foreach ( var end in s_texts )
			foreach ( var file in mount.FilesNamed( "", end ) )
			{
				context.Add( ResourceType.Text, $"data/{file}", new DataTextLoader( file ) );
				listed.Add( "data/" + file );
				files++;
			}
		foreach ( var end in s_others )
			foreach ( var file in mount.FilesNamed( "", end ) )
			{
				// One has no name
				if ( file.Length == end.Length ) continue;
				context.Add( ResourceType.Binary, $"data/{file}", new DataFileLoader( file ) );
				listed.Add( "data/" + file );
				files++;
			}
		context.Add( ResourceType.Text, "data.txt", new TextLoader( string.Join( '\n', listed.OrderBy( x => x ) ) ) );
		return (tables.Count, files);
	}

	/// <summary>A file's text.</summary>
	public static string Text( byte[] file ) => file is null ? null : Encoding.UTF8.GetString( file ).TrimStart( '﻿' );
}

/// <summary>Text made when it is first asked for.</summary>
public class ListingLoader : ResourceLoader<GeoModMount>
{
	readonly Func<string> _make;

	public ListingLoader( Func<string> make ) => _make = make;

	protected override object Load() => _make();
}

/// <summary>A file that is text.</summary>
public class DataTextLoader : ResourceLoader<GeoModMount>
{
	readonly string _file;

	public DataTextLoader( string file ) => _file = file;

	protected override object Load() => DataFiles.Text( Host.ReadFile( _file ) );
}

/// <summary>A file as it is.</summary>
public class DataFileLoader : ResourceLoader<GeoModMount>
{
	readonly string _file;

	public DataFileLoader( string file ) => _file = file;

	protected override object Load() => Host.ReadFile( _file );
}
