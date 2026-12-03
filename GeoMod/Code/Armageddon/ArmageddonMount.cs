using GeoMod.Formats;

namespace GeoMod.Armageddon;

/// <summary>
/// Red Faction: Armageddon: its characters, with their skeletons and some of their animations (mount://rfa/characters/...), and the
/// textures that lie directly in its archives (mount://rfa/textures/...).
/// </summary>
public class ArmageddonMount : GeoModMount
{
	public override string Ident => "rfa";
	public override string Title => "Red Faction: Armageddon";
	protected override long AppId => 55110;

	readonly List<string> _characters = new();
	readonly List<string> _textureFiles = new();

	/// <summary>The characters' files are in containers.</summary>
	protected override bool HasContainers( string archive ) => archive == "humans.vpp_pc";

	protected override void Found( string name )
	{
		if ( name.EndsWith( ".ccmesh_pc" ) ) _characters.Add( name );
		else if ( name.EndsWith( ".cvbm_pc" ) ) _textureFiles.Add( name );
	}

	protected override Task Mount( MountContext context )
	{
		_characters.Clear();
		_textureFiles.Clear();
		_pegs.Clear();
		_textures.Clear();
		var (read, failed) = ReadArchives();

		int shown = 0;
		foreach ( var character in _characters )
		{
			if ( !HasFile( BaseName( character ) + ".rig_pc" ) ) continue;
			context.Add( ResourceType.Model, $"characters/{BaseName( character )}", new CharacterLoader( BaseName( character ) ) );
			shown++;
		}
		foreach ( var texture in _textureFiles )
			context.Add( ResourceType.Texture, $"textures/{BaseName( texture )}", new TextureLoader( texture ) );
		Log.Info( $"{shown} characters, {_textureFiles.Count} textures in {read} archives; {failed} archives couldn't be read" );

		IsMounted = true;
		return Task.CompletedTask;
	}

	readonly Dictionary<Archive, Dictionary<string, (string File, TextureEntry Entry)>> _pegs = new();
	readonly Dictionary<string, Texture> _textures = new();

	/// <summary>A texture a character's material names: from the texture files in the character's own container, else from the archives. Null if there is none.</summary>
	public Texture LoadTexture( string character, string name )
	{
		if ( name is null ) return null;
		name = name.ToLowerInvariant();
		if ( _textures.TryGetValue( name, out var known ) && known.IsValid() ) return known;

		var texture = FromContainer( character, name );
		if ( texture is null && HasFile( name + ".cvbm_pc" ) ) texture = TextureLoader.Read( this, name + ".cvbm_pc", name );
		if ( texture is not null ) _textures[name] = texture;
		return texture;
	}

	Texture FromContainer( string character, string name )
	{
		var archive = ArchiveOf( character + ".ccmesh_pc" );
		if ( archive is null ) return null;
		if ( !_pegs.TryGetValue( archive, out var list ) )
		{
			_pegs[archive] = list = new();
			foreach ( var file in archive.Files )
			{
				if ( !file.Name.EndsWith( ".cpeg_pc", StringComparison.OrdinalIgnoreCase ) ) continue;
				foreach ( var entry in TextureFile.Read( archive.Read( file ) ) )
				{
					var texture = entry.Name.ToLowerInvariant();
					if ( texture.EndsWith( ".tga" ) ) texture = texture.Substring( 0, texture.Length - 4 );
					list.TryAdd( texture, (file.Name, entry) );
				}
			}
		}
		return list.TryGetValue( name, out var picture )
			? TextureLoader.Make( name, picture.Entry, ReadFile( picture.File.ToLowerInvariant().Replace( ".cpeg_pc", ".gpeg_pc" ) ) ) : null;
	}
}
