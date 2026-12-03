using GeoMod.Characters;
using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// What people's feet and gear sound like (footsteps.xtbl), for game code: mount://rfg/footsteps.txt. A line each, its parts with tabs between:
///   person, a character's name, its set
///   set, its name; the lines below are its own: what its gear sounds like when it walks, runs, jumps and lands ("" for nothing)
///   step, what is walked on, its shape (solid, sheet, pole, fence, catwalk; "" for any), the sounds: left walking, right walking, left running, right running
///   jump, what is jumped from, its shape, the sounds: jumping, landing
/// What has no line sounds as "terrain" does. Of a material's lines the first is for all shapes.
/// </summary>
public class FootstepLoader : ResourceLoader<GuerrillaMount>
{
	protected override object Load()
	{
		// An effect's name stands for its sound
		var effects = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var effect in Table.Elements( Table.Rows( Host.TableText( "effects.xtbl" ) ), "Effect" ) )
			if ( Table.First( effect, "sound" ) is { Length: > 0 } sound ) effects.TryAdd( Table.First( effect, "Name" ), sound );
		string Sound( string row, string name )
		{
			var effect = Table.First( row, name );
			return (effects.GetValueOrDefault( effect ) ?? effect).ToLowerInvariant();
		}
		string Low( string row, string name ) => Table.First( row, name ).ToLowerInvariant();

		var lines = new List<string>();
		foreach ( var row in Table.Elements( Table.Rows( Host.TableText( "character.xtbl" ) ), "Character" ) )
			if ( Low( row, "FootstepsControl" ) is { Length: > 0 } set ) lines.Add( $"person\t{Low( Table.Without( Table.Without( row, "Props" ), "Heads" ), "Name" )}\t{set}" );
		foreach ( var set in Table.Elements( Table.Rows( Host.TableText( "footsteps.xtbl" ) ), "Footsteps" ) )
		{
			var own = Table.Without( Table.Without( set, "FootstepsControl" ), "JumpControl" );
			lines.Add( string.Join( '\t', "set", Low( own, "Name" ), Low( own, "Walk" ), Low( own, "Run" ), Low( own, "Jump" ), Low( own, "Land" ) ) );
			foreach ( var step in Table.Elements( Table.First( set, "FootstepsControl" ), "FootstepDefinition" ) )
				lines.Add( string.Join( '\t', "step", Low( step, "FootstepMaterial" ), Low( step, "FootstepShapeType" ), Sound( step, "LeftFootstepWalking" ), Sound( step, "RightFootstepWalking" ), Sound( step, "LeftFootstepRunning" ), Sound( step, "RightFootstepRunning" ) ) );
			foreach ( var jump in Table.Elements( Table.First( set, "JumpControl" ), "JumpDefinition" ) )
				lines.Add( string.Join( '\t', "jump", Low( jump, "JumpMaterial" ), Low( jump, "JumpShapeType" ), Sound( jump, "JumpDefault" ), Sound( jump, "LandDefault" ) ) );
		}
		return string.Join( '\n', lines );
	}
}
