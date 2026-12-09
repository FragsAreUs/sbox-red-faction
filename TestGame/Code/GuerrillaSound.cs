namespace RfgMountTest;

/// <summary>One of Guerrilla's sounds that plays.</summary>
public sealed class GuerrillaSound
{
	const float M = 39.37f;

	public GuerrillaSounds.Cue Cue { get; init; }
	public GuerrillaSounds.Group Group { get; init; }
	public SoundHandle Handle { get; set; }
	public GameObject Follow { get; init; }
	/// <summary>Where it is, null if it is nowhere.</summary>
	public Vector3? Place { get; set; }
	/// <summary>How loud it is to be, times what the lists say.</summary>
	public float Volume { get; set; } = 1;
	/// <summary>The metres it is loudest at, from nothing at its nearest; 0 for none.</summary>
	public float Rises { get; init; }
	/// <summary>How loud it comes out.</summary>
	public float Level { get; private set; } = -1;
	public bool Over => !Handle.IsValid() || !Handle.IsPlaying;

	float _blocked, _blockedIn;

	/// <param name="seconds">How long it takes to fade out.</param>
	public void Stop( float seconds = 0.5f )
	{
		if ( Handle.IsValid() ) Handle.Stop( seconds );
	}

	/// <summary>How loud a sound still is, by how far past its full loudness the distance is.</summary>
	static readonly float[] s_fall = { 1, 0.699f, 0.5229f, 0.398f, 0.3011f, 0.2219f, 0.155f, 0.097f, 0.046f, 0.02f, 0 };

	public static float Fall( float away, float min, float max, bool straight )
	{
		if ( away <= min ) return 1;
		if ( away >= max ) return 0;
		float part = (away - min) / (max - min);
		if ( straight ) return 1 - part;
		int n = Math.Min( (int)(part * 10), 9 );
		return MathX.Lerp( s_fall[n], s_fall[n + 1], part * 10 - n );
	}

	public void Update( float delta )
	{
		// Ours: one that goes on stops with what it followed, which may have been taken away without stopping it
		if ( Cue.Loops && Follow is not null && !Follow.IsValid() )
		{
			Stop( 0.2f );
			return;
		}
		if ( Place is not null && Follow.IsValid() ) Place = Follow.WorldPosition;
		float level = Cue.Gain * Volume * GuerrillaSounds.Volumes[Group.Volume.Clamp( 0, 5 )];
		if ( Place is { } at )
		{
			float away = at.Distance( SoundSystem.Ear ) / M;
			if ( Group.Placed )
			{
				_blockedIn -= delta;
				if ( _blockedIn <= 0 && !Cue.Open )
				{
					_blocked = Surroundings.Blocked( at, Cue.Min, GuerrillaSounds.Setting( "minimum_reverb_fov", 0.75f ) );
					_blockedIn = 0.2f;
				}
				level *= Fall( away, Cue.Min, Cue.Max, Group.Straight );
				level -= MathF.Min( level * GuerrillaSounds.Setting( "max_vol_occlusion", 0.4f ), _blocked * GuerrillaSounds.Setting( "volume_factor", 0.05f ) );
				level *= Behind( at );
				if ( away < Rises ) level *= ((away - Cue.Min) / MathF.Max( Rises - Cue.Min, 0.01f )).Clamp( 0, 1 );
			}
			if ( Handle.IsValid() )
			{
				Handle.Position = at;
				Handle.AirAbsorption = away > GuerrillaSounds.Setting( "distance_lpf_min", 50 );
				float echo = Group.Placed ? Echo( away ) : 0;
				Handle.ReverbEnabled = echo > 0;
				Handle.Reverb = echo;
			}
		}
		// From half as loud, and a tenth each thirtieth of a second
		float step = delta * 3;
		Level = Level < 0 ? level / 2 : level > Level ? MathF.Min( level, Level + step ) : MathF.Max( level, Level - step );
		if ( Handle.IsValid() ) Handle.Volume = Level;
	}

	/// <summary>A little quieter behind the listener.</summary>
	static float Behind( Vector3 at )
	{
		var to = (at - SoundSystem.Ear).WithZ( 0 );
		if ( to.Length < 1 ) return 1;
		float angle = Vector3.GetAngle( SoundSystem.Facing.WithZ( 0 ), to ), from = GuerrillaSounds.Setting( "FrontAngle", 100 );
		return MathX.Lerp( 1, GuerrillaSounds.Setting( "MinimumVolume", 0.95f ), ((angle - from) / (180 - from)).Clamp( 0, 1 ) );
	}

	/// <summary>How much it echoes: only near by and indoors.</summary>
	static float Echo( float away )
	{
		float min = GuerrillaSounds.Setting( "Reverb_Minimum_Distance", 6 ), max = GuerrillaSounds.Setting( "Reverb_Maximum_Distance", 20 );
		if ( Surroundings.Enclosed <= GuerrillaSounds.Setting( "minimum_reverb_fov", 0.75f ) || away >= max ) return 0;
		return (1 - ((away - min) / (max - min)).Clamp( 0, 1 )) * GuerrillaSounds.Setting( "Reverb_Maximum_Effect", 0.5f );
	}
}
