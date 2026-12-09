namespace RfgMountTest;

/// <summary>
/// The backpack the player wears, as Guerrilla's multi_object_backpack (Re-Mars-tered's addresses) has it: picked up with its fuel full
/// (event_player_picked_up RM 0x9F26A0, reset 0x99A9A0), switched on with the Backpack key once its 300 ms ramp-up is over (control_gameplay_process
/// 0x701100: player_toggle_backpack_activation 0x9F8800 with 300; start_ramp_up 0x97D070, process_ramp_up 0x9F2990, can_activate 0x958850, activate
/// 0x9F2300), switched off with the key again if it lets him (can_deactivate 0x958930, deactivate 0x99AAC0) or when its fuel runs out (process 0x9F3D58).
/// While on, its items_3d MaterialEffect is on what its material_effects block names, with no lifetime and no countdown
/// (start_material_effects 0x999BF0, material_effects_get_parameters(0, -1)): the pack's models (on_backpack), him (on_human, player_start_material_effect
/// 0xA34BB0: his body and head and what he carries but his weapons and packs) and the weapon in his hands, moved to the next as he changes
/// (on_weapon: process 0x9F3FD6, process_equip_item 0x97C8E0). It comes off (stop_material_effects 0x97C810, player_stop_material_effect 0xA11400) as
/// the key starts a ramp-up, as it goes off, and as the pack is dropped. Dying switches it off (event_player_died 0x9F2810); coming back drops it, and a
/// dropped pack goes (event_player_respawned 0x9F2960, event_player_dropped 0x9DF480). A pack whose abilities have stealth fades him in over its
/// stealth_time_ms and out over 0.75 of it (stealth_player 0x958970, unstealth_player 0x958A40), and its effect stays on till he has faded back
/// (process 0x9F2B66); how stealthy he is sets the stealth mask's line (use_time_in_w cleared, 0x999C6B).
/// Its fuel refills while it is off at Jetpack_charge_rate, 0.1 a second, as Guerrilla's single player has it (0x9F3E7C: fuel_regen_per_second is
/// multiplayer's; the Jetpack Recharge upgrade's multiplier isn't in yet, so 1).
/// Ours: an effect taken off is gone at once, so nothing waits a frame for it (mat_fx_succeeded); what the packs do while on, their effects, sounds and
/// camera shakes are still to come (the jetpack pushes with jump, which isn't in yet).
/// </summary>
public sealed class WornBackpack : Component
{
	const float M = 39.37f;

	/// <summary>How long the key's ramp-up is (control_gameplay_process RM 0x70110C: 300 ms).</summary>
	const float RampUp = 0.3f;
	/// <summary>Jetpack_charge_rate (RM 0x167F024: 0.1 a second), how fast fuel comes back in single player.</summary>
	const float ChargeRate = 0.1f;
	/// <summary>How much of stealth_time_ms fading back takes (unstealth_player RM 0x958AE5: 0.75).</summary>
	const float UnstealthShare = 0.75f;

	/// <summary>The pack worn; null for none.</summary>
	public Backpacks.Pack Pack { get; private set; }
	/// <summary>Its fuel, 0 to 1.</summary>
	public float Fuel { get; private set; } = 1;
	/// <summary>Whether it is on.</summary>
	public bool Activated { get; private set; }
	public bool RampingUp => _rampUntil >= 0;
	/// <summary>How stealthy he is, 0 to 1 (human +0xAC0).</summary>
	public float Stealthed { get; private set; }

	GuerrillaPlayer _player;
	/// <summary>Its models on him; and each one's bones, by the wearer's bone it takes or -1, with its parents and where each is from its parent.</summary>
	readonly List<Worn> _worn = new();
	ModelTags _hisTags;
	int _made;

	sealed class Worn
	{
		public GameObject Object;
		public SkinnedModelRenderer Renderer;
		public ModelTags Tags;
		public int[] From, Parents;
		public Transform[] Rest, World;
	}

	/// <summary>Its effect on its models (mat_fx_handle), on him, and on his weapon's (mat_fx_weapon_handle), with that weapon.</summary>
	readonly List<(GameObject On, object Handle)> _onPack = new(), _onWeapon = new();
	(GameObject On, object Handle) _onHim;
	HeldWeapon _weapon;
	/// <summary>Whether its effect was put on as it went on (mat_fx_succeeded).</summary>
	bool _effectsOn;

	float _rampUntil = -1;
	/// <summary>in_stealth, and stealth_timestamp: when it ends, how long it is (timestamp_percent), -1 when unset.</summary>
	bool _inStealth;
	float _stealthEnd = -1, _stealthFor;
	float _restealthAt = -1;
	bool _wasDead;

	protected override void OnStart() => _player = GetComponent<GuerrillaPlayer>();

	/// <summary>He wears one he picked up (event_player_picked_up RM 0x9F26A0): the one he wore goes, this one is reset and put on him (human_wear_prop).</summary>
	public void PickUp( Backpacks.Pack pack )
	{
		_player ??= GetComponent<GuerrillaPlayer>();
		if ( Pack is not null ) Dropped();
		Pack = pack;
		// reset 0x99A9A0
		StopRampUp();
		StopEffects();
		Fuel = 1;
		Activated = false;
		_inStealth = false;
		_stealthEnd = _restealthAt = -1;
		Stealthed = 0;
		_ = Wear( pack, ++_made );
		Log.Info( $"backpack: {pack.Name} picked up" );
	}

	/// <summary>It comes off him and goes (event_player_dropped RM 0x9DF480): switched off, its effect taken off even while he fades back, its models gone.</summary>
	public void Dropped()
	{
		if ( Pack is null ) return;
		if ( Activated ) Deactivate();
		StopRampUp();
		if ( StealthTimer ) StopEffects();
		_inStealth = false;
		_stealthEnd = _restealthAt = -1;
		Stealthed = 0;
		foreach ( var worn in _worn )
			if ( worn.Object.IsValid() ) worn.Object.Destroy();
		_worn.Clear();
		_made++;
		Log.Info( $"backpack: {Pack.Name} dropped" );
		Pack = null;
	}

	protected override void OnUpdate()
	{
		if ( Pack is null || !_player.IsValid() ) return;
		bool dead = _player.Thing is { Dead: true };
		if ( dead && !_wasDead ) Died();
		else if ( !dead && _wasDead ) Respawned();
		_wasDead = dead;
		if ( Pack is null || dead ) return;
		if ( Input.Pressed( "backpack" ) && !_player.Flying ) Toggle();
		Process( Time.Delta );
	}

	/// <summary>He died (event_player_died RM 0x9F2810): it goes off. Ours: the kaboom some packs set off as their wearer dies isn't in yet.</summary>
	void Died()
	{
		if ( Activated ) Deactivate();
		StopRampUp();
	}

	/// <summary>He came back (event_player_respawned RM 0x9F2960): the pack is dropped.</summary>
	void Respawned() => Dropped();

	/// <summary>The key (player_toggle_backpack_activation RM 0x9F8800): on, it goes off if it may; off, its ramp-up starts if it can go on.</summary>
	void Toggle()
	{
		if ( Activated )
		{
			// can_deactivate 0x958930, toggle_activation 0x9F84B0
			if ( Pack.Activatable && Pack.PlayerDeactivatable ) Deactivate();
			return;
		}
		if ( CanActivate() ) StartRampUp();
		else if ( !RampingUp ) Log.Info( $"backpack: {Pack.Name} can't go on ({(Pack.Activatable ? $"fuel {Fuel:0.00}, needs {Math.Max( Pack.LeastFuel, Pack.ActivationCost ):0.00}" : "it has no key")})" );
	}

	/// <summary>can_activate (RM 0x958850): worn, activatable, not ramping up, with the fuel (has_enough_fuel_to_activate 0x9587D0: its activation cost and its minimum), not knocked down.</summary>
	bool CanActivate() => Pack is { Activatable: true } && !RampingUp && Fuel >= Pack.ActivationCost && Fuel >= Pack.LeastFuel && !_player.Down;

	/// <summary>start_ramp_up (RM 0x97D070): its effect comes off (stop_material_effects) and it goes on once the ramp-up is over.</summary>
	void StartRampUp()
	{
		_rampUntil = Time.Now + RampUp;
		StopEffects();
	}

	void StopRampUp() => _rampUntil = -1;

	/// <summary>
	/// activate (RM 0x9F2300): its activation cost taken from its fuel, on; stealth starts (activate_dual_abilities 0x97C410: stealth_player); its effect goes
	/// on (start_material_effects); one without a deactivatable block is off again at once, without its effect taken off.
	/// </summary>
	void Activate()
	{
		if ( Pack.UsesFuel ) Fuel -= Pack.ActivationCost;
		Activated = true;
		StopRampUp();
		if ( Pack.Stealth ) StealthOn();
		StartEffects();
		if ( Pack.Activatable && !Pack.Deactivatable ) Activated = false;
		Log.Info( $"backpack: {Pack.Name} on (fuel {Fuel:0.00})" );
	}

	/// <summary>
	/// deactivate (RM 0x99AAC0): stealth fades back (deactivate_dual_abilities 0x97C5E0: unstealth_player); its effect comes off now, or once he has faded
	/// back while he fades; off.
	/// </summary>
	void Deactivate()
	{
		if ( Pack.Stealth ) StealthOff();
		if ( !StealthTimer ) StopEffects();
		Activated = false;
		Log.Info( $"backpack: {Pack.Name} off (fuel {Fuel:0.00})" );
	}

	/// <summary>Each frame (multi_object_backpack::process RM 0x9F2A70), in its order.</summary>
	void Process( float delta )
	{
		// process_ramp_up 0x9F2990
		if ( RampingUp && Time.Now >= _rampUntil )
		{
			StopRampUp();
			if ( CanActivate() ) Activate();
		}
		// Its effect, if it wasn't put on as it went on (0x9F2AEA)
		if ( Activated && !_effectsOn ) StartEffects();
		Stealth();
		// Its fuel (0x9F3D36), while he is alive: used while on and off when it runs out; back while off, at the jetpack's charge rate in single player
		if ( Pack.UsesFuel )
		{
			if ( Activated )
			{
				Fuel = Math.Max( Fuel - Pack.FuelUse * delta, 0 );
				if ( Fuel <= 0 ) Deactivate();
			}
			else Fuel = Math.Min( Fuel + ChargeRate * delta, 1 );
		}
		WeaponEffect();
	}

	/// <summary>
	/// Stealth while the pack's abilities have it (process RM 0x9F2AFC): stealthed again once restealth_time_ms is over; while fading, by its timer, in
	/// (1 - the share of it left) or back (the share left), and its effect off once faded back; else wholly or not at all.
	/// </summary>
	void Stealth()
	{
		var abilitiesStealth = Activated && Pack.Stealth;
		if ( abilitiesStealth && _restealthAt >= 0 && Time.Now >= _restealthAt )
		{
			_restealthAt = -1;
			StealthOn();
		}
		if ( abilitiesStealth && !StealthTimer && _restealthAt < 0 ) Stealthed = _inStealth ? 1 : 0;
		if ( StealthTimer )
		{
			Stealthed = _inStealth ? 1 - StealthLeft : StealthLeft;
			if ( Time.Now >= _stealthEnd )
			{
				_stealthEnd = -1;
				if ( !_inStealth ) StopEffects();
			}
		}
		if ( _effectsOn || StealthTimer ) ShowStealth();
	}

	bool StealthTimer => _stealthEnd >= 0;

	/// <summary>The share of the stealth timer left (timestamp_percent::percent RM 0x58EA10: 1 unset).</summary>
	float StealthLeft => !StealthTimer || _stealthFor <= 0 ? 1 : ((_stealthEnd - Time.Now) / _stealthFor).Clamp( 0, 1 );

	/// <summary>timestamp_percent::set (RM 0x58E9B0): over a time, with a share of it left.</summary>
	void SetStealthTimer( float seconds, float left = 1 )
	{
		_stealthFor = seconds;
		_stealthEnd = Time.Now + seconds * left;
	}

	/// <summary>stealth_player (RM 0x958970): in stealth, fading in over stealth_time_ms from where a fade back had got to.</summary>
	void StealthOn()
	{
		if ( _inStealth ) return;
		_inStealth = true;
		SetStealthTimer( Pack.StealthTime, StealthTimer ? 1 - StealthLeft : 1 );
	}

	/// <summary>unstealth_player (RM 0x958A40): stealthed again in restealth_time_ms if the pack's abilities still have it; fading back over 0.75 of stealth_time_ms.</summary>
	void StealthOff()
	{
		_restealthAt = Time.Now + Pack.RestealthTime;
		if ( !_inStealth ) return;
		_inStealth = false;
		SetStealthTimer( Pack.StealthTime * UnstealthShare, StealthTimer ? 1 - StealthLeft : 1 );
	}

	/// <summary>How stealthy he is, on what has the effect: his line, in his body's box (set_stealth_plus_child_items RM 0xA54760, human::update_render 0xA9BEDB).</summary>
	void ShowStealth()
	{
		if ( GetComponent<SkinnedModelRenderer>() is not { } body ) return;
		var box = body.Bounds;
		if ( _onHim.On.IsValid() ) MaterialEffects.Stealth( _onHim.On, Stealthed, box );
		foreach ( var (on, _) in _onPack ) MaterialEffects.Stealth( on, Stealthed, box );
		foreach ( var (on, _) in _onWeapon ) MaterialEffects.Stealth( on, Stealthed, box );
	}

	/// <summary>
	/// start_material_effects (RM 0x999BF0): its item's MaterialEffect with (0, -1) on its models and him, as its material_effects block says; the weapon's
	/// follows each frame (<see cref="WeaponEffect"/>).
	/// </summary>
	void StartEffects()
	{
		_effectsOn = false;
		if ( Pack.Effect is null )
		{
			_effectsOn = true;
			return;
		}
		StopEffects();
		if ( Pack.OnBackpack && _worn.Count == 0 ) return;
		if ( Pack.OnBackpack )
			foreach ( var worn in _worn )
				if ( worn.Object.IsValid() && _onPack.Count < 16 && MaterialEffects.Apply( worn.Object, Pack.Effect ) is { } handle ) _onPack.Add( (worn.Object, handle) );
		if ( Pack.OnHuman && MaterialEffects.Apply( GameObject, Pack.Effect ) is { } him ) _onHim = (GameObject, him);
		_effectsOn = true;
		WeaponEffect();
	}

	/// <summary>
	/// On, its effect is on the weapon in his hands and what hangs on it, and moves to the next one he takes (process RM 0x9F3FD6, process_equip_item
	/// 0x97C8E0: weapon_stop_material_effect, weapon_start_material_effect 0xBDD9C0). Ours: also on a part of it made after it was put on.
	/// </summary>
	void WeaponEffect()
	{
		if ( !Activated || !_effectsOn || Pack.Effect is null || !Pack.OnWeapon ) return;
		var weapon = GetComponent<PlayerWeapons>()?.Current?.Model;
		if ( weapon != _weapon )
		{
			StopWeaponEffect();
			_weapon = weapon;
		}
		if ( weapon is null ) return;
		foreach ( var part in weapon.Objects )
			if ( !_onWeapon.Any( x => x.On == part ) && MaterialEffects.Apply( part, Pack.Effect ) is { } handle ) _onWeapon.Add( (part, handle) );
	}

	void StopWeaponEffect()
	{
		foreach ( var (on, handle) in _onWeapon ) MaterialEffects.Remove( on, handle );
		_onWeapon.Clear();
		_weapon = null;
	}

	/// <summary>
	/// stop_material_effects (RM 0x97C810): he isn't stealthed any more (set_stealth_plus_child_items 0); its effect comes off him (player_stop_material_effect),
	/// its models and his weapon.
	/// </summary>
	void StopEffects()
	{
		Stealthed = 0;
		if ( _onHim.On.IsValid() )
		{
			MaterialEffects.Stealth( _onHim.On, null, default );
			MaterialEffects.Remove( _onHim.On, _onHim.Handle );
		}
		_onHim = default;
		foreach ( var (on, handle) in _onPack ) MaterialEffects.Remove( on, handle );
		_onPack.Clear();
		StopWeaponEffect();
		_effectsOn = false;
	}

	/// <summary>Its models on him: a character model and what comes with it follow his bones; another hangs on his place by its own tag.</summary>
	async Task Wear( Backpacks.Pack pack, int made )
	{
		_hisTags ??= await ModelTags.Load( $"mount://{Edition.Ident}/characters/{_player.Character}.vmdl" );
		foreach ( var item in pack.With.Prepend( pack.Item ) )
		{
			var path = $"mount://{Edition.Ident}/items/{item}.vmdl";
			var model = await Model.LoadAsync( path );
			var tags = await ModelTags.Load( path );
			if ( !this.IsValid() || made != _made ) return;
			if ( model is null || model.IsError )
			{
				Log.Warning( $"backpack: {path} isn't in the mount" );
				continue;
			}
			var worn = new Worn { Object = new GameObject( GameObject, true, item ), Tags = tags };
			// A thing of its own: an effect on him isn't on it (player_start_material_effect RM 0xA34C86)
			worn.Object.Tags.Add( MaterialEffects.Apart );
			worn.Object.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			worn.Renderer = worn.Object.AddComponent<SkinnedModelRenderer>();
			worn.Renderer.Model = model;
			worn.Renderer.UseAnimGraph = false;
			var bones = model.Bones.AllBones;
			var his = BonesOf( GetComponent<SkinnedModelRenderer>()?.Model );
			worn.From = bones.Select( x => his.GetValueOrDefault( x.Name, -1 ) ).ToArray();
			worn.Parents = bones.Select( x => x.Parent?.Index ?? -1 ).ToArray();
			worn.Rest = bones.Select( x => x.LocalTransform ).ToArray();
			worn.World = new Transform[worn.Rest.Length];
			_worn.Add( worn );
		}
		// Switched on before its models were there
		if ( Activated && Pack == pack ) StartEffects();
	}

	/// <summary>Puts its models where they are on him, after his animations.</summary>
	public void Pose()
	{
		if ( _worn.Count == 0 || GetComponent<SkinnedModelRenderer>() is not { } body || body.SceneModel is not { } his || !his.IsValid() ) return;
		var place = Hung( body );
		foreach ( var worn in _worn )
		{
			if ( !worn.Renderer.IsValid() || worn.Renderer.SceneModel is not { } model || !model.IsValid() ) continue;
			bool follows = Pack.Follows && worn.From.Any( x => x >= 0 );
			var at = follows ? body.WorldTransform : place;
			worn.Object.WorldTransform = at;
			model.Transform = at;
			for ( int b = 0; b < worn.Rest.Length; b++ )
			{
				worn.World[b] = follows && worn.From[b] >= 0 && worn.From[b] < body.Model.BoneCount ? his.GetBoneWorldTransform( worn.From[b] )
					: (worn.Parents[b] < 0 ? at : worn.World[worn.Parents[b]]).ToWorld( worn.Rest[b] );
				model.SetBoneWorldTransform( b, worn.World[b] );
			}
		}
	}

	/// <summary>A model's bones by their names, whatever their case: the rigs don't agree on it.</summary>
	static Dictionary<string, int> BonesOf( Model model )
	{
		var bones = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		if ( model is not null )
			foreach ( var bone in model.Bones.AllBones ) bones.TryAdd( bone.Name, bone.Index );
		return bones;
	}

	/// <summary>Where a pack that doesn't follow his bones is: his place (a tag of his, else a bone) with its own tag on it; on his body if he has neither.</summary>
	Transform Hung( SkinnedModelRenderer body )
	{
		var on = body.WorldTransform;
		if ( Pack.Place.Length > 0 )
		{
			if ( GetComponent<MixedAnimation>() is { } mixed && mixed.Find( _hisTags, Pack.Place, out var tag ) ) on = tag;
			else if ( BonesOf( body.Model ).TryGetValue( Pack.Place, out int bone ) && body.SceneModel is { } his ) on = his.GetBoneWorldTransform( bone );
		}
		// A mesh that doesn't bend has its tags by their names' hashes only (TagsLoader)
		var own = _worn.FirstOrDefault()?.Tags;
		return own is not null && Pack.Tag.Length > 0 && (own.Find( Pack.Tag, out _, out var by ) || own.Find( GeoMod.Formats.Bytes.Hash( Pack.Tag ).ToString( "x8" ), out _, out by ))
			? on.ToWorld( by.ToLocal( global::Transform.Zero ) ) : on;
	}
}
