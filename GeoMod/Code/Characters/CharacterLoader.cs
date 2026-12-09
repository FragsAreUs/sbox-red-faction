using GeoMod.Formats;
using GeoMod.Guerrilla;
using System.Text.RegularExpressions;
using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Characters;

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

/// <summary>A cape or the like: a mesh of its own, whose skeleton shares some bones with its wearer's.</summary>
public sealed record Garment( string Mesh, string Rig );

/// <summary>A cap or the like: a mesh that doesn't bend.</summary>
/// <param name="Place">Where on the wearer: one of its skeleton's tags, or its bones.</param>
/// <param name="Tag">The place on the mesh that goes there.</param>
public sealed record RigidProp( string Mesh, string Place, string Tag );

/// <summary>A head that isn't in the body's mesh.</summary>
/// <param name="Mesh">The mesh the characters' heads are made from.</param>
/// <param name="Name">What its face, materials and skeleton are called.</param>
public sealed record Head( string Mesh, string Name );

/// <summary>What a character is made of.</summary>
/// <param name="Mesh">Its body.</param>
/// <param name="Rig">Its skeleton.</param>
/// <param name="Sets">Its animation sets: the first that has any clips is used.</param>
public sealed record Character( string Mesh, string Rig, List<string> Sets )
{
	/// <summary>The parts of the body shown; null: all.</summary>
	public List<int> Parts { get; init; }
	public List<Garment> Clothes { get; init; } = new();
	public List<RigidProp> Props { get; init; } = new();
	public Head Head { get; init; }
	/// <summary>How much bigger it is than its mesh.</summary>
	public float Scale { get; init; } = 1;
	/// <summary>Whether its body has what it wears in it too, stiff: those triangles are left out.</summary>
	public bool ClothesInBody { get; init; }
}

/// <summary>
/// A character as a model with its skeleton, and animations made for it. For game code that blends them itself there are below it what its animations
/// are (&lt;kind of weapon&gt;.set, or &lt;set&gt;.&lt;kind of weapon&gt;.set for another set than its own such as a vehicle's, see AnimationSets.Listing),
/// each clip's data (&lt;clip&gt;.clip, or &lt;clip&gt;.mirror.clip, see ClipData) and the places on it for things to be at (tags.txt, see TagsLoader).
/// </summary>
public class CharacterLoader : ResourceLoader<CharacterMount>, IMadeAhead
{
	/// <summary>The games' clips run at 60 frames a second; every second one is kept.</summary>
	const int Skip = 2;

	readonly Character _character;

	public CharacterLoader( Character character ) => _character = character;

	Vector3 Point( Vec3 at ) => Units.Point( at * _character.Scale );

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Text;
		if ( name == TagsLoader.FileName ) return new TagsLoader( this );
		var parts = name.Split( '.' );
		if ( parts.Length == 2 && parts[1] == "set" ) return new SetLoader( _character.Sets, parts[0] );
		if ( parts.Length == 3 && parts[2] == "set" ) return new SetLoader( new() { parts[0] + ".xtbl" }, parts[1] );
		type = ResourceType.Binary;
		bool mirrored = parts.Length == 3 && parts[1] == "mirror";
		return parts[^1] == "clip" && (parts.Length == 2 || mirrored) ? new ClipLoader( this, parts[0], mirrored ) : null;
	}

	/// <summary>The skeleton and what hangs on it, once.</summary>
	List<RigBone> _skeleton;

	/// <summary>A clip's data for the model's skeleton, or null.</summary>
	public byte[] ReadClipData( string name, bool mirrored )
	{
		var rig = new Rig( Host.ReadFile( _character.Rig + ".rig_pc" ) );
		if ( _skeleton is null )
		{
			var bones = new List<RigBone>( rig.Bones );
			Wear( bones, rig.Bones.Count );
			_skeleton = bones;
		}
		if ( ReadClip( name + ".anim_pc", rig, new() ) is not { } clip ) return null;
		var mirror = mirrored ? _skeleton.Select( x => OtherSide( x.Name, _skeleton ) ).ToArray() : null;
		return ClipData.Write( clip, TracksOf( clip, rig, _skeleton.Count ), _skeleton, mirror, Skip, Point );
	}

	public virtual string ReadTags() => TagsLoader.Write( new Rig( Host.ReadFile( _character.Rig + ".rig_pc" ) ), _character.Scale );

	/// <summary>On the main thread, as its materials can only be made there: the editor makes its thumbnails on other threads.</summary>
	protected override async Task<object> LoadAsync()
	{
		await GameTask.MainThread();
		return Load();
	}

	protected override object Load()
	{
		var rig = new Rig( Host.ReadFile( _character.Rig + ".rig_pc" ) );
		var bodyFile = _character.Mesh + ".ccmesh_pc";
		var file = new CharacterFile( Host.ReadFile( bodyFile ), Host.ReadFile( _character.Mesh + ".gcmesh_pc" ), rig );

		var bones = new List<RigBone>( rig.Bones );
		var worn = Wear( bones, rig.Bones.Count );

		var builder = Model.Builder.WithName( Path );
		var names = new List<string>();
		foreach ( var bone in bones )
		{
			// Two bones may not share a name
			var own = bone.Name;
			for ( int n = 2; names.Contains( own ); n++ ) own = $"{bone.Name}_{n}";
			names.Add( own );
			// s&box's documentation says from its parent, but its skin is made from where the bone is in the model
			builder.AddBone( own, Point( bone.Position ), Rotation.Identity, bone.Parent < 0 ? null : names[bone.Parent] );
		}
		Ragdoll.Add( builder, bones, names, Point, _character.Scale );

		// What it is drawn of: its body, what it wears, its head and its props, each with its detail levels
		var drawn = new List<Drawn> { new( bodyFile, file, null, true ) };
		drawn.AddRange( worn.Select( item => new Drawn( item.Mesh + ".ccmesh_pc", item.File, item, false ) ) );
		if ( _character.Head is { } head && Host.HasFile( head.Mesh + ".ccmesh_pc" ) ) drawn.Add( Head( head, bones, rig.Bones.Count ) );
		foreach ( var prop in _character.Props )
			if ( Host.HasFile( prop.Mesh + ".csmesh_pc" ) && Prop( prop, rig ) is { } held ) drawn.Add( held );
		AddLevels( builder, drawn, worn );

		var cloths = worn.Select( x => Swinging( x, rig, names ) ).Prepend( Host.SharedBones > 0 ? SwingingBody( file, rig, names ) : null ).Where( x => x is not null ).ToArray();
		if ( cloths.Length > 0 ) builder.WithData( cloths );

		foreach ( var clip in s_clips.TryRemove( Path, out var ahead ) ? ahead : Clips( rig, bones ) )
		{
			var animation = builder.AddAnimation( clip.Name, Animation.FramesPerSecond / Skip ).WithLooping( clip.Loops );
			foreach ( var pose in clip.Frames ) animation.AddFrame( pose );
		}
		return builder.Create();
	}

	/// <summary>A clip's poses, worked out on any thread.</summary>
	sealed record Clip( string Name, bool Loops, List<List<Transform>> Frames );

	static readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<Clip>> s_clips = new();

	/// <summary>
	/// Works out its clips' poses, on any thread, for its model to take when it is made. Ours: they took most of the time a character took to
	/// make on the main thread (39 of 54 ms for numah_dust).
	/// </summary>
	public void MakeAhead()
	{
		var rig = new Rig( Host.ReadFile( _character.Rig + ".rig_pc" ) );
		var bones = new List<RigBone>( rig.Bones );
		Wear( bones, rig.Bones.Count );
		s_clips[Path] = Clips( rig, bones );
	}

	/// <summary>What it wears, whose bones are added to its own.</summary>
	List<Worn> Wear( List<RigBone> bones, int body )
	{
		var worn = new List<Worn>();
		foreach ( var item in _character.Clothes )
			if ( Host.HasFile( item.Mesh + ".ccmesh_pc" ) && Host.HasFile( item.Rig + ".rig_pc" ) ) worn.Add( PutOn( item, bones, body ) );
		return worn;
	}

	static (int, int, int) Cell( Vec3 at ) => ((int)MathF.Floor( at.X * 1000 ), (int)MathF.Floor( at.Y * 1000 ), (int)MathF.Floor( at.Z * 1000 ));

	/// <summary>The triangles of a body that aren't what it wears.</summary>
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
	protected sealed record Worn( string Mesh, CharacterFile File, Rig Own, byte[] Bones, bool[] Has, Vec3[] Moved, HashSet<(int, int, int)> Near );

	/// <summary>
	/// Clothes are modelled on a skeleton of their own. The bones it shares with the wearer's by name become the wearer's; the rest, that only the
	/// cloth has, are added to the wearer's, hanging where they hang in its own.
	/// </summary>
	/// <param name="body">How many of the bones are the body's own.</param>
	Worn PutOn( Garment item, List<RigBone> bones, int body )
	{
		var own = new Rig( Host.ReadFile( item.Rig + ".rig_pc" ) );
		return PutOn( item.Mesh, own, new CharacterFile( Host.ReadFile( item.Mesh + ".ccmesh_pc" ), Host.ReadFile( item.Mesh + ".gcmesh_pc" ), own ), bones, body );
	}

	static Worn PutOn( string mesh, Rig own, CharacterFile file, List<RigBone> bones, int body )
	{
		var used = new bool[own.Bones.Count];
		for ( int i = 0; i < file.Bones.Length; i++ )
			if ( file.Weights[i] > 0 )
				for ( int b = file.Bones[i]; b >= 0 && !used[b]; b = own.Bones[b].Parent ) used[b] = true;

		var to = new byte[own.Bones.Count];
		var moved = new Vec3[own.Bones.Count];
		for ( int b = 0; b < own.Bones.Count; b++ )
		{
			var bone = own.Bones[b];
			int at = bones.FindIndex( 0, body, x => x.Name.Equals( bone.Name, StringComparison.OrdinalIgnoreCase ) );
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
		return new Worn( mesh, file, own, to, used, moved, near );
	}

	/// <summary>A body's own bones may swing too: coats and shirts that are in its mesh.</summary>
	ClothData SwingingBody( CharacterFile file, Rig rig, List<string> names )
	{
		var numbers = new byte[rig.Bones.Count];
		for ( int i = 0; i < numbers.Length; i++ ) numbers[i] = (byte)i;
		return Swinging( new Worn( _character.Mesh, file, rig, numbers, numbers.Select( x => true ).ToArray(), new Vec3[numbers.Length], null ), rig, names );
	}

	/// <summary>A mesh file a character is drawn of.</summary>
	/// <param name="Textures">The file whose container has its textures.</param>
	/// <param name="Worn">How it is put on the wearer's bones; null for the body and props.</param>
	/// <param name="Body">Whether it is the character's own body.</param>
	sealed record Drawn( string Textures, CharacterFile File, Worn Worn, bool Body );

	/// <summary>
	/// Guerrilla's detail levels as the model's LODs: each level of each file (a file with fewer keeps its last, as character_instance::update_render
	/// clamps the level to the file's, RM 0x80BD34). s&amp;box never switches them by itself: the game picks the level (Guerrilla's rule is the
	/// apparent distance, human::update_render RM 0xA9BFC0), so a model nothing picks for draws as it did with one level.
	/// Each level has meshes of its own: s&amp;box draws a mesh added to more than one LOD unskinned, where it is at rest. A file of one level (157
	/// of Re-Mars-tered's 158 .csmesh_pc, the hair, caps and masks people wear; 22 of its 255 .ccmesh_pc, Mason's body and coat among them) is in
	/// all three.
	/// </summary>
	void AddLevels( ModelBuilder builder, List<Drawn> drawn, List<Worn> worn )
	{
		int lods = Host.IsGuerrilla ? Math.Min( MostLevels, drawn.Max( x => x.File.Levels.Count ) ) : 1;
		for ( int lod = 0; lod < lods; lod++ )
		{
			foreach ( var each in drawn )
				foreach ( int submesh in Shown( each, lod ) )
					foreach ( var part in each.File.Submeshes[submesh] )
						if ( MakePart( each.Textures, each.File, each.Body && _character.ClothesInBody ? WithoutClothes( each.File, part, worn ) : part, each.Worn ) is { } mesh )
							builder.AddMesh( mesh, lod );
			if ( lod > 0 ) builder.WithLodDistance( lod, NeverSwitches );
		}
	}

	/// <summary>The detail levels a character with any is given: Guerrilla's .ccmesh_pc have 1 or 3.</summary>
	public const int MostLevels = 3;

	/// <summary>A switch distance s&amp;box's own LOD choice never reaches, so only the game picks a level (SceneObject.LodOverride).</summary>
	const float NeverSwitches = 1e9f;

	/// <summary>A file's submeshes drawn at a level: the body's only the parts the character shows.</summary>
	IEnumerable<int> Shown( Drawn each, int lod )
	{
		bool Keep( int part ) => !each.Body || (_character.Parts?.Contains( part ) ?? true);
		if ( lod == 0 || each.File.Levels.Count < 2 ) return each.File.Parts.Where( x => Keep( x.Part ) ).Select( x => x.Submesh );
		return Keep( 0 ) ? new[] { each.File.Levels[Math.Min( lod, each.File.Levels.Count - 1 )] } : Array.Empty<int>();
	}

	/// <summary>A head's skeleton is of the body's bones; its materials take the place of the mesh's own, and its face changes the mesh's shape.</summary>
	Drawn Head( Head head, List<RigBone> bones, int body )
	{
		string meshFile = head.Mesh + ".ccmesh_pc", textures = meshFile, rig = head.Name + ".rig_pc";
		var own = new Rig( Host.ReadFile( Host.HasFile( rig ) ? rig : head.Mesh + ".rig_pc" ) );
		var file = new CharacterFile( Host.ReadFile( meshFile ), Host.ReadFile( head.Mesh + ".gcmesh_pc" ), own );
		if ( Host.ReadFile( head.Name + ".morph_pc" ) is { } morph ) file.Shape( morph );
		if ( Host.ReadFile( head.Name + ".mat_pc" ) is { } bytes )
		{
			textures = head.Name + ".mat_pc";
			foreach ( var material in GameMaterial.ReadFile( bytes ) )
			{
				int at = file.Materials.FindIndex( x => x.Name == material.Name );
				if ( at >= 0 ) file.Materials[at] = material;
			}
		}
		return new Drawn( textures, file, PutOn( head.Mesh, own, file, bones, body ), false );
	}

	/// <summary>A mesh that doesn't bend, its tag put on the wearer's; null if the wearer has no place for it.</summary>
	Drawn Prop( RigidProp prop, Rig rig )
	{
		var c = Host.ReadFile( prop.Mesh + ".csmesh_pc" );
		var file = new CharacterFile( c, Host.ReadFile( prop.Mesh + ".gsmesh_pc" ), null );
		bool Named( string name ) => name.Equals( prop.Place, StringComparison.OrdinalIgnoreCase );
		int bone = rig.Bones.FindIndex( x => Named( x.Name ) ), tag = rig.Tags.FindIndex( x => Named( x.Name ) );
		var to = tag >= 0 ? rig.Tags[tag] : new RigTag( "", bone, Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ, Vec3.Zero );
		if ( to.Bone < 0 || to.Bone >= rig.Bones.Count ) return null;
		// Without the tag it is put there as it is
		var from = CharacterFile.ReadTags( c ).GetValueOrDefault( Bytes.Hash( prop.Tag ), new RigTag( "", 0, Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ, Vec3.Zero ) );

		Vec3 Turned( Vec3 v ) => to.Right * Vec3.Dot( v, from.Right ) + to.Up * Vec3.Dot( v, from.Up ) + to.Forward * Vec3.Dot( v, from.Forward );
		for ( int v = 0; v < file.Positions.Length; v++ )
		{
			file.Positions[v] = Turned( file.Positions[v] - from.Position ) + to.Position + rig.Bones[to.Bone].Position;
			file.Normals[v] = Turned( file.Normals[v] );
			file.Tangents[v] = Turned( file.Tangents[v] );
			file.Bones[v * 4] = (byte)to.Bone;
		}
		return new Drawn( prop.Mesh + ".csmesh_pc", file, null, false );
	}

	/// <summary>How a piece of clothing swings, on its wearer's bones. Null if the game doesn't move it.</summary>
	ClothData Swinging( Worn worn, Rig body, List<string> names )
	{
		if ( Host.ReadFile( worn.Mesh + ".sim_pc" ) is not { } bytes ) return null;
		ClothFile file;
		try
		{
			file = new ClothFile( bytes, Host.IsGuerrilla );
		}
		catch ( Exception e )
		{
			Log.Warning( $"{worn.Mesh}.sim_pc: {e.Message}" );
			return null;
		}

		var data = ClothData.Make( worn.Mesh, file, worn.Own, worn.Bones, worn.Has, worn.Moved, body, Host.SharedBones > 0 ? Host.SharedBones : body.Bones.Count, names, _character.Scale );
		if ( data is null ) Log.Warning( $"{worn.Mesh}.sim_pc: it is for another skeleton" );
		return data;
	}

	/// <param name="textures">The file whose container has its textures.</param>
	/// <param name="bare">The model has no bones: its vertices carry none either, as a skinned vertex without bones to move it is drawn nowhere.</param>
	protected void AddPart( ModelBuilder builder, string textures, CharacterFile file, CharacterFile.Part part, Worn worn = null, bool bare = false )
	{
		if ( MakePart( textures, file, part, worn, bare ) is { } mesh ) builder.AddMesh( mesh );
	}

	/// <summary>A part's mesh; null for one that draws nothing.</summary>
	Mesh MakePart( string textures, CharacterFile file, CharacterFile.Part part, Worn worn = null, bool bare = false )
	{
		var from = part.Material < file.Materials.Count ? file.Materials[part.Material] : new GameMaterial();
		if ( part.Triangles.Count == 0 || from.Texture( "Diffuse_Map" )?.StartsWith( "ch_com_gore", StringComparison.OrdinalIgnoreCase ) == true ) return null;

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
					Position = Point( position ),
					Normal = Units.Direction( file.Normals[v] ),
					Tangent = new Vector4( along.x, along.y, along.z, -file.TangentSigns[v] ),
					Uv0 = new Vector2( file.Uvs[v].X, file.Uvs[v].Y ),
					Bones = new Color32( Bone( 0 ), Bone( 1 ), Bone( 2 ), Bone( 3 ) ),
					Weights = new Color32( file.Weights[v * 4], file.Weights[v * 4 + 1], file.Weights[v * 4 + 2], file.Weights[v * 4 + 3] ),
				} );
			}
			indices.Add( to );
		}
		var mesh = new Mesh( Host.CharacterMaterial( textures, from ) );
		if ( bare )
			mesh.CreateVertexBuffer<SurfaceVertex>( vertices.Count, vertices.Select( x => new SurfaceVertex { Position = x.Position, Normal = x.Normal, Tangent = x.Tangent, Uv0 = x.Uv0 } ).ToList() );
		else
			mesh.CreateVertexBuffer<CharacterVertex>( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
		return mesh;
	}

	List<Clip> Clips( Rig rig, List<RigBone> bones )
	{
		var clips = new List<Clip>();
		var files = new Dictionary<string, Animation>();
		int[] others = null;
		foreach ( var clip in Host.ClipsOf( _character.Sets ) )
		{
			if ( ReadClip( clip.File, rig, files ) is not { } moving ) continue;
			var tracks = TracksOf( moving, rig, bones.Count );
			var mirror = clip.Mirrored ? others ??= bones.Select( x => OtherSide( x.Name, bones ) ).ToArray() : null;
			var under = ReadClip( clip.Under, rig, files ) is { } standing ? TracksOf( standing, rig, bones.Count ) : tracks;
			var frames = new List<List<Transform>>();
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
					pose.Add( new Transform( Point( bones[b].Offset + at ), Units.Turn( turn ) ) );
				}
				frames.Add( pose );
			}
			clips.Add( new Clip( clip.Name, clip.Loops, frames ) );
		}
		return clips;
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

	/// <summary>A clip's tracks, by the bone each moves. One made on a skeleton of another size moves only the bones that all have.</summary>
	Animation.Track[] TracksOf( Animation clip, Rig rig, int bones )
	{
		var tracks = new Animation.Track[bones];
		var moved = Moved( rig );
		if ( clip.SkeletonBones != rig.Bones.Count && clip.SkeletonBones == moved.Length )
		{
			foreach ( var track in clip.Tracks )
				if ( track.Bone < moved.Length ) tracks[moved[track.Bone]] = track;
			return tracks;
		}
		int most = clip.SkeletonBones == rig.Bones.Count ? bones : Host.SharedBones;
		foreach ( var track in clip.Tracks )
			if ( track.Bone < most ) tracks[track.Bone] = track;
		return tracks;
	}

	/// <summary>
	/// The bones a thing's clips move, in order: all but its points named "..._end" (Guerrilla's ammo box has Lid_End, its weapon locker
	/// left/right_door_end), which a clip's count of bones (its header's byte 0xB: the ammo box's 2 of 3, the locker's 3 of 5) leaves out.
	/// </summary>
	static int[] Moved( Rig rig ) => Enumerable.Range( 0, rig.Bones.Count ).Where( x => !rig.Bones[x].Name.EndsWith( "_end", StringComparison.OrdinalIgnoreCase ) ).ToArray();

	/// <summary>An animation, or null if it can't be read or is for another skeleton.</summary>
	Animation ReadClip( string file, Rig rig, Dictionary<string, Animation> files )
	{
		if ( files.TryGetValue( file, out var clip ) ) return clip;
		try
		{
			clip = new Animation( Host.ReadFile( file ), Host.IsGuerrilla );
			bool fits = clip.SkeletonBones == rig.Bones.Count || Host.SharedBones > 0 && Math.Min( clip.SkeletonBones, rig.Bones.Count ) >= Host.SharedBones
				|| clip.SkeletonBones < rig.Bones.Count && clip.SkeletonBones == Moved( rig ).Length;
			if ( !fits || clip.Frames < 2 ) clip = null;
		}
		catch ( Exception e )
		{
			Log.Warning( $"{file}: {e.Message}" );
		}
		return files[file] = clip;
	}
}
