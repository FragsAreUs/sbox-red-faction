using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Moves a character's bones by a mixer instead of its model's own animations.</summary>
public sealed class MixedAnimation : Component
{
	public AnimationMixer Mixer { get; private set; }

	SkinnedModelRenderer _body;
	Transform[] _bones = Array.Empty<Transform>(), _world = Array.Empty<Transform>();

	/// <param name="group">The kind of weapon whose animations it has.</param>
	public async Task Load( SkinnedModelRenderer body, string model, string group )
	{
		_body = body;
		var set = await AnimationSet.Load( model, group );
		if ( !this.IsValid() ) return;
		if ( set is null ) Log.Warning( $"{model} has no animations for {group}" );
		else Mixer = new AnimationMixer( set );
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
		for ( int b = 0; b < _bones.Length; b++ ) _world[b] = (parents[b] < 0 ? root : _world[parents[b]]).ToWorld( _bones[b] );
		for ( int b = 0; b < _world.Length; b++ ) model.SetBoneWorldTransform( b, _world[b] );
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
