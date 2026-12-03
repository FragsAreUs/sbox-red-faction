using GeoMod.Formats;
using System.Text;

namespace GeoMod.Armageddon;

/// <summary>
/// Red Faction: Armageddon: its characters and their variants, with their skeletons and the commonest of their animations (mount://rfa/characters/...), and the
/// textures that lie directly in its archives (mount://rfa/textures/...).
/// </summary>
public class ArmageddonMount : GeoModMount
{
	public override string Ident => "rfa";
	public override string Title => "Red Faction: Armageddon";
	protected override long AppId => 55110;

	readonly List<string> _characters = new();
	readonly List<string> _textureFiles = new();

	/// <summary>The characters' files are in containers, and so is how their clothes swing.</summary>
	protected override bool HasContainers( string archive ) => archive is "humans.vpp_pc" or "cloth_sim.vpp_pc";

	/// <summary>The game's tables of characters.</summary>
	public CharacterTable Characters { get; private set; }

	AnimationSets _sets;

	/// <summary>A character's animations, by its mesh: those of the first of its sets that has any.</summary>
	public List<AnimationSets.Clip> ClipsOf( string mesh ) =>
		Characters.Sets( mesh ).Select( x => _sets.Clips( x, HasFile ) ).FirstOrDefault( x => x.Count > 0 ) ?? new();

	/// <summary>A character's skeleton, by its mesh: the one with the same name, else the one the game's table says. Null if there is none.</summary>
	public string RigOf( string mesh ) =>
		Characters.Rigs( mesh ).Prepend( mesh ).Select( x => x + ".rig_pc" ).FirstOrDefault( HasFile );

	string ReadTable( string name ) => ReadFile( name ) is { } table ? Encoding.UTF8.GetString( table ) : null;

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
		_made.Clear();
		var (read, failed) = ReadArchives();
		Characters = new CharacterTable( ReadTable );
		_sets = new AnimationSets( ReadTable );

		int shown = 0, models = 0;
		foreach ( var character in _characters.Select( BaseName ) )
		{
			if ( RigOf( character ) is null || Characters.IsClothing( character ) ) continue;
			foreach ( var (name, parts) in Variants( character ) )
			{
				context.Add( ResourceType.Model, $"characters/{name}", new CharacterLoader( character, parts, Characters.Clothes( character ) ) );
				models++;
			}
			shown++;
		}
		foreach ( var texture in _textureFiles )
			context.Add( ResourceType.Texture, $"textures/{BaseName( texture )}", new TextureLoader( texture ) );
		ReadSharedTextures();
		foreach ( var texture in _shared.Keys )
			context.Add( ResourceType.Texture, $"textures/{texture}", new SharedTextureLoader( texture ) );
		Log.Info( $"{shown} characters ({models} with their variants), {_textureFiles.Count + _shared.Count} textures in {read} archives; {failed} archives couldn't be read" );

		IsMounted = true;
		return Task.CompletedTask;
	}

	/// <summary>The part shown where a character has lost its head.</summary>
	const int Stump = 41;

	/// <summary>
	/// A character's variants that look different, the first under its own name, with the parts each shows. One without variants shows every
	/// part but the stump.
	/// </summary>
	/// <remarks>They aren't body groups of one model: s&amp;box's skinning breaks when a model has too many meshes, as 16 soldiers do.</remarks>
	List<(string Name, List<int> Parts)> Variants( string character )
	{
		var all = CharacterFile.ReadParts( ReadFile( character + ".ccmesh_pc" ) ).Select( x => x.Part ).ToList();
		var variants = new List<(string Name, List<int> Parts)>();
		foreach ( var variant in Characters.Variants( character ) )
		{
			var parts = all.Where( variant.Parts.Contains ).ToList();
			if ( parts.Count == 0 || variants.Any( x => x.Parts.SequenceEqual( parts ) ) ) continue;
			var name = variants.Count == 0 ? character : $"{character}_{variant.Name.ToLowerInvariant().Replace( ' ', '_' )}";
			variants.Add( (name, parts) );
		}
		if ( variants.Count == 0 ) variants.Add( (character, all.Where( x => x != Stump ).ToList()) );
		return variants;
	}

	/// <summary>The textures in a character's container, by the container.</summary>
	readonly Dictionary<Archive, Dictionary<string, PackedTexture>> _pegs = new();

	/// <summary>
	/// The textures the game keeps loaded all the time, such as the hands, eyes and teeth its people share: in always_loaded*.cpeg_pc.
	/// </summary>
	readonly Dictionary<string, PackedTexture> _shared = new();

	/// <summary>The textures loaded, by the container they are in (null: in none) and their name: containers have different ones of one name.</summary>
	readonly Dictionary<(Archive Container, string Name), Texture> _textures = new();

	readonly Dictionary<(TextureEntry, ulong), Texture> _made = new();

	/// <summary>One of the textures in a .cpeg_pc.</summary>
	readonly record struct PackedTexture( Archive Archive, string File, TextureEntry Entry )
	{
		/// <param name="made">Those made, by what they are: many containers have copies of the same ones.</param>
		public Texture Make( string name, Dictionary<(TextureEntry, ulong), Texture> made )
		{
			var pixels = File.ToLowerInvariant().Replace( ".cpeg_pc", ".gpeg_pc" );
			foreach ( var file in Archive.Files )
			{
				if ( !file.Name.Equals( pixels, StringComparison.OrdinalIgnoreCase ) ) continue;
				var bytes = TextureLoader.Pixels( Entry, Archive, file, out int levels );
				if ( bytes is null ) return null;
				var key = (Entry with { At = 0 }, Sum( bytes ));
				if ( made.TryGetValue( key, out var same ) && same.IsValid() ) return same;
				return made[key] = TextureLoader.Make( name, Entry, bytes, levels );
			}
			return null;
		}

		/// <summary>A number that is the same for the same bytes (FNV-1a, 8 at a time).</summary>
		static ulong Sum( byte[] bytes )
		{
			ulong sum = 14695981039346656037;
			for ( int i = 0; i + 8 <= bytes.Length; i += 8 ) sum = (sum ^ BitConverter.ToUInt64( bytes, i )) * 1099511628211;
			return sum;
		}
	}

	/// <summary>
	/// A texture a character's material names: from the texture files in the character's own container, else from the archives, else one
	/// that is always loaded. Null if there is none.
	/// </summary>
	public Texture LoadTexture( string character, string name )
	{
		if ( name is null ) return null;
		name = name.ToLowerInvariant();
		// Null when the container doesn't have it: then it is everyone's
		var container = ArchiveOf( character + ".ccmesh_pc" );
		PackedTexture own = default;
		if ( container is null || !Packed( container ).TryGetValue( name, out own ) ) container = null;
		if ( _textures.TryGetValue( (container, name), out var known ) && known.IsValid() ) return known;

		var texture = container is not null ? own.Make( name, _made ) : null;
		if ( texture is null && HasFile( name + ".cvbm_pc" ) ) texture = TextureLoader.Read( this, name + ".cvbm_pc", name );
		texture ??= SharedTexture( name );
		if ( texture is not null ) _textures[(container, name)] = texture;
		return texture;
	}

	/// <summary>One of the textures that are always loaded, or null.</summary>
	public Texture SharedTexture( string name ) => _shared.TryGetValue( name, out var texture ) ? texture.Make( name, _made ) : null;

	void ReadSharedTextures()
	{
		_shared.Clear();
		foreach ( var file in FilesNamed( "always_loaded", ".cpeg_pc" ) )
			AddTextures( _shared, ArchiveOf( file ), file );
		foreach ( var name in _shared.Keys.Where( x => HasFile( x + ".cvbm_pc" ) ).ToArray() ) _shared.Remove( name );
	}

	/// <summary>The textures in a container's texture files.</summary>
	Dictionary<string, PackedTexture> Packed( Archive container )
	{
		if ( _pegs.TryGetValue( container, out var list ) ) return list;
		_pegs[container] = list = new();
		foreach ( var file in container.Files )
			if ( file.Name.EndsWith( ".cpeg_pc", StringComparison.OrdinalIgnoreCase ) ) AddTextures( list, container, file.Name );
		return list;
	}

	static void AddTextures( Dictionary<string, PackedTexture> list, Archive archive, string file )
	{
		var entry = archive.Files.First( x => x.Name.Equals( file, StringComparison.OrdinalIgnoreCase ) );
		foreach ( var texture in TextureFile.Read( archive.Read( entry ) ) )
		{
			var name = texture.Name.ToLowerInvariant();
			if ( name.EndsWith( ".tga" ) ) name = name.Substring( 0, name.Length - 4 );
			list.TryAdd( name, new PackedTexture( archive, entry.Name, texture ) );
		}
	}
}

/// <summary>One of the textures Armageddon keeps loaded all the time.</summary>
public class SharedTextureLoader : ResourceLoader<ArmageddonMount>
{
	readonly string _name;

	public SharedTextureLoader( string name ) => _name = name;

	protected override object Load() => Host.SharedTexture( _name );
}
