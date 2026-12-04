using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>The sounds the player makes: his steps, jumps and landings, his gear and clothes, and those of what he does.</summary>
public sealed class PersonSounds : Component
{
	const float M = GuerrillaPlayer.M;
	/// <summary>How fast one goes who runs, in metres a second.</summary>
	const float RunsFrom = 2.5f;

	public string Character { get; set; } = "rfg_pc";

	/// <summary>Where he hears from.</summary>
	public Vector3 Ear => WorldPosition + Vector3.Up * (_player.IsValid() && _player.Crouching ? 1.05f : 1.575f) * M;

	GuerrillaPlayer _player;
	Footsteps _feet;
	GameObject _ears;
	AnimationClip _clip;
	float _phase, _sinceLeft = 1, _sinceRight = 1;
	bool _jumped, _inAir;
	readonly Dictionary<AnimationClip, float> _acts = new();
	readonly List<(AnimationClip Clip, GuerrillaSound Sound)> _going = new();

	protected override void OnStart()
	{
		_player = GetComponent<GuerrillaPlayer>();
		_ears = new GameObject( GameObject, true, "ears" );
		_ears.AddComponent<AudioListener>().UseCameraDirection = true;
		_ = Load();
	}

	async Task Load()
	{
		_feet = await Footsteps.Of( Character );
		if ( _feet is null ) Log.Warning( $"{Character} has no footsteps" );
	}

	protected override void OnUpdate()
	{
		if ( !_player.IsValid() ) return;
		_ears.WorldPosition = Ear;
		if ( _player.Waiting || _player.Flying ) return;
		JumpAndLand();
		if ( _player.Mixer is { } mixer )
		{
			Step( mixer );
			Act( mixer );
		}
	}

	(string Material, string Shape) Surface => Scene.GetAllComponents<WorldStreamer>().FirstOrDefault()?.SurfaceUnder( WorldPosition ) ?? ("terrain", "solid");

	/// <summary>Plays a sound of his own.</summary>
	void Make( string sound ) => _ = GuerrillaSounds.Play( sound, WorldPosition, GameObject, true );

	void JumpAndLand()
	{
		bool jumps = _player.Jumping, inAir = _player.State != GuerrillaPlayer.States.Standard;
		if ( _feet is not null && jumps && !_jumped )
		{
			Make( _feet.Jumping );
			Make( _feet.JumpOff( Surface ) );
		}
		if ( _feet is not null && _inAir && !inAir )
		{
			Make( _feet.Landing );
			Make( _feet.LandOn( Surface ) );
		}
		_jumped = jumps;
		_inAir = inAir;
	}

	/// <summary>Whether a moment of a clip is between two others, round its end.</summary>
	static bool Passed( float at, float from, float to ) => to >= from ? at > from && at <= to : at > from || at <= to;

	/// <summary>The steps and sounds of the clip that is played most.</summary>
	void Step( AnimationMixer mixer )
	{
		_sinceLeft += Time.Delta;
		_sinceRight += Time.Delta;
		var clip = mixer.Most( out float phase );
		float from = _phase, by = phase - from;
		if ( by < 0 ) by++;
		// One that starts is played from its start; another in step goes on from where the last was
		if ( by > 0.3f ) from = phase < 0.1f ? -1 : phase;
		if ( clip != _clip ) StopOf( _clip );
		(_clip, _phase) = (clip, phase);
		if ( clip is null ) return;

		float speed = _player.Velocity.WithZ( 0 ).Length;
		if ( _feet is not null && speed > 0.2f && !_inAir && !_jumped )
			foreach ( var (at, left) in clip.Steps )
				if ( Passed( at, from, phase ) ) Down( left, speed > RunsFrom && !_player.Crouching );
		Sounds( clip, from, phase );
	}

	void Down( bool left, bool running )
	{
		ref float since = ref left ? ref _sinceLeft : ref _sinceRight;
		if ( since < 0.15f ) return;
		since = 0;
		Make( running ? _feet.Running : _feet.Walking );
		Make( _feet.StepOn( Surface, left, running ) );
	}

	/// <summary>The sounds of what he does.</summary>
	void Act( AnimationMixer mixer )
	{
		var now = mixer.Actions.Select( x => (x.Clip, Phase: x.Time / x.Clip.Length) ).ToList();
		foreach ( var (clip, phase) in now )
		{
			Sounds( clip, _acts.GetValueOrDefault( clip, -1 ), phase );
			_acts[clip] = phase;
		}
		foreach ( var clip in _acts.Keys.ToList() )
		{
			if ( now.Any( x => x.Clip == clip ) ) continue;
			_acts.Remove( clip );
			StopOf( clip );
		}
	}

	void Sounds( AnimationClip clip, float from, float to )
	{
		foreach ( var (at, sound, loops) in clip.Sounds )
			if ( Passed( at, from, to ) )
			{
				if ( loops ) _ = Keep( clip, sound );
				else Make( sound );
			}
	}

	async Task Keep( AnimationClip clip, string name )
	{
		if ( _going.Any( x => x.Clip == clip && !x.Sound.Over ) ) return;
		if ( await GuerrillaSounds.Play( name, WorldPosition, GameObject, true ) is not { } sound ) return;
		if ( this.IsValid() && (clip == _clip || _acts.ContainsKey( clip )) ) _going.Add( (clip, sound) );
		else sound.Stop();
	}

	void StopOf( AnimationClip clip )
	{
		foreach ( var (of, sound) in _going )
			if ( of == clip ) sound.Stop( 0.2f );
		_going.RemoveAll( x => x.Clip == clip );
	}

	protected override void OnDestroy()
	{
		foreach ( var (_, sound) in _going ) sound.Stop( 0.2f );
	}
}
