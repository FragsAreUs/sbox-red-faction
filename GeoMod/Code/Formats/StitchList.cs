using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Formats;

/// <summary>One of the pieces a stitch list places: a stitch piece (.cstch_pc) by name, in Armageddon's metres and axes.</summary>
/// <param name="List">Which of the zone's nine sub-zones it is listed with.</param>
/// <param name="Right">Its turn: where its own right, up and forward point in the world.</param>
public readonly record struct StitchPiece( string Name, int List, Vec3 Position, Vec3 Right, Vec3 Up, Vec3 Forward, int Flags );

/// <summary>A decal a stitch list lays onto whatever is inside its box: its textures by name (without .tga), its size, opacity and colour.</summary>
public readonly record struct StitchDecal( Vec3 Position, Vec3 Right, Vec3 Up, Vec3 Forward, Vec3 Size, string Color, string Specular, float Opacity, Vec3 Tint );

/// <summary>
/// A zone's stitch list (.stchlst_pc, "STCH" version 11): where Armageddon's level geometry goes. Its rock walls, cave ceilings, ledges, roads and
/// bridges are stitch pieces, which its zones don't place: this file does, besides the decals laid onto them.
/// </summary>
/// <remarks>
/// 0x00 "STCH", 11, the size of the decals' texture names, their count; the names from 0x10, to 4. Then 0x110 bytes of counts: +0x24 + 4n the pieces
/// of list n, +0x6C + 4n its decals. Then nine lists, one a sub-zone: the size of its names, the names (to 4), 100 bytes a piece, 132 bytes a decal.
/// A piece: where its name starts, its position, its turn (rows right, up, forward), flags (0 or 4), -1, 0, 1, the area it covers seen from above
/// (x and z from, to), then what the game fills in. A decal: position, turn, size (along right, up and forward), where its colour and specular
/// textures' names start, two numbers not known, opacity, colour. After the lists: a word a piece (0), the collision trees' count, then for each
/// tree four words, then from a multiple of 16 the trees ("MOPP", Havok's), which reach to the file's end.
/// </remarks>
public sealed class StitchList
{
	const uint Magic = 0x48435453;
	const int Version = 11, Lists = 9, Counts = 0x110, PieceSize = 100, DecalSize = 132;

	public List<StitchPiece> Pieces { get; } = new();
	public List<StitchDecal> Decals { get; } = new();

	/// <summary>How many collision trees it has: the game finds what is hit among its pieces with them.</summary>
	public int Trees { get; }

	public StitchList( byte[] b )
	{
		if ( Bytes.U32( b, 0 ) != Magic || Bytes.I32( b, 4 ) != Version ) throw new InvalidDataException( "not a stitch list (version 11)" );
		int textures = 0x10, counts = Bytes.Align( textures + Bytes.I32( b, 8 ), 4 ), at = counts + Counts;
		string Texture( int start )
		{
			var name = Bytes.Name( b, textures + start );
			return name.EndsWith( ".tga", StringComparison.OrdinalIgnoreCase ) ? name.Substring( 0, name.Length - 4 ) : name;
		}
		for ( int list = 0; list < Lists; list++ )
		{
			int pieces = Bytes.I32( b, counts + 0x24 + list * 4 ), decals = Bytes.I32( b, counts + 0x6C + list * 4 );
			if ( pieces < 0 || decals < 0 || pieces > 100_000 || decals > 100_000 ) throw new InvalidDataException( $"list {list}: {pieces} pieces, {decals} decals" );
			int names = at + 4;
			at = Bytes.Align( names + Bytes.I32( b, at ), 4 );
			for ( int k = 0; k < pieces; k++, at += PieceSize )
				Pieces.Add( new StitchPiece( Bytes.Name( b, names + Bytes.I32( b, at ) ).ToLowerInvariant(), list, V( b, at + 4 ), V( b, at + 0x10 ), V( b, at + 0x1C ), V( b, at + 0x28 ), Bytes.I32( b, at + 0x34 ) ) );
			for ( int k = 0; k < decals; k++, at += DecalSize )
				Decals.Add( new StitchDecal( V( b, at ), V( b, at + 0x0C ), V( b, at + 0x18 ), V( b, at + 0x24 ), V( b, at + 0x30 ), Texture( Bytes.I32( b, at + 0x3C ) ),
					Texture( Bytes.I32( b, at + 0x40 ) ), Bytes.F32( b, at + 0x4C ), V( b, at + 0x50 ) ) );
		}

		at += Pieces.Count * 4;
		Trees = Bytes.I32( b, at );
		if ( Trees < 0 || Trees > Pieces.Count + 1 ) throw new InvalidDataException( $"{Trees} collision trees" );
		at = Bytes.Align( at + 4 + Trees * 14, 16 );
		if ( Trees > 0 && Bytes.U32( b, at ) != 0x50504F4D ) throw new InvalidDataException( "no collision tree where the pieces end" );
	}

	static Vec3 V( byte[] b, int at ) => new( Bytes.F32( b, at ), Bytes.F32( b, at + 4 ), Bytes.F32( b, at + 8 ) );
}
