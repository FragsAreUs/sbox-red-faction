using System.Text.RegularExpressions;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// The game's weapons: weapons.xtbl with the things they are made of (items_3d.xtbl), the blows struck with them (melee.xtbl) and how they shake the
/// camera (camera_shake.xtbl).
/// </summary>
public static class WeaponTable
{
	/// <summary>A thing that is hung on another, such as a gun's magazine.</summary>
	/// <param name="Tag">The place on the other; empty: it isn't there until an animation puts it somewhere.</param>
	/// <param name="Type">What animations call it: clip, ammo, accessory_misc.</param>
	public sealed record Part( string Name, string Tag, string Type );

	/// <summary>A thing: a mesh that doesn't bend, or one with a skeleton.</summary>
	/// <param name="Bending">The mesh's file without its ending; empty if it has no skeleton.</param>
	/// <param name="Set">Its animations.</param>
	public sealed record Thing( string Name, string Mesh, string Bending, string Rig, string Set, List<Part> Parts );

	public sealed record Weapon( string Name, string Row, Thing Thing );

	/// <summary>Every thing that has a mesh, by its name in lower case.</summary>
	/// <param name="read">A table's text by its file name, or null.</param>
	/// <param name="has">Whether the game has a file.</param>
	public static Dictionary<string, Thing> Things( Func<string, string> read, Func<string, bool> has )
	{
		var things = new Dictionary<string, Thing>();
		foreach ( var item in Table.Elements( Table.Rows( read( "items_3d.xtbl" ) ), "Item" ) )
		{
			var parts = Table.Elements( Table.First( item, "Props" ), "Prop" )
				.Select( x => new Part( Table.First( x, "Name" ).ToLowerInvariant(), Table.First( x, "Attach_tag" ).ToLowerInvariant(), Table.First( x, "Type" ).ToLowerInvariant() ) ).ToList();
			var own = Table.Without( item, "Props" );
			string mesh = FileOf( own, "Mesh" ), bending = FileOf( own, "character_mesh" ), rig = FileOf( own, "rig" );
			if ( !has( bending + ".ccmesh_pc" ) || !has( rig + ".rig_pc" ) ) bending = rig = "";
			if ( bending.Length == 0 && !has( mesh + ".csmesh_pc" ) ) continue;
			var name = Table.First( own, "Name" ).ToLowerInvariant();
			things.TryAdd( name, new Thing( name, mesh, bending, rig, Table.First( own, "Anim_set" ).ToLowerInvariant(), parts ) );
		}
		return things;
	}

	static string FileOf( string element, string name ) => Table.WithoutEnding( Table.First( Table.First( element, name ), "Filename" ) );

	/// <summary>Those held in the campaign: not multiplayer's, turrets', bombs that fall from the air or ones for testing.</summary>
	/// <param name="turrets">Instead the turrets' (Category Entries:Turrets), on vehicles and standing; their things are among items/ (see ModelMount).</param>
	public static List<Weapon> Weapons( Func<string, string> read, Dictionary<string, Thing> things, bool turrets = false )
	{
		var weapons = new Dictionary<string, Weapon>();
		foreach ( var row in Table.Elements( Table.Rows( read( "weapons.xtbl" ) ), "Weapon" ) )
		{
			string name = Table.First( row, "Name" ).ToLowerInvariant(), of = Table.First( row, "Category" );
			if ( of.Contains( "Turret" ) != turrets || of.Contains( "MP " ) || of.Contains( "AirBomb" ) || name.EndsWith( "_debug" ) || name.StartsWith( "flag_" ) ) continue;
			if ( things.TryGetValue( Table.First( row, "Item_3d" ).ToLowerInvariant(), out var thing ) ) weapons.TryAdd( name, new Weapon( name, row, thing ) );
		}
		return weapons.Values.ToList();
	}

	/// <summary>Everything there has to be a model of: the weapons' things, what hangs on those and what they shoot or throw.</summary>
	public static List<Thing> Models( List<Weapon> weapons, Dictionary<string, Thing> things )
	{
		var models = new List<Thing>();
		void Add( Thing thing )
		{
			if ( thing is null || models.Contains( thing ) ) return;
			models.Add( thing );
			foreach ( var part in thing.Parts ) Add( things.GetValueOrDefault( part.Name ) );
		}
		foreach ( var weapon in weapons )
		{
			Add( weapon.Thing );
			Add( things.GetValueOrDefault( Table.First( Table.First( weapon.Row, "Projectile_Info" ), "Model" ).ToLowerInvariant() ) );
		}
		return models;
	}

	/// <summary>
	/// The weapons for game code (mount://rfg/weapons.txt): blocks of lines, their parts with tabs between, all names in lower case.
	///   weapon, its name; then for each number or name of its row in weapons.xtbl a line: the name of the column, with those it is in before it
	///   and / between (damage_scaling_max/npc_damage; flags/flag, once for each), and what is there, as it is
	///   model, its thing: models are weapons/(thing).vmdl, places on them weapons/(thing).vmdl/tags.txt (see TagsLoader)
	///   part, a thing on it, the place it is at (empty: none yet), what animations call it
	///   melee, a blow's name, then the lines of its row in melee.xtbl; those that are the player's own start with "set/"
	///   shake, the name of a way to shake the camera, then the lines of its row in camera_shake.xtbl
	/// </summary>
	public static string Listing( Func<string, string> read, List<Weapon> weapons )
	{
		var lines = new List<string>();
		var blows = new HashSet<string>();
		var shakes = new HashSet<string>();
		void Add( string text, string under = "" )
		{
			foreach ( var (path, value) in Leaves( text, under ) )
			{
				lines.Add( $"{path}\t{value}" );
				if ( path.StartsWith( "meleeattacks/" ) ) blows.Add( value.ToLowerInvariant() );
				if ( path.Contains( "shake" ) ) shakes.Add( value.ToLowerInvariant() );
			}
		}
		foreach ( var weapon in weapons )
		{
			lines.Add( $"weapon\t{weapon.Name}" );
			lines.Add( $"model\t{weapon.Thing.Name}" );
			foreach ( var part in weapon.Thing.Parts ) lines.Add( $"part\t{part.Name}\t{part.Tag}\t{part.Type}" );
			Add( weapon.Row );
		}
		foreach ( var move in Table.Elements( Table.Rows( read( "melee.xtbl" ) ), "MeleeMove" ) )
		{
			var own = Table.Without( move, "MoveDataList" );
			if ( !blows.Contains( Table.First( own, "Name" ).ToLowerInvariant() ) ) continue;
			lines.Add( $"melee\t{Table.First( own, "Name" ).ToLowerInvariant()}" );
			Add( own );
			foreach ( var set in Table.Elements( move, "AnimSet" ) )
				if ( Table.First( set, "AnimSetName" ).ToLowerInvariant() == "player.xtbl" ) Add( set, "set/" );
		}
		foreach ( var shake in Table.Elements( Table.Rows( read( "camera_shake.xtbl" ) ), "Camera_Shake" ) )
		{
			var name = Table.First( shake, "Name" ).ToLowerInvariant();
			if ( !shakes.Contains( name ) ) continue;
			lines.Add( $"shake\t{name}" );
			Add( shake );
		}
		return string.Join( '\n', lines );
	}

	/// <summary>A row's values as Listing names them (damage_scaling_min/npc_damage), the first of each; flags/flag is "flags/flag:(its name)".</summary>
	public static Dictionary<string, string> Values( string row )
	{
		var values = new Dictionary<string, string>();
		foreach ( var (path, value) in Leaves( row, "" ) )
			values.TryAdd( path == "flags/flag" ? $"{path}:{value.ToLowerInvariant()}" : path, value );
		return values;
	}

	/// <summary>A blow's row of melee.xtbl, by its name, as Listing has it: the player's own values start with "set/". Null if there is none.</summary>
	public static Dictionary<string, string> Blow( Func<string, string> read, string name )
	{
		foreach ( var move in Table.Elements( Table.Rows( read( "melee.xtbl" ) ), "MeleeMove" ) )
		{
			var own = Table.Without( move, "MoveDataList" );
			if ( !string.Equals( Table.First( own, "Name" ).Trim(), name, StringComparison.OrdinalIgnoreCase ) ) continue;
			var values = Values( own );
			foreach ( var set in Table.Elements( move, "AnimSet" ) )
				if ( Table.First( set, "AnimSetName" ).ToLowerInvariant() == "player.xtbl" )
					foreach ( var (path, value) in Leaves( set, "set/" ) ) values.TryAdd( path, value );
			return values;
		}
		return null;
	}

	/// <summary>The elements that have no others in them, with those they are in.</summary>
	static IEnumerable<(string Path, string Value)> Leaves( string text, string under )
	{
		foreach ( Match match in Regex.Matches( text, "<(\\w+)>(.*?)</\\1>", RegexOptions.Singleline ) )
		{
			string path = under + match.Groups[1].Value.ToLowerInvariant(), value = match.Groups[2].Value;
			if ( !value.Contains( '<' ) )
			{
				if ( value.Trim().Length > 0 ) yield return (path, value.Trim());
				continue;
			}
			foreach ( var leaf in Leaves( value, path + "/" ) ) yield return leaf;
		}
	}
}
