using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's ladders: the zones' <c>ladder</c> objects (172, each a child of an rfg_mover, its building), where the zone puts them. A ladder is an
/// invisible volume: what is seen is its building's own mesh. Its height is its ladder_rungs times a rung (Rung); it is climbed by walking into it
/// (LadderClimber). Taken away when its zone goes.
/// </summary>
public sealed class Ladders : GameObjectSystem<Ladders>
{
	const float M = 39.37f;

	/// <summary>A rung's height in metres (ladder::get_local_bbox, Re-Mars-tered 0xA12870, and ladder_compute_current_rung 0xA36A70).</summary>
	public const float Rung = 0.25f;

	/// <summary>
	/// Past this share of its building destroyed, a ladder is switched off; at none it is switched on again; between the two it stays as it was
	/// (Guerrilla's 0.025, the float at RM 0x1694500, read by ladder_building_damaged_callback 0xA36B10).
	/// </summary>
	const float OffPast = 0.025f;

	/// <summary>A ladder a zone places.</summary>
	public sealed class Ladder
	{
		public string Zone;
		public uint Handle, Building;
		/// <summary>Its place: its origin is its foot, its up the way up it; one climbs it from behind, facing its forward (the way onto the roof).</summary>
		public Transform Place;
		public int Rungs;
		/// <summary>Whether it is its building's first ladder: Guerrilla's damage rule switches only that one.</summary>
		public bool First;
		/// <summary>Whether it can be climbed (ladder::set_enabled, RM 0xA12900; LADDER_ENABLED).</summary>
		public bool Enabled = true;
		/// <summary>Who is on it (ladder::set_in_use, RM 0xA069B0).</summary>
		public GuerrillaPlayer User;

		/// <summary>Its height in metres.</summary>
		public float Height => Rungs * Rung;
		public Vector3 Foot => Place.Position;
		public Vector3 Top => Place.Position + Place.Rotation.Up * Height * M;
	}

	sealed class Zone
	{
		public ZoneData Data;
		public List<Ladder> Ladders;
		/// <summary>Its buildings by handle: their place among the zone's things.</summary>
		public Dictionary<uint, int> Buildings;
	}

	readonly Dictionary<string, Zone> _zones = new();
	float _since;

	/// <summary>"rfg_ladders_shown 1" draws each ladder's box, green when it can be climbed, red when not.</summary>
	[ConVar( "rfg_ladders_shown" )]
	public static bool Shown { get; set; }

	public Ladders( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 8, Update, "Guerrilla's ladders" );
	}

	/// <summary>The ladders there are now.</summary>
	public IEnumerable<Ladder> All
	{
		get
		{
			foreach ( var zone in _zones.Values )
				foreach ( var ladder in zone.Ladders ?? new() ) yield return ladder;
		}
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		if ( Shown ) Draw();
		_since += Time.Delta;
		if ( _since < 0.5f ) return;
		_since = 0;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>().ToList() ) player.GetOrAddComponent<LadderClimber>();
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var there = world.IsValid() ? world.Zones.ToList() : new();
		foreach ( var (name, zone) in _zones.ToList() )
		{
			if ( there.Any( x => x.Name == name && x.Data == zone.Data ) ) continue;
			// One on a ladder of a zone that goes lets go of it
			foreach ( var ladder in zone.Ladders ?? new() ) ladder.Enabled = false;
			_zones.Remove( name );
		}
		foreach ( var (name, data) in there )
			if ( !_zones.ContainsKey( name ) )
			{
				_zones[name] = new Zone { Data = data };
				_ = Begin( name, data );
			}
		if ( world.IsValid() ) Damaged( world );
	}

	async Task Begin( string name, ZoneData data )
	{
		var things = await ZoneSpawns.Read( name );
		if ( !_zones.TryGetValue( name, out var zone ) || zone.Data != data ) return;
		var ladders = new List<Ladder>();
		var buildings = new HashSet<uint>();
		foreach ( var thing in things )
		{
			if ( !thing.Kind.Equals( "ladder", StringComparison.OrdinalIgnoreCase ) || thing.Text( "ladder_rungs" ) is not { Length: 8 } rungs ) continue;
			ladders.Add( new Ladder
			{
				Zone = name,
				Handle = thing.Handle,
				Building = thing.Parent,
				Place = thing.Place,
				Rungs = BitConverter.ToInt32( Convert.FromHexString( rungs ) ),
				// Ours: the first of a building's ladders in the zone's file stands for the first in its chain of children (one building of 171 has two)
				First = buildings.Add( thing.Parent ),
			} );
		}
		zone.Buildings = new();
		for ( int n = 0; n < data.Things.Count; n++ )
			if ( buildings.Contains( data.Things[n].Handle ) ) zone.Buildings.TryAdd( data.Things[n].Handle, n );
		zone.Ladders = ladders;
	}

	/// <summary>
	/// Guerrilla's rule for a damaged building (ladder_building_damaged_callback, RM 0xA36B10): its first ladder is switched on when it is whole and off
	/// once more than OffPast of it is destroyed; in between it stays as it was. Its move type is always RFGM_FIXED here (all 172 of Guerrilla's).
	/// Ours: Guerrilla runs it on the building's damage event; here every half second, with the share of the building's weight that is lost for its
	/// percent_destroyed.
	/// </summary>
	void Damaged( WorldStreamer world )
	{
		foreach ( var (name, zone) in _zones )
		{
			if ( zone.Ladders is null ) continue;
			foreach ( var ladder in zone.Ladders )
			{
				if ( !ladder.First ) continue;
				float lost = zone.Buildings.TryGetValue( ladder.Building, out int n ) ? world.StructureOf( name, n )?.LostShare ?? 0 : 0;
				if ( lost == 0 ) ladder.Enabled = true;
				else if ( lost > OffPast ) ladder.Enabled = false;
			}
		}
	}

	void Draw()
	{
		foreach ( var ladder in All )
		{
			var (low, high) = LadderClimber.Box( ladder );
			var corners = new List<Vector3>();
			foreach ( float x in new[] { low.x, high.x } )
				foreach ( float y in new[] { low.y, high.y } )
					foreach ( float z in new[] { low.z, high.z } ) corners.Add( ladder.Place.PointToWorld( new Vector3( x, y, z ) * M ) );
			var colour = ladder.Enabled ? Color.Green : Color.Red;
			for ( int a = 0; a < 8; a++ )
				for ( int b = a + 1; b < 8; b++ )
					if ( ((a ^ b) & ((a ^ b) - 1)) == 0 ) Scene.DebugOverlay.Line( corners[a], corners[b], colour, 0, default, false );
		}
	}

	/// <summary>Lists the ladders within 300 m of the player, nearest first.</summary>
	[ConCmd( "rfg_ladders" )]
	public static void List()
	{
		var scene = Game.ActiveScene;
		if ( scene?.GetSystem<Ladders>() is not { } system || scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault() is not { } player ) return;
		var at = player.WorldPosition;
		var near = system.All.Where( x => x.Foot.Distance( at ) < 300 * M ).OrderBy( x => x.Foot.Distance( at ) ).ToList();
		Log.Info( $"{system.All.Count()} ladders in {system._zones.Count} zones; {near.Count} within 300 m" );
		foreach ( var ladder in near.Take( 20 ) )
			Log.Info( $"  {ladder.Zone} {ladder.Handle:X8} on {ladder.Building:X8}: {ladder.Rungs} rungs ({ladder.Height} m), {ladder.Foot.Distance( at ) / M:0} m away{(ladder.Enabled ? "" : ", off")}" );
	}

	/// <summary>
	/// Puts the player 1.5 m out from the foot of the nearest ladder, or of the one with this many-th nearest (from 1), on its climbing side (its back:
	/// one climbs it facing its forward), facing it.
	/// </summary>
	[ConCmd( "rfg_ladder_go" )]
	public static void Go( int nth = 1 )
	{
		var scene = Game.ActiveScene;
		if ( scene?.GetSystem<Ladders>() is not { } system || scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault() is not { } player ) return;
		var at = player.WorldPosition;
		if ( system.All.OrderBy( x => x.Foot.Distance( at ) ).Skip( Math.Max( nth, 1 ) - 1 ).FirstOrDefault() is not { } ladder ) return;
		var forward = ladder.Place.Rotation.Forward.WithZ( 0 ).Normal;
		player.PutAt( ladder.Foot - forward * 1.5f * M + Vector3.Up * 0.2f * M );
		player.WorldRotation = Rotation.FromYaw( forward.EulerAngles.yaw );
		Log.Info( $"At {ladder.Zone} {ladder.Handle:X8}: {ladder.Rungs} rungs ({ladder.Height} m)" );
	}
}
