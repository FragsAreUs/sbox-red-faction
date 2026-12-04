using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>A sound that starts, goes on until it is stopped, and ends: a machine gun's, a horn's.</summary>
public sealed class GuerrillaLoop
{
	const float M = 39.37f;

	readonly List<GuerrillaSound> _going = new();
	GuerrillaSounds.Loop _loop;
	Vector3? _place;
	GameObject _follow;
	bool _own, _over;

	/// <summary>Null if there is none of that name.</summary>
	/// <param name="attack">Whether it is to start with what it starts with.</param>
	public static async Task<GuerrillaLoop> Start( string name, Vector3? place, GameObject follow = null, bool own = false, bool attack = true ) =>
		string.IsNullOrEmpty( name ) ? null : await Start( await GuerrillaSounds.LoopOf( name ), place, follow, own, attack );

	/// <summary>The same of the one a sound is part of.</summary>
	public static async Task<GuerrillaLoop> StartWith( string sound, Vector3? place, GameObject follow = null, bool own = false ) =>
		string.IsNullOrEmpty( sound ) ? null : await Start( await GuerrillaSounds.LoopWith( sound ), place, follow, own, true );

	static async Task<GuerrillaLoop> Start( GuerrillaSounds.Loop loop, Vector3? place, GameObject follow, bool own, bool attack )
	{
		if ( loop is null ) return null;
		var made = new GuerrillaLoop { _loop = loop, _follow = follow, _own = own, _place = loop.Placed ? place : null };
		if ( attack ) await made.Both( loop.Attack, loop.FarAttack );
		float from = loop.Shots > 0 ? loop.Between * Game.Random.Int( 0, loop.Shots - 1 ) : 0;
		_ = made.GoOn( attack && loop.Attack + loop.FarAttack != "" ? loop.Between : 0, from );
		return made;
	}

	async Task GoOn( float after, float from )
	{
		if ( after > 0 ) await GameTask.DelaySeconds( after );
		if ( _over ) return;
		foreach ( var sound in await Both( _loop.Goes, _loop.FarGoes, from ) )
		{
			if ( _over ) sound.Stop( 0 );
			else _going.Add( sound );
		}
	}

	/// <summary>The near one as far as that is heard, and the far one from where its loop is.</summary>
	async Task<List<GuerrillaSound>> Both( string near, string far, float from = 0 )
	{
		var sounds = new List<GuerrillaSound>();
		void Add( GuerrillaSound sound ) { if ( sound is not null ) sounds.Add( sound ); }
		var place = _follow.IsValid() && _place is not null ? _follow.WorldPosition : _place;
		var cues = await GuerrillaSounds.Cues();
		float away = place is { } at ? at.Distance( SoundSystem.Ear ) / M : 0;
		float least = cues.GetValueOrDefault( _loop.FarGoes )?.Min ?? 1e6f, most = cues.GetValueOrDefault( _loop.Goes )?.Max ?? 1;
		var first = near != "" ? GuerrillaSounds.Play( near, place, _follow, _own, from: from ) : null;
		var second = far != "" && place is not null && away >= least ? GuerrillaSounds.Play( far, place, _follow, _own, from: from, rises: away <= most ? most : 0 ) : null;
		if ( first is not null ) Add( await first );
		if ( second is not null ) Add( await second );
		return sounds;
	}

	/// <summary>Ends it.</summary>
	/// <param name="seconds">How long what goes on takes to fade out.</param>
	public void Stop( float seconds = 0.5f )
	{
		if ( _over ) return;
		_over = true;
		foreach ( var sound in _going )
		{
			if ( sound.Place is { } place ) _place = place;
			sound.Stop( seconds );
		}
		_going.Clear();
		_ = Both( _loop.Release, _loop.FarRelease );
	}
}
