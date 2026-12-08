using System.Globalization;
using System.Threading.Tasks;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// A walker (vehicles.xtbl class Walker: the civilian walkers, the small mining walkers, the flamer) as Guerrilla moves one (walker-re.md):
/// its parts follow the bones of its own skeleton (Rig, its .rig_pc), posed by its animation set (Anim_set) as a character is, each part on the
/// bone of its name; it goes as fast as its looping clips' root tracks say (walker_process_movement_presim RM 0xBB83A0) the way its stick
/// points, on one sphere it has instead of its parts' shapes (walker_build 0xBAD320), and turns to where its driver looks. Empty it crouches.
/// Ours: no feet on the ground (wik_joint), steps, attacks, ramming or jets yet; the parts aren't bodies of their own; the stance comes
/// from the rig's bind pose turned as the parts are (each part's place over its bone's).
/// </summary>
public sealed class WalkerBody : Component
{
	const float M = VehicleShape.M;

	/// <summary>How each kind is driven (walker::stream RM 0xBB05F6): the civilian walkers and the flamer face where the camera looks and walk along
	/// one of their four ways; the small ones turn to where the stick points and only walk forwards.</summary>
	enum Kinds { Civilian, Small, Flamer }

	static readonly string[] s_states = { "stand", "walk", "walk back", "walk left", "walk right", "shuffle left state", "shuffle right state", "crouch" };
	static readonly string[] s_actions = { "stand to crouch", "crouch to stand", "vehicle exit main", "takeoff" };

	GuerrillaVehicle _vehicle;
	Kinds _kind;
	AnimationMixer _mixer;
	Transform[] _local = Array.Empty<Transform>(), _world = Array.Empty<Transform>();
	readonly List<(VehicleShape.Part Part, int Bone, Transform AtRest, Transform RigToPart)> _parts = new();
	/// <summary>The rig's ground, its origin, in the vehicle's axes.</summary>
	Transform _rigToVehicle;
	/// <summary>Where the rig's bone 1 (its pelvis) is at rest, which the chassis follows.</summary>
	Vector3 _hips;
	/// <summary>The hydraulics: each on the part it hangs on in the vehicle's file, aimed at its other half on the next part.</summary>
	readonly List<(VehicleShape.Part Part, VehicleShape.Part On, VehicleShape.Part Other, VehicleShape.Part OtherOn)> _hydraulics = new();
	/// <summary>The chassis and the parts as bodies of their own (see <see cref="MakeBodies"/>).</summary>
	readonly List<(GameObject Body, VehicleShape.Part Part)> _bodies = new();
	GameObject _chassis;
	/// <summary>The tag of those bodies: the collision rules keep them off the walker's sphere and each other (Collision.config).</summary>
	public const string PartTag = "walkerpart";
	/// <summary>Ours: a part of less than this many cubic metres (its fingers, pistons and guards) has no body: driven where they are posed and
	/// never giving way, the small ones caged what they met (a piece of 3.5 t stuck in a hand and its fingers).</summary>
	const float SmallestBody = 0.1f;
	/// <summary>
	/// The tag of its sphere. Ours: the player's movement passes through it (crouched, the walker is far lower than its sphere's top, an unseen dome he
	/// would stand on), meeting the parts' bodies instead; its parts' bodies don't meet it (Collision.config).
	/// </summary>
	public const string HullTag = "walkerhull";
	/// <summary>The stick as the walker takes it (input_velocity +0x6F58, +0x6F60): across, to the right, and ahead.</summary>
	float _x, _z;
	float _stickAhead, _stickSide, _looks;
	/// <summary>Which way it goes (steering_vector), flat in the world; how much (its blend input).</summary>
	Vector3 _steering;
	float _input;
	string _state = "crouch";
	bool _occupied;
	float _turnRate;
	/// <summary>What its feet sound like on what (its Rig/Footsteps), and the clip heard and how far through it.</summary>
	Footsteps _feet;
	AnimationClip _heard;
	float _heardAt;
	string _heardState;
	readonly Dictionary<AnimationClip, float> _acts = new();

	/// <summary>How fast it wants to go and how fast it rises, in metres a second, for its engine's sound (vehicle_audio_engine_update RM 0xB968D0).</summary>
	public float Wanted { get; private set; }

	/// <summary>Whether its animations have loaded and it can be driven.</summary>
	public bool Ready { get; private set; }

	/// <summary>The radius of its sphere, in metres: 2.5 the civilian walkers', 1.6 the small ones', 1.75 the flamer's (walker_build 0xBAD320).</summary>
	public float Radius => _kind switch { Kinds.Small => 1.6f, Kinds.Flamer => 1.75f, _ => 2.5f };

	/// <summary>Where its sphere's middle is, in the vehicle's axes: its radius above the rig's ground, the civilian's 1.4 m ahead.</summary>
	public Vector3 Middle => _rigToVehicle.PointToWorld( new Vector3( _kind == Kinds.Civilian ? 1.4f * M : 0, 0, Radius * M ) );

	protected override void OnStart()
	{
		_vehicle = GetComponent<GuerrillaVehicle>();
		// By name, as walker::stream takes the small ones (walker_min, _min2, _min3); the flamer by a flag of its info (+0x4B8 bit 4), ours by name
		var name = _vehicle.Data.Name;
		_kind = name.StartsWith( "walker_flamer" ) ? Kinds.Flamer : name.StartsWith( "walker_min" ) ? Kinds.Small : Kinds.Civilian;
		_ = Load();
	}

	/// <summary>The rig as vehicles.xtbl names it (Rig: walker_civilian.rigX), its animation set (Anim_set) and its bones' places at rest.</summary>
	async Task Load()
	{
		var v = _vehicle.Data.Values;
		var rig = v.Text( "rig/filename" ) is { } file ? System.IO.Path.GetFileNameWithoutExtension( file ).ToLowerInvariant() : null;
		var set = v.Text( "anim_set" )?.ToLowerInvariant();
		if ( rig is null || set is null ) return;
		var model = $"mount://{Edition.Ident}/rigs/{rig}.vmdl";
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"{model}/bones.txt" ) is not { } loader || await loader.GetOrCreate() is not string bones ) return;
		var animations = await AnimationSet.Load( model, $"{set}.default" );
		if ( !this.IsValid() || animations is null ) return;
		Map( bones );
		MakeBodies();
		if ( v.Text( "footsteps" ) is { } steps ) _feet = await Footsteps.Named( steps );
		if ( !this.IsValid() ) return;
		_mixer = new AnimationMixer( animations );
		if ( GetComponentInChildren<SphereCollider>() is { } sphere )
		{
			sphere.Radius = Radius * M;
			sphere.Center = Middle;
		}
	}

	/// <summary>
	/// Each part on the bone of its name. A part is where its bone is at rest (bones.txt: the bind pose, unturned) moved and turned as the rig is in
	/// the vehicle's file (the civilian walker's is turned 1 degree), so a part goes where its bone is posed, carried the same way.
	/// </summary>
	void Map( string bones )
	{
		var rest = new Dictionary<string, (int Bone, Vector3 At)>( StringComparer.OrdinalIgnoreCase );
		foreach ( var line in bones.Split( '\n' ) )
		{
			var p = line.Split( '\t' );
			if ( p.Length < 6 ) continue;
			static float F( string text ) => float.Parse( text, CultureInfo.InvariantCulture );
			rest.TryAdd( p[1], (int.Parse( p[0] ), new Vector3( F( p[3] ), F( p[4] ), F( p[5] ) )) );
			if ( p[0] == "1" ) _hips = new Vector3( F( p[3] ), F( p[4] ), F( p[5] ) );
		}
		_parts.Clear();
		bool first = true;
		foreach ( var part in _vehicle.Shape.Parts )
		{
			if ( !rest.TryGetValue( part.Name, out var bone ) || Hydraulic( part ) ) continue;
			var rigToPart = part.Place.ToWorld( new Transform( -bone.At ) );
			_parts.Add( (part, bone.Bone, part.Place, rigToPart) );
			if ( first ) _rigToVehicle = rigToPart;
			first = false;
		}
		Pair();
	}

	/// <summary>
	/// Its chassis and its parts are bodies of their own that go where the animation has them (walker_do_frame_presim RM 0xBBA474: driven toward
	/// their bones' places, so the legs hit and throw things): the chassis its own shape's hulls, a part the box of what it draws. Ours: they are
	/// moved there with the speed it takes, so they push what moves (props, items, pieces broken off, vehicles) and stop the player, shots and the
	/// camera, while the ground and what stands don't hold them; none for the smallest parts (<see cref="SmallestBody"/>); walkers' contacts aren't 5 times as hard
	/// (get_energy_scale).
	/// </summary>
	void MakeBodies()
	{
		var shape = _vehicle.Shape;
		if ( shape.ChassisHulls.Count > 0 )
		{
			_chassis = Body( "chassis" );
			foreach ( var hull in shape.ChassisHulls ) Box( _chassis, hull );
		}
		foreach ( var part in shape.Parts )
		{
			var size = part.Size.Size / M;
			if ( (part.Volume > 0 ? part.Volume : size.x * size.y * size.z) < SmallestBody ) continue;
			var body = Body( part.Name );
			Box( body, part.Size );
			_bodies.Add( (body, part) );
		}
	}

	GameObject Body( string name )
	{
		// Not under the walker: moved to where its part is with the speed that takes it there, it pushes what it meets as it goes
		var made = new GameObject( true, $"{_vehicle.GameObject.Name} {name}" );
		made.WorldTransform = WorldTransform;
		made.Tags.Add( PartTag );
		made.Tags.Add( "rfgtest" );
		made.AddComponent<WalkerPart>().Vehicle = _vehicle;
		var body = made.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		return made;
	}

	protected override void OnDestroy()
	{
		if ( _chassis.IsValid() ) _chassis.Destroy();
		foreach ( var (body, _) in _bodies )
			if ( body.IsValid() ) body.Destroy();
	}

	/// <summary>Moves a part's body to where its part is, in the walker's axes, with the speed that takes it there in the frame.</summary>
	/// <param name="mass">What it weighs, in kilograms, for what it hits.</param>
	void Drive( GameObject body, global::Transform place, float mass )
	{
		if ( !body.IsValid() || body.GetComponent<Rigidbody>() is not { } rigid ) return;
		var to = WorldTransform.ToWorld( place ).WithScale( 1 );
		// Far off (made, or the walker put somewhere) it is put there
		float away = body.WorldPosition.Distance( to.Position );
		if ( away > 3 * M ) body.WorldTransform = to;
		// Ours: one that hardly moves is held still, so what rests on or against it can settle
		else if ( away < Still * M && Rotation.Difference( body.WorldRotation, to.Rotation ).Angle() < 0.5f ) (rigid.Velocity, rigid.AngularVelocity) = (Vector3.Zero, Vector3.Zero);
		else
		{
			Strike( rigid, body.WorldTransform, to.Position, mass );
			rigid.SmoothMove( to, MathF.Max( Time.Delta, 0.001f ), Time.Delta );
		}
	}

	/// <summary>
	/// What a part weighs (vehicle_component_create_rigid_body RM 0xB9E84D): its volume times its material's density times 0.25, at most 0.6 of the
	/// walker's Mass (other vehicles' parts 0.3); 60 kg without a material.
	/// </summary>
	float MassOf( VehicleShape.Part part ) => part.Volume > 0 && part.Density > 0 ? MathF.Min( part.Volume * part.Density * 0.25f, 0.6f * _vehicle.Data.Mass ) : 60;

	/// <summary>
	/// A part's body hits what stands on its way as Guerrilla's walker bodies do (walker-hits-re.md): each with its own mass and its own speed where it
	/// touches, times the walker's energy scale (<see cref="EnergyScale"/>, for every body of it), as the vehicle's hits are taken
	/// (<see cref="GuerrillaVehicle.Hit(WorldStreamer, WorldBuilding.Held, PhysicsShape, Vector3, Vector3, float, Vector3, bool)"/>). Ours: its body is swept from
	/// where it is to where it goes this frame, not turned; what holds doesn't stop it (it is moved there), nor does Guerrilla's hull and feet
	/// sparing bridges (the mount doesn't read which buildings are bridges).
	/// </summary>
	void Strike( Rigidbody rigid, global::Transform from, Vector3 to, float mass )
	{
		if ( Time.Delta <= 0 || !rigid.PhysicsBody.IsValid() ) return;
		var velocity = (to - from.Position) / Time.Delta;
		float speed = velocity.Length / M;
		// Below both what breaks a piece and what damages a prop, nothing
		if ( mass * speed * speed / 2 * EnergyScale < 200 && 0.004f * mass * speed * speed < 20 ) return;
		if ( Scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world ) return;
		foreach ( var hit in Scene.Trace.Body( rigid.PhysicsBody, from, to ).WithoutTags( PartTag, HullTag ).RunAll() )
		{
			if ( !hit.Hit || world.PieceOf( hit.Shape ) is not { } held || held.Building.Structure.PartOf( held.Piece ) != 0 ) continue;
			if ( hit.Body is { BodyType: PhysicsBodyType.Dynamic } ) continue;
			_vehicle.Hit( world, held, hit.Shape, hit.HitPosition, velocity, mass, hit.Normal );
		}
	}

	/// <summary>Ours: how far a part's body may be off its part, in metres, before it is moved there.</summary>
	const float Still = 0.005f;

	static void Box( GameObject on, BBox box )
	{
		var collider = on.AddComponent<BoxCollider>();
		collider.Center = box.Center;
		collider.Scale = Vector3.Max( box.Size, Vector3.One );
	}

	static bool Hydraulic( VehicleShape.Part part ) => part.Name.Contains( "hydra", StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// Ours: the hydraulic pistons' bones aren't where the legs and arms are in the animation as it is played here (a foot's was 3.8 m off it), so
	/// each hangs on its part in the vehicle's file and points at the nearest other piston on another part: the two halves of a piston.
	/// </summary>
	void Pair()
	{
		_hydraulics.Clear();
		var shape = _vehicle.Shape;
		foreach ( var part in shape.Parts )
		{
			if ( !Hydraulic( part ) || shape.OnBone( part.On ) is not { } on ) continue;
			VehicleShape.Part other = null, otherOn = null;
			float nearest = float.MaxValue;
			foreach ( var each in shape.Parts )
			{
				if ( each == part || !Hydraulic( each ) || each.On == part.On || shape.OnBone( each.On ) is not { } eachOn ) continue;
				float away = each.Place.Position.Distance( part.Place.Position );
				if ( away < nearest ) (nearest, other, otherOn) = (away, each, eachOn);
			}
			if ( other is not null ) _hydraulics.Add( (part, on, other, otherOn) );
		}
	}

	/// <summary>The driver's stick (Stick_v ahead, Stick_h to the right) and where his camera looks.</summary>
	public void Steer( float ahead, float side, float looks )
	{
		(_stickAhead, _stickSide, _looks) = (ahead, side, looks);
	}

	protected override void OnUpdate()
	{
		if ( _mixer is null ) return;
		if ( !Ready )
		{
			if ( !_mixer.Load( s_states, s_actions ) ) return;
			_mixer.Play( "crouch", 0 );
			Ready = true;
		}
		_mixer.Update( Time.Delta );
		Pose();
		Hear();
	}

	static bool Passed( float at, float from, float to ) => to >= from ? at > from && at <= to : at > from || at <= to;

	/// <summary>
	/// Its clips' sounds as they pass (anim_files.xtbl's Sounds, from RM 0x800570 for a clip weighed over 0.3, at the walker: the legs' joints and
	/// rattles, standing up and sitting down) and its steps on the clips' foot triggers while it moves (0xBB939C-0xBB98F4). Ours: the clip played
	/// most of the state, and the actions.
	/// </summary>
	void Hear()
	{
		var clip = _mixer.Most( out float phase );
		float from = _heardAt, by = phase - from;
		if ( by < 0 ) by++;
		// A state that starts is heard from its start; going round again its first frame isn't (the stand's power-up plays once). Its clips
		// (stand, walk and run in the walk) are in step: which is played most changing isn't a start
		bool starts = _mixer.State != _heardState && phase < 0.1f;
		_heardState = _mixer.State;
		if ( starts ) from = -1;
		else if ( by > 0.3f ) from = phase;
		(_heard, _heardAt) = (clip, phase);
		if ( clip is not null )
		{
			if ( _vehicle.Velocity.WithZ( 0 ).Length / M > 0.2f )
				foreach ( var (at, left) in clip.Steps )
					if ( Passed( at, from, phase ) ) Step( left );
			Sounds( clip, from, phase, starts );
		}
		foreach ( var action in _mixer.Actions )
		{
			float at = action.Time / action.Clip.Length;
			Sounds( action.Clip, _acts.GetValueOrDefault( action.Clip, -1 ), at );
			_acts[action.Clip] = at;
		}
		if ( _mixer.Actions.Count == 0 ) _acts.Clear();
	}

	void Sounds( AnimationClip clip, float from, float to, bool first = true )
	{
		foreach ( var (at, sound, _) in clip.Sounds )
			if ( (first || at > 0) && Passed( at, from, to ) ) _ = GuerrillaSounds.Play( sound, WorldPosition, GameObject );
	}

	/// <summary>
	/// A foot comes down: its footstep effect where the foot is (its Rig/Footsteps by the ground's material, the running one over 5 m/s:
	/// walker_find_foot_info RM 0xB994F0, whose effect has the step's sound) and, for the player at its wheel, the walker_step shake, the civilian
	/// walkers' at 1, the flamer's 0.6, the small ones' 0.5. Ours: not the footprint decals yet.
	/// </summary>
	void Step( bool left )
	{
		string name = _kind == Kinds.Small ? (left ? "l_foot" : "r_foot") : left ? "l-foot" : "r-foot";
		VehicleShape.Part foot = null;
		foreach ( var part in _vehicle.Shape.Parts )
			if ( string.Equals( part.Name, name, StringComparison.OrdinalIgnoreCase ) ) foot = part;
		var at = foot is null ? WorldPosition : WorldTransform.PointToWorld( _vehicle.Bones.Place( foot ).Position );
		var ground = Scene.Trace.Ray( at + Vector3.Up * M, at + Vector3.Down * 3 * M ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", PartTag ).Run();
		if ( ground.Hit ) at = ground.HitPosition;
		float speed = _vehicle.Velocity.WithZ( 0 ).Length / M;
		var surface = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault()?.SurfaceUnder( at ) ?? ("terrain", "solid");
		if ( _feet?.StepOn( surface, left, speed > 5 ) is { Length: > 0 } effect ) Scene.GetSystem<EffectSystem>()?.Run( effect, new global::Transform( at, WorldRotation ) );
		if ( _occupied ) CameraShakes.Start( Scene, "walker_step", _kind switch { Kinds.Small => 0.5f, Kinds.Flamer => 0.6f, _ => 1 } );
	}

	/// <summary>Its parts where the animation has their bones.</summary>
	void Pose()
	{
		var parents = _mixer.Parents;
		if ( parents is null ) return;
		if ( _local.Length != parents.Length )
		{
			_local = new Transform[parents.Length];
			_world = new Transform[parents.Length];
		}
		_mixer.Pose( _local );
		for ( int b = 0; b < _local.Length; b++ ) _world[b] = parents[b] < 0 ? _local[b] : _world[parents[b]].ToWorld( _local[b] );
		// The chassis (the civilian's back and its stairs) with the root bone, bone 1 (walker_do_frame_presim RM 0xBBA474: the chassis body goes to
		// the hull's place and bone 1's)
		if ( _world.Length > 1 )
		{
			var moved = _world[1].ToWorld( new Transform( -_hips ) );
			var back = _rigToVehicle.Rotation.Inverse;
			_vehicle.Bones.Chassis = _rigToVehicle.ToWorld( moved.ToWorld( new Transform( -(back * _rigToVehicle.Position), back ) ) );
		}
		foreach ( var (part, bone, rest, rigToPart) in _parts )
		{
			if ( bone >= _world.Length ) continue;
			var place = rigToPart.ToWorld( _world[bone] );
			var by = place.Rotation * rest.Rotation.Inverse;
			_vehicle.Bones.Set( part.Bone, new Transform( place.Position - by * rest.Position, by ), true );
		}
		var bones = _vehicle.Bones;
		foreach ( var (part, on, other, otherOn) in _hydraulics )
		{
			var carried = bones.Moved( on.Bone ).ToWorld( part.Place );
			var to = bones.Moved( otherOn.Bone ).PointToWorld( other.Place.Position ) - carried.Position;
			var was = carried.Rotation * (part.Place.Rotation.Inverse * (other.Place.Position - part.Place.Position));
			if ( to.LengthSquared < 0.0001f || was.LengthSquared < 0.0001f ) continue;
			var turn = Rotation.FromToRotation( was.Normal, to.Normal ) * carried.Rotation;
			var by = turn * part.Place.Rotation.Inverse;
			bones.Set( part.Bone, new Transform( carried.Position - by * part.Place.Position, by ), true );
		}
		if ( _chassis.IsValid() ) Drive( _chassis, bones.Chassis ?? new global::Transform( Vector3.Zero ), _vehicle.Data.Mass );
		foreach ( var (body, part) in _bodies ) Drive( body, bones.Place( part ), MassOf( part ) );
	}

	/// <summary>
	/// A physics step (GuerrillaVehicle's): walker_steer (RM 0xB85850) and walker_process_movement_presim (0xBB83A0) give the velocity it wants and
	/// its turn, which its sphere is given (walker_move_component 0xB6D420). Returns its velocity and spin in Guerrilla's axes.
	/// </summary>
	public (Vec3 Velocity, Vec3 Spin) Step( Vec3 velocity, float delta )
	{
		bool occupied = _vehicle.Driver.IsValid() && _vehicle.Driver.Drives;
		if ( occupied != _occupied ) Occupy( occupied );
		if ( !occupied ) (_stickAhead, _stickSide) = (0, 0);
		Input( delta );
		float speed = LoopSpeed();
		var flat = _steering * speed;
		Wanted = speed;
		var spin = Turn( delta, new Vector3( velocity.X, 0, velocity.Z ).Length );
		// Its own gravity on top of the world's (0xBB8C4D: vy += -5 x dt)
		float up = velocity.Y - (VehicleDynamics.Gravity + 5) * delta;
		up = OnGround( up, delta );
		var game = VehicleShape.ToGame( flat * M );
		// Off the ground it keeps the way it went (no control in the air, 0xBB8C4D)
		if ( !Grounded ) (game.X, game.Z) = (velocity.X, velocity.Z);
		return (new Vec3( game.X, up, game.Z ), spin);
	}

	/// <summary>
	/// What the energy of what it hits is taken times (walker::get_energy_scale RM 0xB6D960): falling faster than 2 m/s, (its fall less 2) squared x
	/// 0.02; crouched 0.01; else the civilian walkers' and the flamer's 5, the small ones' 0.01 (RFG_walker_energy_scale). Ours: not yet ramming (its
	/// momentum x 10), attacking (30, the small ones' 10) or the small ones' jets (10).
	/// </summary>
	public float EnergyScale
	{
		get
		{
			float falls = -_vehicle.Velocity.z / M;
			if ( falls > 2 ) return (falls - 2) * (falls - 2) * 0.02f;
			if ( _state == "crouch" ) return 0.01f;
			return _kind == Kinds.Small ? 0.01f : 5;
		}
	}

	/// <summary>Whether its sphere stands on something (ground_obj, +0x6F98).</summary>
	public bool Grounded { get; private set; }

	/// <summary>
	/// What it stands on (walker_do_frame_postsim RM 0xBA37C9 casts down from it for the ground: the terrain's within 45 degrees of flat, anything
	/// else's 72). Ours: a ray down from its sphere's middle, and the sphere held on what it finds rather than by contact alone, as the physics
	/// lets a body whose velocity is set every step sink into the ground.
	/// </summary>
	float OnGround( float up, float delta )
	{
		var centre = WorldTransform.PointToWorld( Middle );
		float radius = Radius * M;
		var hit = Scene.Trace.Ray( centre, centre + Vector3.Down * (radius + 0.3f * M) ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", WorldBuilding.LooseTag, PartTag ).Run();
		Grounded = hit.Hit && hit.Normal.z > 0.3f;
		if ( !Grounded ) return up;
		// Standing on what is neither the ground nor a building (a vehicle, a prop) it isn't thrown up: going up, half of it the other way (0xBB8C4D)
		bool loose = hit.GameObject.IsValid() && (hit.GameObject.Components.GetInAncestorsOrSelf<GuerrillaVehicle>() is not null
			|| hit.GameObject.Components.GetInAncestorsOrSelf<PushedProp>() is not null);
		if ( loose && up > 0 ) up *= -0.5f;
		// How far its sphere's bottom is above it, in metres: below, it is lifted out over a few steps, at most Lifts a second, so what is under it
		// doesn't throw it
		float gap = (centre.z - hit.HitPosition.z - radius) / M;
		if ( gap < 0 ) return MathF.Max( up, MathF.Min( -gap / delta * 0.5f, Lifts ) );
		return MathF.Max( up, -gap / delta );
	}

	/// <summary>Ours: how fast its sphere is lifted out of what it sank into, in metres a second.</summary>
	const float Lifts = 2;

	/// <summary>
	/// Got into, it stands (the flamer's crouch to stand, the small ones' takeoff; the civilian's, walker_play_VI_anim 0xB6E0B0, is unread: ours the
	/// flamer's); left, it crouches (stand to crouch, the civilian's; the others' vehicle exit main) and its stick is let go (0xBBA369).
	/// </summary>
	void Occupy( bool occupied )
	{
		_occupied = occupied;
		if ( occupied )
		{
			_mixer.Act( _kind == Kinds.Small ? "takeoff" : "crouch to stand" );
			Play( "stand", 0 );
			return;
		}
		(_x, _z, _steering, _input) = (0, 0, Vector3.Zero, 0);
		_mixer.Act( _kind == Kinds.Civilian ? "stand to crouch" : "vehicle exit main" );
		Play( "crouch", 0 );
	}

	void Play( string state, float input )
	{
		if ( _state != state ) _mixer.Play( state, 0.3f, input );
		_state = state;
		_mixer.Input = input;
	}

	/// <summary>
	/// walker_steer (RM 0xB85850): the stick, put in a circle, is followed at a rate a second, never past it; the civilian's and the flamer's across at
	/// 0.5 while it goes ahead over 0.3, else 3 (the flamer's 1.5), ahead at 0.5 while over 0, 1.5 at or under, 3 times that as it lessens (the
	/// flamer's not); the small ones' both at 2. Which way that is: the small ones' turned by the camera's heading; the others' by the walker's own,
	/// then along the nearest of its four ways (ahead within 45 degrees, to the right, to the left, back), each its own state; its length is the blend's
	/// input. Let go in the walk it keeps going the old way until the walk's input is under 0.1; standing while it turns it shuffles.
	/// </summary>
	void Input( float delta )
	{
		float x = _stickSide, z = _stickAhead, length = MathF.Sqrt( x * x + z * z );
		if ( length > 1 ) (x, z) = (x / length, z / length);
		if ( _kind == Kinds.Small )
		{
			_x = Towards( _x, x, 2 * delta );
			_z = Towards( _z, z, 2 * delta );
		}
		else
		{
			_x = Towards( _x, x, (_z > 0.3f ? 0.5f : _kind == Kinds.Flamer ? 1.5f : 3) * delta );
			float rate = _z > 0 ? 0.5f : 1.5f;
			if ( MathF.Abs( z ) < MathF.Abs( _z ) && _kind != Kinds.Flamer ) rate *= 3;
			_z = Towards( _z, z, rate * delta );
		}
		if ( !_occupied ) return;

		var facing = Rotation.FromYaw( _kind == Kinds.Small ? _looks : WorldRotation.Yaw() );
		// The stick's ahead along the heading, across to the right of it
		var steering = facing.Forward * _z + facing.Right * _x;
		float m = steering.Length;
		if ( m > 0.03f )
		{
			if ( _kind == Kinds.Small )
			{
				_steering = steering / m;
				Play( "walk", m );
				return;
			}
			var forward = WorldRotation.Forward.WithZ( 0 ).Normal;
			var right = WorldRotation.Right.WithZ( 0 ).Normal;
			float angle = MathF.Atan2( steering.Dot( right ), steering.Dot( forward ) ).RadianToDegree();
			string state;
			if ( MathF.Abs( angle ) < 45 ) (_steering, state) = (forward, "walk");
			else if ( angle >= 45 && angle <= 135 ) (_steering, state) = (right, "walk right");
			else if ( angle <= -45 && angle >= -135 ) (_steering, state) = (-right, "walk left");
			else (_steering, state) = (-forward, "walk back");
			Play( state, m );
			return;
		}
		// Let go: the walk slows to its end the old way
		if ( _state is "walk" or "walk back" or "walk left" or "walk right" && _mixer.InputNow >= 0.1f )
		{
			_mixer.Input = 0;
			return;
		}
		_steering = Vector3.Zero;
		float shuffle = MathF.Abs( _turnRate * delta ) / (delta * 1.14f);
		if ( _kind != Kinds.Small && MathF.Abs( _turnRate ) > 0.001f / MathF.Max( delta, 0.001f ) ) Play( _turnRate > 0 ? "shuffle left state" : "shuffle right state", shuffle );
		else Play( "stand", 0 );
	}

	/// <summary>
	/// How fast its looping clips' root tracks go (animlib_get_position_change RM 0xC9AFE0, their deltas by their shares): the state's clips by its
	/// blend's input, in step, so their movement over their length. In metres a second. Ours: the state now only, not one fading out.
	/// </summary>
	float LoopSpeed()
	{
		if ( _steering == Vector3.Zero || _mixer.Set.State( _state ) is not { } entry ) return 0;
		float input = _mixer.InputNow, moved = 0, length = 0;
		foreach ( var part in entry.Blend.Parts )
		{
			float share = part.ShareAt( input.Clamp( entry.Blend.Low, entry.Blend.High ) );
			if ( share <= 0 || _mixer.Set.Clip( part.Clip ) is not { } clip ) continue;
			moved += share * clip.Movement.WithZ( 0 ).Length;
			length += share * clip.Length;
		}
		return length > 0 ? moved / length / M : 0;
	}

	/// <summary>
	/// Its turn (0xBB90CE-0xBB9337), only with someone in it: the civilian walkers and the flamer to the camera's heading at (speed + 1.2) radians a
	/// second, the flamer's + 1.7; the small ones to where the stick points, + 3.14. Returns the spin in Guerrilla's axes.
	/// </summary>
	Vec3 Turn( float delta, float speed )
	{
		_turnRate = 0;
		if ( !_occupied || delta <= 0 ) return Vec3.Zero;
		float target;
		if ( _kind == Kinds.Small )
		{
			if ( _steering.Length < 0.1f ) return Vec3.Zero;
			target = Rotation.LookAt( _steering ).Yaw();
		}
		else target = _looks;
		float most = (speed + (_kind switch { Kinds.Small => 3.14f, Kinds.Flamer => 1.7f, _ => 1.2f })) * delta;
		float turn = MathX.DeltaDegrees( WorldRotation.Yaw(), target ).DegreeToRadian().Clamp( -most, most );
		_turnRate = turn / delta;
		// Its yaw grows to the left, as s&box's
		return VehicleShape.SpinToGame( Vector3.Up * _turnRate );
	}

	static float Towards( float value, float to, float by ) => value < to ? MathF.Min( value + by, to ) : MathF.Max( value - by, to );
}
