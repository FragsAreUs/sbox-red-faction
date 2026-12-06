namespace GeoMod.Guerrilla;

/// <summary>
/// Guerrilla's player's arms before the camera, holding a weapon and moved by his own clips for its kind (weapons.xtbl's Animation_Group): a gun
/// aimed from the hip ("stand aim"), a weapon that strikes held ready, its shots, reloading, drawing it and its blows. Guerrilla is seen from behind
/// him, and its clips are made to be seen from there: here all of him but his arms is folded away, his eyes follow the camera as the clips move his
/// head, and with a gun he is turned so that it points where the camera looks. The clips and places are the mount's: the character's (kind).set,
/// (clip).clip and tags.txt (see CharacterLoader).
/// </summary>
public sealed class GuerrillaArms : Component
{
	/// <summary>Guerrilla's player, in character.xtbl.</summary>
	const string Character = "rfg_pc";

	/// <summary>The mount: rfg or rfgr.</summary>
	public string Mount { get; set; }

	/// <summary>The kind of weapon, whose clips he has: revolver, ak, hammer ...</summary>
	public string Group { get; set; }

	/// <summary>Whether he holds it in his left hand, as the hammers ("held in left hand" in weapons.xtbl).</summary>
	public bool InLeftHand { get; set; }

	/// <summary>Whether it is a gun, which he looks along: he is turned so that it points where the camera looks.</summary>
	public bool LooksAlong { get; set; }

	/// <summary>The weapon's model, put in his hand by its grip once he is posed.</summary>
	public GameObject Held { get; set; }

	/// <summary>Where it is held on its model: its weapon_handle.</summary>
	public Transform Grip { get; set; } = global::Transform.Zero;

	/// <summary>Where his eyes are from the camera. Ours: Guerrilla has no first-person view.</summary>
	public Transform EyePlace { get; set; } = global::Transform.Zero;

	/// <summary>Whether his clips are in: until then the weapon is held as it was.</summary>
	public bool IsReady => _state is not null;

	sealed class Acting
	{
		public Clip Clip;
		public float Time;
		public float Rate = 1;
	}

	readonly Dictionary<string, Clip> _clips = new();
	readonly List<Acting> _acts = new();
	SkinnedModelRenderer _body;
	Clip _state;
	float _stateTime, _posed = -1;
	int _hand = -1, _leftEye = -1, _rightEye = -1;
	Transform _handPlace = global::Transform.Zero;
	Rotation _turn = Rotation.Identity;
	bool[] _shown;
	Transform[] _local, _model;
	GameObject[] _bones;

	protected override void OnStart()
	{
		base.OnStart();
		_ = Load();
	}

	async Task Load()
	{
		var path = $"mount://{Mount}/characters/{Character}.vmdl";
		var mount = await Sandbox.Mounting.Directory.Mount( Mount );
		var model = await Model.LoadAsync( path );
		if ( !IsValid || mount is null || model is null || model.IsError || string.IsNullOrEmpty( Group ) ) return;
		if ( mount.GetByPath( $"{path}/{Group}.set" ) is not { } setFile || await setFile.GetOrCreate() is not string set ) return;
		if ( mount.GetByPath( $"{path}/tags.txt" ) is not { } tagsFile || await tagsFile.GetOrCreate() is not string tags ) return;

		// What each state and action plays (AnimationSets.Listing): "state" or "action", its name, its clip, 1 if left and right change places
		var entries = new Dictionary<string, (string Clip, bool Mirrored)>();
		foreach ( var line in set.Split( '\n' ) )
		{
			var parts = line.Trim().Split( '\t' );
			if ( parts.Length >= 4 && parts[0] is "state" or "action" ) entries.TryAdd( $"{parts[0]} {parts[1]}", (parts[2], parts[3] == "1") );
		}
		var loaded = new Dictionary<string, Clip>();
		async Task Take( string kind, string id )
		{
			if ( !entries.TryGetValue( $"{kind} {id}", out var entry ) ) return;
			var file = $"{entry.Clip}{(entry.Mirrored ? ".mirror" : "")}.clip";
			if ( !loaded.TryGetValue( file, out var clip ) && mount.GetByPath( $"{path}/{file}" ) is { } clipFile && await clipFile.GetOrCreate() is byte[] bytes )
				loaded[file] = clip = Clip.Read( bytes );
			if ( clip is not null && clip.Bones == model.BoneCount ) _clips[$"{kind} {id}"] = clip;
		}
		foreach ( var id in s_states ) await Take( "state", id );
		foreach ( var id in s_actions ) await Take( "action", id );
		if ( !IsValid ) return;
		var state = (LooksAlong ? s_states : s_states.Skip( 2 ).ToArray()).Select( x => _clips.GetValueOrDefault( $"state {x}" ) ).FirstOrDefault( x => x is not null );
		if ( state is null ) return;

		// Where his hand holds it (tags.txt: name, bone, where from it, how turned)
		foreach ( var line in tags.Split( '\n' ) )
		{
			var parts = line.Split( '\t' );
			if ( parts.Length < 9 || parts[0] != (InLeftHand ? "l-hand" : "r-hand") ) continue;
			float F( int n ) => float.Parse( parts[n], System.Globalization.CultureInfo.InvariantCulture );
			_hand = int.Parse( parts[1], System.Globalization.CultureInfo.InvariantCulture );
			_handPlace = new Transform( new Vector3( F( 2 ), F( 3 ), F( 4 ) ), new Rotation( F( 5 ), F( 6 ), F( 7 ), F( 8 ) ) );
		}
		// His arms are his skeleton's (Mason.rig_pc's) bones from the upper arms to the fingers; what he wears hangs from the rest
		var bones = model.Bones.AllBones;
		_shown = bones.Select( x => s_arms.Any( x.Name.Contains ) ).ToArray();
		_leftEye = bones.FirstOrDefault( x => x.Name == "l-eye" )?.Index ?? -1;
		_rightEye = bones.FirstOrDefault( x => x.Name == "r-eye" )?.Index ?? -1;
		if ( _hand < 0 || _hand >= bones.Count || _leftEye < 0 || _rightEye < 0 ) return;

		_body = AddComponent<SkinnedModelRenderer>();
		_body.Model = model;
		_body.UseAnimGraph = false;
		_body.RenderType = ModelRenderer.ShadowRenderType.Off;
		_body.RenderOptions.Game = false;
		_body.RenderOptions.Overlay = true;
		// His bones as objects under him, which follow the camera with him whenever they are drawn
		_body.CreateBoneObjects = true;
		_local = new Transform[bones.Count];
		_model = new Transform[bones.Count];
		_state = state;

		// As he stands, a gun along where the camera looks
		Mix();
		if ( LooksAlong ) _turn = Rotation.LookAt( HeldAt().Rotation.Forward, Vector3.Up );
		Place();
		Act( 0, "equip" );
	}

	static readonly string[] s_arms = { "upperarm", "fore", "hand", "finger", "thumb" };

	/// <summary>What he can stand as, the first he has; a gun's first two are aiming it.</summary>
	static readonly string[] s_states = { "stand aim", "fine aim", "stand ready", "stand" };

	static readonly string[] s_actions = { "fine aim fire", "stand fire", "reload", "equip", "melee", "melee2" };

	/// <summary>Plays the first of these actions he has.</summary>
	/// <param name="seconds">How long it is to take; 0: as long as its clip is.</param>
	public void Act( float seconds, params string[] ids )
	{
		if ( ids.Select( x => _clips.GetValueOrDefault( $"action {x}" ) ).FirstOrDefault( x => x is not null ) is not { } clip ) return;
		// A new one is over those before it, which end as they would have
		if ( _acts.Count >= 4 ) _acts.RemoveAt( 0 );
		_acts.Add( new Acting { Clip = clip, Rate = seconds > 0 ? clip.Length / seconds : 1 } );
	}

	/// <summary>Poses him, and puts the weapon in his hand: after the camera has moved this frame.</summary>
	public void Pose()
	{
		if ( _state is null || !_body.IsValid() || Bones() is not { } objects ) return;
		float delta = _posed < 0 ? 0 : MathF.Max( 0, Time.Now - _posed );
		_posed = Time.Now;
		_stateTime += delta;
		foreach ( var act in _acts ) act.Time += delta * act.Rate;
		_acts.RemoveAll( x => x.Time >= x.Clip.Length );
		Mix();
		Place();
		// Parents first, as the bones are in order
		var root = WorldTransform;
		for ( int b = 0; b < _model.Length; b++ )
			objects[b].WorldTransform = root.ToWorld( _shown[b] ? _model[b] : _model[b].WithScale( 0.001f ) );
		if ( Held.IsValid() ) Held.WorldTransform = root.ToWorld( HeldAt() );
	}

	/// <summary>His bones' objects, his to move (ProceduralBone); null until the renderer has made them all.</summary>
	GameObject[] Bones()
	{
		if ( _bones is not null ) return _bones;
		var bones = new GameObject[_model.Length];
		for ( int b = 0; b < bones.Length; b++ )
		{
			bones[b] = _body.GetBoneObject( b );
			if ( !bones[b].IsValid() ) return null;
		}
		foreach ( var bone in bones ) bone.Flags |= GameObjectFlags.ProceduralBone;
		return _bones = bones;
	}

	/// <summary>His eyes where the camera is, wherever the clips have his head; he is turned only as he was at first.</summary>
	void Place()
	{
		var eyes = (_model[_leftEye].Position + _model[_rightEye].Position) / 2;
		LocalTransform = EyePlace.ToWorld( new Transform( eyes, _turn ).ToLocal( global::Transform.Zero ) );
	}

	/// <summary>Where the weapon is in his model: its grip in his hand.</summary>
	Transform HeldAt() => _model[_hand].ToWorld( _handPlace ).ToWorld( Grip.ToLocal( global::Transform.Zero ) );

	/// <summary>Each bone in his model: how he stands, and over that what he does, as the clips have it.</summary>
	void Mix()
	{
		for ( int b = 0; b < _local.Length; b++ )
		{
			var bone = new Transform( _state.Rest[b], Rotation.Identity );
			if ( _state.At( b, _stateTime % _state.Length, out var at, out var turn ) > 0 ) bone = new Transform( at, turn );
			foreach ( var act in _acts )
			{
				float share = Share( act ) * act.Clip.At( b, act.Time, out at, out turn );
				if ( share <= 0 ) continue;
				bone.Position = Vector3.Lerp( bone.Position, at, share );
				bone.Rotation = Rotation.Slerp( bone.Rotation, turn, share );
			}
			_local[b] = bone;
			int parent = _state.Parents[b];
			_model[b] = parent < 0 ? bone : _model[parent].ToWorld( bone );
		}
	}

	/// <summary>How much of an action there is: it comes in and goes out over its clip's seconds for that.</summary>
	static float Share( Acting act )
	{
		float share = 1;
		if ( act.Clip.BlendIn > 0 ) share = MathF.Min( share, act.Time / act.Clip.BlendIn );
		if ( act.Clip.BlendOut > 0 ) share = MathF.Min( share, (act.Clip.Length - act.Time) / act.Clip.BlendOut );
		return share.Clamp( 0, 1 );
	}

	/// <summary>A clip's data, as ClipData writes it.</summary>
	sealed class Clip
	{
		sealed record Track( Rotation[] Turns, Vector3[] Places, float[] Shares );

		public int Bones => _tracks.Length;
		public float Length { get; private set; }
		public float BlendIn { get; private set; }
		public float BlendOut { get; private set; }
		public int[] Parents { get; private set; }
		public Vector3[] Rest { get; private set; }

		Track[] _tracks;
		int _frames;
		float _rate;

		/// <summary>Null if it isn't a clip of the version this reads.</summary>
		public static Clip Read( byte[] bytes )
		{
			int at = 0;
			int I() => BitConverter.ToInt32( bytes, (at += 4) - 4 );
			float F() => BitConverter.ToSingle( bytes, (at += 4) - 4 );
			Vector3 V() => new( F(), F(), F() );
			if ( bytes.Length < 40 || I() != 0x43474652 || I() != 1 ) return null;
			var clip = new Clip { _frames = I(), _rate = F() };
			int bones = I();
			clip.Length = MathF.Max( (clip._frames - 1) / clip._rate, 1 / clip._rate );
			clip.BlendIn = F();
			clip.BlendOut = F();
			V();
			clip._tracks = new Track[bones];
			clip.Parents = new int[bones];
			clip.Rest = new Vector3[bones];
			for ( int b = 0; b < bones; b++ )
			{
				clip.Parents[b] = I();
				clip.Rest[b] = V();
				int flags = I();
				if ( flags == 0 ) continue;
				var turns = new Rotation[(flags & 2) != 0 ? clip._frames : 1];
				for ( int n = 0; n < turns.Length; n++ ) turns[n] = new Rotation( F(), F(), F(), F() );
				var places = new Vector3[(flags & 4) != 0 ? clip._frames : 1];
				for ( int n = 0; n < places.Length; n++ ) places[n] = V();
				var shares = new float[(flags & 8) != 0 ? clip._frames : 1];
				for ( int n = 0; n < shares.Length; n++ ) shares[n] = F();
				clip._tracks[b] = new Track( turns, places, shares );
			}
			return clip;
		}

		/// <summary>How a bone is at a time, from its parent, and how much of it the clip has: 0 where it leaves it alone.</summary>
		public float At( int bone, float seconds, out Vector3 place, out Rotation turn )
		{
			place = default;
			turn = Rotation.Identity;
			if ( _tracks[bone] is not { } track ) return 0;
			float frame = (seconds * _rate).Clamp( 0, _frames - 1 );
			int a = (int)frame, b = Math.Min( a + 1, _frames - 1 );
			float part = frame - a;
			turn = track.Turns.Length > 1 ? Rotation.Slerp( track.Turns[a], track.Turns[b], part ) : track.Turns[0];
			place = track.Places.Length > 1 ? Vector3.Lerp( track.Places[a], track.Places[b], part ) : track.Places[0];
			return track.Shares.Length > 1 ? MathX.Lerp( track.Shares[a], track.Shares[b], part ) : track.Shares[0];
		}
	}
}
