namespace GeoMod.Characters;

/// <summary>
/// A skeleton (.rig_pc) as a model of bones only, for any of the game's animations to be played on: below it each clip's data (&lt;clip&gt;.clip, or
/// &lt;clip&gt;.mirror.clip, see ClipData), its places (tags.txt) and its bones (bones.txt: a line each, its parts with tabs between: its number, name,
/// its parent's number (-1: none) and where it is at rest, in s&amp;box's inches and axes).
/// </summary>
public class SkeletonLoader : CharacterLoader
{
	readonly string _rig;

	public SkeletonLoader( string rig ) : base( new Character( "", rig, new() ) ) => _rig = rig;

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		if ( name != "bones.txt" ) return base.ResolveChild( name, out type );
		type = ResourceType.Text;
		return new ListingLoader( () => string.Join( '\n', Bones().Select( ( x, n ) => $"{n}\t{x.Name}\t{x.Parent}\t{Units.Point( x.Position ).x:R}\t{Units.Point( x.Position ).y:R}\t{Units.Point( x.Position ).z:R}" ) ) );
	}

	List<RigBone> Bones() => new Rig( Host.ReadFile( _rig + ".rig_pc" ) ).Bones;

	protected override object Load()
	{
		var builder = Model.Builder.WithName( Path );
		var names = new List<string>();
		foreach ( var bone in Bones() )
		{
			// Two bones may not share a name
			var own = bone.Name;
			for ( int n = 2; names.Contains( own ); n++ ) own = $"{bone.Name}_{n}";
			names.Add( own );
			builder.AddBone( own, Units.Point( bone.Position ), Rotation.Identity, bone.Parent < 0 ? null : names[bone.Parent] );
		}
		return builder.Create();
	}
}
