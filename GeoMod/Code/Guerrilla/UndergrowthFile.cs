using GeoMod.Formats;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>The grass and small rocks of one of Guerrilla's zones, and where its game stands them.</summary>
/// <remarks>
/// In the terrain file, after its layer map: the layers (28 bytes each), their models (16), the models' names, 64 × 64 cells of 8 m (first record,
/// how many), the records (10: layer, density, a bit for each of the cell's 64 square metres), for each record its single pieces (12, how many first),
/// the single pieces (24). The rest is scattered by the C library's random numbers, so each cell always comes out the same.
/// </remarks>
public sealed class UndergrowthFile
{
	public const int CellsAcross = 64;
	public const float CellSize = 8;

	/// <summary>A mesh a layer is made of: how often it is picked, how it stands, how its size and colour vary.</summary>
	public sealed record GrowthModel( string Mesh, int Weight, bool OnSlope, float SizeNoise, Vec3 Color1, Vec3 Color2 );

	/// <summary>What grows together.</summary>
	/// <param name="Most">How many pieces a cell of full density has.</param>
	/// <param name="FadeFrom">Where its pieces start fading out, in metres.</param>
	/// <param name="FadeTo">Where they are gone.</param>
	/// <param name="Even">Whether they stand in rows, each a little off.</param>
	public sealed record Layer( List<GrowthModel> Models, float Most, float FadeFrom, float FadeTo, bool Even, int Seed );

	/// <summary>A piece: in metres from the zone's lowest corner, its axes as long as it is big.</summary>
	public readonly record struct Piece( Layer Layer, GrowthModel Model, Vec3 Position, Vec3 Right, Vec3 Up, Vec3 Forward, Vec3 Color );

	readonly record struct Single( int Model, Vec3 Position, float Size, float Mix );

	/// <summary>A cell's share of a layer.</summary>
	sealed record Patch( int Layer, int Density, ulong Squares, List<Single> Singles );

	public List<Layer> Layers { get; } = new();

	readonly (int First, int Many)[] _cells = new (int, int)[CellsAcross * CellsAcross];
	readonly List<Patch> _patches = new();

	public int Patches => _patches.Count;

	/// <param name="at">Where it is in the terrain file.</param>
	/// <param name="low">The zone's lowest corner.</param>
	public UndergrowthFile( byte[] t, int at, int layers, int patches, Vec3 low )
	{
		if ( layers is < 0 or > 64 || patches is < 0 or > 65536 ) throw new InvalidDataException( $"{layers} undergrowth layers of {patches} patches" );
		int models = at + layers * 28, all = 0;
		for ( int k = 0; k < layers; k++ ) all += Count( Bytes.I32( t, at + k * 28 ), 256 );
		int names = models + all * 16;
		for ( int k = 0; k < layers; k++ )
		{
			int layer = at + k * 28;
			var list = new List<GrowthModel>();
			for ( int n = Bytes.I32( t, layer ); n > 0; n--, models += 16 )
			{
				var name = Bytes.Name( t, names );
				names += name.Length + 1;
				int dot = name.LastIndexOf( '.' );
				list.Add( new GrowthModel( (dot < 0 ? name : name.Substring( 0, dot )).ToLowerInvariant(), Bytes.U16( t, models + 4 ), (Bytes.U8( t, models + 6 ) & 1) != 0,
					Bytes.U8( t, models + 7 ) / 255f, ColorAt( t, models + 8 ), ColorAt( t, models + 12 ) ) );
			}
			names = Bytes.Align( names, 4 );
			Layers.Add( new Layer( list, Bytes.F32( t, layer + 8 ), Bytes.F32( t, layer + 0x10 ), Bytes.F32( t, layer + 0x0C ), Bytes.I32( t, layer + 0x14 ) == 0, Bytes.I32( t, layer + 0x18 ) ) );
		}

		for ( int k = 0; k < _cells.Length; k++ ) _cells[k] = (Bytes.U16( t, names + k * 4 ), Bytes.U16( t, names + k * 4 + 2 ));
		int records = names + _cells.Length * 4, counts = Bytes.Align( records + patches * 10, 4 ), singles = counts + patches * 12;
		for ( int k = 0; k < patches; k++ )
		{
			int record = records + k * 10;
			var list = new List<Single>();
			for ( int n = Count( Bytes.I32( t, counts + k * 12 ), 4096 ); n > 0; n--, singles += 24 )
				list.Add( new Single( Bytes.I32( t, singles ), ZoneFile.V( t, singles + 4 ) - low, Bytes.F32( t, singles + 16 ), Bytes.F32( t, singles + 20 ) ) );
			_patches.Add( new Patch( Count( Bytes.U8( t, record ), layers - 1 ), Bytes.U8( t, record + 1 ), Bytes.U32( t, record + 2 ) | (ulong)Bytes.U32( t, record + 6 ) << 32, list ) );
		}
	}

	static int Count( int value, int most ) => value >= 0 && value <= most ? value : throw new InvalidDataException( $"{value} in the undergrowth" );

	static Vec3 ColorAt( byte[] t, int at ) => new Vec3( Bytes.U8( t, at + 2 ), Bytes.U8( t, at + 1 ), Bytes.U8( t, at ) ) / 255f;

	/// <summary>A cell's pieces.</summary>
	/// <param name="ground">The ground's height and which way it faces, in metres from the zone's lowest corner; false where there is none.</param>
	public void Scatter( int column, int row, GroundAt ground, List<Piece> to )
	{
		var (first, many) = _cells[row * CellsAcross + column];
		for ( int k = first; k < first + many && k < _patches.Count; k++ )
		{
			var patch = _patches[k];
			var layer = Layers[patch.Layer];
			if ( layer.Models.Count == 0 ) continue;
			var random = new Random( (uint)(((row & 0xFF) << 8) + (column & 0xFF)) | (uint)layer.Seed << 16 );
			float x = column * CellSize, z = row * CellSize;

			foreach ( var single in patch.Singles )
			{
				if ( single.Model < 0 || single.Model >= layer.Models.Count ) continue;
				var model = layer.Models[single.Model];
				var (right, up, forward) = (Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ);
				Turn( ref right, ref forward, random.Next( 360 ) );
				if ( !model.OnSlope ) Turn( ref forward, ref up, random.Next( 360 ) );
				to.Add( new Piece( layer, model, single.Position, right * single.Size, up * single.Size, forward * single.Size, Vec3.Lerp( model.Color1, model.Color2, single.Mix ) ) );
			}

			int pieces = (int)(patch.Density / 255f * layer.Most), weights = 0;
			foreach ( var model in layer.Models ) weights += model.Weight;
			if ( !layer.Even )
			{
				for ( int n = 0; n < pieces; n++ )
				{
					var model = Pick( layer, weights, random );
					float px = random.Part() * CellSize, pz = random.Part() * CellSize;
					Place( layer, model, patch.Squares, x, z, px, pz, random, ground, to );
				}
				continue;
			}
			int side = (int)MathF.Sqrt( pieces );
			float step = side > 0 ? CellSize / side : 0, off = step * 0.75f, start = step * 0.125f;
			for ( int n = 0; n < side * side; n++ )
			{
				var model = Pick( layer, weights, random );
				float px = random.Part() * off + n % side * step + start, pz = random.Part() * off + n / side * step + start;
				Place( layer, model, patch.Squares, x, z, px, pz, random, ground, to );
			}
		}
	}

	public delegate bool GroundAt( float x, float z, out float height, out Vec3 normal );

	static void Place( Layer layer, GrowthModel model, ulong squares, float x, float z, float px, float pz, Random random, GroundAt ground, List<Piece> to )
	{
		bool found = ground( x + px, z + pz, out float height, out var normal );
		var (right, up, forward) = (Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ);
		if ( model.OnSlope && found )
		{
			up = normal;
			right = Vec3.Normalize( Vec3.UnitX - up * up.X );
			forward = Vec3.Cross( right, up );
		}
		Turn( ref right, ref forward, random.Next( 360 ) );
		float size = 1 - (random.Next( 1000 ) / 500f - 1) * model.SizeNoise;
		var color = Vec3.Lerp( model.Color1, model.Color2, random.Part() );
		int square = Math.Min( (int)px, 7 ) + Math.Min( (int)pz, 7 ) * 8;
		if ( (squares >> square & 1) == 0 ) return;
		random.Part();  // how it sways
		if ( found ) to.Add( new Piece( layer, model, new Vec3( x + px, height, z + pz ), right * size, up * size, forward * size, color ) );
	}

	static GrowthModel Pick( Layer layer, int weights, Random random )
	{
		if ( weights == 0 ) return layer.Models[0];
		int at = random.Next( weights );
		foreach ( var model in layer.Models )
		{
			at -= model.Weight;
			if ( at < 0 ) return model;
		}
		return layer.Models[0];
	}

	static void Turn( ref Vec3 a, ref Vec3 b, int degrees )
	{
		float angle = degrees * MathF.PI / 180, cos = MathF.Cos( angle ), sin = MathF.Sin( angle );
		(a, b) = (a * cos - b * sin, a * sin + b * cos);
	}

	/// <summary>The C library's rand() of Guerrilla's compiler.</summary>
	sealed class Random
	{
		uint _state;

		public Random( uint seed ) => _state = seed;

		public int Next( int below )
		{
			_state = _state * 214013 + 2531011;
			return (int)(_state >> 16 & 0x7FFF) % below;
		}

		/// <summary>0 to 0.999.</summary>
		public float Part() => Next( 1000 ) / 1000f;
	}
}

/// <summary>
/// A mesh of Guerrilla's undergrowth (.cfmesh_pc version 4, Re-Mars-tered's 5, whose vertices have no tangent): a few parts, each drawn up to a distance
/// of its own. Armageddon's rubble and litter are version 5 too, with a mesh block of version 9 (<see cref="ModelMesh"/>), whose buffers are in it.
/// </summary>
public sealed class FoliageMesh
{
	/// <summary>A part, and where it starts fading out and is gone, in metres.</summary>
	public sealed record Part( int Material, List<int> Triangles, float FadeFrom, float FadeTo );

	const int Block = 0x40, SubmeshSize = 44, BlockSize = 20;

	public Vec3[] Positions { get; }
	public Vec3[] Normals { get; }
	public Vec2[] Uvs { get; }
	public List<Part> Parts { get; } = new();
	public List<GameMaterial> Materials { get; }

	public FoliageMesh( byte[] c )
	{
		if ( Bytes.I32( c, 4 ) == 5 && Bytes.I32( c, 0x08 ) == Block && ModelMesh.Is( c, Block ) )
		{
			var mesh = new ModelMesh( c, Block, c, Block );
			(Positions, Normals, Uvs) = (mesh.Positions, mesh.Normals, mesh.Uvs[0]);
			Materials = GameMaterial.ReadMesh( c, 0x24, false );
			for ( int k = 0, at = Bytes.I32( c, MeshBuffers.HeaderAt( 4, false ) ); k < Bytes.I32( c, MeshBuffers.HeaderAt( 3, false ) ); k++, at += 24 )
			{
				int submesh = Bytes.I32( c, at + 16 );
				if ( submesh >= 0 && submesh < mesh.Submeshes.Count )
					foreach ( var (material, triangles) in mesh.Submeshes[submesh] ) Parts.Add( new Part( material, triangles, Bytes.F32( c, at + 8 ), Bytes.F32( c, at + 12 ) ) );
			}
			return;
		}
		if ( Bytes.I32( c, 4 ) is not (4 or 5) || Bytes.I32( c, Block ) != 5 ) throw new InvalidDataException( "not a foliage mesh (version 4 or 5)" );
		bool remastered = Bytes.I32( c, 4 ) == 5;
		int submeshes = Bytes.I32( c, Block + 8 ), table = MeshBuffers.TableAt( Block ), vertices = Bytes.I32( c, Block + 0x10 ), indices = Bytes.I32( c, Block + 0x1C );
		int vertexSize = Bytes.U8( c, Block + 0x14 ), uvAt = vertexSize - 4 * Bytes.U8( c, Block + 0x16 );
		if ( vertexSize != (remastered ? 20 : 24) || uvAt is < 16 or > 20 || Bytes.U8( c, Block + 0x24 ) != 2 || Bytes.U8( c, Block + 0x25 ) != 1 || submeshes is < 0 or > 256 || vertices is < 0 or > 65536 || indices < 0 )
			throw new InvalidDataException( "an unexpected foliage mesh" );
		var firstBlock = new int[submeshes + 1];
		for ( int s = 0; s < submeshes; s++ ) firstBlock[s + 1] = firstBlock[s] + Bytes.I32( c, table + s * SubmeshSize );
		// Its indices and vertices are in the block, each on 16 bytes
		int indexAt = Bytes.Align( table + submeshes * SubmeshSize + firstBlock[submeshes] * BlockSize, 16 ), vertexAt = Bytes.Align( indexAt + indices * 2, 16 );

		Positions = new Vec3[vertices];
		Normals = new Vec3[vertices];
		Uvs = new Vec2[vertices];
		for ( int v = 0; v < vertices; v++ )
		{
			int p = vertexAt + v * vertexSize;
			Positions[v] = ZoneFile.V( c, p );
			Normals[v] = Vec3.Normalize( new Vec3( Bytes.U8( c, p + 12 ), Bytes.U8( c, p + 13 ), Bytes.U8( c, p + 14 ) ) / 127.5f - Vec3.One );
			Uvs[v] = new Vec2( Bytes.I16( c, p + uvAt ), Bytes.I16( c, p + uvAt + 2 ) ) / 1024f;
		}
		Materials = GameMaterial.ReadMesh( c, 0x20, remastered );

		// Its detail levels: all that are in range are drawn together
		int levels = Bytes.I32( c, MeshBuffers.HeaderAt( 3, remastered ) ), levelAt = Bytes.I32( c, MeshBuffers.HeaderAt( 4, remastered ) );
		for ( int k = 0; k < levels; k++ )
		{
			int level = levelAt + k * 24, submesh = Bytes.I32( c, level + 16 );
			if ( submesh < 0 || submesh >= submeshes ) continue;
			for ( int b = firstBlock[submesh]; b < firstBlock[submesh + 1]; b++ )
			{
				int block = table + submeshes * SubmeshSize + b * BlockSize, from = Bytes.I32( c, block + 4 ), many = Bytes.I32( c, block + 8 );
				if ( from < 0 || many < 0 || from + many > indices ) throw new InvalidDataException( "a foliage part past its triangles" );
				var triangles = new List<int>( many );
				for ( int i = 0; i + 2 < many; i += 3 )
				{
					int at = indexAt + (from + i) * 2, x = Bytes.U16( c, at ), y = Bytes.U16( c, at + 2 ), z = Bytes.U16( c, at + 4 );
					if ( x >= vertices || y >= vertices || z >= vertices ) throw new InvalidDataException( $"a vertex past the {vertices}" );
					triangles.Add( y );  // the other way round from the game's: s&box's front is anticlockwise
					triangles.Add( x );
					triangles.Add( z );
				}
				Parts.Add( new Part( Bytes.U16( c, block ), triangles, Bytes.F32( c, level + 8 ), Bytes.F32( c, level + 12 ) ) );
			}
		}
	}
}
