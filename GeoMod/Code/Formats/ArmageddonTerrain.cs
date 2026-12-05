using GeoMod.Guerrilla;
using TerrainMaterial = GeoMod.Guerrilla.TerrainMaterial;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Formats;

/// <summary>
/// One of Armageddon's terrain files (.cterrain_pc with its .gterrain_pc, "TERR" version 42): a zone's ground material and cliffs, the heights its
/// collision has, what its ground is made of, its foliage, and its ground as seen from afar. Zones without ground (caves, most of them) have a header
/// and next to nothing else: their level is all stitch pieces (see <see cref="StitchList"/>).
/// </summary>
/// <remarks>
/// It is read in the order the game's loader walks it, each part from a multiple of 4 or 16; every one of the game's is read to its last byte.
/// 0x00 "TERR", 42, whether it has ground, the texture names' count and size, the foliage names' count and size, the stitch names' size, a word,
/// stitch placements (20 bytes each). From 0x28 those names, then 0x420 bytes of the zone's data (+0x04 its box; +0x24 occluders; +0x4C sub-zones;
/// +0x64 the layer map's bytes, +0x6C its materials; +0x78 undergrowth layers, +0x84 their records; +0x94 invisible walls; +0x9C -1 without a height
/// field; +0xA0 cliff materials; +0xAC foliage layers, +0xB4 cells, +0xBC patches, +0xC4 its buffer's size). With ground: the ground's materials
/// (names, a word each, a map, a word a material, the materials) and the height field (Havok 2010: "MCKH"). A word a sub-zone; the cliffs' materials,
/// each with names of its own; the stitch pieces' collision ("MCKH", empty); the invisible walls (8 bytes each, "MCKH"); the layer map (2 bits a
/// cell, a word a material, their names, a word a material); undergrowth, as Guerrilla's (none in the game); the foliage (32 bytes a layer, 16 a
/// model, each layer's names, 12 bytes a cell, 16 a patch, then from 16 its buffer); with ground, nine 48-byte records and nine mesh blocks of
/// version 9, its far meshes, and their material; 24 bytes an occluder.
/// </remarks>
public sealed class ArmageddonTerrain
{
	const uint Magic = 0x52524554, Havok = 0x484B434D;
	const int DataSize = 0x420;

	public bool HasGround { get; }

	/// <summary>The zone's box, from its lowest corner.</summary>
	public Vec3 Low { get; }
	public Vec3 High { get; }

	/// <summary>What its ground is drawn with: its four layers, blend map and colour map (Alpha_Map_0 the blend map); null without ground.</summary>
	public TerrainMaterial Ground { get; }

	/// <summary>Its cliffs: the sub-zones' render blocks of material 3 + n are drawn with the nth.</summary>
	public List<TerrainMaterial> Cliffs { get; } = new();

	/// <summary>The far meshes' material: the zone's colour map alone.</summary>
	public TerrainMaterial Far { get; }

	/// <summary>Its foliage layers, cells and patches (the pieces are scattered by the game itself).</summary>
	public int FoliageLayers { get; }
	public int FoliageCells { get; }
	public int FoliagePatches { get; }
	public List<string> FoliageMeshes { get; } = new();

	public int InvisibleWalls { get; }
	public int Occluders { get; }

	/// <summary>What the ground is made of, for sounds and effects: 512 rows along z of 512 cells along x (255 m), 2 bits each for one of the materials. Null without.</summary>
	public byte[] LayerCells { get; }
	public List<string> LayerMaterials { get; } = new();

	readonly byte[] _t;
	readonly int _heightField = -1, _heightEnd;
	readonly List<int> _farBlocks = new();

	public ArmageddonTerrain( byte[] t )
	{
		_t = t;
		if ( Bytes.U32( t, 0 ) != Magic || Bytes.I32( t, 4 ) != 42 ) throw new InvalidDataException( "not a terrain file (version 42)" );
		int I( int at ) => Bytes.I32( t, at );
		HasGround = I( 8 ) != 0;
		int p = 0x28;
		int foliageNames = Bytes.Align( Bytes.Align( p + I( 16 ), 4 ) + I( 28 ) + I( 36 ) * 20, 4 );
		int data = Bytes.Align( foliageNames + I( 24 ), 4 );
		// Each name from an even place, with at least two NULs after it
		for ( int at = foliageNames; at < foliageNames + I( 24 ) && FoliageMeshes.Count < I( 20 ); at++ )
		{
			var name = Bytes.Name( t, at );
			if ( name.Length == 0 ) continue;
			FoliageMeshes.Add( name.ToLowerInvariant() );
			at += name.Length;
		}
		int D( int field ) => I( data + field );
		Low = V( t, data + 4 );
		High = V( t, data + 0x10 );
		p = data + DataSize;
		if ( HasGround )
		{
			Ground = ReadSet( ref p, true ).FirstOrDefault( x => x.Texture( "Alpha_Map_0" ) is not null );
			if ( D( 0x9C ) != -1 )
			{
				_heightField = p;
				p += Section( p );
				_heightEnd = p;
			}
		}
		p = Bytes.Align( p, 4 ) + D( 0x4C ) * 4;
		int cliffs = Count( D( 0xA0 ), 64 );
		if ( HasGround && cliffs > 0 )
		{
			p += 8 + cliffs * 8;
			for ( int k = 0; k < cliffs; k++ )
			{
				p = Bytes.Align( p, 4 );
				int names = p + 4;
				p = Bytes.Align( names + I( p ), 16 );
				if ( I( p ) > 0 ) Cliffs.Add( TerrainMaterial.Read( t, p, names, true ) );
				p += Math.Max( I( p ), 4 );
			}
		}
		p = Bytes.Align( Bytes.Align( p, 4 ) + 4, 16 );
		p += Section( p );
		InvisibleWalls = Count( D( 0x94 ), 100_000 );
		p = Bytes.Align( Bytes.Align( p, 4 ) + InvisibleWalls * 8, 16 );
		p += Section( p );
		p = Bytes.Align( p, 4 );
		if ( HasGround && D( 0x64 ) > 0 )
		{
			LayerCells = t.AsSpan( p, D( 0x64 ) ).ToArray();
			int many = Count( D( 0x6C ), 64 );
			p += D( 0x64 ) + many * 4;
			for ( int k = 0; k < many; k++ )
			{
				LayerMaterials.Add( Bytes.Name( t, p ).ToLowerInvariant() );
				p += LayerMaterials[k].Length + 1;
			}
			p = Bytes.Align( p, 4 ) + many * 4;
		}
		p = Bytes.Align( p, 4 );
		if ( HasGround && D( 0x78 ) > 0 ) throw new InvalidDataException( "undergrowth, as Guerrilla's" );
		FoliageLayers = Count( D( 0xAC ), 64 );
		if ( FoliageLayers > 0 )
		{
			int start = p, models = 0;
			for ( int k = 0; k < FoliageLayers; k++ ) models += Count( I( start + 32 * k ), 1000 );
			p += FoliageLayers * 32 + models * 16;
			for ( int k = 0; k < FoliageLayers; k++ )
			{
				for ( int m = 0; m < I( start + 32 * k ); m++ ) p += Bytes.Name( t, p ).Length + 1;
				p = Bytes.Align( p, 4 );
			}
			FoliageCells = Count( D( 0xB4 ), 1_000_000 );
			FoliagePatches = Count( D( 0xBC ), 1_000_000 );
			p = Bytes.Align( p + FoliageCells * 12 + FoliagePatches * 16, 16 ) + D( 0xC4 );
		}
		if ( HasGround )
		{
			p = Bytes.Align( p, 4 ) + 9 * 48;
			for ( int k = 0; k < 9; k++ )
			{
				if ( !ModelMesh.Is( t, p ) ) throw new InvalidDataException( $"far mesh {k} isn't a mesh block of version 9" );
				_farBlocks.Add( p );
				p += I( p + 8 );
			}
			Far = ReadSet( ref p, false ).FirstOrDefault();
		}
		Occluders = Count( D( 0x24 ), 100_000 );
		p = Bytes.Align( p, 4 ) + Occluders * 24;
		if ( p != t.Length ) throw new InvalidDataException( $"its parts end at 0x{p:X}, not at its end (0x{t.Length:X})" );
	}

	/// <summary>A set of materials: its names (their size first), with ground a word each and a map, a word a material, then the materials from 16 each.</summary>
	List<TerrainMaterial> ReadSet( ref int p, bool ground )
	{
		int I( int at ) => Bytes.I32( _t, at );
		p = Bytes.Align( p, 4 );
		int names = p + 4;
		p = names + I( p );
		int words = 0;
		if ( ground )
		{
			p = Bytes.Align( p, 4 );
			words = Count( I( p ), 64 );
			p += 4;
		}
		p = Bytes.Align( p, 16 );
		int many = Count( I( p + 4 ), 64 );
		p += 8 + many * 4;
		if ( ground ) p = Bytes.Align( p + words * 4, 16 ) + many * 4;
		var list = new List<TerrainMaterial>();
		for ( int k = 0; k < many; k++ )
		{
			p = Bytes.Align( p, 16 );
			int size = I( p );
			if ( size > 0 ) list.Add( TerrainMaterial.Read( _t, p, names, true ) );
			p += size == 0 ? 4 : size;
		}
		return list;
	}

	/// <summary>A Havok section's size ("MCKH", its size at +8).</summary>
	int Section( int at ) => Bytes.U32( _t, at ) == Havok ? Bytes.I32( _t, at + 8 ) : throw new InvalidDataException( $"no Havok section at 0x{at:X}" );

	/// <summary>
	/// The ground's heights from its collision, a Havok 2010 hkpCompressedSampledHeightFieldShape: 512 × 512 samples, 255/511 m apart, row by row along
	/// z from the zone's lowest x and z, in metres. Null without one. The shape: +0x00 samples across and along, +0x10 the step, 1, the step; +0x54 how
	/// many samples; +0x60 a sample's offset and scale (16 bits each, from the next multiple of 16 after them).
	/// </summary>
	public float[] Heights( out int samples, out float step )
	{
		samples = 0;
		step = 0;
		if ( _heightField < 0 ) return null;
		for ( int a = _heightField; a + 0x70 <= _heightEnd; a += 4 )
		{
			int x = Bytes.I32( _t, a ), z = Bytes.I32( _t, a + 4 );
			if ( x != z || x < 16 || x > 4096 ) continue;
			float each = Bytes.F32( _t, a + 0x10 );
			if ( each <= 0 || each > 4 || Bytes.F32( _t, a + 0x14 ) != 1 || Bytes.F32( _t, a + 0x18 ) != each || Bytes.I32( _t, a + 0x54 ) != x * z ) continue;
			int from = Bytes.Align( a + 0x68, 16 );
			if ( from + x * z * 2 > _heightEnd ) continue;
			float offset = Bytes.F32( _t, a + 0x60 ), scale = Bytes.F32( _t, a + 0x64 );
			var heights = new float[x * z];
			for ( int k = 0; k < heights.Length; k++ ) heights[k] = Bytes.U16( _t, from + k * 2 ) * scale + offset;
			samples = x;
			step = each;
			return heights;
		}
		throw new InvalidDataException( "no height field in its Havok section" );
	}

	/// <summary>
	/// The zone's nine far meshes, one a sub-zone, in metres from the zone's lowest corner. Their buffers are the .gterrain_pc's, one after another.
	/// A vertex: x and z as metres × 128 - 32,704, the height × 64, the normal's x and z (z's top bit turned).
	/// </summary>
	public List<(Vec3[] Positions, Vec3[] Normals, List<int> Triangles)> FarMeshes( byte[] g )
	{
		var list = new List<(Vec3[], Vec3[], List<int>)>();
		int data = 0;
		foreach ( int at in _farBlocks )
		{
			if ( Bytes.U32( g, data ) != Bytes.U32( _t, at + 4 ) ) throw new InvalidDataException( "a far mesh's buffers aren't its own" );
			var block = new ModelMesh( _t, at, g, data, true );
			if ( block.VertexSize != 8 ) throw new InvalidDataException( $"far mesh vertices of {block.VertexSize} bytes" );
			var positions = new Vec3[block.Vertices];
			var normals = new Vec3[block.Vertices];
			for ( int v = 0; v < positions.Length; v++ )
			{
				int p = block.VertexAt( v );
				positions[v] = new Vec3( (Bytes.I16( g, p ) + 32704) / 128f, Bytes.I16( g, p + 2 ) / 64f, (Bytes.I16( g, p + 4 ) + 32704) / 128f );
				float x = Bytes.U8( g, p + 6 ) / 127.5f - 1, z = (Bytes.U8( g, p + 7 ) ^ 0x80) / 127.5f - 1;
				normals[v] = Vec3.Normalize( new Vec3( x, MathF.Sqrt( MathF.Max( 1 - x * x - z * z, 0 ) ), z ) );
			}
			var triangles = new List<int>();
			foreach ( var submesh in block.Submeshes )
				foreach ( var part in submesh ) triangles.AddRange( part.Triangles );
			list.Add( (positions, normals, triangles) );
			data += Bytes.I32( _t, at + 0x0C );
		}
		return list;
	}

	static int Count( int value, int most ) => value >= 0 && value <= most ? value : throw new InvalidDataException( $"a count of {value}" );

	static Vec3 V( byte[] b, int at ) => new( Bytes.F32( b, at ), Bytes.F32( b, at + 4 ), Bytes.F32( b, at + 8 ) );
}
