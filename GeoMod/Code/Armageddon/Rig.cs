using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Armageddon;

/// <param name="Parent">An earlier bone, or -1.</param>
/// <param name="Position">Where it is in the rest pose, in the model; nothing is turned there.</param>
/// <param name="Offset">From its parent.</param>
public readonly record struct RigBone( string Name, int Parent, Vec3 Position, Vec3 Offset );

/// <summary>A skeleton (.rig_pc).</summary>
/// <remarks>0x24: bones, 0x30: tags; 0x40: a hash a bone, then 36 bytes a bone (name, -position, offset, parent, -1), 60 a tag, and the names.</remarks>
public sealed class Rig
{
	public List<RigBone> Bones { get; } = new();

	public Rig( byte[] file )
	{
		int bones = Bytes.I32( file, 0x24 ), tags = Bytes.I32( file, 0x30 );
		if ( bones is <= 0 or > 256 || tags is < 0 or > 4096 ) throw new InvalidDataException( $"a rig of {bones} bones" );
		int at = 0x40 + 4 * bones, names = at + 36 * bones + 60 * tags;
		Vec3 V( int o ) => new( Bytes.F32( file, o ), Bytes.F32( file, o + 4 ), Bytes.F32( file, o + 8 ) );
		for ( int i = 0; i < bones; i++, at += 36 )
		{
			int parent = Bytes.I32( file, at + 28 );
			if ( parent >= i || parent < -1 ) throw new InvalidDataException( $"bone {i}'s parent is {parent}" );
			Bones.Add( new RigBone( Bytes.Name( file, names + Bytes.I32( file, at ) ), parent, -V( at + 4 ), V( at + 16 ) ) );
		}
	}
}
