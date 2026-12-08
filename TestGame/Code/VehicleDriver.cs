using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// The player's getting into vehicles, driving and getting out again (E), by Guerrilla's own ways in and out: places beside the vehicle, the animations
/// between them and the doors that are opened on the way.
/// </summary>
public sealed class VehicleDriver : Component
{
	const float M = VehicleShape.M;
	/// <summary>How near the player has to be, in metres.</summary>
	const float Near = 2;
	/// <summary>Above this, in metres a second (28 miles an hour), he leaves it as one that moves.</summary>
	const float Fast = 12.517119f;

	enum Steps { None, Walk, In, Drive, Out }

	/// <summary>One thing he does on the way.</summary>
	/// <param name="To">The place he comes to; that he is at if he stays there.</param>
	sealed record Step( string Kind, Place From, Place To, string Action, string State, VehicleShape.Part Door, string Open, string Close );

	/// <summary>A place to stand or sit, as the vehicle has it.</summary>
	sealed class Place
	{
		public string Name, Seat;
		public Vector3 At;
		public Rotation Turn;
		public List<string> Kinds;
		public VehicleShape.Part On;
	}

	GuerrillaPlayer _player;
	GuerrillaCamera _walking;
	VehicleCamera _camera;
	MixedAnimation _mixed;
	readonly Dictionary<string, Place> _places = new();
	readonly Queue<Step> _ahead = new();
	Steps _doing;
	Step _step;
	Place _at;
	string _seated;
	float _time, _length, _steer, _nose;
	bool _switched;
	Transform _from;
	/// <summary>The clip of the step he is at, if it has one.</summary>
	AnimationClip _clip;

	public GuerrillaVehicle Vehicle { get; private set; }
	/// <summary>The one he last got into (Guerrilla's player keeps its handle at +0x294C; read by 0xA3E590).</summary>
	public GuerrillaVehicle Last { get; private set; }
	/// <summary>Whether he sits at the wheel.</summary>
	public bool Drives => _doing == Steps.Drive;
	/// <summary>Whether the key for it is for a vehicle now: he is at one, or near enough to get into it or put it right.</summary>
	public bool Uses => _doing != Steps.None || Prompt != Prompts.None;

	/// <summary>
	/// What the use key does at the vehicle nearest him, as Guerrilla's use prompt has it: player_is_near_vehicle (RM 0xAB2F70) gives one he may get into
	/// use icon 4, the car (0xAB323F), and one that lies flipped icon 1, the hand (0xAB3195): rfg_ui_messages.lua's Use_image_names.
	/// </summary>
	public enum Prompts { None, Flip = 1, Enter = 4 }

	public Prompts Prompt => _doing != Steps.None || !CanAsk ? Prompts.None : Nearest() is not null ? Prompts.Enter : ToFlip() is not null ? Prompts.Flip : Prompts.None;
	bool CanAsk => _player.IsValid() && _player.Enabled && !_player.Flying && !_player.Waiting && _player.State == GuerrillaPlayer.States.Standard;

	protected override void OnStart() => _player = GetComponent<GuerrillaPlayer>();

	protected override void OnUpdate()
	{
		if ( !_player.IsValid() ) return;
		if ( _doing != Steps.None && !Vehicle.IsValid() )
		{
			Leave();
			return;
		}
		float delta = MathF.Min( Time.Delta, 0.05f );
		bool use = Input.Pressed( "use" );
		switch ( _doing )
		{
			case Steps.None:
				if ( use && CanAsk && ToFlip() is { } flipped ) Flip( flipped );
				else if ( use && CanAsk ) Ask();
				break;
			case Steps.Walk: Walk( use, delta ); break;
			case Steps.Drive:
				if ( use ) GetOut();
				else Control( delta );
				break;
			default: Do( delta ); break;
		}
		if ( _doing is Steps.In or Steps.Drive or Steps.Out ) Show( delta );
	}

	protected override void OnFixedUpdate()
	{
		if ( Drives && Vehicle.IsValid() ) Steer( Time.Delta );
	}

	protected override void OnDestroy()
	{
		if ( Vehicle.IsValid() && Vehicle.Driver == this ) Vehicle.Driver = null;
	}

	/// <summary>
	/// The nearest one within reach, as Guerrilla takes only the nearest (vehicle_get_closest_vehicle within 2 m, from player_is_near_vehicle): ours, not
	/// one without wheels (walkers, flyers, the Tharsis gun), which nothing steers yet.
	/// </summary>
	GuerrillaVehicle Closest()
	{
		GuerrillaVehicle nearest = null;
		float least = Near;
		foreach ( var vehicle in Scene.GetAllComponents<GuerrillaVehicle>() )
			if ( vehicle.Dynamics is { CanDrive: true } && !vehicle.Driver.IsValid() && vehicle.GetComponent<VehicleHealth>() is not { Wrecked: true } && vehicle.Distance( WorldPosition ) is var away && away < least ) (nearest, least) = (vehicle, away);
		return nearest;
	}

	/// <summary>The nearest, if he can get into it: not into one that lies flipped (vehicle_is_usable, RM 0xB8C22D, without its allow-flipped argument).</summary>
	GuerrillaVehicle Nearest() => Closest() is { } vehicle && !Flipped( vehicle ) ? vehicle : null;

	/// <summary>The nearest, if it lies flipped and he doesn't stand on it (player_is_near_vehicle, 0xAB30C6: the player's ground_obj_handle, +0x2B4).</summary>
	GuerrillaVehicle ToFlip() => Closest() is { } vehicle && Flipped( vehicle ) && !StandsOn( vehicle ) ? vehicle : null;

	/// <summary>
	/// vehicle_is_flipped (RM 0xB8C120): at most 1 m a second (vehicle_get_speed), and its up less than 0.2 upwards. A car on its side or roof, or one
	/// leaning past 78 degrees.
	/// </summary>
	static bool Flipped( GuerrillaVehicle vehicle ) => vehicle.Velocity.Length / M <= 1 && vehicle.WorldRotation.Up.z < 0.2f;

	/// <summary>Ours for the player's ground object: what is under his feet, 0.3 m down.</summary>
	bool StandsOn( GuerrillaVehicle vehicle )
	{
		var hit = Scene.Trace.Ray( WorldPosition + Vector3.Up * 0.1f * M, WorldPosition + Vector3.Down * 0.3f * M ).WithoutTags( "player" ).Run();
		return hit.Hit && hit.GameObject.IsValid() && hit.GameObject.IsDescendant( vehicle.GameObject );
	}

	/// <summary>
	/// Puts it right as Guerrilla's use key does (player_flip_vehicle, RM 0xA34080, the use function player_is_near_vehicle gives at 0xAB3187): one push up
	/// at where he stands (the human's place, +4), of twice its chassis mass (vehicle_info +0x50) in kilogram metres a second (havok_body_apply_point_impulse,
	/// 0xA341EA). Nothing else: he plays no animation, and it may take more than one.
	/// </summary>
	void Flip( GuerrillaVehicle vehicle )
	{
		var impulse = Vector3.Up * vehicle.Dynamics.Mass * 2;
		var centre = vehicle.WorldTransform.PointToWorld( VehicleShape.FromGame( vehicle.Dynamics.CentreOfMass ) );
		vehicle.Blast( impulse, Vector3.Cross( (WorldPosition - centre) / M, impulse ) );
	}

	/// <summary>Goes to the nearest vehicle's nearest way in.</summary>
	void Ask()
	{
		var nearest = Nearest();
		if ( nearest is null || nearest.Data.Values.Text( "vehicle_interaction" ) is not { } name || !nearest.Data.Of.Interactions.TryGetValue( name.ToLowerInvariant(), out var row ) ) return;

		Vehicle = nearest;
		ReadPlaces( row );
		_mixed = AddComponent<MixedAnimation>();
		if ( row.Text( "anim_set" ) is { } set && GetComponent<SkinnedModelRenderer>() is { } body )
			_ = _mixed.Load( body, $"mount://{Edition.Ident}/characters/{_player.Character}.vmdl", $"{set}.default" );
		var ways = new List<(Place Place, List<Step> Steps, float Away)>();
		foreach ( var place in _places.Values )
			if ( place.Kinds.Contains( "enter node" ) && Way( row, place, x => x.Seat == "driver" ) is { } way ) ways.Add( (place, way, WorldOf( place ).Position.Distance( WorldPosition )) );
		if ( ways.Count == 0 )
		{
			Leave();
			return;
		}
		var best = ways.MinBy( x => x.Away );
		Vehicle.Driver = this;
		Last = Vehicle;
		_at = best.Place;
		_ahead.Clear();
		foreach ( var step in best.Steps ) _ahead.Enqueue( step );
		_doing = Steps.Walk;
		_time = 0;
		LoadAnimations();
	}

	/// <summary>Walks to where he gets in from.</summary>
	void Walk( bool stop, float delta )
	{
		_time += delta;
		var to = WorldOf( _at ).Position - WorldPosition;
		var flat = to.WithZ( 0 );
		if ( stop || _time > 6 )
		{
			_player.Stick = null;
			Leave();
			return;
		}
		// He goes round nothing: what is in his way for long he is taken past
		if ( (flat.Length > 0.3f * M && _time < 3) || !LoadAnimations() && _time < 4 )
		{
			_walking ??= GetComponent<GuerrillaCamera>();
			var way = Rotation.FromYaw( -(_walking.IsValid() ? _walking.Heading : 0) ) * flat.Normal;
			_player.Stick = flat.Length > 0.3f * M ? new Vector2( way.x, way.y ) * (flat.Length / M).Clamp( 0.4f, 1 ) : Vector2.Zero;
			return;
		}
		_player.Stick = null;
		_player.Enabled = false;
		if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, true );
		foreach ( var mixed in GetComponents<MixedAnimation>() ) mixed.Enabled = mixed == _mixed;
		_walking ??= GetComponent<GuerrillaCamera>();
		_switched = false;
		_camera = new VehicleCamera( Vehicle, false, _walking.IsValid() ? _walking.Heading : 0 );
		_from = WorldTransform;
		_doing = Steps.In;
		_step = null;
		Next();
	}

	/// <summary>Whether what he needs for the way ahead is loaded; asked for until it is.</summary>
	bool LoadAnimations()
	{
		if ( _mixed is null || !_mixed.IsValid() || _mixed.Mixer is null ) return false;
		return _mixed.Mixer.Load( _ahead.Select( x => x.State ).Where( x => x is not null ), _ahead.Select( x => x.Action ).Where( x => x is not null ) );
	}

	/// <summary>Begins the next step, if there is one.</summary>
	void Next()
	{
		// A door that is open already, as getting out leaves it, isn't opened again
		do _step = _ahead.TryDequeue( out var step ) ? step : null;
		while ( _step is { Kind: "open door", Door: { } door } && Vehicle.Bones.Doors.GetValueOrDefault( door.Bone ) >= 1 );
		if ( _step is null )
		{
			if ( _doing == Steps.In )
			{
				_doing = Steps.Drive;
				_switched = true;
			}
			else Leave();
			return;
		}
		_time = 0;
		_from = WorldTransform;
		_seated = _step.State;
		_clip = _mixed.Mixer?.Do( _step.Action )?.Clip;
		_length = _clip?.Length ?? 0;
		if ( _step.State is not null ) _mixed.Mixer?.Play( _step.State, 0.6f );
		// Without its animation he is simply put there
		if ( _length <= 0 ) _length = _step.Kind == "skip" ? 0.01f : 0.33f;
		if ( _step.Kind == "open door" && _step.Open is not null ) _ = GuerrillaSounds.Play( _step.Open, WorldPosition, Vehicle.GameObject );
		if ( _step.Kind == "close door" && _step.Close is not null ) _ = GuerrillaSounds.Play( _step.Close, WorldPosition, Vehicle.GameObject );
	}

	/// <summary>When something happens in an animation, in seconds.</summary>
	float? When( string what ) => Vehicle.Data.Of.Interactions.GetValueOrDefault( Interaction )?.Number( $"frames/{_step.Action}/{what}", -1 ) is { } frame && frame >= 0 ? frame / 30 : null;

	string Interaction => Vehicle.Data.Values.Text( "vehicle_interaction" )?.ToLowerInvariant() ?? "";

	void Do( float delta )
	{
		if ( _step is null ) return;
		_time += delta;
		if ( _step.Door is { } door )
		{
			bool opens = _step.Kind == "open door" || _step.Kind == "transition" && When( "door start" ) is not null;
			float? from = opens ? When( "door start" ) : _step.Kind == "close door" ? When( "door close start" ) : null;
			float? to = opens ? When( "door end" ) : When( "door close end" );
			if ( from is { } start )
			{
				float part = ((_time - start) / MathF.Max( (to ?? start + 0.33f) - start, 0.03f )).Clamp( 0, 1 );
				Vehicle.Bones.Doors[door.Bone] = opens ? MathF.Max( Vehicle.Bones.Doors.GetValueOrDefault( door.Bone ), part ) : MathF.Min( Vehicle.Bones.Doors.GetValueOrDefault( door.Bone ), 1 - part );
			}
			else if ( _step.Kind is "open door" or "close door" ) Vehicle.Bones.Doors[door.Bone] = _step.Kind == "open door" ? (_time / 0.33f).Clamp( 0, 1 ) : 1 - (_time / 0.33f).Clamp( 0, 1 );
		}
		if ( When( "camera" ) is { } camera && _time >= camera ) _switched = _doing == Steps.In;
		if ( _time >= _length )
		{
			_at = _step.To;
			Next();
		}
	}

	/// <summary>Where he is, how he moves and what is seen of it.</summary>
	void Show( float delta )
	{
		if ( _doing == Steps.Drive )
		{
			CloseDoors( delta );
			if ( _seated is not null ) _mixed.Mixer?.Play( _seated, 0.3f );
		}
		var place = WorldOf( _at );
		if ( _doing != Steps.Drive && _step is not null )
		{
			// What he corrects first is what he is off the place he starts from
			var from = WorldOf( _step.From );
			float first = (_time / MathF.Max( 0.1f, (When( "relative space" ) ?? 0.33f) - 0.1f )).Clamp( 0, 1 );
			if ( _doing == Steps.In && first < 1 ) from = new Transform( Vector3.Lerp( _from.Position, from.Position, first ), Rotation.Slerp( _from.Rotation, from.Rotation, first ) );
			var to = WorldOf( _step.To );
			float part = (_time / _length).Clamp( 0, 1 );
			place = _clip is { HasRoot: true } ? Rooted( _clip, from, to, part )
				: new Transform( Vector3.Lerp( from.Position, to.Position, part ), Rotation.Slerp( from.Rotation, to.Rotation, part ) );
		}
		WorldPosition = place.Position;
		WorldRotation = place.Rotation;
		_mixed.Mixer?.Update( delta );
		if ( _switched || _doing == Steps.Drive ) _camera.Follow( Scene.Camera, delta );
		else if ( _walking.IsValid() ) _walking.Follow( _player, delta );
	}

	/// <summary>
	/// Where a clip's root track has him, from the place he starts at (human_controller_process_pre adds the track's movement, as on ladders), with what it
	/// would miss of the place he ends at made up as it goes: vanim_set_action_dest_position (RM 0x7F9640) keeps the end place less where the start and the
	/// clip's whole movement (animlib_get_total_translation, turned into the start's axes) take him (+0x80), made up over the clip's length (+0xB0). The track
	/// starts turned as the place he starts at is ("vehicle enter primary 1" at -90 degrees for the rover's door), so it is read in that place's axes less its
	/// first turn. Ours: made up evenly over the clip, his turn as well.
	/// </summary>
	static Transform Rooted( AnimationClip clip, Transform from, Transform to, float part )
	{
		clip.RootAt( 0, out _, out var first );
		clip.RootAt( clip.Length, out var end, out var last );
		clip.RootAt( part * clip.Length, out var at, out var turn );
		var frame = from.Rotation * first.Inverse;
		var missed = to.Position - (from.Position + frame * end);
		var turnMissed = to.Rotation * (frame * last).Inverse;
		return new Transform( from.Position + frame * at + missed * part, Rotation.Slerp( Rotation.Identity, turnMissed, part ) * (frame * turn) );
	}

	void CloseDoors( float delta )
	{
		foreach ( var (bone, open) in Vehicle.Bones.Doors.ToList() )
			if ( open > 0 )
			{
				Vehicle.Bones.Doors[bone] = MathF.Max( 0, open - delta / 0.33f );
				if ( Vehicle.Bones.Doors[bone] == 0 && Vehicle.Data.Values.Text( "foley/door_close" ) is { } sound ) _ = GuerrillaSounds.Play( sound, WorldPosition, Vehicle.GameObject );
			}
	}

	/// <summary>What isn't steering: the view, the guns, the horn.</summary>
	void Control( float delta )
	{
		if ( Input.Pressed( "view" ) ) VehicleCamera.Far = !VehicleCamera.Far;
		var camera = Scene.Camera;
		var from = camera.WorldPosition;
		var hit = Scene.Trace.Ray( from, from + _camera.Turned.Forward * 300 * M ).IgnoreGameObjectHierarchy( Vehicle.GameObject ).WithoutTags( "player" ).Run();
		// As Guerrilla's (set_enter_complete, Player_vehicle_turret_override): he mans his seat's guns, and if it has none, a first mount on
		// passenger_1, as the scout car's and the APC's roof guns. Those aim by themselves unless it is a tank (turret::should_autoaim): at an
		// enemy near where they point, else 50 m straight on (turret::autoaim); there are no enemies yet. rfg_vehicle_gunner gives him every gun,
		// aimed where he looks.
		var mounts = Vehicle.Data.Mounts;
		var roof = mounts.FirstOrDefault() is { } first && string.Equals( first.Seat, "passenger_1", StringComparison.OrdinalIgnoreCase )
			&& !mounts.Any( x => x.Seat == "driver" ) ? first : null;
		var ahead = Vehicle.WorldPosition + Vehicle.WorldRotation.Forward * 50 * M;
		foreach ( var turret in Vehicle.Turrets )
		{
			bool his = turret.Seat == "driver" || turret.Mount == roof || GuerrillaVehicle.Gunner;
			turret.Aim = !his ? null : Vehicle.Data.IsTank || GuerrillaVehicle.Gunner ? hit.EndPosition : ahead;
			if ( his ) turret.Pull( Input.Down( "attack1" ), Input.Pressed( "attack1" ), Input.Down( "attack2" ), Input.Pressed( "attack2" ) );
		}
		Vehicle.GetComponent<VehicleSounds>()?.Horn( Input.Down( "run" ) );
	}

	/// <summary>
	/// The stick as process_player_driving_movement (RM 0x6FCC00) gives it: across (Stick_h) and ahead (Stick_v; W and S by default, as walking: the
	/// key table at 0x12D2CB0). A car's is put on the square first (controls_map_stick_to_square, 0x6F99B0: no longer than 1, then stretched so its
	/// larger part is that long), so keys held together give 1 each way. Let go, both parts are halved each frame till under 0.1, then 0 (0x6FCDE5-
	/// 0x6FCF01), only while neither is pushed past 0.1: letting go of the steering while driving on steers straight at once. Guerrilla halves once a
	/// frame; ours as at 30 frames a second. The pedals are their own keys, not halved.
	/// </summary>
	void Steer( float delta )
	{
		var dynamics = Vehicle.Dynamics;
		var move = Input.AnalogMove;
		float ahead = move.x.Clamp( -1, 1 ), side = (-move.y).Clamp( -1, 1 );
		var stick = Vehicle.Data.IsTank ? new Vector2( side, ahead ) : ToSquare( side, ahead );
		if ( MathF.Abs( stick.x ) < 0.1f && MathF.Abs( stick.y ) < 0.1f )
		{
			_steer = Halved( _steer, delta );
			_nose = Halved( _nose, delta );
		}
		else (_steer, _nose) = (stick.x, stick.y);
		if ( Vehicle.Data.IsTank )
		{
			TankSteer( dynamics, _nose, _steer, delta );
			return;
		}
		bool both = Input.Down( "forward" ) && Input.Down( "backward" );
		dynamics.Control( both ? 1 : ahead, both, _steer, _nose, Input.Down( "jump" ), delta );
	}

	static float Halved( float value, float delta )
	{
		value *= MathF.Pow( 0.5f, delta * 30 );
		return MathF.Abs( value ) < 0.1f ? 0 : value;
	}

	static Vector2 ToSquare( float x, float y )
	{
		float length = MathF.Sqrt( x * x + y * y );
		if ( length > 1 ) (x, y, length) = (x / length, y / length, 1);
		float most = MathF.Max( MathF.Abs( x ), MathF.Abs( y ) );
		return most > 0 ? new Vector2( x, y ) * (length / most) : new Vector2( x, y );
	}

	/// <summary>A tank goes the way that is pushed, seen from the camera: it turns there first.</summary>
	void TankSteer( VehicleDynamics dynamics, float ahead, float side, float delta )
	{
		float size = MathF.Min( 1, MathF.Sqrt( ahead * ahead + side * side ) );
		float drive = 0, turn = 0;
		if ( size > 0.1f )
		{
			var way = Rotation.FromYaw( _camera.Turned.Yaw() ) * new Vector3( ahead, -side, 0 ).Normal;
			var forward = Vehicle.WorldRotation.Forward.WithZ( 0 ).Normal;
			float z = way.Dot( forward ), x = way.Dot( Vehicle.WorldRotation.Right.WithZ( 0 ).Normal );
			float travel = dynamics.ForwardSpeed < 0 ? -1 : 1;
			float Tweak( string name, float without ) => Vehicle.Data.Of.Tweaks.Number( name, without );
			float sides = Tweak( "control_tread_side_zone_dot", 0.95f ), noDrive = Tweak( "control_tread_accl_dead_zone_dot", 0.8f );
			float noTurn = Tweak( "control_tread_steer_dead_zone_dot", 0.3f ), most = Tweak( "control_tread_dead_zone_turn_mag", 0.6f );
			float away = MathF.Abs( x ), sign = MathF.Sign( x );
			drive = away > sides ? travel * size : z < 0 ? -size : size;
			if ( away > sides ) turn = sign;
			else if ( travel * drive <= 0 )
			{
				// The other way than it goes
				if ( away <= noTurn ) turn = 0;
				else if ( away <= noDrive ) turn = sign * (away - noTurn) / (noDrive - noTurn) * most;
				else
				{
					turn = sign * (most + (away - noDrive) / (sides - noDrive) * (1 - most));
					drive = 0;
				}
			}
			else turn = (x / sides).Clamp( -1, 1 );
			float Past( float value, float none ) => MathF.Abs( value ) < 0.1f ? 0 : (value - MathF.Sign( value ) * none) / (1 - none);
			drive = Past( drive, Tweak( "driving_deadzone", 0.2f ) );
		}
		dynamics.Control( drive, false, turn, 0, false, delta );
	}

	/// <summary>Leaves it by the way that fits how it lies and how fast it is.</summary>
	void GetOut()
	{
		if ( !Vehicle.Data.Of.Interactions.TryGetValue( Interaction, out var row ) )
		{
			Leave();
			return;
		}
		float up = Vehicle.WorldRotation.Up.z, right = Vehicle.WorldRotation.Right.z;
		var velocity = Vehicle.Velocity / M;
		float ahead = velocity.Dot( Vehicle.WorldRotation.Forward );
		string[] kinds;
		if ( up > 0.25881904f )
		{
			var moving = ahead < -0.70710677f ? new[] { "exit moving reverse", "exit moving" } : new[] { "exit moving", "exit moving reverse" };
			kinds = velocity.Length >= Fast ? new[] { moving[0], moving[1], "exit node", "exit dive" } : new[] { "exit node", moving[0], moving[1], "exit dive" };
		}
		else if ( up < -0.70710677f && velocity.Length <= 1 ) kinds = new[] { "exit upside down", "exit dive" };
		else if ( right > 0.70710677f ) kinds = new[] { "exit onside left", "exit dive" };
		else if ( right < -0.70710677f ) kinds = new[] { "exit onside right", "exit dive" };
		else kinds = new[] { "exit dive" };

		foreach ( var turret in Vehicle.Turrets ) turret.Aim = null;
		Vehicle.GetComponent<VehicleSounds>()?.Horn( false );
		_ahead.Clear();
		foreach ( var kind in kinds )
			if ( Way( row, _at, x => x.Kinds.Contains( kind ) ) is { Count: > 0 } way )
			{
				foreach ( var step in way ) _ahead.Enqueue( step );
				break;
			}
		// Without a way out he leaves from the seat, so is put on top
		if ( _ahead.Count == 0 )
		{
			Leave();
			return;
		}
		LoadAnimations();
		if ( _walking.IsValid() ) _walking.Heading = _camera.Turned.Yaw();
		_doing = Steps.Out;
		_switched = true;
		Next();
	}

	/// <summary>He is thrown out where he sits: his vehicle blew up (vehicle_kill_passengers, RM 0xBB3710).</summary>
	public void Thrown()
	{
		if ( _doing != Steps.None ) Leave();
	}

	/// <summary>He is on his feet again.</summary>
	void Leave()
	{
		if ( _mixed.IsValid() ) _mixed.Destroy();
		_mixed = null;
		foreach ( var mixed in GetComponents<MixedAnimation>( true ) ) mixed.Enabled = true;
		if ( Vehicle.IsValid() && Vehicle.Driver == this ) Vehicle.Driver = null;
		if ( _doing is Steps.In or Steps.Drive or Steps.Out )
		{
			// Without a way out he is put on top
			if ( _doing == Steps.Drive && Vehicle.IsValid() ) WorldPosition += Vector3.Up * 2 * M;
			WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() );
			_player.Enabled = true;
			if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, false );
		}
		_player.Stick = null;
		_doing = Steps.None;
		_step = null;
		_seated = null;
		Vehicle = null;
	}

	void ReadPlaces( VehicleData.Row row )
	{
		_places.Clear();
		for ( int k = 0; row.Any( $"waypoints/{k}/" ); k++ )
		{
			if ( row.Text( $"waypoints/{k}/name" ) is not { } name ) continue;
			var on = row.Text( $"waypoints/{k}/parent_component" );
			_places[name.ToLowerInvariant()] = new Place
			{
				Name = name.ToLowerInvariant(),
				Seat = row.Text( $"waypoints/{k}/seat" ),
				At = VehicleShape.FromGame( row.Vector( $"waypoints/{k}/pos" ) ),
				Turn = Rotation.FromYaw( -row.Number( $"waypoints/{k}/heading" ) ),
				Kinds = row.All( $"waypoints/{k}/node_type/flag" ).Select( x => x.ToLowerInvariant() ).ToList(),
				On = on is null ? null : Vehicle.Shape.Parts.Find( x => string.Equals( x.Name, on, StringComparison.OrdinalIgnoreCase ) ),
			};
		}
	}

	/// <summary>Where a place is in the world: one on a part moves with it.</summary>
	Transform WorldOf( Place place )
	{
		var on = place.On is not null ? Vehicle.WorldTransform.ToWorld( Vehicle.Bones.Place( place.On ) ) : Vehicle.WorldTransform;
		return on.ToWorld( new Transform( place.At, place.Turn ) ).WithScale( 1 );
	}

	/// <summary>What is done from one place to the first that will do, by the fewest ways between.</summary>
	List<Step> Way( VehicleData.Row row, Place from, Func<Place, bool> to )
	{
		var came = new Dictionary<string, (string From, int Way)> { [from.Name] = (null, -1) };
		var open = new Queue<string>();
		open.Enqueue( from.Name );
		while ( open.TryDequeue( out var name ) )
		{
			if ( name != from.Name && to( _places[name] ) )
			{
				var ways = new List<int>();
				for ( var at = name; came[at].From is not null; at = came[at].From ) ways.Insert( 0, came[at].Way );
				var steps = new List<Step>();
				foreach ( int way in ways ) AddSteps( row, way, steps );
				return steps;
			}
			for ( int k = 0; row.Any( $"transitions/{k}/" ); k++ )
			{
				if ( row.Text( $"transitions/{k}/name" )?.ToLowerInvariant() != name || row.Text( $"transitions/{k}/destination" )?.ToLowerInvariant() is not { } next ) continue;
				// Not through another's seat
				if ( !_places.TryGetValue( next, out var place ) || came.ContainsKey( next ) || place.Seat is not null && !to( place ) ) continue;
				came[next] = (name, k);
				open.Enqueue( next );
			}
		}
		return null;
	}

	void AddSteps( VehicleData.Row row, int way, List<Step> steps )
	{
		var path = $"transitions/{way}";
		var from = _places[row.Text( $"{path}/name" ).ToLowerInvariant()];
		var to = _places[row.Text( $"{path}/destination" ).ToLowerInvariant()];
		var name = row.Text( $"{path}/door" );
		var door = name is null ? null : Vehicle.Shape.Parts.Find( x => string.Equals( x.Name, name, StringComparison.OrdinalIgnoreCase ) );
		var opens = row.Text( $"{path}/door_open" ) ?? Vehicle.Data.Values.Text( "foley/door_open" );
		var closes = row.Text( $"{path}/door_close" ) ?? Vehicle.Data.Values.Text( "foley/door_close" );
		Step closing = null;
		bool moved = false;
		for ( int k = 0; row.Any( $"{path}/interactions/interaction/{k}/" ); k++ )
		{
			string Text( string what ) => row.Text( $"{path}/interactions/interaction/{k}/{what}" )?.ToLowerInvariant();
			var (kind, action, state) = (Text( "action" ), Text( "anim_action" ), Text( "anim_state" ));
			if ( kind == "open door" )
			{
				if ( door is not null ) steps.Add( new Step( kind, from, from, action, state, door, opens, closes ) );
			}
			else if ( kind == "close door" )
			{
				// Where there is something to sit on
				if ( door is not null && to.Seat is not null ) closing = new Step( kind, to, to, action, state, door, opens, closes );
			}
			else if ( kind is "transition" or "skip to next node" && !moved )
			{
				moved = true;
				steps.Add( new Step( kind == "transition" ? kind : "skip", from, to, action, state, door, opens, closes ) );
			}
		}
		if ( closing is not null ) steps.Add( closing );
	}
}
