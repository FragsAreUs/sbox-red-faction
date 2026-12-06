namespace GeoMod.Guerrilla;

/// <summary>
/// One of Guerrilla's guns as s&amp;box holds weapons (<see cref="BaseCombatWeapon"/>), for games such as Sandbox: its model in the holder's hand
/// and before the camera, its own sound, and bullets as weapons.xtbl says. The mount makes one for each of its weapons as a prefab,
/// entities/weapons/(name).prefab (see <see cref="WeaponPrefabLoader"/>), which sets all of this. <see cref="GuerrillaMelee"/> is one that strikes.
/// </summary>
public class GuerrillaWeapon : BaseCombatWeapon
{
	/// <summary>The mount it is from: rfg or rfgr.</summary>
	[Property] public string Mount { get; set; }

	/// <summary>Its model's path.</summary>
	[Property] public string ModelPath { get; set; }

	/// <summary>Where it is held on its model: its weapon_handle.</summary>
	[Property] public Transform Grip { get; set; } = global::Transform.Zero;

	/// <summary>Where its shots leave its model: its muzzle_flash.</summary>
	[Property] public Transform Muzzle { get; set; } = global::Transform.Zero;

	/// <summary>Where the grip is from the eye in first person while Guerrilla's player's arms aren't there to hold it. Ours.</summary>
	[Property] public Transform ViewPlace { get; set; } = new( new Vector3( 20, -7, -9 ) );

	/// <summary>How Guerrilla's people hold it (weapons.xtbl's Animation_Group, in lower case): the player's arms play his clips for it.</summary>
	[Property] public string AnimationGroup { get; set; }

	/// <summary>Whether it is held in the left hand, as the hammers (weapons.xtbl's "held in left hand").</summary>
	[Property] public bool InLeftHand { get; set; }

	/// <summary>Where the player's eyes are from the camera in first person. Ours: Guerrilla has no first-person view.</summary>
	[Property] public Transform EyePlace { get; set; } = global::Transform.Zero;

	/// <summary>Its reticle, drawn where it aims as Guerrilla's HUD draws it: weapons.xtbl's Reticule_Name.</summary>
	[Property] public Texture Reticle { get; set; }

	/// <summary>How near who it aims at must be for its reticle to show them enemy or friend: weapons.xtbl's Range_Red.</summary>
	[Property] public float ReticleReach { get; set; }

	/// <summary>Whether a hit flashes its reticle three times, not once: the shotgun's (rfg_ui_hud_reticles.lua, fire_change).</summary>
	[Property] public bool FlashesThrice { get; set; }

	/// <summary>One of the mount's sounds (sounds/(name).vsnd), as a shot plays it.</summary>
	public struct Cue
	{
		public string Name { get; set; }

		/// <summary>How many ways it has to sound: wave_1.vsnd and on below it.</summary>
		public int Waves { get; set; }

		public float Volume { get; set; }
		public float Pitch { get; set; }

		/// <summary>How far it is heard, in metres; 0 if it is never placed, as the player's own sounds aren't.</summary>
		public float Reach { get; set; }

		/// <summary>Whether it plays for as long as it fires (as the assault rifle's), not once a shot.</summary>
		public bool Loops { get; set; }
	}

	/// <summary>What the one holding it hears of its shots: weapons.xtbl's Fire_Sound, the player's own.</summary>
	[Property] public Cue OwnSound { get; set; }

	/// <summary>What everyone else hears, from its muzzle: its first Npc_Fire_Sound.</summary>
	[Property] public Cue OthersSound { get; set; }

	Model _model;
	GuerrillaArms _arms;
	readonly Dictionary<string, List<SoundFile>> _sounds = new();
	SoundHandle _loop;
	RealTimeSince _sounded;
	TimeSince _equipped;
	/// <summary>When each of the reticle's three hit flashes started, in <see cref="RealTime.Now"/>.</summary>
	readonly float[] _flashes = { float.MinValue, float.MinValue, float.MinValue };
	float _hitAt = float.MinValue;
	bool _told;

	Model Look()
	{
		if ( _model is { IsError: false } ) return _model;
		_model = string.IsNullOrEmpty( ModelPath ) ? null : Model.Load( ModelPath );
		return _model is { IsError: false } ? _model : null;
	}

	protected override void OnStart()
	{
		base.OnStart();
		_ = LoadSounds();
	}

	async Task LoadSounds()
	{
		if ( Application.IsDedicatedServer ) return;
		foreach ( var cue in new[] { OwnSound, OthersSound } )
		{
			if ( string.IsNullOrEmpty( cue.Name ) || _sounds.ContainsKey( cue.Name ) ) continue;
			var files = _sounds[cue.Name] = new();
			for ( int wave = 0; wave < Math.Max( 1, cue.Waves ); wave++ )
			{
				var path = $"mount://{Mount}/sounds/{cue.Name}.vsnd" + (wave > 0 ? $"/wave_{wave}.vsnd" : "");
				if ( SoundFile.Load( path ) is { } file && await file.LoadAsync() && IsValid ) files.Add( file );
				else Log.Warning( $"{DisplayName}: couldn't load {path}" );
			}
		}
	}

	/// <summary>Its model, its muzzle and what s&amp;box's weapons show of a shot, under a parent; not seen until enabled.</summary>
	protected GameObject Make( GameObject parent, bool firstPerson )
	{
		if ( Look() is not { } model ) return null;
		var made = new GameObject( parent, false, DisplayName ?? "weapon" );
		made.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		var renderer = made.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;
		var muzzle = new GameObject( made, true, "muzzle" );
		muzzle.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		muzzle.LocalTransform = Muzzle;
		var shown = made.AddComponent<BaseWeaponModel>();
		shown.Renderer = renderer;
		shown.MuzzleGameObject = muzzle;
		Dress( shown );
		if ( firstPerson )
		{
			made.Tags.Add( "firstperson", "viewmodel" );
			renderer.RenderOptions.Game = false;
			renderer.RenderOptions.Overlay = true;
		}
		return made;
	}

	/// <summary>What s&amp;box's weapons show of a shot: a gun keeps its muzzle flash, brass and tracers.</summary>
	protected virtual void Dress( BaseWeaponModel shown ) { }

	/// <summary>In the holder's hand: its grip on the hand's bone, as Guerrilla puts a weapon's weapon_handle on the hand's.</summary>
	protected override void CreateWorldModel()
	{
		DestroyWorldModel();
		if ( !HolderRenderer.IsValid() ) return;
		var hand = HolderRenderer.GetBoneObject( HoldBone ) ?? HolderRenderer.GameObject;
		WorldModel = Make( hand, false );
		if ( !WorldModel.IsValid() ) return;
		WorldModel.LocalTransform = Grip.ToLocal( global::Transform.Zero );
		WorldModel.Enabled = true;
	}

	/// <summary>Before the camera, for the player holding it: in Guerrilla's player's arms (<see cref="GuerrillaArms"/>), and until they are in, alone.</summary>
	protected override void CreateViewModel()
	{
		if ( ViewModel.IsValid() || IsProxy || Holder is not PlayerController ) return;
		var view = new GameObject( GameObject, false, "view" );
		view.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Absolute;
		var held = Make( view, true );
		if ( !held.IsValid() )
		{
			view.Destroy();
			return;
		}
		held.LocalTransform = ViewPlace.ToWorld( Grip.ToLocal( global::Transform.Zero ) );
		held.Enabled = true;
		if ( !string.IsNullOrEmpty( AnimationGroup ) )
		{
			var arms = new GameObject( view, true, "arms" );
			arms.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			arms.Tags.Add( "firstperson", "viewmodel" );
			_arms = arms.AddComponent<GuerrillaArms>();
			_arms.Mount = Mount;
			_arms.Group = AnimationGroup;
			_arms.InLeftHand = InLeftHand;
			_arms.LooksAlong = this is not GuerrillaMelee;
			_arms.Held = held;
			_arms.Grip = Grip;
			_arms.EyePlace = EyePlace;
		}
		view.Enabled = true;
		ViewModel = view;
	}

	protected override void DestroyViewModel()
	{
		_arms = null;
		base.DestroyViewModel();
	}

	/// <summary>The camera has moved: the arms are posed to it.</summary>
	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		base.PlaceViewModel( camera, view );
		if ( _arms.IsValid() ) _arms.Pose();
	}

	/// <summary>Has the player's arms do the first of these he can, if they are there.</summary>
	/// <param name="seconds">How long it is to take; 0: as long as its clip is.</param>
	protected void Act( float seconds, params string[] ids )
	{
		if ( _arms.IsValid() ) _arms.Act( seconds, ids );
	}

	protected override void OnEquipped()
	{
		base.OnEquipped();
		_equipped = 0;
	}

	/// <summary>
	/// The reticle's colours by whom it aims at, as fire_change tints it (rfg_ui_hud_reticles.lua): no one, a friend, an enemy; and its
	/// hit flashes' (0.8 0 0).
	/// </summary>
	static readonly Color Nobody = new( 0.92f, 0.8f, 0 ), Friend = new( 0, 0.72f, 0 ), Enemy = new( 0.92f, 0, 0 ), Flash = new( 0.8f, 0, 0 );

	/// <summary>The reticle's alpha, and its alpha when it can't fire (rfg_ui_hud_reticles.lua: ALPHA_MAX_RETIC, ALPHA_INACTIVE_RETIC).</summary>
	const float Shown = 0.67f, CantFire = 0.15f;

	/// <summary>
	/// The tweens of rfg_ui_hud_reticles.vint_doc, linear as none names another way: change_weapon grows the reticle in from 1.5 times its
	/// size while it fades in, over 0.25 s; each hit flash (hit_anim1 to 3) is a copy of it from 1.25 to 1.75 times its size fading from 1
	/// to 0, over 0.25 s. The shotgun's three start 0.1875 s apart.
	/// </summary>
	const float Appear = 0.25f, AppearFrom = 1.5f, FlashTime = 0.25f, FlashFrom = 1.25f, FlashTo = 1.75f, FlashApart = 0.1875f;

	/// <summary>
	/// Its reticle where it aims, as Guerrilla's HUD draws it: its picture's size in a screen 720 high (rfg_ui_hud_reticles, laid out for
	/// 1280 x 720), Re-Mars-tered's pictures four times larger for the same size. None while it is drawn, as Guerrilla's reticle script waits
	/// for weapon_change, then it grows in. Red over an enemy and green over a friend within its <see cref="ReticleReach"/>, faint while it
	/// can't fire, and flashing red when its shot hits someone (Guerrilla's local_player_hit_someone_this_frame).
	/// </summary>
	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		if ( Reticle is not { IsError: false } reticle || _equipped < DeployTime ) return;
		var size = reticle.Size * (Screen.Height / 720) / (Mount == "rfgr" ? 4 : 1) + Widening();
		float coming = Math.Clamp( (_equipped - DeployTime) / Appear, 0, 1 );
		// Ours what can't fire: reloading, or the magazine empty. Guerrilla's can_fire comes from its game code
		float alpha = (IsReloading || !HasPrimaryAmmo() ? CantFire : Shown) * coming;
		Draw( ref painter, reticle, center, size * (AppearFrom + (1 - AppearFrom) * coming), Aimed().WithAlpha( alpha ) );

		foreach ( var start in _flashes )
		{
			float t = (RealTime.Now - start) / FlashTime;
			if ( t >= 0 && t < 1 ) Draw( ref painter, reticle, center, size * (FlashFrom + (FlashTo - FlashFrom) * t), Flash.WithAlpha( 1 - t ) );
		}
	}

	/// <summary>
	/// Ours: how much wider the reticle is drawn while its shots stray more than at rest, in screen pixels: twice what the spread added
	/// moves a shot on the screen. Sandbox's weapon widens it to Spread_Max at each shot and back to Spread_Min over To_Spread_Min
	/// (<see cref="BaseCombatWeapon.CurrentSpread"/>, a cone's whole angle: Vector3.WithAimCone strays up to half of it). Guerrilla's
	/// reticles don't widen on foot.
	/// </summary>
	float Widening()
	{
		if ( !Scene.Camera.IsValid() ) return 0;
		float now = CurrentSpread.x, rest = Ballistics.SpreadBase.x * SpreadScale;
		return now > rest ? 2 * (Strays( now / 2 ) - Strays( rest / 2 )) : 0;
	}

	/// <summary>How far on the screen, in pixels, a shot this many degrees off the camera's forward lands from where it looks.</summary>
	float Strays( float degrees )
	{
		var camera = Scene.Camera;
		var ahead = camera.PointToScreenPixels( camera.WorldPosition + camera.WorldRotation.Forward * 1000 );
		var off = camera.PointToScreenPixels( camera.WorldPosition + (camera.WorldRotation * Rotation.FromYaw( degrees )).Forward * 1000 );
		return ahead.Distance( off );
	}

	static void Draw( ref Painter painter, Texture reticle, Vector2 center, Vector2 size, Color colour ) =>
		painter.Texture( reticle, new Rect( center - size / 2, size ), colour );

	/// <summary>
	/// Whom it aims at, as Guerrilla's targeting info: an NPC hostile to its holder is an enemy, one friendly to them a friend
	/// (<see cref="Sandbox.Npcs.BaseNpc.GetDisposition"/>); everyone else is no one, as Sandbox's players are to each other.
	/// </summary>
	Color Aimed()
	{
		if ( ReticleReach <= 0 || !Owner.IsValid() ) return Nobody;
		var holder = Owner.GameObject.Root;
		var aimed = Scene.Trace.Ray( AimRay, ReticleReach ).IgnoreGameObjectHierarchy( holder ).WithoutTags( "trigger", "playerclip" ).UseHitboxes().Run();
		if ( !aimed.Hit || aimed.GameObject?.GetComponentInParent<Sandbox.Npcs.BaseNpc>() is not { } npc ) return Nobody;
		return npc.GetDisposition( holder ) switch
		{
			Sandbox.Npcs.Disposition.Hostile => Enemy,
			Sandbox.Npcs.Disposition.Friendly => Friend,
			_ => Nobody,
		};
	}

	/// <summary>
	/// A shot hit someone, an NPC or a player: the reticle flashes, once a frame, as fire_change does. Each flash takes the first of the
	/// three that isn't playing, none if all are; the shotgun plays all three.
	/// </summary>
	void Hit()
	{
		if ( _hitAt == Time.Now ) return;
		_hitAt = Time.Now;
		float now = RealTime.Now;
		if ( FlashesThrice )
		{
			for ( int i = 0; i < _flashes.Length; i++ ) _flashes[i] = now + i * FlashApart;
			return;
		}
		for ( int i = 0; i < _flashes.Length; i++ )
		{
			if ( now - _flashes[i] < FlashTime ) continue;
			_flashes[i] = now;
			return;
		}
	}

	protected override void OnReloadStarted()
	{
		base.OnReloadStarted();
		Act( ReloadTime, "reload" );
	}

	protected override void OnShootEffects( ShotEffect shot )
	{
		base.OnShootEffects( shot );
		// A volley's pellets sound once
		if ( !shot.NoEvents && _sounded > 0.03f ) PlayFire();
		if ( !shot.NoEvents && this is not GuerrillaMelee ) Act( 0, "stand fire", "fine aim fire" );
		// Every pellet: any of a volley's may hit someone
		if ( shot.Hit && shot.HitObject.IsValid() && (shot.HitObject.GetComponentInParent<Sandbox.Npcs.BaseNpc>().IsValid() || shot.HitObject.GetComponentInParent<PlayerController>().IsValid()) ) Hit();
	}

	void PlayFire()
	{
		_sounded = 0;
		// The player holding it hears what Guerrilla's player hears of his own shots; everyone else, the one from its muzzle
		bool own = Owner.IsValid() && !Owner.IsProxy;
		var cue = own ? OwnSound : OthersSound;
		if ( string.IsNullOrEmpty( cue.Name ) ) cue = own ? OthersSound : OwnSound;
		if ( !_sounds.TryGetValue( cue.Name ?? "", out var files ) || files.Count == 0 )
		{
			if ( !_told ) Log.Warning( $"{DisplayName}: nothing to play for {cue.Name ?? "its shots"}" );
			_told = true;
			return;
		}
		if ( cue.Loops && Looping ) return;
		var handle = Sandbox.Sound.PlayFile( files[Game.Random.Int( 0, files.Count - 1 )], cue.Volume, cue.Pitch );
		if ( !handle.IsValid() ) return;
		// Nothing in the way muffles it, as in Guerrilla's own sound code in the test game: from the muzzle the holder and the gun's own box are
		handle.OcclusionEnabled = false;
		if ( cue.Reach <= 0 )
		{
			// Never placed: at the ear, as loud wherever it is
			handle.ListenLocal = true;
			handle.SpacialBlend = 0;
			handle.DistanceAttenuation = false;
		}
		else
		{
			handle.Position = GetMuzzleTransform().Position;
			handle.Distance = cue.Reach * Units.Inches;
		}
		if ( cue.Loops )
		{
			handle.SetParent( GameObject );
			handle.FollowParent = true;
			_loop = handle;
		}
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		// What lies about is seen; held, it is its models in the hand and before the camera
		if ( GetComponent<ModelRenderer>( true ) is { } loose ) loose.Enabled = !IsHeld;
		if ( Looping && _sounded > PrimaryDelay + 0.05f ) StopLoop();
	}

	protected override void OnHolstered()
	{
		StopLoop();
		base.OnHolstered();
	}

	protected override void OnDestroy()
	{
		StopLoop();
		base.OnDestroy();
	}

	bool Looping => _loop.IsValid() && !_loop.IsStopped;

	void StopLoop()
	{
		if ( _loop.IsValid() ) _loop.Stop( 0.05f );
		_loop = null;
	}
}
