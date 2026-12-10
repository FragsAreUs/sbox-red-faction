using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Something a weapon hit: a shot, a blow or what it threw.</summary>
/// <param name="Blow">The blow, if it was one.</param>
/// <param name="Way">The way it came.</param>
/// <param name="Shape">What shape of it, as the world's buildings have no object.</param>
/// <param name="Second">Whether it is a blow's second part, that reaches ahead of the weapon.</param>
/// <param name="Times">How much of its damage it does.</param>
/// <param name="From">Where it was fired from, for its damage by the distance; unknown, it does the most.</param>
/// <param name="By">Who fired or swung it, or what it was fired from (a vehicle, a turret): the killer of whom it kills.</param>
public sealed record WeaponHit( WeaponData Weapon, WeaponData.Blow Blow, Vector3 Place, Vector3 Normal, Vector3 Way, GameObject Object, PhysicsShape Shape, bool Second = false, float Times = 1, Vector3? From = null, GameObject By = null );

/// <summary>
/// The player's weapons: what is in the hand and in the slots, how they come to hand and are reloaded, and how the body is held for them, by Guerrilla's
/// rules. Firing, throwing and blows are in PlayerWeapons.Use.cs.
/// </summary>
public sealed partial class PlayerWeapons : Component
{
	const float M = GuerrillaPlayer.M;

	/// <summary>One of the weapons carried.</summary>
	public sealed class Slot
	{
		public WeaponData Data { get; init; }
		public HeldWeapon Model { get; init; }
		public int Magazine { get; set; }
		public int Reserve { get; set; }
		public bool Endless => Data.IsMelee || Data.Magazine <= 0;
		public int Total => Magazine + Reserve;
	}

	/// <summary>What a walk starts with: this game's choice, for testing.</summary>
	static readonly string[] s_first = { "sledgehammer", "m16", "edf_pistol", "charge_placer" };

	/// <summary>How many he carries.</summary>
	public const int Most = 4;

	public List<Slot> Slots { get; } = new();
	public Slot Current { get; private set; }
	public WeaponSpread Spread { get; } = new();
	public WeaponStance Stance { get; private set; }
	public bool Reloading => _reload is not null;
	public bool Equipping => _pending || _equip is not null;
	public bool Striking => _blow is not null;
	public bool Throwing => _throw is not null;
	/// <summary>Whether he is ready to fire: he is for a while after a shot.</summary>
	public bool Ready => _ready > 0;
	/// <summary>Whether the hands are free for looking along the weapon: not while it is put away.</summary>
	public bool MayAim => !Away && Current is { Data.MayAim: true } && !Reloading && !Striking && !Equipping && !Throwing;
	/// <summary>How much faster or slower the weapon makes him.</summary>
	public float SpeedTimes => Current?.Data.SpeedTimes ?? 1;

	GuerrillaPlayer _player;
	GuerrillaCamera _camera;
	MixedAnimation _mixed;
	ModelTags _tags;
	Func<string, int> _bone;
	AnimationMixer.Acting _equip, _reload, _throw, _shuffle, _swing;
	AnimationSet _set;
	float _ready, _aim, _empty, _leftHand = 1, _rightHand = 1, _turning, _bodyTurned, _turnedCamera, _lastHeading;
	bool _pending, _used, _loaded, _gave, _wasAiming, _wasStandard = true, _atOnce;

	/// <param name="tags">The places on the character's model.</param>
	/// <param name="bone">A bone's place in the model by its name.</param>
	public void Begin( GuerrillaPlayer player, GuerrillaCamera camera, MixedAnimation mixed, ModelTags tags, Func<string, int> bone, int[] parents )
	{
		(_player, _camera, _mixed, _tags, _bone) = (player, camera, mixed, tags, bone);
		_mixed.Mixer.Passed = Mark;
		_mixed.Bend = new SpineBend( bone, parents );
		_mixed.Posed = Hold;
		_ = Give( s_first );
	}

	protected override void OnDestroy()
	{
		foreach ( var slot in Slots ) slot.Model.Destroy();
		StopLoop();
	}

	/// <summary>Gives him weapons by their names; the first of them comes to hand if he has none.</summary>
	/// <param name="limit">Whether he carries no more than he can.</param>
	public async Task Give( IEnumerable<string> names, bool limit = true )
	{
		if ( await WeaponData.Load() is not { } list || !this.IsValid() ) return;
		foreach ( var name in names )
		{
			if ( !list.Weapons.TryGetValue( name, out var data ) )
			{
				Log.Warning( $"there is no weapon {name}; like it: {string.Join( ", ", list.Weapons.Keys.Where( x => x.Contains( name ) ) )}" );
				continue;
			}
			if ( Slots.FirstOrDefault( x => x.Data.Name == name ) is not { } slot )
			{
				// He carries four: the new one is for the one in the hand, and the hammer stays
				if ( limit && Slots.Count >= Most ) Drop( Current is { Data.IsMelee: false } ? Current : Slots.Last( x => x.Data.Class != "melee_sledgehammer" ) );
				slot = new Slot { Data = data, Model = new HeldWeapon( GameObject, data ) };
				Slots.Add( slot );
			}
			slot.Magazine = data.Magazine;
			slot.Reserve = Math.Min( data.Reserve, data.Magazine * Math.Max( 0, data.Magazines - 1 ) );
		}
		HammerLast();
		if ( Current is null && Slots.Count > 0 ) Equip( Slots[0] );
	}

	/// <summary>
	/// The sledgehammer is in the fourth slot, after the three others (Guerrilla's inventory: slot 3 is the hammer's, which the weapon cabinet never
	/// fills, process_input 0x85A300), so the weapon select shows it at the bottom and key 4 takes it.
	/// </summary>
	void HammerLast()
	{
		int at = Slots.FindIndex( x => x.Data.Class == "melee_sledgehammer" );
		if ( at < 0 || at == Slots.Count - 1 ) return;
		var hammer = Slots[at];
		Slots.RemoveAt( at );
		Slots.Add( hammer );
	}

	/// <summary>
	/// The slot in one of the four places of his inventory (0 to 3, the weapon select's left, top, right and bottom: ovl_inventory::process
	/// 0x8DDE92), or null when it is empty. The fourth is always the sledgehammer's, empty or not, and the others fill the first three in order
	/// (Guerrilla's slot 3, process_input 0x85A300): throwing one away leaves its place empty instead of moving the hammer.
	/// </summary>
	public Slot InPlace( int place )
	{
		var hammer = Slots.FirstOrDefault( x => x.Data.Class == "melee_sledgehammer" );
		var others = Slots.Where( x => x != hammer ).ToList();
		if ( place == 3 && hammer is not null ) return hammer;
		return place >= 0 && place < others.Count ? others[place] : null;
	}

	/// <summary>Which of the four places a slot is in (InPlace), or -1.</summary>
	public int PlaceOf( Slot slot )
	{
		for ( int place = 0; place < 4; place++ )
			if ( slot is not null && InPlace( place ) == slot ) return place;
		return -1;
	}

	/// <summary>Gives him one and takes it in the hand.</summary>
	public async Task Take( string name )
	{
		await Give( new[] { name } );
		if ( this.IsValid() && Slots.FirstOrDefault( x => x.Data.Name == name ) is { } slot ) Equip( slot );
	}

	/// <summary>
	/// Whether he has them away: while anything puts them away (a vehicle, a crate or locker he opens, being down or dead), each for itself, so one
	/// that ends (a crate given up as he is knocked down) doesn't bring them back while another still holds them. Ours.
	/// </summary>
	public bool Away => _awayFor.Count > 0;
	readonly HashSet<object> _awayFor = new();

	/// <summary>Puts them away for something, or stops doing so for it (Away).</summary>
	public void PutAway( object by, bool away )
	{
		if ( !away )
		{
			_awayFor.Remove( by );
			return;
		}
		if ( _awayFor.Count == 0 )
		{
			LetGo();
			EndReload( false );
			StopLoop();
			foreach ( var slot in Slots ) slot.Model.Hide();
		}
		_awayFor.Add( by );
	}

	void Drop( Slot slot )
	{
		if ( slot == Current )
		{
			EndReload( false );
			StopLoop();
			_mixed.Mixer.Stop( _equip );
			_equip = null;
			_pending = false;
			Current = null;
		}
		slot.Model.Destroy();
		Slots.Remove( slot );
	}

	/// <summary>Takes a weapon in the hand: the one before is away at once, this one comes with its animation.</summary>
	public void Equip( Slot slot )
	{
		if ( slot == Current || Striking || Throwing ) return;
		// With one in his hands, he sets it down first (player_do_weapon_swap, 0xACDBC3)
		if ( Carrying && slot != Carried )
		{
			SetDown( slot );
			return;
		}
		EndReload( false );
		StopLoop();
		if ( Current is not null ) Current.Model.Visible = false;
		_mixed.Mixer.Stop( _equip );
		_equip = null;
		Current = slot;
		_pending = true;
		_used = _loaded = _delayed = _quickTurn = false;
		_set = null;
		slot.Model.Visible = false;
		slot.Model.PutBack();
		slot.Model.Loaded = slot.Magazine > 0;
		_ = LoadSet( slot );
	}

	async Task LoadSet( Slot slot )
	{
		var set = await _mixed.Set( slot.Data.Group );
		if ( !this.IsValid() || Current != slot ) return;
		_set = set;
		if ( set is not null ) return;
		// Without any he has it all the same
		Log.Warning( $"no animations for {slot.Data.Group}" );
		Equipped();
	}

	void Equipped()
	{
		_pending = false;
		_equip = null;
		Current.Model.Visible = true;
	}

	/// <summary>Does what the keys ask for. Once a frame, before he moves.</summary>
	public void Control( float delta )
	{
		_ready = MathF.Max( 0, _ready - delta );
		_aim = MathF.Max( 0, _aim - delta );
		_refire -= delta;
		// Right is more here, and left in the camera's degrees
		_turnedCamera = -MathX.DeltaDegrees( _lastHeading, _camera.Heading ).DegreeToRadian() / MathF.Max( delta, 0.001f );
		_lastHeading = _camera.Heading;
		// Put away, as while he opens an ammo crate (player::hide_weapon) or is down, they do nothing
		if ( Away ) return;

		HammerLast();
		Choose();
		ThrowAway();
		Getting();
		KeepCarrying();
		if ( Current is null ) return;
		var data = Current.Data;
		if ( _player.Sprinting ) _ready = _aim = 0;
		if ( _player.Aiming ) _ready = MathF.Max( _ready, 3 );
		Jumped();
		SetStance();

		if ( Reloading && !_mixed.Mixer.IsDoing( _reload ) ) EndReload( true );
		if ( Throwing && !_mixed.Mixer.IsDoing( _throw ) ) EndThrow();
		if ( Striking ) Strike();
		if ( !_setting ) Keys( data );

		// An empty one is loaded again by itself
		_empty = data.IsFirearm && !Current.Endless && Current.Magazine <= 0 && Current.Reserve > 0 ? _empty + delta : 0;
		if ( _empty > data.ReloadDelay ) Reload();
		var cover = _player.Cover;
		Spread.Update( data, Stance, _player.Velocity.WithZ( 0 ).Length, _player.State != GuerrillaPlayer.States.Standard, false, delta, cover?.Blind ?? false, cover?.Leaning ?? false );
	}

	void Choose()
	{
		if ( Slots.Count == 0 ) return;
		for ( int n = 0; n < 4; n++ )
			if ( Input.Pressed( $"slot{n + 1}" ) && InPlace( n ) is { } slot ) Equip( slot );
		int by = (Input.Pressed( "slotnext" ) ? 1 : 0) - (Input.Pressed( "slotprev" ) ? 1 : 0);
		if ( by == 0 || Current is null ) return;
		int at = Slots.IndexOf( Current );
		Equip( Slots[(at + by + Slots.Count) % Slots.Count] );
	}

	/// <summary>The weapon in hand is on its way: first its animations and models are loaded.</summary>
	void Getting()
	{
		if ( Current is null || _set is null ) return;
		var mixer = _mixed.Mixer;
		if ( !_used )
		{
			_used = true;
			mixer.Use( _set, 0.3f );
		}
		if ( !_loaded ) _loaded = mixer.Load( WeaponStance.States, WeaponStance.Actions );
		if ( _pending && Current.Model.Ready )
		{
			var id = Moving && _set.Action( "move equip" ) is not null ? "move equip" : "equip";
			// In cover by the side he is at (human_weapons_get_equip_animation RM 0xA0EFD0)
			if ( _player.InCover && _set.Action( _player.Cover.Equip ) is not null ) id = _player.Cover.Equip;
			if ( _set.Action( id ) is null )
			{
				Equipped();
				return;
			}
			_equip = mixer.Do( id, AnimationMixer.HighestLevel );
			if ( _equip is null ) return;
			_pending = false;
			if ( _equip.Notes.TimeOf( "impact start" ) < 0 ) Current.Model.Visible = true;
		}
		else if ( _equip is not null && !mixer.IsDoing( _equip ) ) Equipped();
	}

	bool Moving => _player.Moving.LengthSquared > 0.04f;

	/// <summary>A jump ends being ready to fire with the heavy ones, and with the others unless he aims.</summary>
	void Jumped()
	{
		bool standard = _player.State == GuerrillaPlayer.States.Standard;
		if ( _wasStandard && _player.State == GuerrillaPlayer.States.Jump )
		{
			bool heavy = Current.Data.Class is "launcher" or "thrown_charge" or "thrown_mine" or "melee_sledgehammer" or "melee_gutter" or "singularity_bomb";
			if ( heavy || _aim <= 0 ) _ready = 0;
			if ( heavy ) _aim = 0;
		}
		_wasStandard = standard;
	}

	void SetStance()
	{
		var data = Current.Data;
		// What was thrown isn't in the hand until there is another
		bool empty = data.Group == "remote charge" && !Current.Model.Loaded;
		if ( empty && Current.Total <= 0 ) _ready = 0;
		var way = WeaponStance.Ways.Forward;
		bool ready = _ready > 0;
		if ( data.IsLauncher )
			foreach ( var action in _mixed.Mixer.Actions )
				if ( action.Notes.Flags.Contains( "zero_input" ) && !action.Fading ) ready = false;
		// In the air it is as if he went on ahead
		if ( ready && data.IsFirearm && Moving && _player.InAir < 0.2f )
		{
			var goes = _player.Wanted.IsNearZeroLength ? _player.Moving : _player.Wanted;
			way = WeaponStance.WayOf( MathX.DeltaDegrees( goes.EulerAngles.yaw, _camera.Heading ).DegreeToRadian(), _player.Crouching );
		}
		bool aims = ready && _aim > 0 && WeaponStance.HasAim( data.Group );
		Stance = new WeaponStance( data.Group, _player.Crouching, Moving, _player.Moving.Length > 3 || _player.RunsByStick, ready, aims, ready && _player.Aiming, empty, way );
		if ( aims && !_wasAiming ) _mixed.Bend.AtOnce = _atOnce = true;
		_wasAiming = aims;
	}

	/// <summary>Lets go of the trigger: a shot kept for later is dropped (human_weapons_firearm_release_trigger).</summary>
	public void ReleaseTrigger()
	{
		_delayed = false;
		StopLoop();
	}

	/// <summary>Ready to fire at least so long, in seconds, as he is leaving cover aiming.</summary>
	public void ReadyFor( float seconds ) => _ready = MathF.Max( _ready, seconds );

	/// <summary>It doesn't fire for so long, in seconds (the weapon's one_shot_delay_timestamp), as after diving out of cover.</summary>
	public void HoldFire( float seconds ) => _refire = MathF.Max( _refire, seconds );

	/// <summary>The state to be in, if there is one for how he holds it.</summary>
	public bool State( AnimationMixer mixer, out string state, out float fade )
	{
		state = Current is null || !_used ? null : Stance.State;
		fade = Stance.Fade;
		if ( state is null || !mixer.Has( state ) ) return false;
		if ( _atOnce ) fade = 0;
		_atOnce = false;
		return true;
	}

	/// <summary>Turns him as Guerrilla does when he is ready to fire, strikes or throws: to where he goes or back from it. False: he turns as usual.</summary>
	public bool Turn( float delta )
	{
		_bodyTurned = 0;
		// Put away, as at a locker or a crate, it turns him nowhere; in cover, cover turns him
		if ( Current is null || Away || _player.InCover ) return false;
		bool blocked = _blocked && !_blockedWay.IsNearZeroLength;
		if ( !blocked && (_ready <= 0 || _player.State != GuerrillaPlayer.States.Standard) )
		{
			_turning = 0;
			return false;
		}
		float times = 1, now = -WorldRotation.Yaw().DegreeToRadian(), camera = -_camera.Heading.DegreeToRadian();
		float? to = null;
		if ( blocked )
		{
			to = -_blockedWay.EulerAngles.yaw.DegreeToRadian();
			if ( Striking ) times = (_swing?.Time ?? 0) < 8 / 30f ? 1.7f : 0.2f;
		}
		else if ( !_player.Wanted.IsNearZeroLength ) to = -_player.Wanted.EulerAngles.yaw.DegreeToRadian() + (Stance.TurnsAround ? MathF.PI : 0);
		// Coming to a stop he faces where he looks
		else if ( Moving ) to = camera;

		var mixer = _mixed.Mixer;
		float by;
		if ( to is { } heading )
		{
			mixer.Stop( _shuffle );
			_shuffle = null;
			by = TurnBy( Wrap( heading - now ), times, delta );
		}
		else by = Shuffle( Wrap( camera - now ), delta );
		if ( by != 0 ) WorldRotation = Rotation.FromYaw( -(now + by).RadianToDegree() );
		_bodyTurned = by;
		return true;
	}

	/// <summary>Where he stands he turns by steps, once his back can't turn further.</summary>
	/// <param name="off">How far he is from where he looks.</param>
	float Shuffle( float off, float delta )
	{
		_turning = 0;
		var mixer = _mixed.Mixer;
		if ( !mixer.IsDoing( _shuffle ) ) _shuffle = null;
		float left = _mixed.Bend.Left;
		bool asked = MathF.Abs( left ) > 0.001f;
		if ( _shuffle is null && mixer.FadeLeft <= 0 && (asked || _quickTurn && MathF.Abs( off ) > 0.001f) )
		{
			bool right = (asked ? left : off) > 0;
			bool far = MathF.Abs( left ) > 0.45f || (right ? _turnedCamera > 5 : _turnedCamera < -5);
			_shuffle = mixer.Do( Stance.Shuffle( right, far ) );
		}
		if ( _shuffle is null ) return 0;
		// It ends where he looks by then
		float rest = _shuffle.Until - _shuffle.Time;
		float by = rest <= delta ? off : off * delta / rest;
		return by.Clamp( -6 * MathF.PI * delta, 6 * MathF.PI * delta );
	}

	/// <summary>How far he turns now: with the states as they fade into each other, else speeding up and braking.</summary>
	float TurnBy( float angle, float times, float delta )
	{
		if ( MathF.Abs( angle ) < 0.0005f )
		{
			_turning = 0;
			return angle;
		}
		float gain = 18 * MathF.PI, left = _mixed.Mixer.FadeLeft;
		if ( left > 0 )
		{
			float by = delta * angle / (left + delta) * times;
			if ( MathF.Abs( by ) <= 0.6f )
			{
				by = by.Clamp( -gain * delta * times, gain * delta * times );
				_turning = by / delta;
				return by;
			}
		}
		float turn = SpineBend.Ramp( 0, angle, gain * 2 * times, ref _turning, false, delta );
		if ( MathF.Abs( turn ) > MathF.Abs( angle ) ) turn = angle;
		_turning = (turn / delta).Clamp( -6 * MathF.PI, 6 * MathF.PI );
		return turn;
	}

	static float Wrap( float angle ) => angle - 2 * MathF.PI * MathF.Floor( angle / (2 * MathF.PI) + 0.5f );

	/// <summary>What the bones of the back are to do this frame.</summary>
	public void Look()
	{
		if ( _mixed?.Bend is not { } bend ) return;
		var data = Current?.Data;
		bool ready = _ready > 0 && data is not null;
		bend.Aims = ready;
		bend.FineAim = ready && _player.Aiming;
		var look = Vector3.Forward;
		if ( ready )
		{
			look = Ahead.Forward;
			// With a blow's weapon he looks level
			if ( data.IsMelee ) look = look.WithZ( 0 ).Normal;
			look = WorldRotation.Inverse * look;
		}
		bend.Look = look;
		bend.BodyTurned = _bodyTurned;
		float share = _mixed.Mixer.StateShare;
		bend.Fading = share < 1;
		if ( share < 1 ) bend.Further = 1.1f + 2 * MathF.Min( share, 1 - share );
		else if ( bend.FineAim ) bend.Further = 1.4f;
		else if ( _player.Crouching ) bend.Further = Moving ? 1.1f : 0.6f;
		else bend.Further = data?.Group is "hammer" or "gutter" ? 0.7f : 1.1f;
		bend.Level = ready && Reloading && data.Class == "launcher";
		bend.Way = WayToBend( data, ready );
	}

	/// <summary>How the camera looks.</summary>
	Rotation Ahead => Rotation.From( _camera.Pitch, _camera.Heading, 0 );

	int WayToBend( WeaponData data, bool ready )
	{
		var mixer = _mixed.Mixer;
		if ( Striking && _swing is { Fading: false } )
		{
			float from = _swing.Notes.TimeOf( "enable spinebend" );
			if ( from < 0 || _swing.Time < from ) return SpineBend.None;
		}
		if ( mixer.StateShare > 0.5f && mixer.StateNotes is { NoSpineBend: true } ) return SpineBend.None;
		// Ours: firing blind the body stays hidden as the cover state has it
		if ( _player.Cover?.Made.Weight > 0.5f ) return SpineBend.None;
		foreach ( var action in mixer.Actions )
			if ( action.Notes.NoSpineBend && !action.Fading ) return SpineBend.None;
		if ( data is not { IsFirearm: true } || !ready ) return SpineBend.Head;
		return TwoHanded ? SpineBend.TwoHands : SpineBend.OneHand;
	}

	bool TwoHanded => Current.Model.HasTag( "weapon_handle" ) && Current.Model.HasTag( "secondary_handle" );

	/// <summary>
	/// What has his hands while his weapons are away, a turret's grips: where a hand goes in the world (the left one if true) and how strongly
	/// it holds on, or null.
	/// </summary>
	public Func<bool, (Vector3 At, float Strength)?> Grips { get; set; }

	/// <summary>His hands on what has them (<see cref="Grips"/>), for a mixer of his that poses him instead of his own.</summary>
	public void HoldGrips( Transform[] bones, int[] parents )
	{
		if ( Grips is null ) return;
		var root = _player.WorldTransform;
		for ( int i = 0; i < 2; i++ )
		{
			bool left = i == 0;
			string side = left ? "l" : "r";
			if ( Grips( left ) is not { } grip || _tags is null || !_tags.Find( $"{side}-hand", out int bone, out var place ) ) continue;
			HandIk.Reach( bones, parents, _bone( $"{side}-upperarmtwist1" ), _bone( $"{side}-foretwist" ), bones[bone].ToWorld( place ).Position, root.PointToLocal( grip.At ), grip.Strength );
		}
	}

	/// <summary>Puts the weapon in the hand, the other hand on the weapon and what that holds in it.</summary>
	void Hold( Transform[] bones, int[] parents )
	{
		// In cover the body is drawn back toward the wall (PlayerCover.BodyOffset), the weapon with it
		if ( _player.Cover?.BodyOffset is { } back && !back.IsNearZeroLength )
		{
			var local = _player.WorldRotation.Inverse * back;
			for ( int b = 0; b < bones.Length; b++ ) bones[b].Position += local;
		}
		// Put away (player::hide_weapon), they stay hidden: placing them would show the one in his hands again
		if ( Current is null || _tags is null || Away ) return;
		var data = Current.Data;
		float delta = Time.Delta;
		var root = _player.WorldTransform;
		string holds = data.InLeftHand ? "l-hand" : "r-hand", other = data.InLeftHand ? "r-hand" : "l-hand";
		if ( !_tags.Find( holds, out int bone, out var place ) || !_tags.Find( other, out int otherBone, out var otherPlace ) ) return;
		Blind( bones, parents, Arm( data.InLeftHand ? "l" : "r", bone ), place, Arm( data.InLeftHand ? "r" : "l", otherBone ), delta );
		var hand = bones[bone].ToWorld( place );

		_leftHand = HandIk.Strength( _leftHand, "left hand", _mixed.Mixer, delta );
		_rightHand = HandIk.Strength( _rightHand, "right hand", _mixed.Mixer, delta );
		bool left = data.IsFirearm && TwoHanded && !data.InLeftHand, right = data.IsMelee && data.InLeftHand;
		if ( Current.Model.Visible && (left || right) && Current.Model.TagIn( hand, "secondary_handle", out var grip ) )
		{
			string side = left ? "l" : "r";
			var end = bones[otherBone].ToWorld( otherPlace ).Position;
			float strength = (left ? _leftHand : _rightHand) * (1 - (_player.Cover?.Made.LetsGo( bones, Arm( side, otherBone ), end, grip.Position ) ?? 0));
			HandIk.Reach( bones, parents, _bone( $"{side}-upperarmtwist1" ), _bone( $"{side}-foretwist" ), end, grip.Position, strength );
		}
		var otherHand = root.ToWorld( bones[otherBone].ToWorld( otherPlace ) );
		// Those that were put away are told once more, to be hidden
		foreach ( var slot in Slots ) slot.Model.Place( root.ToWorld( hand ), otherHand, delta );
		// What he carries isn't among them
		Carried?.Model.Place( root.ToWorld( hand ), otherHand, delta );
	}

	/// <summary>Ours: firing a gun blind from cover, with no clips for it, its arm takes it up over the wall or out round the edge (<see cref="CoverBlindPose"/>).</summary>
	void Blind( Transform[] bones, int[] parents, CoverBlindPose.Arm holding, Transform place, CoverBlindPose.Arm other, float delta )
	{
		if ( _player.Cover is not { } cover ) return;
		var peek = cover.InCover && Current.Model.Visible ? cover.MadeBlind : null;
		var aim = _player.WorldRotation.Inverse * Ahead.Forward;
		cover.Made.Apply( bones, parents, _mixed.Mixer, peek, holding, place, other, Current.Model, aim, delta );
	}

	/// <summary>An arm's bones by its side ("l" or "r"), with the bone its hand's place is on.</summary>
	CoverBlindPose.Arm Arm( string side, int prop ) => new( prop, _bone( $"{side}-hand" ), _bone( $"{side}-upperarmtwist1" ), _bone( $"{side}-foretwist" ) );

	/// <summary>Something he does passes one of its clip's marks.</summary>
	void Mark( AnimationMixer.Acting action, ClipNotes.Mark mark )
	{
		if ( action != _equip && action != _reload && action != _throw && action != _swing ) return;
		if ( mark.Kind == "prop" ) Current?.Model.Prop( mark.What, mark.More );
		else if ( mark.Kind == "trigger" )
		{
			if ( mark.What == "impact start" && action == _equip ) Current.Model.Visible = true;
			else if ( mark.What == "reload give ammo" && action == _reload ) _gave = true;
			else if ( mark.What == "impact start" && action == _throw ) Release();
			else if ( mark.What == "impact end" && action == _throw ) Current.Model.Loaded = Current.Magazine > 0;
			else if ( mark.What == "release movement" && (action == _swing || action == _throw) ) _blocked = false;
		}
	}

	/// <summary>Reloads it, if there is something to.</summary>
	public void Reload()
	{
		if ( Current is not { Data.IsFirearm: true } slot || slot.Endless || slot.Reserve <= 0 || slot.Magazine >= slot.Data.Magazine ) return;
		if ( Equipping || Reloading || Striking || Throwing || _player.SprintLeft > 0 || _set is null ) return;
		var id = _set.Action( Stance.Reload ) is not null ? Stance.Reload : "reload";
		// In cover by the side he is at (human_weapons_get_reload_animation RM 0xA0ECA0)
		if ( _player.InCover && _set.Action( _player.Cover.Reload ) is not null ) id = _player.Cover.Reload;
		_gave = false;
		StopLoop();
		_reload = _mixed.Mixer.Do( id, AnimationMixer.HighestLevel );
		// Those without an animation for it take no time
		if ( _reload is null && _set.Action( id ) is null ) GiveAmmo();
	}

	/// <param name="done">Whether it went to its end; if not, it counts if the magazine was in.</param>
	void EndReload( bool done )
	{
		if ( !Reloading ) return;
		if ( !done ) _mixed.Mixer.Stop( _reload );
		_reload = null;
		Current.Model.PutBack();
		if ( done || _gave ) GiveAmmo();
	}

	void GiveAmmo()
	{
		int rounds = Math.Min( Current.Data.Magazine - Current.Magazine, Current.Reserve );
		Current.Magazine += rounds;
		Current.Reserve -= rounds;
		Reloaded?.Invoke( Current.Data );
	}

	/// <summary>Takes the next weapon there is something left for. False: there is none.</summary>
	bool Swap()
	{
		int at = Slots.IndexOf( Current );
		for ( int n = 1; n < Slots.Count; n++ )
		{
			var slot = Slots[(at + n) % Slots.Count];
			if ( !slot.Endless && slot.Total <= 0 ) continue;
			Equip( slot );
			return true;
		}
		return false;
	}

	static PlayerWeapons Any => Game.ActiveScene?.GetAllComponents<PlayerWeapons>().FirstOrDefault();

	/// <summary>"rfg_weapon m16" takes a weapon in the hand; without a name it says which there are.</summary>
	[ConCmd( "rfg_weapon" )]
	public static void TakeOne( string name = "" )
	{
		if ( name == "" ) _ = Tell();
		else if ( Any is { } weapons ) _ = weapons.Take( name );
	}

	static async Task Tell()
	{
		if ( await WeaponData.Load() is { } list ) Log.Info( string.Join( ", ", list.Weapons.Keys ) );
	}

	/// <summary>"rfg_give" gives all the ammunition for what he has, "rfg_give m16" a weapon, "rfg_give all" every one.</summary>
	[ConCmd( "rfg_give" )]
	public static void GiveSome( string name = "" ) => _ = GiveThem( name );

	static async Task GiveThem( string name )
	{
		if ( Any is not { } weapons || await WeaponData.Load() is not { } list ) return;
		await weapons.Give( name == "all" ? list.Weapons.Keys : name == "" ? weapons.Slots.Select( x => x.Data.Name ).ToArray() : new[] { name }, name != "all" );
	}
}
