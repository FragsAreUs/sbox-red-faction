using System.Globalization;
using System.Text.RegularExpressions;

namespace GeoMod.Armageddon;

/// <summary>
/// The game's tables of characters: character.xtbl (each one's mesh and skeleton) and each one's &lt;name&gt;_var.xtbl, the variants of it and
/// which parts of its mesh each shows; and items_3d.xtbl, for the clothes they wear.
/// </summary>
public sealed class CharacterTable
{
	public sealed record Variant( string Name, List<int> Parts );

	/// <summary>A cape or the like: a mesh of its own, whose skeleton shares some bones with its wearer's.</summary>
	public sealed record Clothing( string Mesh, string Rig );

	sealed record Entry( string Name, string Mesh, string Rig, List<Clothing> Clothes, List<string> Sets );

	readonly List<Entry> _entries = new();
	/// <summary>The animation sets made for a mesh, by it.</summary>
	readonly Dictionary<string, List<string>> _setsFor = new();
	readonly Func<string, string> _read;

	/// <param name="read">A table's text by its file name, or null.</param>
	public CharacterTable( Func<string, string> read )
	{
		_read = read;
		var clothing = new Dictionary<string, Clothing>();
		foreach ( var item in Elements( Rows( read( "items_3d.xtbl" ) ), "Item" ) )
		{
			string mesh = First( First( item, "character_mesh" ), "Filename" ), rig = First( First( item, "rig" ), "Filename" );
			if ( mesh.Length > 0 && rig.Length > 0 && Elements( item, "Flag" ).Contains( "inherit_bone_transforms" ) )
				clothing.TryAdd( First( item, "Name" ), new Clothing( WithoutEnding( mesh ), WithoutEnding( rig ) ) );
		}

		foreach ( var character in Elements( Rows( read( "character.xtbl" ) ), "Character" ) )
		{
			string name = First( character, "Name" ), mesh = First( First( character, "Model" ), "Filename" ), rig = First( First( character, "Rig" ), "Filename" );
			if ( name.Length == 0 || mesh.Length == 0 ) continue;

			var clothes = new List<Clothing>();
			foreach ( var prop in Elements( First( character, "Props" ), "Prop" ).Where( x => First( x, "Chance" ) != "0" ) )
				foreach ( var item in Elements( prop, "Item" ).Where( x => First( x, "Chance" ) != "0" ) )
					if ( clothing.TryGetValue( First( item, "Name" ), out var worn ) && !clothes.Contains( worn ) ) clothes.Add( worn );
			_entries.Add( new Entry( name, WithoutEnding( mesh ), WithoutEnding( rig ), clothes, SetsOf( character ) ) );
		}

		foreach ( var set in Elements( Rows( read( "anim_set_filenames.xtbl" ) ), "Anim_Set_Filename" ) )
		{
			string name = First( set, "Name" ), mesh = WithoutEnding( First( set, "Default_model" ) );
			if ( name.Length == 0 || mesh.Length == 0 ) continue;
			if ( !_setsFor.TryGetValue( mesh, out var sets ) ) _setsFor[mesh] = sets = new();
			sets.Add( name );
		}
	}

	/// <summary>The skeletons the characters with this mesh have, each once.</summary>
	public IEnumerable<string> Rigs( string mesh ) => _entries.Where( x => x.Mesh == mesh && x.Rig.Length > 0 ).Select( x => x.Rig ).Distinct();

	/// <summary>What the characters with this mesh wear: the one with the mesh's own name, else the first that wears anything.</summary>
	public List<Clothing> Clothes( string mesh ) =>
		_entries.Where( x => x.Mesh == mesh && x.Clothes.Count > 0 ).OrderBy( x => x.Name == mesh ? 0 : 1 ).FirstOrDefault()?.Clothes ?? new();

	/// <summary>
	/// The animation sets of the characters with this mesh, those of the one with the mesh's own name first, then those made for the mesh itself.
	/// </summary>
	public List<string> Sets( string mesh )
	{
		var sets = new List<string>();
		foreach ( var entry in _entries.Where( x => x.Mesh == mesh ).OrderBy( x => x.Name == mesh ? 0 : 1 ) ) sets.AddRange( entry.Sets );
		if ( _setsFor.TryGetValue( mesh, out var made ) ) sets.AddRange( made );
		return sets.Distinct().ToList();
	}

	/// <summary>A character's animation sets, the one it has most often first. Each is in an element with the same name as its own.</summary>
	static List<string> SetsOf( string character )
	{
		var sets = new List<(string Name, float Chance)>();
		foreach ( Match match in Regex.Matches( First( character, "Animation_Sets" ), "<Animation_Set>([^<]+)</Animation_Set>(?:\\s*<Chance>([^<]*)<)?" ) )
			sets.Add( (match.Groups[1].Value.Trim(), float.TryParse( match.Groups[2].Value, CultureInfo.InvariantCulture, out float chance ) ? chance : 1) );
		return sets.Where( x => x.Name.Length > 0 ).OrderByDescending( x => x.Chance ).Select( x => x.Name ).ToList();
	}

	/// <summary>Whether a mesh is something characters wear.</summary>
	public bool IsClothing( string mesh ) => _entries.Any( x => x.Clothes.Any( y => y.Mesh == mesh ) );

	/// <summary>
	/// The variants of the characters with this mesh, those of the character with the mesh's own name first. Empty if it has none.
	/// </summary>
	public List<Variant> Variants( string mesh )
	{
		var variants = new List<Variant>();
		foreach ( var entry in _entries.Where( x => x.Mesh == mesh ).OrderBy( x => x.Name == mesh ? 0 : 1 ) )
			foreach ( var variant in Elements( Rows( _read( entry.Name + "_var.xtbl" ) ), "Variant" ) )
			{
				var parts = Elements( First( variant, "VisibleVIDs" ), "VID" ).Select( x => int.TryParse( x, out int id ) ? id : -1 ).ToList();
				variants.Add( new Variant( First( variant, "Name" ), parts ) );
			}
		return variants;
	}

	/// <summary>A table's rows, without the description of its columns after them.</summary>
	static string Rows( string table ) => table is null ? "" : First( table, "Table" );

	public static IEnumerable<string> Elements( string text, string name ) =>
		Regex.Matches( text, $"<{name}>(.*?)</{name}>", RegexOptions.Singleline ).Select( x => x.Groups[1].Value.Trim() );

	public static string First( string text, string name ) => Elements( text, name ).FirstOrDefault() ?? "";

	public static string WithoutEnding( string file ) => (file.Contains( '.' ) ? file.Substring( 0, file.LastIndexOf( '.' ) ) : file).ToLowerInvariant();
}
