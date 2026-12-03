using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>The places on a model for things to be at, as the mount's TagsLoader lists them: each from its bone.</summary>
public sealed class ModelTags
{
	readonly Dictionary<string, (int Bone, Transform Place)> _tags = new();

	public ModelTags( string list )
	{
		foreach ( var line in list.Split( '\n' ) )
		{
			var parts = line.Split( '\t' );
			if ( parts.Length < 9 ) continue;
			float F( int n ) => float.Parse( parts[n], CultureInfo.InvariantCulture );
			_tags.TryAdd( parts[0], (int.Parse( parts[1] ), new Transform( new Vector3( F( 2 ), F( 3 ), F( 4 ) ), new Rotation( F( 5 ), F( 6 ), F( 7 ), F( 8 ) ) )) );
		}
	}

	/// <param name="model">The model's path.</param>
	public static async Task<ModelTags> Load( string model )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		return mount?.GetByPath( $"{model}/tags.txt" ) is { } loader && await loader.GetOrCreate() is string list ? new ModelTags( list ) : null;
	}

	public bool Has( string name ) => _tags.ContainsKey( name );

	/// <summary>A place's bone, and where it is from that.</summary>
	public bool Find( string name, out int bone, out Transform place )
	{
		bool found = _tags.TryGetValue( name, out var tag );
		(bone, place) = found ? tag : (0, global::Transform.Zero);
		return found;
	}
}
