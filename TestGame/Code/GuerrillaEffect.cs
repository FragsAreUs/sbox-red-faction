using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>One of Guerrilla's effects that runs: heard, and seen where it is started to be (its particles, lights, coronas and meshes: EffectDrawer).</summary>
public sealed class GuerrillaEffect
{
	const float M = 39.37f;
	const float Fade = 1;

	public EffectLists.Kind Kind { get; }
	/// <summary>Whether it goes on until it is stopped.</summary>
	public bool Goes { get; }
	public Transform Place { get; set; }
	public bool Over { get; private set; }

	/// <summary>The sound it goes on making; null if it makes none or only one that ends.</summary>
	public GuerrillaSounds.Cue Cue { get; private set; }
	public GuerrillaSound Sound { get; private set; }
	/// <summary>Its particles, once read; null while they aren't, or if it isn't seen.</summary>
	public EffectVisual Visual { get; private set; }

	Vector3 _tint = Vector3.One;

	/// <summary>What its colours are multiplied by.</summary>
	public Vector3 Tint
	{
		get => _tint;
		set
		{
			_tint = value;
			if ( Visual is not null ) Visual.Tint = value;
		}
	}
	/// <summary>How far its sound is from being heard in full where the listener is, in metres.</summary>
	public float Away => Place.Position.Distance( SoundSystem.Ear ) / M;

	GuerrillaLoop _loop;
	readonly float _volume;
	bool _starting, _heard;

	/// <summary>Starts one.</summary>
	/// <param name="goes">Whether it goes on until it is stopped.</param>
	/// <param name="volume">How loud, times what its sound says.</param>
	/// <param name="seen">Whether its particles are drawn, its up (Guerrilla's y) the place's up.</param>
	public GuerrillaEffect( EffectLists.Kind kind, Transform place, bool goes, float volume = 1, bool seen = false )
	{
		_volume = volume;
		Kind = kind;
		Place = place;
		Goes = goes;
		_seen = seen && Kind.Visual != "";
		_ = Begin();
		if ( _seen ) _ = Show();
	}

	readonly bool _seen;

	async Task Show()
	{
		var look = await EffectLook.Of( Kind.Visual );
		if ( look is null || Over ) return;
		Visual = Game.ActiveScene?.GetSystem<EffectDrawer>()?.Start( look, Place, Goes );
		if ( Visual is not null ) Visual.Tint = _tint;
	}

	async Task Begin()
	{
		if ( Kind.Sound != "" && (await GuerrillaSounds.Cues()).TryGetValue( Kind.Sound, out var cue ) )
		{
			if ( cue.Loops ) Cue = cue;
			else if ( !Over ) Sound = await GuerrillaSounds.Play( Kind.Sound, Place.Position, volume: _volume );
			if ( Over && Kind.SoundEnds ) Sound?.Stop( Fade );
		}
		if ( Kind.Loop != "" && !Over )
		{
			_loop = await GuerrillaLoop.Start( Kind.Loop, Place.Position );
			if ( Over ) _loop?.Stop();
		}
		// One that only makes a sound that ends is over with it
		if ( Cue is null && _loop is null && !_seen && !Goes ) Over = true;
	}

	/// <summary>Keeps its sound where it is.</summary>
	public void Update()
	{
		if ( Sound is not null && Kind.SoundFollows ) Sound.Place = Place.Position;
		if ( Visual is null ) return;
		Visual.Place = Place;
		// One that ends is over once it is no longer seen and heard
		if ( !Goes && Visual.Over && Cue is null && _loop is null && Sound is null or { Over: true } ) Over = true;
	}

	/// <summary>Whether the sound it goes on making is to be heard now.</summary>
	public void Hear( bool heard )
	{
		if ( Over || Cue is null ) return;
		_heard = heard;
		if ( !heard )
		{
			Sound?.Stop();
			Sound = null;
		}
		else if ( !_starting && Sound is null or { Over: true } ) _ = StartSound();
	}

	async Task StartSound()
	{
		_starting = true;
		Sound = await GuerrillaSounds.Play( Kind.Sound, Place.Position, volume: _volume );
		_starting = false;
		if ( !Over && _heard ) return;
		Sound?.Stop( Fade );
		Sound = null;
	}

	public void Stop()
	{
		if ( Over ) return;
		Over = true;
		if ( Cue is not null || Kind.SoundEnds ) Sound?.Stop( Fade );
		_loop?.Stop();
		if ( Kind.KillsParticles ) Visual?.Kill( Kind.KillFade );
		else Visual?.Stop();
	}
}
