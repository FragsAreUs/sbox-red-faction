using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's ammo crates: the zones' items whose row in items_3d.xtbl has the flag is_ammo_box (the ammo_box), where the zone puts them. Mason opens one with
/// the use key (CrateOpener), and the weapon cabinet shows as an ammo crate's (Opened). Once opened a crate stays open and can't be used again.
/// </summary>
public sealed class AmmoCrates : GameObjectSystem<AmmoCrates>
{
	const float M = 39.37f;

	/// <summary>A crate a zone places.</summary>
	public sealed class Crate
	{
		public string Key, Item;
		/// <summary>Where it is: where the zone put it, then where it lies.</summary>
		public Transform Place;
		/// <summary>Its items_3d.xtbl Mass, in kilograms.</summary>
		public float Mass;
		public GameObject Made;
		public MixedAnimation Lid;
		public bool Open;
		/// <summary>Opened just now: its lid goes up with Mason's hand.</summary>
		public bool Opening;

		public bool Used => !UnlimitedUse && s_used.Contains( Key );
	}

	/// <summary>
	/// What shows the weapon cabinet as an ammo crate's (hud_ui_weapon_cabinet_show(true), Re-Mars-tered 0x8696A0), given the player: called when Mason's
	/// "open ammo box" passes its "impact end" (player::do_frame_open_ammo_box, 0xACD590). The HUD sets it.
	/// </summary>
	public static Action<GuerrillaPlayer> Opened { get; set; }

	/// <summary>"rfg_ammo_box_unlimited_use 1": a crate can be opened again (Guerrilla's console variable Ammo_box_unlimited_use, read by 0xA10280).</summary>
	[ConVar( "rfg_ammo_box_unlimited_use" )]
	public static bool UnlimitedUse { get; set; }

	/// <summary>The crates opened. Ours: kept for as long as the game runs; what Guerrilla saves of them is still to find.</summary>
	static readonly HashSet<string> s_used = new();

	static Task<Dictionary<string, float>> s_kinds;

	readonly Dictionary<string, (ZoneData Data, List<Crate> Crates)> _zones = new();
	float _since;

	public AmmoCrates( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 7, Update, "Guerrilla's ammo crates" );
	}

	/// <summary>The crates there are now.</summary>
	public IEnumerable<Crate> All
	{
		get
		{
			foreach ( var zone in _zones.Values )
				foreach ( var crate in zone.Crates ?? new() ) yield return crate;
		}
	}

	/// <summary>
	/// Whether one standing at a place can use a crate (ammo_box_is_usable_by_player, 0xA10280): it isn't used, it stands up (its up's height above 0.607), his
	/// feet are within 0.1 m of its height and within 1 m across of the point 1 m ahead of it.
	/// </summary>
	public static bool UsableFrom( Crate crate, Vector3 at )
	{
		if ( crate.Used || !crate.Made.IsValid() || crate.Place.Rotation.Up.z <= 0.607f ) return false;
		var point = crate.Place.Position + crate.Place.Rotation.Forward * M;
		return (at - point).WithZ( 0 ).LengthSquared < M * M && MathF.Abs( at.z - crate.Place.Position.z ) < 0.1f * M;
	}

	/// <summary>Usable_object_facing_dot_prod_min (tweak_table.xtbl, 0.4): how straight at a crate Mason must face (player_process_usable_items, 0xADE265).</summary>
	public static float FacingLeast { get; private set; } = 0.4f;

	/// <summary>
	/// Whether one at a place is near enough to touch a thing (object_item_player_close_enough_to_touch, 0xA90E80): within 1.2 m of it, more by its radius up
	/// to 0.7 m; what is above his feet counts only past 1.9 m. Ours: the radius is half the diagonal of its model's bounds.
	/// </summary>
	public static bool CloseEnough( GameObject thing, Vector3 at )
	{
		float radius = thing.GetComponent<ModelRenderer>( true ) is { Model: { } model } ? MathF.Min( model.Bounds.Size.Length / 2 / M, 0.7f ) : 0;
		var away = (thing.WorldPosition - at) / M;
		float up = away.z > 0 ? MathF.Max( away.z - 1.9f, 0 ) : away.z;
		return away.x * away.x + away.y * away.y + up * up <= (1.2f + radius) * (1.2f + radius);
	}

	/// <summary>Where Mason stands to open it, 0.961 m ahead of it (get_ammo_box_anim_position, 0xA10200).</summary>
	public static Vector3 StandAt( Crate crate ) => crate.Place.Position + crate.Place.Rotation.Forward * 0.961f * M;

	/// <summary>
	/// Opens a crate: it is used, and goes to its state "sitting" (ammobox_opn_idle, the lid up) through its action "custom" (ammobox_opn, the lid going up),
	/// as Mason starts his "open ammo box" (player::open_ammo_box, 0xA8482D: set_state(ANIMATION_STATE_SITTING, ANIMATION_ACTION_CUSTOM, 0)). A crate
	/// that comes again already open is in "sitting" at once.
	/// </summary>
	public static void Use( Crate crate )
	{
		s_used.Add( crate.Key );
		crate.Open = crate.Opening = true;
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		foreach ( var crate in All )
			if ( crate.Open && crate.Lid is { Mixer: { } mixer } )
			{
				if ( mixer.State != "sitting" && mixer.Load( new[] { "sitting" }, new[] { "custom" } ) )
				{
					mixer.Play( "sitting", 0 );
					if ( crate.Opening ) mixer.Do( "custom" );
					crate.Opening = false;
				}
				mixer.Update( Time.Delta );
			}

		foreach ( var crate in All )
			if ( crate.Made.IsValid() ) crate.Place = crate.Made.WorldTransform;

		_since += Time.Delta;
		if ( _since < 0.5f ) return;
		_since = 0;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>().ToList() ) player.GetOrAddComponent<CrateOpener>();
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		if ( world.IsValid() ) Hold( world );
		var there = world.IsValid() ? world.Zones.ToList() : new();
		foreach ( var (name, zone) in _zones.ToList() )
		{
			if ( there.Any( x => x.Name == name && x.Data == zone.Data ) ) continue;
			foreach ( var crate in zone.Crates ?? new() ) crate.Made?.Destroy();
			_zones.Remove( name );
		}
		foreach ( var (name, data) in there )
			if ( !_zones.ContainsKey( name ) )
			{
				_zones[name] = (data, null);
				_ = Begin( name, data );
			}
	}

	/// <summary>How far a crate has to be for it to move, and to be held still again, in metres. Ours: what it stands on is solid only so far (WorldStreamer).</summary>
	const float MovesWithin = 45, HeldPast = 63;

	/// <summary>
	/// Ours. A crate moves only near the viewer, where the world under it is solid, and once something lies under it to stand or land on; farther it is held
	/// where it is. One asleep whose floor is gone is woken: what it lay on went away under it, which doesn't wake it.
	/// </summary>
	void Hold( WorldStreamer world )
	{
		var at = world.Viewer.IsValid() ? world.Viewer.WorldPosition : Scene.Camera.WorldPosition;
		foreach ( var crate in All )
		{
			if ( !crate.Made.IsValid() || crate.Made.GetComponent<Rigidbody>() is not { } body ) continue;
			float away = crate.Place.Position.Distance( at ) / M;
			if ( body.MotionEnabled )
			{
				if ( away > HeldPast ) body.MotionEnabled = false;
				else if ( body.PhysicsBody is { Sleeping: true } asleep && !Under( crate, 0.1f ) ) asleep.Sleeping = false;
			}
			else if ( away < MovesWithin && Under( crate, 100 ) )
				body.MotionEnabled = true;
		}
	}

	/// <summary>
	/// Whether something solid lies within so many metres under a crate: under any of it, as it lies. Ours: a ray from the middle of its
	/// model's bottom missed what one tipped on its side in rubble lay on, and it was woken every frame, and all the rubble it touched with it.
	/// </summary>
	bool Under( Crate crate, float metres )
	{
		var box = crate.Made.GetComponent<Rigidbody>()?.PhysicsBody is { } body && body.IsValid() ? body.GetBounds()
			: (crate.Made.GetComponent<ModelRenderer>( true )?.Model?.Bounds ?? new BBox( Vector3.Zero, Vector3.Zero )).Transform( crate.Made.WorldTransform );
		// Its footprint, a little smaller, from just above its lowest point down
		var foot = new BBox( new Vector3( -box.Size.x * 0.45f, -box.Size.y * 0.45f, 0 ), new Vector3( box.Size.x * 0.45f, box.Size.y * 0.45f, 1 ) );
		var from = box.Center.WithZ( box.Mins.z + 2 );
		return Scene.Trace.Box( foot, from, from + Vector3.Down * (metres * M + 2) ).IgnoreGameObjectHierarchy( crate.Made ).Run().Hit;
	}

	async Task Begin( string name, ZoneData data )
	{
		var kinds = await (s_kinds ??= Kinds());
		var things = await ZoneSpawns.Read( name );
		if ( !_zones.TryGetValue( name, out var zone ) || zone.Data != data ) return;
		var crates = new List<Crate>();
		for ( int n = 0; n < things.Count; n++ )
		{
			var thing = things[n];
			if ( !thing.Kind.Equals( "item", StringComparison.OrdinalIgnoreCase ) || thing.Text( "item_type" )?.Trim().ToLowerInvariant() is not { } item || !kinds.ContainsKey( item ) ) continue;
			var crate = new Crate { Key = $"{name}/{n}", Item = item, Place = thing.Place, Mass = kinds[item] };
			crate.Open = crate.Used;
			crates.Add( crate );
		}
		_zones[name] = (data, crates);
		foreach ( var crate in crates ) await Make( crate );
	}

	/// <summary>The rows of items_3d.xtbl with the flag is_ammo_box, by name in lower case, and their Mass.</summary>
	static async Task<Dictionary<string, float>> Kinds()
	{
		var kinds = new Dictionary<string, float>();
		FacingLeast = await PlayerWeapons.Tweak( "Usable_object_facing_dot_prod_min", 0.4f );
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/tables/items_3d.xtbl" ) is not { } loader || await loader.GetOrCreate() is not string text ) return kinds;
		foreach ( var row in Table.Elements( Table.Rows( text ), "Item" ) )
			if ( Table.Elements( Table.First( row, "Item_Flags" ), "Flag" ).Any( x => x.Trim() == "is_ammo_box" ) )
				kinds[Table.First( row, "Name" ).Trim().ToLowerInvariant()] =
					float.TryParse( Table.First( row, "Mass" ).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float mass ) && mass > 0 ? mass : 1000;
		return kinds;
	}

	/// <summary>
	/// Its model where the zone puts it, with the animations of Guerrilla's set Weap_RM for its lid; shut, it is as its model is made, where Guerrilla starts
	/// an item in "stand". It is a body of its Mass (items_3d.xtbl: 1000 kg, flags collide_as_box and collide_as_mover), so it falls when what it stands on
	/// breaks and can be pushed. Ours: it collides as a box of its model's size, and is held still till something solid lies under it (<see cref="Hold"/>).
	/// </summary>
	async Task Make( Crate crate )
	{
		var path = $"mount://{Edition.Ident}/items/{crate.Item}.vmdl";
		var model = await Model.LoadAsync( path );
		if ( model is null || model.IsError || !_zones.Values.Any( x => x.Crates?.Contains( crate ) ?? false ) ) return;
		var made = new GameObject( true, crate.Item );
		made.WorldTransform = crate.Place;
		var body = made.AddComponent<SkinnedModelRenderer>();
		body.Model = model;
		var box = made.AddComponent<BoxCollider>();
		box.Center = model.Bounds.Center;
		box.Scale = model.Bounds.Size;
		var rigid = made.AddComponent<Rigidbody>();
		rigid.MassOverride = crate.Mass;
		rigid.MotionEnabled = false;
		crate.Made = made;
		crate.Lid = made.AddComponent<MixedAnimation>();
		await crate.Lid.Load( body, path, "weap_rm.default" );
	}
}

/// <summary>
/// Mason opening an ammo crate (player_use_ammo_box, 0xA853D0): on the use key, one he can use, he walks to where he opens it, faces it, puts his weapon
/// away and plays "open ammo box"; the cabinet shows at its "impact end", and he is free again when it ends (player::ammo_box_reset, 0xACD560).
/// </summary>
public sealed class CrateOpener : Component
{
	const float M = 39.37f;

	enum Steps { None, Walk, Open }

	const string Action = "open ammo box";

	GuerrillaPlayer _player;
	GuerrillaCamera _camera;
	AmmoCrates.Crate _crate;
	AnimationMixer.Acting _acting;
	MixedAnimation _mixed;
	string _group;
	Steps _doing;
	float _time, _phase;
	Transform _start;
	bool _shown;

	/// <summary>Whether the use key is his: he is opening one, or could.</summary>
	public bool Uses => _doing != Steps.None || CanAsk && Usable( out float facing ) is not null && !(GetComponent<WeaponPicker>()?.Beats( facing ) ?? false);

	/// <summary>Whether he is opening one.</summary>
	public bool Busy => _doing != Steps.None;

	bool CanAsk => _player.IsValid() && _player.Enabled && !_player.Flying && !_player.Waiting && !_player.Down && _player.State == GuerrillaPlayer.States.Standard
		&& GetComponent<VehicleDriver>() is not { Uses: true } && GetComponent<PlayerWeapons>() is not { Carrying: true };

	/// <summary>
	/// The crate he can use now, if there is one (player_process_usable_items, 0xADDF30): one he can touch and use, that he faces at least FacingLeast
	/// (his forward's dot with the way to it); of those the one he faces most, then the nearest. A weapon lying about he looks at as much takes the key
	/// instead (WeaponPicker). Ours: Guerrilla ranks them all in one list; here a crate's facing is his forward's and a weapon's the camera's.
	/// </summary>
	public AmmoCrates.Crate Usable() => Usable( out _ );

	/// <param name="facing">How much he faces it.</param>
	public AmmoCrates.Crate Usable( out float facing )
	{
		AmmoCrates.Crate best = null;
		float most = -1, least = 0;
		foreach ( var crate in Scene.GetSystem<AmmoCrates>()?.All ?? Enumerable.Empty<AmmoCrates.Crate>() )
		{
			if ( !AmmoCrates.UsableFrom( crate, WorldPosition ) || !AmmoCrates.CloseEnough( crate.Made, WorldPosition ) ) continue;
			var to = crate.Place.Position - WorldPosition;
			float faces = WorldRotation.Forward.Dot( to.Normal ), away = to.LengthSquared;
			if ( faces < AmmoCrates.FacingLeast || faces < most || faces == most && away >= least ) continue;
			(best, most, least) = (crate, faces, away);
		}
		facing = most;
		return best;
	}

	protected override void OnUpdate()
	{
		_player ??= GetComponent<GuerrillaPlayer>();
		if ( !_player.IsValid() ) return;
		if ( _doing != Steps.None && (!_crate.Made.IsValid() || _player.Down || !_player.Enabled) )
		{
			Done();
			return;
		}
		switch ( _doing )
		{
			case Steps.None:
				if ( Input.Pressed( "use" ) && CanAsk && Usable( out float facing ) is { } crate && !(GetComponent<WeaponPicker>()?.Beats( facing ) ?? false) )
				{
					_crate = crate;
					_doing = Steps.Walk;
					_time = 0;
				}
				break;
			case Steps.Walk: Walk(); break;
			case Steps.Open: Open(); break;
		}
	}

	/// <summary>
	/// Walks to where he opens it. Ours: Guerrilla finds him a path and its action takes him the rest of the way (set_action_dest_position); here he walks
	/// straight there for at most 2 seconds and is put on the spot. Meanwhile his animations without a weapon are loaded: Guerrilla hides his weapon
	/// (player::hide_weapon), so nothing of it poses him while he opens it: he is played apart from walking and his weapon, held still.
	/// </summary>
	void Walk()
	{
		_time += Time.Delta;
		var flat = (AmmoCrates.StandAt( _crate ) - WorldPosition).WithZ( 0 );
		if ( _mixed is null && GetComponent<SkinnedModelRenderer>() is { } body )
		{
			_mixed = AddComponent<MixedAnimation>();
			_mixed.Enabled = false;
			_group = "default";
			_ = _mixed.Load( body, $"mount://{Edition.Ident}/characters/{_player.Character}.vmdl", _group );
		}
		var mixer = _mixed?.Mixer;
		// Ours: without the action among the animations without a weapon, those with a rifle, where it is
		if ( mixer is not null && mixer.Set.Action( Action ) is null && _group == "default" )
		{
			_group = "ak";
			_ = UseRifle();
		}
		bool loaded = mixer is not null && mixer.Set.Action( Action ) is not null && mixer.Load( new[] { "stand" }, new[] { Action } );
		if ( (flat.Length > 0.15f * M || !loaded) && _time < 2 )
		{
			_camera ??= GetComponent<GuerrillaCamera>();
			var way = Rotation.FromYaw( -(_camera.IsValid() ? _camera.Heading : 0) ) * flat.Normal;
			_player.Stick = flat.Length > 0.15f * M ? new Vector2( way.x, way.y ) * (flat.Length / M).Clamp( 0.4f, 1 ) : Vector2.Zero;
			return;
		}
		_player.Stick = null;
		WorldPosition += flat;
		// He faces it: the way it faces, turned back
		WorldRotation = Rotation.FromYaw( (-_crate.Place.Rotation.Forward).EulerAngles.yaw );
		if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, true );
		AmmoCrates.Use( _crate );
		if ( loaded )
		{
			_player.Stick = Vector2.Zero;
			foreach ( var mixed in GetComponents<MixedAnimation>( true ) ) mixed.Enabled = mixed == _mixed;
			mixer.Play( "stand", 0 );
			_acting = mixer.Do( Action );
			_phase = -1;
			_start = WorldTransform;
		}
		_shown = false;
		_doing = Steps.Open;
		if ( _acting is null )
		{
			Log.Warning( $"Mason has no \"{Action}\": the cabinet shows at once" );
			Show();
			Done();
		}
	}

	async Task UseRifle()
	{
		var set = await _mixed.Set( _group );
		if ( set is not null && _mixed.IsValid() ) _mixed.Mixer?.Use( set, 0 );
	}

	void Open()
	{
		_player.Stick = Vector2.Zero;
		var mixer = _mixed.Mixer;
		mixer.Update( Time.Delta );
		// Its sounds (the lid, the rummaging), which PersonSounds plays only from his own animations
		float phase = _acting.Time / _acting.Clip.Length;
		// The clip's own movement, which the mount keeps apart from its bones: from where he stands to open it
		WorldPosition = _start.Position + _start.Rotation * _acting.Clip.Movement * phase.Clamp( 0, 1 );
		foreach ( var (at, sound, _) in _acting.Clip.Sounds )
			if ( at > _phase && at <= phase ) _ = GuerrillaSounds.Play( sound, WorldPosition, GameObject, true );
		_phase = phase;
		float impact = _acting.Notes.TimeOf( "impact end" );
		if ( !_shown && _acting.Time >= impact ) Show();
		if ( mixer.IsDoing( _acting ) ) return;
		if ( !_shown ) Show();
		Done();
	}

	void Show()
	{
		_shown = true;
		if ( AmmoCrates.Opened is { } opened ) opened( _player );
		else Log.Info( "ammo crate opened: there is no weapon cabinet yet" );
	}

	void Done()
	{
		if ( _mixed.IsValid() ) _mixed.Destroy();
		_mixed = null;
		foreach ( var mixed in GetComponents<MixedAnimation>( true ) ) mixed.Enabled = true;
		if ( _player.IsValid() ) _player.Stick = null;
		if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, false );
		_doing = Steps.None;
		_crate = null;
		_acting = null;
	}
}
