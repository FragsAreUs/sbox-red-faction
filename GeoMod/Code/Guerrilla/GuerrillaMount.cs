using System.Text;
using GeoMod.Characters;
using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;
using Vec4 = System.Numerics.Vector4;

namespace GeoMod.Guerrilla;

/// <summary>
/// Red Faction: Guerrilla (Steam Edition): the buildings that lie in its archives and the campaign map's containers, as models
/// (mount://rfg/buildings/..., mount://rfg/rocks/...), its people (mount://rfg/characters/...) and vehicles (mount://rfg/vehicles/...), their textures (mount://rfg/textures/...) and the map's zones
/// (mount://rfg/zones/...), ground with its grass and small rocks (mount://rfg/ground/..., mount://rfg/foliage/...), its sounds (mount://rfg/sounds/...),
/// its weapons (mount://rfg/weapons/...), every other mesh, item and landmark (see ModelMount.cs) and the pictures of its screens (mount://rfg/pictures/...). mount://rfg/buildings.txt, zones.txt, sounds.txt, vehicles.txt, weapons.txt and turret_weapons.txt (the turrets', as weapons.txt) list them.
/// </summary>
public partial class GuerrillaMount : CharacterMount
{
	public override string Ident => "rfg";
	public override string Title => "Red Faction: Guerrilla";
	protected override long AppId => 20500;

	readonly List<string> _buildings = new();
	readonly List<string> _rocks = new();
	readonly List<string> _zones = new();
	readonly List<string> _subZones = new();
	readonly List<string> _foliage = new();
	readonly List<string> _textureFiles = new();

	/// <summary>
	/// The campaign map's files are in containers inside its two level archives, and so are people's, what they wear and how that swings, vehicles', activities' and missions' places, effects and decals,
	/// the screens' documents and pictures, the sky and a few buildings. (Multiplayer's and Wrecking Crew's maps aren't looked into.)
	/// </summary>
	protected override bool HasContainers( string archive ) =>
		archive.StartsWith( "terr01_l" ) || archive is "humans.vpp_pc" or "items.vpp_pc" or "items_mp.vpp_pc" or "cloth_sim.vpp_pc" or "vehicles_r.vpp_pc" or "activities.vpp_pc" or "missions.vpp_pc" or "effects.vpp_pc" or "decals.vpp_pc"
			or "interface.vpp_pc" or "skybox.vpp_pc" or "chunks.vpp_pc";

	public override bool IsGuerrilla => true;

	/// <summary>The bodies, hands and eyes.</summary>
	public override int SharedBones => 52;

	protected override (string Group, string Start)[] AnimationGroups =>
		new[] { ("default", ""), ("rifle", "rifle "), ("ak", "rifle "), ("hammer", "hammer ") };

	protected override void Found( string name )
	{
		if ( name.EndsWith( ".cchk_pc" ) ) _buildings.Add( name );
		else if ( name.EndsWith( ".cstch_pc" ) ) _rocks.Add( name );
		else if ( name.EndsWith( ".cterrain_pc" ) ) _zones.Add( BaseName( name ) );
		else if ( name.EndsWith( ".ctmesh_pc" ) ) _subZones.Add( BaseName( name ) );
		else if ( name.EndsWith( ".cfmesh_pc" ) ) _foliage.Add( BaseName( name ) );
		else if ( name.EndsWith( ".cvbm_pc" ) ) _textureFiles.Add( name );
	}

	protected override Task Mount( MountContext context )
	{
		foreach ( var list in new[] { _buildings, _rocks, _zones, _subZones, _foliage, _textureFiles } ) list.Clear();
		_chunks.Clear();
		_grounds.Clear();
		_looks.Clear();
		_farMeshes.Clear();
		_heights.Clear();
		_growths.Clear();
		_foliageMeshes.Clear();
		_materials.Clear();
		_solids = null;
		_props = null;
		var (read, failed) = ReadArchives();

		ReadCharacters();
		foreach ( var texture in _textureFiles )
			context.Add( ResourceType.Texture, $"textures/{BaseName( texture )}", new TextureLoader( texture ) );
		foreach ( var building in _buildings )
		{
			context.Add( ResourceType.Model, $"buildings/{BaseName( building )}", new BuildingLoader( building ) );
			context.Add( ResourceType.Binary, $"buildings/{BaseName( building )}.pieces", new PiecesLoader( building ) );
		}
		foreach ( var rock in _rocks )
			context.Add( ResourceType.Model, $"rocks/{BaseName( rock )}", new BuildingLoader( rock ) );
		foreach ( var zone in _zones )
		{
			context.Add( ResourceType.Binary, $"zones/{zone}.zone", new ZoneLoader( zone ) );
			context.Add( ResourceType.Model, $"zones/{zone}", new FarGroundLoader( zone ) );
		}
		foreach ( var ground in _subZones )
			context.Add( ResourceType.Model, $"ground/{ground}", new GroundLoader( ground ) );
		foreach ( var mesh in _foliage )
			context.Add( ResourceType.Model, $"foliage/{mesh}", new FoliageLoader( mesh ) );
		ReadSounds();
		foreach ( var cue in Sounds )
			context.Add( ResourceType.Sound, $"sounds/{cue.Name}", new SoundLoader( cue ) );
		context.Add( ResourceType.Text, "sounds.txt", new SoundListLoader() );
		foreach ( var (persona, cue) in Voices )
			context.Add( ResourceType.Sound, $"voices/{persona}/{cue.Name}", new SoundLoader( cue ) );
		context.Add( ResourceType.Text, "voices.txt", new TextLoader( string.Join( '\n', Voices.Select( x => FormattableString.Invariant( $"{x.Persona}\t{x.Cue.Name}\t{x.Cue.Gain}\t{x.Cue.Min}\t{x.Cue.Max}\t{x.Cue.Group}" ) ) ) ) );
		context.Add( ResourceType.Text, "music.txt", new MusicListLoader() );
		context.Add( ResourceType.Text, "footsteps.txt", new FootstepLoader() );
		context.Add( ResourceType.Text, "effects.txt", new EffectListLoader() );
		context.Add( ResourceType.Text, "explosions.txt", new ExplosionLoader() );
		context.Add( ResourceType.Text, "matfx.txt", new MatfxLoader() );
		context.Add( ResourceType.Text, "hit_effects.txt", new HitEffectLoader() );
		int people = 0;
		foreach ( var (name, character) in PeopleTable.Read( ReadTable ) )
		{
			if ( !HasFile( character.Mesh + ".ccmesh_pc" ) || !HasFile( character.Rig + ".rig_pc" ) ) continue;
			context.Add( ResourceType.Model, $"characters/{name}", new CharacterLoader( character ) );
			people++;
		}
		int vehicles = AddVehicles( context );
		AddWeapons( context, out int weapons );
		var (models, packed) = AddModels( context );
		int skeletons = AddAnimations( context );
		var (tables, data) = DataFiles.Add( this, context );
		var (texts, fonts, screens) = InterfaceFiles.Add( this, context );
		var (effects, materials) = EffectFiles.Add( this, context );
		_zoneNames = null;
		foreach ( var file in FilesNamed( "", ".rfgzone_pc" ) ) context.Add( ResourceType.Text, $"zones/{BaseName( file )}.objects", new ZoneObjectsLoader( file ) );
		foreach ( var file in FilesNamed( "", ".layer_pc" ) ) context.Add( ResourceType.Text, $"layers/{BaseName( file )}.objects", new ZoneObjectsLoader( file ) );
		context.Add( ResourceType.Text, "zones.txt", new TextLoader( string.Join( '\n', _zones.OrderBy( x => x ) ) ) );

		var counts = $"{_buildings.Count} buildings, {_rocks.Count} rocks, {_zones.Count} zones, {_subZones.Count} pieces of ground, {people} characters, {weapons} weapons, {vehicles} vehicles, {models} other models, {skeletons} skeletons, {tables} tables, {data} data files, {texts} files of texts, {fonts} fonts, {screens} screens, {effects} effects, {materials} material files, {Sounds.Count} sounds, {Voices.Count} voice lines of {Voices.Select( x => x.Persona ).Distinct().Count()} personas, {_textureFiles.Count} + {packed} textures in {read} archives; {failed} archives couldn't be read";
		context.Add( ResourceType.Text, "buildings.txt", new TextLoader( string.Join( '\n', _buildings.OrderBy( x => x ).Prepend( counts ) ) ) );
		Log.Info( counts );

		IsMounted = true;
		return Task.CompletedTask;
	}

	/// <summary>The weapons, the things that are part of them, and the pictures their icons and reticles are among.</summary>
	void AddWeapons( MountContext context, out int many )
	{
		many = 0;
		try
		{
			var things = WeaponTable.Things( ReadTable, HasFile );
			var weapons = WeaponTable.Weapons( ReadTable, things );
			var models = new Dictionary<string, WeaponLoader>();
			foreach ( var thing in WeaponTable.Models( weapons, things ) )
				context.Add( ResourceType.Model, $"weapons/{thing.Name}", models[thing.Name] = new WeaponLoader( thing ) );
			// Those s&box's weapons can be, for games such as Sandbox
			foreach ( var weapon in weapons.Where( WeaponPrefabLoader.Makes ) )
			{
				var prefab = new WeaponPrefabLoader( weapon, models[weapon.Thing.Name] );
				prefab.Tags.Add( "weapon" );
				context.Add( ResourceType.PrefabFile, $"entities/weapons/{weapon.Name}.prefab", prefab );
			}
			context.Add( ResourceType.Text, "weapons.txt", new TextLoader( WeaponTable.Listing( ReadTable, weapons ) ) );
			context.Add( ResourceType.Text, "turret_weapons.txt", new TextLoader( WeaponTable.Listing( ReadTable, WeaponTable.Weapons( ReadTable, things, true ) ) ) );
			many = weapons.Count;

			var sheets = new Dictionary<string, (string File, TextureEntry Entry)>();
			foreach ( var file in FilesNamed( "interface-", ".cpeg_pc" ) )
				foreach ( var texture in TextureFile.Read( ReadFile( file ) ) ) sheets.TryAdd( Table.WithoutEnding( texture.Name ), (file, texture) );
			foreach ( var (name, picture) in Picture.Read( ReadTable( "bitmap_sheets.xtbl" ) ) )
				if ( sheets.TryGetValue( picture.Sheet, out var sheet ) && sheet.Entry.Width >= picture.SheetSize )
					context.Add( ResourceType.Texture, $"pictures/{name}", new PictureLoader( picture, sheet.File, sheet.Entry ) );
		}
		catch ( Exception e )
		{
			Log.Warning( $"the weapons: {e.Message}" );
		}
	}

	/// <summary>Its sounds, by their names in order.</summary>
	public List<SoundCue> Sounds { get; } = new();
	public List<SoundGroup> SoundGroups { get; } = new();

	/// <summary>Every persona's lines (voices/&lt;persona&gt;/&lt;line&gt;), each way a line is said its own sound.</summary>
	public List<(string Persona, SoundCue Cue)> Voices { get; } = new();

	Dictionary<uint, string> _zoneNames;

	/// <summary>The names of what is in zones.</summary>
	public Dictionary<uint, string> ZoneNames => _zoneNames ??= ZoneObjects.Names( ReadTable( "rfg_zonex_format.txt" ) );

	public string TableText( string name ) => ReadTable( name );

	readonly Dictionary<string, SoundBank> _soundBanks = new();
	readonly Dictionary<string, WaveBank> _waveBanks = new();

	void ReadSounds()
	{
		Sounds.Clear();
		SoundGroups.Clear();
		Voices.Clear();
		_soundBanks.Clear();
		_waveBanks.Clear();
		try
		{
			if ( ReadFile( "foley.aud_pc" ) is not { } foley ) return;
			var names = new HashSet<string>();
			foreach ( var cue in SoundCues.Read( foley, ReadTable, FilesNamed( "", ".xsb_pc" ).Select( BaseName ), FilesNamed( "", ".xwb_pc" ).Select( BaseName ) ).OrderBy( x => x.Name ) )
				if ( names.Add( cue.Name ) ) Sounds.Add( cue );
			SoundGroups.AddRange( SoundCues.Groups( foley ) );
			foreach ( var cue in ReadVoice( VoiceCues.Kiosk, VoiceCues.KioskLines( ReadTable ), foley ) )
				if ( names.Add( cue.Name ) ) Sounds.Add( cue );
			var lines = VoiceCues.LineNames( ReadTable );
			foreach ( var persona in VoiceCues.Personas( ReadTable ) )
			{
				try
				{
					if ( VoiceFiles( persona ) is not { } files ) continue;
					var said = new HashSet<string>();
					foreach ( var cue in VoiceCues.ReadAll( files.Lines, files.Cues, lines, VoiceBanks( ".xsb_pc" ), VoiceBanks( ".xwb_pc" ), Distances(), SoundCues.GroupNumbers( foley ) ) )
						if ( said.Add( cue.Name ) ) Voices.Add( (persona, cue) );
				}
				catch ( Exception e )
				{
					Log.Warning( $"{persona}'s voice: {e.Message}" );
				}
			}
		}
		catch ( Exception e )
		{
			Log.Warning( $"the sounds: {e.Message}" );
		}
	}

	/// <summary>The sounds of some of someone's lines.</summary>
	List<SoundCue> ReadVoice( string name, IEnumerable<string> lines, byte[] foley ) =>
		VoiceFiles( name ) is { } files
			? VoiceCues.Read( files.Lines, files.Cues, lines, VoiceBanks( ".xsb_pc" ), VoiceBanks( ".xwb_pc" ), Distances(), SoundCues.GroupNumbers( foley ) )
			: new();

	/// <summary>Someone's lines and cues (.rfgvp_pc, .vfdvp_pc), null if they have no voice or it has no cues (admiral, officer and comlink have none).</summary>
	(byte[] Lines, byte[] Cues)? VoiceFiles( string name )
	{
		if ( VoiceCues.FilesOf( name ).FirstOrDefault( HasFile ) is not { } its || !Find( its, out var archive, out var file ) ) return null;
		var container = archive.Container( file );
		var lines = container.Files.FirstOrDefault( x => x.Name.EndsWith( ".rfgvp_pc", StringComparison.OrdinalIgnoreCase ) );
		var cues = container.Files.FirstOrDefault( x => x.Name.EndsWith( ".vfdvp_pc", StringComparison.OrdinalIgnoreCase ) );
		return lines.Name is null || cues.Name is null ? null : (container.Read( lines ), container.Read( cues ));
	}

	Dictionary<uint, string> VoiceBanks( string ending ) => VoiceCues.Banks( FilesNamed( "", ending ).Select( BaseName ) );

	List<(float Min, float Max)> Distances() => SoundCues.Distances( ReadTable( "foley_settings.xtbl" ) ?? "" );

	/// <summary>What a sound plays, null if it can't be read.</summary>
	public BankSound SoundOf( SoundCue cue )
	{
		lock ( _soundBanks )
		{
			if ( !_soundBanks.TryGetValue( cue.Bank, out var bank ) )
				_soundBanks[cue.Bank] = bank = new SoundBank( ReadFile( cue.Bank + ".xsb_pc" ) );
			return bank.SoundOf( cue );
		}
	}

	public Wave ReadWave( string bank, int number )
	{
		WaveBank from;
		lock ( _waveBanks )
		{
			if ( !_waveBanks.TryGetValue( bank, out from ) )
				_waveBanks[bank] = from = Find( bank + ".xwb_pc", out var archive, out var file ) ? new WaveBank( archive, file ) : throw new InvalidDataException( $"no wave bank {bank}" );
		}
		return from.Read( number );
	}

	/// <summary>A zone's heights. The last few are kept.</summary>
	public Ground ReadGround( string zone ) => Remembered( _grounds, zone, () => Ground.Read( zone, ReadFile( zone + ".cterrain_pc" ) ) );

	/// <summary>What a zone's ground and cliffs are drawn with. The last few are kept: its ninths ask for it one by one.</summary>
	public ZoneLook LookOf( string zone ) => Remembered( _looks, zone, () => new ZoneLook( TerrainFile.Materials( ReadFile( zone + ".cterrain_pc" ), out var cliffs ), cliffs ) );

	/// <summary>A zone's far meshes. The last few are kept.</summary>
	public List<(Vec3[] Positions, Vec3[] Normals, List<int> Triangles)> FarMeshesOf( string zone ) =>
		Remembered( _farMeshes, zone, () => TerrainFile.FarMeshes( ReadFile( zone + ".cterrain_pc" ), ReadFile( zone + ".gterrain_pc" ) ) );

	/// <summary>A zone's heights as they are in Guerrilla. The last few are kept.</summary>
	public ZoneHeights HeightsOf( string zone ) => Remembered( _heights, zone, () => new ZoneHeights( ReadFile( zone + ".cterrain_pc" ) ) );

	/// <summary>A zone's grass and small rocks, null if it has none. The last few are kept.</summary>
	public UndergrowthFile UndergrowthOf( string zone ) => Remembered( _growths, zone, () =>
		ZoneGrid.Corner( zone, out float x, out float z ) ? TerrainFile.Undergrowth( ReadFile( zone + ".cterrain_pc" ), new Vec3( x, 0, z ) ) : null );

	/// <summary>A mesh of the undergrowth, null if there is none of that name.</summary>
	public FoliageMesh FoliageOf( string mesh ) => Remembered( _foliageMeshes, mesh, () => ReadFile( mesh + ".cfmesh_pc" ) is { } file ? new FoliageMesh( file ) : null );

	/// <summary>The slot of an undergrowth material's texture, whose name isn't known from the files.</summary>
	const uint FoliageMap = 0x8CAFC9A8;

	/// <summary>One of an undergrowth mesh's materials.</summary>
	public Material FoliageMaterial( string mesh, int number ) => NamedMaterial( $"foliage {mesh} {number}", () =>
	{
		var from = FoliageOf( mesh ).Materials[number];
		var material = Material.Create( $"{Ident} foliage {mesh} {number}", "shaders/rfg_undergrowth.shader" );
		if ( (from.Flags & 0x40) != 0 ) material.SetFeature( "F_RENDER_BACKFACES", 1 );
		material.SetFeature( "F_ALPHA_TEST", 1 );
		material.Set( "g_tColor", LoadTexture( from.Textures.GetValueOrDefault( FoliageMap ) ) ?? Texture.White );
		material.Set( "g_vTint", Of( from.Constant( "Diffuse_Color_F", Vec3.One ) ) );
		material.Set( "g_flCut", from.Constant( "Foliage_alphaClamp", Vec3.Zero ).X );
		material.Set( "g_flExposure", Exposure );
		return material;
	} );

	readonly List<(string Name, ZoneHeights Value)> _heights = new();
	readonly List<(string Name, UndergrowthFile Value)> _growths = new();
	readonly List<(string Name, FoliageMesh Value)> _foliageMeshes = new();
	readonly List<(string Name, Ground Value)> _grounds = new();
	readonly List<(string Name, ZoneLook Value)> _looks = new();
	readonly List<(string Name, List<(Vec3[] Positions, Vec3[] Normals, List<int> Triangles)> Value)> _farMeshes = new();

	static T Remembered<T>( List<(string Name, T Value)> known, string name, Func<T> read )
	{
		lock ( known )
		{
			int at = known.FindIndex( x => x.Name == name );
			if ( at >= 0 ) return known[at].Value;
		}
		var value = read();
		lock ( known )
		{
			known.Add( (name, value) );
			if ( known.Count > 12 ) known.RemoveAt( 0 );
		}
		return value;
	}

	/// <summary>A zone's ground, with one of its cliffs over it where that shows.</summary>
	public Material GroundMaterial( string zone, ZoneLook look, TerrainMaterial cliff ) => NamedMaterial( $"ground {zone} {look.Cliffs.IndexOf( cliff )}", () =>
	{
		var material = NewGround( zone, GroundKind.Ground );
		SetLayers( material, zone, look.Ground, 4 );
		if ( cliff is not null ) SetCliff( material, zone, cliff );
		return material;
	} );

	/// <summary>
	/// Ours, for a game's own ground (the test game's voxel terrain): a zone's ground layers and its first cliff on another shader, which takes
	/// rfg_ground.shader's values. There are no roads, and no map of where the cliff shows: the shader decides.
	/// </summary>
	public Material GroundMaterial( string zone, string shader ) => NamedMaterial( $"ground {zone} {shader}", () =>
	{
		var look = LookOf( zone );
		var material = NewGround( zone, GroundKind.Ground, shader );
		SetLayers( material, zone, look.Ground, 4 );
		if ( look.Cliffs.FirstOrDefault() is { } cliff ) SetCliff( material, zone, cliff );
		return material;
	} );

	/// <summary>A road: the zone's first three ground layers with its own texture among them.</summary>
	public Material RoadMaterial( string zone, TerrainMaterial road )
	{
		var key = $"road {zone} {road.Shader} {road.Texture( "Diffuse_Map_3" )} {road.Constant( "Diffuse_color_3" )} {road.Constant( RoadEdge )} {road.Constant( RoadTile )}";
		return NamedMaterial( key, () =>
		{
			var material = NewGround( zone, road.Shader == Bytes.Hash( "rl_terrain_road_layer2" ) ? GroundKind.Road2 : road.Shader == Bytes.Hash( "rl_terrain_road_layer3" ) ? GroundKind.Road3 : GroundKind.Road4 );
			SetLayers( material, zone, road, 3 );
			SetLayer( material, road, 3 );
			material.Set( "g_vRoadEdge", Of( road.Constant( RoadEdge ) ) );
			material.Set( "g_vRoadTile", Of( road.Constant( RoadTile ) ) );
			return material;
		} );
	}

	/// <summary>A zone's ground from afar.</summary>
	public Material FarGroundMaterial( string zone ) => NamedMaterial( $"far {zone}", () => NewGround( zone, GroundKind.Far ) );

	/// <summary>rfg_ground.shader's g_flKind.</summary>
	enum GroundKind { Ground, Far, Road2, Road3, Road4 }

	/// <summary>Terrain constants whose names aren't known from the files: how the road fades at its sides, how its texture lies across it.</summary>
	const uint RoadEdge = 0xB92F865F, RoadTile = 0x57CB7618;

	Material NamedMaterial( string key, Func<Material> make )
	{
		lock ( _materials )
		{
			if ( _materials.TryGetValue( key, out var known ) && known.IsValid() ) return known;
		}
		var material = make();
		lock ( _materials ) _materials[key] = material;
		return material;
	}

	Material NewGround( string zone, GroundKind kind, string shader = "shaders/rfg_ground.shader" )
	{
		var material = Material.Create( $"{Ident} {kind} {zone} {_materials.Count}", shader );
		material.Set( "g_flKind", (float)(int)kind );
		material.Set( "g_flExposure", Exposure );
		material.Set( "g_tBlend", LoadTexture( zone + "_alpha00" ) ?? Texture.Black );
		material.Set( "g_flBlendSwapped", BlendMapsSwapped ? 1f : 0f );
		material.Set( "g_tFar", LoadTexture( zone + "comb" ) ?? Texture.White );
		for ( int k = 0; k < 4; k++ )
		{
			material.Set( $"g_tColor{k}", Texture.White );
			material.Set( $"g_tNormal{k}", FlatNormal );
		}
		for ( int k = 0; k < 2; k++ )
		{
			material.Set( $"g_tCliffColor{k}", Texture.White );
			material.Set( $"g_tCliffNormal{k}", FlatNormal );
		}
		material.Set( "g_flCliffs", 0f );
		return material;
	}

	void SetLayer( Material material, TerrainMaterial from, int layer )
	{
		material.Set( $"g_tColor{layer}", LoadTexture( from.Texture( $"Diffuse_Map_{layer}" ) ) ?? Texture.White );
		material.Set( $"g_tNormal{layer}", LoadTexture( from.Texture( $"Normal_Map_{layer}" ) ) ?? FlatNormal );
		var tint = from.Constant( $"Diffuse_color_{layer}" );
		material.Set( $"g_vTint{layer}", new Vector3( tint.X, tint.Y, tint.Z ) );
	}

	void SetLayers( Material material, string zone, TerrainMaterial from, int many )
	{
		ZoneGrid.Corner( zone, out float x, out float z );
		for ( int k = 0; k < many; k++ )
		{
			SetLayer( material, from, k );
			// A layer's texture lies at (the place in the world / the zone's size + offset) × scale
			var lie = from.Constant( $"Terrain_layer{k}_scale_offset" );
			material.Set( $"g_vLie{k}", new Vector4( lie.X, lie.Y, lie.Z + x / ZoneGrid.Size, lie.W + z / ZoneGrid.Size ) );
		}
		material.Set( "g_vShine", GroundShines ? Of( from.Constant( "Terrain_layer_spec_alpha" ) ) : Vector4.Zero );
		material.Set( "g_vShinePower", Of( from.Constant( "Terrain_layer_spec_power" ) ) );
	}

	/// <summary>
	/// Whether the ground shines as the Steam Edition's rl_terrain_height_mesh_t: each layer's texture alpha × its
	/// Terrain_layer_spec_alpha, to the power of Terrain_layer_spec_power.
	/// </summary>
	protected virtual bool GroundShines => true;

	/// <summary>Whether the zones' blend maps (&lt;zone&gt;_alpha00) keep their red and blue the other way round from the Steam Edition's.</summary>
	protected virtual bool BlendMapsSwapped => false;

	/// <summary>A cliff's one or two textures, each projected from two sides: where along the texture a place in the world is (rows 0 and 2 of each).</summary>
	void SetCliff( Material material, string zone, TerrainMaterial cliff )
	{
		ZoneGrid.Corner( zone, out float x, out float z );
		Vector4 Row( int side, int row )
		{
			var r = cliff.Constant( $"Terrain_layer{side}_xform", row );
			return new Vector4( r.X, r.Y, r.Z, r.W + r.X * x + r.Z * z );
		}
		int many = cliff.Texture( "Diffuse_Map_1" ) is null ? 1 : 2;
		material.Set( "g_flCliffs", (float)many );
		for ( int k = 0; k < many; k++ )
		{
			material.Set( $"g_tCliffColor{k}", LoadTexture( cliff.Texture( $"Diffuse_Map_{k}" ) ) ?? Texture.White );
			material.Set( $"g_tCliffNormal{k}", LoadTexture( cliff.Texture( $"Normal_Map_{k}" ) ) ?? FlatNormal );
			var tint = cliff.Constant( $"Diffuse_color_{k}" );
			material.Set( $"g_vCliffTint{k}", new Vector3( tint.X, tint.Y, tint.Z ) );
			for ( int side = k * 2; side < k * 2 + 2; side++ )
			{
				material.Set( $"g_vCliffU{side}", Row( side, 0 ) );
				material.Set( $"g_vCliffV{side}", Row( side, 2 ) );
			}
		}
	}

	static Vector4 Of( Vec4 v ) => new( v.X, v.Y, v.Z, v.W );

	/// <summary>Has a building's textures read on this thread, for its model to be made without waiting for them.</summary>
	public void ReadTexturesAhead( ChunkFile chunk )
	{
		var files = new List<string>();
		foreach ( var from in chunk.Materials )
		{
			var surface = Surface.Of( from );
			foreach ( var name in new[] { surface.Color, surface.Normal, surface.Specular, surface.Layer1, surface.Layer2, surface.Mask } )
				if ( name is not null ) files.Add( name.ToLowerInvariant() + ".cvbm_pc" );
		}
		ReadAhead( files );
	}

	/// <summary>The same for a zone's far ground: its blend and its whole picture.</summary>
	public void ReadFarTexturesAhead( string zone ) => ReadAhead( new[] { zone + "_alpha00.cvbm_pc", zone + "comb.cvbm_pc" } );

	/// <summary>The same for a zone's ground.</summary>
	public void ReadTexturesAhead( string zone )
	{
		var look = LookOf( zone );
		var files = new List<string> { zone + "_alpha00.cvbm_pc", zone + "comb.cvbm_pc" };
		foreach ( var material in look.Cliffs.Prepend( look.Ground ) )
			foreach ( var (_, name) in material.Textures ) files.Add( name.ToLowerInvariant() + ".cvbm_pc" );
		ReadAhead( files );
	}

	/// <summary>
	/// A building's file, read once. The last few used are kept: a building's parts ask for it one by one, and its pieces may be read ahead on
	/// another thread. The one used longest ago goes first.
	/// </summary>
	public ChunkFile ReadChunk( string file )
	{
		lock ( _chunks )
		{
			int at = _chunks.FindIndex( x => x.File == file );
			if ( at >= 0 )
			{
				var used = _chunks[at];
				_chunks.RemoveAt( at );
				_chunks.Add( used );
				return used.Chunk;
			}
		}
		var chunk = new ChunkFile( ReadFile( file ), ReadFile( file.Replace( ".cchk_pc", ".gchk_pc" ).Replace( ".cstch_pc", ".gstch_pc" ) ) ?? throw new InvalidDataException( $"{file} has no buffers" ) );
		lock ( _chunks )
		{
			_chunks.Add( (file, chunk) );
			if ( _chunks.Count > 24 ) _chunks.RemoveAt( 0 );
		}
		return chunk;
	}

	readonly List<(string File, ChunkFile Chunk)> _chunks = new();

	/// <summary>A physical material by its name hash.</summary>
	public SolidMaterial Solid( uint material ) => (_solids ??= SolidMaterial.Read( ReadTable( "rfg_materials.xtbl" ) )).GetValueOrDefault( material, SolidMaterial.Default );

	Dictionary<uint, SolidMaterial> _solids;

	public PropTable Props => _props ??= new PropTable( ReadTable );
	PropTable _props;

	/// <summary>
	/// Guerrilla's colours are dark (most reflect 1 to 10%), as its sun is 1.4 to 7 times brighter than s&amp;box's and its picture is exposed
	/// about 1.5 times over: by how much it all comes out brighter there, in the middle of its districts.
	/// </summary>
	const float Exposure = 4;

	/// <summary>Its people's colours aren't as dark: at that the palest skin is white.</summary>
	const float PeopleExposure = 2.5f;

	/// <summary>A material as rfg_surface.shader draws it. Materials that look the same are one.</summary>
	public Material MaterialFor( ChunkFile chunk, int number ) => MaterialFor( Surface.Of( chunk.MaterialOf( number ) ) );

	public override Material CharacterMaterial( string file, GameMaterial material ) => MaterialFor( Surface.Of( material ), file );

	/// <param name="file">The file whose container has its textures, if it is a character's or a vehicle's.</param>
	/// <param name="exposure">By how much it comes out brighter, if not as buildings or people do.</param>
	Material MaterialFor( Surface surface, string file = null, float exposure = 0 )
	{
		var key = file is null ? surface.Key : $"{surface.Key}|{file}";
		Texture Load( string name ) => file is null ? LoadTexture( name ) : CharacterTexture( file, name );
		lock ( _materials )
		{
			if ( _materials.TryGetValue( key, out var known ) && known.IsValid() ) return known;
		}

		var material = Material.Create( $"{Ident} surface {_materials.Count}", "shaders/rfg_surface.shader" );
		if ( surface.CutOut ) material.SetFeature( "F_ALPHA_TEST", 1 );
		if ( surface.Blended ) material.SetFeature( "F_TRANSLUCENT", 1 );
		// Glass both sides only when its material says so (flag 0x40), as Guerrilla culls the rest: its panes have a face for each side
		// (0203bldg_retail_tall: 32 of its 96 glass triangles have a facing-away twin within 15 cm; 0203boardwalks 958 of 1,409), and
		// drawn both sides that was two layers, a pane letting through some 3% of what is behind it instead of the 23% its alpha says
		if ( surface.TwoSided || (surface.Blended && surface.Kind != SurfaceKind.Glass) ) material.SetFeature( "F_RENDER_BACKFACES", 1 );

		material.Set( "g_tColor", Load( surface.Color ) ?? Texture.White );
		material.Set( "g_tNormal", Load( surface.Normal ) ?? FlatNormal );
		material.Set( "g_tSpecular", Load( surface.Specular ) ?? Texture.Black );
		material.Set( "g_tLayer1", Load( surface.Layer1 ) ?? Texture.Transparent );
		material.Set( "g_tLayer2", Load( surface.Layer2 ) ?? Texture.Transparent );
		material.Set( "g_tMask", Load( surface.Mask ) ?? Texture.White );
		material.Set( "g_flKind", (float)(int)surface.Kind );
		material.Set( "g_vTint", Of( surface.Tint ) );
		material.Set( "g_vTiling", new Vector4( surface.ColorTiling.X, surface.ColorTiling.Y, surface.NormalTiling.X, surface.NormalTiling.Y ) );
		material.Set( "g_vSpecular", new Vector4( surface.SpecularColor.X, surface.SpecularColor.Y, surface.SpecularColor.Z, surface.SpecularPower ) );
		material.Set( "g_vSpecularTiling", new Vector4( surface.SpecularTiling.X, surface.SpecularTiling.Y, surface.SpecularFromAlpha ? 1 : 0, 0 ) );
		material.Set( "g_vLayers", new Vector4( surface.Layer1Amount, surface.Layer2Amount, surface.DecalTiling.X, surface.DecalTiling.Y ) );
		material.Set( "g_vShape", new Vector4( surface.NormalHeight, surface.Overlay, surface.Metalness, surface.SelfIllumination ) );
		material.Set( "g_flExposure", exposure > 0 ? exposure : file is null ? Exposure : PeopleExposure );
		material.Set( "g_vMaskSub", Of( surface.MaskSub ) );
		material.Set( "g_vMaskTop", Of( surface.MaskTop ) );
		material.Set( "g_vMaskShift", new Vector2( surface.MaskShift.X, surface.MaskShift.Y ) );
		material.Set( "g_vScroll", new Vector4( surface.Scroll.X, surface.Scroll.Y, surface.Scroll1.X, surface.Scroll1.Y ) );
		material.Set( "g_vScroll2", new Vector4( surface.Scroll2.X, surface.Scroll2.Y, surface.IllumCycle, surface.Animated ? 1 : 0 ) );
		lock ( _materials ) _materials[key] = material;
		return material;
	}

	static Vector3 Of( Vec3 v ) => new( v.X, v.Y, v.Z );

	readonly Dictionary<string, Material> _materials = new();

	/// <summary>One of Guerrilla's textures by the name a material gives it, or null.</summary>
	public Texture LoadTexture( string name )
	{
		if ( name is null ) return null;
		var path = $"mount://{Ident}/textures/{name.ToLowerInvariant()}.vtex";
		return GetByPath( path ) is null ? null : Texture.Load( path, false );
	}
}

/// <summary>What a zone's ground and its cliffs are drawn with.</summary>
public sealed record ZoneLook( TerrainMaterial Ground, List<TerrainMaterial> Cliffs );
