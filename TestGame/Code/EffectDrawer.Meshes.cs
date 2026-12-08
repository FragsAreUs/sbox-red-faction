using System.Runtime.InteropServices;
using GeoMod;
using Vec3 = System.Numerics.Vector3;
using Quat = System.Numerics.Quaternion;

namespace RfgMountTest;

/// <summary>
/// The effects' meshes (<see cref="EffectLook.Meshes"/>): each frame each one's triangles placed in the world as Guerrilla's
/// vfx_effect::update_render places them (see <see cref="GeoMod.Guerrilla.EffectMesh"/>), at the effect's time over its duration, and drawn
/// into the particles' buffer before them (EffectDrawer.Picture.cs), back to front, with rfg_effect_mesh.shader. Only after the tone mapping:
/// with "rfg_effects_after_tonemap 0" they aren't drawn.
/// </summary>
public sealed partial class EffectDrawer
{
	/// <summary>"rfg_effect_meshes 0" draws no effect's meshes.</summary>
	[ConVar( "rfg_effect_meshes" )] public static bool MeshesSeen { get; set; } = true;

	/// <summary>
	/// Guerrilla's exposure, by which its tone curve (1 - e^(-exposure × colour)) brings an effect mesh's colour into the picture: about 0.6 by
	/// day (EffectDrawer.Picture.cs, <see cref="Glow"/>). Its meshes are drawn into its scene, before that curve; here after s&amp;box's, into the
	/// particles' buffer, so they go through Guerrilla's curve themselves.
	/// </summary>
	[ConVar( "rfg_effect_mesh_exposure" )] public static float MeshExposure { get; set; } = 0.6f;

	/// <summary>
	/// The same at night, while the lamps are on (<see cref="LampsOn"/>; between, the two blended): 3, the most Guerrilla's gives a dark picture
	/// (E = tonemap_lum_range 3 / max(1 + tonemap_lum_offset 10 × (eye_adaption_base + eye_adaption_amount × (L − base)), 0.1), base 0 by night
	/// and L its picture's brightness, about 0 in the dark; game-notes "Exposure and tone mapping"). Ours: Guerrilla's L isn't measured here, so
	/// its exposure isn't followed as it adapts; at 0.6 the lamps' light cones (0.03 × their texture) didn't show at all.
	/// </summary>
	[ConVar( "rfg_effect_mesh_exposure_night" )] public static float MeshNightExposure { get; set; } = 3;

	/// <summary>A vertex as rfg_effect_mesh.shader reads it.</summary>
	[StructLayout( LayoutKind.Sequential )]
	struct MeshVertex
	{
		[VertexLayout.Position] public Vector3 Position;
		/// <summary>The first UV set, the second.</summary>
		[VertexLayout.TexCoord( 0 )] public Vector4 Uvs;
		/// <summary>The third UV set; z: the mesh's opacity key, its Tint_color's w.</summary>
		[VertexLayout.TexCoord( 1 )] public Vector4 Uv3;
		[VertexLayout.TexCoord( 2 )] public Vector4 Normal;
		/// <summary>The effect's tint, its Tint_color's red, green and blue.</summary>
		[VertexLayout.TexCoord( 3 )] public Vector4 Tint;
	}

	readonly List<(float Depth, EffectVisual Visual, EffectLook.MeshLook Mesh)> _meshes = new();
	readonly List<(EffectLook.MeshLook Mesh, int Start, int Count)> _meshBatches = new();
	readonly List<RenderAttributes> _meshAttributes = new();
	MeshVertex[] _meshVertices = new MeshVertex[4096];
	GpuBuffer<MeshVertex> _meshBuffer;
	int _meshBufferSize;
	Material _meshMaterial;
	Texture _white;

	/// <summary>
	/// Whether the lamps are on, from 0 to 1, by the hour: on until 7:30, off from 8:30 to 17:30, on again from 18:30, fading between
	/// (game_time_of_day_render_update RM 0x7DF8C6, from Current_time_of_day and TOD_light_on_off 7.5, 8.5, 17.5, 18.5 RM 0x165EAF0; kept in
	/// Time_of_day_onoff_value and given the shaders as their Time's w, RM 0x7D09F1). The light cones shine by it.
	/// </summary>
	static float LampsOn( float hour ) => hour < 7.5f ? 1 : hour < 8.5f ? 8.5f - hour : hour < 17.5f ? 0 : hour < 18.5f ? hour - 17.5f : 1;

	/// <summary>Notes one's meshes to be drawn this frame.</summary>
	void AddMeshes( EffectVisual visual )
	{
		if ( !MeshesSeen || visual.Look.Meshes.Count == 0 || visual.Opacity <= 0 ) return;
		float depth = (visual.Place.Position - _eye).LengthSquared;
		foreach ( var mesh in visual.Look.Meshes ) _meshes.Add( (depth, visual, mesh) );
	}

	/// <summary>Places the meshes noted, back to front, those of one mesh one after the other together.</summary>
	void PlaceMeshes()
	{
		_meshBatches.Clear();
		if ( _meshes.Count == 0 ) return;
		_meshes.Sort( ( x, y ) => y.Depth.CompareTo( x.Depth ) );
		int count = 0;
		foreach ( var (_, visual, look) in _meshes )
		{
			int start = count;
			count = Place( visual, look, count );
			if ( count == start ) continue;
			if ( _meshBatches.Count > 0 && _meshBatches[^1].Mesh == look ) _meshBatches[^1] = (look, _meshBatches[^1].Start, count - _meshBatches[^1].Start);
			else _meshBatches.Add( (look, start, count - start) );
		}
		_meshes.Clear();
		if ( count == 0 ) return;
		if ( _meshBuffer is null || _meshBufferSize < count )
		{
			_meshBuffer?.Dispose();
			_meshBufferSize = _meshVertices.Length;
			_meshBuffer = new GpuBuffer<MeshVertex>( _meshBufferSize, GpuBuffer.UsageFlags.Vertex );
		}
		_meshBuffer.SetData( new ReadOnlySpan<MeshVertex>( _meshVertices, 0, count ), 0 );
		_meshMaterial ??= Material.Create( "rfg effect mesh", "shaders/rfg_effect_mesh.shader" );
		float lamps = LampsOn( WorldLook.Hour ), exposure = MeshExposure + (MeshNightExposure - MeshExposure) * lamps;
		while ( _meshAttributes.Count < _meshBatches.Count ) _meshAttributes.Add( new RenderAttributes() );
		for ( int n = 0; n < _meshBatches.Count; n++ )
		{
			var look = _meshBatches[n].Mesh;
			var mesh = look.Mesh;
			var a = _meshAttributes[n];
			a.Set( "RfgMeshKind", (float)look.Kind );
			a.Set( "RfgMeshMap", look.Map ?? White() );
			a.Set( "RfgMeshBend", look.Map ?? White() );
			a.Set( "RfgMeshMap2", look.Map2 ?? White() );
			a.Set( "RfgMeshDiffuse", Four( mesh.Constant( "Diffuse_Color", System.Numerics.Vector4.One ) ) );
			a.Set( "RfgMeshDiffuse2", Four( mesh.Constant( "Diffuse_Color2", System.Numerics.Vector4.One ) ) );
			a.Set( "RfgMeshValues", new Vector4( mesh.Constant( "Self_Illumination", System.Numerics.Vector4.One ).X, mesh.Constant( "Diffuse_Scroll_Speed_U", default ).X,
				mesh.Constant( "Diffuse_Scroll_Speed_V", default ).X, mesh.Constant( "Diffuse_Map_Luminosity", System.Numerics.Vector4.One ).X ) );
			a.Set( "RfgMeshMore", new Vector4( mesh.Constant( "Diffuse_Alpha", System.Numerics.Vector4.One ).X, lamps, mesh.Added ? 1 : 0, exposure ) );
			a.Set( "RfgParticleBrightness", Brightness );
		}
	}

	static Vector4 Four( System.Numerics.Vector4 v ) => new( v.X, v.Y, v.Z, v.W );

	/// <summary>One effect's mesh at its time, from <paramref name="count"/> in the vertices; returns where they end.</summary>
	int Place( EffectVisual visual, EffectLook.MeshLook look, int count )
	{
		var mesh = look.Mesh;
		var simulation = visual.Simulation;
		float t = simulation.Duration > 0 ? Math.Clamp( simulation.Time / simulation.Duration, 0, 1 ) : 0;
		float opacity = mesh.Opacity( t ) * visual.Opacity;
		// The turn key as Guerrilla's quaternion::extract_matrix makes it: the conjugate of System.Numerics' (a force field's -90° about x
		// stands its sheet up from the ground, not down into it)
		var turn = Quat.Conjugate( mesh.Turn( t ) );
		Vec3 at = mesh.Place( t ), scale = mesh.Scale( t );
		Vec3 right = Vec3.Transform( Vec3.UnitX, turn ), up = Vec3.Transform( Vec3.UnitY, turn ), forward = Vec3.Transform( Vec3.UnitZ, turn );
		if ( mesh.Faces || mesh.IsRod )
		{
			// The eye in the effect's own metres and axes
			var eye = FromWorld( visual.Place.Rotation.Inverse * (_eye - visual.Place.Position) ) / M;
			var toEye = eye - at;
			if ( toEye.LengthSquared() > 1e-8f )
			{
				toEye = Vec3.Normalize( toEye );
				if ( mesh.Faces )
				{
					var side = Vec3.Cross( up, toEye );
					if ( side.LengthSquared() > 1e-8f )
					{
						forward = toEye;
						right = Vec3.Normalize( side );
						up = Vec3.Cross( forward, right );
					}
				}
				else if ( MathF.Abs( Vec3.Dot( toEye, up ) ) < 0.9999f )
				{
					right = Vec3.Normalize( Vec3.Cross( up, toEye ) );
					forward = Vec3.Cross( right, up );
				}
			}
		}

		var triangles = mesh.Triangles;
		if ( count + triangles.Length > _meshVertices.Length ) Array.Resize( ref _meshVertices, Math.Max( _meshVertices.Length * 2, count + triangles.Length ) );
		var place = visual.Place;
		var tint = new Vector4( visual.Tint.x, visual.Tint.y, visual.Tint.z, 0 );
		var uvs = mesh.Uvs;
		foreach ( int v in triangles )
		{
			var p = mesh.Positions[v];
			var n = mesh.Normals[v];
			var local = at + right * (p.X * scale.X) + up * (p.Y * scale.Y) + forward * (p.Z * scale.Z);
			var normal = right * n.X + up * n.Y + forward * n.Z;
			_meshVertices[count++] = new MeshVertex
			{
				Position = World( place, local ),
				Uvs = new Vector4( uvs[0][v].X, uvs[0][v].Y, uvs[1][v].X, uvs[1][v].Y ),
				Uv3 = new Vector4( uvs[2][v].X, uvs[2][v].Y, opacity, 0 ),
				Normal = new Vector4( WorldWay( place, normal ), 0 ),
				Tint = tint,
			};
		}
		return count;
	}

	/// <summary>A white texture, for a mesh whose own isn't found.</summary>
	Texture White() => _white.IsValid() ? _white : _white = Texture.Create( 1, 1, ImageFormat.RGBA8888 ).WithData( new byte[] { 255, 255, 255, 255 } ).Finish();

	/// <summary>Draws this frame's meshes into the particles' buffer, which is bound.</summary>
	void DrawMeshes()
	{
		if ( _meshBuffer is null ) return;
		for ( int n = 0; n < _meshBatches.Count; n++ )
		{
			var (_, start, count) = _meshBatches[n];
			_late.Draw( _meshBuffer, _meshMaterial, start, count, _meshAttributes[n], Graphics.PrimitiveType.Triangles );
		}
	}

	void RemoveMeshes()
	{
		_meshBuffer?.Dispose();
		_meshBuffer = null;
		_meshBufferSize = 0;
		_meshBatches.Clear();
		_meshes.Clear();
	}
}
