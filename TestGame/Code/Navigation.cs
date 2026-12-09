using System.Threading.Tasks;
using GeoMod.Formats;
using GeoMod.Guerrilla;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// How Guerrilla's people find their way: each zone's people's mesh (its terrain file's nav cells, ground level, the ground under buildings and
/// walls switched off) and its navpoints (the ways along wall tops, up stairs and ladders and through doors, mostly a building's), searched as
/// rfg_pf_pathfind does (RM 0xB1B330). Everything here is in Guerrilla's metres and axes (right, up, forward); <see cref="FromWorld"/> and
/// <see cref="World"/> turn places to and from s&amp;box's. The research is in the shared notes, nav-research*.md.
/// </summary>
public sealed partial class Navigation : GameObjectSystem<Navigation>
{
	const float M = 39.37f;

	/// <summary>A place in s&amp;box's units in Guerrilla's metres and axes.</summary>
	public static Vec3 FromWorld( Vector3 v ) => new( -v.y / M, v.z / M, v.x / M );
	/// <summary>A place in Guerrilla's metres and axes in s&amp;box's.</summary>
	public static Vector3 World( Vec3 v ) => GeoMod.Units.Point( v );

	/// <summary>
	/// One of a zone's navpoints (navpoint, 252 bytes in Guerrilla): its place, type, radius and links (at most 10, made both ways:
	/// link_navpoints RM 0xA1A400), what each link was switched off by and its set, the piece of the network it is in (navpoint +0xE8).
	/// </summary>
	public sealed class NavPoint
	{
		public uint Handle, Parent;
		public string Zone;
		public Vec3 Pos;
		/// <summary>_navpoint_type: 10 path, 11 transition, 12 ladder transition, 13 ladder, 14 stairs, 15 jump, 16 leap over, 17-21 holes.</summary>
		public int Type;
		/// <summary>A path door (23) or transition door (24) is read as a path or transition with this (navpoint::serialize RM 0xAAA237).</summary>
		public bool Door;
		public float Radius;
		public readonly List<NavPoint> Links = new();
		/// <summary>For each link, what switched it off, as bits of navpoint_disabled_by_reason: 1 destruction, 2 safehouse, 4 blocked, 8 console.</summary>
		public readonly List<byte> LinkOff = new();
		/// <summary>What switched it off (navpoint +0xE7): the same bits.</summary>
		public byte Off;
		public int Set;
		/// <summary>The people's cell it stands on, for those that join the network to the mesh (<see cref="OnCell"/>); -1 none.</summary>
		public int Cell = -1;
		/// <summary>Gone with its building.</summary>
		public bool Deleted;
		internal uint[] Wanted;
		// A search's
		internal int Session;
		internal float G;
		internal bool Closed;
		internal NavPoint Prev;

		public bool Transition => Type is 11 or 12 or 15 or 16 or 21;
	}

	/// <summary>A zone's people's mesh and navpoints while it is in.</summary>
	sealed class Zone
	{
		public string Name;
		public ZoneData Data;
		public int Slot;
		public Vec3[] Vertices;
		public NavigationCell[] Cells;
		/// <summary>Each cell's edge (cell × 3 + edge): the cell across it, as a reference (<see cref="Ref"/>), -1 none; filled across zones as they come.</summary>
		public int[] Across;
		public (int Cell, int Edge)[] Outer;
		public float[] Low, High;
		/// <summary>The cells over each square of the grid (<see cref="Square"/>), by their boxes.</summary>
		public Dictionary<long, List<int>> Grid;
		/// <summary>The navpoints on each cell (nav_cell +0x0C and navpoint +0xF8 in Guerrilla), by the cell's number.</summary>
		public readonly Dictionary<int, List<NavPoint>> Attached = new();
		public List<NavPoint> Points = new();
		public ZoneHeights Heights;
		public float CornerX, CornerZ;
		// A search's, each cell's
		public int[] Session;
		public float[] G, H;
		public Vec3[] Arrival;
		public int[] ArrivalEdge;
		public bool[] Closed;
	}

	const float GridSize = 8;
	static long Square( int x, int z ) => (long)x << 32 | (uint)z;

	readonly Zone[] _slots = new Zone[64];
	readonly Dictionary<string, Zone> _zones = new();
	readonly HashSet<string> _loading = new();
	/// <summary>Every navpoint in, by its handle.</summary>
	readonly Dictionary<uint, NavPoint> _points = new();
	int _nextSet = 1;

	/// <summary>A cell's reference: its zone's slot and its number.</summary>
	static int Ref( int slot, int cell ) => slot << 16 | cell;
	Zone ZoneOf( int cell ) => _slots[cell >> 16];
	static int Index( int cell ) => cell & 0xFFFF;

	public NavigationCell CellOf( int cell ) => ZoneOf( cell ).Cells[Index( cell )];
	public int Across( int cell, int edge ) => ZoneOf( cell ).Across[Index( cell ) * 3 + edge];
	public Vec3 Corner( int cell, int k )
	{
		var zone = ZoneOf( cell );
		return zone.Vertices[zone.Cells[Index( cell )].Corner( k )];
	}

	public Navigation( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 5, Update, "Guerrilla's navigation" );
		// Once, by a static method: a system listening itself would keep its scene alive after it ends
		if ( !s_listening ) WorldBuilding.PiecesOff += Broke;
		s_listening = true;
	}

	static bool s_listening;

	/// <summary>Pieces came off a building: the scene it is in hears of it.</summary>
	static void Broke( WorldBuilding building, List<int> pieces )
	{
		if ( Game.ActiveScene?.GetSystem<Navigation>() is { } navigation ) navigation.PiecesOff( building, pieces );
	}

	float _since;

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		Limiter();
		Ruins();
		Hulls();
		Draw();
		_since += Time.Delta;
		if ( _since < 0.5f ) return;
		_since = 0;
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var there = world.IsValid() ? world.Zones.ToList() : new();
		foreach ( var (name, zone) in _zones.ToList() )
			if ( !there.Any( x => x.Name == name && x.Data == zone.Data ) ) Unload( zone );
		foreach ( var (name, data) in there )
			if ( !_zones.ContainsKey( name ) && _loading.Add( name ) ) _ = Load( name, data );
	}

	/// <summary>A zone's mesh and navpoints, read on another thread and joined to those in here (rfg_pf_instantiate RM 0xB08D50).</summary>
	async Task Load( string name, ZoneData data )
	{
		try
		{
			if ( await Sandbox.Mounting.Directory.Mount( Edition.Ident ) is not GuerrillaMount mount ) return;
			var things = await ZoneSpawns.Read( name );
			var zone = await GameTask.RunInThreadAsync( () => Read( mount, name, things ) );
			// Joined in on the main thread: its update walks the same lists
			await GameTask.MainThread();
			if ( zone is null || _zones.ContainsKey( name ) ) return;
			int slot = Array.IndexOf( _slots, null );
			if ( slot < 0 ) return;
			zone.Data = data;
			zone.Slot = slot;
			_slots[slot] = zone;
			_zones[name] = zone;
			Stitch( zone );
			Place( zone );
		}
		catch ( Exception e ) { Log.Warning( $"navigation of {name}: {e.Message}" ); }
		finally { _loading.Remove( name ); }
	}

	static Zone Read( GuerrillaMount mount, string name, IReadOnlyList<ZoneSpawns.Thing> things )
	{
		var layer = mount.NavigationOf( name )?.People;
		var zone = new Zone { Name = name, Heights = mount.HeightsOf( name ) };
		ZoneGrid.Corner( name, out zone.CornerX, out zone.CornerZ );
		zone.Vertices = layer?.Vertices ?? Array.Empty<Vec3>();
		zone.Cells = layer?.Cells ?? Array.Empty<NavigationCell>();
		zone.Outer = layer?.Edges ?? Array.Empty<(int, int)>();
		int count = zone.Cells.Length;
		zone.Across = new int[count * 3];
		zone.Low = new float[count * 3];
		zone.High = new float[count * 3];
		zone.Grid = new();
		zone.Session = new int[count];
		zone.G = new float[count];
		zone.H = new float[count];
		zone.Arrival = new Vec3[count];
		zone.ArrivalEdge = new int[count];
		zone.Closed = new bool[count];
		for ( int c = 0; c < count; c++ )
		{
			var cell = zone.Cells[c];
			var (a, b, d) = (zone.Vertices[cell.Corner0], zone.Vertices[cell.Corner1], zone.Vertices[cell.Corner2]);
			var low = Vec3.Min( a, Vec3.Min( b, d ) );
			var high = Vec3.Max( a, Vec3.Max( b, d ) );
			(zone.Low[c * 3], zone.Low[c * 3 + 1], zone.Low[c * 3 + 2]) = (low.X, low.Y, low.Z);
			(zone.High[c * 3], zone.High[c * 3 + 1], zone.High[c * 3 + 2]) = (high.X, high.Y, high.Z);
			for ( int x = (int)MathF.Floor( low.X / GridSize ); x <= (int)MathF.Floor( high.X / GridSize ); x++ )
				for ( int z = (int)MathF.Floor( low.Z / GridSize ); z <= (int)MathF.Floor( high.Z / GridSize ); z++ )
				{
					if ( !zone.Grid.TryGetValue( Square( x, z ), out var list ) ) zone.Grid[Square( x, z )] = list = new();
					list.Add( c );
				}
		}
		foreach ( var thing in things )
		{
			if ( thing.Kind != "navpoint" || thing.Text( "navpoint_data" ) is not { Length: >= 56 } hex || thing.Text( "just_pos" ) is not { Length: 24 } at ) continue;
			var bytes = Convert.FromHexString( hex );
			var pos = Convert.FromHexString( at );
			var point = new NavPoint
			{
				Handle = thing.Handle,
				Parent = thing.Parent,
				Zone = name,
				Pos = new Vec3( BitConverter.ToSingle( pos, 0 ), BitConverter.ToSingle( pos, 4 ), BitConverter.ToSingle( pos, 8 ) ),
				Type = BitConverter.ToInt32( bytes, 4 ),
				Radius = BitConverter.ToSingle( bytes, 12 ),
			};
			if ( point.Type is 23 or 24 ) (point.Type, point.Door) = (point.Type - 13, true);
			// Floating navpoints (3) have no links (navpoint::serialize RM 0xAAA2DD)
			var links = point.Type == 3 ? null : thing.Text( "obj_links" );
			point.Wanted = links is null ? Array.Empty<uint>() : Enumerable.Range( 0, links.Length / 8 ).Select( k => BitConverter.ToUInt32( Convert.FromHexString( links.Substring( k * 8, 8 ) ) ) ).ToArray();
			zone.Points.Add( point );
		}
		return zone;
	}

	/// <summary>
	/// Joins a zone's outer edges to those of the zones in already, by their corners (stitch_zone RM 0xB086D0, which finds the matching outer
	/// edge of each loaded zone whose box holds both its corners). Within a zone the cells are joined as the file has them.
	/// </summary>
	void Stitch( Zone zone )
	{
		for ( int c = 0; c < zone.Cells.Length; c++ )
			for ( int e = 0; e < 3; e++ )
				zone.Across[c * 3 + e] = zone.Cells[c].Across( e ) is >= 0 and var n ? Ref( zone.Slot, n ) : -1;
		static (long, long) Key( Vec3 a, Vec3 b )
		{
			long K( Vec3 v ) => (long)MathF.Round( v.X * 20 ) * 73856093 ^ (long)MathF.Round( v.Y * 20 ) * 19349663 ^ (long)MathF.Round( v.Z * 20 ) * 83492791;
			long x = K( a ), y = K( b );
			return x < y ? (x, y) : (y, x);
		}
		var mine = new Dictionary<(long, long), int>();
		foreach ( var (cell, edge) in zone.Outer )
			if ( cell < zone.Cells.Length && edge < 3 ) mine[Key( zone.Vertices[zone.Cells[cell].Corner( edge )], zone.Vertices[zone.Cells[cell].Corner( (edge + 1) % 3 )] )] = cell * 3 + edge;
		foreach ( var other in _zones.Values )
		{
			if ( other == zone ) continue;
			foreach ( var (cell, edge) in other.Outer )
			{
				if ( cell >= other.Cells.Length || edge >= 3 ) continue;
				var key = Key( other.Vertices[other.Cells[cell].Corner( edge )], other.Vertices[other.Cells[cell].Corner( (edge + 1) % 3 )] );
				if ( !mine.TryGetValue( key, out int at ) ) continue;
				zone.Across[at] = Ref( other.Slot, cell );
				other.Across[cell * 3 + edge] = Ref( zone.Slot, at / 3 );
			}
		}
	}

	void Unload( Zone zone )
	{
		// unstitch_zone RM 0xB08990
		foreach ( var other in _zones.Values )
			for ( int k = 0; k < other.Across.Length; k++ )
				if ( other.Across[k] >= 0 && other.Across[k] >> 16 == zone.Slot ) other.Across[k] = -1;
		foreach ( var point in zone.Points )
		{
			foreach ( var link in point.Links.ToList() ) Unlink( link, point );
			_points.Remove( point.Handle );
		}
		_zones.Remove( zone.Name );
		_slots[zone.Slot] = null;
	}

	/// <summary>
	/// A zone's navpoints into the network: each linked to those it names that are in (both ways), the sets made again, and those that join it
	/// to the mesh given their cell (navpoint::stream RM 0xA921C0: the switched-on cell under it, else the nearest point of the mesh within 10 m).
	/// </summary>
	void Place( Zone zone )
	{
		foreach ( var point in zone.Points ) _points[point.Handle] = point;
		foreach ( var point in _points.Values )
			foreach ( uint handle in point.Wanted )
				if ( _points.TryGetValue( handle, out var other ) && other != point ) Link( point, other );
		foreach ( var point in zone.Points )
		{
			if ( !point.Transition ) continue;
			int cell = CellAt( point.Pos, Traversal.Enabled, true, out _ );
			if ( cell < 0 && ClosestOnMesh( point.Pos, out _, out int near, 10 ) ) cell = near;
			point.Cell = cell;
			if ( cell < 0 ) continue;
			var owner = ZoneOf( cell );
			if ( !owner.Attached.TryGetValue( Index( cell ), out var list ) ) owner.Attached[Index( cell )] = list = new();
			list.Add( point );
		}
		Sets();
	}

	static void Link( NavPoint a, NavPoint b )
	{
		if ( a.Links.Contains( b ) || a.Links.Count >= 10 || b.Links.Count >= 10 ) return;
		a.Links.Add( b );
		a.LinkOff.Add( 0 );
		b.Links.Add( a );
		b.LinkOff.Add( 0 );
	}

	/// <summary>remove_navpoint_link RM 0xA1A500: both ways.</summary>
	static void Unlink( NavPoint a, NavPoint b )
	{
		int k = a.Links.IndexOf( b );
		if ( k >= 0 ) { a.Links.RemoveAt( k ); a.LinkOff.RemoveAt( k ); }
		k = b.Links.IndexOf( a );
		if ( k >= 0 ) { b.Links.RemoveAt( k ); b.LinkOff.RemoveAt( k ); }
	}

	/// <summary>Each piece of the network joined by its links is a set (propogate_set_info RM 0xA1A280).</summary>
	void Sets()
	{
		foreach ( var point in _points.Values ) point.Set = 0;
		var stack = new Stack<NavPoint>();
		foreach ( var start in _points.Values )
		{
			if ( start.Set != 0 ) continue;
			int set = _nextSet++;
			if ( _nextSet > ushort.MaxValue ) _nextSet = 1;
			start.Set = set;
			stack.Push( start );
			while ( stack.Count > 0 )
				foreach ( var link in stack.Pop().Links )
					if ( link.Set == 0 ) { link.Set = set; stack.Push( link ); }
		}
	}

	/// <summary>The navpoints on a cell (nav_cell +0x0C's chain).</summary>
	public IReadOnlyList<NavPoint> PointsOn( int cell ) =>
		cell >= 0 && _slots[cell >> 16] is { } zone && zone.Attached.TryGetValue( Index( cell ), out var list ) ? list : Array.Empty<NavPoint>();

	/// <summary>The navpoints in, for the debug view.</summary>
	public IEnumerable<NavPoint> Points => _points.Values;
}
