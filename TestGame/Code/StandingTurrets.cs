using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's standing turrets: what each streamed zone's object_turret_spawn_node places (turret_type, a row of turrets.xtbl). As a zone comes, each
/// node rolls its chance once (object_turret_spawn_node::evaluate_spawn RM 0xA3EBE0: night_spawn_prob at night, else spawn_prob, both 1 if missing and
/// kept within 0 to 1 (serialize 0xAAC7C0); it spawns if the chance is at least fl_rand), and those that won are made with the zone, however far Mason
/// is (do_node_spawning RM 0xA79A40 asks no distance), where the node is (spawn_child_object 0xA6DAC0: the node's place and turn) with the node's
/// rotation_limit. They go with their zone. Mason mans one with the use key (<see cref="TurretGunner"/>).
/// Not here yet: people manning them (the turret actions of the AI), their hit points and being destroyed, ammunition and overheating.
/// </summary>
public sealed class StandingTurrets : GameObjectSystem<StandingTurrets>
{
	readonly Dictionary<string, (ZoneData Data, List<GameObject> Made)> _zones = new();
	readonly HashSet<string> _missing = new();
	float _since;

	/// <summary>"rfg_turrets 0" makes none.</summary>
	[ConVar( "rfg_turrets" )]
	public static bool Makes { get; set; } = true;

	public StandingTurrets( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 8, Update, "Guerrilla's standing turrets" );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		_since += Time.Delta;
		if ( _since < 0.5f ) return;
		_since = 0;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>().ToList() ) player.GetOrAddComponent<TurretGunner>();
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var there = Makes && world.IsValid() ? world.Zones.ToList() : new();
		foreach ( var (name, zone) in _zones.ToList() )
		{
			if ( there.Any( x => x.Name == name && x.Data == zone.Data ) ) continue;
			foreach ( var made in zone.Made )
				if ( made.IsValid() ) made.Destroy();
			_zones.Remove( name );
		}
		foreach ( var (name, data) in there )
			if ( !_zones.ContainsKey( name ) )
			{
				_zones[name] = (data, new List<GameObject>());
				_ = Begin( name, data );
			}
	}

	async Task Begin( string name, ZoneData data )
	{
		var list = await VehicleData.Load();
		var things = await ZoneSpawns.Read( name );
		if ( list is null || !_zones.TryGetValue( name, out var zone ) || zone.Data != data ) return;
		bool night = Scene.GetSystem<EffectSystem>()?.Night ?? false;
		foreach ( var node in things )
		{
			if ( node.Kind != "object_turret_spawn_node" ) continue;
			// turret_find_info (RM 0xA208F0) by the name; the mount's rows are in lower case
			var type = node.Text( "turret_type" )?.Trim().ToLowerInvariant();
			if ( type is null || !list.Turrets.TryGetValue( type, out var row ) )
			{
				if ( _missing.Add( type ?? "" ) ) Log.Warning( $"standing turret: no turret \"{type}\" in turrets.xtbl" );
				continue;
			}
			float day = node.Number( "spawn_prob", 1 ).Clamp( 0, 1 );
			float chance = night ? node.Number( "night_spawn_prob", day ).Clamp( 0, 1 ) : day;
			if ( chance < Game.Random.Float() ) continue;
			var made = new GameObject( true, $"{type} ({name})" );
			made.WorldTransform = node.Place;
			var turret = made.AddComponent<StandingTurret>();
			turret.Row = row;
			turret.Limit = node.Text( "rotation_limit" ) is not null ? node.Number( "rotation_limit" ) : null;
			zone.Made.Add( made );
		}
	}
}

/// <summary>
/// A turret that stands on its own: its base (the row's TurretBase item), and on the base's tag turret_swivel the turret (<see cref="VehicleTurret"/>:
/// the middle turning on it, the gun on the middle's turret_body), as Guerrilla puts its pieces together (create_item_component RM 0xA736F0 finds each
/// piece's tag for the next in turret_swivel, turret_body, turret_head, 0x1311BF0). It turns as far either way as its node's rotation_limit
/// (turret::serialize RM 0xAAFE23: h_fov_pos the limit, h_fov_neg less it, in degrees), and as far up and down as its row.
/// Ours: the base is held by a box of its size; the turret's own pieces don't collide.
/// </summary>
public sealed class StandingTurret : Component, IWorldSurface
{
	public VehicleData.Row Row { get; set; }
	/// <summary>What it counts as for shots and sounds (<see cref="HitEffects.Steel"/>).</summary>
	public (string Material, string Shape)? Surface
	{
		get => HitEffects.Steel( GetComponent<ModelRenderer>()?.Model );
		set { }
	}
	/// <summary>How far it turns either way, in degrees; null: as far as its row.</summary>
	public float? Limit { get; set; }
	/// <summary>Its turret, once its models are loaded.</summary>
	public VehicleTurret Turret { get; private set; }
	/// <summary>Who mans it.</summary>
	public GameObject Gunner { get; set; }

	/// <summary>Where the turret stands on the base, from the base.</summary>
	Transform _swivel = global::Transform.Zero;

	protected override void OnStart() => _ = Make();

	async Task Make()
	{
		if ( Row.Text( "turretbase/item" ) is { } item && await Piece( item ) is var (model, tags) && model is not null )
		{
			if ( !this.IsValid() ) return;
			AddComponent<ModelRenderer>().Model = model;
			var box = AddComponent<BoxCollider>();
			box.Center = model.Bounds.Center;
			box.Scale = model.Bounds.Size;
			if ( tags.TryGetValue( "turret_swivel", out var swivel ) ) _swivel = swivel;
		}
		var turret = new VehicleTurret( GameObject, Row, () => WorldTransform.ToWorld( _swivel ), Limit );
		await turret.Load();
		if ( !this.IsValid() )
		{
			turret.Clear();
			return;
		}
		Turret = turret;
	}

	/// <summary>An item's model (items_3d.xtbl) and its tags.</summary>
	static async Task<(Model Model, Dictionary<string, Transform> Tags)> Piece( string thing )
	{
		var tags = new Dictionary<string, Transform>();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		var path = $"mount://{Edition.Ident}/items/{thing.ToLowerInvariant()}.vmdl";
		if ( mount?.GetByPath( path ) is null ) return (null, tags);
		var model = await Model.LoadAsync( path );
		if ( model is null || model.IsError ) return (null, tags);
		if ( mount.GetByPath( $"{path}/tags.txt" ) is { } loader && await loader.GetOrCreate() is string text )
			foreach ( var line in text.Split( '\n' ) )
			{
				var words = line.TrimEnd( '\r' ).Split( '\t' );
				if ( words.Length < 9 ) continue;
				float F( int n ) => float.Parse( words[n], CultureInfo.InvariantCulture );
				tags[words[0]] = new Transform( new Vector3( F( 2 ), F( 3 ), F( 4 ) ), new Rotation( F( 5 ), F( 6 ), F( 7 ), F( 8 ) ) );
			}
		return (model, tags);
	}

	protected override void OnUpdate()
	{
		if ( Turret is null ) return;
		// Without anyone at it, it stays as it was left
		if ( !Gunner.IsValid() ) Turret.Aim = null;
		Turret.Update( Time.Delta );
		Turret.Pose( Scene.SceneWorld );
	}

	protected override void OnDestroy() => Turret?.Clear();
}
