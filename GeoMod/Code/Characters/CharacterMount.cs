using System.Text;
using GeoMod.Formats;

namespace GeoMod.Characters;

/// <summary>What the games' mounts share of their characters: their tables, animations and textures.</summary>
public abstract class CharacterMount : GeoModMount
{
	/// <summary>Whether it is Guerrilla: some of its files are written another way than Armageddon's.</summary>
	public abstract bool IsGuerrilla { get; }

	/// <summary>How many of its people's bones are the same in all of them, the first ones: a clip made for one then moves those of another. 0: none.</summary>
	public virtual int SharedBones => 0;

	/// <summary>The groups of animations read, with what their clips' names start with.</summary>
	protected abstract (string Group, string Start)[] AnimationGroups { get; }

	/// <summary>A character's material.</summary>
	/// <param name="file">The file whose container has its textures.</param>
	public abstract Material CharacterMaterial( string file, GameMaterial material );

	AnimationSets _sets;

	/// <summary>The animations of the first of these sets that has any.</summary>
	public List<AnimationSets.Clip> ClipsOf( List<string> sets ) =>
		sets.Select( x => _sets.Clips( x, HasFile ) ).FirstOrDefault( x => x.Count > 0 ) ?? new();

	/// <summary>What the first of these sets that has anything has for a kind of weapon (see AnimationSets.Listing).</summary>
	public string AnimationsOf( List<string> sets, string group ) =>
		sets.Select( x => _sets.Listing( x, group, HasFile ) ).FirstOrDefault( x => x.Length > 0 );

	protected string ReadTable( string name ) => ReadFile( name ) is { } table ? Encoding.UTF8.GetString( table ) : null;

	/// <summary>
	/// Every skeleton as a model of bones to play any animation on (mount://&lt;game&gt;/rigs/..., see SkeletonLoader), and animations.txt: a line for each
	/// skeleton (rig, its name, how many bones) and each animation (anim, its name, frames at 60 a second, bones it moves, bones of the skeleton it is
	/// for, seconds to blend in and out, how far it moves the character in s&amp;box's inches: x, y, z); "error" and why where one can't be read.
	/// </summary>
	/// <returns>How many skeletons there are.</returns>
	protected int AddAnimations( MountContext context )
	{
		var rigs = FilesNamed( "", ".rig_pc" );
		foreach ( var rig in rigs ) context.Add( ResourceType.Model, $"rigs/{BaseName( rig )}", new SkeletonLoader( BaseName( rig ) ) );
		context.Add( ResourceType.Text, "animations.txt", new ListingLoader( () => AnimationListing( rigs ) ) );
		return rigs.Count;
	}

	string AnimationListing( List<string> rigs )
	{
		var lines = new List<string>();
		static string N( float x ) => x.ToString( "R", System.Globalization.CultureInfo.InvariantCulture );
		foreach ( var rig in rigs )
		{
			try
			{
				lines.Add( $"rig\t{BaseName( rig )}\t{new Rig( ReadFile( rig ) ).Bones.Count}" );
			}
			catch ( Exception e )
			{
				lines.Add( $"rig\t{BaseName( rig )}\terror\t{e.Message}" );
			}
		}
		foreach ( var file in FilesNamed( "", ".anim_pc" ) )
		{
			try
			{
				var clip = new Animation( ReadFile( file ), IsGuerrilla );
				var moved = Units.Point( clip.Movement );
				lines.Add( $"anim\t{BaseName( file )}\t{clip.Frames}\t{clip.Tracks.Count}\t{clip.SkeletonBones}\t{N( clip.BlendIn )}\t{N( clip.BlendOut )}\t{N( moved.x )}\t{N( moved.y )}\t{N( moved.z )}" );
			}
			catch ( Exception e )
			{
				lines.Add( $"anim\t{BaseName( file )}\terror\t{e.Message}" );
			}
		}
		return string.Join( '\n', lines );
	}

	/// <summary>Once the archives are read.</summary>
	protected void ReadCharacters()
	{
		_pegs.Clear();
		_textures.Clear();
		_made.Clear();
		_all = null;
		_sets = new AnimationSets( ReadTable, AnimationGroups );
		ReadSharedTextures();
	}

	protected static Texture FlatNormal => s_flatNormal ??= Texture.Create( 1, 1, ImageFormat.RGBA8888 ).WithData( new byte[] { 128, 128, 255, 255 } ).Finish();
	static Texture s_flatNormal;

	/// <summary>The textures in a container, by it.</summary>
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
	/// A texture a character's material names: from the texture files in the container of one of its files, else from the archives, else one
	/// that is always loaded, else from whichever container has it: people wear what is in others'. Null if there is none.
	/// </summary>
	public Texture CharacterTexture( string file, string name )
	{
		if ( name is null ) return null;
		name = name.ToLowerInvariant().Trim();
		// Null when the container doesn't have it: then it is everyone's
		var container = ArchiveOf( file );
		PackedTexture own = default;
		if ( container is null || !Packed( container ).TryGetValue( name, out own ) ) container = null;
		if ( _textures.TryGetValue( (container, name), out var known ) && known.IsValid() ) return known;

		var texture = container is not null ? own.Make( name, _made ) : null;
		if ( texture is null && HasFile( name + ".cvbm_pc" ) ) texture = TextureLoader.Read( this, name + ".cvbm_pc", name );
		texture ??= SharedTexture( name );
		if ( texture is null && AllPacked().TryGetValue( name, out var other ) ) texture = other.Make( name, _made );
		if ( texture is not null ) _textures[(container, name)] = texture;
		return texture;
	}

	/// <summary>One of the textures that are always loaded, or null.</summary>
	public Texture SharedTexture( string name ) => _shared.TryGetValue( name, out var texture ) ? texture.Make( name, _made ) : null;

	protected IEnumerable<string> SharedTextures => _shared.Keys;

	void ReadSharedTextures()
	{
		_shared.Clear();
		foreach ( var file in FilesNamed( "always_loaded", ".cpeg_pc" ) )
			AddTextures( _shared, ArchiveOf( file ), file );
		foreach ( var name in _shared.Keys.Where( x => HasFile( x + ".cvbm_pc" ) ).ToArray() ) _shared.Remove( name );
	}

	/// <summary>The textures in every texture file: of those with one name, one of them.</summary>
	Dictionary<string, PackedTexture> AllPacked()
	{
		lock ( _textures )
		{
			if ( _all is not null ) return _all;
			var all = new Dictionary<string, PackedTexture>();
			foreach ( var file in FilesNamed( "", ".cpeg_pc" ) ) AddTextures( all, ArchiveOf( file ), file );
			return _all = all;
		}
	}

	/// <summary>The names of all the textures in texture files.</summary>
	protected IEnumerable<string> PackedNames => AllPacked().Keys;

	/// <summary>One of the textures in texture files, or null.</summary>
	public Texture TextureFromPacks( string name ) => AllPacked().TryGetValue( name, out var texture ) ? texture.Make( name, _made ) : null;

	/// <summary>How many tiles across and down one of the textures in texture files is (an effect's flip book), or (1, 1).</summary>
	public (int Across, int Down) TilesOf( string name ) => AllPacked().TryGetValue( name, out var texture ) ? (texture.Entry.Across, texture.Entry.Down) : (1, 1);

	Dictionary<string, PackedTexture> _all;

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
			list.TryAdd( name.Trim(), new PackedTexture( archive, entry.Name, texture ) );
		}
	}
}

/// <summary>One of the textures the games keep loaded all the time.</summary>
public class SharedTextureLoader : ResourceLoader<CharacterMount>
{
	readonly string _name;

	public SharedTextureLoader( string name ) => _name = name;

	protected override object Load() => Host.SharedTexture( _name );
}
