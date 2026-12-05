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
		return true;
	}

	protected override void OnDestroy()
	{
		_tracks?.Clear();
		foreach ( var turret in Turrets ) turret.Clear();
	}

	/// <summary>How fast it goes, in s&amp;box's units a second.</summary>
	public Vector3 Velocity => _body.IsValid() ? _body.Velocity : Vector3.Zero;

	/// <summary>A place on it in the world.</summary>
	public Transform At( VehicleShape.Tag tag ) => WorldTransform.ToWorld( Bones.Place( tag ) );

	/// <summary>How far away its nearest side is, in metres.</summary>
	public float Distance( Vector3 from )
	{
		if ( !_collider.IsValid() ) return float.MaxValue;
		return MathF.Min( _collider.FindClosestPoint( from ).Distance( from ), _collider.FindClosestPoint( from + Vector3.Up * M ).Distance( from + Vector3.Up * M ) ) / M;
	}

	/// <summary>Waits for the world below it, then stands on it.</summary>
	bool WaitForGround()
	{
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		bool there = !world.IsValid() || world.HeightAt( WorldPosition ) is not null;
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
		if ( !Driver.IsValid() || !Driver.Drives ) Dynamics.LeaveControls();
		Dynamics.EngineRuns = Driver.IsValid() && Driver.Drives;

		var turn = WorldRotation;
		Dynamics.Position = VehicleShape.ToGame( WorldPosition );
		Dynamics.Right = VehicleShape.ToGame( turn.Right ) * M;
		Dynamics.Up = VehicleShape.ToGame( turn.Up ) * M;
		Dynamics.Forward = VehicleShape.ToGame( turn.Forward ) * M;
		Dynamics.Velocity = VehicleShape.ToGame( _body.Velocity );
		Dynamics.Spin = VehicleShape.SpinToGame( _body.AngularVelocity );
		if ( Dynamics.CanDrive ) Dynamics.Step( Time.Delta, Cast );
		else Dynamics.Velocity -= Vec3.UnitY * VehicleDynamics.Gravity * Time.Delta;
		_body.Velocity = VehicleShape.FromGame( Dynamics.Velocity );
		_body.AngularVelocity = VehicleShape.SpinFromGame( Dynamics.Spin );

		float friction = 0.03f * Dynamics.BodyFriction;
		if ( friction != _friction ) _collider.Friction = _friction = friction;
	}

	/// <summary>What a wheel stands on.</summary>
	VehicleDynamics.Ground? Cast( Vec3 from, Vec3 along, float length, float radius, int wheel )
	{
		var start = VehicleShape.FromGame( from );
		var hit = Scene.Trace.Sphere( radius * M, start, start + VehicleShape.FromGame( along ) * length ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" ).Run();
		if ( !hit.Hit ) return null;
		// Sunk into the ground, which faces up: a wheel that points elsewhere, as one on a car on its roof, stands on none of it
		if ( hit.StartedSolid ) return new VehicleDynamics.Ground( 0, from + along * radius, Vec3.UnitY, 1 );
		return new VehicleDynamics.Ground( hit.Fraction, VehicleShape.ToGame( hit.HitPosition ), VehicleShape.ToGame( hit.Normal ) * M, 1 );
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
