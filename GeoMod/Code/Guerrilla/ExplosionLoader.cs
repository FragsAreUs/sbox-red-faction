using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// Guerrilla's explosions for game code: mount://rfg/explosions.txt, from explosions.xtbl. A line each, its parts with tabs between: the name, then a value
/// for each of Values (empty where there is none), then its flags, its effects, its effects by the material at it as material=effect, all with commas between,
/// then its player_veh_mult.
/// </summary>
public class ExplosionLoader : ResourceLoader<GuerrillaMount>
{
	static readonly string[] s_values =
	{
		"Radius", "CrumbleRadius", "KnockdownRadius", "FlinchRadius", "Impulse", "Structural_Damage", "vehicle_damage_min", "vehicle_damage_max",
		"human_damage_min", "Human_Damage_Max", "player_mult", "Duration", "Delay", "camera_shake_multiplier", "camera_shake_falloff", "camera_shake_type"
	};

	protected override object Load()
	{
		var lines = new List<string>();
		foreach ( var row in Table.Elements( Table.Rows( Host.TableText( "explosions.xtbl" ) ), "Explosion" ) )
		{
			var parts = new List<string> { Table.First( row, "Name" ) };
			foreach ( var name in s_values ) parts.Add( Table.First( row, name ) );
			parts.Add( string.Join( ',', Table.Elements( Table.First( row, "Flags" ), "Flag" ) ) );
			parts.Add( string.Join( ',', Table.Elements( Table.First( row, "Effects" ), "Element" ) ) );
			var materials = Table.Elements( Table.First( row, "Material_Effects" ), "Entry" );
			parts.Add( string.Join( ',', materials.Select( x => Table.First( x, "Material" ) + "=" + Table.First( x, "Effect" ) ) ) );
			parts.Add( Table.First( row, "player_veh_mult" ) );
			lines.Add( string.Join( '\t', parts ).ToLowerInvariant() );
		}
		return string.Join( '\n', lines );
	}
}
