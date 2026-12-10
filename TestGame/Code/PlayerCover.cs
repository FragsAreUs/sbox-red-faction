namespace RfgMountTest;

/// <summary>
/// The player's cover, as Guerrilla's (Re-Mars-tered rfg.exe, RM). It uses no cover nodes: the cover key casts rays at the wall the camera faces
/// (player_cover_do_frame RM 0xA9EC30); in cover he slides along the wall, stops at its edges and follows its corners, leans out at an edge or pops up
/// over low cover to fire, and fires along the wall when the camera looks along it (player_process_cover_movement RM 0xA886F0); he leaves by jumping
/// (a vault or a roll), sprinting, pulling away, turning the camera away, pressing the key again, or with a weapon flagged "disable player cover"
/// (player_exit_cover RM 0xA87030). Shots from beyond the wall hurt him less (human::process_bullet_hit RM 0xAD38F6).
/// Ours: the cover key is Left Shift, which is also the sprint's (see <see cref="MaySprint"/>); blind fire (<see cref="BlindFire"/>).
/// </summary>
public sealed class PlayerCover : Component
{
	const float M = GuerrillaPlayer.M;

	/// <summary>human_move_submodes 16 to 27, in their order: the side of the wall he is at (right is the camera's right as it faces the wall), at its
	/// edge, leaning out past it, up over low cover, firing blind round the edge or over the top.</summary>
	public enum Modes { None, Right, RightEdge, Left, LeftEdge, RightLean, LeftLean, RightLeanUp, LeftLeanUp, RightBlind, LeftBlind, RightBlind2, LeftBlind2 }

	/// <summary>Guerrilla's options-menu switch the other way round (Player_disable_cover 0x302F0D4, MENU_DISABLE_COVER): off, no cover is taken.</summary>
	[ConVar( "rfg_cover", ConVarFlags.Saved )]
	public static bool Allowed { get; set; } = true;

	/// <summary>
	/// Ours, off (the user's choice: in cover he fires only peeking out, as in Guerrilla): on, firing in cover without leaning, popping up or firing
	/// along the wall fires blind, round the edge or over low cover, by Guerrilla's own blind-fire code (player_process_cover_blindfire RM 0xA880D0)
	/// and its spread (the weapon's normal one, human_weapons_get_spread RM 0xA83670). Guerrilla has it all but never starts it:
	/// combat_blindfire_timestamp is only ever set to 0, on entering. Off, the shot is held as in Guerrilla. Its clips are there only for the remote
	/// charge; with a gun the pose is made from the peeking clips (<see cref="Made"/>), and the shot leaves the gun's muzzle.
	/// </summary>
	[ConVar( "rfg_cover_blindfire", ConVarFlags.Saved )]
	public static bool BlindFire { get; set; }

	/// <summary>Ours: how long blind fire goes on after the trigger was last pulled, in seconds.</summary>
	const float BlindFor = 1;

	public bool InCover { get; private set; }
	public Modes Mode { get; private set; }
	/// <summary>The wall's normal, level, out of it (cover_vector); the camera's right as it faces the wall (cover_vector_right).</summary>
	public Vector3 Normal { get; private set; }
	public Vector3 Right { get; private set; }
	/// <summary>The wall is too low to stand behind: he crouches (hflags.crouch_cover).</summary>
	public bool Low { get; private set; }
	/// <summary>The camera looks along the wall: he fires from where he is (hflags.side_firing).</summary>
	public bool SideFiring { get; private set; }
	/// <summary>human_is_leaning_from_cover (RM 0xA09340): leaning out, up, or firing along the wall.</summary>
	public bool Leaning => InCover && (Mode is >= Modes.RightLean and <= Modes.LeftLeanUp || SideFiring);
	/// <summary>Fine aim is taken in cover only while leaning or firing along the wall (control_gameplay_process RM 0x7012E7).</summary>
	public bool MayZoom => Leaning;
	/// <summary>Facing the wall he may not fire, and the reticle shows it can't (pflags.no_reticule: player_firearm_attack_start, the HUD's can_fire).</summary>
	public bool NoReticle => InCover && _noReticle;
	public bool IsLeft => Mode is Modes.Left or Modes.LeftEdge or Modes.LeftLean or Modes.LeftLeanUp or Modes.LeftBlind or Modes.LeftBlind2;
	public bool Blind => InCover && _blind > 0;
	/// <summary>Whether he dives out of cover: a vault or a roll, moved by its clip.</summary>
	public bool Diving => _dive is not null;
	/// <summary>
	/// How he moves in cover, in metres a second: along the wall as his steering has him, and to the wall (<see cref="ToWall"/>). Ours: the steering's
	/// lean into the wall (0.25 of it, cover_slide) is left out, as it kept Guerrilla's capsule on the wall, which ToWall does here; pushed into the wall,
	/// this controller took it for a step to climb and held him where he was.
	/// </summary>
	public Vector3 Wanted => InCover ? (_steering - Normal * _steering.Dot( Normal )) * _speed + _toWall : Vector3.Zero;
	/// <summary>What the cover state's blend goes by (blend tree input 0x409): the walk's speed, how far he leans, how high he pops up.</summary>
	public float Blend { get; private set; }
	/// <summary>What he does for a shot in cover (custom_fire_animation), or null.</summary>
	public string Fire { get; private set; }
	/// <summary>Ours: firing a gun blind, which has no clips for it, what its made pose reaches to (<see cref="CoverBlindPose"/>), or null.</summary>
	public CoverBlindPose.Peek? MadeBlind { get; private set; }
	/// <summary>Ours: the made pose of firing a gun blind.</summary>
	public CoverBlindPose Made { get; } = new();

	GuerrillaPlayer _player;
	GuerrillaCamera _camera;
	/// <summary>Seconds left: entering_cover, exiting_cover, cover_delay_ts, cover_lean_delay, cover_approaching_edge_ts, cover_exit_delay_ts, the
	/// combat ready, aim and blind-fire timestamps, the weapon's one-shot delay, and since it last fired.</summary>
	float _entering, _exiting, _delay, _leanDelay, _edgeFor, _exitDelay, _ready, _aim, _blind, _hold, _sinceFired = 10;
	/// <summary>player_cover_test: 0 check the normal, 1-3 frames' wait, 4 the low test, 5 the wall still there, 6 done.</summary>
	int _queue = 6;
	bool _use, _noReticle, _approaching, _highOnly, _noLean, _search, _walkBack, _againstVehicle, _walking, _keyHeld;
	float _moveVel, _speed, _turned;
	Vector3 _steering, _edgeHit, _edgeMiss, _collision, _lastCollision;

	public void Begin( GuerrillaPlayer player, GuerrillaCamera camera ) => (_player, _camera) = (player, camera);

	PlayerWeapons Weapons => _player?.Weapons;
	WorldStreamer _world;
	WorldStreamer World => _world.IsValid() ? _world : _world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
	Vector3 Feet => _player.WorldPosition;
	Vector3 Look => Rotation.From( _camera.Pitch, _camera.Heading, 0 ).Forward;
	Vector3 LookFlat => Rotation.FromYaw( _camera.Heading ).Forward;
	bool Crouched => _player.Crouching || Low;
	bool Disables( WeaponData data ) => data is not null && data.Flag( "disable player cover" );

	/// <summary>The cover key was pressed (CBA_OFC_COVER, control_gameplay_process RM 0x70163C): use_cover, once entering_cover has run out.</summary>
	public void Pressed()
	{
		if ( _entering <= 0 ) _use = true;
	}

	/// <summary>
	/// Ours: Left Shift is both the cover key and the sprint's. A press that may take cover doesn't sprint that frame, and held on from the press that
	/// took cover it doesn't sprint; pressed again in cover it does, and leaves cover as Guerrilla's sprint does (a roll at an edge).
	/// </summary>
	public bool MaySprint( bool keyDown, bool pressed )
	{
		if ( !keyDown ) _keyHeld = false;
		if ( _keyHeld ) return false;
		if ( InCover ) return _entering <= 0;
		return !pressed;
	}

	/// <summary>Jumping or sprinting in cover leaves it diving (control_gameplay_process RM 0x701624, 0x701860). Whether it did.</summary>
	public bool Dive()
	{
		if ( !InCover ) return false;
		Exit( true );
		return true;
	}

	/// <summary>Its timers run down; once a frame, before the controls.</summary>
	public void Tick( float delta )
	{
		_entering -= delta;
		_exiting -= delta;
		_delay -= delta;
		_leanDelay -= delta;
		_edgeFor -= delta;
		_exitDelay -= delta;
		_ready -= delta;
		_aim -= delta;
		_blind -= delta;
		_hold -= delta;
		_sinceFired += delta;
		// The body is drawn 0.1 m back toward the wall in cover, a metre a second (cover_root_offset, player_do_frame RM 0xAE66B0), and OffWall more
		_back = InCover ? MathF.Min( 0.1f, _back + delta ) : MathF.Max( 0, _back - delta );
	}

	/// <summary>Whether he may fire now in cover (player_firearm_attack_start RM 0xACDA1B asks player_cover_search_for_edge RM 0xA11580); wait: the
	/// trigger is kept for when he may.</summary>
	public bool MayFire( out bool wait )
	{
		wait = false;
		if ( Diving ) return false;
		if ( !Low && !SideFiring && Mode is Modes.Right or Modes.Left )
		{
			// Mid-wall standing: he goes to the edge instead, if there is one within 1.25 m
			_search = true;
			return false;
		}
		if ( BlindFire && !Leaning && Mode is Modes.Right or Modes.RightEdge or Modes.Left or Modes.LeftEdge or Modes.RightBlind or Modes.LeftBlind or Modes.RightBlind2 or Modes.LeftBlind2 )
		{
			bool starting = _blind <= 0;
			_blind = BlindFor;
			if ( starting )
			{
				wait = true;
				return false;
			}
		}
		// Ours: a gun with no blind-fire clips waits until its made pose has it up over the wall or out round the edge
		if ( _blind > 0 && MadeBlind is not null && !Made.Raised )
		{
			wait = true;
			return false;
		}
		// Facing the wall he doesn't fire
		if ( _noReticle && _blind <= 0 ) return false;
		if ( _hold > 0 )
		{
			wait = _blind > 0;
			return false;
		}
		return true;
	}

	/// <summary>He fired in cover.</summary>
	public void Fired()
	{
		_sinceFired = 0;
		if ( _blind > 0 ) _blind = BlindFor;
	}

	/// <summary>The trigger is let go: what was held for later is dropped (human_weapons_firearm_release_trigger).</summary>
	void Release() => Weapons?.ReleaseTrigger();

	/// <summary>
	/// player_cover_do_frame (RM 0xA9EC30), after the controls: the cover key's way in, and while in cover the corner, the wall still there and the
	/// low test, a test a frame.
	/// </summary>
	public void DoFrame()
	{
		if ( !Allowed || _player is null || Weapons is null ) return;
		if ( _exiting > 0 || _player.Sprinting || Input.Down( "jump" ) ) return;
		var current = Weapons.Current?.Data;
		if ( Disables( current ) ) return;

		var look = LookFlat;
		if ( _use && !InCover && _player.State == GuerrillaPlayer.States.Standard && current is not null && !Weapons.Carrying )
		{
			if ( Weapons.Equipping || _player.Aiming || Input.Down( "attack1" ) ) return;
			_use = false;
			// The camera's way, 0.5 m up, from 0.15 m back for 1.35 m (RM 0xA9F0DA)
			var from = Feet - look * 0.15f * M + Vector3.Up * 0.5f * M;
			var hit = Cast( from, from + look * 1.35f * M, 0 );
			if ( hit.Hit && Flat( hit.Normal ) is { } normal )
			{
				_collision = normal;
				_steering = -normal;
				_againstVehicle = hit.GameObject.IsValid() && hit.GameObject.GetComponentInParent<GuerrillaVehicle>() is not null;
				if ( look.Dot( normal ) < -0.4f ) TryEnter( look );
				if ( InCover ) _keyHeld = Input.Down( "run" );
			}
		}
		_use = false;
		if ( !InCover )
		{
			_noReticle = false;
			return;
		}
		if ( _entering > 0 && _queue == 6 ) _queue = 1;
		if ( _speed > 0 ) FollowWall( look );
		if ( _queue == 5 && !StillThere() )
		{
			Exit( false );
			return;
		}
		if ( _queue == 4 )
		{
			Low = WallIsLow();
			if ( Low && !_player.Crouching )
			{
				_player.CrouchForCover();
				_approaching = false;
				if ( Mode == Modes.LeftEdge ) Mode = Modes.Left;
				else if ( Mode == Modes.RightEdge ) Mode = Modes.Right;
				_noReticle = false;
			}
		}
		if ( _queue != 6 ) _queue++;
	}

	/// <summary>
	/// The wall has to be there over most of his width and height: seven 0.7 m rays, four of which hit and agree (RM 0xA9F28A-0xA9F8B6). He starts on
	/// the right unless a sweep 0.5 m to the left finds no wall (RM 0xA9FC7D).
	/// </summary>
	void TryEnter( Vector3 look )
	{
		Normal = _collision;
		Right = RightOf( Normal );
		float lift = _againstVehicle ? 0.45f : 0;
		var normals = new List<Vector3>();
		foreach ( var (up, right) in s_entry )
			if ( CastRay( lift + up, right, 0, 0.7f, out var normal, out _ ) ) normals.Add( normal );
		int count = normals.Count;
		if ( count < 4 ) return;
		var angles = normals.Select( x => MathF.Atan2( x.y, x.x ) ).ToArray();
		int bad = MathF.Abs( Wrap( angles[^1] - angles[0] ) ) >= 1.8f ? 1 : 0;
		int run = 1, best = 1, end = 0;
		for ( int n = 0; n < count - 1; n++ )
		{
			if ( MathF.Abs( Wrap( angles[n + 1] - angles[n] ) ) >= 0.15f )
			{
				bad++;
				run = 1;
			}
			else if ( ++run > best )
			{
				best = run;
				end = n + 1;
			}
		}
		if ( best > 3 ) bad--;
		int middle = Math.Max( 0, end - ((best + 1) >> 1) );
		if ( count - bad > 3 )
		{
			Normal = _collision = normals[middle];
			Right = RightOf( Normal );
		}
		if ( !(look.Dot( _collision ) < -0.4f && _steering.Dot( _collision ) < -0.5f) ) return;

		InCover = true;
		Mode = Modes.Right;
		_speed = 0;
		_walking = false;
		// A 0.125 m sphere 0.55 m up, from 0.5 m left, 0.88 m in and 0.2 m further left: no wall there, he is at its left
		var from = Feet - Normal * 0.07f * M - Right * 0.5f * M + Vector3.Up * 0.55f * M;
		if ( !Cast( from, from - Normal * 0.88f * M - Right * 0.2f * M, 0.125f ).Hit ) Mode = Modes.Left;
		_entering = 0.3f;
		_queue = 4;
		_aim = _ready = _blind = _delay = _leanDelay = 0;
		_noReticle = true;
		_approaching = false;
		_moveVel = 0;
		_lastCollision = _collision;
		Low = SideFiring = _highOnly = _noLean = _search = false;
		Fire = null;
	}

	/// <summary>(up, right) of the seven rays, in metres.</summary>
	static readonly (float, float)[] s_entry = { (0.35f, -0.3f), (1.2f, -0.2f), (0.45f, -0.1f), (0.65f, 0), (1.0f, 0.1f), (0.55f, 0.2f), (1.1f, 0.3f) };

	/// <summary>
	/// Whether the wall is too low to stand behind (RM 0xAA0773-0xAA0DCA): three 0.05 m spheres 1 m at it, 1.6 m up and 0.15 m right, then 0.3 m left and
	/// 0.1 m lower, then 0.15 m right and 0.15 m lower; one that misses or hits what is see-through makes it low. Ours: of the world's materials only
	/// glass is known to be see-through (Guerrilla's material flag 0x80 also has fences).
	/// </summary>
	bool WallIsLow()
	{
		var from = Feet + Right * 0.15f * M + Vector3.Up * 1.6f * M;
		foreach ( var (aside, down) in new[] { (0f, 0f), (-0.3f, 0.1f), (0.15f, 0.15f) } )
		{
			from += Right * aside * M - Vector3.Up * down * M;
			var hit = Cast( from, from - Normal * M, 0.05f );
			if ( !hit.Hit || IsGlass( hit ) ) return true;
		}
		return false;
	}

	/// <summary>The wall still there (PCT_VERIFY_COVER, RM 0xAA076B): one random ray, else two of four.</summary>
	bool StillThere()
	{
		if ( _againstVehicle ) return CastRay( 0.8f, 0, 0.3f, 0.6f, out _, out _ );
		if ( CastRay( Game.Random.Float( 0.2f, 0.6f ), Game.Random.Float( -0.2f, 0.2f ), 0, 0.6f, out _, out _ ) ) return true;
		int hits = (CastRay( 0.2f, -0.3f, 0, 0.8f, out _, out _ ) ? 1 : 0) + (CastRay( 0.4f, 0.1f, 0, 0.8f, out _, out _ ) ? 1 : 0);
		if ( hits >= 2 ) return true;
		hits += (CastRay( 0.8f, -0.1f, 0.15f, 0.8f, out _, out _ ) ? 1 : 0) + (CastRay( 0.6f, 0.3f, 0.15f, 0.8f, out _, out _ ) ? 1 : 0);
		return hits >= 2;
	}

	/// <summary>
	/// Moving, he follows a wall that turns (RM 0xA9FD7D-0xAA06F3): 1.3 m at it 0.4 m up, a new normal within 45 degrees that the camera faces, and two of
	/// four rays agreeing with it.
	/// </summary>
	void FollowWall( Vector3 look )
	{
		var from = Feet + Vector3.Up * 0.4f * M;
		if ( !Cast( from, from - Normal * 1.3f * M, 0.05f ).Hit ) return;
		var ray = Cast( from, from - Normal * 1.35f * M, 0 );
		if ( !ray.Hit || Flat( ray.Normal ) is not { } wall ) return;
		if ( !(Normal.Dot( wall ) > 0.7f && wall.Dot( look ) < -0.85f && (!_approaching || _speed > 2.5f)) ) return;
		var normals = new List<Vector3>();
		var places = new List<Vector3>();
		foreach ( var (up, right) in s_follow )
		{
			if ( !CastRay( up, right, 0, 0.6f, out var normal, out var place ) ) continue;
			normals.Add( normal );
			places.Add( place );
		}
		if ( normals.Count == 0 ) return;
		int agreeing = 0;
		foreach ( var normal in normals )
		{
			float cover = Normal.Dot( normal ), camera = look.Dot( normal );
			if ( ((cover > 0.706f && cover < 0.95f) || camera < -0.85f) && (camera < -0.85f || wall.Dot( normal ) > 0.95f) ) agreeing++;
		}
		var along = Vector3.Zero;
		for ( int n = 1; n < places.Count; n++ ) along += places[n];
		along -= places[0] * (places.Count - 1);
		along = along.WithZ( 0 ).Normal;
		var acrossAlong = RightOf( along );
		if ( agreeing > 1 && acrossAlong.Dot( wall ) < acrossAlong.Dot( Normal ) )
		{
			Normal = wall;
			Right = RightOf( Normal );
			_approaching = false;
		}
	}

	static readonly (float, float)[] s_follow = { (0.2f, -0.3f), (0.8f, -0.1f), (0.4f, 0.1f), (0.6f, 0.3f) };

	/// <summary>
	/// player_process_cover_movement (RM 0xA886F0), with the walk stick (forward, left) as the camera has it: leaving, the side he fires to, leaning and
	/// popping up, the walk to the edge before a shot, and sliding along the wall.
	/// </summary>
	public void Movement( Vector2 stick )
	{
		if ( !InCover ) return;
		_toWall = ToWall();
		var look = Look;
		// The stick in the wall's axes: along it to the right, and at it
		var world = Rotation.FromYaw( _camera.Heading ) * new Vector3( stick.x, stick.y, 0 );
		float h = world.Dot( Right ), v = -world.Dot( Normal );
		if ( _search && MathF.Abs( h ) >= 0.05f && MathF.Abs( v ) >= 0.05f ) _search = false;
		// Pulling away (PLAYER_COVER_EXIT_STICK_VALUE -0.65), the camera turned away from the wall (0.4), or the key again
		if ( look.Dot( Normal ) > 0.4f || v < -0.65f || _use )
		{
			_use = false;
			if ( _lastCollision.Dot( _collision ) < 0.95f ) _exitDelay = 0.1f;
			if ( _exitDelay <= 0 )
			{
				Exit( false );
				return;
			}
		}
		var current = Weapons.Current?.Data;
		if ( Disables( current ) )
		{
			Exit( false );
			return;
		}
		_lastCollision = _collision;

		bool throwing = Weapons.Throwing;
		if ( throwing )
		{
			h = v = 0;
			if ( _ready < 1.5f ) _ready = 1.5f;
			_aim = 1;
		}
		if ( Weapons.Reloading || Weapons.Equipping )
		{
			v = 0;
			if ( Mode is Modes.RightEdge or Modes.RightLean && h > 0 || Mode is Modes.LeftEdge or Modes.LeftLean && h < 0 ) h = 0;
		}
		_steering = Normal;
		_speed = 0;
		float most = _player.RunSpeed;

		if ( Low ) Crouch( v, look );
		if ( _blind > 0 ) Blindfire();
		else
		{
			bool calm = false;
			switch ( Mode )
			{
				case Modes.Right or Modes.RightEdge or Modes.Left or Modes.LeftEdge:
					// Firing along the wall needs the camera to look along it, and not a thrown charge
					if ( LookFlat.Dot( Normal ) <= -0.6f || current is null || current.Class == "thrown_charge" )
					{
						_noReticle = true;
						calm = true;
						SideFiring = false;
						if ( _player.Aiming ) _player.StopAiming();
						Release();
					}
					else
					{
						SideFiring = true;
						_noReticle = false;
						_ready = MathF.Max( _ready, 1 );
						Mode = look.Dot( _player.WorldRotation.Right ) <= 0 ? Modes.Right : Modes.Left;
					}
					break;
				case Modes.RightLean or Modes.LeftLean or Modes.RightLeanUp or Modes.LeftLeanUp:
					_ready = MathF.Max( _ready, 12 );
					_aim = 0.3f;
					_hold = 0;
					break;
				case Modes.RightBlind:
					Mode = Modes.RightEdge;
					calm = true;
					break;
				case Modes.LeftBlind:
					Mode = Modes.LeftEdge;
					calm = true;
					break;
				case Modes.RightBlind2:
					Mode = Modes.Right;
					calm = true;
					break;
				case Modes.LeftBlind2:
					Mode = Modes.Left;
					calm = true;
					break;
			}
			if ( calm && !throwing )
			{
				_aim = _ready = 0;
				_hold = 0.2f;
			}
		}

		if ( _delay > 0 ) return;
		if ( _search )
		{
			// It looks 1.25 m along the wall, and walks that way at full stick while the wall ends there
			if ( Mode == Modes.Right )
			{
				if ( CastRay( 0.5f, 1.25f, 0.1f, 0.6f, out _, out _ ) ) _search = false;
				else h = 1;
			}
			else if ( Mode == Modes.Left )
			{
				if ( CastRay( 0.5f, -1.25f, 0.1f, 0.6f, out _, out _ ) ) _search = false;
				else h = -1;
			}
			else _search = false;
		}
		if ( Weapons.Current?.Data.Group == "remote charge" && Fire is not null ) _noReticle = false;
		float scale = Crouched ? 0.1f : 0.18f;
		if ( h < -0.3f ) Sideways( h, -1, look, scale, most );
		else if ( h > 0.3f ) Sideways( h, 1, look, scale, most );
		else
		{
			if ( Mode == Modes.RightLean )
			{
				StopLeaning( Modes.RightEdge );
				return;
			}
			if ( Mode == Modes.LeftLean )
			{
				StopLeaning( Modes.LeftEdge );
				return;
			}
			if ( _queue == 6 ) _queue = 1;
			_speed = 0;
			_walking = false;
		}
	}

	float _back;
	Vector3 _backFrom;

	/// <summary>Ours: how far off the wall he stops, in metres; his body is drawn that much further back, as if he touched it.</summary>
	const float OffWall = 0.05f;

	/// <summary>Where his body is drawn from where he is, in s&amp;box's units: back toward the wall in cover (cover_root_offset).</summary>
	public Vector3 BodyOffset
	{
		get
		{
			if ( InCover ) _backFrom = Normal;
			return -_backFrom * (_back + _back * 10 * OffWall) * M;
		}
	}

	/// <summary>How he is moved to the wall, in metres a second (added to <see cref="Wanted"/>).</summary>
	Vector3 _toWall;

	/// <summary>
	/// Ours: he goes up against the wall, as he is seen to in Re-Mars-tered; Guerrilla's code has no step for it that was found (cover_try_enter only turns
	/// him, and his steering leans 0.25 into the wall only while he slides). Taken from as far as its rays allow (1.05 m from his middle), its slide and
	/// wall-still-there rays (1.15 m and 0.95 m) would find no wall: he couldn't slide and would fall out of cover. Up to 2 m/s, slowing as he nears it.
	/// </summary>
	Vector3 ToWall()
	{
		var from = Feet + Vector3.Up * 0.5f * M;
		var hit = Cast( from, from - Normal * 1.3f * M, 0 );
		if ( !hit.Hit ) return Vector3.Zero;
		// His capsule's radius is 0.4 m
		float gap = hit.Distance / M - 0.4f;
		// 5 cm off it: touching, this controller's traces start inside the wall and lift him out of it (GuerrillaPlayer.Unstick)
		return gap > OffWall + 0.02f ? -Normal * MathF.Min( 2, (gap - OffWall) * 8 ) : Vector3.Zero;
	}

	/// <summary>The stick pushes along the wall, toward side (1 right, -1 left): turning round, leaning out at the edge, or sliding (RM 0xA89124).</summary>
	void Sideways( float h, float side, Vector3 look, float scale, float most )
	{
		bool right = side > 0;
		Modes cover = right ? Modes.Right : Modes.Left, edge = right ? Modes.RightEdge : Modes.LeftEdge, lean = right ? Modes.RightLean : Modes.LeftLean;
		Modes blind = right ? Modes.RightBlind : Modes.LeftBlind, blind2 = right ? Modes.RightBlind2 : Modes.LeftBlind2;
		Modes otherCover = right ? Modes.Left : Modes.Right, otherEdge = right ? Modes.LeftEdge : Modes.RightEdge, otherLean = right ? Modes.LeftLean : Modes.RightLean;
		Modes otherBlind = right ? Modes.LeftBlind : Modes.RightBlind, otherBlind2 = right ? Modes.LeftBlind2 : Modes.RightBlind2;

		// Turning to face the other way takes a firmer push
		if ( (Mode == otherCover || Mode == otherEdge) && MathF.Abs( h ) < 0.8f ) return;
		if ( Mode is Modes.RightLeanUp or Modes.LeftLeanUp )
		{
			_speed = 0;
			_walking = false;
			return;
		}
		_highOnly = _noLean = false;
		if ( Mode == otherLean || Mode == otherBlind )
		{
			StopLeaning( otherEdge );
			return;
		}
		if ( Mode == edge || Mode == blind || Mode == lean )
		{
			// At the edge he leans out, unless the camera looks back past -0.822 along the wall
			float dot = side * look.Dot( Right );
			if ( dot < -0.822f )
			{
				StopLeaning( edge );
				return;
			}
			Lean( side, dot, lean, edge );
			return;
		}

		if ( Mode == otherBlind2 )
		{
			Release();
			_hold = 0.6f;
		}
		if ( Mode == otherCover || Mode == otherEdge || Mode == otherBlind2 )
		{
			_approaching = false;
			if ( !SideFiring ) _moveVel = 0;
			_leanDelay = 0.3f;
			Fire = null;
		}
		if ( Mode != blind2 )
		{
			if ( !SideFiring )
			{
				Mode = cover;
				if ( !Low ) _noReticle = true;
			}
			else _walkBack = Mode == otherCover;
		}
		Slide( h, SlideDistance( side, scale ), most );
	}

	/// <summary>How far along the wall to look this frame: the speed goes up at 10 a second to 4.4, or down at 14 to 2 near an edge (RM 0xA896C1).</summary>
	float SlideDistance( float side, float scale )
	{
		float target = _approaching ? 2 : 4.4f, delta = MathF.Min( Time.Delta, 0.05f );
		_moveVel = target < _moveVel ? MathF.Max( target, _moveVel - delta * (_approaching ? 14 : 10) ) : MathF.Min( target, _moveVel + delta * 10 );
		float distance = _approaching ? ((_edgeHit - Feet).Length + (_edgeMiss - Feet).Length) / M * 0.5f : MathF.Max( 0.35f, (_moveVel - 1) * scale + 0.35f );
		return distance * side;
	}

	/// <summary>Slides along the wall, or stops at its edge: 0.1 m spheres 0.5 m and, standing, 1.5 m up, 0.8 m at the wall, where he is going (RM 0xA89C00).</summary>
	void Slide( float h, float distance, float most )
	{
		bool missed = false, found = false;
		while ( true )
		{
			float lift = _againstVehicle ? 0.5f : 0;
			if ( CastRay( lift + 0.5f, distance, 0.1f, 0.8f, out _, out _ ) && (Crouched || CastRay( 1.5f, distance, 0.1f, 0.8f, out _, out _ )) )
			{
				found = true;
				break;
			}
			bool was = _approaching;
			_edgeMiss = Feet + Right * distance * M;
			if ( was && !missed ) break;
			missed = true;
			_approaching = true;
			_edgeFor = 1;
			if ( MathF.Abs( distance ) <= 0.35f ) break;
			distance += distance <= 0 ? 0.05f : -0.05f;
		}
		if ( found )
		{
			_edgeHit = Feet + Right * distance * M;
			if ( !missed && _edgeFor <= 0 ) _approaching = false;
		}
		if ( !_approaching || MathF.Abs( distance ) > 0.35f )
		{
			// Into the wall a little as he goes
			_steering = ((distance <= 0 ? -Right : Right) - Normal * 0.25f).Normal;
			_speed = MathF.Abs( h ) * _moveVel * (Crouched ? 0.7f : 1);
			_walking = true;
			if ( _queue == 6 ) _queue = 0;
		}
		else if ( !SideFiring )
		{
			_noReticle = false;
			Mode = h <= 0 ? Modes.LeftEdge : Modes.RightEdge;
			_delay = 0.1f;
			_speed = 0;
			_walking = false;
		}
		Blend = _speed / most;
	}

	/// <summary>
	/// Leans out at the edge (cover_process_lean): a 0.125 m sphere 1.45 m up standing or 1 m crouched, 0.5 m aside, 0.88 m in; blocked, the wall goes on
	/// and he doesn't. Standing, a wall that is clear 0.45 m lower crouches him into low cover.
	/// </summary>
	void Lean( float side, float dot, Modes lean, Modes edge )
	{
		bool standing = !Low && !_player.Crouching;
		var from = Feet - Normal * 0.07f * M + Right * side * 0.5f * M + Vector3.Up * (standing ? 1.45f : 1.0f) * M;
		var to = from - Normal * 0.88f * M + Right * side * 0.2f * M;
		bool blocked = Cast( from, to, 0.125f ).Hit;
		if ( blocked )
		{
			if ( !standing || Cast( from - Vector3.Up * 0.45f * M, to - Vector3.Up * 0.45f * M, 0.125f ).Hit )
			{
				StopLeaning( edge );
				return;
			}
			Low = true;
		}
		LeanOut( lean, dot );
	}

	/// <summary>player_cover_lean_out (RM 0xA875C0): dot is how far the camera looks out on that side; the blend goes 0 to 3 as it looks back, and back
	/// past -0.823 he leaves cover.</summary>
	void LeanOut( Modes mode, float dot )
	{
		if ( _entering > 0 || _leanDelay > 0 || Weapons.Current?.Data.Group == "remote charge" ) return;
		if ( Mode != mode )
		{
			Mode = mode;
			_delay = 0.1f;
			_hold = 0.2f;
			_noReticle = false;
		}
		if ( dot < -0.823f )
		{
			Exit( false );
			return;
		}
		Blend = dot >= 0 ? 0 : (-2 * dot).Clamp( 0, 3 );
	}

	/// <summary>player_cover_stop_leaning (RM 0xA87750): back to the edge, no longer ready to fire, fine aim off.</summary>
	void StopLeaning( Modes mode )
	{
		Mode = mode;
		_aim = _ready = 0;
		_delay = 0.3f;
		_noReticle = false;
		if ( _blind <= 0 ) _hold = 0.2f;
		if ( _player.Aiming ) _player.StopAiming();
	}

	/// <summary>
	/// Over low cover (player_process_cover_crouch RM 0xA87900): the stick at the wall (above 0.5) pops him up when a 0.38 m sphere from 1 m to 1.5 m up is
	/// clear; up, the blend follows how far the camera looks down, glass 1.2 m up in front breaks, and a wall that goes on 0.4 m higher leaves only the
	/// high pose or none.
	/// </summary>
	void Crouch( float v, Vector3 look )
	{
		if ( _noLean || v <= 0.5f || Weapons.Current is null || Weapons.Reloading )
		{
			if ( Mode == Modes.RightLeanUp ) StopLeaning( Modes.Right );
			else if ( Mode == Modes.LeftLeanUp ) StopLeaning( Modes.Left );
			else if ( Mode is Modes.RightBlind2 or Modes.LeftBlind2 ) UpBlend( look );
			return;
		}
		switch ( Mode )
		{
			case Modes.Right or Modes.RightEdge or Modes.RightBlind2:
				if ( !UpBlocked() ) LeanOut( Modes.RightLeanUp, 0 );
				break;
			case Modes.Left or Modes.LeftEdge or Modes.LeftBlind2:
				if ( !UpBlocked() ) LeanOut( Modes.LeftLeanUp, 0 );
				break;
			case Modes.RightLeanUp or Modes.LeftLeanUp:
				UpBlend( look );
				if ( _highOnly ) break;
				var from = Feet + RightOf( Normal ) * (Mode == Modes.RightLeanUp ? 0.4f : -0.4f) * M + Vector3.Up * 1.2f * M;
				var hit = Cast( from, from - Normal * M, 0.04f );
				if ( !hit.Hit ) break;
				if ( IsGlass( hit ) ) Shatter( hit );
				else if ( Cast( from + Vector3.Up * 0.4f * M, from + Vector3.Up * 0.4f * M - Normal * M, 0.04f ).Hit ) _noLean = true;
				else _highOnly = true;
				break;
		}
	}

	/// <summary>How high he pops up: as far as the camera looks down, all of it by 30 degrees (all of it with only the high pose).</summary>
	void UpBlend( Vector3 look ) => Blend = _highOnly ? 1 : look.z >= 0 ? 0 : MathF.Min( 1, -look.z * 2 );

	bool UpBlocked()
	{
		var from = Feet + Vector3.Up * M;
		foreach ( var hit in Scene.Trace.Sphere( 0.38f * M, from, from + Vector3.Up * 0.5f * M ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( BodyRagdoll.Tag, WalkerBody.HullTag ).RunAll() )
			if ( hit.Hit && !hit.StartedSolid ) return true;
		return false;
	}

	/// <summary>player_process_cover_blindfire (RM 0xA880D0): crouched behind low cover he fires over it, standing at an edge round it.</summary>
	void Blindfire()
	{
		if ( Weapons.Current is null ) return;
		_ready = MathF.Max( _ready, 0.3f );
		switch ( Mode )
		{
			case Modes.Right or Modes.Left:
				if ( !Low ) break;
				float side = Mode == Modes.Right ? 1 : -1;
				// The wall above: glass breaks; a wall 0.55 m higher still leaves only the high pose or none
				var from = Feet + Right * side * 0.4f * M + Vector3.Up * 1.2f * M;
				var hit = Cast( from, from - Normal * M, 0 );
				if ( hit.Hit )
				{
					if ( IsGlass( hit ) ) Shatter( hit );
					else if ( Cast( from + Vector3.Up * 0.55f * M, from + Vector3.Up * 0.55f * M - Normal * M, 0.04f ).Hit ) _noLean = true;
					else _highOnly = true;
				}
				Mode = side > 0 ? Modes.RightBlind2 : Modes.LeftBlind2;
				if ( _sinceFired > 0.2f ) _hold = 0.2f;
				// Ours: Guerrilla leaves no_reticule as it was, which would hold every blind shot
				_noReticle = false;
				break;
			case Modes.RightEdge or Modes.LeftEdge:
				Mode = Mode == Modes.RightEdge ? Modes.RightBlind : Modes.LeftBlind;
				if ( _sinceFired > 0.2f ) _hold = 0.2f;
				_noReticle = false;
				break;
			case Modes.RightBlind2 or Modes.LeftBlind2:
				if ( !Low )
				{
					_noReticle = true;
					Release();
				}
				break;
		}
	}

	/// <summary>
	/// Leaves cover (player_exit_cover RM 0xA87030). Diving: at an edge or leaning he rolls out to that side ("cover stand/crouch exit left/right"); behind
	/// low cover with the stick forward, or popped up, he vaults it ("cover crouch exit dive (left)") when a 0.4 m sphere 1.75 m up is clear. Then 300 ms
	/// before cover may be taken again.
	/// </summary>
	public void Exit( bool dive )
	{
		if ( !InCover ) return;
		var mixer = _player.Mixer;
		if ( dive && mixer is not null )
		{
			bool vault = false;
			string side = null;
			switch ( Mode )
			{
				case Modes.Right or Modes.Left:
					vault = Low && (_player.Stick?.x ?? Input.AnalogMove.x) >= 0.2f;
					break;
				case Modes.RightEdge or Modes.RightLean:
					side = Crouched ? "cover crouch exit right" : "cover stand exit right";
					break;
				case Modes.LeftEdge or Modes.LeftLean:
					side = Crouched ? "cover crouch exit left" : "cover stand exit left";
					// Only this side turns first, to face left along the wall, in 0.2 s
					if ( Mode == Modes.LeftEdge ) _diveFacing = Yaw( -Right );
					break;
				case Modes.RightLeanUp or Modes.LeftLeanUp:
					vault = true;
					break;
			}
			if ( side is not null ) StartDive( mixer, side, _diveFacing ?? _player.WorldRotation.Yaw() );
			if ( vault && !CastRay( 1.75f, 0, 0.4f, 0.6f, out _, out _ ) ) StartDive( mixer, Mode == Modes.LeftLeanUp ? "cover crouch exit dive left" : "cover crouch exit dive", Yaw( Normal ) );
			_diveFacing = null;
		}
		bool aiming = _aim > 0;
		InCover = false;
		Mode = Modes.None;
		// The key held on from taking cover no longer stops a sprint once he is out of it
		SideFiring = _noReticle = _search = _use = _keyHeld = false;
		_speed = 0;
		_walking = false;
		Fire = null;
		MadeBlind = null;
		Blend = 0;
		_toWall = Vector3.Zero;
		_exiting = 0.3f;
		if ( _player.Aiming ) _player.StopAiming();
		if ( aiming ) Weapons?.ReadyFor( 3 );
	}

	float? _diveFacing;
	AnimationMixer.Acting _dive;
	Transform _diveFrom;
	float _diveTime;

	void StartDive( AnimationMixer mixer, string id, float yaw )
	{
		var action = mixer.Do( id, AnimationMixer.HighestLevel );
		if ( action is null ) return;
		_dive = action;
		_diveTime = 0;
		_diveFrom = new Transform( Feet, Rotation.FromYaw( yaw ) );
		_player.WorldRotation = _diveFrom.Rotation;
		// The weapon may not fire for 90 % of it
		Release();
		Weapons?.HoldFire( action.Clip.Length * 0.9f );
	}

	/// <summary>Moves him as the dive's clip does, its root track from where it began, until it ends. Ours: nothing stops him on the way, as Guerrilla's
	/// small capsule without gravity hardly does.</summary>
	public void Dived()
	{
		if ( _dive is null ) return;
		var mixer = _player.Mixer;
		var clip = _dive.Clip;
		bool going = mixer is not null && mixer.IsDoing( _dive ) && _dive.Time < clip.Length;
		float time = going ? _dive.Time : clip.Length;
		var (_, first) = RootOf( clip, 0 );
		var frame = _diveFrom.Rotation * first.Inverse;
		var (from, _) = RootOf( clip, _diveTime );
		var (to, turn) = RootOf( clip, time );
		_player.WorldPosition += frame * (to - from);
		_player.WorldRotation = Rotation.FromYaw( (frame * turn).Yaw() );
		_diveTime = time;
		if ( !going ) _dive = null;
	}

	static (Vector3, Rotation) RootOf( AnimationClip clip, float time )
	{
		if ( !clip.HasRoot ) return (clip.Movement * (time / MathF.Max( clip.Length, 0.001f )), Rotation.Identity);
		clip.RootAt( time, out var place, out var turn );
		return (place, turn);
	}

	/// <summary>
	/// Where he faces in cover, in degrees: out from the wall, turned while he walks by how his steering is turned from it, and a quarter turn leaning out
	/// left (human_set_steering_heading_offset's cover case, RM 0xA2D4E0).
	/// </summary>
	public float Facing()
	{
		float yaw = Yaw( Normal );
		if ( !_walking )
		{
			if ( Mode == Modes.LeftLean ) yaw -= 90;
			return yaw;
		}
		float dot = Normal.Dot( _steering );
		if ( dot > -0.9f && dot < 0.9f )
		{
			float angle = MathF.Acos( dot ).RadianToDegree();
			if ( Mode is Modes.Right or Modes.RightBlind2 ) _turned = SideFiring && _walkBack ? -angle : angle;
			else if ( Mode is Modes.Left or Modes.LeftBlind2 ) _turned = !SideFiring || !_walkBack ? -angle : angle;
		}
		// Guerrilla's heading turns the other way from s&box's yaw
		return Yaw( _steering ) - _turned;
	}

	/// <summary>
	/// The cover state and its blend time, and the fire action (human_lookup_animation_state's HS_COVER case, RM 0xABBAE7-0xABC366). False: he has no
	/// clip for it.
	/// </summary>
	public bool State( AnimationMixer mixer, out string state, out float fade )
	{
		fade = 0.3f;
		state = Lookup( ref fade );
		MadeBlind = null;
		if ( Has( mixer, state ) ) return true;
		if ( BlindFire && Mode is >= Modes.RightBlind && Weapons.Current?.Data is { IsFirearm: true } ) MadeBlind = Peek( mixer );
		// Without the clip of the state Guerrilla chose, the plain one of the side
		state = $"cover {(Crouched ? "crouch" : "stand")} {(IsLeft ? "left" : "right")}";
		return Has( mixer, state );
	}

	/// <summary>
	/// Ours: what the made blind-fire pose reaches to, the clip of peeking out that way: over low cover popped up, its blend as high as the camera has it
	/// (<see cref="UpBlend"/>) and the gun's grip at least 0.25 m above the wall's top, 0.55 m in (a 0.05 m sphere down it), so the gun clears it; round
	/// an edge leaning out as far as it goes, a quarter turn the other way on the left as <see cref="Facing"/> turns him for it, and the gun 0.15 m further
	/// out that way, as his body stays behind. Null if he hasn't it.
	/// </summary>
	CoverBlindPose.Peek? Peek( AnimationMixer mixer )
	{
		string side = IsLeft ? "left" : "right";
		var top = Feet - Normal * 0.55f * M + Vector3.Up * 2 * M;
		var wall = Cast( top, top - Vector3.Up * 1.7f * M, 0.05f );
		var peek = Mode is Modes.RightBlind2 or Modes.LeftBlind2
			? new CoverBlindPose.Peek( $"cover crouch {side} leanup idle", Blend, 0, wall.Hit ? (wall.HitPosition.z - Feet.z) / M + 0.25f : 0, 0 )
			: new CoverBlindPose.Peek( $"cover {(Crouched ? "crouch" : "stand")} {side} leaning idle", 0, IsLeft ? -90 : 0, 0, IsLeft ? -0.15f : 0.15f );
		return Has( mixer, peek.State ) ? peek : null;
	}

	/// <summary>Asks for all it may play in cover, to have it loaded: an action not loaded when it is asked for isn't done.</summary>
	public static bool Preload( AnimationMixer mixer ) => mixer.Load( s_states, s_actions );

	static readonly string[] s_states = BothSides( "cover stand #", "cover stand # aim", "cover stand # leaning idle", "cover stand # blind idle", "cover stand # walk",
		"cover stand # aim walk", "cover stand # aim walkback", "cover crouch #", "cover crouch ready #", "cover crouch # aim", "cover crouch # leaning idle",
		"cover crouch # leanup idle", "cover crouch # blind idle", "cover crouch blind #", "cover crouch # walk", "cover crouch # aim walk", "cover crouch # aim walkback",
		"cover crouch ready # walk", "cover crouch blind # walk" );

	static readonly string[] s_actions = BothSides( "cover stand # aim shoot", "cover stand # blind shoot", "cover stand # lean shoot", "cover crouch ready # shoot",
		"cover crouch # blind shoot", "cover crouch # lean shoot", "cover crouch # aim shoot", "cover crouch # leanup shoot", "cover crouch blind # shoot",
		"cover crouch ready # walk shoot", "cover crouch blind # walk shoot", "cover stand # aim walk shoot", "cover stand # aim walk back shoot", "cover stand reload #",
		"cover crouch reload #", "cover equip stand #", "cover equip crouch #", "cover stand exit #", "cover crouch exit #", "cover crouch exit dive", "cover crouch exit dive left" );

	/// <summary>Each name with # as left and as right (once if it has none).</summary>
	static string[] BothSides( params string[] names )
	{
		var all = new List<string>();
		foreach ( var name in names )
		{
			if ( !name.Contains( '#' ) ) all.Add( name );
			else
			{
				all.Add( name.Replace( "#", "left" ) );
				all.Add( name.Replace( "#", "right" ) );
			}
		}
		return all.ToArray();
	}

	static bool Has( AnimationMixer mixer, string state ) => state is not null && mixer.Set.State( state ) is { Blend.Parts.Count: > 0 };

	string Lookup( ref float fade )
	{
		bool charge = Weapons.Current?.Data.Class == "thrown_charge";
		bool aimed = _aim > 0, blind = _blind > 0;
		Fire = null;
		string side = IsLeft ? "left" : "right";
		if ( !_walking )
		{
			if ( !Low && !_player.Crouching )
			{
				switch ( Mode )
				{
					case Modes.Right or Modes.RightEdge or Modes.Left or Modes.LeftEdge:
						if ( SideFiring )
						{
							Fire = $"cover stand {side} aim shoot";
							return $"cover stand {side} aim";
						}
						if ( charge && Mode is Modes.RightEdge or Modes.LeftEdge ) Fire = $"cover stand {side} blind shoot";
						return $"cover stand {side}";
					case Modes.RightLean or Modes.LeftLean:
						fade = 0.15f;
						Fire = $"cover stand {side} lean shoot";
						return $"cover stand {side} leaning idle";
					case Modes.RightBlind or Modes.LeftBlind:
						fade = 0.2f;
						Fire = $"cover stand {side} blind shoot";
						return $"cover stand {side} blind idle";
				}
				return $"cover stand {side}";
			}
			if ( Low && aimed )
			{
				switch ( Mode )
				{
					case Modes.Right or Modes.Left:
						Fire = $"cover crouch ready {side} shoot";
						return $"cover crouch ready {side}";
					case Modes.RightEdge or Modes.LeftEdge:
						Fire = $"cover crouch {side} blind shoot";
						return $"cover crouch ready {side}";
				}
			}
			switch ( Mode )
			{
				case Modes.Right or Modes.RightEdge or Modes.Left or Modes.LeftEdge:
					bool edge = Mode is Modes.RightEdge or Modes.LeftEdge;
					if ( edge && (!Low || charge) )
					{
						Fire = $"cover crouch {side} lean shoot";
						if ( Low ) return $"cover crouch {side}";
					}
					if ( !Low )
					{
						if ( !SideFiring ) return $"cover crouch {side}";
						Fire = $"cover crouch {side} aim shoot";
						return $"cover crouch {side} aim";
					}
					string state = $"cover crouch {side}";
					if ( SideFiring )
					{
						state = $"cover crouch {side} aim";
						Fire = $"cover stand {side} aim shoot";
					}
					if ( charge ) Fire = $"cover crouch {side} blind shoot";
					return state;
				case Modes.RightLean or Modes.LeftLean:
					fade = 0.15f;
					Fire = $"cover crouch {side} lean shoot";
					return $"cover crouch {side} leaning idle";
				case Modes.RightLeanUp or Modes.LeftLeanUp:
					// Popped up at a standing cover it is the ready shot
					Fire = Low ? $"cover crouch {side} leanup shoot" : $"cover crouch ready {side} shoot";
					return $"cover crouch {side} leanup idle";
				case Modes.RightBlind or Modes.LeftBlind:
					fade = 0.2f;
					Fire = $"cover crouch {side} blind shoot";
					return $"cover crouch {side} blind idle";
				case Modes.RightBlind2 or Modes.LeftBlind2:
					fade = 0.2f;
					Fire = $"cover crouch blind {side} shoot";
					return $"cover crouch blind {side}";
			}
			return $"cover crouch {side}";
		}
		// Walking along the wall
		bool right = Mode is Modes.Right;
		if ( !Low && !_player.Crouching )
		{
			if ( right )
			{
				if ( !SideFiring ) return "cover stand right walk";
				Fire = "cover stand right aim shoot";
				return _walkBack ? "cover stand right aim walkback" : "cover stand right aim walk";
			}
			if ( SideFiring )
			{
				Fire = _walkBack ? "cover stand left aim walk back shoot" : "cover stand left aim walk shoot";
				return _walkBack ? "cover stand left aim walkback" : "cover stand left aim walk";
			}
			return "cover stand left walk";
		}
		if ( Low )
		{
			if ( aimed )
			{
				if ( right )
				{
					Fire = "cover crouch ready right walk shoot";
					return "cover crouch ready right walk";
				}
				if ( Mode == Modes.RightLeanUp )
				{
					Fire = "cover crouch ready right shoot";
					return "cover crouch right leanup idle";
				}
				if ( Mode != Modes.LeftLeanUp )
				{
					Fire = "cover crouch ready left walk shoot";
					return "cover crouch ready left walk";
				}
				Fire = "cover crouch ready left shoot";
				return "cover crouch left leanup idle";
			}
			if ( blind )
			{
				bool rightBlind = Mode is Modes.Right or Modes.RightBlind2;
				Fire = $"cover crouch blind {(rightBlind ? "right" : "left")} walk shoot";
				return $"cover crouch blind {(rightBlind ? "right" : "left")} walk";
			}
		}
		side = right ? "right" : "left";
		Fire = $"cover crouch ready {side} shoot";
		if ( !SideFiring ) return $"cover crouch {side} walk";
		return _walkBack ? $"cover crouch {side} aim walkback" : $"cover crouch {side} aim walk";
	}

	/// <summary>
	/// What he does reloading in cover (human_weapons_get_reload_animation RM 0xA0ECA0), and taking a weapon (human_weapons_get_equip_animation
	/// RM 0xA0EFD0): by the side, and crouched behind low cover.
	/// </summary>
	public string Reload => $"cover {(Low ? "crouch" : "stand")} reload {(IsLeft ? "left" : "right")}";

	public string Equip => Mode switch
	{
		Modes.Right or Modes.RightEdge or Modes.RightLean or Modes.RightLeanUp => $"cover equip {(Crouched ? "crouch" : "stand")} right",
		Modes.Left or Modes.LeftEdge or Modes.LeftLean or Modes.LeftLeanUp => $"cover equip {(Crouched ? "crouch" : "stand")} left",
		_ => "cover equip stand left",
	};

	/// <summary>
	/// The camera's offset in cover (camera_third_person_offset RM 0x6CEAF0, the vectors at 0x1648B28-0x1648BF4): right, up and forward in metres, by
	/// the mode, standing or crouched; the left ones mirrored. Popped up or firing blind over low cover it goes from the low offset to the high one as
	/// the blend does. Null: the usual one.
	/// </summary>
	public Vector3? CameraOffset( float blend )
	{
		if ( !InCover ) return null;
		float x = IsLeft ? -1 : 1;
		blend = blend.Clamp( 0, 1 );
		Vector3 Of( float right, float up ) => new( right * x, up, 0.3f );
		if ( !_player.Crouching && !Low )
			return Mode switch
			{
				Modes.Right or Modes.Left => Of( 0.58f, 1.6f ),
				Modes.RightEdge or Modes.LeftEdge or Modes.RightBlind or Modes.LeftBlind => Of( 0.95f, 1.6f ),
				Modes.RightLean or Modes.LeftLean => Of( 1.15f, 1.6f ),
				_ => null,
			};
		return Mode switch
		{
			Modes.Right or Modes.Left => Of( 0.55f, 1.2f ),
			Modes.RightEdge or Modes.LeftEdge or Modes.RightBlind or Modes.LeftBlind => Of( 0.95f, 1.0f ),
			Modes.RightLean or Modes.LeftLean => Of( 1.15f, 1.0f ),
			Modes.RightLeanUp or Modes.LeftLeanUp => Vector3.Lerp( Of( 0.55f, 1.33f ), Of( 0.58f, 1.65f ), blend ),
			Modes.RightBlind2 or Modes.LeftBlind2 => Vector3.Lerp( Of( 0.55f, 1.2f ), Of( 0.58f, 1.75f ), blend ),
			_ => null,
		};
	}

	/// <summary>How much of a shot's damage he takes: in cover and not leaning, less the more it comes from beyond the wall (RM 0xAD3914).</summary>
	public float ShotShare( Hurt hurt )
	{
		if ( !InCover || Leaning ) return 1;
		var way = hurt.Way.WithZ( 0 );
		return way.Length < 0.001f ? 1 : 1 - MathF.Max( 0, Normal.Dot( way.Normal ) );
	}

	/// <summary>
	/// cover_cast_ray (RM 0xA86C70): at the wall from up and right of his feet, from further in the further aside, and longer; a sphere unless 0. An item or
	/// a prop that explodes isn't a wall.
	/// </summary>
	bool CastRay( float up, float right, float sphere, float distance, out Vector3 normal, out Vector3 place )
	{
		normal = place = default;
		float back = 0.35f - MathF.Abs( right ) * 0.4f;
		var from = Feet + Right * right * M + Vector3.Up * up * M - Normal * back * M;
		var hit = Cast( from, from - Normal * (distance + MathF.Abs( right ) * 0.4f) * M, sphere );
		if ( !hit.Hit || NotAWall( hit ) || Flat( hit.Normal ) is not { } flat ) return false;
		normal = flat;
		place = hit.HitPosition;
		return true;
	}

	/// <summary>
	/// What cover's rays hit (COLLIDE_RAY_PLAYER_COVER, layer 0x21): not him, people or what is limp, and not the world's ground, whose layer it doesn't
	/// collide with (havok_system_init RM 0x83AB79), so a rise in the ground isn't cover; buildings, props and vehicles are. Here the ground (and the rocks
	/// solid whole with it) is what is neither a building's piece nor an object of its own. One that starts inside something misses it, as Havok's.
	/// </summary>
	SceneTraceResult Cast( Vector3 from, Vector3 to, float sphere )
	{
		var trace = (sphere > 0 ? Scene.Trace.Sphere( sphere * M, from, to ) : Scene.Trace.Ray( from, to ))
			.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( BodyRagdoll.Tag, WalkerBody.HullTag );
		foreach ( var hit in trace.RunAll().OrderBy( x => x.Fraction ) )
		{
			if ( hit.StartedSolid || !hit.Hit ) continue;
			if ( WorldThing.Of( hit.GameObject ) is { Kind: ThingKind.Person or ThingKind.Player } ) continue;
			if ( !hit.GameObject.IsValid() && World is { } world && world.PieceOf( hit.Shape ) is null ) continue;
			return hit;
		}
		return default;
	}

	bool NotAWall( SceneTraceResult hit )
	{
		var thing = hit.GameObject;
		if ( thing.IsValid() && Scene.GetSystem<LooseWeapons>()?.Of( thing ) is not null ) return true;
		if ( thing.IsValid() && thing.GetComponentInParent<PushedProp>() is { } prop ) return PropDamage.Explodes( prop.Thing );
		return World?.PieceOf( hit.Shape ) is { } held && held.Building.Thing.Prop is not null && PropDamage.Explodes( held.Building.Thing );
	}

	bool IsGlass( SceneTraceResult hit ) => World?.PieceOf( hit.Shape ) is { } held && held.Building.Structure.IsGlass( held.Piece );

	/// <summary>Glass in front breaks as he pops up into it (rfg_dyn_add_pre_collide_shatter). Ours: as much as a shot on glass breaks.</summary>
	void Shatter( SceneTraceResult hit )
	{
		if ( World?.PieceOf( hit.Shape ) is not { } held ) return;
		var (building, structure) = (held.Building, held.Building.Structure);
		int part = structure.PartOf( held.Piece );
		structure.Shatter( part, building.ToPart( part, hit.HitPosition ), 10, building.WayToPart( part, -Normal ) );
		building.Settle();
	}

	static Vector3? Flat( Vector3 normal )
	{
		var flat = normal.WithZ( 0 );
		return flat.Length < 0.01f ? null : flat.Normal;
	}

	/// <summary>The camera's right as it faces the wall: Guerrilla's normal × up.</summary>
	static Vector3 RightOf( Vector3 normal ) => Vector3.Cross( Vector3.Up, normal ).Normal;

	static float Yaw( Vector3 way ) => MathF.Atan2( way.y, way.x ).RadianToDegree();

	static float Wrap( float angle ) => angle - 2 * MathF.PI * MathF.Floor( angle / (2 * MathF.PI) + 0.5f );
}
