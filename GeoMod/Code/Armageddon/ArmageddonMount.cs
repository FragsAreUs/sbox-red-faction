using GeoMod.Characters;
using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Armageddon;

/// <summary>
/// Red Faction: Armageddon: its characters and their variants, with their skeletons and the commonest of their animations (mount://rfa/characters/...), the
/// textures that lie directly in its archives (mount://rfa/textures/...), its models (see ArmageddonModels.cs: meshes, buildings, rocks, foliage and
/// vehicles), its world (see ArmageddonWorld.cs: zones, their ground and objects) and as text its texts, fonts, screens, effects and material files
/// (as Guerrilla's).
/// </summary>
public partial class ArmageddonMount : CharacterMount
{
	public override string Ident => "rfa";
	public override string Title => "Red Faction: Armageddon";
	protected override long AppId => 55110;

	readonly List<string> _characters = new();
	readonly List<string> _textureFiles = new();

	/// <summary>
	/// The characters' files are in containers, and so are how their clothes swing, missions' places, effects, decals' and items' material files,
	/// items, vehicles, screens, the sky and chunks, and the world's: the campaign's (world_l0.vpp_pc), the multiplayer maps' and Ruin's.
	/// </summary>
	protected override bool HasContainers( string archive ) => archive is "humans.vpp_pc" or "cloth_sim.vpp_pc" or "missions.vpp_pc" or "effects.vpp_pc"
		or "decals.vpp_pc" or "items.vpp_pc" or "vehicles.vpp_pc" or "interface.vpp_pc" or "skybox.vpp_pc" or "chunks.vpp_pc" || HasZones( archive );

	/// <summary>The game's tables of characters.</summary>
	public CharacterTable Characters { get; private set; }

	public override bool IsGuerrilla => false;

	protected override (string Group, string Start)[] AnimationGroups => new[] { ("default", ""), ("rifle", "rifle ") };

	/// <summary>A character's skeleton, by its mesh: the one with the same name, else the one the game's table says. Null if there is none.</summary>
	public string RigOf( string mesh ) =>
		Characters.Rigs( mesh ).Prepend( mesh ).FirstOrDefault( x => HasFile( x + ".rig_pc" ) );

	protected override void Found( string name )
	{
		if ( name.EndsWith( ".ccmesh_pc" ) ) _characters.Add( name );
		else if ( name.EndsWith( ".cvbm_pc" ) ) _textureFiles.Add( name );
		else
		{
			FoundModel( name );
			FoundWorld( name );
		}
	}

	protected override Task Mount( MountContext context )
	{
		_characters.Clear();
		_textureFiles.Clear();
		ClearModels();
		ClearWorld();
		var (read, failed) = ReadArchives();
		ReadCharacters();
		Characters = new CharacterTable( ReadTable );

		int shown = 0, models = 0;
		foreach ( var character in _characters.Select( BaseName ) )
		{
			if ( RigOf( character ) is not { } rig || Characters.IsClothing( character ) ) continue;
			foreach ( var (name, parts) in Variants( character ) )
			{
				context.Add( ResourceType.Model, $"characters/{name}", new CharacterLoader( new Character( character, rig, Characters.Sets( character ) )
				{
					Parts = parts,
					Clothes = Characters.Clothes( character ),
					ClothesInBody = true,
				} ) );
				models++;
			}
			shown++;
		}
		foreach ( var texture in _textureFiles )
			context.Add( ResourceType.Texture, $"textures/{BaseName( texture )}", new TextureLoader( texture ) );
		foreach ( var texture in SharedTextures )
			context.Add( ResourceType.Texture, $"textures/{texture}", new SharedTextureLoader( texture ) );
		var (tables, data) = DataFiles.Add( this, context );
		var (texts, fonts, screens) = Guerrilla.InterfaceFiles.Add( this, context );
		var (effects, materials) = Guerrilla.EffectFiles.Add( this, context );
		var (meshes, buildings, rocks, foliage, vehicles) = AddModels( context );
		var (zones, ground, layers) = AddWorld( context );
		Log.Info( $"{shown} characters ({models} with their variants), {meshes} meshes, {buildings} buildings, {rocks} rocks, {foliage} foliage meshes, {vehicles} vehicles, {zones} zones, {ground} pieces of ground, {layers} mission layers, {tables} tables, {data} data files, {texts} files of texts, {fonts} fonts, {screens} screens, {effects} effects, {materials} material files, {_textureFiles.Count + SharedTextures.Count()} textures in {read} archives; {failed} archives couldn't be read" );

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

	public override Material CharacterMaterial( string file, GameMaterial from )
	{
		var material = Material.Create( $"{file} {_made++}", "shaders/rfg_surface.shader" );
		if ( (from.Flags & 3) == 2 ) material.SetFeature( "F_ALPHA_TEST", 1 );
		if ( (from.Flags & 3) == 1 ) material.SetFeature( "F_TRANSLUCENT", 1 );
		var tint = from.Constant( "Diffuse_Color", Vec3.One );
		var shine = from.Constant( "Specular_Color", Vec3.One );
		material.Set( "g_tColor", CharacterTexture( file, from.Texture( "Diffuse_Map" ) ) ?? Texture.White );
		material.Set( "g_tNormal", CharacterTexture( file, from.Texture( "Normal_Map" ) ) ?? FlatNormal );
		material.Set( "g_tSpecular", CharacterTexture( file, from.Texture( "Specular_Map" ) ) ?? Texture.Black );
		material.Set( "g_tLayer1", Texture.Transparent );
		material.Set( "g_tLayer2", Texture.Transparent );
		material.Set( "g_tMask", Texture.White );
		material.Set( "g_flKind", 0f );
		material.Set( "g_vTint", new Vector3( tint.X, tint.Y, tint.Z ) );
		material.Set( "g_vTiling", new Vector4( 1, 1, 1, 1 ) );
		material.Set( "g_vSpecular", new Vector4( shine.X, shine.Y, shine.Z, 30 ) );
		material.Set( "g_vSpecularTiling", new Vector4( 1, 1, 0, 0 ) );
		material.Set( "g_vLayers", new Vector4( 0, 0, 1, 1 ) );
		material.Set( "g_vShape", new Vector4( 1, 1, 0, 0 ) );
		return material;
	}

	int _made;
}
