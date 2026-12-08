using System.Text.RegularExpressions;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// The effects of Guerrilla's materials for game code: mount://rfg/hit_effects.txt. A line each, its parts with tabs between, the first what it is:
///   material, its name, the shape it counts as if that isn't known (solid, sheet, pole, catwalk, fence)
///   event, a material, what happens to it (impact, detach, stress...), and how much of it is small, medium and large
///   effect, a material, what happens, the other material (empty: any), the shape, the small, medium and large effect
///   bullet, a group of weapons, 1 if it is that of those with none, the material, the shape, the effect, its hole's decal
///   blow, the same of blows without a decal
///   stress, one of the settings of what stands, its value
///   physical, one of rfg_materials.xtbl's materials, the material above it counts as (its EffectMaterial)
/// </summary>
public class HitEffectLoader : ResourceLoader<GuerrillaMount>
{
	static readonly string[] s_sizes = { "Small", "Medium", "Large" };

	readonly List<string> _lines = new();

	protected override object Load()
	{
		_lines.Clear();
		// A material's row has elements of the same name in it
		foreach ( var row in Regex.Split( Rows( "rfg_effect_materials.xtbl" ), @"<Material>\s*(?=<Name>)" ).Skip( 1 ) )
		{
			var name = Table.First( row, "Name" );
			Line( "material", name, Table.First( row, "DefaultType" ) );
			Events( name, Table.First( row, "event_effects" ) );
		}
		foreach ( var group in Table.Elements( Rows( "rfg_bullet_groups.xtbl" ), "Bullet_Group" ) ) Group( "bullet", group, true );
		foreach ( var group in Table.Elements( Rows( "rfg_melee_groups.xtbl" ), "Melee_Group" ) ) Group( "blow", group, false );
		Things();
		var control = Table.Elements( Rows( "rfg_stress_controls.xtbl" ), "Stress_Control" ).FirstOrDefault( x => Table.First( x, "Name" ) == "Default" ) ?? "";
		foreach ( var (name, value) in Children( Table.Without( control, "_Editor" ) ) ) Line( "stress", name, value );
		return string.Join( '\n', _lines );
	}

	/// <summary>What level_objects.xtbl says of things: what they are of, if their pieces don't tell, and what they sound and look like as they hit something.</summary>
	void Things()
	{
		var effects = new Dictionary<string, string>();
		foreach ( var row in Table.Elements( Rows( "rfg_materials.xtbl" ), "Material" ) )
		{
			effects[Table.First( row, "Name" ).ToLowerInvariant()] = Table.First( row, "EffectMaterial" );
			Line( "physical", Table.First( row, "Name" ), Table.First( row, "EffectMaterial" ) );
		}
		foreach ( var row in Table.Elements( Rows( "level_objects.xtbl" ), "Level_Object" ) )
		{
			var material = effects.GetValueOrDefault( Table.First( row, "Physical_Material" ).ToLowerInvariant(), "" );
			var own = Table.First( row, "Effect_material_overrides" );
			var impact = Table.First( own, "Collision_impact" );
			if ( material + impact != "" ) Line( "thing", Table.First( row, "Name" ), material, impact, impact == "" ? "" : Table.First( own, "Min_impact_energy" ) );
		}
	}

	string Rows( string table ) => Table.Rows( Host.TableText( table ) );

	void Line( params object[] parts ) => _lines.Add( string.Join( '\t', parts ).ToLowerInvariant() );

	static IEnumerable<(string Name, string Text)> Children( string text ) =>
		Regex.Matches( text, @"<(\w+)>(.*?)</\1>", RegexOptions.Singleline ).Select( x => (x.Groups[1].Value.ToLowerInvariant(), x.Groups[2].Value.Trim()) );

	/// <summary>What happens to a material, each with its sizes and its effects on any other before it.</summary>
	void Events( string material, string text )
	{
		string sizes = "", any = "";
		foreach ( var (name, its) in Children( text ) )
		{
			if ( name.EndsWith( "_container" ) ) Events( material, its );
			else if ( name == "event_size" ) sizes = its;
			else if ( name == "default" ) any = its;
			else
			{
				Line( "event", material, name, Table.First( sizes, "Small" ), Table.First( sizes, "Medium" ), Table.First( sizes, "Large" ) );
				Effects( material, name, any );
				Effects( material, name, its );
				sizes = any = "";
			}
		}
	}

	void Effects( string material, string what, string text )
	{
		foreach ( var (_, entry) in Children( text ) )
		{
			// One that isn't given is the last before it, or the first there is
			var given = s_sizes.Select( x => Table.First( entry, x ) ).ToList();
			var last = given.LastOrDefault( x => x.Length > 0 );
			if ( last is null ) continue;
			Line( "effect", material, what, Table.First( entry, "Material" ), Table.First( entry, "Type" ), string.Join( '\t', given.Select( x => x.Length > 0 ? x : last ) ) );
		}
	}

	void Group( string what, string row, bool holes )
	{
		string name = Table.First( row, "Name" ), standard = Table.First( row, "Default" ).ToLowerInvariant() == "true" ? "1" : "0";
		foreach ( var entry in Table.Elements( Table.First( row, "Effects" ), "Group" ) )
			Line( what, name, standard, Table.First( entry, "Material" ), Table.First( entry, "Type" ), Table.First( entry, "Effect" ), holes ? Table.First( entry, "Bullet_Hole" ) : "" );
	}
}
