using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Characters;

/// <param name="Parent">An earlier bone, or -1.</param>
/// <param name="Position">Where it is in the rest pose, in the model; nothing is turned there.</param>
/// <param name="Offset">From its parent.</param>
public readonly record struct RigBone( string Name, int Parent, Vec3 Position, Vec3 Offset );

/// <summary>A place on a bone for something to be attached to.</summary>
/// <param name="Right">Which way it is turned, with Up and Forward.</param>
/// <param name="Position">From its bone.</param>
public readonly record struct RigTag( string Name, int Bone, Vec3 Right, Vec3 Up, Vec3 Forward, Vec3 Position );

/// <summary>A skeleton (.rig_pc), the same in both games.</summary>
/// <remarks>0x24: bones, 0x30: tags; 0x40: a hash a bone, then 36 bytes a bone (name, -position, offset, parent, -1), 60 a tag, and the names.</remarks>
public sealed class Rig
{
	public List<RigBone> Bones { get; } = new();
	public List<RigTag> Tags { get; } = new();

	public Rig( byte[] file )
	{
		int bones = Bytes.I32( file, 0x24 ), tags = Bytes.I32( file, 0x30 );
		if ( bones is <= 0 or > 256 || tags is < 0 or > 4096 ) throw new InvalidDataException( $"a rig of {bones} bones" );
		// A word for each bone, then bones of 36 bytes; three test rigs no table names have no words, or bones of 32 bytes
		foreach ( var (words, size) in new[] { (4, 36), (0, 36), (4, 32) } )
			if ( Read( file, bones, tags, words, size ) ) return;
		throw new InvalidDataException( "a rig laid out in no way known" );
	}

	bool Read( byte[] file, int bones, int tags, int words, int size )
	{
		Bones.Clear();
		Tags.Clear();
		int at = 0x40 + words * bones, names = at + size * bones + 60 * tags;
		if ( names >= file.Length ) return false;
		bool Named( int offset ) => offset >= 0 && names + offset < file.Length;
		Vec3 V( int o ) => new( Bytes.F32( file, o ), Bytes.F32( file, o + 4 ), Bytes.F32( file, o + 8 ) );
		for ( int i = 0; i < bones; i++, at += size )
		{
			int parent = Bytes.I32( file, at + 28 );
			if ( parent >= i || parent < -1 || !Named( Bytes.I32( file, at ) ) ) return false;
			Bones.Add( new RigBone( Bytes.Name( file, names + Bytes.I32( file, at ) ), parent, -V( at + 4 ), V( at + 16 ) ) );
		}
		for ( int i = 0; i < tags; i++, at += 60 )
		{
			if ( !Named( Bytes.I32( file, at ) ) ) return false;
			Tags.Add( new RigTag( Bytes.Name( file, names + Bytes.I32( file, at ) ), Bytes.I32( file, at + 52 ), V( at + 4 ), V( at + 16 ), V( at + 28 ), V( at + 40 ) ) );
		}
		return true;
	}
}
