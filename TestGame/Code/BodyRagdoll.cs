namespace RfgMountTest;

/// <summary>
/// A person gone limp: the ragdoll its model has (the mount's Ragdoll, Guerrilla's 12 parts) moves its bones instead of its animations. Knocked down
/// it stays down a while (human_ragdoll_set_knockdown_timer, Re-Mars-tered 0xA31480) and then gets up; dead it stays. As in Guerrilla at most 8 lie
/// about at once, the oldest dead one going, and a dead one goes after 210 to 240 s (RFA-Mod's notes, "People: Guerrilla's ragdoll").
/// </summary>
public sealed class BodyRagdoll : Component
{
	const float M = 39.37f;
	const int Most = 8;
	/// <summary>
	/// How long it is kept awake after going limp, in seconds, and how much longer while it still sits or kneels up: its head more than SitsUp metres
	/// above its hips. Ours.
	/// </summary>
	const float Settle = 4, StillUp = 15, SitsUp = 0.3f;
	/// <summary>
	/// A dead body still up when it has stopped, kneeling or propped on its arms, is loosened and pulled over sideways: its upper body sped up by
	/// Topple metres a second each second for TippedFor seconds, up to Topples times, Settle seconds apart at least. Ours: with Guerrilla's limits
	/// (ragdoll.md) a body can stop held up by its joints, every one at its limit: knees at 110 degrees, the spine at 25. Pushed, it stayed up;
	/// without its limits it lay down in a second. So the first time its ball joints may turn twice as far (to 90 at most) and its knees and elbows
	/// bend to Bends degrees; after that its ball joints have no limits at all.
	/// </summary>
	const float Topple = 8, TippedFor = 1, Bends = 150;
	const int Topples = 3;
	/// <summary>What is limp has this tag: what the player moves through.</summary>
	public const string Tag = "ragdoll";

	public SkinnedModelRenderer Body { get; set; }
	public bool Dead { get; private set; }
	/// <summary>Until when it stays down (Time.Now).</summary>
	public float DownUntil { get; set; }
	/// <summary>It may get up: where its hips are on the ground, its heading, and whether it lies on its back.</summary>
	public Action<Vector3, float, bool> Rise { get; set; }

	ModelPhysics _physics;
	float _since, _from, _goneAt = float.MaxValue, _toppled = float.MinValue;
	int _topples;
	Vector3 _tipWay;
	readonly Dictionary<PhysicsBody, (Vector3 Velocity, float Heard)> _was = new();

	/// <summary>Makes a body limp where its bones are now; the same one if it already is.</summary>
	public static BodyRagdoll Start( SkinnedModelRenderer body, bool dead, float down )
	{
		if ( !body.IsValid() || body.Model is not { } model || model.Physics is null ) return null;
		var ragdoll = body.GameObject.GetOrAddComponent<BodyRagdoll>();
		ragdoll.Body = body;
		ragdoll.Dead |= dead;
		ragdoll.DownUntil = MathF.Max( ragdoll.DownUntil, Time.Now + down );
		if ( ragdoll.Dead ) ragdoll._goneAt = Time.Now + Game.Random.Float( 210, 240 );
		if ( !ragdoll._physics.IsValid() ) ragdoll.GoLimp();
		ragdoll.Crowd();
		return ragdoll;
	}

	public bool Limp => _physics.IsValid();

	void GoLimp()
	{
		if ( GetComponent<MixedAnimation>() is { } mixed ) mixed.Enabled = false;
		// Ours: the player walks through what lies about instead of being stopped by it
		GameObject.Tags.Add( Tag );
		_physics = GameObject.AddComponent<ModelPhysics>( false );
		_physics.Model = Body.Model;
		_physics.Renderer = Body;
		_physics.Enabled = true;
		_physics.CopyBonesFrom( Body, true );
		_since = _from = 0;
		_toppled = float.MinValue;
		_topples = 0;
		_was.Clear();
	}

	/// <summary>Too many lie about: the oldest dead goes.</summary>
	void Crowd()
	{
		var all = Scene.GetAllComponents<BodyRagdoll>().Where( x => x.Limp ).ToList();
		if ( all.Count <= Most ) return;
		var oldest = all.Where( x => x.Dead && x != this && x.GetComponent<GuerrillaPlayer>() is null ).OrderBy( x => x._goneAt ).FirstOrDefault();
		oldest?.GameObject.Destroy();
	}

	/// <summary>Its parts' bodies, in the model's order (the mount's Ragdoll: the head, then the hips).</summary>
	IEnumerable<PhysicsBody> Parts => _physics.IsValid() ? _physics.Bodies.Select( x => x.Component?.PhysicsBody ).Where( x => x is not null ) : Enumerable.Empty<PhysicsBody>();

	PhysicsBody Part( int index ) => _physics.IsValid() && index < _physics.Bodies.Count ? _physics.Bodies[index].Component?.PhysicsBody : null;

	/// <summary>Pushes it where it was struck: the part nearest gets it.</summary>
	/// <param name="impulse">In kilogram metres a second.</param>
	public void Push( Vector3 place, Vector3 impulse )
	{
		var part = Parts.OrderBy( x => x.Position.DistanceSquared( place ) ).FirstOrDefault();
		part?.ApplyImpulseAt( place, impulse * M );
	}

	/// <summary>Moves the part nearest where it was struck, in metres a second.</summary>
	public void Nudge( Vector3 place, Vector3 velocity )
	{
		if ( Parts.OrderBy( x => x.Position.DistanceSquared( place ) ).FirstOrDefault() is { } part ) part.Velocity += velocity * M;
	}

	/// <summary>
	/// Throws all of it, in metres a second, and turns its middle, in radians a second: Guerrilla turns only the head, hips, upper body and thighs
	/// (havok_ragdoll_apply_angular_velocity's mask 0x3B, Re-Mars-tered 0x81DAB0), and the arms and shins trail after them.
	/// </summary>
	public void Throw( Vector3 velocity, Vector3 spin )
	{
		if ( !_physics.IsValid() ) return;
		for ( int i = 0; i < _physics.Bodies.Count; i++ )
		{
			if ( _physics.Bodies[i].Component?.PhysicsBody is not { } part ) continue;
			part.Velocity += velocity * M;
			if ( (Turned >> i & 1) != 0 ) part.AngularVelocity += spin;
		}
	}

	/// <summary>
	/// Ours: an explosion throws each part on its own, away from where it went off and faster the nearer the part was, instead of throwing all of it
	/// alike as Guerrilla does (Throw), so the limbs flail. "rfg_ragdoll_blast_parts 0" throws it as Guerrilla does.
	/// </summary>
	[ConVar( "rfg_ragdoll_blast_parts", ConVarFlags.Saved )]
	public static bool BlastsParts { get; set; } = true;

	/// <summary>
	/// Throws it from an explosion: all of it at a speed, in metres a second, along the way it goes, and turns its middle (Throw). With
	/// BlastsParts each part goes its own way from the blast, at the speed times how much nearer it was than the hips (half to twice as fast), the
	/// way's rise kept.
	/// </summary>
	public void Blast( Vector3 at, Vector3 way, float speed, Vector3 spin )
	{
		if ( !_physics.IsValid() ) return;
		if ( !BlastsParts )
		{
			Throw( way * speed, spin );
			return;
		}
		float hips = MathF.Max( Hips.Distance( at ), 0.1f * M );
		for ( int i = 0; i < _physics.Bodies.Count; i++ )
		{
			if ( _physics.Bodies[i].Component?.PhysicsBody is not { } part ) continue;
			var own = (part.Position - at).WithZ( 0 );
			var its = own.Length > 0.01f ? (own.Normal * MathF.Sqrt( MathF.Max( 0, 1 - way.z * way.z ) )).WithZ( way.z ) : way;
			float times = (hips / MathF.Max( part.Position.Distance( at ), 0.1f * M )).Clamp( 0.5f, 2 );
			part.Velocity += its * speed * times * M;
			if ( (Turned >> i & 1) != 0 ) part.AngularVelocity += spin;
		}
	}

	/// <summary>The parts an explosion turns, by the mount's Ragdoll's order (Guerrilla's enum ragdoll_part).</summary>
	const int Turned = 0x3B;

	/// <summary>Where its hips are.</summary>
	public Vector3 Hips => Part( 1 )?.Position ?? WorldPosition;
	/// <summary>How fast its hips go, in metres a second.</summary>
	public Vector3 HipsVelocity => (Part( 1 )?.Velocity ?? Vector3.Zero) / M;

	/// <summary>
	/// Counts from now as from going limp, for how long it is kept awake and how long it may still move before it gets up anyway: for a body that
	/// went limp falling and has come down.
	/// </summary>
	public void Restart() => _from = _since;

	/// <summary>How many times the scene's gravity pulls its parts.</summary>
	public void PullTimes( float times )
	{
		foreach ( var part in Parts ) part.GravityScale = times;
	}

	/// <summary>Tips a body that stopped kneeling up onto its side, the side its head leans to (see Topple).</summary>
	void Tip()
	{
		if ( _since - _toppled < TippedFor )
		{
			foreach ( var part in Parts )
			{
				part.Sleeping = false;
				if ( part.Position.z > Hips.z + 0.1f * M ) part.Velocity += _tipWay * Topple * M * Time.Delta;
			}
			return;
		}
		if ( _since < Settle || _since - _toppled < Settle || _topples >= Topples ) return;
		if ( Part( 0 ) is not { } head || (head.Position.z - Hips.z) < SitsUp * M || Parts.Any( x => x.Velocity.Length > 0.2f * M ) ) return;
		// The thighs' bodies are at the hip joints: from the right one to the left one is the body's left
		var left = (Part( 5 )?.Position ?? Hips) - (Part( 4 )?.Position ?? Hips);
		left = left.WithZ( 0 );
		if ( left.Length < 0.01f ) return;
		left = left.Normal;
		var lean = (head.Position - Hips).Dot( left );
		_tipWay = left * (MathF.Abs( lean ) > 0.02f * M ? MathF.Sign( lean ) : Game.Random.Int( 1 ) * 2 - 1);
		Loosen( _topples > 0 );
		_toppled = _since;
		_topples++;
	}

	/// <summary>Lets its joints turn further, or its ball joints as far as they like (see Topple).</summary>
	void Loosen( bool free )
	{
		foreach ( var joint in _physics.Joints )
		{
			if ( joint.Component is BallJoint ball )
			{
				if ( free )
				{
					ball.SwingLimitEnabled = false;
					ball.TwistLimitEnabled = false;
					continue;
				}
				ball.SwingLimit = ball.SwingLimit.WithY( MathF.Min( ball.SwingLimit.y * 2, 90 ) );
				ball.TwistLimit *= 2;
			}
			else if ( joint.Component is HingeJoint hinge )
			{
				hinge.MinAngle = MathF.Min( hinge.MinAngle, 0 );
				hinge.MaxAngle = MathF.Max( hinge.MaxAngle, Bends );
			}
		}
	}

	/// <summary>Its animations take over again.</summary>
	public void Stop()
	{
		if ( _physics.IsValid() ) _physics.Destroy();
		_physics = null;
		GameObject.Tags.Remove( Tag );
		if ( GetComponent<MixedAnimation>( true ) is { } mixed ) mixed.Enabled = true;
	}

	protected override void OnFixedUpdate()
	{
		if ( !Limp ) return;
		_since += Time.Delta;
		// Ours: the physics doesn't put it to sleep while it is still falling. It starts from a standing pose moving slowly, slower than s&box's
		// sleeping speed, and would stop where it was, kneeling or sitting, until something touched it. Sitting up nearly balanced it tips over so
		// slowly, with Guerrilla's turning damping of 2, that it would sleep sitting: it is kept awake until it lies down, or for StillUp seconds
		if ( _since - _from < Settle || _since < StillUp && (Part( 0 )?.Position.z ?? 0) - Hips.z > SitsUp * M )
			foreach ( var part in Parts ) part.Sleeping = false;
		Hear();
		Shoved();
		if ( Dead )
		{
			Tip();
			if ( Time.Now > _goneAt ) GameObject.Destroy();
			return;
		}
		if ( Time.Now < DownUntil || Rise is null ) return;
		// It gets up once it lies still, or after a while whatever it does
		if ( Parts.Any( x => x.Velocity.Length > 0.5f * M ) && _since - _from < 6 ) return;
		var hips = Part( 1 )?.Transform ?? WorldTransform;
		var ground = Scene.Trace.Ray( hips.Position + Vector3.Up * 0.5f * M, hips.Position + Vector3.Down * 3 * M ).IgnoreGameObjectHierarchy( GameObject ).Run();
		var at = ground.Hit ? ground.EndPosition : hips.Position;
		// The hips' forward is the body's up: which way it faces, and whether that is up
		var facing = hips.Rotation.Forward;
		bool onBack = facing.z > 0;
		var head = Part( 0 )?.Position ?? at;
		float heading = (onBack ? hips.Position - head : head - hips.Position).WithZ( 0 ).EulerAngles.yaw;
		Stop();
		Rise( at, heading, onBack );
	}

	/// <summary>
	/// The player walking into it pushes the parts in his way along with him, as Guerrilla's Havok character pushes the bodies it walks into; our
	/// player isn't a body, and still walks through it. Ours: a part within his 0.4 m radius (GuerrillaPlayer) and about its own 0.2 m, below
	/// his 1.8 m height, ahead of where he walks, is brought up to his speed.
	/// </summary>
	void Shoved()
	{
		if ( GetComponent<GuerrillaPlayer>() is not null ) return;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>() )
		{
			var walks = player.Velocity.WithZ( 0 ) * M;
			if ( walks.Length < 0.5f * M || player.WorldPosition.DistanceSquared( Hips ) > 9 * M * M ) continue;
			var way = walks.Normal;
			foreach ( var part in Parts )
			{
				var from = part.Position - player.WorldPosition;
				if ( from.z < -0.2f * M || from.z > 1.8f * M || from.WithZ( 0 ).Length > 0.6f * M || from.Dot( way ) < 0 ) continue;
				float along = part.Velocity.Dot( way );
				if ( along < walks.Length ) part.Velocity += way * (walks.Length - along);
			}
		}
	}

	/// <summary>A part that strikes something is heard, as a prop is (HitEffects.Collide, as flesh).</summary>
	void Hear()
	{
		if ( Scene.GetSystem<HitEffects>() is not { } hits || Scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world ) return;
		foreach ( var part in Parts )
		{
			var now = part.Velocity / M;
			if ( !_was.TryGetValue( part, out var was ) ) was = (now, -1);
			_was[part] = (now, was.Heard);
			// What it lost along the way it went is what it struck
			var lost = was.Velocity - now;
			if ( _since < 0.1f || was.Velocity.LengthSquared < 1 || lost.Dot( was.Velocity.Normal ) < 1 || _since - was.Heard < 0.25f ) continue;
			_was[part] = (now, _since);
			var down = Scene.Trace.Ray( part.Position, part.Position + lost.Normal * 0.5f * M ).IgnoreGameObjectHierarchy( GameObject ).Run();
			var on = down.Hit ? world.SurfaceOf( down ) : ("terrain", "solid");
			float against = lost.LengthSquared;
			hits.Collide( ("flesh", "solid"), on, part.Position, part.Mass, 0.5f, against, 0, part.AngularVelocity.LengthSquared, true, 0, true, 0, this );
		}
	}
}
