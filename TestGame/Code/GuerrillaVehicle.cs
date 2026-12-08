using System.Threading.Tasks;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>One of Guerrilla's vehicles: its body is s&amp;box's, its driving is Guerrilla's (see VehicleDynamics).</summary>
public sealed class GuerrillaVehicle : Component, Component.ICollisionListener
{
	const float M = VehicleShape.M;

	public VehicleData Data { get; private set; }
	public VehicleShape Shape { get; private set; }
	/// <summary>Null until it is loaded; CanDrive is false for those without wheels.</summary>
	public VehicleDynamics Dynamics { get; private set; }
	public VehicleBones Bones { get; private set; }
	public List<VehicleTurret> Turrets { get; } = new();
	public VehicleDriver Driver { get; set; }
	/// <summary>Something it ran into: where, how fast it came at it and went along it (metres a second).</summary>
	public Action<Vector3, float, float> Touched { get; set; }
	/// <summary>Whether it is held until the world under it is there.</summary>
	public bool Waiting { get; private set; } = true;

	SkinnedModelRenderer _renderer;
	Rigidbody _body;
	ModelCollider _collider;
	VehicleTracks _tracks;
	float _friction = -1;
	bool _inertia, _stood;
	/// <summary>How fast it went and turned before the last step, which is how it came at what it hit.</summary>
	Vector3 _velocity, _spin;
	/// <summary>What explosions did to it since the last step, by Guerrilla's axes: kilogram metres a second at its centre of mass, kilogram metres² a second about it.</summary>
	Vec3 _blasted, _turned;
	/// <summary>How fast it goes and turns after it broke what it hit, from the next step.</summary>
	(Vector3 Velocity, Vector3 Spin)? _keeps;
	/// <summary>What of a crash's energy a prop takes as damage: tweak_table.xtbl's Collision_damage_multiplier (havok_collision_calculate_damage, 0x80F570).</summary>
	const float CrashDamage = 0.0004f;
	/// <summary>When it last hit each piece of what is built.</summary>
	readonly Dictionary<(WorldBuilding, int), float> _rammed = new();

	/// <summary>
	/// Hits of what is built are taken once each tenth of a second, and from so much energy (rfg_dyn_add_pre_collide_contact, Re-Mars-tered 0x72DDB0;
	/// the least is read in Armageddon's exe, 0x10FDB74, whose steps are Guerrilla's).
	/// </summary>
	const float RamsEvery = 0.1f, RamsFrom = 100;

	/// <summary>Whether he who drives aims its other turrets as well, for testing.</summary>
	[ConVar( "rfg_vehicle_gunner" )]
	public static bool Gunner { get; set; }

	/// <summary>"rfg_vehicle minrover" puts a vehicle some metres before the player, "off" takes them all away; without a name it lists them.</summary>
	[ConCmd( "rfg_vehicle" )]
	public static void Spawn( string name = "" )
	{
		if ( !Game.IsPlaying || !Game.ActiveScene.IsValid() ) return;
		if ( name == "off" )
		{
			foreach ( var vehicle in Game.ActiveScene.GetAllComponents<GuerrillaVehicle>().ToList() ) vehicle.GameObject.Destroy();
			return;
		}
		_ = SpawnOne( Game.ActiveScene, name );
	}

	static async Task SpawnOne( Scene scene, string name )
	{
		var list = await VehicleData.Load();
		if ( list is null )
		{
			Log.Warning( "rfg_vehicle: the mount has no vehicles" );
			return;
		}
		if ( name == "" || list.Find( name ) is not { } data )
		{
			Log.Info( $"rfg_vehicle: {string.Join( ", ", list.Vehicles.Values.Where( x => x.Class == "Automobile" ).Select( x => x.Name ) )}; without driving yet: {string.Join( ", ", list.Vehicles.Values.Where( x => x.Class != "Automobile" ).Select( x => x.Name ) )}" );
			return;
		}
		var player = scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		var camera = scene.Camera;
		if ( !camera.IsValid() ) return;
		float heading = camera.WorldRotation.Yaw();
		var from = player.IsValid() && !player.Flying ? player.WorldPosition : camera.WorldPosition;
		await Make( scene, data, from + Rotation.FromYaw( heading ).Forward * 8 * M, heading + 90 );
	}

	/// <summary>Puts one on the ground at a place.</summary>
	public static async Task<GuerrillaVehicle> Make( Scene scene, VehicleData data, Vector3 place, float heading )
	{
		var made = new GameObject( true, data.Name );
		made.Tags.Add( "rfgtest" );
		made.Tags.Add( "vehicle" );
		made.WorldPosition = place;
		made.WorldRotation = Rotation.FromYaw( heading );
		var vehicle = made.AddComponent<GuerrillaVehicle>();
		if ( await vehicle.Load( data ) ) return vehicle;
		Log.Warning( $"{data.Name} can't be loaded" );
		if ( made.IsValid() ) made.Destroy();
		return null;
	}

	async Task<bool> Load( VehicleData data )
	{
		Data = data;
		var model = await Model.LoadAsync( data.Model );
		var shape = await VehicleShape.Load( data.Model );
		if ( !this.IsValid() || shape is null || model is null || model.IsError ) return false;
		Shape = shape;
		Dynamics = new VehicleDynamics( data, shape );
		Bones = new VehicleBones( shape, Dynamics ) { Bigger = data.Values.Number( "enlarged_wheel_radius" ) };

		_renderer = AddComponent<SkinnedModelRenderer>();
		_renderer.Model = model;
		_renderer.UseAnimGraph = false;
		_collider = AddComponent<ModelCollider>();
		_collider.Model = model;
		_collider.Elasticity = 0;
		_body = AddComponent<Rigidbody>();
		_body.Gravity = false;
		_body.LinearDamping = 0;
		_body.AngularDamping = 0;
		_body.MassOverride = Dynamics.Mass;
		_body.OverrideMassCenter = true;
		_body.MassCenterOverride = VehicleShape.FromGame( Dynamics.CentreOfMass );
		_body.CollisionEventsEnabled = true;
		_body.CollisionUpdateEventsEnabled = true;
		_body.MotionEnabled = false;

		if ( shape.Tracks.Count > 0 )
		{
			var link = await Model.LoadAsync( $"{data.Model}/link.vmdl" );
			if ( !this.IsValid() ) return false;
			if ( link is not null && !link.IsError ) _tracks = new VehicleTracks( shape, link );
		}
		foreach ( var mount in data.Mounts )
		{
			if ( !data.Of.Turrets.TryGetValue( mount.Turret, out var row ) ) continue;
			var turret = new VehicleTurret( this, mount, row );
			Turrets.Add( turret );
			await turret.Load();
			if ( !this.IsValid() ) return false;
		}
		// The model may have turrets the vehicle hasn't
		foreach ( var part in shape.Parts )
			if ( part.Type == "Turret" && !Turrets.Any( x => x.Has( part ) ) ) Bones.Hide( part.Bone );
		AddComponent<VehicleSounds>();
		AddComponent<VehicleHealth>();
		return true;
	}

	protected override void OnDestroy()
	{
		_tracks?.Clear();
		foreach ( var turret in Turrets ) turret.Clear();
	}

	/// <summary>How fast it goes, in s&amp;box's units a second.</summary>
	public Vector3 Velocity => _body.IsValid() ? _body.Velocity : Vector3.Zero;

	/// <summary>What draws it.</summary>
	public SkinnedModelRenderer Renderer => _renderer;

	/// <summary>Its wheels are gone (a wreck, VehicleParts): it lies on its body, its wheels no longer hold it up.</summary>
	public bool Wheelless { get; set; }

	/// <summary>The nearest place on its box, which turns with it; null while it isn't loaded.</summary>
	public Vector3? NearestOnBox( Vector3 from )
	{
		if ( !_renderer.IsValid() || _renderer.Model is not { } model ) return null;
		return WorldTransform.PointToWorld( model.Bounds.ClosestPoint( WorldTransform.PointToLocal( from ) ) );
	}

	/// <summary>The middle of its box.</summary>
	public Vector3 Middle => _renderer.IsValid() && _renderer.Model is { } model ? WorldTransform.PointToWorld( model.Bounds.Center ) : WorldPosition;

	/// <summary>
	/// An explosion pushes it at its centre of mass and turns it, in kilogram metres a second and kilogram metres² a second (vehicle_process_explosion_hit,
	/// Re-Mars-tered 0xBC2AD0: Havok's linear and angular impulses).
	/// </summary>
	public void Blast( Vector3 impulse, Vector3 turn )
	{
		_blasted += VehicleShape.ToGame( impulse ) * M;
		_turned += VehicleShape.SpinToGame( turn );
	}

	/// <summary>A place on it in the world.</summary>
	public Transform At( VehicleShape.Tag tag ) => WorldTransform.ToWorld( Bones.Place( tag ) );

	/// <summary>How far a vehicle's box may be for <see cref="Distance"/> to find its nearest side, in metres.</summary>
	const float FarOff = 10;

	/// <summary>
	/// How far away its nearest side is, in metres; past <see cref="FarOff"/> from its body's box, how far the box is. Ours: the nearest point of its
	/// shape is slow to find, and the use prompts asked it of every vehicle about several times a frame (3 ms a frame with the safehouses' cars).
	/// </summary>
	public float Distance( Vector3 from )
	{
		if ( !_collider.IsValid() ) return float.MaxValue;
		if ( _body.IsValid() && _body.PhysicsBody is { } physics && physics.IsValid() && physics.GetBounds() is var box
			&& MathF.Min( box.ClosestPoint( from ).Distance( from ), box.ClosestPoint( from + Vector3.Up * M ).Distance( from + Vector3.Up * M ) ) is var boxed && boxed > FarOff * M )
			return boxed / M;
		return MathF.Min( _collider.FindClosestPoint( from ).Distance( from ), _collider.FindClosestPoint( from + Vector3.Up * M ).Distance( from + Vector3.Up * M ) ) / M;
	}

	/// <summary>Waits for the world below it, then stands on it.</summary>
	bool WaitForGround()
	{
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		// Ours: the ground is solid only near the viewer (WorldStreamer.SolidWithin), so it waits until something is under it, not only the height map
		bool there = !world.IsValid() || world.HeightAt( WorldPosition ) is not null && Scene.Trace.Ray( WorldPosition + Vector3.Up * 4 * M, WorldPosition + Vector3.Down * 100 * M ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" ).Run().Hit;
		if ( !Waiting )
		{
			// The world went away from under it
			if ( !there ) Waiting = true;
		}
		else if ( there && (!world.IsValid() || world.Waiting == 0 || Driver.IsValid()) )
		{
			Waiting = false;
			if ( !_stood ) Stand();
		}
		if ( _body.MotionEnabled == Waiting )
		{
			_body.MotionEnabled = !Waiting;
			_inertia = false;
		}
		return Waiting;
	}

	/// <summary>Puts it on its wheels.</summary>
	void Stand()
	{
		_stood = true;
		float low = Dynamics.Wheels.Count > 0 ? Dynamics.Wheels.Min( x => x.Hardpoint.Y - x.Length - x.Radius ) * M : Shape.Parts.Count > 0 ? Shape.Parts.Min( x => x.Place.Position.z + x.Size.Mins.z ) : 0;
		var hit = Scene.Trace.Ray( WorldPosition + Vector3.Up * 4 * M, WorldPosition + Vector3.Down * 100 * M ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" ).Run();
		if ( !hit.Hit ) return;
		WorldPosition = hit.EndPosition + Vector3.Up * (0.1f * M - low);
		Transform.ClearInterpolation();
	}

	/// <summary>Asleep while it went faster than this, in metres a second, something else put it to sleep, as the physics sleeps a body only once it has about stopped. Ours.</summary>
	const float WakesFrom = 0.1f;

	protected override void OnFixedUpdate()
	{
		if ( Dynamics is null || !_body.IsValid() || WaitForGround() || !_body.PhysicsBody.IsValid() ) return;
		if ( !_inertia )
		{
			var inertia = Dynamics.Inertia * M * M;
			_body.InertiaTensor = new Vector3( inertia.Z, inertia.X, inertia.Y );
			_body.InertiaTensorRotation = Rotation.Identity;
			_inertia = true;
		}
		if ( Driver.IsValid() && Driver.Drives ) Dynamics.EngineRuns = true;
		else Dynamics.LeaveControls();
		// Ours: a loose part put to sleep (WorldBuilding.Rest) puts to sleep what shares its island, as this does debris it is roped to, however fast it goes
		if ( _body.PhysicsBody.Sleeping && _velocity.Length > WakesFrom * M )
		{
			_body.PhysicsBody.Sleeping = false;
			(_body.Velocity, _body.AngularVelocity) = (_velocity, _spin);
		}


		var turn = WorldRotation;
		Dynamics.Position = VehicleShape.ToGame( WorldPosition );
		Dynamics.Right = VehicleShape.ToGame( turn.Right ) * M;
		Dynamics.Up = VehicleShape.ToGame( turn.Up ) * M;
		Dynamics.Forward = VehicleShape.ToGame( turn.Forward ) * M;
		Dynamics.Velocity = VehicleShape.ToGame( _body.Velocity );
		Dynamics.Spin = VehicleShape.SpinToGame( _body.AngularVelocity );
		if ( _keeps is { } keeps )
		{
			Dynamics.Velocity = VehicleShape.ToGame( keeps.Velocity );
			Dynamics.Spin = VehicleShape.SpinToGame( keeps.Spin );
			_keeps = null;
		}
		if ( _blasted != Vec3.Zero || _turned != Vec3.Zero )
		{
			Dynamics.Blast( _blasted, _turned );
			_blasted = _turned = Vec3.Zero;
		}
		if ( Dynamics.CanDrive && !Wheelless ) Dynamics.Step( Time.Delta, Cast );
		else Dynamics.Velocity -= Vec3.UnitY * VehicleDynamics.Gravity * Time.Delta;
		_body.Velocity = _velocity = VehicleShape.FromGame( Dynamics.Velocity );
		_body.AngularVelocity = _spin = VehicleShape.SpinFromGame( Dynamics.Spin );

		float friction = 0.03f * Dynamics.BodyFriction;
		if ( friction != _friction ) _collider.Friction = _friction = friction;
	}

	/// <summary>
	/// What a wheel stands on: Guerrilla's wheels cast rays (hk_custom_vehicle_raycast_wheel_collide::castSingleWheel, RM 0xBA7C80; only MarsRover1's
	/// casts a sphere, which ours doesn't), keeping the nearest hit that faces back up the ray (its collector, 0xB74AB0). Ours: a ray that starts inside
	/// something has nothing there; the ground's friction is 1 (Guerrilla's is its surface's, calcSingleWheelGroundFriction 0xB63DF0, not read).
	/// </summary>
	VehicleDynamics.Ground? Cast( Vec3 from, Vec3 along, float length, float radius, int wheel )
	{
		var start = VehicleShape.FromGame( from );
		SceneTraceResult? nearest = null;
		foreach ( var hit in Scene.Trace.Ray( start, start + VehicleShape.FromGame( along ) * length ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" ).RunAll() )
			if ( hit.Hit && !hit.StartedSolid && Vec3.Dot( VehicleShape.ToGame( hit.Normal ) * M, along ) <= -0.5f && (nearest is null || hit.Fraction < nearest.Value.Fraction) ) nearest = hit;
		if ( nearest is not { } ground ) return null;
		return new VehicleDynamics.Ground( ground.Fraction, VehicleShape.ToGame( ground.HitPosition ), VehicleShape.ToGame( ground.Normal ) * M, 1 );
	}

	/// <summary>How far down the ground is for a track's wheel, 0 to 1.</summary>
	float? CastTrack( Vector3 from, Vector3 to )
	{
		var hit = Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" ).Run();
		return hit.Hit && !hit.StartedSolid ? hit.Fraction : null;
	}

	protected override void OnUpdate()
	{
		if ( Dynamics is null ) return;
		Bones.Update( WorldTransform, Time.Delta, CastTrack );
		foreach ( var turret in Turrets ) turret.Update( Time.Delta );
		Bones.BrakeLights = Driver.IsValid() && Driver.Drives && Dynamics.Brake > 0.1f;
		Bones.ReverseLights = Driver.IsValid() && Driver.Drives && Dynamics.Reversing;
	}

	/// <summary>Puts the model's bones where the parts are.</summary>
	public void Pose()
	{
		if ( Bones is null || !_renderer.IsValid() || _renderer.SceneModel is not { } model || !model.IsValid() ) return;
		Bones.Pose( model, WorldTransform );
		_tracks?.Update( Scene.SceneWorld, Bones, WorldTransform, Time.Delta );
		foreach ( var turret in Turrets ) turret.Pose( Scene.SceneWorld );
	}

	void ICollisionListener.OnCollisionStart( Collision collision ) => Touch( collision );
	void ICollisionListener.OnCollisionUpdate( Collision collision ) => Touch( collision );
	void ICollisionListener.OnCollisionStop( CollisionStop collision ) { }

	void Touch( Collision collision )
	{
		var contact = collision.Contact;
		float into = MathF.Abs( contact.NormalSpeed ) / M;
		var speed = contact.Speed / M;
		float along = (speed - contact.Normal * speed.Dot( contact.Normal )).Length;
		Touched?.Invoke( contact.Point, into, along );
		Ram( collision );
	}

	/// <summary>
	/// What is built that it hits takes the energy of the hit: half its mass times its speed squared, times its Energy_Scale
	/// (rfg_dyn_compute_point_collision_energy, Re-Mars-tered 0x71C470; what stands has no speed of its own). Loose parts take theirs from their own hits.
	/// A prop held fixed takes that, without Energy_Scale, times CrashDamage. Guerrilla breaks a piece before the contact is solved
	/// (rfg_dyn_add_pre_collide_contact, 0x72DDB0), so the vehicle meets it loose, and it drops the contact with a prop it knocks loose: s&amp;box has solved
	/// the contact by now, so (ours) the vehicle gets back how it went before, less what the piece that came off took of it along the hit.
	/// </summary>
	void Ram( Collision collision )
	{
		if ( Dynamics is null || !_body.IsValid() || Scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world ) return;
		if ( world.PieceOf( collision.Other.Shape ) is not { } held || collision.Other.Body is { BodyType: PhysicsBodyType.Dynamic } ) return;
		var place = collision.Contact.Point;
		var speed = (_velocity + Vector3.Cross( _spin, place - _body.PhysicsBody.MassCenter )) / M;
		float energy = Dynamics.Mass * speed.LengthSquared / 2;
		var key = (held.Building, held.Piece);
		if ( _rammed.TryGetValue( key, out float at ) && Time.Now - at < RamsEvery && Time.Now >= at ) return;
		if ( _rammed.Count > 200 ) _rammed.Clear();
		if ( held.Building.Thing.Prop is not null )
		{
			if ( energy * CrashDamage < 1 ) return;
			_rammed[key] = Time.Now;
			bool through = PropDamage.Rammed( world, collision.Other.Shape, energy * CrashDamage, Driver.IsValid() ? Driver.GameObject : null ) == true;
			if ( PlayerWeapons.Tells ) Log.Info( $"{Data.Name} hit {held.Building.Kind} at {speed.Length:0.0} m/s: damage {energy * CrashDamage:0}{(through ? ", goes through" : "")}" );
			if ( through ) _keeps = (_velocity, _spin);
			return;
		}
		energy *= Data.Values.Number( "energy_scale", 1 );
		if ( energy < RamsFrom ) return;
		_rammed[key] = Time.Now;
		float off = held.Building.Struck( held.Piece, place, energy, speed.Normal );
		if ( PlayerWeapons.Tells ) Log.Info( $"{Data.Name} hit {held.Building.Kind} piece {held.Piece} at {speed.Length:0.0} m/s: {energy:0}{(off > 0 ? $", {off:0} kg came off" : "")}" );
		if ( off <= 0 ) return;
		// It shares what it had along the hit with what came off, as if five times as heavy from 10 mph on (havok_collide_vehicle_mover_mass_changer,
		// Re-Mars-tered 0x81B000: the vehicle's inverse mass times 0.2 against a mover that isn't fixed, from 4.4704 m/s at 0x12F8EDC)
		var normal = collision.Contact.Normal.Normal;
		float heavy = _velocity.Length / M >= 4.4704f ? 5 : 1;
		_keeps = (_velocity - normal * _velocity.Dot( normal ) * (off / (Dynamics.Mass * heavy + off)), _spin);
	}
}

/// <summary>Poses the vehicles after the animations, and lets the player get into them.</summary>
public sealed class VehicleSystem : GameObjectSystem<VehicleSystem>
{
	public VehicleSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.UpdateBones, 40, Pose, "Pose vehicles" );
		Listen( Stage.StartUpdate, 0, AddDrivers, "Add drivers" );
	}

	void Pose()
	{
		if ( Scene.IsEditor ) return;
		foreach ( var vehicle in Scene.GetAllComponents<GuerrillaVehicle>() ) vehicle.Pose();
	}

	void AddDrivers()
	{
		if ( Scene.IsEditor || !Scene.GetAllComponents<GuerrillaVehicle>().Any() ) return;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>().ToList() ) player.GetOrAddComponent<VehicleDriver>();
	}
}
