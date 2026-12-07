namespace RedFaction;

/// <summary>Makes the clothes of every one of Armageddon's characters in the scene swing, after it is animated and before it is drawn.</summary>
public sealed class ClothSystem : GameObjectSystem<ClothSystem>
{
	/// <summary>Where the wind blows to, as long as it is strong, in miles an hour.</summary>
	public Vector3 Wind { get; set; } = new( 10, 0, 0 );
	public bool Enabled { get; set; } = true;

	sealed class Worn
	{
		public Model Model;
		public List<ClothSimulation> Clothes = new();
		public Transform[] Bones;
		/// <summary>Sets a bone of the scene model it was made for, made once.</summary>
		public SceneModel Scene;
		public Action<int, Transform> Set;
	}

	readonly Dictionary<SkinnedModelRenderer, Worn> _worn = new();
	readonly List<SkinnedModelRenderer> _gone = new();

	public ClothSystem( Scene scene ) : base( scene )
	{
		// The animations are at 0, the hitboxes at 100
		Listen( Stage.UpdateBones, 50, Swing, "Swing clothes" );
	}

	/// <summary>The clothes a character wears that swing.</summary>
	public IReadOnlyList<ClothSimulation> ClothesOf( SkinnedModelRenderer renderer ) => _worn.TryGetValue( renderer, out var worn ) ? worn.Clothes : Array.Empty<ClothSimulation>();

	void Swing()
	{
		if ( Scene.IsEditor || !Enabled ) return;
		_gone.Clear();
		foreach ( var renderer in _worn.Keys )
			if ( !renderer.IsValid() ) _gone.Add( renderer );
		foreach ( var gone in _gone ) _worn.Remove( gone );
		foreach ( var renderer in Scene.GetAllComponents<SkinnedModelRenderer>() )
		{
			var model = renderer.SceneModel;
			if ( !model.IsValid() || renderer.Model is null ) continue;
			if ( !_worn.TryGetValue( renderer, out var worn ) || worn.Model != renderer.Model ) _worn[renderer] = worn = PutOn( renderer.Model );
			if ( worn.Clothes.Count == 0 ) continue;

			var root = renderer.WorldTransform;
			for ( int i = 0; i < worn.Bones.Length; i++ ) worn.Bones[i] = model.GetBoneWorldTransform( i );
			if ( worn.Scene != model ) (worn.Scene, worn.Set) = (model, model.SetBoneWorldTransform);
			foreach ( var cloth in worn.Clothes )
			{
				cloth.Update( root, worn.Bones, Time.Delta, Vector3.Down * 386, Wind );
				cloth.Pose( root, worn.Bones, worn.Set );
			}
		}
	}

	static Worn PutOn( Model model )
	{
		var worn = new Worn { Model = model, Bones = new Transform[model.BoneCount] };
		if ( model.IsError || !model.HasData<ClothShape[]>() || !model.TryGetData<ClothShape[]>( out var shapes ) ) return worn;
		foreach ( var shape in shapes )
			worn.Clothes.Add( new ClothSimulation( shape, name => model.Bones.GetBone( name )?.Index ?? -1 ) );
		return worn;
	}
}
