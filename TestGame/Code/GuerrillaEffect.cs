using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>One of Guerrilla's effects that runs. What it looks like isn't there yet: so far it is only heard.</summary>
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
	/// <summary>How far its sound is from being heard in full where the listener is, in metres.</summary>
	public float Away => Place.Position.Distance( SoundSystem.Ear ) / M;

	GuerrillaLoop _loop;
	readonly float _volume;
	bool _starting, _heard;

	/// <summary>Starts one.</summary>
	/// <param name="goes">Whether it goes on until it is stopped.</param>
	/// <param name="volume">How loud, times what its sound says.</param>
	public GuerrillaEffect( EffectLists.Kind kind, Transform place, bool goes, float volume = 1 )
	{
		_volume = volume;
		Kind = kind;
		Place = place;
		Goes = goes;
		_ = Begin();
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
		if ( Cue is null && _loop is null && Kind.Visual == "" && !Goes ) Over = true;
	}

	/// <summary>Keeps its sound where it is.</summary>
	public void Update()
	{
		if ( Sound is not null && Kind.SoundFollows ) Sound.Place = Place.Position;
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
	}
}
