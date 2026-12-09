using System.Threading.Tasks;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's cover nodes (cover_node, 192 bytes; 23,237 placed, nearly all children of buildings): a place, a facing toward the threat side through
/// what shields it, arcs where it shields (defensive) and where one may fire from it (offensive), and whether it is crouched, popped up over or
/// leaned around left or right. Read from the zones as they come; tied to the people's mesh or, on a building, to its navpoints (locate_node RM
/// 0xA3A4F0); switched off for a while by hits taken at it, deaths at it, being unreachable or having no stance, and for good when what it hangs on
/// breaks. Places are in Guerrilla's metres and axes, as the navigation's. The research is cover-research-npc.md in the shared notes.
/// </summary>
public sealed partial class Cover : GameObjectSystem<Cover>
{
	const float M = 39.37f;

	/// <summary>Why a node is off (cover_node flags byte 0, disabled_reason).</summary>
	public enum Off { None, Temporary, Unreachable, Hits, Deaths, NoStances, NoStepouts, Destruction }

	public sealed class Node
	{
		public uint Handle, Parent;
		public string Zone;
		public Vec3 Pos;
		/// <summary>Toward the threat side, through what shields it (fvec); rvec is its right.</summary>
		public Vec3 Forward, Right;
		/// <summary>The arcs' halves in whole degrees (0 to 180), each side: defensive, and offensive (never wider than the defensive).</summary>
		public int DefLeft, DefRight, OffLeft, OffRight;
		public bool Crouch, FireLeft, FireRight, Popup;
		/// <summary>When it is on again; float.MaxValue for never (disabled_timer -1).</summary>
		public float OffUntil;
		public Off Why;
		public int Hits, Deaths;
		public float DeathsSince = -999;
		/// <summary>Who reserved it (human +0xA04's node).</summary>
		public Person Holder;
		/// <summary>The people's cell it is reached on (closest_nav_cell_handle), or -1; on a building, the navpoint it is reached by (on_mover).</summary>
		public int Cell = -1;
		public Vec3 Closest;
		public bool OnMover;
		public bool Enabled => Time.Now >= OffUntil;
		/// <summary>is_defense_only RM 0x5DBA00: no way to fire from it.</summary>
		public bool DefenseOnly => !Popup && !FireLeft && !FireRight;
	}

	readonly Dictionary<string, List<Node>> _zones = new();
	readonly HashSet<string> _loading = new();
	public IEnumerable<Node> Nodes
	{
		get
		{
			foreach ( var list in _zones.Values )
				foreach ( var node in list ) yield return node;
		}
	}

	public Cover( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 6, Update, "Guerrilla's cover" );
		if ( !s_listening ) WorldBuilding.PiecesOff += Broke;
		s_listening = true;
	}

	static bool s_listening;

	float _since;

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		_searches = 0;
		Draw();
		_since += Time.Delta;
		if ( _since < 0.5f ) return;
		_since = 0;
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var there = world.IsValid() ? world.Zones.Select( x => x.Name ).ToHashSet() : new HashSet<string>();
		foreach ( var name in _zones.Keys.ToList() )
			if ( !there.Contains( name ) ) _zones.Remove( name );
		foreach ( var name in there )
			if ( !_zones.ContainsKey( name ) && _loading.Add( name ) ) _ = Load( name );
		// Tied to the mesh once the zone's navigation is in
		if ( Scene.GetSystem<Navigation>() is not { } nav ) return;
		Dictionary<uint, List<Navigation.NavPoint>> byParent = null;
		int done = 0;
		foreach ( var node in Nodes )
		{
			if ( _located.Contains( node ) || done >= 200 ) continue;
			byParent ??= nav.Points.Where( x => !x.Deleted ).GroupBy( x => x.Parent ).ToDictionary( x => x.Key, x => x.ToList() );
			Locate( nav, node, byParent.GetValueOrDefault( node.Parent ) );
			done++;
		}
	}

	readonly HashSet<Node> _located = new();

	/// <summary>
	/// A zone's nodes: covernode_data (version 1, 16 bytes: +4 the heading, +8 defensive left and right, offensive left and right in degrees, +12 the
	/// flags: 1 crouch, 2 fire left, 4 fire right, 8 pop up, for crouched nodes only; cover_node::serialize RM 0xAA6090), the offensive arcs no wider
	/// than the defensive; the place the middle of its box. The facing is (sin h, 0, cos h): so 79 % of the nodes on buildings face their building.
	/// </summary>
	async Task Load( string name )
	{
		try
		{
			var things = await ZoneSpawns.Read( name );
			var list = new List<Node>();
			foreach ( var thing in things )
			{
				if ( thing.Kind != "cover_node" || thing.Text( "covernode_data" ) is not { Length: >= 32 } hex ) continue;
				var d = Convert.FromHexString( hex );
				float heading = BitConverter.ToSingle( d, 4 );
				var forward = new Vec3( MathF.Sin( heading ), 0, MathF.Cos( heading ) );
				int flags = BitConverter.ToUInt16( d, 12 );
				var node = new Node
				{
					Handle = thing.Handle,
					Parent = thing.Parent,
					Zone = name,
					Pos = (thing.Low + thing.High) / 2,
					Forward = forward,
					Right = new Vec3( forward.Z, 0, -forward.X ),
					DefLeft = d[8], DefRight = d[9],
					OffLeft = Math.Min( d[10], d[8] ), OffRight = Math.Min( d[11], d[9] ),
					Crouch = (flags & 1) != 0,
					FireLeft = (flags & 2) != 0,
					FireRight = (flags & 4) != 0,
				};
				node.Popup = node.Crouch && (flags & 8) != 0;
				list.Add( node );
			}
			_zones[name] = list;
		}
		catch ( Exception e ) { Log.Warning( $"cover of {name}: {e.Message}" ); }
		finally { _loading.Remove( name ); }
	}

	/// <summary>
	/// A node tied to the mesh (locate_node RM 0xA3A4F0): with the ground within 0.65 m under it, the nearest point of the mesh within 0.7 m, its cell if
	/// it is over it or within 0.7 m (0.49 squared); on a building, its nearest path or stairs navpoint within 1.2 m in height instead if that is
	/// nearer (on_mover).
	/// </summary>
	void Locate( Navigation nav, Node node, List<Navigation.NavPoint> points )
	{
		// Not before its zone's navigation is in: tried again then
		if ( !nav.TerrainHeight( node.Pos.X, node.Pos.Z, out float ground ) ) return;
		_located.Add( node );
		int cell = -1;
		float cellDist = 25;
		if ( node.Pos.Y - ground <= 0.65f && nav.ClosestOnMesh( node.Pos, out var point, out int near, 0.7f ) )
		{
			float d = Vec2.DistanceSquared( new Vec2( point.X, point.Z ), new Vec2( node.Pos.X, node.Pos.Z ) );
			if ( nav.InColumn( near, node.Pos ) || d <= 0.49f ) (cell, cellDist, node.Closest) = (near, MathF.Min( d, 25 ), point);
		}
		float best = 25;
		foreach ( var p in points ?? new List<Navigation.NavPoint>() )
		{
			if ( p.Type is not (10 or 14) || MathF.Abs( p.Pos.Y - node.Pos.Y ) > 1.2f ) continue;
			float d = MathF.Max( 0, Vec2.Distance( new Vec2( p.Pos.X, p.Pos.Z ), new Vec2( node.Pos.X, node.Pos.Z ) ) - p.Radius );
			best = MathF.Min( best, MathF.Min( d * d, 25 ) );
		}
		if ( cell < 0 && best < 25 || best < cellDist ) node.OnMover = true;
		else node.Cell = cell;
	}

	/// <summary>disable (RM 0xA16D20): for so many seconds, only ever longer; forever for float.MaxValue.</summary>
	public static void Disable( Node node, Off why, float seconds )
	{
		if ( why == Off.None || node.OffUntil == float.MaxValue ) return;
		float until = seconds == float.MaxValue ? float.MaxValue : Time.Now + seconds;
		if ( until <= node.OffUntil ) return;
		node.OffUntil = until;
		node.Why = why;
		if ( node.Holder is { } holder ) holder.AbandonCover();
	}

	/// <summary>A hit on someone stepped in at it (RM 0xA16E90): at the fifth it is off 10 s. Whether that happened (a replan).</summary>
	public static bool Hit( Node node )
	{
		if ( ++node.Hits < 5 ) return false;
		node.Hits = 0;
		Disable( node, Off.Hits, 10 );
		return true;
	}

	/// <summary>A death at it (RM 0xA16DD0): off 15 s, and for good at the third within 5 minutes.</summary>
	public static void Died( Node node )
	{
		node.Deaths = Time.Now - node.DeathsSince > 300 ? 1 : node.Deaths + 1;
		node.DeathsSince = Time.Now;
		Disable( node, Off.Deaths, node.Deaths >= 3 ? float.MaxValue : 15 );
	}

	/// <summary>
	/// Pieces coming off a building (cover_dyn_process_destruction_event RM 0xA62640): its nodes in their box, grown 0.75 m across and 0.25 up and 0.75
	/// down, at their place or 0.25 m along their facing, are off for good; and a building half lost takes all its nodes (disable_all_cover_nodes_in_a_building
	/// RM 0xA3A8F0).
	/// </summary>
	static void Broke( WorldBuilding building, List<int> pieces )
	{
		if ( Game.ActiveScene?.GetSystem<Cover>() is not { } cover || building?.Structure?.File is not { } file ) return;
		bool gone = building.Structure.LostShare >= 0.5f;
		BBox box = default;
		bool any = false;
		foreach ( int n in pieces )
		{
			if ( n < 0 || n >= file.Pieces.Count ) continue;
			box = any ? box.AddBBox( file.Pieces[n].Box ) : file.Pieces[n].Box;
			any = true;
		}
		box = new BBox( box.Mins - new Vector3( 0.75f, 0.75f, 0.75f ) * M, box.Maxs + new Vector3( 0.75f, 0.75f, 0.25f ) * M );
		foreach ( var node in cover.Nodes )
		{
			if ( node.Parent != building.Thing.Handle || !node.Enabled ) continue;
			if ( gone ) { Disable( node, Off.Destruction, float.MaxValue ); continue; }
			if ( !any ) continue;
			var a = building.Place.PointToLocal( Navigation.World( node.Pos ) );
			var b = building.Place.PointToLocal( Navigation.World( node.Pos + node.Forward * 0.25f ) );
			if ( box.Contains( a ) || box.Contains( b ) ) Disable( node, Off.Destruction, float.MaxValue );
		}
	}

	/// <summary>
	/// Whether someone else has it (is_occupied RM 0xA62540): reserved by another, or another stands within 1 m of it (within the asker's own distance
	/// when the asker is nearer than that).
	/// </summary>
	public bool Occupied( Node node, Person asker )
	{
		if ( node.Holder is { } holder && holder != asker && holder.IsValid() && holder.Thing is { Dead: false } ) return true;
		var at = Navigation.World( node.Pos );
		float radius = 1 * M;
		if ( asker is not null && asker.WorldPosition.Distance( at ) < radius ) radius = asker.WorldPosition.Distance( at );
		foreach ( var person in Scene.GetAllComponents<Person>() )
			if ( person != asker && person.Thing is { Dead: false } && person.WorldPosition.Distance( at ) < radius ) return true;
		return false;
	}

	/// <summary>What a node gives against a threat.</summary>
	public enum Gives { None, DefensiveOnly, Offensive }

	/// <summary>
	/// check_cover_type (RM 0xA8FB10): off, or occupied if asked → none; the threat outside its defensive arc on its side → none; no way to fire from it
	/// → defensive only; beyond the range (75 m, or the weapon's Range_Max if asked) or outside the offensive arc → defensive only; with the line of
	/// fire asked for, a ray from the firing position to the threat that hits something more than 0.5 m short of it → defensive only.
	/// </summary>
	public Gives Check( Node node, Vec3 threat, Person asker, bool occupied, bool lineOfFire, bool range )
	{
		if ( !node.Enabled || occupied && Occupied( node, asker ) ) return Gives.None;
		var flat = new Vec2( threat.X - node.Pos.X, threat.Z - node.Pos.Z );
		float dist = flat.Length();
		if ( dist < 1e-4f ) return Gives.None;
		flat /= dist;
		float f = flat.X * node.Forward.X + flat.Y * node.Forward.Z, r = flat.X * node.Right.X + flat.Y * node.Right.Z;
		if ( f < MathF.Cos( MathX.DegreeToRadian( r >= 0 ? node.DefRight : node.DefLeft ) ) ) return Gives.None;
		if ( node.DefenseOnly ) return Gives.DefensiveOnly;
		float reach = 75;
		if ( range )
		{
			if ( asker?.HeldData is not { IsFirearm: true } data ) return Gives.DefensiveOnly;
			reach = data.Values.Number( "range_max", 35 );
		}
		if ( dist > reach ) return Gives.DefensiveOnly;
		if ( f < MathF.Cos( MathX.DegreeToRadian( r >= 0 ? node.OffRight : node.OffLeft ) ) ) return Gives.DefensiveOnly;
		if ( lineOfFire )
		{
			var from = Navigation.World( FiringPosition( node, threat ) );
			var to = Navigation.World( threat );
			var hit = Scene.Trace.Ray( from, to ).WithoutTags( BodyRagdoll.Tag, "person" ).Run();
			if ( hit.Hit && hit.EndPosition.Distance( to ) > 0.5f * M ) return Gives.DefensiveOnly;
		}
		return Gives.Offensive;
	}

	/// <summary>Whether the threat is on the node's right (r >= 0).</summary>
	static bool OnRight( Node node, Vec3 threat ) => Vec3.Dot( SafeFlat( threat - node.Pos ), node.Right ) > 0;

	static Vec3 SafeFlat( Vec3 v )
	{
		v.Y = 0;
		return v.LengthSquared() > 1e-8f ? Vec3.Normalize( v ) : Vec3.UnitZ;
	}

	/// <summary>
	/// The firing position (get_approximate_firing_position RM 0xA16820): popping up, 1.32 m over the node; leaning, 1.2 m up standing or 0.9 crouched and
	/// 0.7 m to the side it leans, the right when it may fire right and either may not fire left or the threat is on its right.
	/// </summary>
	public static Vec3 FiringPosition( Node node, Vec3 threat )
	{
		var (stance, popup) = (PickStance( node, threat ), PickFiring( node, threat, PickStance( node, threat ) ));
		if ( popup ) return node.Pos + new Vec3( 0, 1.32f, 0 );
		bool right = stance is Stance.StandRight or Stance.CrouchRight;
		return node.Pos + new Vec3( 0, node.Crouch ? 0.9f : 1.2f, 0 ) + node.Right * (right ? 0.7f : -0.7f);
	}

	public enum Stance { None = -1, StandRight = 0, StandLeft = 1, CrouchRight = 2, CrouchLeft = 3 }

	/// <summary>
	/// cover_pick_stance (RM 0x5E3870): its height the node's; the side the threat is on with no way to fire; else right when it may fire right and either
	/// may not fire left or the threat is on its right, else left when it may fire left, else (pop up only) the threat's side.
	/// </summary>
	public static Stance PickStance( Node node, Vec3 threat )
	{
		bool right = OnRight( node, threat );
		if ( node.FireRight && (!node.FireLeft || right) ) right = true;
		else if ( node.FireLeft ) right = false;
		return node.Crouch ? (right ? Stance.CrouchRight : Stance.CrouchLeft) : (right ? Stance.StandRight : Stance.StandLeft);
	}

	/// <summary>
	/// cover_pick_firing_position (RM 0x5E3770): standing it leans; crouched on a node that pops up and has a side, it pops up while the threat is within
	/// 20° of straight ahead (its right share between cos 110° and cos 70°), else leans; pop up only, it pops up. Whether it pops up.
	/// </summary>
	public static bool PickFiring( Node node, Vec3 threat, Stance stance )
	{
		if ( stance is Stance.StandLeft or Stance.StandRight ) return false;
		if ( !node.Popup ) return false;
		if ( !node.FireLeft && !node.FireRight ) return true;
		float r = Vec3.Dot( SafeFlat( threat - node.Pos ), node.Right );
		return stance == Stance.CrouchLeft ? r >= -0.342f : r <= 0.342f;
	}

	/// <summary>
	/// cover_get_new_stance (RM 0x5E3600), on nodes that fire both ways: left to right past cos 80° on the right (cos 60° popping up), right to left past cos
	/// 100° (cos 120°); the height kept.
	/// </summary>
	public static Stance NewStance( Node node, Vec3 threat, Stance now, bool popping )
	{
		if ( !node.FireLeft || !node.FireRight ) return now;
		float r = Vec3.Dot( SafeFlat( threat - node.Pos ), node.Right );
		bool left = now is Stance.StandLeft or Stance.CrouchLeft;
		if ( left && r > (popping ? 0.5f : 0.174f) ) return node.Crouch ? Stance.CrouchRight : Stance.StandRight;
		if ( !left && r < (popping ? -0.5f : -0.174f) ) return node.Crouch ? Stance.CrouchLeft : Stance.StandLeft;
		return now;
	}

	/// <summary>"rfg_cover_debug 1" draws the nodes within 30 m of the camera: green on and free, yellow held, red off; a line along each one's facing.</summary>
	[ConVar( "rfg_cover_debug" )]
	public static int Shown { get; set; }

	void Draw()
	{
		if ( Shown <= 0 || !Scene.Camera.IsValid() ) return;
		var eye = Scene.Camera.WorldPosition;
		foreach ( var node in Nodes )
		{
			var at = Navigation.World( node.Pos );
			if ( at.Distance( eye ) > 30 * M ) continue;
			var colour = !node.Enabled ? Color.Red : node.Holder is not null ? Color.Yellow : Color.Green;
			Scene.DebugOverlay.Sphere( new Sphere( at, 0.15f * M ), colour, 0, default, false );
			Scene.DebugOverlay.Line( at, Navigation.World( node.Pos + node.Forward * 0.6f ), colour, 0, default, false );
			if ( node.Holder is { } holder ) Scene.DebugOverlay.Line( at, holder.WorldPosition, Color.Yellow, 0, default, false );
		}
	}
}
