using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// Fires turrets (VehicleTurret.Pull), vehicles' and standing ones, with their weapons, the rows of the mount's turret_weapons.txt: bullets that hit at once,
/// with their tracers, or projectiles that explode where they end (their Explosion), each shot with its muzzle flash and sound, as often as
/// Default_Refire_Delay lets, and shakes the camera by its Fire_Camera_Shake (turret_mg, turret_gauss, turret_rocket_guerrilla...). One whose
/// Trigger_Type is automatic fires while the trigger is held, another each time it is pressed.
/// Blanks (the artillery gun's), flame and electricity (cut turrets') don't fire yet. Guns heat as they fire and cool (<see cref="Heat"/>).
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
	readonly Dictionary<(VehicleTurret, string), Heat> _heat = new();

	/// <summary>
	/// How hot a gun is, as Guerrilla's weapons are, turrets' and the repair tool alike: each shot adds its Overheat_Percent_Per_Shot (weapon::fire RM
	/// 0xBEB270), at most 1; at 1 it is overheated and plays its Overheated_effect at its muzzle, attached. Every frame, firing or not, it cools by
	/// the frame's time over Overheat_Cool_Down_Time (weapon::do_frame_post 0xBE6810), so from full in that long; overheated it doesn't fire
	/// (weapon::can_fire 0xBE26D0) until it is cold again, at 0, when the effect stops (emitting). A turret flagged Link Overheats has the hotter of
	/// its two guns' heat on both (turret::frame_process_pre 0xAC5F3F, weapon::set_overheat_percent 0xBE2740). Ours: not the linked turret's
	/// (the walkers' two pods); the effect's heat input (expression variable 9) isn't set.
	/// </summary>
	sealed class Heat
	{
		public float Percent;
		public bool Overheated;
		public GuerrillaEffect Effect;
	}

	public VehicleGuns( Scene scene ) : base( scene )
	{
		_ = Weapons();
		Listen( Stage.StartUpdate, 10, StopLoops, "Stop turrets' sounds" );
		Listen( Stage.StartUpdate, 11, Cool, "Cool turrets' guns" );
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

	/// <summary>How hot a turret's weapon is, 0 to 1, and whether it overheated (weapon::get_overheat_percent, weapon::is_overheated).</summary>
	public (float Percent, bool Overheated) HeatOf( VehicleTurret turret, string name ) =>
		name is not null && _heat.TryGetValue( (turret, name), out var heat ) ? (heat.Percent, heat.Overheated) : (0, false);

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
		if ( _heat.TryGetValue( key, out var hot ) && hot.Overheated ) return;
		_ready[key] = Time.Now + MathF.Max( data.RefireTime, 0.05f );
		_fired[key] = Time.Now;

		HeatUp( key, data, data.Values.Number( "overheat_percent_per_shot" ) );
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

	/// <summary>
	/// One that goes on firing has a sound that goes on while it does (Looping Effects), another one sound a shot: its Fire_Sound, the player's own (the
	/// _PC_ cues, heard to 1 m: played flat, as his hand weapons'); NPC_Fire_Sounds are others'. Only the player fires turrets here.
	/// </summary>
	void Sound( (VehicleTurret, string) key, WeaponData data, Vector3 at, GameObject owner )
	{
		if ( string.IsNullOrEmpty( data.FireSound ) ) return;
		if ( !data.Flag( "looping effects" ) || data.Trigger != "automatic" )
		{
			_ = GuerrillaSounds.Play( data.FireSound, at, owner, true );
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
		var loop = await GuerrillaLoop.StartWith( sound, at, owner, true );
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

	/// <summary>Sets how hot it is (weapon::set_overheat_percent): at 1 it overheats, as a shot that heats it full does.</summary>
	void HeatUp( (VehicleTurret Turret, string Name) key, WeaponData data, float more )
	{
		if ( more <= 0 && !_heat.ContainsKey( key ) ) return;
		if ( !_heat.TryGetValue( key, out var heat ) ) _heat[key] = heat = new Heat();
		heat.Percent = Math.Clamp( heat.Percent + more, 0, 1 );
		if ( heat.Percent < 1 || heat.Overheated ) return;
		heat.Overheated = true;
		if ( data.Values.Text( "visuals/overheated_effect" ) is { Length: > 0 } name ) heat.Effect = Scene.GetSystem<EffectSystem>()?.Run( name, MuzzleOf( key ), goes: true );
	}

	static Transform MuzzleOf( (VehicleTurret Turret, string Name) key ) => key.Name == key.Turret.SecondWeapon ? key.Turret.SecondMuzzle : key.Turret.Muzzle;

	void Cool()
	{
		if ( _heat.Count == 0 ) return;
		foreach ( var (key, heat) in _heat.ToList() )
		{
			if ( !key.Item1.Owner.IsValid() || Data( key.Item2 ) is not { } data )
			{
				heat.Effect?.Stop();
				_heat.Remove( key );
				continue;
			}
			float time = data.Values.Number( "overheat_cool_down_time" );
			heat.Percent = time > 0 ? MathF.Max( 0, heat.Percent - Time.Delta / time ) : 0;
			if ( heat.Effect is not null ) heat.Effect.Place = MuzzleOf( key );
			if ( heat.Percent > 0 || !heat.Overheated ) continue;
			heat.Overheated = false;
			heat.Effect?.Stop();
			heat.Effect = null;
		}
		Link();
	}

	/// <summary>Link Overheats: both guns of the turret as hot as the hotter.</summary>
	void Link()
	{
		foreach ( var (key, heat) in _heat.ToList() )
		{
			var turret = key.Item1;
			if ( key.Item2 != turret.Weapon || turret.SecondWeapon is not { } second || !turret.Row.Has( "flags/flag", "Link Overheats" ) ) continue;
			var other = (turret, second);
			float hotter = MathF.Max( heat.Percent, HeatOf( turret, second ).Percent );
			if ( Data( turret.Weapon ) is { } first && heat.Percent < hotter ) HeatUp( key, first, hotter - heat.Percent );
			if ( Data( second ) is { } data && HeatOf( turret, second ).Percent < hotter ) HeatUp( other, data, hotter - HeatOf( turret, second ).Percent );
		}
	}

	public override void Dispose()
	{
		foreach ( var playing in _loops.Values ) playing.Loop?.Stop();
		_loops.Clear();
		foreach ( var heat in _heat.Values ) heat.Effect?.Stop();
		_heat.Clear();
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
			var shot = new WeaponHit( data, null, hit.HitPosition, hit.Normal, way, hit.GameObject, hit.Shape, From: from, By: owner );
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
		var shot = new WeaponHit( one.Weapon, null, hit.HitPosition, hit.Normal, one.Velocity.Normal, hit.GameObject, hit.Shape, By: one.Owner );
		if ( one.Weapon.Values.Text( "bullet_group" ) is not null ) Scene.GetSystem<HitEffects>()?.Shot( shot, On( hit ) );
		if ( World is { } world ) WorldDamage.Shot( world, shot );
	}

	(string Material, string Shape) On( SceneTraceResult hit ) => HitEffects.Struck( World, hit );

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
