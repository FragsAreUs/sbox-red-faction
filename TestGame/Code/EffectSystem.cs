using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Runs Guerrilla's effects on what is loaded of its world, and has the nearest of each sound heard.</summary>
public sealed class EffectSystem : GameObjectSystem<EffectSystem>
{
	/// <summary>How often it is worked out which are heard, in seconds.</summary>
	const float Each = 0.25f;
	/// <summary>One that is heard already counts as this much nearer.</summary>
	const float Keeps = 0.9f;

	sealed class Zone
	{
		public ZoneData Data;
		public List<EffectHost> Hosts = new();
		public List<GuerrillaEffect> Placed = new();
	}

	readonly Dictionary<string, Zone> _zones = new();
	readonly HashSet<EffectHost> _started = new();
	readonly Kiosks _kiosks = new();
	EffectLists _lists;
	string _edition;
	float _since;

	/// <summary>Whether what only runs at night does.</summary>
	public bool Night { get; set; }

	public EffectSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 5, Update, "Guerrilla's effects" );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		if ( _edition != Edition.Ident ) _ = Read();
		if ( _lists is null ) return;
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var there = world.IsValid() ? world.Zones.ToList() : new();
		foreach ( var (name, zone) in _zones.ToList() )
		{
			if ( there.Any( x => x.Name == name && x.Data == zone.Data ) ) continue;
			Stop( zone );
			_zones.Remove( name );
		}
		foreach ( var (name, data) in there )
			if ( !_zones.ContainsKey( name ) ) _zones[name] = Begin( name, data );

		foreach ( var (name, zone) in _zones )
			foreach ( var host in zone.Hosts )
			{
				if ( !host.Ready ) continue;
				if ( _started.Add( host ) ) host.Start( Night );
				// Only what is loose ever is elsewhere
				if ( host.Thing.Prop is null ) continue;
				if ( world.WhereIs( name, host.Number ) is { } where ) host.Update( where.Place, Time.Delta );
				else host.Stop();
			}
		var kiosks = new List<EffectHost>();
		foreach ( var zone in _zones.Values ) kiosks.AddRange( zone.Hosts.Where( x => x.Thing.Kiosk && x.Ready ) );
		_kiosks.Update( _lists, kiosks, Scene );

		_since += Time.Delta;
		if ( _since < Each ) return;
		_since = 0;
		Hear();
	}

	async Task Read()
	{
		_edition = Edition.Ident;
		_lists = null;
		_lists = await EffectLists.Read();
	}

	Zone Begin( string name, ZoneData data )
	{
		var zone = new Zone { Data = data };
		for ( int n = 0; n < data.Things.Count; n++ )
		{
			var thing = data.Things[n];
			var effects = _lists.Things.GetValueOrDefault( thing.Kind );
			if ( effects is not null || thing.Kiosk ) zone.Hosts.Add( new EffectHost( _lists, name, n, thing, effects ?? new() ) );
		}
		foreach ( var effect in data.Effects )
			zone.Placed.Add( new GuerrillaEffect( new EffectLists.Kind( effect.Visual, effect.Visual, effect.Sound, effect.Loop, true, true, true ), effect.Place, effect.Goes ) );
		return zone;
	}

	void Stop( Zone zone )
	{
		foreach ( var host in zone.Hosts )
		{
			host.Stop();
			_started.Remove( host );
		}
		foreach ( var effect in zone.Placed ) effect.Stop();
	}

	IEnumerable<GuerrillaEffect> Running()
	{
		foreach ( var zone in _zones.Values )
		{
			foreach ( var effect in zone.Placed )
				if ( !effect.Over ) yield return effect;
			foreach ( var host in zone.Hosts )
				foreach ( var slot in host.Slots )
					if ( slot.Effect is { Over: false } ) yield return slot.Effect;
		}
	}

	/// <summary>Of each sound that goes on, as many as may play at once: the nearest.</summary>
	void Hear()
	{
		foreach ( var same in Running().Where( x => x.Cue is not null ).GroupBy( x => x.Cue ) )
		{
			int left = same.Key.MostAtOnce > 0 ? same.Key.MostAtOnce : int.MaxValue;
			foreach ( var effect in same.OrderBy( x => x.Sound is { Over: false } ? x.Away * Keeps : x.Away ) )
				effect.Hear( left-- > 0 && (same.Key.Flat || effect.Away < same.Key.Max) );
		}
	}

	/// <summary>"rfg_effects" lists what runs near by and what of it is heard.</summary>
	[ConCmd( "rfg_effects" )]
	public static void List()
	{
		if ( Game.ActiveScene?.GetSystem<EffectSystem>() is not { } system ) return;
		var running = system.Running().ToList();
		Log.Info( $"{running.Count} effects run on {system._started.Count} things, {running.Count( x => x.Sound is { Over: false } )} of them are heard; kiosks: {system._kiosks}" );
		foreach ( var effect in running.OrderBy( x => x.Away ).Take( 20 ) )
			Log.Info( $"{effect.Away:0} m {effect.Kind.Name} sound {effect.Kind.Sound}{(effect.Sound is { Over: false } sound ? $", volume {sound.Level:0.00}" : "")}" );
	}

	public override void Dispose()
	{
		foreach ( var zone in _zones.Values ) Stop( zone );
		_kiosks.Dispose();
		base.Dispose();
	}
}
