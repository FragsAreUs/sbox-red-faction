using GeoMod.Characters;

namespace GeoMod.Guerrilla;

/// <summary>
/// Every mesh file as it is (mount://rfg/meshes/...), the sky's clouds and far mountains for game code (mount://rfg/meshes/skybox_clouds.sky),
/// every thing of items_3d.xtbl (mount://rfg/items/...), the mountains outside the map (mount://rfg/landmarks/...) and the textures in texture
/// packs that aren't files of their own (mount://rfg/textures/...).
/// </summary>
public partial class GuerrillaMount
{
	/// <returns>How many models and how many packed textures there are.</returns>
	(int Models, int Textures) AddModels( MountContext context )
	{
		int models = 0, textures = 0;
		try
		{
			var rigs = RigsOfMeshes();
			foreach ( var file in FilesNamed( "", ".csmesh_pc" ) )
			{
				context.Add( ResourceType.Model, $"meshes/{BaseName( file )}", new MeshLoader( BaseName( file ), null, null, true ) );
				models++;
			}
			if ( HasFile( SkyLoader.Mesh + ".csmesh_pc" ) ) context.Add( ResourceType.Binary, $"meshes/{SkyLoader.Mesh}.sky", new SkyLoader() );
			foreach ( var file in FilesNamed( "", ".ccmesh_pc" ) )
			{
				context.Add( ResourceType.Model, $"meshes/{BaseName( file )}", new MeshLoader( BaseName( file ), rigs.GetValueOrDefault( BaseName( file ) ), null, false ) );
				models++;
			}
			foreach ( var thing in WeaponTable.Things( ReadTable, HasFile ).Values )
			{
				context.Add( ResourceType.Model, $"items/{thing.Name}", new WeaponLoader( thing ) );
				models++;
			}
			foreach ( var file in FilesNamed( "", ".clandmark_pc" ) )
				if ( HasFile( BaseName( file ) + ".glandmark_pc" ) )
				{
					context.Add( ResourceType.Model, $"landmarks/{BaseName( file )}", new LandmarkLoader( BaseName( file ) ) );
					models++;
				}
		}
		catch ( Exception e )
		{
			Log.Warning( $"the models: {e.Message}" );
		}
		foreach ( var name in PackedNames.Where( x => !HasFile( x + ".cvbm_pc" ) && x.IndexOfAny( new[] { '/', '\\', ':' } ) < 0 ) )
		{
			context.Add( ResourceType.Texture, $"textures/{name}", new PackedTextureLoader( name ) );
			textures++;
		}
		return (models, textures);
	}

	/// <summary>
	/// The skeleton of each mesh that bends, by the mesh's name: its own of the same name, else the one items_3d.xtbl or character.xtbl gives it, for
	/// itself, for what someone wears or for a head.
	/// </summary>
	Dictionary<string, string> RigsOfMeshes()
	{
		var rigs = new Dictionary<string, string>();
		void Add( string mesh, string rig )
		{
			if ( !string.IsNullOrEmpty( mesh ) && !string.IsNullOrEmpty( rig ) && HasFile( rig + ".rig_pc" ) ) rigs.TryAdd( mesh.ToLowerInvariant(), rig.ToLowerInvariant() );
		}
		foreach ( var file in FilesNamed( "", ".ccmesh_pc" ) ) Add( BaseName( file ), BaseName( file ) );
		foreach ( var thing in WeaponTable.Things( ReadTable, HasFile ).Values ) Add( thing.Bending, thing.Rig );
		foreach ( var (_, character) in PeopleTable.Read( ReadTable ) )
		{
			Add( character.Mesh, character.Rig );
			foreach ( var worn in character.Clothes ) Add( worn.Mesh, worn.Rig );
			if ( character.Head is { } head ) Add( head.Mesh, HasFile( head.Name + ".rig_pc" ) ? head.Name : head.Mesh );
		}
		return rigs;
	}

	/// <summary>A landmark: its zone's far ground, coloured by its own map.</summary>
	public Material LandmarkMaterial( string zone ) => NamedMaterial( $"landmark {zone}", () =>
	{
		var material = NewGround( zone, GroundKind.Far );
		material.Set( "g_tFar", LoadTexture( zone + "_lm_d" ) ?? Texture.White );
		return material;
	} );
}

/// <summary>A texture in a texture pack (.cpeg_pc): of those of one name, one.</summary>
public class PackedTextureLoader : ResourceLoader<CharacterMount>
{
	readonly string _name;

	public PackedTextureLoader( string name ) => _name = name;

	protected override object Load() => Host.TextureFromPacks( _name );
}
