using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>How one person regards another's team (human_team_dispositions): in Guerrilla's order, lower is worse.</summary>
public enum Disposition { Hostile = 0, Unfriendly = 1, None = 2, Friendly = 3, Allied = 4 }

/// <summary>
/// What Guerrilla's people share when they fight: the teams and how they regard each other (Default_human_team_dispositions RM 0x1310F38), the rate
/// limiters that spread their thinking over frames (noticing RM 0x1641600, replanning RM 0x1641C34), the sight rays between them (the LOS queue RM
/// 0x67FE70, one ray answering a pair for up to 3 s), how many may attack the player (player_attack_limiter_request RM 0x6402F0), and the sounds
/// they hear (npc_sound_info::propagate RM 0xA83DE0).
/// </summary>
public sealed class Combat : GameObjectSystem<Combat>
{
	const float M = 39.37f;

	/// <summary>
	/// "rfg_ai_alert 0-3": the alert level people fight by, green to red. Ours, until Guerrilla's alert level (gsm_get_alert_level) is built: it
	/// sets their view (orange and up), how many may attack the player and how far away they may.
	/// </summary>
	[ConVar( "rfg_ai_alert" )]
	public static int Alert { get; set; }

	/// <summary>"rfg_ai 0" stops people noticing and fighting.</summary>
	[ConVar( "rfg_ai" )]
	public static bool Thinks { get; set; } = true;

	public Combat( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 4, Update, "Guerrilla's people fighting" );
	}

	/// <summary>A team's name as Guerrilla's teams are: the player and "Guerilla" are the Guerrillas.</summary>
	public static string TeamOf( WorldThing thing )
	{
		if ( thing is null ) return "none";
		if ( thing.Kind == ThingKind.Player ) return "guerrilla";
		return thing.Team?.ToLowerInvariant() switch
		{
			"edf" => "edf",
			"guerilla" or "guerrilla" => "guerrilla",
			"civilian" => "civilian",
			"marauder" => "marauder",
			_ => "none",
		};
	}

	/// <summary>Default_human_team_dispositions (RM 0x1310F38), the same both ways.</summary>
	public static Disposition Between( string a, string b )
	{
		if ( a == "none" || b == "none" ) return Disposition.None;
		if ( a == b ) return Disposition.Allied;
		var pair = string.CompareOrdinal( a, b ) < 0 ? (a, b) : (b, a);
		return pair switch
		{
			("edf", "guerrilla") => Disposition.Hostile,
			("civilian", "guerrilla") => Disposition.Friendly,
			("guerrilla", "marauder") => Disposition.Hostile,
			("civilian", "edf") => Disposition.Unfriendly,
			("edf", "marauder") => Disposition.Hostile,
			("civilian", "marauder") => Disposition.Hostile,
			_ => Disposition.None,
		};
	}

	/// <summary>Whether the team doesn't fight (human_team_is_non_combatant).</summary>
	public static bool NonCombatant( string team ) => team is "civilian" or "none";

	/// <summary>Everyone who may be noticed: the people standing and the player.</summary>
	public IEnumerable<WorldThing> Humans()
	{
		foreach ( var person in Scene.GetAllComponents<Person>() )
			if ( person.Thing is { Dead: false } thing ) yield return thing;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>() )
			if ( player.Thing is { Dead: false } thing ) yield return thing;
	}

	/// <summary>Where a human's eyes are: 1.6 m up standing (Ours; Guerrilla uses its head bone), lower crouched.</summary>
	public static Vector3 EyeOf( WorldThing thing )
	{
		if ( thing.GetComponent<GuerrillaPlayer>() is { } player ) return player.WorldPosition + Vector3.Up * (player.Crouching ? 1.1f : 1.6f) * M;
		if ( thing.GetComponent<Person>()?.CoverEye( 1.6f, 1.1f ) is { } inCover ) return inCover;
		return thing.WorldPosition + Vector3.Up * 1.6f * M;
	}

	/// <summary>Where people aim at a human: its head (human_get_head_pos RM 0xA7CE60: 1.5 m standing without its bones, about 1.05 crouched).</summary>
	public static Vector3 HeadOf( WorldThing thing )
	{
		if ( thing.GetComponent<GuerrillaPlayer>() is { } player ) return player.WorldPosition + Vector3.Up * (player.Crouching ? 1.05f : 1.5f) * M;
		if ( thing.GetComponent<Person>()?.CoverEye( 1.5f, 1.05f ) is { } inCover ) return inCover;
		return thing.WorldPosition + Vector3.Up * 1.5f * M;
	}

	public static Vector3 VelocityOf( WorldThing thing ) =>
		thing.GetComponent<GuerrillaPlayer>() is { } player ? player.Velocity : thing.GetComponent<Person>() is { } person ? person.Velocity : Vector3.Zero;

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		NoticeFrame();
		_replans = 0;
		Rays();
		_attackers.RemoveAll( x => Time.Now > x.Until || !x.Who.IsValid() );
	}

	// Noticing (per_frame_rate_limiter::do_frame RM 0x5FE5E0): at most max_ops a frame, 6 at first, one more after 8 starved frames in a row, one
	// less (not under 4) every 100 frames whose longest starved run was under 4
	int _noticeMost = 6, _notices, _starved, _longestStarved, _frames;

	void NoticeFrame()
	{
		bool starved = _notices > _noticeMost;
		_starved = starved ? _starved + 1 : 0;
		_longestStarved = Math.Max( _longestStarved, _starved );
		if ( _starved >= 8 ) { _noticeMost++; _starved = 0; }
		if ( ++_frames >= 100 )
		{
			if ( _longestStarved < 4 && _noticeMost > 4 ) _noticeMost--;
			_frames = _longestStarved = 0;
		}
		_notices = 0;
	}

	/// <summary>Whether one more person may look about this frame (Ai_notice_humans_rate_limiter.request).</summary>
	public bool MayNotice() => ++_notices <= _noticeMost;

	int _replans;
	/// <summary>Whether one more person may replan this frame: 8 (Ai_replan_rate_limiter RM 0x1641C34).</summary>
	public bool MayReplan() => ++_replans <= 8;

	// Sight rays (los_queue RM 0x67FE70, process_los_requests RM 0x6BD6A0): asked for, answered a few a frame, kept 3 s
	sealed class Sight
	{
		public WorldThing A, B;
		public bool Answered, Clear;
		public float At, AskedAt;
		public Vector3 FromA, FromB;
		public bool High;
	}

	readonly Dictionary<(WorldThing, WorldThing), Sight> _sights = new();
	readonly List<Sight> _asked = new();

	static (WorldThing, WorldThing) Pair( WorldThing a, WorldThing b ) => a.GetHashCode() < b.GetHashCode() ? (a, b) : (b, a);

	/// <summary>
	/// Whether two people see each other, eye to eye, as last found; null while the ray is asked for. A ray's answer is kept 3 s, unless either
	/// moves 2 m (should_cull_record RM 0x63A060). Ours: a change of stance or cover isn't looked at.
	/// </summary>
	public bool? Sees( WorldThing a, WorldThing b, bool high )
	{
		var key = Pair( a, b );
		if ( _sights.TryGetValue( key, out var sight ) )
		{
			bool fresh = Time.Now - sight.At < 3 && sight.A.WorldPosition.Distance( sight.FromA ) < 2 * M && sight.B.WorldPosition.Distance( sight.FromB ) < 2 * M;
			if ( sight.Answered && fresh ) return sight.Clear;
			if ( !sight.Answered ) { sight.High |= high; return null; }
		}
		sight = new Sight { A = key.Item1, B = key.Item2, AskedAt = Time.Now, High = high };
		_sights[key] = sight;
		_asked.Add( sight );
		return null;
	}

	/// <summary>clamp(asked / 8, 3, 8) rays a frame, the high ones first (a low one is high after 2 s), the oldest first.</summary>
	void Rays()
	{
		if ( _asked.Count == 0 ) return;
		int count = Math.Clamp( _asked.Count / 8, 3, 8 );
		_asked.Sort( ( x, y ) => (x.High || Time.Now - x.AskedAt > 2) != (y.High || Time.Now - y.AskedAt > 2) ? (x.High || Time.Now - x.AskedAt > 2 ? -1 : 1) : x.AskedAt.CompareTo( y.AskedAt ) );
		for ( int k = 0; k < count && _asked.Count > 0; k++ )
		{
			var sight = _asked[0];
			_asked.RemoveAt( 0 );
			if ( !sight.A.IsValid() || !sight.B.IsValid() ) { _sights.Remove( Pair( sight.A, sight.B ) ); continue; }
			var from = EyeOf( sight.A );
			var to = EyeOf( sight.B );
			// Havok's ray (process_los_request RM 0x6BD3F0) doesn't report a shape it starts or ends in; s&box's does, at once, so what is within
			// 0.3 m of either eye is passed over (ours: a person whose head is in a booth's wall, or under a broken roof, still sees out)
			float length = from.Distance( to ), near = 0.3f * M;
			sight.Clear = true;
			foreach ( var hit in Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( sight.A.GameObject ).IgnoreGameObjectHierarchy( sight.B.GameObject ).WithoutTags( BodyRagdoll.Tag, "person" ).RunAll() )
				if ( hit.Hit && hit.Distance > near && hit.Distance < length - near ) { sight.Clear = false; break; }
			sight.Answered = true;
			sight.At = Time.Now;
			sight.FromA = sight.A.WorldPosition;
			sight.FromB = sight.B.WorldPosition;
		}
		if ( _sights.Count > 600 )
			foreach ( var key in _sights.Where( x => x.Value.Answered && Time.Now - x.Value.At > 3 ).Select( x => x.Key ).ToList() ) _sights.Remove( key );
	}

	// The player's attackers (player_attack_limiter_request RM 0x6402F0, calculate_score RM 0x5F0680)
	sealed class Attacker
	{
		public Person Who;
		public float Score, Until;
	}

	readonly List<Attacker> _attackers = new();

	/// <summary>
	/// Whether an EDF person may attack the player: of those asking in the last 5 s, those with the lowest score (the distance, less 6 for one already
	/// attacking, less 10 for one that saw him in the last 10 s), as many as the alert level allows (2, 2, 3, 4).
	/// </summary>
	public bool MayAttackPlayer( Person who, float distance, bool sawLately )
	{
		var record = _attackers.FirstOrDefault( x => x.Who == who );
		float score = distance - (record is not null ? 6 : 0) - (sawLately ? 10 : 0);
		if ( record is null ) _attackers.Add( record = new Attacker { Who = who } );
		record.Score = score;
		record.Until = Time.Now + 5;
		int most = CombatTables.Now?.MostAttackers[Math.Clamp( Alert, 0, 3 )] ?? 2;
		return _attackers.Count( x => x.Score < score ) < most;
	}

	// Grenades (attack_grenade_enter_common RM 0x69A4B0): one timer every person shares
	public float GrenadesAgain { get; set; }

	/// <summary>
	/// The player a shot along a line strikes first within a reach, and how far along: he has no collider (his controller sweeps its own capsule), so
	/// shots are tested against that capsule, 0.4 m wide and 1.8 m high, 1.2 crouched (Guerrilla's bullets strike his character proxy).
	/// </summary>
	public GuerrillaPlayer PlayerAlong( Vector3 from, Vector3 way, float reach, out float along )
	{
		along = reach;
		GuerrillaPlayer struck = null;
		foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>() )
		{
			if ( player.Thing is not { Dead: false } ) continue;
			float radius = 0.4f * M, height = (player.Crouching ? 1.2f : 1.8f) * M;
			var a = player.WorldPosition + Vector3.Up * radius;
			var b = player.WorldPosition + Vector3.Up * MathF.Max( radius, height - radius );
			if ( RayCapsule( from, way, a, b, radius ) is { } t && t < along ) (along, struck) = (t, player);
		}
		return struck;
	}

	/// <summary>Where along a ray (unit way) it first meets a capsule, or null.</summary>
	static float? RayCapsule( Vector3 o, Vector3 d, Vector3 a, Vector3 b, float r )
	{
		var axis = b - a;
		float length = axis.Length;
		var n = length > 1e-4f ? axis / length : Vector3.Up;
		var oa = o - a;
		float dn = d.Dot( n ), on = oa.Dot( n );
		var dp = d - n * dn;
		var op = oa - n * on;
		float qa = dp.Dot( dp ), qb = 2 * dp.Dot( op ), qc = op.Dot( op ) - r * r;
		float? best = null;
		void Keep( float t ) { if ( t >= 0 && (best is null || t < best) ) best = t; }
		if ( qa > 1e-8f )
		{
			float disc = qb * qb - 4 * qa * qc;
			if ( disc >= 0 )
			{
				float t = (-qb - MathF.Sqrt( disc )) / (2 * qa);
				float h = on + t * dn;
				if ( h >= 0 && h <= length ) Keep( t );
			}
		}
		foreach ( var c in new[] { a, b } )
		{
			var oc = o - c;
			float pb = oc.Dot( d ), pc = oc.Dot( oc ) - r * r, disc = pb * pb - pc;
			if ( disc >= 0 ) Keep( -pb - MathF.Sqrt( disc ) );
		}
		return best;
	}

	/// <summary>"rfg_ai_info": each person thinking of a fight, its goal, its target and what it believes.</summary>
	[ConCmd( "rfg_ai_info" )]
	public static void Info()
	{
		if ( Game.ActiveScene is not { } scene ) return;
		foreach ( var person in scene.GetAllComponents<Person>() )
		{
			if ( person.Thing is not { Dead: false } || person.Beliefs.Count == 0 && person.Doing == Person.Intent.None ) continue;
			var target = person.Target is { } t ? $"{(t.Kind == ThingKind.Player ? "player" : t.GetComponent<Person>()?.Character)} {person.WorldPosition.Distance( t.WorldPosition ) / M:0} m" : "none";
			Log.Info( $"{person.Character} ({person.Team}): {person.Doing}{(person.InCover != Person.CoverStep.None ? $" ({person.InCover} cover)" : "")}, target {target}; {string.Join( ", ", person.Beliefs.Values.Select( b => $"{(b.Who.Kind == ThingKind.Player ? "player" : b.Who.GetComponent<Person>()?.Character)}{(b.Exists ? " exists" : "")}{(b.HasPosition ? " at" : "")}{(b.InSight ? " seen" : "")}{(b.Unfriendly ? " stranger" : "")}" ) )}" );
		}
	}

	/// <summary>A sound people may hear (npc_sound_info).</summary>
	public enum Sound { Gunfire, Pain, Death, Explosion, Footstep, Shout, Corpse }

	/// <summary>
	/// A sound everyone within its reach hears, without regard to walls (propagate RM 0xA83DE0): every living person whose head is within it, but the
	/// one who made it. What each makes of it is their own (Person.Hear).
	/// </summary>
	public void Heard( Sound sound, Vector3 at, WorldThing source, float radius, WorldThing other = null, WeaponData weapon = null )
	{
		if ( !Thinks || radius <= 0 ) return;
		foreach ( var person in Scene.GetAllComponents<Person>() )
		{
			if ( person.Thing is not { Dead: false } listener || listener == source ) continue;
			if ( Combat.EyeOf( listener ).Distance( at ) > radius * M ) continue;
			person.Hear( sound, at, source, other, weapon );
		}
	}
}
