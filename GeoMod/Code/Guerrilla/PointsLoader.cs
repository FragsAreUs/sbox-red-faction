using System.Globalization;

namespace GeoMod.Guerrilla;

/// <summary>
/// A building's named places for game code: mount://rfg/buildings/&lt;name&gt;.vmdl/points.txt. A line each, its parts with tabs between: the name, the
/// piece it goes with, and with spaces between, its position, forward and up in s&amp;box's inches and axes, from the object's own origin.
/// </summary>
public class PointsLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _file;

	public PointsLoader( string file ) => _file = file;

	protected override object Load() => string.Join( '\n', Host.ReadChunk( _file ).Points.Select( x =>
		$"{x.Name}\t{x.Piece}\t{Text( Units.Point( x.Position ) )} {Text( Units.Direction( x.Forward ) )} {Text( Units.Direction( x.Up ) )}" ) );

	static string Text( Vector3 v ) => string.Format( CultureInfo.InvariantCulture, "{0:0.####} {1:0.####} {2:0.####}", v.x, v.y, v.z );
}
