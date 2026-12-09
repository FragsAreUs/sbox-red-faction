#nullable enable
using System.Text;
using GeoMod.Characters;
using GeoMod.Formats;
using GeoMod.Guerrilla;

/// <summary>Guerrilla's files: every one its archives, and the containers the mount looks into, have.</summary>
sealed class GameFiles
{
	readonly Dictionary<string, (Archive Archive, ArchiveFile File)> _index = new();

	public List<string> Failed { get; } = new();
	public bool Remastered { get; }

	public GameFiles( string game )
	{
		string folder = Path.Combine( game, "build", "pc", "cache" );
		Remastered = !Directory.Exists( folder );
		if ( Remastered ) folder = Path.Combine( game, "data" );
		foreach ( string path in Directory.GetFiles( folder, "*.vpp_pc" ).Order() )
		{
			try
			{
				var archive = new Archive( () => File.OpenRead( path ) );
				Add( archive );
				string name = Path.GetFileName( path ).ToLowerInvariant();
				// Armageddon's world: of its containers' files only the world's own kinds, so the checks of buildings and textures stay as they were
				if ( name == "world_l0.vpp_pc" || name.StartsWith( "mp_inf" ) || name.StartsWith( "ruin" ) )
				{
					foreach ( var container in archive.Files.Where( f => f.Name.EndsWith( ".str2_pc", StringComparison.OrdinalIgnoreCase ) ) ) Add( archive.Container( container ), true );
					continue;
				}
				if ( !name.StartsWith( "terr01_l" ) && name is not ("humans.vpp_pc" or "items.vpp_pc" or "items_mp.vpp_pc" or "cloth_sim.vpp_pc" or "activities.vpp_pc" or "missions.vpp_pc" or "effects.vpp_pc" or "decals.vpp_pc" or "vehicles_r.vpp_pc" or "vehicles.vpp_pc" or "interface.vpp_pc" or "skybox.vpp_pc" or "chunks.vpp_pc") ) continue;
				foreach ( var container in archive.Files.Where( f => f.Name.EndsWith( ".str2_pc", StringComparison.OrdinalIgnoreCase ) ) ) Add( archive.Container( container ) );
			}
			catch ( Exception e ) { Failed.Add( $"{Path.GetFileName( path )}: {e.Message}" ); }
		}
	}

	static readonly string[] s_worldKinds = { ".rfgzone_pc", ".cterrain_pc", ".gterrain_pc", ".ctmesh_pc", ".gtmesh_pc", ".stchlst_pc", ".navdata_pc", ".cstch_pc", ".gstch_pc", ".cfmesh_pc" };

	/// <summary>The texture files in the world's containers, which the index leaves out.</summary>
	public List<(Archive Archive, ArchiveFile File)> WorldPacks { get; } = new();

	/// <summary>Every file's name, those left out of the index too.</summary>
	readonly HashSet<string> _everywhere = new();

	void Add( Archive archive, bool world = false )
	{
		foreach ( var file in archive.Files )
		{
			string name = file.Name.ToLowerInvariant();
			_everywhere.Add( name );
			if ( world && name.EndsWith( ".cpeg_pc" ) ) WorldPacks.Add( (archive, file) );
			if ( world && !s_worldKinds.Any( name.EndsWith ) ) continue;
			if ( !_index.TryAdd( name, (archive, file) ) && _index[name].Archive.IsBig && archive.Unpacks < _index[name].Archive.Unpacks ) _index[name] = (archive, file);
		}
	}

	public IEnumerable<string> Named( string end ) => _index.Keys.Where( k => k.EndsWith( end ) ).Order();
	public bool Has( string name ) => _index.ContainsKey( name.ToLowerInvariant() );
	public bool HasAnywhere( string name ) => _everywhere.Contains( name.ToLowerInvariant() );
	public byte[]? Get( string name ) => _index.TryGetValue( name.ToLowerInvariant(), out var x ) ? x.Archive.Read( x.File ) : null;
	public string? Text( string name ) => Get( name ) is { } bytes ? Encoding.UTF8.GetString( bytes ) : null;
	public (Archive Archive, ArchiveFile File) At( string name ) => _index[name.ToLowerInvariant()];
}

/// <summary>Reads every file of the kinds besides buildings and textures, and counts what is in them.</summary>
static partial class Kinds
{
	public static void Read( GameFiles game )
	{
		byte[] Get( string name ) => game.Get( name ) ?? throw new InvalidDataException( $"no {name}" );
		string Base( string file ) => file.Substring( 0, file.LastIndexOf( '.' ) );

		void Each( string kind, Func<string>? counts, Action<string> read )
		{
			int done = 0;
			var failed = new List<string>();
			foreach ( string name in game.Named( kind ) )
			{
				try { read( name ); done++; }
				catch ( Exception e ) { failed.Add( $"{name}: {e.Message}" ); }
			}
			Console.WriteLine( $"{kind}: {done} read, {failed.Count} not ({string.Join( "; ", failed.Take( 3 ) )}){counts?.Invoke()}" );
		}

		// Armageddon's (whose sounds aren't Guerrilla's) are told of with more
		bool armageddon = !game.Has( "foley.aud_pc" );
		long vertices = 0, triangles = 0, rocks = 0, far = 0, heights = 0, layers = 0, patches = 0, maps = 0, roads = 0, things = 0, drawn = 0, lost = 0, effects = 0;
		double height = 0;
		var ground = new SortedSet<string>();
		long walkable = 0, walkCells = 0, walkOff = 0, outerEdges = 0, oneWay = 0;
		int rows = 0;
		Each( ".xtbl", () => $": {rows} different elements", k => rows += System.Xml.Linq.XDocument.Parse( game.Text( k )!.TrimStart( (char)0xFEFF ) ).Descendants().Select( x => x.Name ).Distinct().Count() );
		int places2 = 0, nameless = 0;
		var names = ZoneObjects.Names( game.Text( "rfg_zonex_format.txt" ) ?? "", armageddon );
		var hashes = new Dictionary<string, int>();
		void Objects( string k, bool layer )
		{
			var text = ZoneObjects.Listing( Get( k ), layer, names, out int many, out int unknown );
			places2 += many; nameless += unknown;
			foreach ( System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches( text, "(?m)^\\t?#[0-9a-f]{8}" ) ) hashes[m.Value] = hashes.GetValueOrDefault( m.Value ) + 1;
		}
		Each( ".layer_pc", () => $": {places2} things, {nameless} names not known", k => Objects( k, true ) );
		places2 = nameless = 0;
		Each( ".rfgzone_pc", () => $": {places2} things, {nameless} names not known: {string.Join( " ", hashes.OrderByDescending( x => x.Value ).Take( 12 ).Select( x => x.Key.Trim() + "x" + x.Value ) )}", k => Objects( k, false ) );
		Each( ".cstch_pc", () => $": {vertices} vertices" + (armageddon ? $", {triangles} triangles drawn" : ""), k =>
		{
			var stitch = new ChunkFile( Get( k ), Get( k.Replace( ".cstch", ".gstch" ) ) );
			vertices += stitch.Positions.Length;
			triangles += stitch.ObjectOf( 0 )?.Whole.Sum( x => stitch.Submeshes[x.Submesh].Parts.Sum( p => p.Triangles.Count / 3 ) ) ?? 0;
		} );
		triangles = 0;
		if ( armageddon ) ArmageddonWorld( game );
		else Each( ".cterrain_pc", () => $": {rocks} rocks, {far} triangles far off, {heights} with heights (middle {height / Math.Max( heights, 1 ):F3} m), {layers} layers of undergrowth in {patches} patches, {maps} with what they are made of ({string.Join( ", ", ground )}); {walkable} with a mesh for people, {walkCells} cells ({walkOff} off), {outerEdges} outer edges, {oneWay} neighbours not joined back", k =>
		{
			var t = Get( k );
			if ( TerrainFile.Navigation( t )?.People is { } walk )
			{
				walkable++;
				walkCells += walk.Cells.Length;
				walkOff += walk.Cells.Count( c => c.Off );
				outerEdges += walk.Edges.Length;
				for ( int c = 0; c < walk.Cells.Length; c++ )
					for ( int e = 0; e < 3; e++ )
						if ( walk.Cells[c].Across( e ) is >= 0 and var n && walk.Cells[n].Across0 != c && walk.Cells[n].Across1 != c && walk.Cells[n].Across2 != c ) oneWay++;
			}
			TerrainFile.Materials( t, out var cliffs );
			rocks += TerrainFile.Rocks( t ).Count;
			far += TerrainFile.FarMeshes( t, Get( k.Replace( ".cterr", ".gterr" ) ) ).Sum( x => x.Triangles.Count / 3 );
			if ( TerrainFile.Heights( t, out int samples, out float step ) is { } field ) { heights++; height += field.Average( x => (double)x ); }
			if ( TerrainFile.LayerMap( t ).Materials is { } made ) { maps++; ground.UnionWith( made ); }
			ZoneGrid.Corner( Base( k ), out float x, out float z );
			if ( TerrainFile.Undergrowth( t, new( x, 0, z ) ) is { } growth ) { layers += growth.Layers.Count; patches += growth.Patches; }
		} );
		if ( !armageddon ) HitMaterials( game, ground );
		vertices = 0;
		Each( ".ctmesh_pc", () => $": {vertices} vertices, {triangles} triangles, {roads} roads", k =>
		{
			var part = new SubZoneFile( Get( k ), Get( k.Replace( ".ctmesh", ".gtmesh" ) ) );
			vertices += part.Positions.Length;
			triangles += part.Triangles.Values.Sum( x => x.Count / 3 ) + part.SkirtTriangles.Count / 3;
			roads += part.Roads.Count;
		} );
		vertices = 0;
		Each( ".cfmesh_pc", armageddon ? () => $": {vertices} vertices, {triangles} triangles" : null, k =>
		{
			var foliage = new FoliageMesh( Get( k ) );
			vertices += foliage.Positions.Length;
			triangles += foliage.Parts.Sum( x => x.Triangles.Count / 3 );
		} );
		triangles = 0;
		Each( ".rfgzone_pc", () => $": {things} things, of which {drawn} in buildings' files there are and {lost} not, {effects} effects", k =>
		{
			effects += ZoneFile.Effects( Get( k ) ).Count;
			foreach ( var thing in ZoneFile.Read( Get( k ) ) )
			{
				things++;
				if ( game.HasAnywhere( thing.File ) ) drawn++; else lost++;
			}
		} );
		if ( armageddon )
		{
			ArmageddonPlaces( game );
			ArmageddonGround( game );
		}

		vertices = triangles = 0;
		void Character( string k )
		{
			// Armageddon's characters with the skeleton of their name, to place their bones by their palettes
			var c = Get( k );
			bool bends = armageddon && k.EndsWith( ".ccmesh_pc" ) && game.Has( Base( k ) + ".rig_pc" );
			var file = new CharacterFile( c, Get( k.Replace( ".cc", ".gc" ).Replace( ".cs", ".gs" ) ), bends ? new Rig( Get( Base( k ) + ".rig_pc" ) ) : null! );
			vertices += file.Positions.Length;
			triangles += file.Submeshes.Sum( s => s.Sum( p => p.Triangles.Count / 3 ) );
			if ( file.Positions.Aggregate( System.Numerics.Vector3.Max ) is var most && !float.IsFinite( most.X + most.Y + most.Z ) ) throw new InvalidDataException( "places that are no numbers" );
		}
		Each( ".ccmesh_pc", () => $": {vertices} vertices, {triangles} triangles", Character );
		Each( ".csmesh_pc", () => $": with those {vertices} vertices, {triangles} triangles", k => { Character( k ); CharacterFile.ReadTags( Get( k ) ); } );
		vertices = triangles = 0;
		Each( ".clandmark_pc", () => $": {vertices} vertices, {triangles} triangles", k =>
		{
			var landmark = new LandmarkFile( Get( k ), Get( k.Replace( ".cland", ".gland" ) ) );
			vertices += landmark.Positions.Length;
			triangles += landmark.Triangles.Count / 3;
			if ( landmark.Positions.Any( x => !float.IsFinite( x.Y ) || x.Y < -200 || x.Y > 600 || x.X < -1 || x.X > 512 ) ) throw new InvalidDataException( "places out of the zone" );
			if ( !game.Has( Base( k ) + "_lm_d.cvbm_pc" ) ) throw new InvalidDataException( "no colour map" );
		} );
		int packed = 0;
		var packedNames = new HashSet<string>();
		foreach ( var k in game.Named( ".cpeg_pc" ) )
			foreach ( var t in TextureFile.Read( Get( k ) ) )
			{
				var n = t.Name.ToLowerInvariant().Trim();
				if ( n.EndsWith( ".tga" ) ) n = n[..^4];
				if ( packedNames.Add( n.Trim() ) && !game.Has( n.Trim() + ".cvbm_pc" ) ) packed++;
			}
		Console.WriteLine( $"packed textures: {packedNames.Count} names, {packed} not files of their own" );
		Each( ".mat_pc", null, k => GameMaterial.ReadFile( Get( k ) ) );
		Each( ".rig_pc", null, k => _ = new Rig( Get( k ) ) );
		Each( ".anim_pc", null, k => _ = new Animation( Get( k ), true ) );
		Each( ".sim_pc", null, k => _ = new ClothFile( Get( k ), true ) );
		int targets = 0, moves = 0;
		Each( ".morph_pc", () => $": {targets} targets moving {moves} vertices", k =>
		{
			var morph = new MorphFile( Get( k ) );
			targets += morph.Targets.Count;
			moves += morph.Targets.Sum( x => x.Moves.Count );
		} );
		vertices = triangles = 0;
		int parts = 0, hulls = 0, lights = 0, tracks = 0;
		var models = new HashSet<string>();
		Each( ".ccar_pc", () => $": {vertices} vertices, {triangles} triangles, {parts} parts, {lights} lights, {tracks} tracks, {hulls} hulls", k =>
		{
			models.Add( Base( k ) );
			var file = new VehicleFile( Get( k ), Get( k.Replace( ".ccar", ".gcar" ) ) );
			vertices += file.Positions.Length;
			triangles += file.Submeshes.Sum( s => s.Sum( p => p.Triangles.Count / 3 ) );
			parts += file.Parts.Count;
			lights += file.Lights.Count + file.Parts.Sum( x => x.Lights.Count );
			tracks += file.Tracks.Count;
			hulls += file.ReadShapes().Sum( x => x.Count );
			if ( 1 + file.Parts.Count + 2 * (file.Lights.Count + file.Parts.Sum( x => x.Lights.Count )) > 255 ) throw new InvalidDataException( "too many bones" );
			if ( file.Parts.Find( x => x.Type == VehiclePartType.Other ) is { } other ) throw new InvalidDataException( $"{other.Name}, whatever that is" );
			if ( file.Positions.Any( x => !float.IsFinite( x.X + x.Y + x.Z ) ) || file.Places.Any( x => !float.IsFinite( x.Position.X + x.Position.Y + x.Position.Z ) ) ) throw new InvalidDataException( "places that are no numbers" );
		} );
		var vehicles = VehicleTable.Read( n => game.Text( n )! );
		var without = vehicles.Where( x => !models.Contains( x.Mesh ) ).Select( x => x.Name ).ToList();
		Console.WriteLine( $"vehicles: {vehicles.Count}, {without.Count} without a model ({string.Join( "; ", without.Take( 3 ) )}), {vehicles.Select( x => x.Mesh ).Distinct().Count()} of the {models.Count} models used; their list is {VehicleTable.Listing( n => game.Text( n )!, vehicles ).Length} letters" );

		var formats = new SortedDictionary<int, int>();
		Each( ".cpeg_pc", () => $": {string.Join( ", ", formats.Select( x => $"{x.Key}: {x.Value}" ) )}", k =>
		{
			foreach ( var t in TextureFile.Read( Get( k ) ) ) formats[t.Format] = formats.GetValueOrDefault( t.Format ) + 1;
		} );

		int texts = 0, missing = 0, named = 0, glyphs = 0, elements = 0, properties = 0, unnamed = 0;
		var tagNames = new Dictionary<int, Dictionary<uint, string>> { [2] = new(), [3] = new() };
		foreach ( var end in new[] { ".xtbl", ".lua", ".vint_proj", ".scriptx", ".vint_doc" } )
			foreach ( var k in game.Named( end ) )
			{
				var bytes = Get( k );
				if ( GeoMod.Formats.InterfaceDocument.IsBinary( bytes ) ) continue;
				foreach ( var word in GameText.Words( Encoding.Latin1.GetString( bytes ) ).Concat( GeoMod.Formats.InterfaceDocument.PropertyNames ) )
					foreach ( var (version, byHash) in tagNames ) byHash.TryAdd( GameText.HashOf( word, version ), word );
			}
		void Texts( string k )
		{
			if ( k.StartsWith( '.' ) ) return;
			var file = GameText.Read( Get( k ) );
			texts += file.Entries.Count;
			missing += file.Missing;
			named += file.Entries.Count( x => tagNames[file.Version == 3 ? 3 : 2].ContainsKey( x.Hash ) );
			var (_, language) = GameText.Split( k );
			if ( file.Version == 2 && !game.Remastered && language is "us" or "de" or "es" or "fr" or "it" or "pl" or "cz" or "ru" )
				// Armageddon's menus have one text listing every letter of their font, codes and all: not words
				foreach ( var (_, said) in file.Entries.Where( x => !x.Text.Contains( "wxyz{" ) ) )
					if ( GameText.Readable( said, language, !game.Has( "foley.aud_pc" ) ).FirstOrDefault( c => c >= 0x80 && c < 0x100 && c != 0xA0 && !char.IsLetter( c ) && c != '¡' && c != '¿' && c != '®' ) is var odd && odd != 0 )
						throw new InvalidDataException( $"a letter not known: 0x{(int)odd:X}" );
		}
		Each( ".le_strings", () => $": {texts} texts, {named} tags named, {missing} counted but not there", Texts );
		texts = missing = named = 0;
		Each( ".rfglocatext", () => $": {texts} texts, {named} tags named", Texts );
		Each( ".vf3_pc", () => $": {glyphs} letters", k =>
		{
			var font = GeoMod.Formats.GameFont.Read( Get( k ) );
			glyphs += font.Glyphs.Count;
			if ( !game.Has( System.IO.Path.GetFileNameWithoutExtension( font.Texture ) + ".cvbm_pc" ) ) throw new InvalidDataException( $"no texture {font.Texture}" );
		} );
		Each( ".vint_doc", () => $": {elements} elements, {properties} properties, {unnamed} without a name", k =>
		{
			var bytes = Get( k );
			if ( !GeoMod.Formats.InterfaceDocument.IsBinary( bytes ) ) { System.Xml.Linq.XDocument.Parse( Encoding.UTF8.GetString( bytes ).TrimStart( (char)0xFEFF ) ); return; }
			var document = GeoMod.Formats.InterfaceDocument.Read( bytes );
			foreach ( var element in document.Elements() )
			{
				elements++;
				properties += element.Properties.Count;
				unnamed += element.Properties.Count( x => !tagNames[2].ContainsKey( x.Hash ) );
			}
		} );

		if ( !game.Has( "foley.aud_pc" ) ) Console.WriteLine( "no foley.aud_pc: not Guerrilla's sounds (Armageddon's are Wwise banks)" );
		else
		{
		var banks = new Dictionary<string, SoundBank>();
		var waveBanks = new Dictionary<string, WaveBank>();
		var cues = SoundCues.Read( Get( "foley.aud_pc" ), n => game.Text( n )!, game.Named( ".xsb_pc" ).Select( Base ), game.Named( ".xwb_pc" ).Select( Base ) );
		if ( VoiceCues.FilesOf( VoiceCues.Kiosk ).FirstOrDefault( game.Has ) is { } its )
		{
			var (archive, file) = game.At( its );
			var voice = archive.Container( file );
			byte[] Voice( string ending ) => voice.Read( voice.Files.First( x => x.Name.EndsWith( ending, StringComparison.OrdinalIgnoreCase ) ) );
			var said = VoiceCues.Read( Voice( ".rfgvp_pc" ), Voice( ".vfdvp_pc" ), VoiceCues.KioskLines( n => game.Text( n )! ), VoiceCues.Banks( game.Named( ".xsb_pc" ).Select( Base ) ), VoiceCues.Banks( game.Named( ".xwb_pc" ).Select( Base ) ),
				SoundCues.Distances( game.Text( "foley_settings.xtbl" )! ), SoundCues.GroupNumbers( Get( "foley.aud_pc" ) ) );
			Console.WriteLine( $"kiosks' lines: {said.Count}, in groups {string.Join( ", ", said.Select( x => x.Group ).Distinct() )}, heard to {said.Max( x => x.Max )} m" );
			cues.AddRange( said );
		}
		int sounds = 0, waves = 0;
		var bad = new List<string>();
		foreach ( var cue in cues )
		{
			try
			{
				if ( !banks.TryGetValue( cue.Bank, out var bank ) ) banks[cue.Bank] = bank = new SoundBank( Get( cue.Bank + ".xsb_pc" ) );
				if ( bank.SoundOf( cue ) is not { } sound ) continue;
				sounds++;
				foreach ( var (waveBank, wave) in sound.Waves )
				{
					if ( !waveBanks.TryGetValue( waveBank, out var from ) )
					{
						var (archive, file) = game.At( waveBank + ".xwb_pc" );
						waveBanks[waveBank] = from = new WaveBank( archive, file );
					}
					if ( from.Read( wave ).Samples.Length == 0 ) throw new InvalidDataException( "an empty wave" );
					waves++;
				}
			}
			catch ( Exception e ) { bad.Add( $"{cue.Name}: {e.Message}" ); }
		}
		Console.WriteLine( $"sounds: {cues.Count}, {sounds} read with {waves} waves; not: {bad.Count} ({string.Join( "; ", bad.Take( 3 ) )})" );

		// M4: every persona's lines, as the mount reads them
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var lineNames = VoiceCues.LineNames( n => game.Text( n ) );
		var sb = VoiceCues.Banks( game.Named( ".xsb_pc" ).Select( Base ) );
		var wb = VoiceCues.Banks( game.Named( ".xwb_pc" ).Select( Base ) );
		var distances = SoundCues.Distances( game.Text( "foley_settings.xtbl" )! );
		var groupOf = SoundCues.GroupNumbers( Get( "foley.aud_pc" ) );
		int personas = 0, voiceless = 0, lines = 0, namedLines = 0, voiceSounds = 0, voiceWaves = 0;
		var voiceBad = new List<string>();
		foreach ( var persona in VoiceCues.Personas( n => game.Text( n ) ) )
		{
			if ( VoiceCues.FilesOf( persona ).FirstOrDefault( game.Has ) is not { } file ) { voiceless++; continue; }
			var (archive, at) = game.At( file );
			var container = archive.Container( at );
			var rfgvp = container.Files.FirstOrDefault( x => x.Name.EndsWith( ".rfgvp_pc", StringComparison.OrdinalIgnoreCase ) );
			var vfdvp = container.Files.FirstOrDefault( x => x.Name.EndsWith( ".vfdvp_pc", StringComparison.OrdinalIgnoreCase ) );
			if ( rfgvp.Name is null || vfdvp.Name is null ) { voiceless++; continue; }
			try
			{
				var said = VoiceCues.ReadAll( container.Read( rfgvp ), container.Read( vfdvp ), lineNames, sb, wb, distances, groupOf );
				personas++;
				lines += said.Count;
				namedLines += said.Count( x => !x.Name.StartsWith( "line_" ) );
				// every line's sound, and the first few lines' waves
				foreach ( var cue in said )
				{
					if ( !banks.TryGetValue( cue.Bank, out var bank ) ) banks[cue.Bank] = bank = new SoundBank( Get( cue.Bank + ".xsb_pc" ) );
					if ( bank.SoundOf( cue ) is not { } sound ) { voiceBad.Add( $"{persona}/{cue.Name}: no sound" ); continue; }
					voiceSounds++;
					if ( voiceSounds % 50 != 1 ) continue;
					foreach ( var (waveBank, wave) in sound.Waves )
					{
						if ( !waveBanks.TryGetValue( waveBank, out var from ) )
						{
							var (wa, wf) = game.At( waveBank + ".xwb_pc" );
							waveBanks[waveBank] = from = new WaveBank( wa, wf );
						}
						if ( from.Read( wave ).Samples.Length == 0 ) throw new InvalidDataException( "an empty wave" );
						voiceWaves++;
					}
				}
			}
			catch ( Exception e ) { voiceBad.Add( $"{persona}: {e.Message}" ); }
		}
		Console.WriteLine( $"voices: {personas} personas ({voiceless} without), {lines} lines ({namedLines} named), {voiceSounds} sounds, {voiceWaves} waves sampled, in {watch.ElapsedMilliseconds} ms; not: {voiceBad.Count} ({string.Join( "; ", voiceBad.Take( 4 ) )})" );

		// M4: the scores
		var soundNames = cues.Select( x => x.Name ).ToHashSet();
		var scores = new List<MusicScore>();
		foreach ( var file in game.Named( ".mtbl" ) ) scores.AddRange( MusicScore.Read( game.Text( file )!, file ) );
		var clips = scores.SelectMany( x => x.Clips ).ToList();
		var clipNames = scores.SelectMany( x => x.Clips.Select( c => (x.Name, c.Name) ) ).ToHashSet();
		int missingRefs = 0;
		foreach ( var score in scores )
		{
			bool Has( string clip ) => clipNames.Contains( (score.Name, clip.Contains( ':' ) ? clip[(clip.IndexOf( ':' ) + 1)..] : clip) );
			missingRefs += score.States.Sum( x => x.FirstClips.Count( c => !Has( c ) ) + x.Transitions.Sum( t => t.Clips.Count( c => !Has( c ) ) ) );
			missingRefs += score.Clips.Sum( x => x.Next.Count( c => !Has( c ) ) + x.Lulls.Count( c => !Has( c ) ) );
		}
		var listing = MusicScore.Listing( scores, soundNames.Contains );
		Console.WriteLine( $"music: {game.Named( ".mtbl" ).Count()} tables, {scores.Count} scores, {scores.Sum( x => x.States.Count )} states, {clips.Count} clips, {clips.Count( x => soundNames.Contains( x.Cue.ToLowerInvariant() ) )} with sounds, {clips.Count( x => x.Cue.Length == 0 )} without cue, {missingRefs} references to no clip, other tags: {string.Join( ", ", clips.SelectMany( x => x.Other ).Concat( scores.SelectMany( x => x.States ).SelectMany( x => x.Other ) ).Select( x => x.Split( '=' )[0] ).Distinct().Take( 8 ) )}; listing {listing.Length} chars" );
		Console.WriteLine( string.Join( "\n", listing.Split( '\n' ).Where( x => x.StartsWith( "state" ) ).Take( 2 ) ) );
		Console.WriteLine( string.Join( "\n", listing.Split( '\n' ).Where( x => x.StartsWith( "clip" ) ).Take( 2 ) ) );

		}

		// M5: effects, as the mount lists them, and their g-files
		var effectsBad = new List<string>();
		int effectCount = 0, emitters = 0, lightCount = 0, coronas = 0, filters = 0, meshes = 0, gChecked = 0, meshesRead = 0, meshTriangles = 0;
		var versions = new SortedDictionary<int, int>();
		var types = new SortedDictionary<string, int>();
		var bitmapsUsed = new HashSet<string>();
		string example = "";
		foreach ( var file in game.Named( ".cefct_pc" ) )
		{
			try
			{
				var effect = Effect.Read( Get( file ) );
				string text = effect.Listing();
				effectCount++;
				versions[effect.Version] = versions.GetValueOrDefault( effect.Version ) + 1;
				emitters += effect.Emitters.Count; lightCount += effect.Lights.Count; coronas += effect.Coronas.Count; filters += effect.Filters.Count; meshes += effect.Meshes.Count;
				foreach ( var e in effect.Emitters ) types[Effect.TypeOf( e.Type )] = types.GetValueOrDefault( Effect.TypeOf( e.Type ) ) + 1;
				foreach ( var b in effect.Bitmaps ) bitmapsUsed.Add( b.ToLowerInvariant() );
				if ( effect.Emitters.Any( e => e.Bitmaps.Any( b => b < 0 || b >= effect.Bitmaps.Count ) ) ) effectsBad.Add( $"{file}: an emitter's bitmap number out of range" );
				if ( effect.Meshes.Count > 0 )
				{
					var g = game.Get( Base( file ) + ".gefct_pc" );
					if ( g is null ) effectsBad.Add( $"{file}: meshes but no g-file" );
					else if ( effect.GSize > g.Length ) effectsBad.Add( $"{file}: meshes need {effect.GSize} bytes, the g-file has {g.Length}" );
					else
					{
						gChecked++;
						// Their vertices, triangles, keys and materials, as the game draws them
						foreach ( var mesh in EffectMeshes.Read( Get( file ), g ) )
						{
							meshesRead++;
							meshTriangles += mesh.Triangles.Length / 3;
						}
					}
				}
				if ( example.Length == 0 && effect.Emitters.Count > 1 && effect.Lights.Count > 0 ) example = text;
			}
			catch ( Exception e ) { effectsBad.Add( $"{file}: {e.Message}" ); }
		}
		Console.WriteLine( $"effects: {effectCount} read (versions {string.Join( ", ", versions.Select( x => $"{x.Key}: {x.Value}" ) )}), {emitters} emitters ({string.Join( ", ", types.Select( x => $"{x.Key} {x.Value}" ) )}), {lightCount} lights, {coronas} coronas, {filters} filters, {meshes} meshes ({gChecked} effects' g-files fit; {game.Named( ".gefct_pc" ).Count()} g-files; {meshesRead} meshes read, {meshTriangles} triangles), {bitmapsUsed.Count} textures; not: {effectsBad.Count} ({string.Join( "; ", effectsBad.Take( 4 ) )})" );
		Console.WriteLine( string.Join( "\n", example.Split( '\n' ).Take( 6 ) ) );

		// M5: material files
		var materialNames = new Dictionary<uint, string>();
		foreach ( var file in game.Named( ".mat_pc" ) ) materialNames.TryAdd( Bytes.Hash( Base( file ) ), Base( file ) );
		foreach ( var file in game.Named( ".fxo_d3d9" ).Concat( game.Named( ".fxo_kg" ) ) ) materialNames.TryAdd( Bytes.Hash( Base( file ) ), Base( file ) );
		int materialFiles = 0, materialCount = 0, unnamedSlots = 0;
		var materialsBad = new List<string>();
		string materialExample = "";
		foreach ( var file in game.Named( ".mat_pc" ) )
		{
			try
			{
				var list = GameMaterial.ReadFile( Get( file ) );
				string text = MaterialListing.Listing( list, materialNames );
				materialFiles++;
				materialCount += list.Count;
				unnamedSlots += text.Split( '\n' ).Count( x => x.StartsWith( "\t" ) && x.Contains( "\t#" ) );
				if ( materialExample.Length == 0 ) materialExample = text;
			}
			catch ( Exception e ) { materialsBad.Add( $"{file}: {e.Message}" ); }
		}
		Console.WriteLine( $"material files: {materialFiles} read, {materialCount} materials, {unnamedSlots} slots or constants without a known name; not: {materialsBad.Count} ({string.Join( "; ", materialsBad.Take( 3 ) )})" );
		Console.WriteLine( string.Join( "\n", materialExample.Split( '\n' ).Take( 6 ) ) );

		// M5: every district's time of day
		int sets = 0, curves = 0;
		var setsBad = new List<string>();
		foreach ( var file in game.Named( ".dtodx" ) )
		{
			try { var set = new TimeOfDaySet( game.Text( file )! ); sets++; curves += set.Names.Count(); }
			catch ( Exception e ) { setsBad.Add( $"{file}: {e.Message}" ); }
		}
		Console.WriteLine( $"times of day: {sets} sets read, {curves} curves; not: {setsBad.Count} ({string.Join( "; ", setsBad.Take( 3 ) )}); blend trees (.blend_treex): {game.Named( ".blend_treex" ).Count()}" );
	}
}

/// <summary>Armageddon's world: its terrain files, stitch lists, navigation and conversations, and what its zones place.</summary>
static partial class Kinds
{
	static void Count( GameFiles game, string kind, Func<string> counts, Action<string> read )
	{
		int done = 0;
		var failed = new List<string>();
		foreach ( string name in game.Named( kind ) )
		{
			try { read( name ); done++; }
			catch ( Exception e ) { failed.Add( $"{name}: {e.Message}" ); }
		}
		Console.WriteLine( $"{kind}: {done} read, {failed.Count} not ({string.Join( "; ", failed.Take( 3 ) )}){counts()}" );
	}

	static byte[] Need( GameFiles game, string name ) => game.Get( name ) ?? throw new InvalidDataException( $"no {name}" );

	static void ArmageddonWorld( GameFiles game )
	{
		long grounds = 0, cliffs = 0, far = 0, foliage = 0, walls = 0, occluders = 0, maps = 0, textures = 0, lost = 0;
		double height = 0;
		var made = new SortedSet<string>();
		Count( game, ".cterrain_pc", () => $": {grounds} with ground and heights (middle {height / Math.Max( grounds, 1 ):F3} m), {cliffs} cliffs, {far} triangles far off, {foliage} layers of undergrowth, {walls} invisible walls, {occluders} occluders, {maps} with what they are made of ({string.Join( ", ", made )}); {textures} textures named, {lost} not found", k =>
		{
			var t = new ArmageddonTerrain( Need( game, k ) );
			if ( t.HasGround )
			{
				grounds++;
				height += t.Heights( out _, out _ )!.Average( x => (double)x );
				far += t.FarMeshes( Need( game, k.Replace( ".cterr", ".gterr" ) ) ).Sum( x => x.Triangles.Count / 3 );
			}
			cliffs += t.Cliffs.Count;
			foliage += t.FoliageLayers;
			walls += t.InvisibleWalls;
			occluders += t.Occluders;
			if ( t.LayerCells is { Length: 0x10000 } ) { maps++; made.UnionWith( t.LayerMaterials ); }
			foreach ( var material in t.Cliffs.Append( t.Ground ).Append( t.Far ) )
				foreach ( var (_, name) in material?.Textures ?? new() )
				{
					if ( name == "" ) continue;
					textures++;
					if ( !game.HasAnywhere( name + ".cvbm_pc" ) && !game.HasAnywhere( name + ".tga" ) && !Packed( game ).Contains( name.ToLowerInvariant() ) ) lost++;
				}
		} );

		long pieces = 0, decals = 0, trees = 0, missing = 0;
		Count( game, ".stchlst_pc", () => $": {pieces} stitch pieces placed ({missing} with no file), {decals} decals, {trees} collision trees", k =>
		{
			var list = new StitchList( Need( game, k ) );
			pieces += list.Pieces.Count;
			missing += list.Pieces.Count( x => !game.HasAnywhere( x.Name + ".cstch_pc" ) );
			decals += list.Decals.Count;
			trees += list.Trees;
		} );

		long people = 0, vehicles = 0, cells = 0;
		Count( game, ".navdata_pc", () => $": {people} with a mesh for people, {vehicles} for vehicles, {cells} cells", k =>
		{
			var navigation = new NavigationFile( Need( game, k ) );
			if ( navigation.People is { } walk ) { people++; cells += walk.Cells.Length; }
			if ( navigation.Vehicles is { } drive ) { vehicles++; cells += drive.Cells.Length; }
		} );

		long lines = 0, most = 0;
		Count( game, ".ctdg_pc", () => $": {lines} lines (at most {most} in one)", k =>
		{
			var conversation = new ConversationFile( Need( game, k ) );
			lines += conversation.Lines.Count;
			most = Math.Max( most, conversation.Lines.Count );
		} );
	}

	/// <summary>What the zones of the campaign's plan place, with the stitch pieces, and whether each zone's things lie in its square.</summary>
	static void ArmageddonPlaces( GameFiles game )
	{
		long zones = 0, things = 0, pieces = 0, inside = 0, outside = 0, links = 0;
		foreach ( string k in game.Named( ".cterrain_pc" ) )
		{
			string zone = k.Substring( 0, k.LastIndexOf( '.' ) );
			if ( !ZoneGrid.ArmageddonCorner( zone, out float x, out float z ) ) continue;
			zones++;
			var placed = new List<Placement>();
			if ( game.Get( zone + ".rfgzone_pc" ) is { } file )
			{
				placed.AddRange( ZoneFile.Read( file ) );
				links += ZoneFile.DestructionLinks( file );
			}
			things += placed.Count;
			if ( game.Get( zone + ".stchlst_pc" ) is { } stitches )
			{
				var list = new StitchList( stitches ).Pieces;
				pieces += list.Count;
				placed.AddRange( list.Select( p => new Placement( p.Name + ".cstch_pc", 0, true, p.Position, p.Right, p.Up, p.Forward ) ) );
			}
			foreach ( var thing in placed )
			{
				bool within = thing.Position.X >= x - 1 && thing.Position.X <= x + ZoneGrid.ArmageddonSize + 1 && thing.Position.Z >= z - 1 && thing.Position.Z <= z + ZoneGrid.ArmageddonSize + 1;
				if ( within ) inside++; else outside++;
			}
		}
		Console.WriteLine( $"Armageddon's plan: {zones} zones on it, placing {things} things and {pieces} stitch pieces, {inside} inside their zone's square, {outside} not; {links} destruction links" );
	}

	/// <summary>
	/// Gaps in the campaign's ground: squares of a zone's height field that have ground (its holes lie far under the lowest ground it draws), but no
	/// triangle of its sub-zones' ground, skirts or roads over their middle, and no triangle of a stitch piece there within 4 m of the height field.
	/// </summary>
	static void ArmageddonGround( GameFiles game )
	{
		long zones = 0, cells = 0, gaps = 0;
		var worst = new List<(string Zone, int Gaps)>();
		var shapes = new Dictionary<string, List<(System.Numerics.Vector3 A, System.Numerics.Vector3 B, System.Numerics.Vector3 C)>>();
		foreach ( string k in game.Named( ".cterrain_pc" ) )
		{
			string zone = k.Substring( 0, k.LastIndexOf( '.' ) );
			if ( !ZoneGrid.ArmageddonCorner( zone, out float x, out float z ) ) continue;
			var terrain = new ArmageddonTerrain( Need( game, k ) );
			if ( !terrain.HasGround || terrain.Heights( out int samples, out float step ) is not { } heights ) continue;
			zones++;
			int across = samples - 1;
			// Each square: 0 a hole, 1 ground with nothing over it yet, 2 covered.
			var squares = new byte[across * across];
			for ( int row = 0; row < across; row++ )
				for ( int column = 0; column < across; column++ )
					squares[row * across + column] = (byte)(heights[row * samples + column] < terrain.Low.Y - 1 ? 0 : 1);
			cells += squares.Count( s => s == 1 );

			// Covers the squares whose middle a triangle lies over; with near, only where it is within 4 m of the height field.
			void Cover( System.Numerics.Vector3 a, System.Numerics.Vector3 b, System.Numerics.Vector3 c, bool near )
			{
				float ax = (a.X - x) / step, az = (a.Z - z) / step, bx = (b.X - x) / step, bz = (b.Z - z) / step, cx = (c.X - x) / step, cz = (c.Z - z) / step;
				float area = (bx - ax) * (cz - az) - (cx - ax) * (bz - az);
				if ( MathF.Abs( area ) < 1e-9f ) return;
				int left = Math.Max( 0, (int)MathF.Floor( MathF.Min( ax, MathF.Min( bx, cx ) ) ) ), right = Math.Min( across - 1, (int)MathF.Ceiling( MathF.Max( ax, MathF.Max( bx, cx ) ) ) );
				int bottom = Math.Max( 0, (int)MathF.Floor( MathF.Min( az, MathF.Min( bz, cz ) ) ) ), top = Math.Min( across - 1, (int)MathF.Ceiling( MathF.Max( az, MathF.Max( bz, cz ) ) ) );
				for ( int row = bottom; row <= top; row++ )
					for ( int column = left; column <= right; column++ )
					{
						if ( squares[row * across + column] != 1 ) continue;
						float px = column + 0.5f, pz = row + 0.5f;
						float wb = ((px - ax) * (cz - az) - (cx - ax) * (pz - az)) / area, wc = ((bx - ax) * (pz - az) - (px - ax) * (bz - az)) / area, wa = 1 - wb - wc;
						if ( wa < 0 || wb < 0 || wc < 0 ) continue;
						if ( near && MathF.Abs( wa * a.Y + wb * b.Y + wc * c.Y - heights[row * samples + column] ) > 4 ) continue;
						squares[row * across + column] = 2;
					}
			}

			for ( int n = 0; n < 9; n++ )
			{
				if ( game.Get( $"{zone}_{n}.ctmesh_pc" ) is not { } c || game.Get( $"{zone}_{n}.gtmesh_pc" ) is not { } g ) continue;
				var part = new SubZoneFile( c, g );
				foreach ( var (_, triangles) in part.Triangles )
					for ( int i = 0; i + 2 < triangles.Count; i += 3 ) Cover( part.Positions[triangles[i]], part.Positions[triangles[i + 1]], part.Positions[triangles[i + 2]], false );
				for ( int i = 0; i + 2 < part.SkirtTriangles.Count; i += 3 )
					Cover( part.SkirtPositions[part.SkirtTriangles[i]], part.SkirtPositions[part.SkirtTriangles[i + 1]], part.SkirtPositions[part.SkirtTriangles[i + 2]], false );
				foreach ( var road in part.Roads )
					for ( int i = 0; i + 2 < road.Triangles.Count; i += 3 ) Cover( road.Positions[road.Triangles[i]], road.Positions[road.Triangles[i + 1]], road.Positions[road.Triangles[i + 2]], false );
			}

			if ( squares.Contains( (byte)1 ) && game.Get( zone + ".stchlst_pc" ) is { } stitches )
				foreach ( var piece in new StitchList( stitches ).Pieces )
				{
					if ( !shapes.TryGetValue( piece.Name, out var shape ) )
					{
						shapes[piece.Name] = shape = new();
						if ( game.Get( piece.Name + ".cstch_pc" ) is { } c && game.Get( piece.Name + ".gstch_pc" ) is { } g )
						{
							var stitch = new ChunkFile( c, g );
							foreach ( var placed in stitch.ObjectOf( 0 )?.Whole ?? new() )
								foreach ( var mesh in stitch.Submeshes[placed.Submesh].Parts )
									for ( int i = 0; i + 2 < mesh.Triangles.Count; i += 3 )
										shape.Add( (placed.Position + placed.Turn( stitch.Positions[mesh.Triangles[i]] ), placed.Position + placed.Turn( stitch.Positions[mesh.Triangles[i + 1]] ),
											placed.Position + placed.Turn( stitch.Positions[mesh.Triangles[i + 2]] )) );
						}
					}
					System.Numerics.Vector3 Place( System.Numerics.Vector3 p ) => piece.Position + p.X * piece.Right + p.Y * piece.Up + p.Z * piece.Forward;
					foreach ( var (a, b, c) in shape ) Cover( Place( a ), Place( b ), Place( c ), true );
				}

			int bare = squares.Count( s => s == 1 );
			gaps += bare;
			if ( bare > 0 ) worst.Add( (zone, bare) );
		}
		Console.WriteLine( $"Armageddon's ground: {zones} zones with heights, {cells} squares of ground, {gaps} gaps (no ground and no stitch piece over them; most in {string.Join( ", ", worst.OrderByDescending( x => x.Gaps ).Take( 3 ).Select( x => $"{x.Zone} {x.Gaps}" ) )})" );
	}

	static HashSet<string>? s_packed;

	/// <summary>The names of the textures in all texture files, the world's too.</summary>
	static HashSet<string> Packed( GameFiles game )
	{
		if ( s_packed is not null ) return s_packed;
		s_packed = new();
		void Add( byte[] file )
		{
			foreach ( var entry in TextureFile.Read( file ) )
			{
				var name = entry.Name.ToLowerInvariant().Trim();
				s_packed.Add( name.EndsWith( ".tga" ) ? name[..^4] : name );
			}
		}
		foreach ( var k in game.Named( ".cpeg_pc" ) ) Add( Need( game, k ) );
		foreach ( var (archive, file) in game.WorldPacks ) Add( archive.Read( file ) );
		return s_packed;
	}
}

static partial class Kinds
{
	/// <summary>
	/// What shots hit counts as (the mount's hit_effects.txt, HitEffectLists): the ground's materials by its layer maps (obj_zone::get_effect_material
	/// RM 0xA71780), and the physical materials the game gives all its rocks (Stone-Indestructo, terrain_instantiate_stitch_physics 0x91B2C3), its
	/// vehicles and its turrets (Steel-Normal, vehicle_system_init 0xBB362A, turret_system_init 0xA43C00). Each is to be one of rfg_effect_materials.xtbl's
	/// that the default bullets (rfg_bullet_groups.xtbl's Default group) have an effect on.
	/// </summary>
	static void HitMaterials( GameFiles game, IEnumerable<string> ground )
	{
		string Rows( string table ) => Table.Rows( game.Text( table ) ?? "" );
		var physical = new Dictionary<string, string>();
		foreach ( var row in Table.Elements( Rows( "rfg_materials.xtbl" ), "Material" ) )
			physical[Table.First( row, "Name" ).ToLowerInvariant()] = Table.First( row, "EffectMaterial" ).ToLowerInvariant();
		// A material's row has elements of the same name in it (as HitEffectLoader reads it)
		var known = System.Text.RegularExpressions.Regex.Split( Rows( "rfg_effect_materials.xtbl" ), @"<Material>\s*(?=<Name>)" ).Skip( 1 ).Select( x => Table.First( x, "Name" ).ToLowerInvariant() ).ToHashSet();
		var standard = Table.Elements( Rows( "rfg_bullet_groups.xtbl" ), "Bullet_Group" ).FirstOrDefault( x => Table.First( x, "Default" ).ToLowerInvariant() == "true" ) ?? "";
		var shot = Table.Elements( Table.First( standard, "Effects" ), "Group" ).Where( x => Table.First( x, "Effect" ) != "" ).Select( x => Table.First( x, "Material" ).ToLowerInvariant() ).ToHashSet();
		var wanted = ground.Select( x => (What: "ground", Material: x) ).ToList();
		foreach ( string name in new[] { "Stone-Indestructo", "Steel-Normal" } ) wanted.Add( (name, physical.GetValueOrDefault( name.ToLowerInvariant(), "" )) );
		var bad = wanted.Where( x => !known.Contains( x.Material ) || !shot.Contains( x.Material ) ).Select( x => $"{x.What} {x.Material}" ).ToList();
		Console.WriteLine( $"hit materials: {string.Join( ", ", wanted.Select( x => $"{x.What} {x.Material}" ) )}; not one the default bullets have an effect on: {bad.Count} ({string.Join( ", ", bad )})" );
	}
}
