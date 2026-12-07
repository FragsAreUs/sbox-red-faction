using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's kill regions: the zones' trigger_regions whose region_type is "kill human" (21 cliffs and 4 minefields) kill whoever comes in
/// (trigger_region_do_frame, Re-Mars-tered 0xAD6600): a minefield sets off mine_killzone at him first (Mine_killzone_explosion, looked up by
/// trigger_region_system_init 0xA1DE70), and the player is killed again each frame he stays inside. Its not_in_mission and not_in_activity flags
/// change nothing here, as there are no missions or activities yet.
/// </summary>
public sealed class ZoneRegions : GameObjectSystem<ZoneRegions>
{
	const float M = 39.37f;

	/// <summary>
	/// A trigger_region's shape: a box (op and bb, its local least and most along right, up, forward) or a sphere (outer_radius), in Guerrilla's
	/// metres. Also a safehouse's area (in_safehouse_area, Re-Mars-tered 0xA3E490).
	/// </summary>
	public sealed class Region
	{
		public Transform Place;
		public bool Sphere;
		public float Radius;
		public Vector3 Least, Most;
		public bool Mine;

		/// <summary>A trigger_region's shape; null for a box without its bb.</summary>
		public static Region Of( ZoneSpawns.Thing thing )
		{
			var region = new Region { Place = thing.Place, Sphere = thing.Text( "trigger_shape" ) == "sphere", Radius = thing.Number( "outer_radius" ) };
			if ( thing.Text( "bb" ) is { Length: 48 } bb )
			{
				var bytes = Convert.FromHexString( bb );
				region.Least = new Vector3( BitConverter.ToSingle( bytes, 0 ), BitConverter.ToSingle( bytes, 4 ), BitConverter.ToSingle( bytes, 8 ) );
				region.Most = new Vector3( BitConverter.ToSingle( bytes, 12 ), BitConverter.ToSingle( bytes, 16 ), BitConverter.ToSingle( bytes, 20 ) );
			}
			else if ( !region.Sphere ) return null;
			return region;
		}

		public bool Holds( Vector3 at )
		{
			if ( Sphere ) return at.Distance( Place.Position ) < Radius * M;
			var local = Place.PointToLocal( at ) / M;
			// s&box's forward, left, up as Guerrilla's right, up, forward
			var game = new Vector3( -local.y, local.z, local.x );
			return game.x >= Least.x && game.x <= Most.x && game.y >= Least.y && game.y <= Most.y && game.z >= Least.z && game.z <= Most.z;
		}
	}

	sealed class Zone
	{
		public ZoneData Data;
		public List<Region> Regions;
	}

	readonly Dictionary<string, Zone> _zones = new();
	readonly Dictionary<GameObject, Vector3> _last = new();
	readonly List<GameObject> _gone = new();
	float _since;

	/// <summary>"rfg_kill_regions 0": the kill regions kill no one.</summary>
	[ConVar( "rfg_kill_regions" )]
	public static bool Kills { get; set; } = true;

	public ZoneRegions( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 8, Update, "Guerrilla's kill regions" );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		if ( !world.IsValid() ) return;
		_since += Time.Delta;
		if ( _since >= 0.5f )
		{
			_since = 0;
			var there = world.Zones.ToList();
			foreach ( var name in _zones.Keys.ToList() )
				if ( !there.Any( x => x.Name == name && x.Data == _zones[name].Data ) ) _zones.Remove( name );
			foreach ( var (name, data) in there )
				if ( !_zones.ContainsKey( name ) ) _ = Begin( _zones[name] = new Zone { Data = data }, name );
		}
		if ( !Kills ) return;

		foreach ( var thing in Scene.GetAllComponents<WorldThing>() )
		{
			if ( thing.Kind is not (ThingKind.Player or ThingKind.Person) ) continue;
			var body = thing.GameObject;
			var at = body.WorldPosition;
			bool seen = _last.TryGetValue( body, out var was );
			_last[body] = at;
			if ( thing.Dead ) continue;
			foreach ( var zone in _zones.Values )
				foreach ( var region in zone.Regions ?? new() )
				{
					if ( !region.Holds( at ) ) continue;
					// The frame he comes in, or each frame for the player
					bool came = !seen || !region.Holds( was );
					if ( !came && thing.Kind != ThingKind.Player ) continue;
					if ( region.Mine && came ) _ = Scene.GetSystem<Explosions>()?.Explode( "mine_killzone", new Transform( at ), null );
					// human_damage( human, 0, -1 ): killed whatever his hit points
					thing.Take( new Hurt( 1e9f, DamagedBy.World, null, at, Vector3.Down ) );
					break;
				}
		}
		foreach ( var body in _last.Keys )
			if ( !body.IsValid() ) _gone.Add( body );
		foreach ( var body in _gone ) _last.Remove( body );
		_gone.Clear();
	}

	async Task Begin( Zone zone, string name )
	{
		var things = await ZoneSpawns.Read( name );
		var regions = new List<Region>();
		foreach ( var thing in things )
		{
			if ( thing.Kind != "trigger_region" || thing.Text( "region_type" ) != "kill human" || thing.Number( "enabled", 1 ) == 0 ) continue;
			if ( Region.Of( thing ) is not { } region ) continue;
			region.Mine = thing.Text( "region_kill_type" ) == "mine";
			regions.Add( region );
		}
		zone.Regions = regions;
	}
}
