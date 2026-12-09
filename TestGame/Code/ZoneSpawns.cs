using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// The spawning step: what Guerrilla's zones place that the game makes when they come (squads so far; vehicles and turrets later read the same
/// objects), and takes away when they go. A zone's objects are the mount's zones/&lt;zone&gt;.objects (ZoneObjects.Listing).
/// </summary>
public sealed class ZoneSpawns : GameObjectSystem<ZoneSpawns>
{
	const float M = 39.37f;

	/// <summary>
	/// An object of a zone's: its kind, place and properties (texts as they are, the rest as hexadecimal); its handle and its parent's (0xFFFFFFFF for
	/// none), as the listing's line has them; and its box, in Guerrilla's metres and axes, as the zone file has it.
	/// </summary>
	public sealed record Thing( string Kind, Transform Place, Dictionary<string, string> Properties, uint Handle = uint.MaxValue, uint Parent = uint.MaxValue,
		System.Numerics.Vector3 Low = default, System.Numerics.Vector3 High = default )
	{
		public string Text( string name ) => Properties.GetValueOrDefault( name );
		/// <summary>A property of four bytes as a number; a byte as 0 or 1.</summary>
		public float Number( string name, float otherwise = 0 )
		{
			if ( Text( name ) is not { } hex ) return otherwise;
			if ( hex.Length == 2 ) return Convert.ToByte( hex, 16 );
			return hex.Length == 8 ? BitConverter.ToSingle( Convert.FromHexString( hex ) ) : otherwise;
		}
	}

	/// <summary>A squad's spawn node and those it made.</summary>
	sealed class Squad
	{
		public Thing Node;
		public bool Rolled;
		public readonly List<GameObject> People = new();
	}

	sealed class Zone
	{
		public ZoneData Data;
		public string Ambient;
		public List<Squad> Squads;
	}

	readonly Dictionary<string, Zone> _zones = new();
	float _since;

	/// <summary>"rfg_people 0" makes no people.</summary>
	[ConVar( "rfg_people" )]
	public static bool Makes { get; set; } = true;

	/// <summary>"rfg_people_reach": within how many metres of the player squads are made, and 1.25 times that they are taken away again. Ours: Guerrilla's own rule is still to find.</summary>
	[ConVar( "rfg_people_reach" )]
	public static float Reach { get; set; } = 150;

	/// <summary>Guerrilla's most people at once (farray&lt;human*,116&gt;).</summary>
	const int Most = 116;

	public ZoneSpawns( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 6, Update, "Guerrilla's spawning" );
	}

	/// <summary>
	/// A zone's objects, read once and shared by all that ask (the ammo crates, weapon lockers, weapons lying about and the spawning); the last 24 zones
	/// read are kept. Ours: each read them itself on the main thread, four times a zone, up to 100 ms in one frame.
	/// </summary>
	public static Task<IReadOnlyList<Thing>> Read( string zone )
	{
		var key = $"{Edition.Ident}/{zone}";
		if ( s_reads.TryGetValue( key, out var read ) ) return read;
		if ( s_readOrder.Count >= ReadsKept ) s_reads.Remove( s_readOrder.Dequeue() );
		s_readOrder.Enqueue( key );
		return s_reads[key] = ReadOnce( zone );
	}

	static readonly Dictionary<string, Task<IReadOnlyList<Thing>>> s_reads = new();
	static readonly Queue<string> s_readOrder = new();
	const int ReadsKept = 24;

	/// <summary>A zone's objects, read again and not kept: for going over every zone once without pushing out those kept.</summary>
	public static async Task<IReadOnlyList<Thing>> ReadOnce( string zone )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/zones/{zone}.objects" ) is not { } loader ) return new List<Thing>();
		return await GameTask.RunInThreadAsync( async () => Parse( await loader.GetOrCreate() as string ) );
	}

	/// <summary>A zone's objects from its listing (ZoneObjects.Listing).</summary>
	static List<Thing> Parse( string text )
	{
		var things = new List<Thing>();
		if ( text is null ) return things;
		string kind = null;
		uint handle = uint.MaxValue, parent = uint.MaxValue;
		System.Numerics.Vector3 low = default, high = default;
		Dictionary<string, string> properties = null;
		void Done()
		{
			if ( kind is null ) return;
			things.Add( new Thing( kind, PlaceOf( properties.GetValueOrDefault( "op" ) ), properties, handle, parent, low, high ) );
		}
		static float F( string[] words, int n ) => words.Length > n && float.TryParse( words[n], NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;
		static uint Hex( string[] words, int n ) => words.Length > n && uint.TryParse( words[n], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value ) ? value : uint.MaxValue;
		foreach ( var line in text.Split( '\n' ) )
		{
			if ( line.StartsWith( '\t' ) )
			{
				var parts = line.Substring( 1 ).Split( ' ', 3 );
				if ( properties is not null && parts.Length == 3 ) properties.TryAdd( parts[0], parts[2] );
				continue;
			}
			Done();
			// The line: class, handle, parent, sibling, child, ... (ZoneObjects.Listing)
			var words = line.Split( ' ' );
			kind = words[0];
			handle = Hex( words, 1 );
			parent = Hex( words, 2 );
			// ... number, flags, then the box
			low = new System.Numerics.Vector3( F( words, 7 ), F( words, 8 ), F( words, 9 ) );
			high = new System.Numerics.Vector3( F( words, 10 ), F( words, 11 ), F( words, 12 ) );
			properties = new();
		}
		Done();
		return things;
	}

	/// <summary>An object's "op": its place and its axes (right, up, forward) in Guerrilla's metres.</summary>
	static Transform PlaceOf( string op )
	{
		if ( op is not { Length: 96 } ) return global::Transform.Zero;
		var bytes = Convert.FromHexString( op );
		System.Numerics.Vector3 V( int n ) => new( BitConverter.ToSingle( bytes, n * 12 ), BitConverter.ToSingle( bytes, n * 12 + 4 ), BitConverter.ToSingle( bytes, n * 12 + 8 ) );
		return new Transform( GeoMod.Units.Point( V( 0 ) ), Rotation.LookAt( GeoMod.Units.Direction( V( 3 ) ), GeoMod.Units.Direction( V( 2 ) ) ) );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		_since += Time.Delta;
		if ( _since < 0.5f ) return;
		_since = 0;
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var player = Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		var there = world.IsValid() ? world.Zones.ToList() : new();
		foreach ( var (name, zone) in _zones.ToList() )
		{
			if ( there.Any( x => x.Name == name && x.Data == zone.Data ) ) continue;
			foreach ( var squad in zone.Squads ?? new() ) Remove( squad );
			_zones.Remove( name );
		}
		foreach ( var (name, data) in there )
			if ( !_zones.ContainsKey( name ) ) _ = Begin( _zones[name] = new Zone { Data = data }, name );
		if ( !player.IsValid() || PeopleTables.Now is not { } tables ) return;

		var at = player.WorldPosition;
		int count = Scene.GetAllComponents<Person>().Count();
		foreach ( var zone in _zones.Values )
			foreach ( var squad in zone.Squads ?? new() )
			{
				float away = squad.Node.Place.Position.Distance( at ) / M;
				if ( squad.Rolled )
				{
					if ( away > Reach * 1.25f || !Makes ) Remove( squad );
					continue;
				}
				if ( !Makes || away > Reach || count >= Most || !tables.Squads.TryGetValue( squad.Node.Text( "squad_def" ) ?? "", out var made ) ) continue;
				// Not where he would see them come, unless he is still waiting for the world
				if ( !player.Waiting && away < tables.Nearest.GetValueOrDefault( made.Team, 0 ) ) continue;
				count += Spawn( squad, zone, made.Team, made.Count, tables );
			}
	}

	async Task Begin( Zone zone, string name )
	{
		var things = await Read( name );
		zone.Ambient = things.FirstOrDefault( x => x.Kind == "obj_zone" )?.Text( "ambient_spawn" );
		// Story people (special_npc) come with their missions
		zone.Squads = things.Where( x => x.Kind == "object_squad_spawn_node" && x.Number( "special_npc" ) == 0 ).Select( x => new Squad { Node = x } ).ToList();
	}

	/// <summary>Rolls its chance and makes its people: how many.</summary>
	int Spawn( Squad squad, Zone zone, string team, int count, PeopleTables tables )
	{
		squad.Rolled = true;
		bool night = Scene.GetSystem<EffectSystem>()?.Night ?? false;
		if ( Game.Random.Float() >= squad.Node.Number( night ? "night_spawn_prob" : "spawn_prob", 1 ) ) return 0;
		// The EDF and the Marauders are made by squad_progression, the rest look like the zone's people (ambient_spawn_info) and carry the progression's weapons
		var members = tables.Progression.GetValueOrDefault( team );
		bool own = team is "EDF" or "Marauder" && members is { Count: > 0 };
		var group = tables.Groups.GetValueOrDefault( tables.Ambient.GetValueOrDefault( zone.Ambient ?? "" ) ?? "" ) ?? tables.Groups.GetValueOrDefault( $"Default {team}" );
		var node = squad.Node.Place;
		for ( int k = 0; k < count; k++ )
		{
			var member = members is { Count: > 0 } ? Pick( members ) : null;
			string character = own ? member.Character : group is { Count: > 0 } ? group[Game.Random.Int( 0, group.Count - 1 )] : null;
			if ( character is null ) continue;
			string weapon = member?.Weapon ?? tables.Characters.GetValueOrDefault( character )?.Weapon;
			// Side by side across the node: their places in a squad are still to find
			var place = node.Position + node.Rotation.Right * (k - (count - 1) / 2f) * 1.2f * M;
			var ground = Scene.Trace.Ray( place + Vector3.Up * 2 * M, place + Vector3.Down * 10 * M ).Run();
			if ( ground.Hit ) place = ground.EndPosition;
			var made = new GameObject( true, $"{character} ({squad.Node.Text( "squad_def" )})" );
			made.WorldPosition = place;
			made.WorldRotation = Rotation.FromYaw( node.Rotation.Yaw() );
			var person = made.AddComponent<Person>();
			person.Character = character;
			person.Weapon = weapon;
			squad.People.Add( made );
		}
		return squad.People.Count;
	}

	static PeopleTables.Member Pick( List<PeopleTables.Member> members )
	{
		float roll = Game.Random.Float( 0, members.Sum( x => x.Weight ) );
		foreach ( var member in members )
		{
			roll -= member.Weight;
			if ( roll <= 0 ) return member;
		}
		return members[^1];
	}

	static void Remove( Squad squad )
	{
		foreach ( var one in squad.People )
			if ( one.IsValid() ) one.Destroy();
		squad.People.Clear();
		squad.Rolled = false;
	}
}
