using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Characters;

/// <summary>
/// A clip for game code to blend, as a byte array of little-endian int32 and float32, in s&amp;box's inches and axes:
///   "RFGC", version 1, frames, frames a second, bones, seconds to blend in, seconds to blend out, how far the whole character moves over it (3)
///   a bone, as many as the model has: its parent, where it is from that at rest (3), flags
///   with flag 1 (the clip moves it): rotations (4 each), positions from its parent (3 each) and how much the clip has of it (1 each); with flags 2, 4
///   and 8 there is one of these a frame, without only one
///   then, if there is more, the root track (the character's own movement from where it starts): flags (2 turns, 4 moves), then its rotations (4 each)
///   and positions (3 each) as a bone's
/// </summary>
public static class ClipData
{
	/// <param name="tracks">The clip's, by the bone each moves.</param>
	/// <param name="mirror">The bone each takes its place from instead, on the other side.</param>
	/// <param name="skip">Every how many of the clip's frames are kept.</param>
	public static byte[] Write( Animation clip, Animation.Track[] tracks, List<RigBone> bones, int[] mirror, int skip, Func<Vec3, Vector3> point )
	{
		var bytes = new List<byte>();
		void I( int value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void F( float value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void V( Vector3 v ) { F( v.x ); F( v.y ); F( v.z ); }
		int Many( bool moves ) => moves ? clip.Frames / skip + 1 : 1;

		I( 0x43474652 );
		I( 1 );
		I( Many( true ) );
		F( Animation.FramesPerSecond / skip );
		I( bones.Count );
		F( clip.BlendIn );
		F( clip.BlendOut );
		V( point( mirror is null ? clip.Movement : new Vec3( -clip.Movement.X, clip.Movement.Y, clip.Movement.Z ) ) );
		for ( int b = 0; b < bones.Count; b++ )
		{
			var track = tracks[mirror?[b] ?? b];
			I( bones[b].Parent );
			V( point( bones[b].Offset ) );
			if ( track is null )
			{
				I( 0 );
				continue;
			}
			bool turns = track.Rotations.Length > 1, moves = track.Positions.Length > 1, changes = track.Weights.Length > 1;
			I( 1 | (turns ? 2 : 0) | (moves ? 4 : 0) | (changes ? 8 : 0) );
			for ( int n = 0; n < Many( turns ); n++ )
			{
				var q = track.RotationAt( n * skip );
				var turn = Units.Turn( mirror is null ? q : new Quat( q.X, -q.Y, -q.Z, q.W ) );
				F( turn.x );
				F( turn.y );
				F( turn.z );
				F( turn.w );
			}
			for ( int n = 0; n < Many( moves ); n++ )
			{
				var at = track.PositionAt( n * skip );
				// The root bone's place is kept in the root track's frame, as the root's own movement is (the header's movement is
				// it turned back by the root's turn): turned back here, so the character steps the way it faces (plyr_opn_ammo,
				// whose root is turned 180°, steps in to the crate)
				if ( bones[b].Parent < 0 && clip.Root is { Rotations.Length: > 0 } turned ) at = Vec3.Transform( at, Quat.Conjugate( turned.RotationAt( n * skip ) ) );
				V( point( bones[b].Offset + (mirror is null ? at : new Vec3( -at.X, at.Y, at.Z )) ) );
			}
			for ( int n = 0; n < Many( changes ); n++ ) F( track.WeightAt( n * skip ) );
		}
		if ( clip.Root is { } root && (root.Rotations.Length > 0 || root.Positions.Length > 0) )
		{
			bool turns = root.Rotations.Length > 1, moves = root.Positions.Length > 1;
			I( (turns ? 2 : 0) | (moves ? 4 : 0) );
			for ( int n = 0; n < Many( turns ); n++ )
			{
				var q = root.Rotations.Length > 0 ? root.RotationAt( n * skip ) : Quat.Identity;
				var turn = Units.Turn( mirror is null ? q : new Quat( q.X, -q.Y, -q.Z, q.W ) );
				F( turn.x );
				F( turn.y );
				F( turn.z );
				F( turn.w );
			}
			for ( int n = 0; n < Many( moves ); n++ )
			{
				var at = root.Positions.Length > 0 ? root.PositionAt( n * skip ) : Vec3.Zero;
				V( point( mirror is null ? at : new Vec3( -at.X, at.Y, at.Z ) ) );
			}
		}
		return bytes.ToArray();
	}
}

/// <summary>A clip's data, below its character.</summary>
public class ClipLoader : ResourceLoader<CharacterMount>
{
	readonly CharacterLoader _character;
	readonly string _clip;
	readonly bool _mirrored;

	public ClipLoader( CharacterLoader character, string clip, bool mirrored )
	{
		_character = character;
		_clip = clip;
		_mirrored = mirrored;
	}

	protected override object Load() => _character.ReadClipData( _clip, _mirrored );
}

/// <summary>What animations a character has for a kind of weapon.</summary>
public class SetLoader : ResourceLoader<CharacterMount>
{
	readonly List<string> _sets;
	readonly string _group;

	public SetLoader( List<string> sets, string group )
	{
		_sets = sets;
		_group = group;
	}

	protected override object Load() => Host.AnimationsOf( _sets, _group );
}
