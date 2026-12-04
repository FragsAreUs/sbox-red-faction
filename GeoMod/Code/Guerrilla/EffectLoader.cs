using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>
/// Guerrilla's effects and material files, readable: effects/&lt;effect&gt;.txt (<see cref="Effect.Listing"/>: its emitters, lights, coronas,
/// filters and meshes, the textures it uses) and materials/&lt;file&gt;.txt (<see cref="MaterialListing"/>). The files as they are stay under
/// data/. visual_effects.txt lists the effects (effects.txt is effects.xtbl and the objects that use them): name, lasts, radius, emitters, lights, coronas, meshes, its textures.
/// </summary>
public static class EffectFiles
{
	/// <summary>Lists them in a mount. Returns how many effects and material files there are.</summary>
	public static (int Effects, int Materials) Add( GeoModMount mount, MountContext context )
	{
		var effects = mount.FilesNamed( "", ".cefct_pc" );
		foreach ( var file in effects ) context.Add( ResourceType.Text, $"effects/{Base( file )}.txt", new EffectLoader( file ) );
		context.Add( ResourceType.Text, "visual_effects.txt", new VisualEffectListLoader() );
		var materials = mount.FilesNamed( "", ".mat_pc" );
		foreach ( var file in materials ) context.Add( ResourceType.Text, $"materials/{Base( file )}.txt", new MaterialFileLoader( file ) );
		return (effects.Count, materials.Count);
	}

	public static string Base( string file ) => file[..file.LastIndexOf( '.' )];
}

/// <summary>An effect as text: mount://rfg/effects/&lt;effect&gt;.txt.</summary>
public class EffectLoader : ResourceLoader<GeoModMount>
{
	readonly string _file;

	public EffectLoader( string file ) => _file = file;

	protected override object Load() => Effect.Read( Host.ReadFile( _file ) ).Listing();
}

/// <summary>All the effects, a line each: mount://rfg/visual_effects.txt.</summary>
public class VisualEffectListLoader : ResourceLoader<GeoModMount>
{
	protected override object Load()
	{
		var lines = new List<string>();
		foreach ( var file in Host.FilesNamed( "", ".cefct_pc" ) )
		{
			try
			{
				var x = Effect.Read( Host.ReadFile( file ) );
				lines.Add( string.Join( '\t', EffectFiles.Base( file ), x.Duration, x.Radius, x.Emitters.Count, x.Lights.Count, x.Coronas.Count, x.Meshes.Count, string.Join( ',', x.Bitmaps ) ) );
			}
			catch ( Exception e )
			{
				lines.Add( $"{EffectFiles.Base( file )}\t(can't be read: {e.Message})" );
			}
		}
		return string.Join( '\n', lines );
	}
}

/// <summary>A material file as text: mount://rfg/materials/&lt;file&gt;.txt.</summary>
public class MaterialFileLoader : ResourceLoader<GeoModMount>
{
	readonly string _file;

	public MaterialFileLoader( string file ) => _file = file;

	protected override object Load()
	{
		var names = new Dictionary<uint, string>( InterfaceFiles.Names( Host, 2 ) );
		var shaders = Host.FilesNamed( "", ".fxo_d3d9" );
		shaders.AddRange( Host.FilesNamed( "", ".fxo_kg" ) );
		foreach ( var shader in shaders ) names.TryAdd( Bytes.Hash( EffectFiles.Base( shader ) ), EffectFiles.Base( shader ) );
		return MaterialListing.Listing( GameMaterial.ReadFile( Host.ReadFile( _file ) ), names );
	}
}
