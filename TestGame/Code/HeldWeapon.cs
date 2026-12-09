using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>A weapon's models: the weapon and what hangs on it, put where a hand has them after the character is posed.</summary>
public sealed class HeldWeapon
{
	/// <summary>One of its models.</summary>
	sealed class Shown
	{
		public string Thing, Type;
		public GameObject Object;
		public SkinnedModelRenderer Renderer;
		public ModelTags Tags;
		/// <summary>Where each bone is from its parent as the model is made.</summary>
		public Transform[] Rest;
		public int[] Parents;
		public Transform[] Bones;
		public bool Bends;
		/// <summary>Whether it is at a place on the weapon, or in the other hand.</summary>
		public string Tag;
		public bool InHand;
		public bool Hidden;
	}

	public WeaponData Data { get; }
	/// <summary>Whether its models are loaded.</summary>
	public bool Ready { get; private set; }
	public bool Visible { get; set; }
	/// <summary>Whether what it throws is in the other hand.</summary>
	public bool Loaded { get; set; } = true;

	readonly GameObject _parent;
	readonly List<Shown> _parts = new();
	readonly Dictionary<string, Shown> _made = new();
	Shown _weapon;
	AnimationClip _own;
	float _ownAt;
	bool _gone;

	public HeldWeapon( GameObject parent, WeaponData data )
	{
		_parent = parent;
		Data = data;
		_ = Load();
	}

	async Task Load()
	{
		_weapon = await Make( Data.Thing, "weapon" );
		foreach ( var part in Data.Parts )
		{
			if ( await Make( part.Thing, part.Type ) is not { } made ) continue;
			made.Tag = part.Tag;
			// One without a place is only there once a hand takes it
			made.Hidden = part.Tag == "";
			_parts.Add( made );
		}
		var set = await AnimationSet.Load( Path( Data.Thing ), "default" );
		if ( set?.Action( "stand fire" ) is { } fire )
		{
			for ( int n = 0; n < 200 && !_gone && !set.Ready( fire ); n++ ) await Task.Delay( 20 );
			_own = set.Clip( fire.Blend.Parts[0].Clip );
			if ( _own is not null ) _ownAt = _own.Length;
		}
		Ready = _weapon is not null;
		if ( _gone ) Destroy();
	}

	static string Path( string thing ) => $"mount://{Edition.Ident}/weapons/{thing}.vmdl";

	async Task<Shown> Make( string thing, string type )
	{
		if ( _made.TryGetValue( thing, out var had ) ) return had;
		var model = await Model.LoadAsync( Path( thing ) );
		if ( _gone || !_parent.IsValid() || model is null || model.IsError ) return null;
		var tags = await ModelTags.Load( Path( thing ) );
		if ( _gone || !_parent.IsValid() ) return null;
		var made = new Shown { Thing = thing, Type = type, Tags = tags, Object = new GameObject( _parent, false, thing ) };
		// A material effect on the one holding it isn't on it (player_start_material_effect RM 0xA34C86): it has its own (weapon_start_material_effect)
		made.Object.Tags.Add( MaterialEffects.Apart );
		made.Renderer = made.Object.AddComponent<SkinnedModelRenderer>();
		made.Renderer.Model = model;
		made.Renderer.UseAnimGraph = false;
		var bones = model.Bones.AllBones;
		made.Rest = bones.Select( x => x.LocalTransform ).ToArray();
		made.Parents = bones.Select( x => x.Parent?.Index ?? -1 ).ToArray();
		made.Bends = made.Rest.Length > 0;
		// What doesn't bend has its places on the whole of it
		if ( !made.Bends ) (made.Rest, made.Parents) = (new[] { Transform.Zero }, new[] { -1 });
		made.Bones = new Transform[made.Rest.Length];
		made.Object.Enabled = true;
		made.Renderer.Enabled = false;
		return _made[thing] = made;
	}

	/// <summary>Its models made so far: the weapon and what hangs on it.</summary>
	public IEnumerable<GameObject> Objects => _made.Values.Select( x => x.Object ).Where( x => x.IsValid() );

	public void Destroy()
	{
		_gone = true;
		foreach ( var one in _made.Values )
			if ( one.Object.IsValid() ) one.Object.Destroy();
		_made.Clear();
		_parts.Clear();
	}

	/// <summary>Not seen until it is put in a hand again.</summary>
	public void Hide()
	{
		foreach ( var one in _made.Values )
			if ( one.Renderer.IsValid() ) one.Renderer.Enabled = false;
	}

	/// <summary>Plays the weapon's own movement of a shot, if it has one.</summary>
	public void Fire() => _ownAt = 0;

	/// <summary>Where it is now, once it is loaded.</summary>
	public Transform? Where => _weapon?.Object.IsValid() ?? false ? _weapon.Object.WorldTransform : null;

	/// <summary>Puts it in a hand; what is in the other one, too.</summary>
	/// <param name="hand">The place on the hand that holds it.</param>
	public void Place( Transform hand, Transform other, float delta )
	{
		if ( !Ready ) return;
		var at = hand;
		if ( Inside( _weapon, "weapon_handle", out var grip ) ) at = hand.ToWorld( grip.ToLocal( Transform.Zero ) );
		_ownAt += delta;
		Pose( _weapon, at, Visible );
		foreach ( var part in _parts )
		{
			bool shown = Visible && !part.Hidden;
			var place = at;
			if ( part.InHand ) place = other;
			else if ( Data.ProjectileInOtherHand && part.Type == "ammo" && part.Tag == "" )
			{
				place = other;
				shown = Visible && Loaded;
			}
			else if ( part.Tag != "" && Tag( part.Tag, out var tag ) ) place = tag;
			Pose( part, place, shown );
		}
	}

	void Pose( Shown one, Transform at, bool visible )
	{
		if ( !one.Renderer.IsValid() ) return;
		one.Renderer.Enabled = visible;
		one.Object.WorldTransform = at;
		for ( int b = 0; b < one.Rest.Length; b++ )
		{
			var bone = one.Rest[b];
			if ( one == _weapon && _own is not null && _ownAt < _own.Length && b < _own.Bones )
			{
				float share = _own.At( b, _ownAt, out var place, out var turn );
				if ( share > 0 ) bone = new Transform( Vector3.Lerp( bone.Position, place, share ), Rotation.Slerp( bone.Rotation, turn, share ) );
			}
			one.Bones[b] = (one.Parents[b] < 0 ? at : one.Bones[one.Parents[b]]).ToWorld( bone );
		}
		if ( !visible || one.Renderer.SceneModel is not { } model || !model.IsValid() ) return;
		model.Transform = at;
		for ( int b = 0; b < one.Bones.Length && one.Bends; b++ ) model.SetBoneWorldTransform( b, one.Bones[b] );
	}

	/// <summary>Where a place is on the model as it is made.</summary>
	static bool Inside( Shown one, string name, out Transform place )
	{
		place = Transform.Zero;
		if ( one.Tags is null || !one.Tags.Find( name, out int bone, out place ) ) return false;
		for ( int b = bone; b >= 0 && b < one.Rest.Length; b = one.Parents[b] ) place = one.Rest[b].ToWorld( place );
		return true;
	}

	/// <summary>Where a place on the weapon is now.</summary>
	public bool Tag( string name, out Transform place )
	{
		place = Transform.Zero;
		if ( _weapon?.Tags is not { } tags || !tags.Find( name, out int bone, out place ) || bone >= _weapon.Bones.Length ) return false;
		place = _weapon.Bones[bone].ToWorld( place );
		return true;
	}

	/// <summary>Where a place on the weapon will be if it is put in a hand now.</summary>
	public bool TagIn( Transform hand, string name, out Transform place )
	{
		place = Transform.Zero;
		if ( !Ready || !Inside( _weapon, name, out place ) ) return false;
		if ( Inside( _weapon, "weapon_handle", out var grip ) ) hand = hand.ToWorld( grip.ToLocal( Transform.Zero ) );
		place = hand.ToWorld( place );
		return true;
	}

	public bool HasTag( string name ) => _weapon?.Tags?.Has( name ) ?? false;

	/// <summary>Moves, makes or takes away a part, as a clip's mark says: "move item clip self offhand" takes the clip off the weapon into the hand.</summary>
	public void Prop( string action, string[] more )
	{
		if ( more.Length < 2 ) return;
		var part = _parts.FirstOrDefault( x => x.Type == more[1] );
		if ( part is null ) return;
		if ( action == "delete" ) part.Hidden = true;
		else if ( action is "move" or "create" && more.Length > 3 )
		{
			// What is dropped just goes: nothing falls yet
			part.Hidden = more[2] == "world";
			part.InHand = more[2] == "self" && more[3] == "offhand";
			if ( more[2] == "item" ) part.Tag = more[3];
		}
	}

	/// <summary>Everything where it was at first.</summary>
	public void PutBack()
	{
		foreach ( var part in _parts )
		{
			part.InHand = false;
			part.Tag = Data.Parts.FirstOrDefault( x => x.Thing == part.Thing )?.Tag ?? "";
			part.Hidden = part.Tag == "";
		}
	}
}
