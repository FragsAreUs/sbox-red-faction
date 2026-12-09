using System.Threading.Tasks;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>One of Guerrilla's vehicles: its body is s&amp;box's, its driving is Guerrilla's (see VehicleDynamics).</summary>
public sealed class GuerrillaVehicle : Component, Component.ICollisionListener, IWorldSurface
{
	const float M = VehicleShape.M;

	/// <summary>
	/// What it counts as for shots and sounds (<see cref="HitEffects.Steel"/>). Ours: a part that is a component of its own is of the component's
	/// material in the game (vehicle::get_physical_material RM 0xB972C0, vehicle_component::get_effect_material 0xB65F70), which isn't read.
	/// </summary>
	public (string Material, string Shape)? Surface
	{
		get => HitEffects.Steel( _renderer.IsValid() ? _renderer.Model : null );
		set { }
	}

	public VehicleData Data { get; private set; }
	public VehicleShape Shape { get; private set; }
	/// <summary>Null until it is loaded; CanDrive is false for those without wheels.</summary>
	public VehicleDynamics Dynamics { get; private set; }
	public VehicleBones Bones { get; private set; }
	public List<VehicleTurret> Turrets { get; } = new();
	public VehicleDriver Driver { get; set; }
	/// <summary>What moves it if it is a walker; null for others.</summary>
	public WalkerBody Walker { get; private set; }
	/// <summary>Something it ran into: where, how fast it came at it and went along it (metres a second).</summary>
	public Action<Vector3, float, float> Touched { get; set; }
	/// <summary>Whether it is held until the world under it is there.</summary>
	public bool Waiting { get; private set; } = true;

	SkinnedModelRenderer _renderer;
	Rigidbody _body;
	Collider _collider;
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
	/// <summary>The pieces it touched in the step before and in this one: only a new touch is a hit.</summary>
	HashSet<(WorldBuilding, int)> _touchedBefore = new(), _touching = new();

	/// <summary>
	/// A hit of what is built is taken as Havok adds a contact (rfg_dyn_add_pre_collide_contact, Re-Mars-tered 0x72DDB0), so a body that only goes on
	/// touching or pressing makes none; none under 200 energy or 1 m/s at the place it touches (rfg_dyn_compute_point_collision_energy 0x71C72D,
	/// 0x71C826). Ours: a piece touched in the step before isn't hit again, nor one touched already in this step (Guerrilla adds those up).
	/// </summary>
	const float RamsFrom = 200, RamsSlowest = 1;

	/// <summary>A prop's crash damage is calculate_damage's times this, and taken from this much (havok_collide_mover_damage RM 0x819D20: 0x2642F80, 0x2622720).</summary>
	const float PropTimes = 10, PropDamageFrom = 20;

	/// <summary>
	/// Ours, off unless rfg_tank_turning is 1: tanks turn more readily. Guerrilla damps a tank's spin by its angular_damping/normal_spin_damping, 5
	/// against a rover's 0.25 (hkpVehicleDefaultVelocityDamper, RM 0xF80350), and at full lock a tank goes forward only as it turns, so it pivots at
	/// 10 to 15 degrees a second; with this its turning about its up is damped less (<see cref="VehicleDynamics.TankYawDamping"/>), its pitch and roll as Guerrilla's.
	/// </summary>
	[ConVar( "rfg_tank_turning", ConVarFlags.Saved )]
	public static bool TankTurning { get; set; }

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
		// A walker is on one sphere instead (WalkerBody)
		if ( data.Class == "Walker" )
		{
			// On a child of its own, tagged so that what moves the player passes through it: he meets the parts as they are posed instead
			var hull = new GameObject( true, "hull" );
			hull.Parent = GameObject;
			hull.LocalTransform = new global::Transform( Vector3.Zero );
			hull.Tags.Add( WalkerBody.HullTag );
			_collider = hull.AddComponent<SphereCollider>();
			Walker = AddComponent<WalkerBody>();
		}
		else
		{
			var hulls = AddComponent<ModelCollider>();
			hulls.Model = model;
			_collider = hulls;
		}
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
		LetApart( true );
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
		// A walker's sphere, from him and a metre above him
		if ( Walker is { Ready: true } walker )
		{
			var centre = WorldTransform.PointToWorld( walker.Middle );
			return (MathF.Min( centre.Distance( from ), centre.Distance( from + Vector3.Up * M ) ) - walker.Radius * M) / M;
		}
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
			if ( !there && PlayerWeapons.Tells ) Log.Info( $"{Data.Name} held: {(world.IsValid() && world.HeightAt( WorldPosition ) is null ? "no height map" : "nothing solid")} under it at {WorldPosition / M}" );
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
		float low = Walker is { Ready: true } walker ? walker.Middle.z - walker.Radius * M : Dynamics.Wheels.Count > 0 ? Dynamics.Wheels.Min( x => x.Hardpoint.Y - x.Length - x.Radius ) * M : Shape.Parts.Count > 0 ? Shape.Parts.Min( x => x.Place.Position.z + x.Size.Mins.z ) : 0;
		var hit = Scene.Trace.Ray( WorldPosition + Vector3.Up * 4 * M, WorldPosition + Vector3.Down * 100 * M ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" ).Run();
		if ( !hit.Hit ) return;
		WorldPosition = hit.EndPosition + Vector3.Up * (0.1f * M - low);
		Transform.ClearInterpolation();
	}

	/// <summary>Asleep while it went faster than this, in metres a second, something else put it to sleep, as the physics sleeps a body only once it has about stopped. Ours.</summary>
	const float WakesFrom = 0.1f;

	protected override void OnFixedUpdate()
	{
		// A walker is held where it is made until its sphere is the size of it (WalkerBody)
		if ( Dynamics is null || !_body.IsValid() || Walker is { Ready: false } || WaitForGround() || !_body.PhysicsBody.IsValid() ) return;
		if ( !_inertia )
		{
			var inertia = Dynamics.Inertia * M * M;
			_body.InertiaTensor = new Vector3( inertia.Z, inertia.X, inertia.Y );
			_body.InertiaTensorRotation = Rotation.Identity;
			_inertia = true;
		}
		if ( Driver.IsValid() && Driver.AtWheel ) Dynamics.EngineRuns = true;
		// What isn't a car stops its engine as the driver leaves (vi_request_exit RM 0xBB44D0)
		else if ( Walker is not null ) Dynamics.EngineRuns = false;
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
		if ( PlayerWeapons.Tells ) TellStop();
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
		if ( Walker is { Ready: true } walker && !Wheelless )
		{
			(Dynamics.Velocity, Dynamics.Spin) = walker.Step( Dynamics.Velocity, Time.Delta );
			// Ours: kept upright, as its sphere is turned only about its up
			WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() );
		}
		else if ( Dynamics.CanDrive && !Wheelless ) Dynamics.Step( Time.Delta, Cast );
		else Dynamics.Velocity -= Vec3.UnitY * VehicleDynamics.Gravity * Time.Delta;
		_body.Velocity = _velocity = VehicleShape.FromGame( Dynamics.Velocity );
		_body.AngularVelocity = _spin = VehicleShape.SpinFromGame( Dynamics.Spin );
		(_touchedBefore, _touching) = (_touching, _touchedBefore);
		_touching.Clear();
		RamAhead( Time.Delta );
		if ( _apart.Count > 0 ) LetApart( false );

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
		var ray = Scene.Trace.Ray( start, start + VehicleShape.FromGame( along ) * length ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player" );
		bool Faces( SceneTraceResult hit ) => hit.Hit && !hit.StartedSolid && Vec3.Dot( VehicleShape.ToGame( hit.Normal ) * M, along ) <= -0.5f;
		// The nearest hit mostly is the ground: all of them (an array for each wheel each step) only when it isn't
		var first = ray.Run();
		SceneTraceResult? nearest = Faces( first ) ? first : null;
		if ( nearest is null && first.Hit )
			foreach ( var hit in ray.RunAll() )
				if ( Faces( hit ) && (nearest is null || hit.Fraction < nearest.Value.Fraction) ) nearest = hit;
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
		Bones.BrakeLights = Driver.IsValid() && Driver.AtWheel && Dynamics.Brake > 0.1f;
		Bones.ReverseLights = Driver.IsValid() && Driver.AtWheel && Dynamics.Reversing;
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
		if ( PlayerWeapons.Tells && _touches.Count < 20 ) _touches.Add( Describe( collision.Other.Shape, collision.Other.Body ) );
		Ram( collision );
	}

	/// <summary>What it touched in the last step, for testing.</summary>
	readonly List<string> _touches = new();

	/// <summary>Says what it touched when the last step took most of its speed, for testing.</summary>
	void TellStop()
	{
		float was = _velocity.Length / M, now = _body.Velocity.Length / M;
		if ( was - now > 3 && now < was * 0.75f ) Log.Info( $"{Data.Name} stopped from {was:0.0} to {now:0.0} m/s on {string.Join( "; ", _touches.Distinct() )}" );
		_touches.Clear();
	}

	string Describe( PhysicsShape shape, PhysicsBody body )
	{
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		if ( world?.PieceOf( shape ) is not { } held ) return body?.GameObject?.Name ?? "the ground";
		int part = held.Building.Structure.PartOf( held.Piece );
		if ( part == 0 ) return $"{held.Building.Kind} piece {held.Piece} standing{(held.Building.Structure.IsAnchored( held.Piece ) ? ", anchored" : "")}";
		return $"{held.Building.Kind} piece {held.Piece} loose, {body?.Mass ?? 0:0} kg, {body?.BodyType}{(held.Building.IsDebris( held.Piece ) ? ", debris" : "")}{(body is not null && _apart.ContainsKey( body ) ? ", kept apart" : "")}";
	}

	/// <summary>
	/// What it hit, once s&amp;box has solved the contact: what the look ahead (<see cref="RamAhead"/>) didn't reach. A piece that breaks, or a prop it goes
	/// through, no longer stops it, so it gets back how it went before the step; so does debris it should have gone through.
	/// </summary>
	void Ram( Collision collision )
	{
		if ( Dynamics is null || !_body.IsValid() || Scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world ) return;
		if ( world.PieceOf( collision.Other.Shape ) is not { } held ) return;
		if ( held.Building.Structure.PartOf( held.Piece ) != 0 )
		{
			// Debris it goes through, or what it broke off that was made only now: it hadn't pushed that yet
			bool fresh = _rammed.TryGetValue( (held.Building, held.Piece), out float at ) && Time.Now - at < SharesFor && Time.Now >= at;
			if ( KeepApart( held ) || fresh && Share( held ) ) _keeps = (_velocity, _spin);
			return;
		}
		if ( collision.Other.Body is { BodyType: PhysicsBodyType.Dynamic } ) return;
		if ( Hit( world, held, collision.Other.Shape, collision.Contact.Point, collision.Contact.Normal ) ) _keeps = (_velocity, _spin);
	}

	/// <summary>For how long after it broke a piece off, in seconds, it still pushes it as it was when it broke it, while it is being made. Ours.</summary>
	const float SharesFor = 0.5f;

	/// <summary>
	/// Guerrilla takes a vehicle's hit when Havok adds the contact (rfg_dyn_add_pre_collide_contact, Re-Mars-tered 0x72DDB0) and applies it before the
	/// contact is solved (rfg_dyn_do_collide_post 0x740790, from Havok's post-collide callback), and it takes the contact out once its piece came loose that
	/// frame (its distance set to 1000): what breaks doesn't stop the vehicle, which then meets what came loose as it moves. s&amp;box tells of a contact only
	/// once it has solved it, so (ours) its body is swept along the way it goes in the step to come, and what it will reach is hit first. Only from the
	/// least energy a hit is taken from (<see cref="RamsFrom"/>): what goes slower can't break anything.
	/// </summary>
	/// <summary>What its hits' energy is taken times: its Energy_Scale, a walker's its own (<see cref="WalkerBody.EnergyScale"/>).</summary>
	float EnergyScale => Walker is { Ready: true } walker ? walker.EnergyScale : Data.Values.Number( "energy_scale", 1 );

	void RamAhead( float delta )
	{
		var body = _body.PhysicsBody;
		float speed = _velocity.Length / M;
		if ( Dynamics.Mass * speed * speed / 2 * EnergyScale < RamsFrom ) return;
		if ( Scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world ) return;
		var from = body.Transform;
		var to = from.Position + _velocity * delta + _velocity.Normal * AheadMargin * M;
		if ( !ReachesBuilt( world, body, to - from.Position ) ) return;
		var was = _velocity;
		foreach ( var hit in Scene.Trace.Body( body, from, to ).IgnoreGameObjectHierarchy( GameObject ).RunAll() )
		{
			if ( !hit.Hit || world.PieceOf( hit.Shape ) is not { } held ) continue;
			if ( held.Building.Structure.PartOf( held.Piece ) != 0 ) KeepApart( held );
			else if ( hit.Body is not { BodyType: PhysicsBodyType.Dynamic } ) Hit( world, held, hit.Shape, hit.HitPosition, hit.Normal );
		}
		// What it pushed slowed it
		if ( _velocity != was ) _body.Velocity = _velocity;
	}

	/// <summary>How much further than it goes in a step it looks ahead, in metres. Ours: about where s&amp;box makes a contact before two bodies touch.</summary>
	const float AheadMargin = 0.1f;

	/// <summary>
	/// Ours: whether its box swept the same way reaches anything built. Its body has hundreds of shapes (an ATV's 263), and sweeping them all took 4 ms
	/// a step even reaching nothing; the box, 0.2 ms. The box holds all its body does, so where the box reaches nothing built the body doesn't either.
	/// </summary>
	bool ReachesBuilt( WorldStreamer world, PhysicsBody body, Vector3 by )
	{
		var box = body.GetBounds();
		foreach ( var hit in Scene.Trace.Box( new BBox( box.Mins - box.Center, box.Maxs - box.Center ), box.Center, box.Center + by ).IgnoreGameObjectHierarchy( GameObject ).RunAll() )
			if ( hit.Hit && world.PieceOf( hit.Shape ) is not null ) return true;
		return false;
	}

	/// <summary>
	/// What is built that it hits takes the energy of the hit: half its mass times its speed squared at the place it hits, times its Energy_Scale
	/// (rfg_dyn_compute_point_collision_energy, Re-Mars-tered 0x71C470; what stands has no speed of its own). Loose parts take theirs from their own hits.
	/// A prop held fixed takes that, without Energy_Scale, times CrashDamage, and the vehicle goes on through one it knocks loose (0x824780).
	/// Returns whether it goes on: something came off, or it goes through.
	/// </summary>
	/// <param name="normal">The way the contact faces, if known.</param>
	bool Hit( WorldStreamer world, WorldBuilding.Held held, PhysicsShape shape, Vector3 place, Vector3 normal ) =>
		Hit( world, held, shape, place, _velocity + Vector3.Cross( _spin, place - _body.PhysicsBody.MassCenter ), Dynamics.Mass, normal, Walker is not null );

	/// <summary>A hit by a body of its own (a walker's part, <see cref="WalkerBody"/>): its own mass, in kilograms, and speed where it touches, in inches a second.</summary>
	/// <param name="normal">The way the contact faces: a prop takes the speed along it.</param>
	/// <param name="hull">It is a walker's sphere, which meets no props (WALKER_HULL).</param>
	public bool Hit( WorldStreamer world, WorldBuilding.Held held, PhysicsShape shape, Vector3 place, Vector3 velocity, float mass, Vector3 normal, bool hull = false )
	{
		var speed = velocity / M;
		float energy = mass * speed.LengthSquared / 2;
		var key = (held.Building, held.Piece);
		if ( held.Building.Thing.Prop is not null && hull || !_touching.Add( key ) || _touchedBefore.Contains( key ) ) return false;
		if ( _rammed.Count > 200 ) _rammed.Clear();
		if ( held.Building.Thing.Prop is not null )
		{
			// havok_collide_mover_damage (RM 0x819D20): calculate_damage's 0.0004 x its mass x the closing speed along the contact squared (0x80F570),
			// times 10, from 20 on; nothing of its energy scale (props-crash-re.md)
			float closing = normal.LengthSquared > 0.01f ? MathF.Abs( speed.Dot( normal.Normal ) ) : speed.Length;
			float damage = CrashDamage * PropTimes * mass * closing * closing;
			if ( damage < PropDamageFrom ) return false;
			_rammed[key] = Time.Now;
			Impact( held, place, speed.Length, energy );
			bool through = PropDamage.Rammed( world, shape, damage, Driver.IsValid() ? Driver.GameObject : null ) == true;
			if ( PlayerWeapons.Tells ) Log.Info( $"{Data.Name} hit {held.Building.Kind} at {closing:0.0} m/s: damage {damage:0}{(through ? ", goes through" : "")}" );
			return through;
		}
		if ( speed.LengthSquared < RamsSlowest * RamsSlowest ) return false;
		energy *= EnergyScale;
		if ( energy < RamsFrom ) return false;
		_rammed[key] = Time.Now;
		Impact( held, place, speed.Length, energy );
		float off = held.Building.Struck( held.Piece, place, energy, speed.Normal, Data.Values.Yes( "force_break_links" ) );
		if ( PlayerWeapons.Tells ) Log.Info( $"{Data.Name} hit {held.Building.Kind} piece {held.Piece} at {speed.Length:0.0} m/s: {energy:0}{(off > 0 ? $", {off:0} kg came off" : "")}" );
		if ( off <= 0 ) return false;
		// What came off is debris it goes through, or it pushes it; it is often made at once, where it was
		if ( !KeepApart( held ) ) Share( held );
		return true;
	}

	/// <summary>
	/// Ours: a hit taken before s&amp;box's contact (<see cref="RamAhead"/>) is heard and felt as one: often nothing is left to touch once it broke, and
	/// s&amp;box tells of no contact. Its own impact (<see cref="Touched"/>: its sound, and the camera's shake) and what it hit's material's "impact"
	/// (hit_effects, by the hit's energy, as a loose part's collisions are).
	/// </summary>
	void Impact( WorldBuilding.Held held, Vector3 place, float speed, float energy )
	{
		Touched?.Invoke( place, speed, 0 );
		var piece = held.Building.Structure.File.Pieces[held.Piece];
		if ( HitEffectLists.Now is { } lists && lists.SizeOf( piece.Material, "impact", energy ) is >= 0 and var size )
			Scene.GetSystem<HitEffects>()?.Happens( piece.Material, "impact", size, piece.Shape, place, volume: (speed * speed / 100).Clamp( 0, 1 ) );
	}

	/// <summary>
	/// It pushes what came off as Guerrilla's solve of their contact would: the two go on along the way it hit at the speed they share, the vehicle
	/// counted Collision_Mass_Scalar times as heavy while the player drives it from 10 mph on. That is havok_collide_vehicle_mover_mass_changer
	/// (Re-Mars-tered 0x81B000): the vehicle's inverse mass times 1 / extra_mass_value against a mover that isn't fixed or keyframed, from 4.4704 m/s
	/// (0x12F8EDC); extra_mass_value is Collision_Mass_Scalar if over 1 (automobile_reset_handling_for_ai 0xB733F0, as he gets into the driver's
	/// seat: set_enter_complete 0xBB5665), else there is none. Ours: done at once instead of by s&amp;box, which would push the part against the ground
	/// it stood in and what it came off; the vehicle's turning is left as it was. Returns whether it pushed it.
	/// </summary>
	bool Share( WorldBuilding.Held held )
	{
		if ( held.Building.BodyOf( held.Piece ) is not { BodyType: PhysicsBodyType.Dynamic } body ) return false;
		// Its own velocity, not the point's: with the spin a flipping car's point read 1989 m/s, and taking that off threw it at 214 m/s
		var at = _velocity;
		float along = at.Length;
		if ( along <= 0 ) return false;
		var way = at / along;
		float heavy = Driver.IsValid() && Driver.AtWheel && _velocity.Length / M >= 4.4704f ? MathF.Max( 1, Data.Values.Number( "collision_mass_scalar", 1 ) ) : 1;
		float mass = Dynamics.Mass * heavy, its = body.Velocity.Dot( way ), shared = (mass * along + body.Mass * its) / (mass + body.Mass);
		if ( shared >= along ) return false;
		body.Velocity += way * (shared - its);
		_velocity -= way * (along - shared);
		if ( PlayerWeapons.Tells ) Log.Info( $"{Data.Name} pushes {held.Building.Kind} piece {held.Piece}, {body.Mass:0} kg, as {mass:0} kg: {along / M:0.0} to {shared / M:0.0} m/s" );
		return true;
	}

	/// <summary>The debris it goes through, each kept apart from it while it is within so many metres.</summary>
	readonly Dictionary<PhysicsBody, Sandbox.Physics.PhysicsJoint> _apart = new();
	const float ApartWithin = 30;

	/// <summary>
	/// It goes through debris (<see cref="WorldBuilding.IsDebris"/>), which Guerrilla's vehicles don't collide with. Ours: s&amp;box's layers are by objects'
	/// tags and a loose part has none, so the two are joined by a rope too long to pull, with collisions between them off. Returns whether it was new.
	/// </summary>
	bool KeepApart( WorldBuilding.Held held )
	{
		if ( !held.Building.IsDebris( held.Piece ) || held.Building.BodyOf( held.Piece ) is not { } body || _apart.ContainsKey( body ) ) return false;
		if ( _apart.Count > 0 ) LetApart( false );
		var joint = Sandbox.Physics.PhysicsJoint.CreateLength( Sandbox.Physics.PhysicsPoint.Local( _body.PhysicsBody ), Sandbox.Physics.PhysicsPoint.Local( body ), ApartWithin * 2 * M );
		joint.Collisions = false;
		_apart[body] = joint;
		if ( PlayerWeapons.Tells ) Log.Info( $"{Data.Name} goes through {held.Building.Kind} piece {held.Piece}, {body.Mass:0} kg" );
		return true;
	}

	/// <summary>Takes away the ropes to debris that is gone or far, or all of them.</summary>
	void LetApart( bool all )
	{
		foreach ( var (body, joint) in _apart.ToList() )
		{
			if ( !all && body.IsValid() && body.Position.Distance( WorldPosition ) < ApartWithin * M ) continue;
			if ( body.IsValid() ) joint.Remove();
			_apart.Remove( body );
		}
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
