using GeoMod.Formats;
using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Armageddon;

/// <summary>A vertex moved by bones, as rfg_surface.shader reads it.</summary>
public struct CharacterVertex
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.TexCoord( 0 )] public Vector2 Uv0;
	[VertexLayout.TexCoord( 1 )] public Vector2 Uv1;
	[VertexLayout.TexCoord( 4 )] public Vector2 Uv2;
	[VertexLayout.BlendIndices] public Color32 Bones;
	[VertexLayout.BlendWeight] public Color32 Weights;
}

/// <summary>A character as a model with its skeleton, and animations made for it.</summary>
public class CharacterLoader : ResourceLoader<ArmageddonMount>
{
	/// <summary>
	/// Which animations a character gets, by how their names start, and which of its submeshes it shows: the rest are its
	/// variants' and the gore. Characters not here get no animations and show everything but gore.
	/// </summary>
	static readonly Dictionary<string, (string[] Clips, int Submeshes)> Known = new()
	{
		["ch_leg_ass_grunt"] = (new[] { "grnt_b_std", "grnt_b_rn_frwd", "grnt_b_rn_lft", "grnt_b_rn_rght", "grnt_b_walk_back", "grnt_dflt_dth_frwrd", "grnt_dflt_dth_hd_bck" }, 2),
		["ch_leg_ass_creeper"] = (new[] { "crpr_dflt_stnd_idl", "crpr_dflt_rn", "crpr_dflt_walk", "crpr_dflt_wlk", "crpr_dflt_dth_plvs_frwrd" }, 2),
	};

	const int MostClips = 24;
	/// <summary>The game's clips run at 60 frames a second; every second one is kept.</summary>
	const int Skip = 2;

	readonly string _name;

	public CharacterLoader( string name ) => _name = name;

	protected override object Load()
	{
		var rig = new Rig( Host.ReadFile( _name + ".rig_pc" ) );
		var file = new CharacterFile( Host.ReadFile( _name + ".ccmesh_pc" ), Host.ReadFile( _name + ".gcmesh_pc" ), rig );
		bool known = Known.TryGetValue( _name, out var settings );

		var builder = Model.Builder.WithName( Path );
		var names = new List<string>();
		foreach ( var bone in rig.Bones )
		{
			// Two bones may not share a name
			var own = bone.Name;
			for ( int n = 2; names.Contains( own ); n++ ) own = $"{bone.Name}_{n}";
			names.Add( own );
			// s&box's documentation says from its parent, but its skin is made from where the bone is in the model
			builder.AddBone( own, Units.Point( bone.Position ), Rotation.Identity, bone.Parent < 0 ? null : names[bone.Parent] );
		}

		int shown = file.Submeshes.Count / file.DetailLevels;
		if ( known ) shown = Math.Min( shown, settings.Submeshes );
		for ( int s = 0; s < Math.Max( 1, shown ) && s < file.Submeshes.Count; s++ )
			foreach ( var part in file.Submeshes[s] )
				AddPart( builder, file, part );

		if ( known ) AddClips( builder, rig, settings.Clips );
		return builder.Create();
	}

	void AddPart( ModelBuilder builder, CharacterFile file, CharacterFile.Part part )
	{
		var from = part.Material < file.Materials.Count ? file.Materials[part.Material] : new CharacterFile.Material();
		if ( part.Triangles.Count == 0 || from.Texture( "Diffuse_Map" )?.StartsWith( "ch_com_gore", StringComparison.OrdinalIgnoreCase ) == true ) return;

		var vertices = new List<CharacterVertex>();
		var indices = new List<int>();
		var numbers = new Dictionary<int, int>();
		foreach ( int v in part.Triangles )
		{
			if ( !numbers.TryGetValue( v, out int to ) )
			{
				numbers[v] = to = vertices.Count;
				var along = Units.Direction( file.Tangents[v] );
				vertices.Add( new CharacterVertex
				{
					Position = Units.Point( file.Positions[v] ),
					Normal = Units.Direction( file.Normals[v] ),
					Tangent = new Vector4( along.x, along.y, along.z, -file.TangentSigns[v] ),
					Uv0 = new Vector2( file.Uvs[v].X, file.Uvs[v].Y ),
					Bones = new Color32( file.Bones[v * 4], file.Bones[v * 4 + 1], file.Bones[v * 4 + 2], file.Bones[v * 4 + 3] ),
					Weights = new Color32( file.Weights[v * 4], file.Weights[v * 4 + 1], file.Weights[v * 4 + 2], file.Weights[v * 4 + 3] ),
				} );
			}
			indices.Add( to );
		}
		var mesh = new Mesh( MaterialFor( part.Material, from ) );
		mesh.CreateVertexBuffer<CharacterVertex>( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
		builder.AddMesh( mesh );
	}

	Material MaterialFor( int number, CharacterFile.Material from )
	{
		var material = Material.Create( $"{Path} {number}", "shaders/rfg_surface.shader" );
		if ( (from.Flags & 3) == 2 ) material.SetFeature( "F_ALPHA_TEST", 1 );
		if ( (from.Flags & 3) == 1 ) material.SetFeature( "F_TRANSLUCENT", 1 );
		var tint = from.Constant( "Diffuse_Color", Vec3.One );
		var shine = from.Constant( "Specular_Color", Vec3.One );
		material.Set( "g_tColor", Host.LoadTexture( _name, from.Texture( "Diffuse_Map" ) ) ?? Texture.White );
		material.Set( "g_tNormal", Host.LoadTexture( _name, from.Texture( "Normal_Map" ) ) ?? FlatNormal );
		material.Set( "g_tSpecular", Host.LoadTexture( _name, from.Texture( "Specular_Map" ) ) ?? Texture.Black );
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

	void AddClips( ModelBuilder builder, Rig rig, string[] starts )
	{
		var files = new List<string>();
		foreach ( var start in starts )
			foreach ( var clip in Host.FilesNamed( start, ".anim_pc" ) )
				if ( !files.Contains( clip ) ) files.Add( clip );

		int clips = 0;
		foreach ( var file in files )
		{
			Animation clip;
			try
			{
				clip = new Animation( Host.ReadFile( file ) );
			}
			catch ( Exception e )
			{
				Log.Warning( $"{file}: {e.Message}" );
				continue;
			}
			if ( clip.SkeletonBones != rig.Bones.Count || clip.Frames < 2 || clips >= MostClips ) continue;
			clips++;

			var tracks = new Animation.Track[rig.Bones.Count];
			foreach ( var track in clip.Tracks )
				if ( track.Bone < tracks.Length ) tracks[track.Bone] = track;
			var animation = builder.AddAnimation( file.Substring( 0, file.LastIndexOf( '.' ) ), Animation.FramesPerSecond / Skip ).WithLooping( !file.Contains( "_dth_" ) );
			for ( int frame = 0; frame <= clip.Frames; frame += Skip )
			{
				var pose = new List<Transform>( rig.Bones.Count );
				for ( int b = 0; b < rig.Bones.Count; b++ )
					pose.Add( new Transform( Units.Point( rig.Bones[b].Offset + (tracks[b]?.PositionAt( frame ) ?? Vec3.Zero) ), Units.Turn( tracks[b]?.RotationAt( frame ) ?? Quat.Identity ) ) );
				animation.AddFrame( pose );
			}
		}
	}

	static Texture FlatNormal => s_flatNormal ??= Texture.Create( 1, 1, ImageFormat.RGBA8888 ).WithData( new byte[] { 128, 128, 255, 255 } ).Finish();
	static Texture s_flatNormal;
}
