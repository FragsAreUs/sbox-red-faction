using System.Globalization;
using System.Text.RegularExpressions;

namespace GeoMod.Guerrilla;

/// <summary>How a loose prop moves.</summary>
/// <param name="Pushed">Whether people push it out of their way.</param>
/// <param name="Mass">In kilograms.</param>
public sealed record Prop( bool Pushed, float Mass, float Friction, float Bounce, float Damping, float TurnDamping );

/// <summary>Guerrilla's loose props: level_objects.xtbl, and from gameplay_properties.xtbl which of them aren't fixed to anything.</summary>
public sealed class PropTable
{
	static readonly Prop s_other = new( true, 1000, 0.5f, 0.05f, 0.01f, 0.05f );

	readonly Dictionary<string, Prop> _props = new();
	readonly HashSet<string> _loose = new(), _kiosks = new();

	/// <param name="table">A table's text by its name, null if there is none.</param>
	public PropTable( Func<string, string> table )
	{
		foreach ( var (name, row) in Rows( table( "level_objects.xtbl" ), "Level_Object" ) )
			_props.TryAdd( name, new Prop( !Value( row, "Movable_By_Humans" ).Equals( "false", StringComparison.OrdinalIgnoreCase ), Number( row, "Weight", s_other.Mass ), Number( row, "Friction", s_other.Friction ),
				Number( row, "Restitution", s_other.Bounce ), Number( row, "Linear_dampening", s_other.Damping ), Number( row, "Angular_dampening", s_other.TurnDamping ) ) );
		foreach ( var (name, row) in Rows( table( "gameplay_properties.xtbl" ), "Gameplay" ) )
		{
			if ( row.Contains( "<Flag>force_dynamic</Flag>" ) ) _loose.Add( name );
			if ( row.Contains( "<Flag>kiosk</Flag>" ) ) _kiosks.Add( name );
		}
	}

	/// <summary>A prop by its name in the zones; one that isn't known is as the game has those.</summary>
	public Prop Of( string name ) => _props.GetValueOrDefault( name.ToLowerInvariant(), s_other );

	public bool StartsLoose( string use ) => _loose.Contains( use.ToLowerInvariant() );

	/// <summary>Whether what is used like this shows the news.</summary>
	public bool IsKiosk( string use ) => _kiosks.Contains( use.ToLowerInvariant() );

	static IEnumerable<(string Name, string Row)> Rows( string table, string element )
	{
		foreach ( Match m in Regex.Matches( table ?? "", $"<{element}>\\s*<Name>(.*?)</Name>(.*?)</{element}>", RegexOptions.Singleline ) )
			yield return (m.Groups[1].Value.Trim().ToLowerInvariant(), m.Groups[2].Value);
	}

	static string Value( string row, string field ) => Regex.Match( row, $"<{field}>(.*?)</{field}>" ).Groups[1].Value;

	static float Number( string row, string field, float other ) =>
		float.TryParse( Value( row, field ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : other;
}
