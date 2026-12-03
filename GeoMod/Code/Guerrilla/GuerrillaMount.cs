using System.Text;
using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// Red Faction: Guerrilla (Steam Edition): the buildings that lie in its archives and the campaign map's containers, as models
/// (mount://rfg/buildings/..., mount://rfg/rocks/...), their textures (mount://rfg/textures/...) and the map's zones
/// (mount://rfg/zones/...). mount://rfg/buildings.txt and zones.txt list them.
/// </summary>
public class GuerrillaMount : GeoModMount
{
	public override string Ident => "rfg";
	public override string Title => "Red Faction: Guerrilla";
	protected override long AppId => 20500;

	readonly List<string> _buildings = new();
	readonly List<string> _rocks = new();
	readonly List<string> _zones = new();
	readonly List<string> _textureFiles = new();

	/// <summary>The campaign map's files are in containers inside its two level archives.</summary>
	protected override bool HasContainers( string archive ) => archive.StartsWith( "terr01_l" );

	protected override void Found( string name )
	{
		if ( name.EndsWith( ".cchk_pc" ) ) _buildings.Add( name );
		else if ( name.EndsWith( ".cstch_pc" ) ) _rocks.Add( name );
		else if ( name.EndsWith( ".cterrain_pc" ) ) _zones.Add( BaseName( name ) );
		else if ( name.EndsWith( ".cvbm_pc" ) ) _textureFiles.Add( name );
	}

	protected override Task Mount( MountContext context )
	{
		foreach ( var list in new[] { _buildings, _rocks, _zones, _textureFiles } ) list.Clear();
		_chunks.Clear();
		_grounds.Clear();
		_materials.Clear();
		_strengths = null;
		var (read, failed) = ReadArchives();

		foreach ( var texture in _textureFiles )
			context.Add( ResourceType.Texture, $"textures/{BaseName( texture )}", new TextureLoader( texture ) );
		foreach ( var building in _buildings )
		{
			context.Add( ResourceType.Model, $"buildings/{BaseName( building )}", new BuildingLoader( building ) );
			context.Add( ResourceType.Binary, $"buildings/{BaseName( building )}.pieces", new PiecesLoader( building ) );
		}
		foreach ( var rock in _rocks )
			context.Add( ResourceType.Model, $"rocks/{BaseName( rock )}", new BuildingLoader( rock ) );
		int grounds = 0;
		foreach ( var zone in _zones )
		{
			context.Add( ResourceType.Binary, $"zones/{zone}.zone", new ZoneLoader( zone ) );
			if ( !TerrainFile.HasHeights( SizeOf( zone + ".cterrain_pc" ) ) ) continue;
			context.Add( ResourceType.Model, $"zones/{zone}", new GroundLoader( zone ) );
			grounds++;
		}
		context.Add( ResourceType.Text, "zones.txt", new TextLoader( string.Join( '\n', _zones.OrderBy( x => x ) ) ) );

		var counts = $"{_buildings.Count} buildings, {_rocks.Count} rocks, {_zones.Count} zones ({grounds} with ground), {_textureFiles.Count} textures in {read} archives; {failed} archives couldn't be read";
		context.Add( ResourceType.Text, "buildings.txt", new TextLoader( string.Join( '\n', _buildings.OrderBy( x => x ).Prepend( counts ) ) ) );
		Log.Info( counts );

		IsMounted = true;
		return Task.CompletedTask;
	}

	/// <summary>A zone's heights. The last few are kept: its blocks ask for them one by one.</summary>
	public Ground ReadGround( string zone )
	{
		lock ( _grounds )
		{
			int at = _grounds.FindIndex( x => x.Zone == zone );
			if ( at >= 0 ) return _grounds[at].Ground;
		}
		var ground = Ground.Read( zone, ReadFile( zone + ".cterrain_pc" ) );
		lock ( _grounds )
		{
			_grounds.Add( (zone, ground) );
			if ( _grounds.Count > 12 ) _grounds.RemoveAt( 0 );
		}
		return ground;
	}

	readonly List<(string Zone, Ground Ground)> _grounds = new();

	/// <summary>The zone's own picture of its ground's colours, a texel a metre.</summary>
	public Material GroundMaterial( string zone ) => MaterialFor( new Surface { Color = zone + "comb", SpecularPower = 1, Cubed = true } );

	/// <summary>A building's file, read once. The last few are kept: a building's parts ask for it one by one, and its pieces may be read ahead on another thread.</summary>
	public ChunkFile ReadChunk( string file )
	{
		lock ( _chunks )
		{
			int at = _chunks.FindIndex( x => x.File == file );
			if ( at >= 0 ) return _chunks[at].Chunk;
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

	/// <summary>A physical material's strength a square metre of link, by its name hash.</summary>
	public float LinkStrength( uint material )
	{
		_strengths ??= Materials.Strengths( Encoding.UTF8.GetString( ReadFile( "rfg_materials.xtbl" ) ?? Array.Empty<byte>() ) );
		return _strengths.GetValueOrDefault( material, Materials.Default );
	}

	Dictionary<uint, float> _strengths;

	/// <summary>
	/// Guerrilla's colours are dark (most reflect 1 to 10%), as its sun is 1.4 to 7 times brighter than s&amp;box's and its picture is exposed
	/// about 1.5 times over: by how much it all comes out brighter there, in the middle of its districts.
	/// </summary>
	const float Exposure = 4;

	/// <summary>A material as rfg_surface.shader draws it. Materials that look the same are one.</summary>
	public Material MaterialFor( ChunkFile chunk, int number )
	{
		return MaterialFor( Surface.Of( chunk.MaterialOf( number ) ) );
	}

	Material MaterialFor( Surface surface )
	{
		lock ( _materials )
		{
			if ( _materials.TryGetValue( surface.Key, out var known ) && known.IsValid() ) return known;
		}

		var material = Material.Create( $"rfg surface {_materials.Count}", "shaders/rfg_surface.shader" );
		if ( surface.CutOut ) material.SetFeature( "F_ALPHA_TEST", 1 );
		if ( surface.Blended ) material.SetFeature( "F_TRANSLUCENT", 1 );
		if ( surface.TwoSided || surface.Blended ) material.SetFeature( "F_RENDER_BACKFACES", 1 );

		material.Set( "g_tColor", LoadTexture( surface.Color ) ?? Texture.White );
		material.Set( "g_tNormal", LoadTexture( surface.Normal ) ?? FlatNormal );
		material.Set( "g_tSpecular", LoadTexture( surface.Specular ) ?? Texture.Black );
		material.Set( "g_tLayer1", LoadTexture( surface.Layer1 ) ?? Texture.Transparent );
		material.Set( "g_tLayer2", LoadTexture( surface.Layer2 ) ?? Texture.Transparent );
		material.Set( "g_tMask", LoadTexture( surface.Mask ) ?? Texture.White );
		material.Set( "g_flKind", (float)(int)surface.Kind );
		material.Set( "g_vTint", Of( surface.Tint ) );
		material.Set( "g_vTiling", new Vector4( surface.ColorTiling.X, surface.ColorTiling.Y, surface.NormalTiling.X, surface.NormalTiling.Y ) );
		material.Set( "g_vSpecular", new Vector4( surface.SpecularColor.X, surface.SpecularColor.Y, surface.SpecularColor.Z, surface.SpecularPower ) );
		material.Set( "g_vSpecularTiling", new Vector4( surface.SpecularTiling.X, surface.SpecularTiling.Y, surface.SpecularFromAlpha ? 1 : 0, 0 ) );
		material.Set( "g_vLayers", new Vector4( surface.Layer1Amount, surface.Layer2Amount, surface.DecalTiling.X, surface.DecalTiling.Y ) );
		material.Set( "g_vShape", new Vector4( surface.NormalHeight, surface.Overlay, surface.Metalness, surface.SelfIllumination ) );
		material.Set( "g_vExposure", new Vector2( Exposure, surface.Cubed ? 1 : 0 ) );
		material.Set( "g_vMaskSub", Of( surface.MaskSub ) );
		material.Set( "g_vMaskTop", Of( surface.MaskTop ) );
		material.Set( "g_vMaskShift", new Vector2( surface.MaskShift.X, surface.MaskShift.Y ) );
		lock ( _materials ) _materials[surface.Key] = material;
		return material;
	}

	static Vector3 Of( Vec3 v ) => new( v.X, v.Y, v.Z );

	readonly Dictionary<string, Material> _materials = new();

	static Texture FlatNormal => s_flatNormal ??= Texture.Create( 1, 1, ImageFormat.RGBA8888 ).WithData( new byte[] { 128, 128, 255, 255 } ).Finish();
	static Texture s_flatNormal;

	/// <summary>One of Guerrilla's textures by the name a material gives it, or null.</summary>
	public Texture LoadTexture( string name )
	{
		if ( name is null ) return null;
		var path = $"mount://{Ident}/textures/{name.ToLowerInvariant()}.vtex";
		return GetByPath( path ) is null ? null : Texture.Load( path, false );
	}
}
