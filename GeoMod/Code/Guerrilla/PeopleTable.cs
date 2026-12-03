using System.Globalization;
using GeoMod.Characters;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// The game's table of characters, character.xtbl: each one's body, skeleton, animations, head, size and what it wears; and items_3d.xtbl, for the files
/// of that.
/// </summary>
public static class PeopleTable
{
	sealed record Item( string Mesh, string Rig, string Prop );

	/// <summary>Everyone, by name.</summary>
	/// <param name="read">A table's text by its file name, or null.</param>
	public static List<(string Name, Character Character)> Read( Func<string, string> read )
	{
		var items = new Dictionary<string, Item>( StringComparer.OrdinalIgnoreCase );
		foreach ( var item in Table.Elements( Table.Rows( read( "items_3d.xtbl" ) ), "Item" ) )
			items.TryAdd( Table.First( item, "Name" ), new Item( FileOf( item, "character_mesh" ), FileOf( item, "rig" ), FileOf( item, "Mesh" ) ) );

		var people = new List<(string, Character)>();
		foreach ( var row in Table.Elements( Table.Rows( read( "character.xtbl" ) ), "Character" ) )
		{
			string mesh = FileOf( row, "Model" ), rig = FileOf( row, "Rig" ), set = Table.First( row, "Anim_Set" );
			string name = Table.First( Table.Without( Table.Without( row, "Props" ), "Heads" ), "Name" ).ToLowerInvariant();
			if ( name.Length == 0 || mesh.Length == 0 || rig.Length == 0 ) continue;

			var clothes = new List<Garment>();
			var props = new List<RigidProp>();
			foreach ( var prop in Table.Elements( Table.First( row, "Props" ), "Prop" ) )
			{
				// Of several it can wear, the first of the likeliest
				if ( Chance( prop ) < Always / 2 ) continue;
				var worn = Table.Elements( prop, "Item" ).Where( x => Chance( x ) > 0 ).OrderByDescending( Chance ).FirstOrDefault();
				if ( worn is null ) continue;
				foreach ( var one in Table.Elements( worn, "Sub_Item" ).Where( x => Chance( x ) > 0 ).Prepend( Table.Without( worn, "Sub_Items" ) ) )
				{
					if ( !items.TryGetValue( Table.First( one, "Name" ), out var item ) ) continue;
					if ( item.Mesh.Length > 0 && item.Rig.Length > 0 ) clothes.Add( new Garment( item.Mesh, item.Rig ) );
					else if ( item.Prop.Length > 0 ) props.Add( new RigidProp( item.Prop, Table.First( one, "Character_Prop" ), Table.First( one, "Item_Prop" ) ) );
				}
			}

			Head head = null;
			if ( Table.Elements( Table.First( row, "Heads" ), "Head" ).FirstOrDefault() is { } first && items.TryGetValue( Table.First( first, "Base_Head" ), out var made ) && made.Mesh.Length > 0 )
				head = new Head( made.Mesh, Table.First( first, "Name" ).ToLowerInvariant() );

			bool sized = float.TryParse( Table.First( row, "Height" ), CultureInfo.InvariantCulture, out float height ) && height > 0;
			people.Add( (name, new Character( mesh, rig, new() { set } ) { Clothes = clothes, Props = props, Head = head, Scale = sized ? height : 1 }) );
		}
		return people;
	}

	const float Always = 100;

	static float Chance( string element ) => float.TryParse( Table.First( Table.Without( Table.Without( element, "Items" ), "Sub_Items" ), "Chance" ), CultureInfo.InvariantCulture, out float chance ) ? chance : Always;

	static string FileOf( string element, string name ) => Table.WithoutEnding( Table.First( Table.First( element, name ), "Filename" ) );
}
