using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>The wind's sound: a light, a medium and a heavy one, by how fast it blows, and less the more closed in the listener is.</summary>
public sealed class Wind
{
	/// <summary>A wind's sound, and the speeds in miles an hour it is heard at.</summary>
	sealed class Layer
	{
		public string Name;
		public float From, To;
		public GuerrillaSound Sound;
		public bool Starting;
	}

	const float Loud = 0.6f;

	readonly Layer[] _layers =
	{
		new() { Name = "amb_wea_wind_light", From = 0, To = 49.6f },
		new() { Name = "amb_wea_wind_medium", From = 2.41f, To = 97.99f },
		new() { Name = "amb_wea_wind_heavy", From = 50.13f, To = 100 }
	};

	/// <summary>How one fades out as the next comes in, and how that does.</summary>
	static readonly float[] s_out = { 1, 1, 0.9f, 0.8f, 0.7f, 0.5f, 0.3f, 0.2f, 0.1f, 0, 0 }, s_in = { 0, 0.1f, 0.2f, 0.3f, 0.5f, 0.7f, 0.8f, 0.9f, 1, 1, 1 };

	float _speed = -1, _wanted, _from, _to, _time;

	/// <summary>How fast it blows, in miles an hour.</summary>
	public float Speed => _speed;

	public void Update( WorldStreamer world, float delta )
	{
		if ( !world.IsValid() || world.WindAt( SoundSystem.Ear ) is not { } wind )
		{
			if ( !world.IsValid() ) foreach ( var layer in _layers ) Stop( layer );
			return;
		}
		Blow( wind.Least, wind.Most, delta );
		float open = (GuerrillaSounds.Setting( "maximum_wind_fov", 0.75f ) - Surroundings.Enclosed).Clamp( 0, 1 );
		for ( int n = 0; n < _layers.Length; n++ )
		{
			var layer = _layers[n];
			if ( _speed < layer.From || _speed >= layer.To )
			{
				Stop( layer );
				continue;
			}
			float share = 1;
			if ( n < 2 && _speed >= _layers[n + 1].From ) share = At( s_out, (_speed - _layers[n + 1].From) / (layer.To - _layers[n + 1].From) );
			if ( n > 0 && _speed < _layers[n - 1].To ) share = At( s_in, (_speed - layer.From) / (_layers[n - 1].To - layer.From) );
			if ( n == 0 && _speed / layer.To < 0.26f ) share = At( s_in, _speed / layer.To * 4 );
			float volume = (share * open).Clamp( 0, 1 ) * Loud;
			if ( layer.Sound is { Over: false } ) layer.Sound.Volume = volume;
			else if ( !layer.Starting ) _ = Start( layer, volume );
		}
	}

	/// <summary>A new speed each twenty seconds, at most forty from the last and got to in ten.</summary>
	void Blow( float least, float most, float delta )
	{
		if ( least > most ) (least, most) = (most, least);
		if ( _speed < 0 ) (_speed, _wanted, _time) = ((least + most) / 2, (least + most) / 2, 20);
		_time += delta;
		if ( _time >= 20 )
		{
			_time = 0;
			_from = _speed;
			_to = _from + Game.Random.Float( (least - _speed).Clamp( -40, 0 ), (most - _speed).Clamp( 0, 40 ) );
		}
		if ( _time < 10 ) _wanted = MathX.Lerp( _from, _to, _time / 10 );
		_speed += (_wanted - _speed) * MathF.Min( 1, delta * 30 );
	}

	static float At( float[] curve, float part )
	{
		part = part.Clamp( 0, 1 ) * 10;
		int n = Math.Min( (int)part, 9 );
		return MathX.Lerp( curve[n], curve[n + 1], part - n );
	}

	static async Task Start( Layer layer, float volume )
	{
		layer.Starting = true;
		layer.Sound = await GuerrillaSounds.Play( layer.Name, null, volume: volume );
		// What can't be played isn't asked for each frame
		if ( layer.Sound is null ) await GameTask.DelaySeconds( 5 );
		layer.Starting = false;
	}

	static void Stop( Layer layer )
	{
		layer.Sound?.Stop( 0.2f );
		layer.Sound = null;
	}
}
