using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Formats;

/// <summary>A material as the games' mesh files have it.</summary>
public sealed class GameMaterial
{
	/// <summary>Its name's hash.</summary>
	public uint Name { get; set; }
	/// <summary>Its shader's name hash.</summary>
	public uint Shader { get; set; }
	/// <summary>1: see-through, 2: cut out by its colour texture's alpha.</summary>
	public uint Flags { get; set; }
	/// <summary>Texture names by slot hash.</summary>
	public Dictionary<uint, string> Textures { get; } = new();
	/// <summary>The first three numbers of each constant, by name hash.</summary>
	public Dictionary<uint, Vec3> Constants { get; } = new();
	/// <summary>The fourth number of each constant, by name hash.</summary>
	public Dictionary<uint, float> Fourths { get; } = new();

	public string Texture( string slot ) => Textures.GetValueOrDefault( Bytes.Hash( slot ) );
	public Vec3 Constant( string name, Vec3 otherwise ) => Constants.TryGetValue( Bytes.Hash( name ), out var value ) ? value : otherwise;

	/// <summary>The materials of a mesh or material file, by where its list of them, how many there are, and the texture names are.</summary>
	/// <param name="texturesAt">Where a material's textures start in it: 0x20 in Guerrilla, 0x24 in Armageddon.</param>
	/// <param name="pointer">The bytes of one of the list's numbers: 8 in Re-Mars-tered.</param>
	public static List<GameMaterial> Read( byte[] c, int list, int count, int names, int texturesAt, int pointer = 4 )
	{
		if ( count is < 0 or > 1024 ) throw new InvalidDataException( $"{count} materials" );
		var materials = new List<GameMaterial>();
		for ( int k = 0; k < count; k++ )
		{
			int at = Bytes.I32( c, list + k * pointer ), textures = Bytes.U16( c, at + 0x10 ), constants = Bytes.U8( c, at + 0x12 );
			var material = new GameMaterial { Shader = Bytes.U32( c, at + 4 ), Name = Bytes.U32( c, at + 8 ), Flags = Bytes.U32( c, at + 12 ) };
			for ( int t = 0; t < textures; t++ )
			{
				int e = at + texturesAt + t * 12;
				var name = Bytes.Name( c, names + Bytes.I32( c, e ) );
				if ( name.EndsWith( ".tga", StringComparison.OrdinalIgnoreCase ) ) name = name.Substring( 0, name.Length - 4 );
				if ( !name.Equals( "missing", StringComparison.OrdinalIgnoreCase ) ) material.Textures.TryAdd( Bytes.U32( c, e + 4 ), name );
			}
			int hashes = at + texturesAt + textures * 12, values = Bytes.Align( hashes + constants * 4, 16 );
			for ( int n = 0; n < constants; n++ )
			{
				int v = values + n * 16;
				material.Constants[Bytes.U32( c, hashes + n * 4 )] = new Vec3( Bytes.F32( c, v ), Bytes.F32( c, v + 4 ), Bytes.F32( c, v + 8 ) );
				material.Fourths[Bytes.U32( c, hashes + n * 4 )] = Bytes.F32( c, v + 12 );
			}
			materials.Add( material );
		}
		return materials;
	}

	/// <summary>The materials a mesh file's header tells of.</summary>
	public static List<GameMaterial> ReadMesh( byte[] c, int texturesAt, bool remastered )
	{
		int Field( int number ) => Bytes.I32( c, MeshBuffers.HeaderAt( number, remastered ) );
		return Read( c, Field( 0 ), Field( 1 ), Field( 2 ), texturesAt, remastered ? 8 : 4 );
	}

	/// <summary>
	/// The materials of a material file (.mat_pc): Guerrilla's version 1; Re-Mars-tered's version 2 with 8-byte offsets (+0x0C 0); Armageddon's
	/// version 2 laid out as Guerrilla's, its materials' textures from +0x24.
	/// </summary>
	public static List<GameMaterial> ReadFile( byte[] c )
	{
		if ( Bytes.U32( c, 0 ) != 0xB01DFACE || Bytes.I32( c, 4 ) is not (1 or 2) ) throw new InvalidDataException( "not a material file (version 1 or 2)" );
		if ( Bytes.I32( c, 4 ) == 2 && Bytes.I32( c, 0x0C ) == 0 ) return Read( c, Bytes.I32( c, 0x10 ), Bytes.I32( c, 0x18 ), Bytes.I32( c, 0x20 ), 0x20, 8 );
		if ( Bytes.I32( c, 4 ) == 2 ) return Read( c, Bytes.I32( c, 0x0C ), Bytes.I32( c, 0x10 ), Bytes.I32( c, 0x14 ), 0x24 );
		return Read( c, Bytes.I32( c, 0x0C ), Bytes.I32( c, 0x10 ), Bytes.I32( c, 0x14 ), 0x20 );
	}
}
