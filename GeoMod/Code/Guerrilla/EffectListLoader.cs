using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// Guerrilla's effects and what they run on, for game code: mount://rfg/effects.txt. A line each, its parts with tabs between, the first what it is:
///   effect, name, what it looks like (vfx.xtbl), what it sounds like, the same of one that goes on (foley_alr.xtbl), flags: 1 its sound ends with it,
///     2 its sound moves with it, 4 it ends with what it is on, 8 its particles go when it is stopped (vfx_kill_particles); and over how many
///     seconds they fade (vfx_kill_particles_fade_time)
///   object, the name in level_objects.xtbl of what has an effect on it, the effect, the named place it is at (empty: the object's own)
///   point, the same of a named place: the object, the place, its effect, the one before it dies, that one's delay from and to in milliseconds, the one
///     when it dies, hit points, and its flags (s_flags)
///   screen, a kiosk screen's name, its effect on a large one and on a small one
///   line, a line of the kiosks' news, 1 if it is known from the start, how often it is played, the screen it shows and the milliseconds until that
///   kiosk, a setting of the kiosks' and its value
/// </summary>
public class EffectListLoader : ResourceLoader<GuerrillaMount>
{
	/// <summary>What the flags of a point are, from 1 up, each twice the last.</summary>
	static readonly string[] s_flags =
	{
		"Stop Custom on Detach", "Kill on Detach", "Prefix Effect No Loop", "No Bullet Damage", "No Melee Damage", "Kiosk Large Screen", "Kiosk Small Screen", "Night Only", "Kill on Move"
	};

	static readonly string[] s_kiosk =
	{
		"Kiosk_Station_ID", "Kiosk_Music_Stinger", "Kiosk_Music_Loop", "Kiosk_Music_Out", "Idle_Screen", "Active_Screen", "Kiosk_Line_Delay", "Kiosk_Inactive_Delay",
		"Kiosk_Inactive_Delay_Long", "Kiosk_Session_Min_Lines", "Kiosk_Session_Max_Lines", "Kiosk_Music_Loop_Delay"
	};

	protected override object Load()
	{
		var lines = new List<string>();
		void Line( params object[] parts ) => lines.Add( string.Join( '\t', parts ).ToLowerInvariant() );

		foreach ( var row in Rows( "effects.xtbl", "Effect" ) )
		{
			string look = Table.First( row, "visual" ), sound = Table.First( row, "sound" ), loop = Table.First( row, "sound_alr" );
			if ( look + sound + loop != "" )
				Line( "effect", Table.First( row, "Name" ), look, sound, loop, (Is( row, "kill_sound_when_done" ) ? 1 : 0) | (Is( row, "sound_follows_effect" ) ? 2 : 0) | (Is( row, "stop_when_host_destroyed" ) ? 4 : 0)
					| (Is( row, "vfx_kill_particles" ) ? 8 : 0), Table.First( row, "vfx_kill_particles_fade_time" ) );
		}
		foreach ( var row in Rows( "level_objects.xtbl", "Level_Object" ) )
		{
			var name = Table.First( row, "Name" );
			foreach ( var effect in Table.Elements( Table.First( row, "custom_effects" ), "effect" ) )
				if ( Table.First( effect, "effect_name" ) is { Length: > 0 } its ) Line( "object", name, its, Table.First( effect, "attachment_point" ) );
			foreach ( var point in Table.Elements( Table.First( row, "Script_Point_Effects" ), "Script_Point_Effect" ) )
			{
				var given = Table.Elements( point, "Flag" ).ToHashSet();
				Line( "point", name, Table.First( point, "Script_Point_Name" ), Table.First( point, "Custom_Effect" ), Table.First( point, "Prefix_Effect" ), Number( point, "Prefix_Effect_Delay_Min" ),
					Number( point, "Prefix_Effect_Delay_Max" ), Table.First( point, "Death_Effect" ), Number( point, "Hitpoints" ), s_flags.Select( ( x, n ) => given.Contains( x ) ? 1 << n : 0 ).Sum() );
			}
		}
		foreach ( var row in Rows( "kiosk_screens.xtbl", "Kiosk_Screen" ) ) Line( "screen", Table.First( row, "Name" ), Table.First( row, "Large_Effect" ), Table.First( row, "Small_Effect" ) );
		foreach ( var row in Rows( "kiosk_lines.xtbl", "Kiosk_Line" ) )
			Line( "line", Table.First( row, "Name" ), Is( row, "Starts_unlocked" ) ? 1 : 0, Number( row, "Min_replay_count" ), Table.First( row, "Screen_Effect" ), Number( row, "Screen_Effect_Delay" ) );
		// The sounds have a delay of the same name that isn't it
		var settings = Table.Rows( Host.TableText( "pa_defaults.xtbl" ) );
		settings = Table.First( settings, "Other_Settings" ) + settings;
		foreach ( var name in s_kiosk )
			if ( Values( settings, name ) is { Length: > 0 } value ) Line( "kiosk", name, value );
		return string.Join( '\n', lines );
	}

	IEnumerable<string> Rows( string table, string element ) => Table.Elements( Table.Rows( Host.TableText( table ) ), element );

	static bool Is( string row, string name ) => Table.First( row, name ).ToLowerInvariant() == "true";

	static string Number( string row, string name ) => Table.First( row, name ) is { Length: > 0 } value ? value : "0";

	/// <summary>A setting by its name, which the table writes in more than one way.</summary>
	static string Values( string settings, string name )
	{
		int at = settings.IndexOf( $"<{name}>", StringComparison.OrdinalIgnoreCase );
		if ( at < 0 ) return "";
		at += name.Length + 2;
		return settings.Substring( at, settings.IndexOf( '<', at ) - at ).Trim();
	}
}
