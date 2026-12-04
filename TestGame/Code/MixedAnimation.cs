using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Moves a character's bones by a mixer instead of its model's own animations.</summary>
public sealed class MixedAnimation : Component
{
	public AnimationMixer Mixer { get; private set; }

	/// <summary>Turns the upper body to where the character aims.</summary>
	public SpineBend Bend { get; set; }
	/// <summary>The bones before they are drawn, in the model's own space, and their parents: what holds things or reaches for them changes them there.</summary>
	public Action<Transform[], int[]> Posed { get; set; }

	readonly Dictionary<string, Task<AnimationSet>> _sets = new();
	string _model;
	SkinnedModelRenderer _body;
	Transform[] _bones = Array.Empty<Transform>(), _world = Array.Empty<Transform>();

	/// <param name="group">The kind of weapon whose animations it has.</param>
	public async Task Load( SkinnedModelRenderer body, string model, string group )
	{
		_body = body;
		_model = model;
		var set = await Set( group );
		if ( !this.IsValid() ) return;
		if ( set is null ) Log.Warning( $"{model} has no animations for {group}" );
		else Mixer = new AnimationMixer( set );
	}

	/// <summary>The character's animations for a kind of weapon, or null.</summary>
	public Task<AnimationSet> Set( string group )
	{
		if ( !_sets.TryGetValue( group, out var set ) ) _sets[group] = set = AnimationSet.Load( _model, group, Mixer?.Set );
		return set;
	}

	/// <summary>Puts the bones where the mixer has them.</summary>
	public void Pose()
	{
		if ( Mixer is not { IsPlaying: true } || !_body.IsValid() || _body.SceneModel is not { } model || !model.IsValid() ) return;
		var parents = Mixer.Parents;
		if ( parents.Length != _body.Model.BoneCount ) return;
		if ( _bones.Length != parents.Length )
		{
			_bones = new Transform[parents.Length];
			_world = new Transform[parents.Length];
		}
		Mixer.Pose( _bones );
		var root = _body.WorldTransform;
		if ( Bend is not null )
		{
			Bend.Update( _bones, Time.Delta );
			Bend.Apply( _bones, parents, _world );
		}
		else
			for ( int b = 0; b < _bones.Length; b++ ) _world[b] = parents[b] < 0 ? _bones[b] : _world[parents[b]].ToWorld( _bones[b] );
		Posed?.Invoke( _world, parents );
		for ( int b = 0; b < _world.Length; b++ ) model.SetBoneWorldTransform( b, root.ToWorld( _world[b] ) );
	}

	/// <summary>Where a place on the model is in the world, as it was last posed.</summary>
	public bool Find( ModelTags tags, string name, out Transform place )
	{
		place = global::Transform.Zero;
		if ( tags is null || !tags.Find( name, out int bone, out var at ) || bone >= _world.Length || !_body.IsValid() ) return false;
		place = _body.WorldTransform.ToWorld( _world[bone].ToWorld( at ) );
		return true;
	}
}

/// <summary>Poses the characters with mixed animations after their models' own and before their clothes swing.</summary>
public sealed class MixedAnimationSystem : GameObjectSystem<MixedAnimationSystem>
{
	public MixedAnimationSystem( Scene scene ) : base( scene )
	{
		// The animations are at 0, the clothes at 50
		Listen( Stage.UpdateBones, 40, Pose, "Mix animations" );
	}

	void Pose()
	{
		if ( Scene.IsEditor ) return;
		foreach ( var mixed in Scene.GetAllComponents<MixedAnimation>() ) mixed.Pose();
	}
}
