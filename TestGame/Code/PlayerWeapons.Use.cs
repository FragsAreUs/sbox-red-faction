using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Firing, throwing and striking. What is hit is only told: damage, effects and explosions listen to the events here.</summary>
public sealed partial class PlayerWeapons
{
	/// <summary>The weapon fired: where the shot is from and its way.</summary>
	public Action<WeaponData, Vector3, Vector3> Fired { get; set; }
	public Action<WeaponHit> ShotHit { get; set; }
	public Action<WeaponData> DryFired { get; set; }
	public Action<WeaponData> Reloaded { get; set; }
	public Action<WeaponData, WeaponData.Blow> Swung { get; set; }
	public Action<WeaponHit> SwingHit { get; set; }
	/// <summary>Something fired or thrown flies off; it ends, with what it hit if it did.</summary>
	public Action<WeaponProjectile> Launched { get; set; }
	public Action<WeaponProjectile, SceneTraceResult?> ProjectileEnded { get; set; }

	WeaponData.Blow _blow;
	Vector3 _blockedWay;
	Vector3[] _lastPoints;
	AnimationMixer.Acting _recoil;
	int _hits;
	float _sweepIn;
	readonly HashSet<object> _struck = new();
	readonly List<WeaponProjectile> _thrown = new();
	readonly Random _random = new();
	Task<GuerrillaLoop> _loop;
	float _refire;
	bool _delayed, _quickTurn, _released, _blocked, _airBlow, _stopped, _secondDone, _askedBlow, _placing, _atWall, _marked;

	void Keys( WeaponData data )
	{
		if ( Input.Pressed( "reload" ) )
		{
			if ( data.Class == "thrown_charge" ) Detonate();
			else Reload();
		}
		// Which key it is is this game's choice
		if ( Input.Pressed( "use" ) && GetComponent<VehicleDriver>() is not { Uses: true } ) Blow( data.IsMelee ? "tertiary" : "primary" );

		bool pressed = Input.Pressed( "attack1" ), held = Input.Down( "attack1" );
		if ( !held ) StopLoop();
		if ( !data.IsFirearm )
		{
			if ( !pressed ) return;
			if ( data.IsMelee ) Blow( "primary" );
			else Throw();
		}
		else Pull( pressed, held );
	}

	void Play( string cue )
	{
		if ( !string.IsNullOrEmpty( cue ) ) _ = GuerrillaSounds.Play( cue, WorldPosition, GameObject, true );
	}

	void StopLoop()
	{
		if ( _loop is { } loop ) _ = Stop( loop );
		_loop = null;
	}

	static async Task Stop( Task<GuerrillaLoop> loop )
	{
		if ( await loop is { } sound ) sound.Stop( 0.1f );
	}

	/// <summary>The trigger is pulled, or still held, or it is from before and he has only now turned.</summary>
	void Pull( bool pressed, bool held )
	{
		var data = Current.Data;
		if ( !pressed && !(held && data.Trigger != "single") && !_delayed ) return;
		if ( Equipping || Reloading || Striking || _refire > 0 ) return;
		if ( _player.SprintLeft > 0 )
		{
			_delayed = false;
			return;
		}
		if ( !Current.Endless && Current.Magazine <= 0 )
		{
			_delayed = false;
			StopLoop();
			if ( !pressed || Current.Total <= 0 && Swap() ) return;
			Play( data.DrySound );
			DryFired?.Invoke( data );
			return;
		}
		bool standard = _player.State == GuerrillaPlayer.States.Standard;
		if ( !standard && _ready <= 0 )
		{
			_delayed = true;
			SetReady( 15 );
			return;
		}
		if ( standard && _aim <= 0 && !_player.Aiming )
		{
			// The first shot waits until he has turned to where he looks, then a frame
			_delayed = true;
			if ( _quickTurn )
			{
				if ( _shuffle is null || _shuffle.Until - _shuffle.Time < 0.02f ) _aim = 2;
			}
			else if ( _ready > 0 ) _aim = 2;
			else
			{
				_quickTurn = true;
				SetReady( 15 );
			}
			return;
		}
		_delayed = _quickTurn = false;
		Shoot();
	}

	/// <summary>He is ready to fire for so long; Guerrilla adds a second and a half.</summary>
	void SetReady( float seconds ) => _ready = MathF.Max( _ready, seconds + 1.5f );

	void Shoot()
	{
		var data = Current.Data;
		_refire = data.RefireTime;
		if ( !Current.Endless ) Current.Magazine--;
		SetReady( 15 );
		_aim = MathF.Max( _aim, 3 );
		_mixed.Mixer.Do( _set?.Action( Stance.Fire ) is not null ? Stance.Fire : "stand fire", 0, true );
		Current.Model.Fire();
		// One that goes on firing has a sound that goes on
		if ( data.Flag( "looping effects" ) && data.Trigger == "automatic" )
		{
			if ( _loop is null && !string.IsNullOrEmpty( data.FireSound ) ) _loop = GuerrillaLoop.StartWith( data.FireSound, WorldPosition, GameObject, true );
		}
		else Play( data.FireSound );

		var ahead = Ahead.Forward;
		var eye = Scene.Camera.WorldPosition;
		// From beside him on, not from the camera behind
		var from = eye + ahead * (WorldPosition - eye).WithZ( 0 ).Length;
		float reach = data.Class is "arc_welder" or "repair" ? 3 : 250;
		if ( !Current.Model.Tag( "muzzle_flash", out var muzzle ) ) muzzle = new Transform( from );
		if ( data.HasProjectile )
		{
			var seen = Scene.Trace.Ray( from, from + ahead * reach * M ).IgnoreGameObjectHierarchy( GameObject ).Run();
			foreach ( var one in Spread.Ways( data, (seen.EndPosition - muzzle.Position).Normal, _random ) )
			{
				// The grinder's discs go up a little
				var way = data.Class == "grinder" ? (one + Vector3.Up * 0.02f).Normal : one;
				var aside = _player.Velocity - way * _player.Velocity.Dot( way );
				Launch( data, muzzle.Position, way * data.Values.Number( "projectile_info/start_speed" ) + aside );
				Fired?.Invoke( data, muzzle.Position, way );
			}
		}
		else
			foreach ( var way in Spread.Ways( data, ahead, _random ) )
			{
				Fired?.Invoke( data, muzzle.Position, way );
				var hit = Scene.Trace.Ray( from, from + way * reach * M ).IgnoreGameObjectHierarchy( GameObject ).UseHitboxes().Run();
				if ( !hit.Hit ) continue;
				var shot = new WeaponHit( data, null, hit.HitPosition, hit.Normal, way, hit.GameObject, hit.Shape );
				Scene.GetSystem<HitEffects>()?.Shot( shot, OnTo( hit ) );
				ShotHit?.Invoke( shot );
			}
		Spread.Shot( data );
	}

	void Launch( WeaponData data, Vector3 from, Vector3 velocity )
	{
		var thing = new GameObject( true, data.Projectile ?? data.Name );
		thing.WorldPosition = from;
		_ = Show( thing.AddComponent<ModelRenderer>(), $"mount://{Edition.Ident}/weapons/{data.Projectile}.vmdl" );
		var projectile = thing.AddComponent<WeaponProjectile>();
		(projectile.Weapon, projectile.Owner, projectile.Velocity) = (data, GameObject, velocity);
		projectile.Ended = ( one, hit ) =>
		{
			_thrown.Remove( one );
			ProjectileEnded?.Invoke( one, hit );
			Explode( one, hit );
			if ( hit is { } at ) ProjectileHit( one, at );
		};
		projectile.Touched = ProjectileHit;
		_thrown.Add( projectile );
		Launched?.Invoke( projectile );
	}

	/// <summary>What ends with an explosion does.</summary>
	void Explode( WeaponProjectile one, SceneTraceResult? hit )
	{
		var normal = hit?.Normal ?? (one.Stuck ? one.WorldRotation.Up : Vector3.Up);
		var place = new Transform( one.WorldPosition, Rotation.LookAt( normal ) );
		var on = hit is { } at ? World?.SurfaceOf( at ).Material : one.On;
		_ = Scene.GetSystem<Explosions>()?.Explode( one.Weapon.Explosion, place, GameObject, on );
	}

	WorldStreamer World => Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();

	void ProjectileHit( WeaponProjectile one, SceneTraceResult hit )
	{
		var shot = new WeaponHit( one.Weapon, null, hit.HitPosition, hit.Normal, one.Velocity.Normal, hit.GameObject, hit.Shape );
		// What only bounces or sticks makes none
		if ( one.Weapon.Values.Text( "bullet_group" ) is not null ) Scene.GetSystem<HitEffects>()?.Shot( shot, OnTo( hit ) );
		ShotHit?.Invoke( shot );
	}

	static async Task Show( ModelRenderer body, string path )
	{
		var model = await Model.LoadAsync( path );
		if ( body.IsValid() && model is not null && !model.IsError ) body.Model = model;
	}

	/// <summary>Throws what he has in the hand, or puts it on the wall before him or at his feet.</summary>
	void Throw()
	{
		var data = Current.Data;
		if ( Equipping || Striking || Throwing || _refire > 0 || _player.SprintLeft > 0 || _player.State != GuerrillaPlayer.States.Standard || _set is null ) return;
		if ( Current.Total <= 0 )
		{
			if ( Swap() ) return;
			Play( data.DrySound );
			DryFired?.Invoke( data );
			return;
		}
		bool places = data.ProjectileFlag( "placeable" );
		var centre = WorldPosition + Vector3.Up * (_player.Crouching ? 0.6f : 0.9f) * M;
		_atWall = places && Scene.Trace.Ray( centre, centre + WorldRotation.Forward * 2 * M ).IgnoreGameObjectHierarchy( GameObject ).Run().Hit;
		_placing = _atWall || places && !data.ProjectileFlag( "tossable" );
		var id = _placing ? "place item" : Stance.Throw;
		if ( _set.Action( id ) is null ) id = "throw item";
		var action = _mixed.Mixer.Do( id, AnimationMixer.HighestLevel );
		// Not loaded yet
		if ( action is null && _set.Action( id ) is not null ) return;
		SetReady( 15 );
		_refire = data.RefireTime;
		_released = false;
		_throw = action;
		_blocked = action is not null && action.Notes.TimeOf( "release movement" ) > 0;
		_blockedWay = Moving && !_placing ? _player.Moving.WithZ( 0 ).Normal : Rotation.FromYaw( _camera.Heading ).Forward;
		if ( action is null ) EndThrow();
	}

	/// <summary>It leaves the hand.</summary>
	void Release()
	{
		if ( _released ) return;
		_released = true;
		var data = Current.Data;
		float speed = data.Values.Number( "projectile_info/start_speed" ) * (!_placing ? 0.7f : _atWall ? 0.1f : 0);
		// Twelve degrees above where he looks
		var turn = Ahead;
		var way = turn.Forward * MathF.Cos( 0.2094395f ) + turn.Up * MathF.Sin( 0.2094395f );
		var from = ThrowingHand;
		Current.Model.Loaded = false;
		Current.Magazine--;
		Launch( data, from, way * speed + (_placing ? Vector3.Zero : _player.Velocity * 0.8f) );
		Fired?.Invoke( data, from, way );
		if ( Current.Magazine <= 0 && Current.Reserve > 0 ) GiveAmmo();
	}

	void EndThrow()
	{
		// Without its mark it goes at the end
		Release();
		_throw = null;
		_blocked = false;
		Current.Model.Loaded = Current.Magazine > 0;
	}

	/// <summary>Where what he throws is before it leaves the hand.</summary>
	Vector3 ThrowingHand
	{
		get
		{
			bool right = Current.Data.InLeftHand == Current.Data.ProjectileInOtherHand;
			return _mixed.Find( _tags, right ? "r-hand" : "l-hand", out var at ) ? at.Position : WorldPosition + Vector3.Up * 1.3f * M;
		}
	}

	/// <summary>Sets off the charges he has thrown.</summary>
	void Detonate()
	{
		if ( Equipping || Striking || Throwing ) return;
		_mixed.Mixer.Do( "stand fire", 0, true );
		foreach ( var thrown in _thrown.ToArray() )
			if ( thrown.IsValid() && thrown.Weapon.Class == "thrown_charge" ) thrown.End( null );
	}

	/// <summary>Strikes with the weapon.</summary>
	/// <param name="which">primary, secondary or tertiary.</param>
	public void Blow( string which )
	{
		if ( Current is null || Equipping || Throwing || _player.Waiting ) return;
		if ( Striking )
		{
			_askedBlow = true;
			return;
		}
		var data = Current.Data;
		if ( data.Class == "thrown_charge" && !Current.Model.Loaded ) which = "secondary";
		var blow = data.BlowFor( (_player.Crouching ? "crouching" : "standing") + which ) ?? data.BlowFor( "standing" + which );
		if ( blow?.Action is not { } id ) return;

		var down = Scene.Trace.Ray( WorldPosition + Vector3.Up * 0.2f * M, WorldPosition + Vector3.Down * 0.4f * M ).IgnoreGameObjectHierarchy( GameObject );
		bool air = !_player.Supported && (_player.Velocity.z > 1 || !down.Run().Hit);
		var goes = _player.Moving.WithZ( 0 );
		bool forward = !air && goes.Length > 2.4f && goes.Normal.Dot( WorldRotation.Forward ) > MathF.Cos( 1 ) && _player.Velocity.WithZ( 0 ).Length > 3.4f;
		var swing = _mixed.Mixer.Do( id, AnimationMixer.HighestLevel, false, air ? "air" : forward ? "forward" : null );
		if ( swing is null ) return;
		EndReload( false );
		StopLoop();
		(_swing, _blow, _airBlow) = (swing, blow, air);
		_struck.Clear();
		_marked = false;
		_lastPoints = null;
		_hits = 0;
		_sweepIn = 0;
		_stopped = _secondDone = _askedBlow = _delayed = _quickTurn = false;
		if ( data.IsMelee ) _ready = 0;
		else SetReady( 5 );
		_blocked = true;
		_blockedWay = blow.KeepsFacing ? WorldRotation.Forward : Rotation.FromYaw( _camera.Heading ).Forward;
		Swung?.Invoke( data, blow );
	}

	/// <summary>Where a blow takes him, in metres a second; null: he goes where he wants.</summary>
	public Vector3? Carry
	{
		get
		{
			if ( _throw is not null && _blocked && _placing ) return Vector3.Zero;
			if ( !_blocked || _airBlow || !Striking ) return null;
			if ( _stopped ) return Vector3.Zero;
			// The clip's whole way is spread over it evenly: Guerrilla goes by each of its frames
			return WorldRotation.Forward * (_swing.Clip.Movement.x / M / _swing.Clip.Length);
		}
	}

	/// <summary>The blow goes on: what it meets on its way is struck, each thing once.</summary>
	void Strike()
	{
		if ( !_mixed.Mixer.IsDoing( _swing ) )
		{
			_blow = null;
			_swing = null;
			_blocked = false;
			if ( _askedBlow ) Blow( "primary" );
			return;
		}
		if ( _stopped )
		{
			// Once he has recoiled, the rest of the swing fades
			if ( Current.Data.Class != "melee_sledgehammer" || !_mixed.Mixer.IsDoing( _recoil ) ) _mixed.Mixer.LetGo( _swing, 12 / 30f );
			if ( _swing.Out > 0 && _swing.OutFor > _swing.Out / 2 ) _blocked = false;
			return;
		}
		if ( _blocked && !_blow.KeepsFacing ) _blockedWay = Rotation.FromYaw( _camera.Heading ).Forward;
		float time = _swing.Time, start = _swing.Notes.TimeOf( "impact start" ), end = _swing.Notes.TimeOf( "impact end" ), second = _swing.Notes.TimeOf( "secondary impact" );
		_sweepIn -= Time.Delta;
		if ( start < 0 || time < start || time > end ) _lastPoints = null;
		else if ( _sweepIn <= 0 ) Sweep();
		if ( _stopped || second < 0 || time < second || _secondDone ) return;
		_secondDone = true;
		SecondPart();
	}

	/// <summary>What strikes: the hammer's head, or the muzzle, or the grip.</summary>
	Vector3[] Points()
	{
		var model = Current.Model;
		var names = model.HasTag( "destruction" ) ? new[] { "destruction", "destruction2" } : new[] { model.HasTag( "muzzle_flash" ) ? "muzzle_flash" : "weapon_handle" };
		var points = new List<Vector3>();
		foreach ( var name in names )
			if ( model.Tag( name, out var at ) ) points.Add( at.Position );
		return points.ToArray();
	}

	/// <summary>What is between here and where it was: each of the world's pieces is struck again, as Guerrilla does at its thirty frames a second.</summary>
	void Sweep()
	{
		_sweepIn = 1 / 30f;
		var points = Points();
		if ( _lastPoints is not null && _lastPoints.Length == points.Length )
			for ( int n = 0; n < points.Length; n++ )
				foreach ( var hit in Scene.Trace.Sphere( _blow.Radius * M, _lastPoints[n], points[n] ).IgnoreGameObjectHierarchy( GameObject ).RunAll() )
					Struck( hit, (points[n] - _lastPoints[n]).Normal, false );
		_lastPoints = points;
	}

	/// <summary>The blow's second part reaches ahead from the body.</summary>
	void SecondPart()
	{
		if ( _blow.SecondRange <= 0 ) return;
		var from = WorldPosition + Vector3.Up * _blow.SecondHeight * M;
		var way = Rotation.From( _camera.Pitch, WorldRotation.Yaw(), 0 ).Forward;
		var hit = Scene.Trace.Sphere( _blow.Radius * M, from, from + way * _blow.SecondRange * M ).IgnoreGameObjectHierarchy( GameObject ).Run();
		// It leaves the ground alone; what is ground is a guess by how level it is
		if ( hit.Hit && hit.Normal.z < 0.7f ) Struck( hit, way, true );
	}

	void Struck( SceneTraceResult hit, Vector3 way, bool second )
	{
		// The world's buildings have a body and no object
		object thing = hit.GameObject.IsValid() ? hit.GameObject : hit.Body;
		bool held = World?.PieceOf( hit.Shape ) is not null;
		if ( thing is null || !_struck.Add( thing ) && !held ) return;
		// The more it has hit the less it does, down to a fifth
		float times = MathX.Lerp( 1, 0.2f, (_hits++ / 100f).Clamp( 0, 1 ) );
		var blow = new WeaponHit( Current.Data, _blow, hit.HitPosition, hit.Normal, way, hit.GameObject, hit.Shape, second, times );
		var on = OnTo( hit );
		bool through = held ? WorldDamage.Blow( World, blow ) : GoesThrough( hit );
		SwingHit?.Invoke( blow );
		// One effect a blow, and one of what stops it
		if ( !_marked || !through ) Scene.GetSystem<HitEffects>()?.Blow( blow, on );
		_marked = true;
		if ( !through ) StopSwing();
	}

	/// <summary>What it hit counts as.</summary>
	(string Material, string Shape) OnTo( SceneTraceResult hit ) => hit.GameObject.IsValid() && hit.GameObject.GetComponentInParent<SkinnedModelRenderer>() is not null ? ("flesh", "solid") : World?.SurfaceOf( hit ) ?? ("terrain", "solid");

	/// <summary>People and what moves let a blow through, the ground and what never breaks don't.</summary>
	static bool GoesThrough( SceneTraceResult hit ) => hit.GameObject.IsValid() && (hit.GameObject.GetComponentInParent<Rigidbody>() is not null || hit.GameObject.GetComponentInParent<SkinnedModelRenderer>() is not null);

	/// <summary>The swing stops where it is, and he recoils from what he struck.</summary>
	void StopSwing()
	{
		if ( _stopped || !Striking ) return;
		_stopped = true;
		_askedBlow = false;
		_mixed.Mixer.Hold( _swing );
		_recoil = _mixed.Mixer.Do( "impact from front", AnimationMixer.HighestLevel );
	}

	/// <summary>Says what weapons do as it happens, for testing.</summary>
	[ConVar( "rfg_weapon_log" )]
	public static bool Tells { get; set; }

	protected override void OnStart()
	{
		ShotHit += hit => { if ( World is { } world ) WorldDamage.Shot( world, hit ); };
		Fired += ( weapon, from, way ) => Say( $"{weapon.Name} fired, spread {Spread.Now:0.00}" );
		ShotHit += hit => Say( $"{hit.Weapon.Name} hit {hit.Object?.Name} at {hit.Place}" );
		DryFired += weapon => Say( $"{weapon.Name} is empty" );
		Reloaded += weapon => Say( $"{weapon.Name} reloaded" );
		Swung += ( weapon, blow ) => Say( $"{weapon.Name}: {blow.Name}" );
		SwingHit += hit => Say( $"{hit.Blow.Name} struck {hit.Object?.Name} at {hit.Place}{(hit.Second ? " (second)" : "")}" );
		ProjectileEnded += ( one, hit ) => Say( $"{one.Weapon.Name} ended at {one.WorldPosition}" );
	}

	static void Say( string text )
	{
		if ( Tells ) Log.Info( text );
	}
}
