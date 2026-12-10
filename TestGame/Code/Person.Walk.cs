using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// A person walking a path as Guerrilla's do (human_move_pathfind RM 0xAC9960, human_move_walk_process RM 0xAC85E0): toward its next point, which
/// it has reached within max(0.3, 0.08 × its speed) while the point is still ahead along the way on (0.1 m otherwise); a point further on taken
/// in its place when the mesh shows it (every 150 ms), corners turned on a 1 m arc, hulls looked for over the next 15 m (every 150-300 ms) and gone
/// round, and things in the way pushed aside from. Its speed is its walk's or run's own (pathfinding's move_speed -1: the clip's root motion).
/// Places are in Guerrilla's metres and axes (<see cref="Navigation.FromWorld"/>).
/// </summary>
public sealed partial class Person
{
	public PathAsker Asker { get; } = new();
	public List<PathNode> Path { get; private set; }
	/// <summary>Where it is going in the end (eventual_goal_pos), in Guerrilla's place.</summary>
	public Vec3 Goal { get; private set; }
	public bool Going => _wants || Path is not null;
	/// <summary>Whether it moves (a standing person is a detour hull: 0.01 m/s).</summary>
	public bool Moving => _speed > 0.01f;
	public PathResult LastResult { get; private set; }
	/// <summary>Why it last stopped going, for the debug view.</summary>
	public string Why { get; private set; } = "";

	bool _wants, _running, _arrived = true;
	float _speed, _again, _shortcut, _detour, _hint;
	Vector3 _velocity;
	/// <summary>The navigation the person is walked by; null while it isn't made.</summary>
	Navigation Nav => Scene.GetSystem<Navigation>();

	/// <summary>Sends it to a place (ai_system::pathfind_to RM 0x68F040): walking or running. Nothing within 0.3 m (MIN_PATH_DIST).</summary>
	public void GoTo( Vector3 place, bool run = false )
	{
		Goal = Navigation.FromWorld( place );
		_running = run;
		_wants = Vec3.Distance( Goal, Navigation.FromWorld( WorldPosition ) ) > 0.3f;
		_arrived = !_wants;
		_unstick = _short = _legs = 0;
		_stuckFor = 0;
	}

	public void Stop()
	{
		_wants = false;
		Path = null;
		_smoothing = false;
	}

	/// <summary>Each frame, before it is animated: how fast it wants to go, in metres a second.</summary>
	void Walk( float delta )
	{
		if ( Thing is not { Dead: false } || GetComponent<BodyRagdoll>() is { Limp: true } || Nav is not { } nav )
		{
			_speed = 0;
			return;
		}
		var at = Navigation.FromWorld( WorldPosition );
		if ( _wants && Time.Now >= _again && nav.MaySearch( this ) )
		{
			// ai_system::pathfind_to: asked again no sooner than 0.9-1.1 s after
			_again = Time.Now + Game.Random.Float( 0.9f, 1.1f );
			_wants = false;
			Set( nav, nav.Pathfind( Asker, at, Goal, -1, out var result ) );
			LastResult = result;
			if ( Path is null && result != PathResult.Success ) (_arrived, Why) = (true, result.ToString());
			else if ( Path is null ) Why = "already there";
		}
		float wanted = 0;
		if ( Path is not null && !Paused() ) wanted = Follow( nav, at, delta );
		Stuck( nav, at, delta );
		Move( wanted, delta );
	}

	/// <summary>A new path (init_path_following_data RM 0xA0AEB0): one point within 0.3 m is already there.</summary>
	void Set( Navigation nav, List<PathNode> path )
	{
		Path = path;
		_smoothing = false;
		_shortcut = _detour = 0;
		if ( path is null || path.Count == 0 ) { Path = null; return; }
		nav.Forget( this );
		if ( path.Count == 1 && Vec3.DistanceSquared( path[0].Pos, Navigation.FromWorld( WorldPosition ) ) < 0.09f ) { Path = null; return; }
		if ( path[0].Cell >= 0 && (nav.CellOf( path[0].Cell ).Flags & 0x08) == 0 ) Asker.Hint = path[0].Cell;
		Smooth( nav );
	}

	/// <summary>The walk process: where it steers this frame, and how fast it wants to go.</summary>
	float Follow( Navigation nav, Vec3 at, float delta )
	{
		var head = Path[0];
		var target = head.Pos;
		float r = MathF.Max( 0.3f, 0.08f * _speed );

		// The shortcut (human_move_visibility_process RM 0xA0B550): every 150 ms, the second point seen across the mesh takes the first's place
		bool shortcut = false;
		_shortcut -= delta;
		if ( _shortcut <= 0 && Path.Count >= 2 && Path[1].Cell >= 0 && Asker.Hint >= 0 && !(head.Hull >= 0 && head.Hull < nav.Compounds.Count && Navigation.Inside( nav.Compounds[head.Hull], at )) )
		{
			_shortcut = 0.15f;
			if ( nav.Sees( Asker.Hint, at, Path[1].Cell, Path[1].Pos ) )
			{
				Path.RemoveAt( 0 );
				head = Path[0];
				target = head.Pos;
				shortcut = true;
				_smoothing = false;
				Smooth( nav );
			}
		}
		if ( _smoothing ) target = OnArc( at );

		// Hulls on the way (human_move_check_detour_hulls RM 0xA0B670): every 150-300 ms; the cell it is on every 0.5-1 s
		_detour -= delta;
		_hint -= delta;
		if ( _hint <= 0 )
		{
			_hint = Game.Random.Float( 0.5f, 1 );
			if ( nav.CellFrom( Asker.Hint, at, Navigation.Traversal.Enabled, false, out _ ) is >= 0 and var cell ) Asker.Hint = cell;
		}
		if ( _detour <= 0 )
		{
			_detour = Game.Random.Float( 0.15f, 0.3f );
			if ( nav.Detour( Asker, this, at, Asker.Hint, Path, Goal, out bool failed ) )
			{
				_smoothing = false;
				head = Path[0];
				target = head.Pos;
			}
			if ( failed )
			{
				Why = "no way round a hull";
				Stop();
				return 0;
			}
		}

		// Pushed aside by what is in the way (bb_pf_calculate_turn_to_target RM 0xB15DF0)
		var steer = Repulse( nav, at, target, !shortcut, out bool near );
		var way = Flat( steer - at );
		if ( way.LengthSquared() < 1e-8f ) way = Flat( target - at );
		if ( way.LengthSquared() > 1e-8f ) _steer = Vec2.Normalize( way );

		// Turning where it stands: no point is reached till it faces the way (human_move_turn_to_target, 0.0005 rad)
		if ( _speed < 0.01f && MathF.Abs( TurnLeft() ) > 0.0005f ) return 0;

		if ( _smoothing )
		{
			// The arc ends within 0.1 m of where it meets the line on, or once it is as long as it was
			var c = _centre;
			var now = Flat( at ) - c;
			if ( Vec2.DistanceSquared( Flat( at ), Flat( _startPos ) ) > 0.04f )
			{
				var start = Flat( _startPos ) - c;
				float angle = MathF.Acos( Math.Clamp( Vec2.Dot( now, start ) / (Radius * Radius), -1, 1 ) );
				if ( Vec2.Dot( _startForward, now ) < 0 ) angle = 2 * MathF.PI - angle;
				if ( Vec2.DistanceSquared( Flat( at ), Flat( _smoothPoint ) ) < 0.01f || angle * Radius > _curve ) _smoothing = false;
			}
			return Speed();
		}

		// Advancing: several points a frame if need be
		for ( int guard = 0; guard < 16 && Path is not null; guard++ )
		{
			head = Path[0];
			var to = Flat( head.Pos - at );
			float dist = to.Length();
			var dir = dist > 1e-6f ? to / dist : Vec2.Zero;
			bool reached = Vec2.Dot( Flat( head.Normal ), dir ) > 0 && dist <= r || dist <= 0.1f || near && Path.Count > 1;
			if ( !reached ) return Speed();
			Path.RemoveAt( 0 );
			if ( Path.Count > 0 )
			{
				Smooth( nav );
				if ( _smoothing ) return Speed();
				continue;
			}
			// The end: one off the mesh, on the network, is searched on from at once (human_pathfind_to); one left to search on asks again
			Path = null;
			if ( (head.Cell < 0 || Asker.Partial) && _legs++ < 8 ) { _wants = true; _again = head.Cell < 0 ? 0 : _again; }
			// Ours, as the AI's go-to does (it isn't done pathfinding): a walk that ended more than 1.5 m short asks again, three times at most
			else if ( Vec2.Distance( Flat( at ), Flat( Goal ) ) > 1.5f && _short++ < 3 ) (_wants, Why) = (true, "ended short");
			else (_arrived, Why) = (true, Vec2.Distance( Flat( at ), Flat( Goal ) ) > 1.5f ? "ended short" : "arrived");
			return 0;
		}
		return Speed();
	}

	/// <summary>Its walk's or run's own speed, in metres a second: the clip's root motion over its length.</summary>
	float Speed()
	{
		if ( _mixed?.Mixer?.Set is not { } set || set.State( _running ? "run" : "walk" ) is not { } entry || entry.Blend.Parts.Count == 0 || set.Clip( entry.Blend.Parts[0].Clip ) is not { } clip || clip.Length <= 0 )
			return _running ? 4.5f : 1.3f;
		return clip.Movement.WithZ( 0 ).Length / clip.Length / M;
	}

	Vec2 _steer = Vec2.UnitY;
	static Vec2 Flat( Vec3 v ) => new( v.X, v.Z );

	/// <summary>Its heading in Guerrilla's axes: x right, z forward.</summary>
	Vec2 Facing()
	{
		var f = WorldRotation.Forward;
		return Vec2.Normalize( new Vec2( -f.y, f.x ) + new Vec2( 1e-6f, 0 ) );
	}

	/// <summary>How far it has to turn to face the way it steers, in radians: above 0 to its left.</summary>
	float TurnLeft()
	{
		var f = Facing();
		return MathF.Atan2( f.X * _steer.Y - f.Y * _steer.X, Vec2.Dot( f, _steer ) );
	}

	/// <summary>
	/// It moves the way it steers at once, its speed going to what it wants at 40 m/s² (human_controller_process_pre RM 0xA7B580), on the ground
	/// under it; it turns to face that way. Ours: 540 degrees a second, 0.35 of it walking (human_spinebend_rotate_body RM 0xAB63F0 gives 56.55
	/// × turn speed, × 0.35 walking out of combat, in units not followed).
	/// </summary>
	void Move( float wanted, float delta )
	{
		var forward = GeoMod.Units.Direction( new Vec3( _steer.X, 0, _steer.Y ) );
		_speed = Towards( _speed, wanted, 40 * delta );
		_velocity = forward * _speed * M;
		float turn = TurnLeft();
		if ( _speed > 0 || MathF.Abs( turn ) > 0.0005f && (Path is not null || Doing != Intent.None) )
		{
			float rate = MathX.DegreeToRadian( 540 ) * (_running || _speed <= 0 ? 1 : 0.35f) * delta;
			float yaw = WorldRotation.Yaw() + MathX.RadianToDegree( Math.Clamp( turn, -rate, rate ) );
			WorldRotation = Rotation.FromYaw( yaw );
		}
		if ( _speed <= 0 ) return;
		WorldPosition = Step( WorldPosition, _velocity * delta );
	}

	/// <summary>
	/// Ours, as a character proxy would: walls stop it above its step (a capsule of its width swept from 0.5 m up, sliding along what it meets), and it
	/// stands on what is under it within 0.5 m up and 1.5 m down if that is no steeper than the player may stand on (0.72); else it keeps its height.
	/// </summary>
	Vector3 Step( Vector3 from, Vector3 move )
	{
		const float StepUp = 0.5f, Down = 1.5f, Steep = 0.72f;
		var body = new Capsule( Vector3.Up * (StepUp + Width) * M, Vector3.Up * MathF.Max( StepUp + Width, 1.6f ) * M, Width * M );
		for ( int k = 0; k < 2 && move.LengthSquared > 1e-4f; k++ )
		{
			var hit = Scene.Trace.Capsule( body, from, from + move ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( BodyRagdoll.Tag ).WithoutTags( "person" ).Run();
			if ( !hit.Hit ) break;
			var normal = hit.Normal.WithZ( 0 ).Normal;
			var free = move * hit.Fraction;
			var rest = move - free;
			from += free - move.Normal * 0.01f * M * (hit.Fraction > 0 ? 1 : 0);
			move = rest - normal * rest.Dot( normal );
		}
		var next = OffPlayer( from, from + move );
		var ground = Scene.Trace.Ray( next + Vector3.Up * StepUp * M, next + Vector3.Down * Down * M ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( BodyRagdoll.Tag ).WithoutTags( "person" ).Run();
		if ( ground.Hit && ground.Normal.z >= Steep ) next = ground.EndPosition;
		else if ( ground.Hit && ground.EndPosition.z < from.z ) next = ground.EndPosition;
		else next.z = from.z;
		return next;
	}

	/// <summary>
	/// Ours, as Guerrilla's character proxies keep a human and the player apart (the player's controller here has no collider for its sweep to meet):
	/// a step that would take it within his width and its own of the player, standing among the same heights, ends on that circle instead, so it slides
	/// round him. One already nearer may only move away.
	/// </summary>
	Vector3 OffPlayer( Vector3 from, Vector3 next )
	{
		if ( Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault() is not { } player || player.Thing is not { Dead: false } || player.Down ) return next;
		var him = player.WorldPosition;
		if ( MathF.Abs( next.z - him.z ) > 1.8f * M ) return next;
		// His controller's capsule is 0.4 m across (GuerrillaPlayer.Radius)
		float apart = (Width + 0.4f) * M;
		var off = (next - him).WithZ( 0 );
		if ( off.Length >= apart ) return next;
		var was = (from - him).WithZ( 0 );
		if ( off.Length > was.Length ) return next;
		var way = off.Length > 0.01f ? off.Normal : was.Length > 0.01f ? was.Normal : WorldRotation.Backward;
		var on = him + way * apart;
		return was.Length < apart ? from : new Vector3( on.x, on.y, next.z );
	}

	static float Towards( float from, float to, float by ) => from < to ? MathF.Min( to, from + by ) : MathF.Max( to, from - by );

	// Turning corners on an arc (rfg_pf_calculate_smoothing_info RM 0xB1C610)
	const float Radius = 1;
	bool _smoothing, _right;
	Vec2 _centre, _startForward;
	Vec3 _smoothPoint, _startPos;
	float _curve;

	/// <summary>
	/// The arc round a corner: for a person standing (not crouched) and more than 30° off its next point, of the two circles of 1 m beside its way, the
	/// one whose arc to where its tangent meets the point is shortest with the tangent, the arc no more than 3π/2 and over the mesh at every 0.192
	/// rad, the tangent seen across it. The tangent point goes in at the front of the path.
	/// </summary>
	void Smooth( Navigation nav )
	{
		_smoothing = false;
		if ( Path is null || Path.Count == 0 ) return;
		var at = Navigation.FromWorld( WorldPosition );
		int k = Vec3.DistanceSquared( Path[0].Pos, at ) < 0.1f ? 1 : 0;
		if ( k >= Path.Count ) return;
		var target = Path[k].Pos;
		var d = Vec3.Normalize( target - at + new Vec3( 0, 0, 1e-6f ) );
		var f = Facing();
		float facing = Vec2.Dot( Flat( d ), f );
		if ( facing > 0.866f || _speed > 3.4f && facing <= 0 ) return;
		var p = Flat( at );
		var goal = Flat( target );
		float best = float.MaxValue;
		for ( int side = -1; side <= 1; side += 2 )
		{
			var right = new Vec2( f.Y, -f.X );
			var c = p + side * Radius * right;
			var v = goal - c;
			float distance = v.Length();
			if ( distance < Radius + 1e-3f ) continue;
			var r0 = (p - c) / Radius;
			var m0 = side * new Vec2( r0.Y, -r0.X );
			float phi0 = MathF.Atan2( Vec2.Dot( m0, v ), Vec2.Dot( r0, v ) ), spread = MathF.Acos( Radius / distance );
			float phi = float.MaxValue;
			foreach ( float candidate in new[] { phi0 + spread, phi0 - spread } )
			{
				float a = (candidate % (2 * MathF.PI) + 2 * MathF.PI) % (2 * MathF.PI);
				var radial = r0 * MathF.Cos( a ) + m0 * MathF.Sin( a );
				var motion = side * new Vec2( radial.Y, -radial.X );
				if ( Vec2.Dot( motion, goal - (c + radial * Radius) ) > 0 && a < phi ) phi = a;
			}
			if ( phi * Radius > 4.712f ) continue;
			// Over the mesh along the arc and the tangent (nav_cell_check_curve RM 0xB17110)
			bool clear = true;
			int cell = Asker.Hint;
			var last = at;
			for ( float a = 0.192f; clear; a += 0.192f )
			{
				float step = MathF.Min( a, phi );
				var q = c + (r0 * MathF.Cos( step ) + m0 * MathF.Sin( step )) * Radius;
				var point = new Vec3( q.X, at.Y, q.Y );
				int next = nav.CellFrom( cell, point, Navigation.Traversal.Enabled, false, out var on );
				clear = next >= 0 && cell >= 0 && nav.Sees( cell, last, next, on );
				(cell, last) = (next, on);
				if ( step >= phi ) break;
			}
			if ( !clear || Path[k].Cell >= 0 && !nav.Sees( cell, last, Path[k].Cell, target ) ) continue;
			float length = phi * Radius + Vec2.Distance( Flat( last ), goal );
			if ( length >= best ) continue;
			best = length;
			(_centre, _right, _curve, _smoothPoint) = (c, side > 0, phi * Radius, last);
			_smoothCell = cell;
		}
		if ( best == float.MaxValue ) return;
		_smoothing = true;
		_startPos = at;
		_startForward = f;
		Path.Insert( k, new PathNode { Pos = _smoothPoint, Cell = _smoothCell, Normal = Vec3.Normalize( target - _smoothPoint + new Vec3( 0, 0, 1e-6f ) ) } );
	}

	int _smoothCell = -1;

	/// <summary>Where it steers on the arc: the point π/16 ahead of it round the circle (rfg_pf_get_smoothing_position RM 0xAEC220).</summary>
	Vec3 OnArc( Vec3 at )
	{
		var radial = Flat( at ) - _centre;
		radial = radial.LengthSquared() > 1e-8f ? Vec2.Normalize( radial ) : new Vec2( 1, 0 );
		var motion = (_right ? 1 : -1) * new Vec2( radial.Y, -radial.X );
		const float Ahead = MathF.PI / 16;
		var q = _centre + (radial * MathF.Cos( Ahead ) + motion * MathF.Sin( Ahead )) * Radius;
		return new Vec3( q.X, at.Y, q.Y );
	}

	/// <summary>
	/// Things in the way bend where it steers (bb_pf_calculate_turn_to_target RM 0xB15DF0): up to 8 people, vehicles and loose parts in a box 5 m
	/// wide and 1.9 m high on toward the target, each pushing it sideways, to the side it already faces, by its radius × the speed over the gap
	/// (at most 1000). Gathered again every 200 to 1500 ms. Inside one for 6.25-7.75 s it backs off 1 m. Ours: loose parts and vehicles by their boxes'
	/// radii (Guerrilla: 0.5 of their diagonals), merged repulsors not made.
	/// </summary>
	Vec3 Repulse( Navigation nav, Vec3 at, Vec3 target, bool collect, out bool near )
	{
		near = false;
		_repelIn -= Time.Delta;
		float s = MathF.Max( _speed, 0.1f );
		if ( _repelIn <= 0 && collect )
		{
			_repelIn = Math.Clamp( Game.Random.Float( 1000, 1500 ) / s, 200, 1500 ) / 1000;
			Gather( at, target );
		}
		var way = Flat( target - at );
		float dist = way.Length();
		if ( dist < 1e-4f || _repulsors.Count == 0 ) return target;
		way /= dist;
		var push = Vec2.Zero;
		bool inside = false;
		foreach ( var (centre, radius) in _repulsors )
		{
			var off = centre - Flat( at );
			if ( Vec2.Dot( off, way ) < 0 ) continue;
			float gap = off.Length() - 0.5f - radius;
			if ( gap > 10 ) continue;
			if ( gap <= 0 ) { inside = true; gap = 0.01f; }
			if ( Vec2.DistanceSquared( centre, Flat( target ) ) < radius * radius && radius + 1 > dist ) near = true;
			float m = MathF.Min( radius * s / gap, 1000 );
			// Sideways to the way, away from the side the thing is on
			var side = new Vec2( way.Y, -way.X );
			if ( Vec2.Dot( side, off ) > 0 ) side = -side;
			push += side * m;
		}
		_inRepulsor = inside ? _inRepulsor + Time.Delta : 0;
		if ( _inRepulsor > _backOffAfter )
		{
			_inRepulsor = 0;
			_backOffAfter = Game.Random.Float( 6.25f, 7.75f );
			return at - new Vec3( way.X, 0, way.Y );
		}
		var v = way * s + push;
		return v.LengthSquared() < 1e-8f ? target : at + new Vec3( v.X, 0, v.Y );
	}

	readonly List<(Vec2 Centre, float Radius)> _repulsors = new();
	float _repelIn, _inRepulsor, _backOffAfter = 7;

	void Gather( Vec3 at, Vec3 target )
	{
		_repulsors.Clear();
		var way = Flat( target - at );
		float length = way.Length();
		if ( length < 1e-4f ) return;
		way /= length;
		bool Within( Vec3 p )
		{
			var off = Flat( p - at );
			float along = Vec2.Dot( off, way ), across = MathF.Abs( off.X * way.Y - off.Y * way.X );
			return along >= 0 && along <= length && across <= 2.5f && p.Y >= at.Y - 0.5f && p.Y <= at.Y + 1.9f;
		}
		foreach ( var other in Scene.GetAllComponents<Person>() )
		{
			if ( other == this || _repulsors.Count >= 8 || other.Thing is not { Dead: false } ) continue;
			var p = Navigation.FromWorld( other.WorldPosition );
			if ( Within( p ) && Vec2.Distance( Flat( p ), Flat( at ) ) > 0.5f ) _repulsors.Add( (Flat( p ), 0.5f) );
		}
		foreach ( var vehicle in Scene.GetAllComponents<GuerrillaVehicle>() )
		{
			if ( _repulsors.Count >= 8 ) break;
			var box = vehicle.GameObject.GetBounds();
			var p = Navigation.FromWorld( box.Center );
			if ( Within( p with { Y = at.Y } ) ) _repulsors.Add( (Flat( p ), 0.5f * box.Size.WithZ( 0 ).Length / M) );
		}
	}

	// Waiting for another to pass (do_avoidance_pause RM 0xA08500)
	float _pausedUntil, _avoidAgain;

	bool Paused() => Time.Now < _pausedUntil;

	/// <summary>
	/// Two people touching (npc_collide_npc RM 0xA2F220), each looked at no more than once a second: crossing, the one farther from where they cross
	/// waits 2 s; going the same way, the one behind waits 2 s; head on or meeting one who stands in front, that one steps 2 m aside and this one
	/// waits 0.5 s.
	/// </summary>
	void Avoid( Navigation nav, Vec3 at )
	{
		if ( Path is null || Time.Now < _avoidAgain ) return;
		var a = Path.Count > 0 ? Flat( Path[0].Pos - at ) : _steer;
		if ( a.LengthSquared() < 1e-8f ) return;
		a = Vec2.Normalize( a );
		foreach ( var other in Scene.GetAllComponents<Person>() )
		{
			if ( other == this || other.Thing is not { Dead: false } || Time.Now < other._avoidAgain ) continue;
			var b = Navigation.FromWorld( other.WorldPosition );
			if ( Vec2.DistanceSquared( Flat( b ), Flat( at ) ) > 0.65f * 0.65f || MathF.Abs( b.Y - at.Y ) > 1.5f ) continue;
			_avoidAgain = other._avoidAgain = Time.Now + 1;
			if ( other.Path is { Count: > 0 } && Flat( other.Path[0].Pos - b ) is var bw && bw.LengthSquared() > 1e-8f )
			{
				var bDir = Vec2.Normalize( bw );
				float dot = Vec2.Dot( a, bDir );
				if ( Cross( Flat( at ), Flat( Path[0].Pos ), Flat( b ), Flat( other.Path[0].Pos ), out var where ) )
				{
					if ( dot > -0.9f )
					{
						var farther = Vec2.Distance( Flat( at ), where ) > Vec2.Distance( Flat( b ), where ) ? this : other;
						farther._pausedUntil = Time.Now + 2;
					}
					else { other.StepAside( nav, -bDir ); _pausedUntil = Time.Now + 0.5f; }
				}
				else if ( dot > 0.7071f )
				{
					var behind = Vec2.Dot( Flat( b ) - Flat( at ), a ) > 0 ? this : other;
					behind._pausedUntil = Time.Now + 2;
				}
				else if ( dot < -0.9f ) { other.StepAside( nav, -bDir ); _pausedUntil = Time.Now + 0.5f; }
			}
			else if ( Vec2.Dot( Vec2.Normalize( Flat( b ) - Flat( at ) + new Vec2( 1e-6f, 0 ) ), a ) > 0.7071f )
			{
				other.StepAside( nav, Vec2.Normalize( Flat( b ) - Flat( at ) + new Vec2( 1e-6f, 0 ) ) );
				_pausedUntil = Time.Now + 0.5f;
			}
			return;
		}
	}

	static bool Cross( Vec2 a, Vec2 b, Vec2 c, Vec2 d, out Vec2 where )
	{
		where = default;
		Vec2 r = b - a, s = d - c;
		float cross = r.X * s.Y - r.Y * s.X;
		if ( MathF.Abs( cross ) < 1e-9f ) return false;
		var q = c - a;
		float t = (q.X * s.Y - q.Y * s.X) / cross, u = (q.X * r.Y - q.Y * r.X) / cross;
		if ( t < 0 || t > 1 || u < 0 || u > 1 ) return false;
		where = a + r * t;
		return true;
	}

	/// <summary>
	/// Out of the way (request_avoidance RM 0xA080C0, move_out_of_way_goal): 2 m along the way it is pushed, else back, else to one side, where the
	/// mesh is clear; walked to without arcs, given up after 3 s; then on to where it was going.
	/// </summary>
	void StepAside( Navigation nav, Vec2 way )
	{
		var at = Navigation.FromWorld( WorldPosition );
		int cell = nav.CellFrom( Asker.Hint, at, Navigation.Traversal.Enabled, false, out _ );
		if ( cell < 0 ) return;
		var side = Game.Random.Float() < 0.51f ? new Vec2( way.Y, -way.X ) : new Vec2( -way.Y, way.X );
		foreach ( var w in new[] { way, -way, side } )
		{
			var to = at + new Vec3( w.X, 0, w.Y ) * 2;
			int toCell = nav.CellAt( to, Navigation.Traversal.Enabled, false, out var on );
			if ( toCell < 0 || !nav.Sees( cell, at, toCell, on ) ) continue;
			_aside = (Goal, _running, Path is not null || _wants, Time.Now + 3);
			Path = new List<PathNode> { new() { Pos = on, Cell = toCell, Normal = new Vec3( w.X, 0, w.Y ) } };
			_smoothing = false;
			_running = false;
			return;
		}
	}

	(Vec3 Goal, bool Running, bool Going, float Until)? _aside;

	// Stuck (bb_pf_check_for_obstructed_destinations RM 0xAFC470, bb_pf_check_extended_stuck RM 0xAFC5F0, unstick_action::do_action RM 0x6B5500)
	float _stuckCheck, _stuckFor, _unstickIn;
	int _unstick, _short, _legs;
	Vec3 _stuckFrom, _lastAt;
	public bool IsStuck { get; private set; }

	/// <summary>
	/// Stuck: no more than 0.5 m in a second while it means to walk. Ten seconds within 3 m of a place: it tries, each 1-2.5 s, to search again for its
	/// goal, then for the nearest point of the mesh, then for a point in its cell, then for a place within 20 m. Ours: then it gives up and stands.
	/// </summary>
	void Stuck( Navigation nav, Vec3 at, float delta )
	{
		Avoid( nav, at );
		if ( _aside is { } aside && (Path is null || Time.Now > aside.Until) )
		{
			_aside = null;
			if ( aside.Going ) { Goal = aside.Goal; _running = aside.Running; _wants = true; Path = null; }
		}
		if ( Path is null && !_wants )
		{
			_stuckFor = 0;
			IsStuck = false;
			return;
		}
		_stuckCheck += delta;
		if ( _stuckCheck >= 1 )
		{
			_stuckCheck = 0;
			IsStuck = Vec3.DistanceSquared( at, _lastAt ) <= 0.25f && _speed <= 0.25f && !Paused();
			_lastAt = at;
		}
		if ( Vec3.Distance( at, _stuckFrom ) > 3 ) { _stuckFrom = at; _stuckFor = 0; return; }
		_stuckFor += delta;
		if ( _stuckFor < 10 ) return;
		_unstickIn -= delta;
		if ( _unstickIn > 0 ) return;
		_unstickIn = Game.Random.Float( 1, 2.5f );
		var goal = Goal;
		switch ( _unstick++ )
		{
			case 0: break;
			case 1: if ( nav.ClosestOnMesh( at, out var on, out _ ) ) goal = on; break;
			case 2: if ( Asker.Hint >= 0 ) goal = nav.Centre( Asker.Hint ); break;
			case 3: goal = at + new Vec3( Game.Random.Float( -20, 20 ), 0, Game.Random.Float( -20, 20 ) ); break;
			default: Why = "stuck"; Stop(); _stuckFor = 0; return;
		}
		Set( nav, nav.Pathfind( Asker, at, goal, -1, out _ ) );
	}
}
