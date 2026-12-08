using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// Fires turrets (VehicleTurret.Pull), vehicles' and standing ones, with their weapons, the rows of the mount's turret_weapons.txt: bullets that hit at once,
/// with their tracers, or projectiles that explode where they end (their Explosion), each shot with its muzzle flash and sound, as often as
/// Default_Refire_Delay lets, and shakes the camera by its Fire_Camera_Shake (turret_mg, turret_gauss, turret_rocket_guerrilla...). One whose
/// Trigger_Type is automatic fires while the trigger is held, another each time it is pressed.
/// Blanks (the artillery gun's), flame and electricity (cut turrets') don't fire yet.
/// </summary>
public sealed class VehicleGuns : GameObjectSystem<VehicleGuns>
{
	const float M = VehicleShape.M;

	static Task<WeaponData.List> s_list;
	static string s_edition;

	readonly Dictionary<(VehicleTurret, string), float> _ready = new();
	readonly Dictionary<(VehicleTurret, string), int> _shots = new();
	readonly Dictionary<(VehicleTurret, string), float> _fired = new();
	readonly Dictionary<(VehicleTurret, string), (GuerrillaLoop Loop, float Until)> _loops = new();
	/// <summary>Pressed before the weapons were read: fired as pressed once they are, if still held.</summary>
	readonly HashSet<(VehicleTurret, string)> _early = new();

	public VehicleGuns( Scene scene ) : base( scene )
	{
		_ = Weapons();
		Listen( Stage.StartUpdate, 10, StopLoops, "Stop turrets' sounds" );
	}

	/// <summary>The edition's turret weapons, read once. Null if the mount has none.</summary>
	static Task<WeaponData.List> Weapons()
	{
		if ( s_edition != Edition.Ident ) s_list = null;
		s_edition = Edition.Ident;
		return s_list ??= Read( Edition.Ident );
	}

	static async Task<WeaponData.List> Read( string edition )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( edition );
		return mount?.GetByPath( $"mount://{edition}/turret_weapons.txt" ) is { } loader && await loader.GetOrCreate() is string list ? new WeaponData.List( list ) : null;
	}

	/// <summary>A turret weapon's row by its name, in lower case; null until they are read.</summary>
	public static WeaponData Data( string name ) =>
		name is not null && Weapons() is { IsCompletedSuccessfully: true } list ? list.Result?.Weapons.GetValueOrDefault( name ) : null;

	WorldStreamer World => Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();

	/// <summary>Seconds since a turret's weapon last fired; null if it hasn't (weapon::time_since_fired, RM 0xBD9C00, gives -1 then).</summary>
	public float? SinceFired( VehicleTurret turret, string name ) => _fired.TryGetValue( (turret, name), out var at ) ? Time.Now - at : null;

	/// <summary>Asked each frame a turret's trigger is held, with the name of the weapon (as in weapons.xtbl, in lower case), its muzzle in the world
	/// (its forward is the way) and whether the trigger has just been pressed.</summary>
	public void Fire( VehicleTurret turret, string name, Transform muzzle, bool pressed )
	{
		var key = (turret, name);
		if ( Weapons() is not { IsCompleted: true } list )
		{
			if ( pressed ) _early.Add( key );
			return;
		}
		pressed |= _early.Remove( key );
		if ( !list.IsCompletedSuccessfully || list.Result?.Weapons.GetValueOrDefault( name ) is not { } data ) return;
		if ( !pressed && data.Trigger != "automatic" || _ready.GetValueOrDefault( key ) > Time.Now ) return;
		_ready[key] = Time.Now + MathF.Max( data.RefireTime, 0.05f );
		_fired[key] = Time.Now;

		var owner = turret.Owner;
		// Where it is aimed if that is before it, else straight on
		var way = turret.Aim is { } aim && turret.InArc ? (aim - muzzle.Position).Normal : muzzle.Rotation.Forward;
		Sound( key, data, muzzle.Position, owner );
		// Only the player pulls turrets' triggers: each shot shakes his camera by its Fire_Camera_Shake, as his hand weapons' do
		CameraShakes.Start( Scene, data.Shake );
		if ( data.Values.Text( "visuals/muzzle_flash" ) is { Length: > 0 } flash ) Scene.GetSystem<EffectSystem>()?.Run( flash, new Transform( muzzle.Position, Rotation.LookAt( way ) ) );
		if ( data.HasProjectile ) Launch( data, muzzle.Position, way * data.Values.Number( "projectile_info/start_speed" ) + turret.Velocity / M, owner );
		else if ( data.Ammo == "bullet" ) Bullet( key, data, muzzle.Position, way, data.Values.Number( "range_max", 120 ), owner );
	}

	/// <summary>One that goes on firing has a sound that goes on while it does (Looping Effects), another one sound a shot.</summary>
	void Sound( (VehicleTurret, string) key, WeaponData data, Vector3 at, GameObject owner )
	{
		if ( string.IsNullOrEmpty( data.FireSound ) ) return;
		if ( !data.Flag( "looping effects" ) || data.Trigger != "automatic" )
		{
			_ = GuerrillaSounds.Play( data.FireSound, at, owner );
			return;
		}
		float until = Time.Now + MathF.Max( data.RefireTime, 0.05f ) * 2 + 0.1f;
		if ( _loops.TryGetValue( key, out var playing ) ) _loops[key] = (playing.Loop, until);
		else
		{
			_loops[key] = (null, until);
			_ = StartLoop( key, data.FireSound, at, owner );
		}
	}

	async Task StartLoop( (VehicleTurret, string) key, string sound, Vector3 at, GameObject owner )
	{
		var loop = await GuerrillaLoop.StartWith( sound, at, owner );
		if ( _loops.TryGetValue( key, out var playing ) && playing.Loop is null ) _loops[key] = (loop, playing.Until);
		else loop?.Stop();
	}

	void StopLoops()
	{
		if ( _loops.Count == 0 ) return;
		foreach ( var (key, playing) in _loops.ToList() )
			if ( playing.Until < Time.Now || !key.Item1.Owner.IsValid() )
			{
				playing.Loop?.Stop();
				_loops.Remove( key );
			}
	}

	public override void Dispose()
	{
		foreach ( var playing in _loops.Values ) playing.Loop?.Stop();
		_loops.Clear();
		base.Dispose();
	}

	/// <summary>A shot that is where it hits at once, as far as its Range_Max.</summary>
	void Bullet( (VehicleTurret, string) key, WeaponData data, Vector3 from, Vector3 way, float reach, GameObject owner )
	{
		// What is on its way past the viewer's solid surroundings is made solid for the shots after it (WorldStreamer.Ahead); this one goes through
		World?.Ahead( key, from, from + way * reach * M );
		var hit = Scene.Trace.Ray( from, from + way * reach * M ).IgnoreGameObjectHierarchy( owner ).UseHitboxes().Run();
		if ( hit.Hit )
		{
			var shot = new WeaponHit( data, null, hit.HitPosition, hit.Normal, way, hit.GameObject, hit.Shape, From: from );
			Scene.GetSystem<HitEffects>()?.Shot( shot, On( hit ) );
			if ( World is { } world ) WorldDamage.Shot( world, shot );
			if ( data.Explosion is { Length: > 0 } explosion )
				_ = Scene.GetSystem<Explosions>()?.Explode( explosion, new Transform( hit.HitPosition, EffectSystem.Upward( hit.Normal ) ), owner, World?.SurfaceOf( hit ).Material );
		}
		// A tracer every Tracer_Frequency shots (none for 0): its Tracer_Effect, else Guerrilla's own, wep_bullet_tracer_a
		int every = (int)data.Values.Number( "visuals/tracer_frequency", 1 );
		int shots = _shots.GetValueOrDefault( key );
		_shots[key] = shots + 1;
		if ( every <= 0 || shots % every != 0 ) return;
		var tracer = data.Values.Text( "visuals/tracer_effect" ) is { Length: > 0 } own ? own : "wep_bullet_tracer_a";
		Scene.GetSystem<EffectSystem>()?.Fly( tracer, from, hit.Hit ? hit.HitPosition : hit.EndPosition );
	}

	/// <param name="velocity">In metres a second.</param>
	void Launch( WeaponData data, Vector3 from, Vector3 velocity, GameObject owner )
	{
		var thing = new GameObject( true, data.Projectile ?? data.Name );
		thing.WorldPosition = from;
		if ( data.Projectile is { } model ) _ = Show( thing.AddComponent<ModelRenderer>(), model );
		var projectile = thing.AddComponent<WeaponProjectile>();
		(projectile.Weapon, projectile.Owner, projectile.Velocity) = (data, owner, velocity);
		projectile.Ended = ( one, hit ) =>
		{
			if ( hit is { } at ) Touched( one, at );
			if ( one.Weapon.Explosion is not { Length: > 0 } explosion ) return;
			var normal = hit?.Normal ?? (one.Stuck ? one.WorldRotation.Up : Vector3.Up);
			var on = hit is { } there ? World?.SurfaceOf( there ).Material : one.On;
			_ = Scene.GetSystem<Explosions>()?.Explode( explosion, new Transform( one.WorldPosition, EffectSystem.Upward( normal ) ), owner, on );
		};
		projectile.Touched = Touched;
	}

	/// <summary>What only bounces or sticks makes no hit effect.</summary>
	void Touched( WeaponProjectile one, SceneTraceResult hit )
	{
		var shot = new WeaponHit( one.Weapon, null, hit.HitPosition, hit.Normal, one.Velocity.Normal, hit.GameObject, hit.Shape );
		if ( one.Weapon.Values.Text( "bullet_group" ) is not null ) Scene.GetSystem<HitEffects>()?.Shot( shot, On( hit ) );
		if ( World is { } world ) WorldDamage.Shot( world, shot );
	}

	(string Material, string Shape) On( SceneTraceResult hit ) => hit.GameObject.IsValid() && hit.GameObject.GetComponentInParent<SkinnedModelRenderer>() is not null ? ("flesh", "solid") : World?.SurfaceOf( hit ) ?? ("terrain", "solid");

	/// <summary>A projectile's model: among the weapons if one shoots it, else among the items.</summary>
	static async Task Show( ModelRenderer body, string thing )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		var path = $"mount://{Edition.Ident}/weapons/{thing.ToLowerInvariant()}.vmdl";
		if ( mount?.GetByPath( path ) is null ) path = $"mount://{Edition.Ident}/items/{thing.ToLowerInvariant()}.vmdl";
		var model = await Model.LoadAsync( path );
		if ( body.IsValid() && model is not null && !model.IsError ) body.Model = model;
	}
}
