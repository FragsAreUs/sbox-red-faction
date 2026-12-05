using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>A zone's landmark: placed as the zone's far ground (zones/&lt;zone&gt;.vmdl) is.</summary>
public class LandmarkLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _zone;

	public LandmarkLoader( string zone ) => _zone = zone;

	protected override object Load()
	{
		if ( !ZoneGrid.Corner( _zone, out float x, out float z ) ) return null;
		var file = new LandmarkFile( Host.ReadFile( _zone + ".clandmark_pc" ), Host.ReadFile( _zone + ".glandmark_pc" ) );
		var mesh = new GroundMesh( new Vec3( x, 0, z ), true );
		mesh.Add( file.Triangles, file.Positions, file.Normals, place: v => new Vector2( file.Uvs[v].X, file.Uvs[v].Y ) );
		var builder = Model.Builder.WithName( Path );
		mesh.AddTo( builder, Host.LandmarkMaterial( _zone ), false );
		return builder.Create();
	}
}
