using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>What a vehicle sounds like: its engine's layers by how fast it turns and how hard it works, its wheels, its knocks, its horn.</summary>
public sealed class VehicleSounds : Component
{
	const float M = VehicleShape.M;
	const float IdleRpm = 750;

	/// <summary>A sound that goes on, as loud as it is told to be.</summary>
	sealed class Layer
	{
		public string Name;
		public float Volume, Pitch;
		GuerrillaSound _sound;
		bool _asked;
		float _again;

		public bool Sounds => _sound is not null;

		public void Update( GameObject on, bool own, float fade, float delta )
		{
			_again -= delta;
			if ( Volume <= 0 )
			{
				_sound?.Stop( fade );
				_sound = null;
				return;
			}
			if ( _sound is { Over: true } ) _sound = null;
			if ( _sound is null )
			{
				if ( !_asked && _again <= 0 && Name is not null ) _ = Start( on, own );
				return;
			}
			_sound.Volume = Volume;
			if ( _sound.Handle.IsValid() ) _sound.Handle.Pitch = MathF.Pow( 2, _sound.Cue.Cents / 1200 + Pitch );
		}

		async Task Start( GameObject on, bool own )
		{
			_asked = true;
			// One that can't be heard isn't asked for each frame
			_again = 0.25f;
			var sound = await GuerrillaSounds.Play( Name, on.IsValid() ? on.WorldPosition : null, on, own, Volume );
			_asked = false;
			if ( sound is null ) return;
			if ( Volume > 0 && on.IsValid() ) _sound = sound;
			else sound.Stop( 0.1f );
		}

		public void Stop() => _sound?.Stop( 0.2f );
	}

	/// <summary>One of an engine's.</summary>
	sealed class Range
	{
		public readonly Layer Layer = new();
		public int Slot;
		public float FromRpm, ToRpm, FromVolume, ToVolume, FromPitch, ToPitch;
	}

	GuerrillaVehicle _vehicle;
	readonly List<Range> _on = new(), _off = new();
	readonly List<(float At, float Value)> _onCurve = new(), _offCurve = new();
	readonly Layer _ground = new(), _treads = new(), _brake = new(), _lightBrake = new();
	GuerrillaLoop _horn;
	bool _hornAsked, _ran;
	float _most = 5000, _rpm, _load, _ranFor, _startWait, _topSpeed, _knockAgain, _scrapeAgain, _landAgain, _stress;
	System.Numerics.Vector3 _lastVelocity, _lastSpin;

	protected override void OnStart()
	{
		_vehicle = GetComponent<GuerrillaVehicle>();
		_vehicle.Touched += Touch;
		var name = _vehicle.Data.Values.Text( "foley/engine" )?.ToLowerInvariant() ?? "";
		if ( _vehicle.Data.Of.Engines.TryGetValue( name, out var row ) )
		{
			Read( row, "rpm_onload_range_list", _on );
			Read( row, "rpm_offload_range_list", _off );
			Read( row, "onload_envelope/point", _onCurve );
			Read( row, "offload_envelope/point", _offCurve );
			_startWait = row.Number( "idle_time_start_offset", 250 ) / 1000;
			foreach ( var range in _on ) _most = MathF.Max( range.ToRpm, _most );
		}
		var surface = _vehicle.Data.Of.Surface;
		_ = Name( _ground, surface.Text( "tire_motion_foley" ), "veh_shared_21" );
		_ = Name( _brake, surface.Text( "brake_foley" ), null );
		_ = Name( _lightBrake, surface.Text( "brake_light_foley" ), "veh_shared_20" );
		if ( _vehicle.Data.IsTank ) _ = Name( _treads, "VEH_TREADS_DRIVE_HIGH", "veh_shared_57" );
	}

	/// <param name="other">What it is called where no table the mount reads names it: its bank and number.</param>
	static async Task Name( Layer layer, string name, string other )
	{
		var cues = await GuerrillaSounds.Cues();
		layer.Name = name is not null && cues.ContainsKey( name.ToLowerInvariant() ) ? name : other;
	}

	protected override void OnDestroy()
	{
		foreach ( var range in _on ) range.Layer.Stop();
		foreach ( var range in _off ) range.Layer.Stop();
		foreach ( var layer in new[] { _ground, _treads, _brake, _lightBrake } ) layer.Stop();
		_horn?.Stop();
	}

	static void Read( VehicleData.Row row, string list, List<Range> ranges )
	{
		for ( int k = 0; row.Any( $"{list}/entry/{k}/" ); k++ )
		{
			float F( string name ) => row.Number( $"{list}/entry/{k}/{name}" );
			var sound = row.Text( $"{list}/entry/{k}/sound" );
			var range = new Range
			{
				FromRpm = F( "range_minimums/rpm" ),
				ToRpm = F( "range_maximums/rpm" ),
				FromVolume = F( "range_minimums/volume" ),
				ToVolume = F( "range_maximums/volume" ),
				FromPitch = F( "range_minimums/pitch" ),
				ToPitch = F( "range_maximums/pitch" ),
			};
			range.Layer.Name = sound;
			var upper = sound?.ToUpperInvariant() ?? "";
			range.Slot = upper.Contains( "RPM3" ) ? 3 : upper.Contains( "RPM2" ) ? 2 : upper.Contains( "RPM1" ) ? 1 : 0;
			ranges.Add( range );
		}
	}

	/// <summary>A curve's points; beyond the last it is all or nothing, by which that is nearer to.</summary>
	static void Read( VehicleData.Row row, string path, List<(float At, float Value)> curve )
	{
		foreach ( var point in row.All( path ) )
		{
			var words = point.Split( ',' );
			if ( words.Length < 2 ) continue;
			float F( int n ) => float.TryParse( words[n], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value ) ? value : 0;
			curve.Add( (F( 0 ), F( 1 )) );
		}
		if ( curve.Count > 0 && curve[^1].At < 1 ) curve.Add( (1, curve[^1].Value > 0.5f ? 1 : 0) );
	}

	static float At( List<(float At, float Value)> curve, float at )
	{
		for ( int n = 1; n < curve.Count; n++ )
			if ( at < curve[n].At ) return MathX.Lerp( curve[n - 1].Value, curve[n].Value, curve[n].At > curve[n - 1].At ? (at - curve[n - 1].At) / (curve[n].At - curve[n - 1].At) : 1 );
		return curve.Count > 0 ? curve[^1].Value : 0;
	}

	protected override void OnUpdate()
	{
		if ( _vehicle.Dynamics is not { } dynamics ) return;
		float delta = MathF.Min( Time.Delta, 0.1f );
		bool runs = dynamics.EngineRuns;
		if ( runs != _ran )
		{
			_ran = runs;
			_ranFor = _topSpeed = 0;
			_rpm = IdleRpm;
			_load = 0;
			if ( !_vehicle.Waiting ) _ = GuerrillaSounds.Play( _vehicle.Data.Values.Text( runs ? "foley/engine_start" : "foley/engine_off" ), WorldPosition, GameObject, runs );
		}
		if ( runs ) _ranFor += delta;
		if ( _vehicle.Walker is { } walker )
		{
			WalkerEngine( walker, runs && _ranFor >= _startWait, delta );
			return;
		}
		Engine( dynamics, runs && _ranFor >= _startWait, delta );
		Wheels( dynamics, delta );
		_knockAgain -= delta;
		_scrapeAgain -= delta;
		_landAgain -= delta;
	}

	protected override void OnFixedUpdate()
	{
		if ( _vehicle.Dynamics is { } dynamics && !_vehicle.Waiting && _vehicle.Walker is null ) Land( dynamics, Time.Delta );
	}

	/// <summary>
	/// A walker's engine (vehicle_audio_engine_update RM 0xB968D0): its RPM is how fast its sphere goes, in metres a second, times 10 / 6.5 (its
	/// engine's ranges go 0 to 9), with no floor; its load goes up 1 a second while it wants to go faster than it does by over 0.05 m/s or rises
	/// faster than 0.5 m/s, else down 1 a second. Nothing of a car's: no tyres, brakes, gears, horn, landing or impacts. Ours: its jets' load not yet.
	/// </summary>
	void WalkerEngine( WalkerBody walker, bool sounds, float delta )
	{
		var velocity = _vehicle.Velocity / VehicleShape.M;
		float speed = velocity.Length;
		bool works = walker.Wanted > velocity.WithZ( 0 ).Length + 0.05f || velocity.z > 0.5f;
		_walkerLoad = (_walkerLoad + (works ? delta : -delta)).Clamp( 0, 1 );
		// As the game's sounds, 30 times a second
		_rpm += (speed * 10 / 6.5f - _rpm) * (1 - MathF.Pow( 0.75f, delta * 30 ));
		_load += (_walkerLoad - _load) * (1 - MathF.Pow( 0.88f, delta * 30 ));
		float on = _load <= 0 ? 0 : _load >= 1 ? 1 : At( _onCurve, _load ), off = _load >= 1 ? 0 : At( _offCurve, MathF.Max( 0, _load ) );
		foreach ( var range in _off ) Set( _off, range, sounds ? off : 0, delta );
		foreach ( var range in _on )
		{
			bool alone = off == 0 || !_off.Any( x => x.Slot == range.Slot && x.Layer.Volume > 0 );
			Set( _on, range, sounds ? alone ? 1 : on : 0, delta );
		}
	}

	float _walkerLoad;

	void Engine( VehicleDynamics dynamics, bool sounds, float delta )
	{
		var v = _vehicle.Data.Values;
		float mph = dynamics.Mph, max = dynamics.MaxSpeed, most = v.Number( "engine/max_rpm", 5000 );
		float rpm = dynamics.Rpm;
		// At its fastest it goes on up for a while
		_topSpeed = mph >= max - 2 && dynamics.Accelerator >= 0.9f ? _topSpeed + delta : 0;
		if ( _topSpeed > 0 ) rpm += (most - rpm) * (_topSpeed / 6).Clamp( 0, 1 );
		if ( !dynamics.OnGround ) rpm += MathF.Max( 0, MathF.Min( most * 0.25f, most - rpm ) );
		if ( dynamics.Gear == 2 ) rpm *= 0.88f;
		else if ( dynamics.Gear == 3 ) rpm *= 0.76f;
		float load = (mph / max).Clamp( 0, 1 ) * 0.33f + dynamics.Accelerator * 0.67f;
		if ( !dynamics.OnGround ) load *= 0.2f;
		// It works harder right after it is started
		load = MathF.Max( load, 1 - (_ranFor / 7.5f).Clamp( 0, 1 ) );
		if ( rpm > _most - 1 ) (rpm, load) = (_most - 1, 1);

		// As the game's sounds, 30 times a second
		_rpm += (MathF.Max( rpm, IdleRpm ) - _rpm) * (1 - MathF.Pow( 0.75f, delta * 30 ));
		_load += (load - _load) * (1 - MathF.Pow( 0.88f, delta * 30 ));

		float on = _load <= 0 ? 0 : _load >= 1 ? 1 : At( _onCurve, _load ), off = _load >= 1 ? 0 : At( _offCurve, MathF.Max( 0, _load ) );
		foreach ( var range in _off ) Set( _off, range, sounds ? off : 0, delta );
		foreach ( var range in _on )
		{
			// Alone it is as loud as ever
			bool alone = off == 0 || !_off.Any( x => x.Slot == range.Slot && x.Layer.Volume > 0 );
			Set( _on, range, sounds ? alone ? 1 : on : 0, delta );
		}
	}

	void Set( List<Range> all, Range range, float scale, float delta )
	{
		float volume = 0;
		if ( scale > 0 && _rpm >= range.FromRpm && _rpm <= range.ToRpm )
		{
			float part = range.ToRpm > range.FromRpm ? (_rpm - range.FromRpm) / (range.ToRpm - range.FromRpm) : 0;
			volume = MathX.Lerp( range.FromVolume, range.ToVolume, part ) * Crossed( all, range ) * scale;
			// Standing still it is always as it is
			range.Layer.Pitch = range.Slot == 0 ? 0 : MathX.Lerp( range.FromPitch, range.ToPitch, part ).Clamp( -1, 1 );
		}
		range.Layer.Volume = volume.Clamp( 0, 1 );
		range.Layer.Update( GameObject, true, 0.2f, delta );
	}

	static readonly float[] s_goes = { 1, 1, 0.9f, 0.8f, 0.7f, 0.5f, 0.3f, 0.2f, 0.1f, 0, 0 }, s_comes = { 0, 0.1f, 0.2f, 0.3f, 0.5f, 0.7f, 0.8f, 0.9f, 1, 1, 1 };

	/// <summary>How loud one is where the one before or after it sounds as well.</summary>
	float Crossed( List<Range> all, Range range )
	{
		int n = all.IndexOf( range );
		static float Curve( float[] curve, float part )
		{
			int k = Math.Min( (int)(part * 10), 9 );
			return MathX.Lerp( curve[k], curve[k + 1], part * 10 - k );
		}
		if ( n > 0 && _rpm < all[n - 1].ToRpm ) return Curve( s_comes, ((_rpm - range.FromRpm) / MathF.Max( 1, all[n - 1].ToRpm - range.FromRpm )).Clamp( 0, 1 ) );
		if ( n + 1 < all.Count && _rpm >= all[n + 1].FromRpm ) return Curve( s_goes, ((_rpm - all[n + 1].FromRpm) / MathF.Max( 1, range.ToRpm - all[n + 1].FromRpm )).Clamp( 0, 1 ) );
		return 1;
	}

	void Wheels( VehicleDynamics dynamics, float delta )
	{
		float T( string name, float without ) => _vehicle.Data.Of.Tweaks.Number( name, without );
		bool own = _vehicle.Driver.IsValid();
		float speed = dynamics.Velocity.Length(), spin = 0, slip = 0;
		foreach ( var wheel in dynamics.Wheels )
		{
			if ( wheel.Ground is null ) continue;
			spin = MathF.Max( spin, MathF.Abs( wheel.Spin * wheel.Radius ) );
			slip = MathF.Min( slip, wheel.ForwardSlip );
		}
		bool moves = own && dynamics.OnGround && (speed > T( "automobile_motion_effect_min_vehicle_velocity", 5 ) || spin > T( "automobile_motion_effect_min_wheel_velocity", 1 ));
		_ground.Volume = moves ? (speed / T( "automobile_motion_foley_full_volume_wheel_velocity", 25 )).Clamp( 0, 1 ) : 0;
		_treads.Volume = _ground.Volume;
		// Locked wheels
		bool brakes = own && slip <= -T( "automobile_min_forward_slip_velocity", 3 ) && dynamics.ForwardSpeed > 5;
		float loud = (-slip / T( "automobile_brake_max_volume_velocity", 15 )).Clamp( 0, 1 );
		bool light = -slip < T( "automobile_light_brake_max_slip_velocity", 9 );
		_brake.Volume = brakes && !light ? loud : 0;
		_lightBrake.Volume = brakes && light ? loud : 0;
		float fade = dynamics.Reversing ? 0.65f : 0.5f;
		foreach ( var layer in new[] { _ground, _treads, _brake, _lightBrake } ) layer.Update( GameObject, false, fade, delta );
	}

	/// <summary>
	/// It comes down on its wheels: heard as the strain on it is over its most, and the camera of the player in it shakes as hard as it sounds
	/// (vehicle_camera_shake_play_land and _land_soft, RM 0xB66C80 and 0xB66CC0, called by automobile_handle_chassis_sounds with the sound's volume,
	/// only while the local player is in it: human_in_vehicle).
	/// </summary>
	void Land( VehicleDynamics dynamics, float time )
	{
		if ( time <= 0 ) return;
		float T( string name, float without ) => _vehicle.Data.Of.Tweaks.Number( name, without );
		float stress = (dynamics.Spin - _lastSpin).Length() / time * T( "vehicle_chassis_angular_stress_scale", 0.5f ) + MathF.Abs( dynamics.Velocity.Y - _lastVelocity.Y ) / time * T( "vehicle_chassis_linear_stress_scale", 0.5f );
		bool up = _lastVelocity.Y > 0;
		(_lastVelocity, _lastSpin) = (dynamics.Velocity, dynamics.Spin);
		float last = _stress;
		_stress = stress;
		if ( stress >= last || _landAgain > 0 ) return;
		float low = T( "vehicle_chassis_minimum_impact_low", 10 ), high = T( "vehicle_chassis_minimum_impact_high", 60 );
		if ( last < low ) return;
		bool soft = last < high || up;
		float volume = soft ? (last / high).Clamp( 0.2f, 1 ) : (last / T( "vehicle_chassis_maximum_impact_high", 200 )).Clamp( 0.6f, 1 );
		_ = GuerrillaSounds.Play( _vehicle.Data.Values.Text( soft ? "foley/chassis_land_low" : "foley/chassis_land_high" ), WorldPosition, GameObject, volume: volume );
		if ( PlayerIn ) CameraShakes.Start( Scene, soft ? "vehicle_jump_land_soft" : "vehicle_jump_land", volume );
		_landAgain = 0.15f;
	}

	/// <summary>Whether the player is in it.</summary>
	bool PlayerIn => _vehicle.Driver.IsValid() && _vehicle.Driver.Drives;

	/// <summary>
	/// It ran into something, or broke what it ran into (<see cref="GuerrillaVehicle.Touched"/>). Ours: the camera of the player in it shakes as for a landing,
	/// harder the faster it hit; Guerrilla shakes it for none of its collisions, only as it lands, goes fast, brakes, shifts or burns.
	/// </summary>
	void Touch( Vector3 place, float into, float along )
	{
		if ( _vehicle.Walker is not null ) return;
		var v = _vehicle.Data.Values;
		if ( into >= 2.5f && _knockAgain <= 0 )
		{
			_ = GuerrillaSounds.Play( v.Text( into >= 10 ? "foley/high_impact" : "foley/low_impact" ), place );
			if ( PlayerIn ) CameraShakes.Start( Scene, into >= 10 ? "vehicle_jump_land" : "vehicle_jump_land_soft", (into / 10).Clamp( 0.3f, 1 ) );
			_knockAgain = 0.25f;
		}
		if ( along >= 2 && _scrapeAgain <= 0 )
		{
			_ = GuerrillaSounds.Play( v.Text( "foley/scraping" ), place );
			_scrapeAgain = 0.15f;
		}
	}

	public void Horn( bool on )
	{
		if ( on == _hornAsked ) return;
		_hornAsked = on;
		if ( on ) _ = Honk();
		else
		{
			_horn?.Stop();
			_horn = null;
		}
	}

	async Task Honk()
	{
		var front = WorldPosition + WorldRotation.Forward * _vehicle.Shape.Parts.Select( x => x.Place.Position.x ).DefaultIfEmpty().Max() / 4;
		var horn = await GuerrillaLoop.Start( _vehicle.Data.Values.Text( "foley/horn_loop" ), front, GameObject );
		if ( _hornAsked && this.IsValid() && _horn is null ) _horn = horn;
		else horn?.Stop();
	}
}
