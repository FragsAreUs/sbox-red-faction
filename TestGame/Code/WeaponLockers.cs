using System.Globalization;
using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's safehouse weapon lockers. Each is an object_action_node whose type has the flag weapon_cabinet (action_node_types.xtbl's "Player Open
/// Weapon Cabinet"; object_action_node::is_weapon_cabinet_action_node RM 0xA15720 reads it), on its parent, the item weapon_locker: a character
/// mesh whose animation set Weap_RM moves its doors. The campaign's zones have seven, one in every safehouse but one. Mason uses one with the use key
/// (<see cref="LockerOpener"/>), and the weapon cabinet shows as the locker's (hud_ui_weapon_cabinet_show(false)).
/// Not here yet: the ground marker at his place (the type's ground_marker_highlight: gp_marker_target_a, object_action_node::start_hotspot_effect
/// RM 0xA8D3C0), and a safehouse not yet the guerrillas' keeping its locker shut.
/// </summary>
public sealed class WeaponLockers : GameObjectSystem<WeaponLockers>
{
	/// <summary>A locker a zone places.</summary>
	public sealed class Locker
	{
		public NodeType Type;
		/// <summary>Its item (items_3d.xtbl), null if the node has none for its parent.</summary>
		public string Item;
		public Transform Place;
		/// <summary>Where Mason stands to use it, and which way he faces there (<see cref="StandOf"/>).</summary>
		public Vector3 Stand;
		public Rotation Facing;
		public GameObject Made;
		public MixedAnimation Doors;
		/// <summary>What its doors do next: the state they go to and the action that takes them there; null for nothing new.</summary>
		public (string State, string Action)? Next;
		/// <summary>Its zone has gone.</summary>
		public bool Gone;
	}

	/// <summary>
	/// What a node type of Guerrilla's gives a locker (action_node_types.xtbl, its first anim_state_entry): the state Mason is in at it, how long he stays
	/// before the node is done (min_time to max_time, seconds), his clips going in and out (entry_anim, exit_anim) and where he stands from its target
	/// (object_interaction_info: anim_offset in the target's frame, Guerrilla's metres; anim_heading, degrees).
	/// </summary>
	public sealed record NodeType( string Name, string State, float MinTime, float MaxTime, string Entry, string Exit, System.Numerics.Vector3 Offset, float Heading );

	/// <summary>The locker's own actions (weap_rm.xtbl): its doors opening into the state "open", and closing into "closed".</summary>
	public const string Opening = "open weapon locker", Closing = "close weapon locker";

	static Task<Dictionary<string, NodeType>> s_types;

	readonly Dictionary<string, (ZoneData Data, List<Locker> Lockers)> _zones = new();
	float _since;

	public WeaponLockers( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 7, Update, "Guerrilla's weapon lockers" );
	}

	/// <summary>The lockers there are now.</summary>
	public IEnumerable<Locker> All
	{
		get
		{
			foreach ( var zone in _zones.Values )
				foreach ( var locker in zone.Lockers ?? new() ) yield return locker;
		}
	}

	/// <summary>
	/// Its doors open as Mason comes to it (object_action_node::enter_node, RM 0xAB9F87-0xAB9FA9: set_state(0xFA, the state "open"), then play_action(0x345,
	/// "open weapon locker") on the node's parent's character instance, item+0xBC) and close as he goes (exit_node, 0xA8D2DD-0xA8D2FF: "closed", 0x346).
	/// </summary>
	public static void Doors( Locker locker, bool open ) => locker.Next = open ? ("open", Opening) : ("closed", Closing);

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		foreach ( var locker in All )
			if ( locker.Doors is { Mixer: { } mixer } )
			{
				if ( locker.Next is { } next && mixer.Load( new[] { next.State }, new[] { next.Action } ) )
				{
					mixer.Play( next.State, 0 );
					mixer.Do( next.Action );
					locker.Next = null;
				}
				if ( mixer.IsPlaying ) mixer.Update( Time.Delta );
			}

		_since += Time.Delta;
		if ( _since < 0.5f ) return;
		_since = 0;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>().ToList() ) player.GetOrAddComponent<LockerOpener>();
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var there = world.IsValid() ? world.Zones.ToList() : new();
		foreach ( var (name, zone) in _zones.ToList() )
		{
			if ( there.Any( x => x.Name == name && x.Data == zone.Data ) ) continue;
			foreach ( var locker in zone.Lockers ?? new() )
			{
				locker.Gone = true;
				locker.Made?.Destroy();
			}
			_zones.Remove( name );
		}
		foreach ( var (name, data) in there )
			if ( !_zones.ContainsKey( name ) )
			{
				_zones[name] = (data, null);
				_ = Begin( name, data );
			}
	}

	async Task Begin( string name, ZoneData data )
	{
		var types = await (s_types ??= Types());
		var things = await ZoneSpawns.Read( name );
		if ( !_zones.TryGetValue( name, out var zone ) || zone.Data != data ) return;
		var lockers = new List<Locker>();
		foreach ( var node in things )
		{
			if ( node.Kind != "object_action_node" || !types.TryGetValue( node.Text( "animation_type" )?.Trim() ?? "", out var type ) ) continue;
			// snap_to_target Parent: Mason is put by the node's parent, the locker; by the node itself if it has none in the zone
			var parent = node.Parent == uint.MaxValue ? null : things.FirstOrDefault( x => x.Handle == node.Parent );
			var target = parent ?? node;
			if ( StandOf( target, type ) is not var (stand, facing) ) continue;
			lockers.Add( new Locker
			{
				Type = type,
				Item = parent?.Kind == "item" ? parent.Text( "item_type" )?.Trim().ToLowerInvariant() : null,
				Place = target.Place,
				Stand = stand,
				Facing = facing,
			} );
		}
		_zones[name] = (data, lockers);
		foreach ( var locker in lockers ) await Make( locker );
	}

	/// <summary>
	/// Where Mason stands at a node's target and which way he faces (object_action_node::get_entry_point_int RM 0xA8CC70, get_entry_rotation 0xA8CDD0): the
	/// target's place (its "op": the place, then its turn's rows right, up, forward) plus the type's offset in that frame, facing the target's forward
	/// turned by its heading (Volition's yaw: 90 degrees takes forward to right). Null without a place.
	/// </summary>
	static (Vector3 Stand, Rotation Facing)? StandOf( ZoneSpawns.Thing target, NodeType type )
	{
		if ( target.Text( "op" ) is not { Length: 96 } op ) return null;
		var bytes = Convert.FromHexString( op );
		System.Numerics.Vector3 V( int n ) => new( BitConverter.ToSingle( bytes, n * 12 ), BitConverter.ToSingle( bytes, n * 12 + 4 ), BitConverter.ToSingle( bytes, n * 12 + 8 ) );
		var (place, right, up, forward) = (V( 0 ), V( 1 ), V( 2 ), V( 3 ));
		var stand = place + right * type.Offset.X + up * type.Offset.Y + forward * type.Offset.Z;
		float heading = type.Heading * MathF.PI / 180;
		var way = GeoMod.Units.Direction( forward * MathF.Cos( heading ) + right * MathF.Sin( heading ) ).WithZ( 0 );
		if ( way.LengthSquared < 0.0001f ) return null;
		return (GeoMod.Units.Point( stand ), Rotation.LookAt( way.Normal ));
	}

	/// <summary>The node types with the flag weapon_cabinet (action_node_types.xtbl's Ambient_Behaviors), by name.</summary>
	static async Task<Dictionary<string, NodeType>> Types()
	{
		var types = new Dictionary<string, NodeType>( StringComparer.OrdinalIgnoreCase );
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/tables/action_node_types.xtbl" ) is not { } loader || await loader.GetOrCreate() is not string text ) return types;
		static float Number( string text, float otherwise = 0 ) =>
			float.TryParse( text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : otherwise;
		foreach ( var row in Table.Elements( Table.Rows( text ), "Ambient_Behaviors" ) )
		{
			if ( !Table.Elements( Table.First( row, "node_flags" ), "Flag" ).Any( x => x.Trim() == "weapon_cabinet" ) ) continue;
			var entry = Table.First( Table.First( row, "anim_state_list" ), "anim_state_entry" );
			var interaction = Table.First( entry, "object_interaction_info" );
			var offset = Table.First( interaction, "anim_offset" );
			var name = Table.First( row, "Name" ).Trim();
			types[name] = new NodeType( name, Table.First( entry, "anim_state" ).Trim(), Number( Table.First( entry, "min_time" ) ), Number( Table.First( entry, "max_time" ) ),
				Table.First( entry, "entry_anim" ).Trim(), Table.First( entry, "exit_anim" ).Trim(),
				new( Number( Table.First( offset, "X" ) ), Number( Table.First( offset, "Y" ) ), Number( Table.First( offset, "Z" ) ) ), Number( Table.First( interaction, "anim_heading" ) ) );
		}
		return types;
	}

	/// <summary>
	/// Its model where the zone puts it, with Weap_RM's animations for its doors. Ours: it is held in place by a box of its size (its flags collide_as_box
	/// and ignore_physics); shut, it is as its model is made (Guerrilla starts an item in "stand", Weap_RM's remote charge's clip: none of the locker's bones).
	/// </summary>
	async Task Make( Locker locker )
	{
		if ( locker.Item is null ) return;
		var path = $"mount://{Edition.Ident}/items/{locker.Item}.vmdl";
		var model = await Model.LoadAsync( path );
		if ( model is null || model.IsError )
		{
			Log.Warning( $"weapon locker: no model {path}" );
			return;
		}
		if ( locker.Gone ) return;
		var made = new GameObject( true, locker.Item );
		made.WorldTransform = locker.Place;
		var body = made.AddComponent<SkinnedModelRenderer>();
		body.Model = model;
		var box = made.AddComponent<BoxCollider>();
		box.Center = model.Bounds.Center;
		box.Scale = model.Bounds.Size;
		locker.Made = made;
		locker.Doors = made.AddComponent<MixedAnimation>();
		await locker.Doors.Load( body, path, "weap_rm.default" );
	}
}

/// <summary>
/// Mason at a weapon locker. The use key takes one (player_is_near_action_node, RM 0xAC1DF0) when he is within 1 m of where he stands to use it and
/// faces the way he would there at least Usable_object_facing_dot_prod_min (his forward's dot with that way); of several the one he faces most; its
/// prompt is the hand (use icon 1, 0xAC2048). Guerrilla's facing is his body's, not the camera's: he can use it with the camera on his face. Using it
/// (player_use_action_node 0xABE5D0, player::do_frame_action_node 0xAC2300) puts him there, his weapon away (the type's hide_player_weapon; while it
/// is away it neither shows nor turns him), plays the locker's sound (HUD_SAFE_CABINET_OPEN, 0xABE6FB) and its entry clip ("ambient open locker") as the locker's doors open; once its time is up (1 to
/// 2 s) and the clip is over, the weapon cabinet shows as the locker's (0xAC25AA: hud_ui_weapon_cabinet_show(false)). When the cabinet closes he plays
/// its exit clip ("ambient close locker") as the doors close, and is free again when it ends.
/// Ours: Guerrilla ranks lockers, crates and weapons lying about in one list; here an ammo crate or a weapon he could use takes the key first.
/// </summary>
public sealed class LockerOpener : Component
{
	enum Steps { None, Load, Open, Cabinet, Close }

	GuerrillaPlayer _player;
	WeaponLockers.Locker _locker;
	MixedAnimation _mixed;
	AnimationMixer.Acting _acting;
	Steps _doing;
	float _time, _until, _phase;
	Transform _start;
	bool _told;

	/// <summary>Whether he is at a locker.</summary>
	public bool Busy => _doing != Steps.None;

	/// <summary>Whether the use key is his: he is at a locker, or could use one.</summary>
	public bool Uses => Busy || Prompted;

	/// <summary>Whether the HUD shows the use prompt for a locker.</summary>
	public bool Prompted => !Busy && CanAsk && Free && Usable( out _ ) is not null;

	bool CanAsk => _player.IsValid() && _player.Enabled && !_player.Flying && !_player.Waiting && !_player.Down && _player.State == GuerrillaPlayer.States.Standard
		&& GetComponent<VehicleDriver>() is not { Uses: true } && GetComponent<PlayerWeapons>() is not { Carrying: true } && GetComponent<CrateOpener>() is not { Busy: true };

	/// <summary>No ammo crate or weapon lying about takes the use key.</summary>
	bool Free => GetComponent<CrateOpener>() is not { Uses: true } && GetComponent<WeaponPicker>() is not { Uses: true };

	/// <summary>The locker he can use now, if there is one (see the class), and how much he faces the way he would there.</summary>
	public WeaponLockers.Locker Usable( out float facing )
	{
		WeaponLockers.Locker best = null;
		float most = AmmoCrates.FacingLeast;
		const float M = 39.37f;
		foreach ( var locker in Scene.GetSystem<WeaponLockers>()?.All ?? Enumerable.Empty<WeaponLockers.Locker>() )
		{
			if ( (locker.Stand - WorldPosition).LengthSquared >= M * M ) continue;
			float faces = WorldRotation.Forward.Dot( locker.Facing.Forward );
			if ( faces <= most ) continue;
			(best, most) = (locker, faces);
		}
		facing = most;
		return best;
	}

	protected override void OnUpdate()
	{
		_player ??= GetComponent<GuerrillaPlayer>();
		if ( !_player.IsValid() ) return;
		if ( _doing != Steps.None && (_locker.Gone || _player.Down || !_player.Enabled) )
		{
			Done();
			return;
		}
		switch ( _doing )
		{
			case Steps.None:
				if ( Input.Pressed( "use" ) && CanAsk && Free && Usable( out _ ) is { } locker ) Start( locker );
				break;
			case Steps.Load: Load(); break;
			case Steps.Open: Open(); break;
			case Steps.Cabinet: Cabinet(); break;
			case Steps.Close: Close(); break;
		}
	}

	/// <summary>Puts him at it, facing the way it says, his weapon away, its doors opening; his animations without a weapon are loaded.</summary>
	void Start( WeaponLockers.Locker locker )
	{
		_locker = locker;
		WorldPosition = locker.Stand;
		WorldRotation = locker.Facing;
		_player.Stick = Vector2.Zero;
		if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, true );
		WeaponLockers.Doors( locker, true );
		// The locker's sound, as he uses it (player_use_action_node 0xABE6FB, for a node with weapon_cabinet: game_audio.xtbl's Weapon_cabinet_open)
		_ = GuerrillaSounds.Play( "HUD_SAFE_CABINET_OPEN", null );
		if ( GetComponent<SkinnedModelRenderer>() is { } body )
		{
			_mixed = AddComponent<MixedAnimation>();
			_mixed.Enabled = false;
			_ = _mixed.Load( body, $"mount://{Edition.Ident}/characters/{_player.Character}.vmdl", "default" );
		}
		_time = 0;
		_until = Game.Random.Float( locker.Type.MinTime, MathF.Max( locker.Type.MinTime, locker.Type.MaxTime ) );
		_acting = null;
		_doing = Steps.Load;
	}

	/// <summary>Waits for his clips (at most 2 s), then plays the way in. Without it the node's time alone runs.</summary>
	void Load()
	{
		_player.Stick = Vector2.Zero;
		_time += Time.Delta;
		var mixer = _mixed?.Mixer;
		var type = _locker.Type;
		bool has = mixer is not null && mixer.Set.Action( type.Entry ) is not null;
		if ( has && mixer.Load( new[] { type.State }, new[] { type.Entry, type.Exit } ) )
		{
			foreach ( var mixed in GetComponents<MixedAnimation>( true ) ) mixed.Enabled = mixed == _mixed;
			mixer.Play( type.State, 0 );
			Act( type.Entry );
			_doing = Steps.Open;
			return;
		}
		if ( mixer is not null && !has || _time >= 2 )
		{
			if ( !_told ) Log.Warning( $"Mason has no \"{type.Entry}\": the weapon locker opens without it" );
			_told = true;
			_doing = Steps.Open;
		}
	}

	void Act( string action )
	{
		_acting = _mixed.Mixer.Do( action );
		_phase = -1;
		_start = WorldTransform;
	}

	/// <summary>
	/// Plays his clip on (and its sounds, which PersonSounds plays only from his own animations; and its movement, which the mount keeps apart from
	/// its bones). Whether it still plays.
	/// </summary>
	bool Step()
	{
		_player.Stick = Vector2.Zero;
		if ( _acting is null || _mixed?.Mixer is not { } mixer ) return false;
		mixer.Update( Time.Delta );
		float phase = _acting.Time / _acting.Clip.Length;
		WorldPosition = _start.Position + _start.Rotation * _acting.Clip.Movement * phase.Clamp( 0, 1 );
		foreach ( var (at, sound, _) in _acting.Clip.Sounds )
			if ( at > _phase && at <= phase ) _ = GuerrillaSounds.Play( sound, WorldPosition, GameObject, true );
		_phase = phase;
		return mixer.IsDoing( _acting );
	}

	/// <summary>
	/// The way in; then, its time up and the clip over (human::completed_action_node, RM 0xA07400, and not doing_action), the cabinet as the locker's.
	/// Nothing in its list keeps it shut: then he goes out again at once.
	/// </summary>
	void Open()
	{
		_time += Time.Delta;
		if ( Step() || _time < _until ) return;
		Scene.GetSystem<WeaponCabinet>()?.Show( _player, false );
		_doing = Steps.Cabinet;
	}

	/// <summary>While the cabinet is open he stays; when it shuts, the way out and the doors closing.</summary>
	void Cabinet()
	{
		_player.Stick = Vector2.Zero;
		if ( Scene.GetSystem<WeaponCabinet>() is { Open: true } ) return;
		WeaponLockers.Doors( _locker, false );
		_acting = null;
		if ( _mixed?.Mixer is { } mixer && mixer.Set.Action( _locker.Type.Exit ) is not null ) Act( _locker.Type.Exit );
		_doing = Steps.Close;
	}

	void Close()
	{
		if ( Step() ) return;
		Done();
	}

	/// <summary>All given back: his animations, his weapon, his stick.</summary>
	void Done()
	{
		if ( _mixed.IsValid() ) _mixed.Destroy();
		_mixed = null;
		foreach ( var mixed in GetComponents<MixedAnimation>( true ) ) mixed.Enabled = true;
		if ( _player.IsValid() ) _player.Stick = null;
		if ( GetComponent<PlayerWeapons>() is { } weapons ) weapons.PutAway( this, false );
		_doing = Steps.None;
		_locker = null;
		_acting = null;
	}
}
