using System.Globalization;
using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Characters;

/// <summary>
/// The places on a model for things to be at (a hand's grip, a muzzle), for game code. A line each, its parts with tabs between: the place's name in
/// lower case, the number of its bone, where it is from that (3) and how it is turned (4: x, y, z, w), in s&amp;box's inches and axes.
/// </summary>
public class TagsLoader : ResourceLoader<CharacterMount>
{
	public const string FileName = "tags.txt";

	readonly CharacterLoader _of;

	public TagsLoader( CharacterLoader of ) => _of = of;

	protected override object Load() => _of.ReadTags();

	/// <summary>
	/// A mesh that doesn't bend has only its tags' hashes: these are the names that are known of weapons', and of turrets' pieces, where the next piece
	/// stands (rfg.exe's tag names at 0x1311BF0, read by create_item_component RM 0xA736F0).
	/// </summary>
	static readonly string[] s_names =
	{
		"weapon_handle", "secondary_handle", "muzzle_flash", "shell_eject", "clip_bone", "attach_clip", "clip_attach", "attach_pack", "attach_nano_forge",
		"destruction", "destruction2", "blood", "attach_point", "blinking_light", "vent", "turret_swivel", "turret_body", "turret_head",
	};

	/// <param name="mesh">A .csmesh_pc.</param>
	public static string Write( byte[] mesh )
	{
		var names = s_names.ToDictionary( Bytes.Hash );
		return string.Join( '\n', CharacterFile.ReadTags( mesh ).Select( x => Line( x.Value with { Name = names.GetValueOrDefault( x.Key, x.Key.ToString( "x8" ) ) }, 1 ) ) );
	}

	public static string Write( Rig rig, float scale ) => string.Join( '\n', rig.Tags.Where( x => x.Bone >= 0 && x.Bone < rig.Bones.Count ).Select( x => Line( x, scale ) ) );

	static string Line( RigTag tag, float scale )
	{
		var at = Units.Point( tag.Position * scale );
		var turn = Rotation.LookAt( Units.Direction( Vec3.Normalize( tag.Forward ) ), Units.Direction( Vec3.Normalize( tag.Up ) ) );
		var numbers = new[] { at.x, at.y, at.z, turn.x, turn.y, turn.z, turn.w };
		return $"{tag.Name.ToLowerInvariant()}\t{tag.Bone}\t{string.Join( '\t', numbers.Select( x => x.ToString( "R", CultureInfo.InvariantCulture ) ) )}";
	}
}
