using Sandbox.Physics;

namespace RfgMountTest;

/// <summary>
/// A vehicle's parts as Guerrilla's (Re-Mars-tered, RM; side-session note vehicle-parts-re.md): each its own hit points, the vehicle's by its durability
/// (vehicle_component::set_hitpoints 0xB7A720, VEHICLE_COMPONENT_HITPOINT_SCALERS 0x1336CE8), glass 200. A hit hurts every part its radius reaches the box
/// of (vehicle_apply_damage 0xBC02E9); glass it reaches breaks (vehicle_deform_components 0xBA0E3C). A hinged part below a third comes loose and swings
/// on its hinge (vehicle_component_unlatch_hinged 0xB9EBB0). At none left a part comes off (process_damage_zero_hit_points 0xBB7610) as debris of its
/// own, its children first (vehicle::component_detach 0xB9EDD0); a wreck sheds them all (vehicle_blow_up 0xBB6BAA). Ours: dents aren't made; debris
/// makes no impact sounds and none is salvage; tracks shed no links; what a loose part carries goes with it when it comes off.
/// </summary>
public sealed class VehicleParts : Component
{
	const float M = VehicleShape.M;

	/// <summary>The vehicle's hit points times these by durability: invalid, weakest, weak, medium, strong, strongest, infinite.</summary>
	static readonly float[] s_scalers = { 0, 0, 0.05f, 0.2f, 0.5f, 1, 1 };
	const int Strongest = 5, Infinite = 6, GlassHealth = 200;
	const uint Hinged = 0x4, Glass = 0x40, NoDebris = 0x80, BlowsUp = 0x100;
	/// <summary>object_pool&lt;object_debris, 500&gt;: past that a part goes without debris (0xBA0AD2).</summary>
	const int MostDebris = 500;
	/// <summary>Of a wreck's parts, the share that burn for a while (int at 0x16BA4E0, rand % 100 ≤ 33).</summary>
	const int Burning = 33;
	/// <summary>A hinged part comes loose below this share of its hit points, if it is over 0.01 m³ (process_damage 0xBBBC14).</summary>
	const float Unlatches = 0.33f, UnlatchVolume = 0.01f;

	sealed class State
	{
		public VehicleShape.Part Part;
		public int Durability;
		public int Health;
		public int Most;
		public bool Off;
		/// <summary>It swings loose on its own: what draws it and holds it.</summary>
		public VehicleDebris Loose;
	}

	GuerrillaVehicle _vehicle;
	VehicleHealth _health;
	List<State> _parts;

	List<State> Parts()
	{
		if ( _parts is not null ) return _parts;
		_vehicle ??= GetComponent<GuerrillaVehicle>();
		_health ??= GetComponent<VehicleHealth>();
		if ( _vehicle?.Shape is null || _health is null || _health.Most <= 0 ) return null;
		_parts = new();
		foreach ( var part in _vehicle.Shape.Parts )
		{
			int durability = part.Durability;
			// Collision parts, and a tank's wheels, are made infinite (vehicle init 0xB8D90B, 0xB8D943)
			if ( part.Type is "WheelCollision" or "WheelBumpers" or "ChassisCollision" || _vehicle.Data.IsTank && part.Type is "FrontWheel" or "RearWheel" ) durability = Infinite;
			float scaler = durability >= 0 && durability < s_scalers.Length ? s_scalers[durability] : 0;
			int health = (part.Flags & Glass) != 0 ? GlassHealth : (int)Math.Clamp( _health.Most * scaler, 1, 65535 );
			_parts.Add( new State { Part = part, Durability = durability, Health = health, Most = health } );
		}
		return _parts;
	}

	protected override void OnDestroy()
	{
		// What swings on it goes with it
		if ( _parts is null ) return;
		foreach ( var state in _parts )
			if ( state.Loose.IsValid() && state.Loose.Joint is not null ) state.Loose.GameObject.Destroy();
	}

	static bool IsWheel( string type ) => type is "FrontWheel" or "RearWheel" or "AxleWheel3" or "AxleWheel4" or "TreadWheelGround" or "TreadWheelIdler";

	/// <summary>Where a part is in the world now: as its bone, or where it swings.</summary>
	Transform? BoneOf( State state )
	{
		if ( state.Loose.IsValid() ) return state.Loose.WorldTransform;
		return _vehicle.Renderer is { SceneModel: { } model } && model.IsValid() ? model.GetBoneWorldTransform( state.Part.Bone ) : null;
	}

	/// <summary>
	/// A hit hurts every part whose box its radius reaches (vehicle_apply_damage 0xBC02E9: those not off and not a tread's links). Turrets take none;
	/// the strongest and infinite keep theirs (vehicle_component::apply_damage 0xBBFA90).
	/// </summary>
	/// <param name="speed">How fast it struck, in metres a second, for a collision.</param>
	public void Hit( Vector3 at, float radius, int damage, DamagedBy by, float speed, bool nano )
	{
		if ( damage <= 0 || Parts() is not { } parts || _vehicle.Data.Class == "Walker" ) return;
		foreach ( var state in parts )
		{
			if ( state.Off || state.Part.Type == "TreadSegment" || BoneOf( state ) is not { } bone ) continue;
			var local = bone.PointToLocal( at );
			if ( state.Part.Size.ClosestPoint( local ).Distance( local ) > radius * M ) continue;
			if ( (state.Part.Flags & Glass) != 0 )
			{
				Shatter( state );
				continue;
			}
			if ( state.Part.Type == "Turret" || state.Durability >= Strongest ) continue;
			state.Health -= Math.Min( damage, state.Health );
			if ( (state.Part.Flags & Hinged) != 0 && !state.Loose.IsValid() && state.Part.Volume > UnlatchVolume && state.Health < Unlatches * state.Most ) Unlatch( state );
			if ( state.Health <= 0 ) Broken( state, by, speed, nano );
		}
	}

	/// <summary>
	/// A part with no hit points left (process_damage_zero_hit_points 0xBB7610): what a collision broke comes off only if it struck at over 10 m/s, else it
	/// keeps 1; wheels stay on; one flagged 0x100 (the fuel tankers' tanks) blows the vehicle up; the rest come off, with the vehicle's ComponentDetach
	/// effect there. Ours: an explosion's speed test (0xBB76BD), which reads oddly, isn't made.
	/// </summary>
	void Broken( State state, DamagedBy by, float speed, bool nano )
	{
		if ( by is DamagedBy.Car or DamagedBy.LevelObject or DamagedBy.World && speed * speed <= 100 )
		{
			state.Health = 1;
			return;
		}
		if ( IsWheel( state.Part.Type ) ) return;
		if ( (state.Part.Flags & BlowsUp) != 0 )
		{
			_health.BlowUpNow();
			return;
		}
		var place = BoneOf( state );
		Detach( state, nano, false );
		if ( place is { } at && _vehicle.Data.Values.Text( "effects/componentdetach" ) is { Length: > 0 } effect && effect != "null" )
			Scene.GetSystem<EffectSystem>()?.Run( effect, new Transform( at.Position, at.Rotation ) );
	}

	/// <summary>
	/// The wreck sheds its parts (vehicle_blow_up 0xBB6BAA): glass breaks, the infinite are taken away, the rest come off, children first; it no longer
	/// stands on its wheels.
	/// </summary>
	public void BlowUp( bool nano )
	{
		if ( Parts() is not { } parts ) return;
		foreach ( var state in parts )
			if ( !state.Off && (state.Part.Flags & Glass) != 0 ) Shatter( state );
		foreach ( var state in parts )
			if ( !state.Off ) Detach( state, nano, true );
		_vehicle.Wheelless = true;
	}

	/// <summary>A pane breaks (vehicle_component_shatter_glass 0xBA0C10): it is gone, its glass children too, and veh_shatter_glass_a plays there.</summary>
	void Shatter( State state )
	{
		if ( state.Off ) return;
		var place = BoneOf( state );
		state.Off = true;
		foreach ( var child in _parts )
			if ( child.Part.On == state.Part.Bone && (child.Part.Flags & Glass) != 0 ) Shatter( child );
		_vehicle.Bones?.Hide( state.Part.Bone );
		state.Loose?.Hide( state.Part.Bone );
		if ( place is { } at ) Scene.GetSystem<EffectSystem>()?.Run( "veh_shatter_glass_a", new Transform( at.PointToWorld( state.Part.Size.Center ), at.Rotation ) );
	}

	/// <summary>Whether a part is on another, or on what is on it.</summary>
	bool IsUnder( State state, State of )
	{
		var on = state.Part.On;
		for ( int n = 0; n < 16 && on > 0; n++ )
		{
			if ( on == of.Part.Bone ) return true;
			on = _vehicle.Shape.OnBone( on )?.On ?? 0;
		}
		return false;
	}

	VehicleShape.Hinge HingeOf( State state )
	{
		foreach ( var hinge in _vehicle.Shape.Hinges )
			if ( hinge.Bone == state.Part.Bone ) return hinge;
		return null;
	}

	/// <summary>
	/// A hinged part comes loose (vehicle_component_unlatch_hinged 0xB9EBB0, vehicle_component_create_hinge 0xB8E1D0): a body of its own, as heavy as its
	/// debris would be, on a limited hinge to the vehicle from -0.025 to 1.025 of how far it turns, its friction as much as its mass, swinging as it is
	/// thrown about; what is on it goes with it. Ours: it still fills its place in the vehicle's shape; the door's open share isn't read back.
	/// </summary>
	void Unlatch( State state )
	{
		if ( state.Off || BoneOf( state ) is not { } at || HingeOf( state ) is not { } hinge ) return;
		if ( _vehicle.GetComponent<Rigidbody>()?.PhysicsBody is not { } host || !host.IsValid() ) return;
		var loose = Piece( state, at, true );
		if ( loose is null ) return;
		_vehicle.Bones?.Hide( state.Part.Bone );
		state.Loose = loose;
		loose.Until = float.MaxValue;
		var body = loose.GetComponent<Rigidbody>();
		if ( body?.PhysicsBody is not { } child || !child.IsValid() ) return;
		// The hinge is in the axes of what the part is on; s&box's turns about its frame's up
		var on = _vehicle.Renderer.SceneModel.GetBoneWorldTransform( state.Part.On );
		var through = on.PointToWorld( hinge.Through );
		var frame = Rotation.FromToRotation( Vector3.Up, on.NormalToWorld( hinge.Axis ).Normal );
		var joint = PhysicsJoint.CreateHinge( PhysicsPoint.World( child, through, frame ), PhysicsPoint.World( host, through, frame ) );
		if ( !joint.IsValid() ) return;
		joint.Collisions = false;
		joint.MinAngle = MathF.Min( -0.025f * hinge.Most, 1.025f * hinge.Most );
		joint.MaxAngle = MathF.Max( -0.025f * hinge.Most, 1.025f * hinge.Most );
		joint.Friction = body.MassOverride * M * M;
		loose.Joint = joint;
	}

	/// <summary>
	/// A part comes off (vehicle::component_detach 0xB9EDD0): its children first, glass ones breaking; it is gone from the vehicle; one flagged 0x80, the
	/// infinite and a tread's links go without debris. One swinging loose lets go of its hinge and is the debris.
	/// </summary>
	/// <param name="shed">Of a wreck: its debris may burn.</param>
	void Detach( State state, bool nano, bool shed )
	{
		if ( state.Off ) return;
		state.Off = true;
		foreach ( var child in _parts )
		{
			if ( child.Part.On != state.Part.Bone || child.Off ) continue;
			if ( (child.Part.Flags & Glass) != 0 ) Shatter( child );
			// What swings with it stays on it
			else if ( state.Loose.IsValid() ) child.Off = true;
			else Detach( child, nano, shed );
		}
		if ( state.Loose.IsValid() )
		{
			var loose = state.Loose;
			loose.Joint?.Remove();
			loose.Joint = null;
			Gone( loose, nano, shed );
			return;
		}
		var place = BoneOf( state );
		_vehicle.Bones?.Hide( state.Part.Bone );
		if ( place is not { } at || (state.Part.Flags & NoDebris) != 0 || state.Durability == Infinite || state.Part.Type == "TreadSegment" ) return;
		var debris = Piece( state, at, false );
		if ( debris is null ) return;
		// 0.75 of the vehicle's velocity, and pushed away from it and up (+0.5 to the way's up) by 1 m/s at a random place in its box
		var body = debris.GetComponent<Rigidbody>();
		body.Velocity = _vehicle.Velocity * 0.75f;
		var way = (debris.WorldPosition - _vehicle.WorldPosition).Normal;
		way.z += 0.5f;
		var point = at.PointToWorld( state.Part.Size.Mins + state.Part.Size.Size * new Vector3( Game.Random.Float(), Game.Random.Float(), Game.Random.Float() ) );
		body.ApplyImpulseAt( point, way * body.MassOverride * M );
		Gone( debris, nano, shed );
	}

	/// <summary>Debris goes after 30 to 210 s, by the nano rifle at 2 s dissolving; a wreck's burns a third of the time (Component_Fire) for 2 to 10 s.</summary>
	void Gone( VehicleDebris debris, bool nano, bool shed )
	{
		debris.Until = Time.Now + (nano ? 2 : Game.Random.Float( 30, 210 ));
		if ( nano ) MaterialEffects.Apply( debris.GameObject, "reconstructor_shards", 2000, true, debris.WorldPosition );
		else if ( shed && Game.Random.Int( 0, 99 ) <= Burning
			&& (_vehicle.Data.Values.Text( "effects/component_fire" ) ?? "veh_smoke_corpse_generic") is { Length: > 0 } fire && fire != "null" )
		{
			debris.Fire = Scene.GetSystem<EffectSystem>()?.Run( fire, debris.WorldTransform, goes: true, lasts: float.MaxValue );
			debris.FireUntil = Time.Now + Game.Random.Float( 2, 10 );
		}
	}

	/// <summary>
	/// The part on its own (0xB9FF7D–0xBA0A84): a copy of the vehicle's model showing it (and what is on it, if asked); its mass its volume × its material's
	/// density × 0.25, at most 0.3 of the chassis', else 60 kg; friction 0.5, damping 0.1 and 0.25. Null past 500 of them. Ours: a box of what it draws as
	/// its shape; no 1 s fade.
	/// </summary>
	VehicleDebris Piece( State state, Transform at, bool withWhatIsOn )
	{
		if ( _vehicle.Renderer?.Model is not { } model || Scene.GetAllComponents<VehicleDebris>().Count() >= MostDebris ) return null;
		var made = new GameObject( true, $"{_vehicle.GameObject.Name} {state.Part.Name}" );
		made.WorldTransform = at.WithScale( 1 );
		var look = made.AddComponent<SkinnedModelRenderer>();
		look.Model = model;
		look.UseAnimGraph = false;
		look.Tint = _vehicle.Renderer.Tint;
		var debris = made.AddComponent<VehicleDebris>();
		debris.Show( state.Part.Bone, new global::Transform( Vector3.Zero ) );
		if ( withWhatIsOn )
			foreach ( var child in _parts )
				if ( !child.Off && IsUnder( child, state ) && _vehicle.Renderer.SceneModel.GetBoneWorldTransform( child.Part.Bone ) is var placed )
					debris.Show( child.Part.Bone, at.ToLocal( placed ) );
		var box = made.AddComponent<BoxCollider>();
		box.Center = state.Part.Size.Center;
		box.Scale = Vector3.Max( state.Part.Size.Size, Vector3.One );
		box.Friction = 0.5f;
		made.Tags.Add( WorldBuilding.LooseTag );
		var body = made.AddComponent<Rigidbody>();
		float mass = state.Part.Volume * state.Part.Density * 0.25f;
		body.MassOverride = mass > 0 ? MathF.Min( mass, 0.3f * _vehicle.Data.Mass ) : 60;
		body.LinearDamping = 0.1f;
		body.AngularDamping = 0.25f;
		return debris;
	}
}

/// <summary>A part come off a vehicle, or swinging loose on it: a copy of its model showing only that part (and what is on it), which goes after its time.</summary>
public sealed class VehicleDebris : Component
{
	public float Until { get; set; }
	public GuerrillaEffect Fire { get; set; }
	public float FireUntil { get; set; }
	/// <summary>The hinge it swings on, while it does.</summary>
	public PhysicsJoint Joint { get; set; }

	/// <summary>The bones shown, each where it is from this.</summary>
	readonly List<(int Bone, Transform From)> _shown = new();
	SkinnedModelRenderer _look;

	public void Show( int bone, Transform from ) => _shown.Add( (bone, from) );

	public void Hide( int bone )
	{
		for ( int n = _shown.Count - 1; n >= 0; n-- )
			if ( _shown[n].Bone == bone ) _shown.RemoveAt( n );
	}

	protected override void OnPreRender()
	{
		_look ??= GetComponent<SkinnedModelRenderer>();
		if ( !_look.IsValid() || _look.SceneModel is not { } model || !model.IsValid() || _look.Model is null ) return;
		var place = WorldTransform;
		var hidden = place.WithScale( 0 );
		for ( int b = 0; b < _look.Model.BoneCount; b++ ) model.SetBoneWorldTransform( b, hidden );
		foreach ( var (bone, from) in _shown ) model.SetBoneWorldTransform( bone, place.ToWorld( from ) );
	}

	protected override void OnUpdate()
	{
		if ( Fire is not null )
		{
			Fire.Place = WorldTransform.WithScale( 1 );
			if ( Time.Now > FireUntil )
			{
				Fire.Stop();
				Fire = null;
			}
		}
		if ( Time.Now > Until ) GameObject.Destroy();
	}

	protected override void OnDestroy()
	{
		Fire?.Stop();
		Joint?.Remove();
	}
}
