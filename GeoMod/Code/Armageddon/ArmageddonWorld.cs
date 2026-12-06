using System.Text;
using GeoMod.Formats;
using GeoMod.Guerrilla;
using TerrainMaterial = GeoMod.Guerrilla.TerrainMaterial;
using Vec3 = System.Numerics.Vector3;
using Vec4 = System.Numerics.Vector4;

namespace GeoMod.Armageddon;

/// <summary>
/// Armageddon's world, served as Guerrilla's is: each zone (mount://rfa/zones/&lt;zone&gt;.zone, laid out as Guerrilla's: see ZoneLoader.cs), its ground
/// near by (mount://rfa/ground/&lt;zone&gt;_n.vmdl) and far off (mount://rfa/zones/&lt;zone&gt;.vmdl, with far_n.vmdl below it), every zone's and
/// mission layer's objects as text (zones/&lt;zone&gt;.objects, layers/&lt;layer&gt;.objects) and mount://rfa/zones.txt.
/// </summary>
/// <remarks>
/// Its campaign's zones are world_XX_YY, 255 m squares on one plan (x from (XX - 8) × 255 m, z from (7 - YY) × 255 m), all in world_l0.vpp_pc's
/// containers; its levels are groups of them far apart. Most have no ground: their rock, caves and the domes over them are stitch pieces, which a
/// zone's stitch list places, so they come in its .zone as rocks (mount://rfa/rocks/...). The multiplayer maps and Ruin's are zones of their own,
/// off the plan: they stand where their terrain file's box says.
/// </remarks>
public partial class ArmageddonMount
{
	readonly List<string> _zones = new();
	readonly List<string> _subZones = new();

	void ClearWorld()
	{
		_zones.Clear();
		_subZones.Clear();
		_zoneNames = null;
		_props = null;
		lock ( _terrains ) _terrains.Clear();
		lock ( _grounds ) _grounds.Clear();
	}

	void FoundWorld( string name )
	{
		if ( name.EndsWith( ".cterrain_pc" ) ) _zones.Add( BaseName( name ) );
		else if ( name.EndsWith( ".ctmesh_pc" ) ) _subZones.Add( BaseName( name ) );
	}

	/// <summary>The level archives whose containers hold zones: the campaign's world, the multiplayer maps and Ruin's.</summary>
	static bool HasZones( string archive ) => archive == "world_l0.vpp_pc" || archive.StartsWith( "mp_inf" ) || archive.StartsWith( "ruin" );

	/// <returns>How many zones, pieces of ground and layers there are.</returns>
	(int Zones, int Ground, int Layers) AddWorld( MountContext context )
	{
		foreach ( var zone in _zones )
		{
			context.Add( ResourceType.Binary, $"zones/{zone}.zone", new ArmageddonZoneLoader( zone ) );
			context.Add( ResourceType.Model, $"zones/{zone}", new ArmageddonFarLoader( zone ) );
		}
		foreach ( var ground in _subZones )
			context.Add( ResourceType.Model, $"ground/{ground}", new ArmageddonGroundLoader( ground ) );
		foreach ( var file in FilesNamed( "", ".rfgzone_pc" ) ) context.Add( ResourceType.Text, $"zones/{BaseName( file )}.objects", new ArmageddonObjectsLoader( file ) );
		var layers = FilesNamed( "", ".layer_pc" );
		foreach ( var file in layers ) context.Add( ResourceType.Text, $"layers/{BaseName( file )}.objects", new ArmageddonObjectsLoader( file ) );
		context.Add( ResourceType.Text, "zones.txt", new TextLoader( string.Join( '\n', _zones.OrderBy( x => x ) ) ) );
		return (_zones.Count, _subZones.Count, layers.Count);
	}

	Dictionary<uint, string> _zoneNames;

	/// <summary>The names of what is in zones, from Armageddon's description of them.</summary>
	public Dictionary<uint, string> ZoneNames => _zoneNames ??= ZoneObjects.Names( ReadTable( "rfg_zonex_format.txt" ), true );

	PropTable _props;

	/// <summary>Its loose props, by the same tables as Guerrilla's.</summary>
	public PropTable Props => _props ??= new PropTable( ReadTable );

	/// <summary>A zone's terrain file, read once. The last few are kept: its ninths ask for it one by one.</summary>
	public ArmageddonTerrain TerrainOf( string zone )
	{
		lock ( _terrains )
		{
			int at = _terrains.FindIndex( x => x.Zone == zone );
			if ( at >= 0 ) return _terrains[at].Terrain;
		}
		var terrain = new ArmageddonTerrain( ReadFile( zone + ".cterrain_pc" ) ?? throw new InvalidDataException( $"no terrain file {zone}" ) );
		lock ( _terrains )
		{
			_terrains.Add( (zone, terrain) );
			if ( _terrains.Count > 12 ) _terrains.RemoveAt( 0 );
		}
		return terrain;
	}

	readonly List<(string Zone, ArmageddonTerrain Terrain)> _terrains = new();

	/// <summary>A zone's lowest x and z in metres: its square of the campaign's plan, or else (the multiplayer maps, Ruin's) its terrain file's box.</summary>
	public Vec3 CornerOf( string zone )
	{
		if ( ZoneGrid.ArmageddonCorner( zone, out float x, out float z ) ) return new Vec3( x, 0, z );
		var low = TerrainOf( zone ).Low;
		return new Vec3( low.X, 0, low.Z );
	}

	/// <summary>One of the world's textures by the name a material gives it, or null.</summary>
	Texture WorldTexture( string zone, string name ) => name is null ? null : CharacterTexture( zone + ".cterrain_pc", name );

	/// <summary>A zone's ground, with one of its cliffs over it where that shows (rfg_ground.shader, as Guerrilla's). On the main thread.</summary>
	/// <param name="cliff">Which of its terrain file's cliffs; -1 for none.</param>
	public Material GroundMaterial( string zone, int cliff ) => GroundNamed( $"ground {zone} {cliff}", () =>
	{
		var terrain = TerrainOf( zone );
		var material = NewGround( zone, GroundKind.Ground );
		if ( terrain.Ground is { } ground ) SetLayers( material, zone, ground, 4 );
		if ( cliff >= 0 && cliff < terrain.Cliffs.Count ) SetCliff( material, zone, terrain.Cliffs[cliff] );
		return material;
	} );

	/// <summary>A road: the zone's first three ground layers, and its own texture as the fourth (its shader isn't Guerrilla's, but is laid out as its rl_terrain_road_layer4).</summary>
	public Material RoadMaterial( string zone, TerrainMaterial road ) =>
		GroundNamed( $"road {zone} {road.Texture( "Diffuse_Map_3" )} {road.Constant( "Diffuse_color_3" )} {road.Constant( RoadEdge )} {road.Constant( RoadTile )}", () =>
		{
			var material = NewGround( zone, GroundKind.Road4 );
			SetLayers( material, zone, road, 3 );
			SetLayer( material, zone, road, 3 );
			material.Set( "g_vRoadEdge", Of( road.Constant( RoadEdge ) ) );
			material.Set( "g_vRoadTile", Of( road.Constant( RoadTile ) ) );
			return material;
		} );

	/// <summary>A zone's ground far off, in its colour map.</summary>
	public Material FarGroundMaterial( string zone ) => GroundNamed( $"far {zone}", () => NewGround( zone, GroundKind.Far ) );

	/// <summary>rfg_ground.shader's g_flKind.</summary>
	enum GroundKind { Ground, Far, Road2, Road3, Road4 }

	/// <summary>The terrain constants whose names aren't known from the files: how a road fades at its sides, how its texture lies across it.</summary>
	const uint RoadEdge = 0xB92F865F, RoadTile = 0x57CB7618;

	/// <summary>The ground's materials, made once: a zone's nine pieces of ground ask for the same ones.</summary>
	Material GroundNamed( string key, Func<Material> make )
	{
		lock ( _grounds )
		{
			if ( _grounds.TryGetValue( key, out var known ) && known.IsValid() ) return known;
		}
		var material = make();
		lock ( _grounds ) _grounds[key] = material;
		return material;
	}

	readonly Dictionary<string, Material> _grounds = new();

	Material NewGround( string zone, GroundKind kind )
	{
		var terrain = TerrainOf( zone );
		var material = Material.Create( $"{Ident} {kind} {zone} {_made++}", "shaders/rfg_ground.shader" );
		material.Set( "g_flKind", (float)(int)kind );
		material.Set( "g_tBlend", WorldTexture( zone, terrain.Ground?.Texture( "Alpha_Map_0" ) ) ?? Texture.Black );
		material.Set( "g_flBlendSwapped", 0f );
		material.Set( "g_tFar", WorldTexture( zone, terrain.Far?.Texture( "Diffuse_Map_0" ) ) ?? Texture.White );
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

	void SetLayer( Material material, string zone, TerrainMaterial from, int layer )
	{
		material.Set( $"g_tColor{layer}", WorldTexture( zone, from.Texture( $"Diffuse_Map_{layer}" ) ) ?? Texture.White );
		material.Set( $"g_tNormal{layer}", WorldTexture( zone, from.Texture( $"Normal_Map_{layer}" ) ) ?? FlatNormal );
		var tint = from.Constant( $"Diffuse_color_{layer}" );
		material.Set( $"g_vTint{layer}", new Vector3( tint.X, tint.Y, tint.Z ) );
	}

	/// <summary>The first few layers and how they shine: Guerrilla's Terrain_layer_spec_alpha, and Specular_Power for its Terrain_layer_spec_power.</summary>
	void SetLayers( Material material, string zone, TerrainMaterial from, int many )
	{
		var corner = CornerOf( zone );
		for ( int k = 0; k < many; k++ )
		{
			SetLayer( material, zone, from, k );
			// A layer's texture lies at (the place in the world / the zone's size + offset) × scale
			var lie = from.Constant( $"Terrain_layer{k}_scale_offset" );
			material.Set( $"g_vLie{k}", new Vector4( lie.X, lie.Y, lie.Z + corner.X / ZoneGrid.ArmageddonSize, lie.W + corner.Z / ZoneGrid.ArmageddonSize ) );
		}
		material.Set( "g_vShine", Of( from.Constant( "Terrain_layer_spec_alpha" ) ) );
		material.Set( "g_vShinePower", Of( from.Constant( "Specular_Power" ) ) );
	}

	/// <summary>A cliff's one or two textures, each projected from two sides: where along the texture a place in the world is (rows 0 and 2 of each).</summary>
	void SetCliff( Material material, string zone, TerrainMaterial cliff )
	{
		var corner = CornerOf( zone );
		Vector4 Row( int side, int row )
		{
			var r = cliff.Constant( $"Terrain_layer{side}_xform", row );
			return new Vector4( r.X, r.Y, r.Z, r.W + r.X * corner.X + r.Z * corner.Z );
		}
		int many = cliff.Texture( "Diffuse_Map_1" ) is null ? 1 : 2;
		material.Set( "g_flCliffs", (float)many );
		for ( int k = 0; k < many; k++ )
		{
			material.Set( $"g_tCliffColor{k}", WorldTexture( zone, cliff.Texture( $"Diffuse_Map_{k}" ) ) ?? Texture.White );
			material.Set( $"g_tCliffNormal{k}", WorldTexture( zone, cliff.Texture( $"Normal_Map_{k}" ) ) ?? FlatNormal );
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
}

/// <summary>
/// One of Armageddon's zones for game code, laid out as Guerrilla's .zone (see ZoneLoader.cs; version 5), in s&amp;box's inches and axes: its heights
/// (512 across, 255/511 m apart; none in a zone without ground), what it places (its buildings and props by their chunk files and uids, and as rocks
/// the stitch pieces its stitch list places), its effects, its wind, and what its ground is made of (512 rows of 512 cells over its 255 m).
/// </summary>
public class ArmageddonZoneLoader : ResourceLoader<ArmageddonMount>
{
	readonly string _zone;

	public ArmageddonZoneLoader( string zone ) => _zone = zone;

	/// <summary>512 × 512 cells, two bits each.</summary>
	const int LayerMapSize = 0x10000;

	protected override object Load()
	{
		var bytes = new List<byte>();
		void I( int value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void F( float value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void V( Vector3 v ) { F( v.x ); F( v.y ); F( v.z ); }
		void S( string text )
		{
			I( text.Length );
			bytes.AddRange( Encoding.ASCII.GetBytes( text ) );
		}

		var terrain = Host.TerrainOf( _zone );
		var corner = Host.CornerOf( _zone );
		var heights = terrain.Heights( out int samples, out float step );
		I( 0x5A474652 );
		I( 5 );
		I( heights is null ? 0 : samples );
		F( step * Units.Inches );
		V( Units.Point( new Vec3( corner.X + ZoneGrid.ArmageddonSize, 0, corner.Z ) ) );
		// Row by row along s&box's y (the game's -x), each row along x (the game's z)
		for ( int row = 0; heights is not null && row < samples; row++ )
			for ( int column = 0; column < samples; column++ )
				F( heights[column * samples + (samples - 1 - row)] * Units.Inches );

		var things = new List<Placement>();
		var effects = new List<PlacedEffect>();
		var (least, most) = (ZoneFile.LeastWind, ZoneFile.MostWind);
		if ( Host.ReadFile( _zone + ".rfgzone_pc" ) is { } file )
		{
			things.AddRange( ZoneFile.Read( file ) );
			effects.AddRange( ZoneFile.Effects( file ) );
			(least, most) = ZoneFile.Wind( file );
		}
		if ( Host.ReadFile( _zone + ".stchlst_pc" ) is { } stitches )
			foreach ( var piece in new StitchList( stitches ).Pieces )
				things.Add( new Placement( piece.Name + ".cstch_pc", 0, true, piece.Position, piece.Right, piece.Up, piece.Forward ) );
		things.RemoveAll( x => !Host.HasFile( x.File ) );
		I( things.Count );
		foreach ( var thing in things )
		{
			I( thing.Rock ? 1 : 0 );
			I( unchecked((int)thing.Uid) );
			I( unchecked((int)thing.Handle) );
			S( thing.File.Substring( 0, thing.File.LastIndexOf( '.' ) ) );
			V( Units.Point( thing.Position ) );
			V( Units.Direction( thing.Forward ) );
			V( Units.Direction( thing.Up ) );
			S( thing.Prop );
			if ( !thing.Loose )
			{
				I( 0 );
				continue;
			}
			var prop = Host.Props.Of( thing.Prop );
			I( 1 | (Host.Props.StartsLoose( thing.Use ) ? 2 : 0) | (prop.Pushed ? 4 : 0) );
			F( prop.Mass );
			F( prop.Friction );
			F( prop.Bounce );
			F( prop.Damping );
			F( prop.TurnDamping );
		}

		I( effects.Count );
		foreach ( var effect in effects )
		{
			S( effect.Visual );
			S( effect.Sound );
			S( effect.Loop );
			I( effect.Goes ? 1 : 0 );
			V( Units.Point( effect.Position ) );
			V( Units.Direction( effect.Forward ) );
			V( Units.Direction( effect.Up ) );
		}

		F( least );
		F( most );
		bool map = terrain.LayerCells?.Length == LayerMapSize && terrain.LayerMaterials.Count > 0;
		I( map ? terrain.LayerMaterials.Count : 0 );
		if ( !map ) return bytes.ToArray();
		foreach ( var material in terrain.LayerMaterials )
			S( material );
		bytes.AddRange( terrain.LayerCells );
		return bytes.ToArray();
	}
}

/// <summary>A ninth of one of Armageddon's zones as its ground is drawn near by: the ground, its cliffs and its roads. It stands at the zone's corner.</summary>
public class ArmageddonGroundLoader : ResourceLoader<ArmageddonMount>
{
	readonly string _name;

	/// <param name="name">The sub-zone's: the zone's and its number.</param>
	public ArmageddonGroundLoader( string name ) => _name = name;

	protected override object Load()
	{
		var (zone, meshes) = Meshes();
		return Build( zone, meshes );
	}

	protected override async Task<object> LoadAsync()
	{
		var (zone, meshes) = Meshes();
		await GameTask.MainThread();
		return Build( zone, meshes );
	}

	/// <summary>Its meshes, each with what it is drawn with: the ground with one of the terrain file's cliffs (-1: none), or a road.</summary>
	(string Zone, List<(GroundMesh Mesh, int Cliff, TerrainMaterial Road)>) Meshes()
	{
		var zone = _name.Substring( 0, _name.LastIndexOf( '_' ) );
		var file = new SubZoneFile( Host.ReadFile( _name + ".ctmesh_pc" ), Host.ReadFile( _name + ".gtmesh_pc" ) ?? throw new InvalidDataException( $"{_name} has no buffers" ) );
		var terrain = Host.TerrainOf( zone );
		var low = Host.CornerOf( zone );
		var meshes = new List<(GroundMesh, int, TerrainMaterial)>();
		var ground = new GroundMesh( low, false, ZoneGrid.ArmageddonSize );
		ground.Add( file.SkirtTriangles, file.SkirtPositions, file.SkirtNormals );
		foreach ( var (kind, triangles) in file.Triangles )
		{
			bool cliff = kind >= 0 && kind < terrain.Cliffs.Count;
			var mesh = cliff ? new GroundMesh( low, false, ZoneGrid.ArmageddonSize ) : ground;
			mesh.Add( triangles, file.Positions, file.Normals, v => file.Cliff[v] );
			if ( cliff ) meshes.Add( (mesh, kind, (TerrainMaterial)null) );
		}
		meshes.Add( (ground, -1, (TerrainMaterial)null) );
		foreach ( var road in file.Roads )
		{
			var mesh = new GroundMesh( low, false, ZoneGrid.ArmageddonSize );
			mesh.Add( road.Triangles, road.Positions, road.Normals, v => road.Shown[v], v => (road.Tangents[v], new Vector2( road.Uvs[v].X, road.Uvs[v].Y )) );
			meshes.Add( (mesh, -1, road.Material) );
		}
		return (zone, meshes);
	}

	Model Build( string zone, List<(GroundMesh Mesh, int Cliff, TerrainMaterial Road)> meshes )
	{
		var builder = Model.Builder.WithName( Path );
		foreach ( var (mesh, cliff, road) in meshes )
			mesh.AddTo( builder, road is not null ? Host.RoadMaterial( zone, road ) : Host.GroundMaterial( zone, cliff ), true );
		return builder.Create();
	}
}

/// <summary>One of Armageddon's zones' ground as it is drawn far off, in its colour map; below it, its ninths (far_n.vmdl). A zone without ground (most are only stitch pieces) has an empty one.</summary>
public class ArmageddonFarLoader : ResourceLoader<ArmageddonMount>, IMadeAhead
{
	readonly string _zone;
	readonly int _number;

	public ArmageddonFarLoader( string zone, int number = -1 )
	{
		_zone = zone;
		_number = number;
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		var parts = name.Split( '.' )[0].Split( '_' );
		return parts.Length == 2 && parts[0] == "far" && int.TryParse( parts[1], out int number ) && number is >= 0 and < 9 ? new ArmageddonFarLoader( _zone, number ) : null;
	}

	public void MakeAhead() => MeshesAhead.Keep( Path, Mesh() );

	protected override object Load() => Build( MeshesAhead.Take( Path, Mesh ) );

	/// <summary>
	/// Its mesh is read where it is asked for, its model made on the main thread: s&amp;box can only make models there (two threads
	/// at once break its list of them). A game reads it ahead with <see cref="MakeAhead"/> rather than ask for it on another
	/// thread, as s&amp;box holds a lock while this runs which mustn't be let go of on another thread.
	/// </summary>
	protected override async Task<object> LoadAsync()
	{
		var mesh = MeshesAhead.Take( Path, Mesh );
		if ( !ThreadSafe.IsMainThread ) await GameTask.MainThread();
		return Build( mesh );
	}

	GroundMesh Mesh()
	{
		var terrain = Host.TerrainOf( _zone );
		if ( !terrain.HasGround ) return null;
		var meshes = terrain.FarMeshes( Host.ReadFile( _zone + ".gterrain_pc" ) ?? throw new InvalidDataException( $"{_zone} has no far buffers" ) );
		var mesh = new GroundMesh( Host.CornerOf( _zone ), true, ZoneGrid.ArmageddonSize );
		for ( int n = 0; n < meshes.Count; n++ )
			if ( _number < 0 || n == _number ) mesh.Add( meshes[n].Triangles, meshes[n].Positions, meshes[n].Normals );
		return mesh.Triangles == 0 ? null : mesh;
	}

	Model Build( GroundMesh mesh )
	{
		var builder = Model.Builder.WithName( Path );
		mesh?.AddTo( builder, Host.FarGroundMaterial( _zone ), false );
		return builder.Create();
	}
}

/// <summary>An Armageddon zone's or mission layer's objects, see <see cref="ZoneObjects.Listing"/>.</summary>
public class ArmageddonObjectsLoader : ResourceLoader<ArmageddonMount>
{
	readonly string _file;

	public ArmageddonObjectsLoader( string file ) => _file = file;

	protected override object Load() => ZoneObjects.Listing( Host.ReadFile( _file ), _file.EndsWith( ".layer_pc" ), Host.ZoneNames, out _, out _ );
}
