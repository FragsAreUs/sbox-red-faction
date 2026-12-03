using GeoMod.Formats;
using System.Text;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// A zone of the campaign map for game code: mount://rfg/zones/&lt;zone&gt;.zone. Little-endian, in s&amp;box's inches and axes, in the world:
///   "RFGZ", version 1, samples across its heights (0: it has none), the step between them, its corner (3: lowest x and y; z 0)
///   the heights, row by row along y, each row along x (float)
///   how many things it places; for each: 0 building or prop / 1 rock, its uid, its name (length, bytes), position (3), forward (3), up (3)
/// Its ground is drawn with &lt;zone&gt;.vmdl: below it, ground_s_x_y.vmdl is a block (x, y of 4 × 4), drawn every s samples.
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

		var ground = Host.ReadGround( _zone );
		I( 0x5A474652 );
		I( 1 );
		I( ground.Samples );
		F( ground.Step );
		V( ground.Corner );
		foreach ( float height in ground.Heights ) F( height );

		var things = new List<Placement>();
		if ( Host.ReadFile( _zone + ".rfgzone_pc" ) is { } file ) things.AddRange( ZoneFile.Read( file ) );
		if ( Host.ReadFile( _zone + ".cterrain_pc" ) is { } terrain ) things.AddRange( TerrainFile.Rocks( terrain ) );
		things.RemoveAll( x => !Host.HasFile( x.File ) );
		I( things.Count );
		foreach ( var thing in things )
		{
			I( thing.Rock ? 1 : 0 );
			I( unchecked((int)thing.Uid) );
			var name = Encoding.ASCII.GetBytes( thing.File.Substring( 0, thing.File.LastIndexOf( '.' ) ) );
			I( name.Length );
			bytes.AddRange( name );
			V( Units.Point( thing.Position ) );
			V( Units.Direction( thing.Forward ) );
			V( Units.Direction( thing.Up ) );
		}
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
		if ( terrain is null || !ZoneGrid.Corner( zone, out float x, out float z ) ) return ground;
		var heights = TerrainFile.Heights( terrain, out int samples, out float step );
		if ( heights is null ) return ground;
		ground.Samples = samples;
		ground.Step = step * Units.Inches;
		ground.Corner = Units.Point( new Vec3( x + (samples - 1) * step, 0, z ) );
		ground.Heights = new float[samples * samples];
		for ( int row = 0; row < samples; row++ )
			for ( int column = 0; column < samples; column++ )
				ground.Heights[row * samples + column] = heights[column * samples + (samples - 1 - row)] * Units.Inches;
		return ground;
	}

	public float At( int column, int row ) => Heights[Math.Clamp( row, 0, Samples - 1 ) * Samples + Math.Clamp( column, 0, Samples - 1 )];
}

/// <summary>A zone's ground as a model: the whole of it, coarsely; below it, its blocks (ground_s_x_y.vmdl).</summary>
public class GroundLoader : ResourceLoader<GuerrillaMount>
{
	/// <summary>Blocks each way.</summary>
	public const int Blocks = 4;

	readonly string _zone;
	readonly int _skip, _blockX, _blockY;

	public GroundLoader( string zone, int skip = 8, int blockX = -1, int blockY = -1 )
	{
		_zone = zone;
		_skip = skip;
		_blockX = blockX;
		_blockY = blockY;
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		var parts = name.Split( '.' )[0].Split( '_' );
		return parts.Length == 4 && parts[0] == "ground" && int.TryParse( parts[1], out int s ) && s is >= 1 and <= 64
			&& int.TryParse( parts[2], out int x ) && x is >= 0 and < Blocks && int.TryParse( parts[3], out int y ) && y is >= 0 and < Blocks
			? new GroundLoader( _zone, s, x, y ) : null;
	}

	protected override object Load()
	{
		var ground = Host.ReadGround( _zone );
		if ( ground.Samples == 0 ) return null;

		int squares = ground.Samples - 1;
		int First( int block ) => block < 0 ? 0 : block * squares / Blocks;
		int Last( int block ) => block < 0 ? squares : (block + 1) * squares / Blocks;
		var columns = Lines( First( _blockX ), Last( _blockX ) );
		var rows = Lines( First( _blockY ), Last( _blockY ) );

		var vertices = new List<SurfaceVertex>();
		var indices = new List<int>();
		SurfaceVertex At( int column, int row, float down )
		{
			float dx = (ground.At( column + 1, row ) - ground.At( column - 1, row )) / (2 * ground.Step);
			float dy = (ground.At( column, row + 1 ) - ground.At( column, row - 1 )) / (2 * ground.Step);
			var normal = new Vector3( -dx, -dy, 1 ).Normal;
			var along = new Vector3( 1, 0, dx ).Normal;
			// The zone's picture: u along Guerrilla's x, v along its z (the one of the eight ways that fits the slopes)
			var uv = new Vector2( 1f - (float)row / squares, (float)column / squares );
			return new SurfaceVertex { Position = new Vector3( column * ground.Step, row * ground.Step, ground.At( column, row ) - down ), Normal = normal, Tangent = new Vector4( along.x, along.y, along.z, 1 ), Uv0 = uv };
		}

		foreach ( int row in rows )
			foreach ( int column in columns ) vertices.Add( At( column, row, 0 ) );
		int across = columns.Count;
		for ( int y = 0; y + 1 < rows.Count; y++ )
			for ( int x = 0; x + 1 < across; x++ )
			{
				int a = y * across + x;
				Quad( indices, a, a + 1, a + across, a + across + 1 );
			}

		// A skirt round the edge, so blocks drawn more and less finely show no gaps between them
		float depth = ground.Step * (1 + _skip);
		void Skirt( List<(int Column, int Row)> edge, bool turned )
		{
			int begin = vertices.Count;
			foreach ( var (column, row) in edge )
			{
				vertices.Add( At( column, row, 0 ) );
				vertices.Add( At( column, row, depth ) );
			}
			for ( int k = 0; k + 1 < edge.Count; k++ )
			{
				int a = begin + k * 2;
				if ( turned ) Quad( indices, a, a + 2, a + 1, a + 3 );
				else Quad( indices, a + 1, a + 3, a, a + 2 );
			}
		}
		Skirt( columns.Select( x => (x, rows[0]) ).ToList(), false );
		Skirt( columns.Select( x => (x, rows[^1]) ).ToList(), true );
		Skirt( rows.Select( y => (columns[0], y) ).ToList(), true );
		Skirt( rows.Select( y => (columns[^1], y) ).ToList(), false );

		var mesh = new Mesh( Host.GroundMaterial( _zone ) );
		mesh.CreateVertexBuffer<SurfaceVertex>( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
		return Model.Builder.WithName( Path ).AddMesh( mesh ).Create();
	}

	List<int> Lines( int from, int to )
	{
		var lines = new List<int>();
		for ( int at = from; at < to; at += _skip ) lines.Add( at );
		lines.Add( to );
		return lines;
	}

	/// <summary>Two triangles facing up for a square whose corners are a (x, y), b (x + 1, y), c (x, y + 1), d.</summary>
	static void Quad( List<int> indices, int a, int b, int c, int d )
	{
		indices.Add( a ); indices.Add( b ); indices.Add( c );
		indices.Add( b ); indices.Add( d ); indices.Add( c );
	}
}
