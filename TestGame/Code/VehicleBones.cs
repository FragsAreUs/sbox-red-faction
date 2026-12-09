namespace RfgMountTest;

/// <summary>How a vehicle's parts are moved: its wheels, what they hang on, its doors and turrets.</summary>
public sealed class VehicleBones
{
	const float M = VehicleShape.M;

	/// <summary>What hangs on a wheel.</summary>
	/// <param name="Pivot">Where the wheel is from it, in its own axes.</param>
	/// <param name="Bias">How far what it turns on is from the wheel, in the vehicle's axes.</param>
	sealed record Hung( VehicleShape.Part Part, VehicleDynamics.Wheel Wheel, Vector3 Pivot, Vector3 Bias );

	readonly VehicleShape _shape;
	readonly VehicleDynamics _dynamics;
	readonly List<Hung> _arms = new(), _hubs = new();
	readonly List<VehicleShape.Part> _trackWheels;
	readonly float[] _trackSpins;
	readonly Transform[] _own;
	readonly bool[] _ownSet, _alone;
	readonly Transform?[] _moved;
	readonly HashSet<int> _hidden = new();

	/// <summary>How far its doors are open, 0 to 1, by their bones.</summary>
	public Dictionary<int, float> Doors { get; } = new();
	public bool BrakeLights { get; set; }
	public bool ReverseLights { get; set; }
	public bool HeadLights { get; set; }
	public int Count { get; }

	public VehicleBones( VehicleShape shape, VehicleDynamics dynamics )
	{
		_shape = shape;
		_dynamics = dynamics;
		Count = Math.Max( shape.Parts.Count > 0 ? shape.Parts.Max( x => x.Bone ) + 1 : 1, shape.Lights.Count > 0 ? shape.Lights.Max( x => Math.Max( x.Off, x.On ) ) + 1 : 0 );
		_own = new Transform[Count];
		_ownSet = new bool[Count];
		_alone = new bool[Count];
		_moved = new Transform?[Count];
		_trackWheels = shape.Parts.Where( x => x.Type is "TreadWheelGround" or "TreadWheelIdler" ).ToList();
		_trackSpins = new float[_trackWheels.Count];

		foreach ( var part in shape.Parts )
		{
			if ( part.Type is not ("SwingArm" or "WheelHub" or "SteeringJoint") ) continue;
			VehicleDynamics.Wheel nearest = null;
			float least = float.MaxValue;
			foreach ( var wheel in dynamics.Wheels )
			{
				var to = part.Place.PointToLocal( wheel.Part.Place.Position );
				// An arm's wheel is ahead of it
				if ( part.Type == "SwingArm" && to.x <= 0 || to.Length >= least ) continue;
				(nearest, least) = (wheel, to.Length);
			}
			if ( nearest is null ) continue;
			var pivot = part.Place.PointToLocal( nearest.Part.Place.Position );
			if ( part.Type != "SwingArm" )
			{
				_hubs.Add( new Hung( part, nearest, pivot, Vector3.Zero ) );
				continue;
			}
			var bias = Vector3.Zero;
			if ( shape.Tags.Find( x => x.Name == "suspension_pivot" && x.Bone == part.Bone ) is { } tag )
			{
				bias = part.Place.Rotation * (tag.Place.Position - pivot);
				pivot = tag.Place.Position;
			}
			_arms.Add( new Hung( part, nearest, pivot, bias ) );
		}
	}

	/// <summary>Moves a part from where it is when nothing moves it: what is on it moves with it.</summary>
	/// <param name="alone">Whether what it is on doesn't move it as well.</param>
	public void Set( int bone, Transform moved, bool alone = false )
	{
		_own[bone] = moved;
		_ownSet[bone] = true;
		_alone[bone] = alone;
		Array.Clear( _moved );
	}

	/// <summary>A part that isn't there, with what is on it.</summary>
	public void Hide( int bone )
	{
		foreach ( var part in _shape.Parts )
			if ( Within( part.Bone, bone ) ) _hidden.Add( part.Bone );
	}

	bool Within( int bone, int of )
	{
		// No chain of them is as long
		for ( int n = 0; bone > 0 && n < 16; n++ )
		{
			if ( bone == of ) return true;
			bone = _shape.OnBone( bone )?.On ?? 0;
		}
		return false;
	}

	/// <summary>Turned about a place.</summary>
	public static Transform About( Vector3 place, Rotation turn ) => new( place - turn * place, turn );

	/// <summary>A part from where it would be to somewhere else.</summary>
	static Transform To( Transform rest, Vector3 place, Rotation turn )
	{
		var by = turn * rest.Rotation.Inverse;
		return new Transform( place - by * rest.Position, by );
	}

	/// <summary>How a bone is moved from its rest, in the vehicle's axes.</summary>
	public Transform Moved( int bone )
	{
		if ( bone <= 0 || bone >= Count ) return Transform.Zero;
		if ( _moved[bone] is { } known ) return known;
		// So that a ring of them doesn't go on
		_moved[bone] = Transform.Zero;
		var on = !_alone[bone] && _shape.OnBone( bone ) is { On: > 0 } part ? Moved( part.On ) : Transform.Zero;
		var moved = _ownSet[bone] ? on.ToWorld( _own[bone] ) : on;
		_moved[bone] = moved;
		return moved;
	}

	/// <summary>Where a part is, on the vehicle.</summary>
	public Transform Place( VehicleShape.Part part ) => Moved( part.Bone ).ToWorld( part.Place );

	/// <summary>Where a tag is, on the vehicle.</summary>
	public Transform Place( VehicleShape.Tag tag )
	{
		var rest = _shape.OnBone( tag.Bone ) is { } part ? part.Place.ToWorld( tag.Place ) : tag.Place;
		return Moved( tag.Bone ).ToWorld( rest );
	}

	/// <param name="world">Where the vehicle is.</param>
	/// <param name="cast">How far down a track's wheel finds the ground, 0 to 1; null: not at all.</param>
	public void Update( Transform world, float delta, Func<Vector3, Vector3, float?> cast )
	{
		MoveWheels();
		MoveTrackWheels( world, delta, cast );
		foreach ( var (bone, open) in Doors )
		{
			if ( _shape.Hinges.Find( x => x.Bone == bone ) is not { } hinge || _shape.OnBone( bone ) is not { } part ) continue;
			var on = _shape.OnBone( part.On )?.Place ?? Transform.Zero;
			Set( bone, About( on.PointToWorld( hinge.Through ), Rotation.FromAxis( on.Rotation * hinge.Axis, hinge.Most * open ) ) );
		}
	}

	/// <summary>Where each wheel's hardpoint is this frame: one kept, not made each frame (made as first wanted, for one hotloaded with old code).</summary>
	Dictionary<VehicleDynamics.Wheel, Vector3> _hardpoints;

	void MoveWheels()
	{
		var hardpoints = _hardpoints ??= new();
		hardpoints.Clear();
		foreach ( var wheel in _dynamics.Wheels ) hardpoints[wheel] = VehicleShape.FromGame( wheel.Hardpoint );
		foreach ( var arm in _arms )
		{
			var rest = arm.Part.Place;
			var at = hardpoints[arm.Wheel] + Vector3.Down * arm.Wheel.SpringLength * M;
			var local = rest.PointToLocal( at + arm.Bias );
			float length = arm.Pivot.Length;
			if ( length < 0.01f ) continue;
			float swing = MathF.Asin( (local.z / length).Clamp( -1, 1 ) ) - MathF.Asin( (arm.Pivot.z / length).Clamp( -1, 1 ) );
			// About its left: up is the other way round
			var turn = rest.Rotation * Rotation.FromAxis( Vector3.Left, -swing.RadianToDegree() );
			Set( arm.Part.Bone, To( rest, rest.Position, turn ), true );
			var wheel = rest.Position + turn * arm.Pivot - arm.Bias;
			hardpoints[arm.Wheel] = wheel.WithZ( hardpoints[arm.Wheel].z );
		}
		foreach ( var wheel in _dynamics.Wheels )
		{
			var at = hardpoints[wheel] + Vector3.Down * wheel.SpringLength * M;
			var steered = Rotation.FromYaw( -wheel.Steering.RadianToDegree() );
			var turn = steered * Rotation.FromAxis( Vector3.Left, wheel.SpinAngle.RadianToDegree() );
			Set( wheel.Part.Bone, To( wheel.Part.Place, at, turn * wheel.Part.Place.Rotation ), true );
			foreach ( var hub in _hubs )
			{
				if ( hub.Wheel != wheel ) continue;
				var turned = hub.Part.Type == "WheelHub" ? steered * hub.Part.Place.Rotation : hub.Part.Place.Rotation;
				Set( hub.Part.Bone, To( hub.Part.Place, at - turned * hub.Pivot, turned ), true );
			}
		}
	}

	/// <summary>Those in tracks turn as fast as the ground goes by, and follow it.</summary>
	void MoveTrackWheels( Transform world, float delta, Func<Vector3, Vector3, float?> cast )
	{
		float bigger = Bigger * M;
		for ( int n = 0; n < _trackWheels.Count; n++ )
		{
			var part = _trackWheels[n];
			float radius = part.Size.Size.z / 2;
			if ( radius < 0.1f ) continue;
			var place = part.Place.Position;
			float travel = SpeedAt( place ) * M * delta;
			if ( MathF.Abs( travel ) < 0.001f * M ) travel = 0;
			_trackSpins[n] = (_trackSpins[n] + travel / radius) % MathF.Tau;
			if ( part.Type == "TreadWheelGround" && cast is not null )
			{
				float full = radius + bigger;
				var from = place + Vector3.Up * (full / 2 - bigger);
				var end = from + Vector3.Down * full * 2;
				float share = cast( world.PointToWorld( from ), world.PointToWorld( end ) ) ?? 1;
				place = Vector3.Lerp( from, end, share ) + Vector3.Up * full;
			}
			Set( part.Bone, To( part.Place, place, Rotation.FromAxis( Vector3.Left, _trackSpins[n].RadianToDegree() ) * part.Place.Rotation ), true );
		}
	}

	/// <summary>How much bigger than they look its wheels are, in metres.</summary>
	public float Bigger { get; init; }

	/// <summary>How fast a place on it goes forward, in metres a second.</summary>
	public float SpeedAt( Vector3 place )
	{
		var from = VehicleShape.ToGame( place ) - _dynamics.CentreOfMass;
		var arm = _dynamics.Right * from.X + _dynamics.Up * from.Y + _dynamics.Forward * from.Z;
		float speed = System.Numerics.Vector3.Dot( _dynamics.Velocity + System.Numerics.Vector3.Cross( _dynamics.Spin, arm ), _dynamics.Forward );
		return MathF.Abs( speed ) < 0.01f ? 0 : speed;
	}

	/// <summary>Where the chassis is moved to, in the vehicle's axes; null: where it is made (only a walker's moves, <see cref="WalkerBody"/>).</summary>
	public Transform? Chassis { get; set; }

	/// <summary>Puts the model's bones where the parts are.</summary>
	public void Pose( SceneModel model, Transform world )
	{
		if ( Chassis is { } chassis ) model.SetBoneWorldTransform( 0, world.ToWorld( chassis ) );
		foreach ( var part in _shape.Parts )
		{
			var moved = Moved( part.Bone );
			model.SetBoneWorldTransform( part.Bone, world.ToWorld( new Transform( moved.PointToWorld( part.Place.Position ), moved.Rotation, _hidden.Contains( part.Bone ) ? 0 : 1 ) ) );
		}
		foreach ( var light in _shape.Lights )
		{
			bool on = light.Kind switch { "Brake" => BrakeLights, "Reverse" => ReverseLights, "Head" or "Tail" or "Fog" => HeadLights, _ => false };
			// One on the chassis moves with it, if it moves
			var moved = light.Parent == 0 && Chassis is { } carried ? carried : Moved( light.Parent );
			var place = world.ToWorld( new Transform( moved.PointToWorld( light.Place ), moved.Rotation ) );
			bool hidden = _hidden.Contains( light.Parent );
			model.SetBoneWorldTransform( light.Off, place.WithScale( on || hidden ? 0 : 1 ) );
			model.SetBoneWorldTransform( light.On, place.WithScale( on && !hidden ? 1 : 0 ) );
		}
	}
}
