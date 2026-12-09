using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// One of Guerrilla's people standing in the world, with no mind yet: character.xtbl's body and hit points, the weapon it was given in its hands, its
/// set's stand. Hurt it flinches and cries out, an explosion near enough knocks it down, killed it goes limp (every Guerrilla human gets a ragdoll).
/// </summary>
public sealed partial class Person : Component
{
	const float M = 39.37f;

	/// <summary>character.xtbl's name, in lower case.</summary>
	public string Character { get; set; }
	/// <summary>weapons.xtbl's name of what it holds, or null.</summary>
	public string Weapon { get; set; }
	/// <summary>The voice it speaks with, one of its character's Personas.</summary>
	public string Persona { get; set; }

	public WorldThing Thing { get; private set; }

	SkinnedModelRenderer _body;
	MixedAnimation _mixed;
	CapsuleCollider _collider;
	HeldWeapon _held;
	ModelTags _tags;
	bool _loaded;
	float _painAgain;

	/// <summary>How wide it is, in metres, as hits find it while it stands: the ragdoll's hips and arms.</summary>
	const float Width = 0.3f;
	/// <summary>The people who get knocked down stay down this long: human_ragdoll_set_knockdown_timer's 2.5 s times 0.7.</summary>
	const float Down = 1.75f;

	protected override void OnStart() => _ = Dress();

	/// <summary>
	/// A character's model, made once: its clips worked out on another thread first (<see cref="GeoMod.Guerrilla.IMadeAhead"/>), then the rest here.
	/// Ours: made all here, one took 54 ms of a frame, and a zone's people start together.
	/// </summary>
	static Task<Model> ModelOf( string path )
	{
		if ( !s_models.TryGetValue( path, out var model ) ) s_models[path] = model = MakeModel( path );
		return model;
	}

	static readonly Dictionary<string, Task<Model>> s_models = new();

	static async Task<Model> MakeModel( string path )
	{
		if ( ResourceLibrary.Get<Model>( path ) is null && Sandbox.Mounting.Directory.Get( Edition.Ident )?.GetByPath( path ) is GeoMod.Guerrilla.IMadeAhead ahead )
		{
			try
			{
				await GameTask.RunInThreadAsync( () => ahead.MakeAhead() );
			}
			catch ( Exception e ) { Log.Warning( $"{path}: {e.Message}" ); }
			await GameTask.MainThread();
		}
		return await Model.LoadAsync( path );
	}

	async Task Dress()
	{
		var tables = await PeopleTables.Get();
		var path = $"mount://{Edition.Ident}/characters/{Character}.vmdl";
		var model = await ModelOf( path );
		if ( !this.IsValid() ) return;
		if ( model is null || model.IsError )
		{
			Log.Warning( $"there is no character {Character}" );
			GameObject.Destroy();
			return;
		}
		var who = tables.Characters.GetValueOrDefault( Character );
		Thing = AddComponent<WorldThing>();
		Thing.Kind = ThingKind.Person;
		Thing.MostHealth = Thing.Health = who?.Health ?? 100;
		Thing.Team = who?.Team;
		Thing.Hurted += ( _, hurt ) => Hurt( hurt );
		Thing.Died += ( _, hurt ) => Die( hurt );
		Persona ??= who?.Personas is { Length: > 0 } personas ? personas[Game.Random.Int( 0, personas.Length - 1 )] : null;

		_body = AddComponent<SkinnedModelRenderer>();
		_body.Model = model;
		_body.UseAnimGraph = false;
		_body.Sequence.Name = "stand";
		float height = model.Bounds.Maxs.z;
		_collider = AddComponent<CapsuleCollider>();
		// What a walking person's own sweeps leave out: people go round each other by Guerrilla's rules, not by bumping
		GameObject.Tags.Add( "person" );
		_collider.Radius = Width * M;
		_collider.Start = Vector3.Up * Width * M;
		_collider.End = Vector3.Up * MathF.Max( Width, height / M - Width ) * M;

		var data = Weapon is null ? null : (await WeaponData.Load())?.Weapons.GetValueOrDefault( Weapon );
		if ( !this.IsValid() ) return;
		_mixed = AddComponent<MixedAnimation>();
		await _mixed.Load( _body, path, data?.Group ?? "default" );
		if ( _mixed.IsValid() && _mixed.Mixer is null && data is not null ) await _mixed.Load( _body, path, "default" );
		_tags = await ModelTags.Load( path );
		if ( !this.IsValid() || data is null ) return;
		_held = new HeldWeapon( GameObject, data ) { Visible = true };
		_mixed.Posed = Hold;
	}

	/// <summary>Its weapon in its hand.</summary>
	void Hold( Transform[] bones, int[] parents )
	{
		if ( !Hands( out int bone, out var place, out int otherBone, out var otherPlace ) ) return;
		var root = WorldTransform;
		_held.Place( root.ToWorld( bones[bone] ).ToWorld( place ), root.ToWorld( bones[otherBone] ).ToWorld( otherPlace ), Time.Delta );
	}

	/// <summary>
	/// Which bones its weapon is held by, and where on them: the one it is in, then the other. Ours: no lambda made for where the bones are, as
	/// one was each frame for each of fifty people.
	/// </summary>
	bool Hands( out int bone, out Transform place, out int otherBone, out Transform otherPlace )
	{
		(bone, place, otherBone, otherPlace) = (-1, default, -1, default);
		if ( _held is null || _tags is null ) return false;
		bool left = _held.Data.InLeftHand;
		return _tags.Find( left ? "l-hand" : "r-hand", out bone, out place ) && _tags.Find( left ? "r-hand" : "l-hand", out otherBone, out otherPlace );
	}

	static readonly string[] s_states = { "stand", "walk", "run" };
	static readonly string[] s_actions =
	{
		"back getup", "fwd getup", "explosion flinch backwards", "explosion flinch forwards", "explosion flinch left", "explosion flinch right",
		"flinch head backward", "flinch head forward", "flinch head left", "flinch head right", "flinch pelvis backward", "flinch pelvis forward",
		"flinch pelvis left", "flinch pelvis right",
	};

	protected override void OnUpdate()
	{
		// Limp, its animations are off: the weapon stays in the hand the ragdoll moves
		if ( GetComponent<BodyRagdoll>() is { Limp: true } && _body.IsValid() && _body.SceneModel is { } model )
		{
			if ( Hands( out int bone, out var place, out int otherBone, out var otherPlace ) )
				_held.Place( model.GetBoneWorldTransform( bone ).ToWorld( place ), model.GetBoneWorldTransform( otherBone ).ToWorld( otherPlace ), Time.Delta );
			return;
		}
		if ( _mixed?.Mixer is not { } mixer || !_mixed.Enabled ) return;
		if ( !_loaded ) _loaded = mixer.Load( s_states, s_actions );
		Walk( Time.Delta );
		// Walking or running as its pathfinding asks, played as fast as the clips are (move_speed -1); standing once it stops
		mixer.Speed = -1;
		mixer.Play( _speed > 0.05f ? _running ? "run" : "walk" : "stand", 0.4f );
		mixer.Update( Time.Delta );
	}

	/// <summary>The way something went, as seen by it: forward, backward, left or right.</summary>
	string Side( Vector3 way, string forward = "forward", string backward = "backward" )
	{
		var local = WorldRotation.Inverse * way.WithZ( 0 );
		if ( MathF.Abs( local.x ) >= MathF.Abs( local.y ) ) return local.x >= 0 ? forward : backward;
		return local.y >= 0 ? "left" : "right";
	}

	void Hurt( Hurt hurt )
	{
		Cry( "voc_pain" );
		var ragdoll = GetComponent<BodyRagdoll>();
		if ( ragdoll?.Limp ?? false )
		{
			if ( hurt.Push > 0 ) ragdoll.Push( hurt.Place, hurt.Way * hurt.Push );
			return;
		}
		if ( hurt.By == DamagedBy.Melee && hurt.Push > 0 )
		{
			KnockDown( Down )?.Push( hurt.Place, hurt.Way * hurt.Push );
			return;
		}
		if ( hurt.By != DamagedBy.Bullet || _mixed?.Mixer is not { } mixer ) return;
		// Where it was struck: the head above the shoulders, else the hips
		bool head = hurt.Place.z > WorldPosition.z + (_collider?.End.z ?? 60) - 0.25f * M;
		mixer.Act( $"flinch {(head ? "head" : "pelvis")} {Side( hurt.Way )}" );
	}

	/// <summary>An explosion near it, too far to knock it down: it flinches away.</summary>
	public void Flinch( Vector3 way )
	{
		if ( Thing?.Dead ?? true || (GetComponent<BodyRagdoll>()?.Limp ?? false) ) return;
		_mixed?.Mixer?.Act( $"explosion flinch {Side( way, "forwards", "backwards" )}" );
	}

	/// <summary>It goes limp for a while, then gets up.</summary>
	public BodyRagdoll KnockDown( float seconds = Down )
	{
		if ( !_body.IsValid() ) return null;
		var ragdoll = BodyRagdoll.Start( _body, false, seconds );
		if ( ragdoll is null ) return null;
		if ( _collider.IsValid() ) _collider.Enabled = false;
		ragdoll.Rise = GetUp;
		return ragdoll;
	}

	void GetUp( Vector3 at, float heading, bool onBack )
	{
		WorldPosition = at;
		WorldRotation = Rotation.FromYaw( heading );
		if ( _collider.IsValid() ) _collider.Enabled = true;
		_mixed?.Mixer?.Act( onBack ? "back getup" : "fwd getup" );
	}

	void Die( Hurt hurt )
	{
		Cry( hurt.By == DamagedBy.Melee ? "voc_death_scream" : "voc_death" );
		if ( _collider.IsValid() ) _collider.Destroy();
		_held?.Destroy();
		_held = null;
		var ragdoll = BodyRagdoll.Start( _body, true, 0 );
		if ( ragdoll is null )
		{
			// What has no ragdoll is hidden, as Guerrilla does (human_dead 0xACF520)
			GameObject.Destroy();
			return;
		}
		if ( hurt.Push > 0 ) ragdoll.Push( hurt.Place, hurt.Way * hurt.Push );
		// A weapon's Ragdoll_Force_Shoot moves the part it struck, taken as metres a second
		else if ( hurt.Weapon?.Values.Number( "ragdoll_force_shoot" ) is > 0 and var shove ) ragdoll.Nudge( hurt.Place, hurt.Way * shove );
	}

	/// <summary>Its voice, at most every 2 s for pain (human_play_pain_sound, 0xAB1260).</summary>
	void Cry( string line )
	{
		if ( line == "voc_pain" )
		{
			if ( Time.Now < _painAgain ) return;
			_painAgain = Time.Now + 2;
		}
		_ = GuerrillaSounds.Say( Persona, line, WorldPosition + Vector3.Up * 1.6f * M, GameObject );
	}

	protected override void OnDestroy()
	{
		_held?.Destroy();
		_held = null;
	}
}
