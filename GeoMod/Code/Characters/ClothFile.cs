using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Characters;

/// <summary>How a piece of clothing swings (.sim_pc): nodes hanging from each other on links, kept out of the wearer's body by capsules.</summary>
/// <remarks>
/// 0x04: name, 0x20: passes, 0x24: air resistance, 0x28: the wind's multiplier and what is added to it, 0x30: gravity's multiplier, 0x34: share of the
/// wearer's motion, 0x38: nodes, anchors among them, links, capsules; then 36 bytes a node, 16 a link, 52 a capsule.
/// In Guerrilla the anchors come first, 0x38 is how many, 0x3C how many other nodes, and a link's nodes are two bytes each.
/// </remarks>
public sealed class ClothFile
{
	/// <param name="Bone">Of the clothing's own skeleton, or -1: then it is placed from its parent's.</param>
	/// <param name="Parent">The node it hangs from; -1 for an anchor, which is fixed to its bone.</param>
	/// <param name="ParentLink">The link it hangs on, or -1.</param>
	/// <param name="Capsules">A bit for each capsule it is kept out of.</param>
	/// <param name="Wind">How strongly the wind takes it.</param>
	/// <param name="Offset">From its bone.</param>
	public readonly record struct Node( int Bone, int Parent, int ParentLink, bool Anchor, uint Capsules, float Wind, Vec3 Offset );

	/// <param name="Capsules">A bit for each capsule it is kept out of.</param>
	/// <param name="Stretch">How far from its length, as a share of it, it can get before it is pulled straight back.</param>
	public readonly record struct Link( int A, int B, uint Capsules, float Length, float Stretch );

	/// <param name="Bone">Of the wearer's skeleton, or -1: then it is placed from the wearer itself.</param>
	/// <param name="Rounded">Whether its ends are round; else it is only there between them.</param>
	/// <param name="Position">The middle of its first end, from its bone.</param>
	public readonly record struct Capsule( int Bone, bool Rounded, float Radius, float Height, Vec3 Position, Vec3 Axis );

	public int Passes { get; }
	/// <summary>The share of its speed a node keeps each thirtieth of a second.</summary>
	public float Air { get; }
	public float WindMultiplier { get; }
	public float WindAdded { get; }
	public float Gravity { get; }
	/// <summary>The share of the wearer's motion that moves the cloth along.</summary>
	public float Motion { get; }
	public List<Node> Nodes { get; } = new();
	public List<Link> Links { get; } = new();
	public List<Capsule> Capsules { get; } = new();

	const int HeaderSize = 0x54, NodeSize = 36, LinkSize = 16, CapsuleSize = 52;
	const byte None = 0xFF;

	public ClothFile( byte[] file, bool guerrilla )
	{
		int version = Bytes.I32( file, 0 ), anchors = guerrilla ? Bytes.I32( file, 0x38 ) : 0, nodes = guerrilla ? anchors + Bytes.I32( file, 0x3C ) : Bytes.I32( file, 0x38 ), links = Bytes.I32( file, 0x40 ), capsules = Bytes.I32( file, 0x44 );
		if ( version != 1 ) throw new InvalidDataException( $"cloth version {version}" );
		if ( nodes is < 0 or > 255 || links is < 0 or > 65535 || capsules is < 0 or > 31 ) throw new InvalidDataException( $"a cloth of {nodes} nodes, {links} links and {capsules} capsules" );
		if ( HeaderSize + nodes * NodeSize + links * LinkSize + capsules * CapsuleSize != file.Length ) throw new InvalidDataException( "a cloth file's size isn't what its counts make it" );

		Passes = Math.Clamp( Bytes.I32( file, 0x20 ), 1, 16 );
		Air = Bytes.F32( file, 0x24 );
		WindMultiplier = Bytes.F32( file, 0x28 );
		WindAdded = Bytes.F32( file, 0x2C );
		Gravity = Bytes.F32( file, 0x30 );
		Motion = Bytes.F32( file, 0x34 );

		Vec3 V( int o ) => new( Bytes.F32( file, o ), Bytes.F32( file, o + 4 ), Bytes.F32( file, o + 8 ) );
		int Number( byte value, int count ) => value == None ? -1 : value < count ? value : throw new InvalidDataException( $"number {value} of {count}" );
		int at = HeaderSize;
		for ( int i = 0; i < nodes; i++, at += NodeSize )
		{
			int parent = i < anchors ? -1 : Number( Bytes.U8( file, at + 1 ), nodes );
			// Guerrilla reads the link as signed: one past 127 is none
			int link = guerrilla && Bytes.U8( file, at + 2 ) > 127 ? -1 : Number( Bytes.U8( file, at + 2 ), links );
			Nodes.Add( new Node( Number( Bytes.U8( file, at ), 255 ), parent, link, parent < 0, Bytes.U32( file, at + 4 ), Bytes.F32( file, at + 8 ), V( at + 12 ) ) );
		}
		for ( int i = 0; i < links; i++, at += LinkSize )
		{
			int a = guerrilla ? Bytes.U16( file, at ) : Bytes.U8( file, at ), b = guerrilla ? Bytes.U16( file, at + 2 ) : Bytes.U8( file, at + 1 );
			if ( a >= nodes || b >= nodes ) throw new InvalidDataException( $"link {i} has an end at no node" );
			Links.Add( new Link( a, b, Bytes.U32( file, at + 4 ), Bytes.F32( file, at + 8 ), Bytes.F32( file, at + 12 ) ) );
		}
		for ( int i = 0; i < capsules; i++, at += CapsuleSize )
			Capsules.Add( new Capsule( Bytes.I32( file, at ), Bytes.I32( file, at + 4 ) != 0, Bytes.F32( file, at + 8 ), Bytes.F32( file, at + 12 ), V( at + 16 ), V( at + 28 ) ) );
	}
}
