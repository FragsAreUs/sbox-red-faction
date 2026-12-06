using GeoMod.Formats;
using System.Text;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// A zone of the campaign map for game code: mount://rfg/zones/&lt;zone&gt;.zone. Little-endian, in s&amp;box's inches and axes, in the world:
///   "RFGZ", version 5, samples across its heights (0: it has none, as the scenery round the map), the step between them, its corner (3: lowest x and y; z 0)
///   the heights, row by row along y, each row along x (float)
///   how many things it places; for each: 0 building or prop / 1 rock, its uid, its handle (0 for a rock), its name (length, bytes), position (3), forward (3), up (3),
///     what it is in level_objects.xtbl (length, bytes), flags (1 a loose prop, 2 it lies loose from the start, 4 people push it, 8 a news kiosk), and a loose prop's kilograms, friction, bounce, and damping of moving and turning
///   how many effects it places by themselves; for each: what it looks like, sounds like and goes on sounding like (length, bytes each), 1 if it goes on,
///     position (3), forward (3), up (3)
///   its wind's least and most speed in miles an hour; what its ground is made of for sounds and effects: the materials (length, bytes each), then
///     512 rows along Guerrilla's z of 512 along its x from the corner with the lowest of both, a metre each, two bits for the material's number, the first lowest;
///     with no materials there are no rows
/// Its ground near by is mount://rfg/ground/&lt;zone&gt;_n.vmdl, n from 0 to 8 (column + 3 rows, from Guerrilla's lowest x and z), and far off
/// &lt;zone&gt;.vmdl, or &lt;zone&gt;.vmdl/far_n.vmdl for a ninth of it; all of them stand at its corner.
/// </summary>
public class ZoneLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _zone;

	public ZoneLoader( string zone ) => _zone = zone;

	protected override object Load()
	{
		var bytes = new List<byte>();
		void I( int value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void F( float value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void V( Vector3 v ) { F( v.x ); F( v.y ); F( v.z ); }
		void S( string text )
		{
			I( text.Length );
			bytes.AddRange( Encoding.ASCII.GetBytes( text ) );
		}

		Host.ReadTexturesAhead( _zone );
		var ground = Host.ReadGround( _zone );
		I( 0x5A474652 );
		I( 5 );
		I( ground.Samples );
		F( ground.Step );
		V( ground.Corner );
		foreach ( float height in ground.Heights ) F( height );

		var things = new List<Placement>();
		var effects = new List<PlacedEffect>();
		var (least, most) = (ZoneFile.LeastWind, ZoneFile.MostWind);
		if ( Host.ReadFile( _zone + ".rfgzone_pc" ) is { } file )
		{
			things.AddRange( ZoneFile.Read( file ) );
			effects.AddRange( ZoneFile.Effects( file ) );
			(least, most) = ZoneFile.Wind( file );
		}
		var terrain = Host.ReadFile( _zone + ".cterrain_pc" );
		if ( terrain is not null ) things.AddRange( TerrainFile.Rocks( terrain ) );
		things.RemoveAll( x => !Host.HasFile( x.File ) );
		I( things.Count );
		foreach ( var thing in things )
		{
			I( thing.Rock ? 1 : 0 );
			I( unchecked((int)thing.Uid) );
			I( unchecked((int)thing.Handle) );
			S( thing.File.Substring( 0, thing.File.LastIndexOf( '.' ) ) );
			V( Units.Point( thing.Position ) );
			V( Units.Direction( thing.Forward ) );
			V( Units.Direction( thing.Up ) );
			S( thing.Prop );
			int kiosk = Host.Props.IsKiosk( thing.Use ) ? 8 : 0;
			if ( !thing.Loose )
			{
				I( kiosk );
				continue;
			}
			var prop = Host.Props.Of( thing.Prop );
			I( kiosk | 1 | (Host.Props.StartsLoose( thing.Use ) ? 2 : 0) | (prop.Pushed ? 4 : 0) );
			F( prop.Mass );
			F( prop.Friction );
			F( prop.Bounce );
			F( prop.Damping );
			F( prop.TurnDamping );
		}

		I( effects.Count );
		foreach ( var effect in effects )
		{
			S( effect.Visual );
			S( effect.Sound );
			S( effect.Loop );
			I( effect.Goes ? 1 : 0 );
			V( Units.Point( effect.Position ) );
			V( Units.Direction( effect.Forward ) );
			V( Units.Direction( effect.Up ) );
		}

		F( least );
		F( most );
		var (cells, made) = terrain is null ? (null, null) : TerrainFile.LayerMap( terrain );
		I( cells is null ? 0 : made.Count );
		if ( cells is null ) return bytes.ToArray();
		foreach ( var material in made )
			S( material );
		bytes.AddRange( cells );
		return bytes.ToArray();
	}
}

/// <summary>A zone's heights in s&amp;box's units and axes: row by row along y (Guerrilla's -x), each row along x (Guerrilla's z).</summary>
public sealed class Ground
{
	public int Samples;
	public float Step;
	public Vector3 Corner;
	public float[] Heights = Array.Empty<float>();

	public static Ground Read( string zone, byte[] terrain )
	{
		var ground = new Ground();
		if ( !ZoneGrid.Corner( zone, out float x, out float z ) ) return ground;
		ground.Corner = Units.Point( new Vec3( x + ZoneGrid.Size, 0, z ) );
		if ( terrain is null || TerrainFile.Heights( terrain, out int samples, out float step ) is not { } heights ) return ground;
		ground.Samples = samples;
		ground.Step = step * Units.Inches;
		ground.Heights = new float[samples * samples];
		for ( int row = 0; row < samples; row++ )
			for ( int column = 0; column < samples; column++ )
				ground.Heights[row * samples + column] = heights[column * samples + (samples - 1 - row)] * Units.Inches;
		return ground;
	}
}

/// <summary>A zone's or a layer's objects, see <see cref="ZoneObjects.Listing"/>.</summary>
public class ZoneObjectsLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _file;

	public ZoneObjectsLoader( string file ) => _file = file;

	protected override object Load() => ZoneObjects.Listing( Host.ReadFile( _file ), _file.EndsWith( ".layer_pc" ), Host.ZoneNames, out _, out _ );
}
