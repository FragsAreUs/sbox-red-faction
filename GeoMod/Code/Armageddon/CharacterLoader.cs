using GeoMod.Formats;
using System.Text.RegularExpressions;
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
	/// <summary>The game's clips run at 60 frames a second; every second one is kept.</summary>
	const int Skip = 2;

	readonly string _name;
	readonly List<int> _parts;
	readonly List<CharacterTable.Clothing> _clothes;

	/// <param name="name">The character's mesh.</param>
	/// <param name="parts">The parts of it that are shown.</param>
	/// <param name="clothes">What it wears.</param>
	public CharacterLoader( string name, List<int> parts, List<CharacterTable.Clothing> clothes )
	{
		_name = name;
		_parts = parts;
		_clothes = clothes;
	}

	protected override object Load()
	{
		var rig = new Rig( Host.ReadFile( Host.RigOf( _name ) ) );
		var file = new CharacterFile( Host.ReadFile( _name + ".ccmesh_pc" ), Host.ReadFile( _name + ".gcmesh_pc" ), rig );

		var bones = new List<RigBone>( rig.Bones );
		var worn = new List<Worn>();
		foreach ( var item in _clothes )
			if ( Host.HasFile( item.Mesh + ".ccmesh_pc" ) && Host.HasFile( item.Rig + ".rig_pc" ) ) worn.Add( PutOn( item, bones, rig.Bones.Count ) );

		var builder = Model.Builder.WithName( Path );
		var names = new List<string>();
		foreach ( var bone in bones )
		{
			// Two bones may not share a name
			var own = bone.Name;
			for ( int n = 2; names.Contains( own ); n++ ) own = $"{bone.Name}_{n}";
			names.Add( own );
			// s&box's documentation says from its parent, but its skin is made from where the bone is in the model
			builder.AddBone( own, Units.Point( bone.Position ), Rotation.Identity, bone.Parent < 0 ? null : names[bone.Parent] );
		}

		foreach ( var shown in file.Parts.Where( x => _parts.Contains( x.Part ) ) )
			foreach ( var part in file.Submeshes[shown.Submesh] )
				AddPart( builder, _name, file, WithoutClothes( file, part, worn ) );
		foreach ( var item in worn )
			foreach ( var shown in item.File.Parts )
				foreach ( var part in item.File.Submeshes[shown.Submesh] )
					AddPart( builder, item.Mesh, item.File, part, item );

		var cloths = worn.Select( x => Swinging( x, rig, names ) ).Where( x => x is not null ).ToArray();
		if ( cloths.Length > 0 ) builder.WithData( cloths );

		AddClips( builder, rig, bones );
		return builder.Create();
	}

	static (int, int, int) Cell( Vec3 at ) => ((int)MathF.Floor( at.X * 1000 ), (int)MathF.Floor( at.Y * 1000 ), (int)MathF.Floor( at.Z * 1000 ));

	/// <summary>Some bodies have what they wear in them too, stiff: those triangles are left out.</summary>
	static CharacterFile.Part WithoutClothes( CharacterFile file, CharacterFile.Part part, List<Worn> worn )
	{
		if ( worn.Count == 0 ) return part;
		bool Within( int v ) => worn.Any( x => x.Near.Contains( Cell( file.Positions[v] ) ) );
		var left = new List<int>( part.Triangles.Count );
		for ( int i = 0; i + 2 < part.Triangles.Count; i += 3 )
		{
			int a = part.Triangles[i], b = part.Triangles[i + 1], c = part.Triangles[i + 2];
			if ( !(Within( a ) && Within( b ) && Within( c )) ) left.AddRange( new[] { a, b, c } );
		}
		return part with { Triangles = left };
	}

	/// <summary>
	/// A piece of clothing on its wearer.
	/// </summary>
	/// <param name="Bones">Which of the wearer's bones each of its own is.</param>
	/// <param name="Has">Which of its own the wearer has: those its mesh doesn't use aren't added.</param>
	/// <param name="Moved">How far each moves to be there.</param>
	/// <param name="Near">The millimetres of space its vertices are in or next to.</param>
	sealed record Worn( string Mesh, CharacterFile File, Rig Own, byte[] Bones, bool[] Has, Vec3[] Moved, HashSet<(int, int, int)> Near );

	/// <summary>
	/// Clothes are modelled on a skeleton of their own. The bones it shares with the wearer's by name become the wearer's; the rest, that only the
	/// cloth has, are added to the wearer's, hanging where they hang in its own.
	/// </summary>
	/// <param name="body">How many of the bones are the body's own.</param>
	Worn PutOn( CharacterTable.Clothing item, List<RigBone> bones, int body )
	{
		var own = new Rig( Host.ReadFile( item.Rig + ".rig_pc" ) );
		var file = new CharacterFile( Host.ReadFile( item.Mesh + ".ccmesh_pc" ), Host.ReadFile( item.Mesh + ".gcmesh_pc" ), own );

		var used = new bool[own.Bones.Count];
		for ( int i = 0; i < file.Bones.Length; i++ )
			if ( file.Weights[i] > 0 )
				for ( int b = file.Bones[i]; b >= 0 && !used[b]; b = own.Bones[b].Parent ) used[b] = true;

		var to = new byte[own.Bones.Count];
		var moved = new Vec3[own.Bones.Count];
		for ( int b = 0; b < own.Bones.Count; b++ )
		{
			var bone = own.Bones[b];
			int at = bones.FindIndex( 0, body, x => x.Name == bone.Name );
			if ( at >= 0 )
			{
				moved[b] = bones[at].Position - bone.Position;
				used[b] = true;
			}
			else
			{
				if ( bone.Parent >= 0 ) moved[b] = moved[bone.Parent];
				if ( !used[b] ) continue;
				at = bones.Count;
				bones.Add( bone with { Parent = bone.Parent < 0 ? 0 : to[bone.Parent], Position = bone.Position + moved[b] } );
			}
			to[b] = (byte)at;
		}

		var near = new HashSet<(int, int, int)>();
		foreach ( var (x, y, z) in file.Positions.Select( Cell ) )
			for ( int i = 0; i < 27; i++ ) near.Add( (x + i % 3 - 1, y + i / 3 % 3 - 1, z + i / 9 - 1) );
		return new Worn( item.Mesh, file, own, to, used, moved, near );
	}

	/// <summary>How a piece of clothing swings, on its wearer's bones. Null if the game doesn't move it.</summary>
	ClothData Swinging( Worn worn, Rig body, List<string> names )
	{
		if ( Host.ReadFile( worn.Mesh + ".sim_pc" ) is not { } bytes ) return null;
		ClothFile file;
		try
		{
			file = new ClothFile( bytes );
		}
		catch ( Exception e )
		{
			Log.Warning( $"{worn.Mesh}.sim_pc: {e.Message}" );
			return null;
		}

		var data = ClothData.Make( worn.Mesh, file, worn.Own, worn.Bones, worn.Has, worn.Moved, body, names );
		if ( data is null ) Log.Warning( $"{worn.Mesh}.sim_pc: it is for another skeleton" );
		return data;
	}

	void AddPart( ModelBuilder builder, string meshName, CharacterFile file, CharacterFile.Part part, Worn worn = null )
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
				var position = file.Positions[v];
				if ( worn is not null )
					for ( int k = 0; k < 4; k++ ) position += worn.Moved[file.Bones[v * 4 + k]] * (file.Weights[v * 4 + k] / 255f);
				byte Bone( int k ) => worn is null ? file.Bones[v * 4 + k] : worn.Bones[file.Bones[v * 4 + k]];
				vertices.Add( new CharacterVertex
				{
					Position = Units.Point( position ),
					Normal = Units.Direction( file.Normals[v] ),
					Tangent = new Vector4( along.x, along.y, along.z, -file.TangentSigns[v] ),
					Uv0 = new Vector2( file.Uvs[v].X, file.Uvs[v].Y ),
					Bones = new Color32( Bone( 0 ), Bone( 1 ), Bone( 2 ), Bone( 3 ) ),
					Weights = new Color32( file.Weights[v * 4], file.Weights[v * 4 + 1], file.Weights[v * 4 + 2], file.Weights[v * 4 + 3] ),
				} );
			}
			indices.Add( to );
		}
		var mesh = new Mesh( MaterialFor( meshName, part.Material, from ) );
		mesh.CreateVertexBuffer<CharacterVertex>( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
		builder.AddMesh( mesh );
	}

	Material MaterialFor( string meshName, int number, CharacterFile.Material from )
	{
		var material = Material.Create( $"{Path} {meshName} {number}", "shaders/rfg_surface.shader" );
		if ( (from.Flags & 3) == 2 ) material.SetFeature( "F_ALPHA_TEST", 1 );
		if ( (from.Flags & 3) == 1 ) material.SetFeature( "F_TRANSLUCENT", 1 );
		var tint = from.Constant( "Diffuse_Color", Vec3.One );
		var shine = from.Constant( "Specular_Color", Vec3.One );
		material.Set( "g_tColor", Host.LoadTexture( meshName, from.Texture( "Diffuse_Map" ) ) ?? Texture.White );
		material.Set( "g_tNormal", Host.LoadTexture( meshName, from.Texture( "Normal_Map" ) ) ?? FlatNormal );
		material.Set( "g_tSpecular", Host.LoadTexture( meshName, from.Texture( "Specular_Map" ) ) ?? Texture.Black );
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

	void AddClips( ModelBuilder builder, Rig rig, List<RigBone> bones )
	{
		var files = new Dictionary<string, Animation>();
		int[] others = null;
		foreach ( var clip in Host.ClipsOf( _name ) )
		{
			if ( ReadClip( clip.File, rig, files ) is not { } moving ) continue;
			var tracks = TracksOf( moving, bones.Count );
			var mirror = clip.Mirrored ? others ??= bones.Select( x => OtherSide( x.Name, bones ) ).ToArray() : null;
			var under = ReadClip( clip.Under, rig, files ) is { } standing ? TracksOf( standing, bones.Count ) : tracks;
			var animation = builder.AddAnimation( clip.Name, Animation.FramesPerSecond / Skip ).WithLooping( clip.Loops );
			for ( int frame = 0; frame <= moving.Frames; frame += Skip )
			{
				var pose = new List<Transform>( bones.Count );
				for ( int b = 0; b < bones.Count; b++ )
				{
					var (at, turn) = Moved( under[b], 0 );
					if ( tracks[mirror?[b] ?? b] is { } track )
					{
						float weight = track.WeightAt( frame );
						var (to, turned) = Moved( track, frame );
						if ( mirror is not null ) (to, turned) = (new Vec3( -to.X, to.Y, to.Z ), new Quat( turned.X, -turned.Y, -turned.Z, turned.W ));
						at = weight < 1 ? Vec3.Lerp( at, to, weight ) : to;
						turn = weight < 1 ? Quat.Slerp( turn, turned, weight ) : turned;
					}
					pose.Add( new Transform( Units.Point( bones[b].Offset + at ), Units.Turn( turn ) ) );
				}
				animation.AddFrame( pose );
			}
		}
	}

	/// <summary>The bone on the other side, by its name (L-hand's is R-hand): itself if it has none.</summary>
	static int OtherSide( string name, List<RigBone> bones )
	{
		var other = s_side.Replace( name, x => s_sides[x.Value], 1 ).Replace( '_', '-' );
		int at = bones.FindIndex( x => x.Name.Replace( '_', '-' ) == other );
		return at >= 0 ? at : bones.FindIndex( x => x.Name == name );
	}

	static readonly Regex s_side = new( "(?<![A-Za-z])(Left|Right|left|right|L|R|l|r)(?![a-z])" );
	static readonly Dictionary<string, string> s_sides = new()
	{
		["Left"] = "Right",
		["Right"] = "Left",
		["left"] = "right",
		["right"] = "left",
		["L"] = "R",
		["R"] = "L",
		["l"] = "r",
		["r"] = "l",
	};

	static (Vec3 At, Quat Turn) Moved( Animation.Track track, float frame ) =>
		track is null ? (Vec3.Zero, Quat.Identity) : (track.PositionAt( frame ), track.RotationAt( frame ));

	static Animation.Track[] TracksOf( Animation clip, int bones )
	{
		var tracks = new Animation.Track[bones];
		foreach ( var track in clip.Tracks )
			if ( track.Bone < bones ) tracks[track.Bone] = track;
		return tracks;
	}

	/// <summary>An animation, or null if it can't be read or is for another skeleton.</summary>
	Animation ReadClip( string file, Rig rig, Dictionary<string, Animation> files )
	{
		if ( files.TryGetValue( file, out var clip ) ) return clip;
		try
		{
			clip = new Animation( Host.ReadFile( file ) );
			if ( clip.SkeletonBones != rig.Bones.Count || clip.Frames < 2 ) clip = null;
		}
		catch ( Exception e )
		{
			Log.Warning( $"{file}: {e.Message}" );
		}
		return files[file] = clip;
	}

	static Texture FlatNormal => s_flatNormal ??= Texture.Create( 1, 1, ImageFormat.RGBA8888 ).WithData( new byte[] { 128, 128, 255, 255 } ).Finish();
	static Texture s_flatNormal;
}
