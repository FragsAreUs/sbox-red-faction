namespace RfgMountTest;

/// <summary>
/// What a person knows of others, as Guerrilla's ai_perception (RM 0x6C2FA0) keeps it: no suspicion meter; someone in its view cone that a ray
/// reaches is seen at once, on its next look about (every 350-450 ms, 650-800 for civilians, twice that far from the player), and becomes beliefs
/// (that an enemy exists, where it is, first and last contact) that age and are forgotten by Guerrilla's times. Gunfire, pain and blows tell it of
/// others without sight. Its combat target is picked and switched from these (update_combat_target RM 0x682D60, should_switch_targets RM 0x683060).
/// </summary>
public sealed partial class Person
{
	/// <summary>What it believes of one other (ai_belief, by type in Guerrilla; one record a human here).</summary>
	public sealed class Belief
	{
		public WorldThing Who;
		/// <summary>ENEMY_EXISTS: where it was last thought to be, how sure (relevance: lower is surer), when.</summary>
		public bool Exists;
		public float ExistsRel = 99, ExistsAt;
		public Vector3 ExistsPos;
		/// <summary>ENEMY_POSITION: where it is, how sure, when (30 s).</summary>
		public bool HasPosition;
		public Vector3 Position;
		public float PositionRel, PositionAt;
		public bool FirstContact;
		public float LastContactAt = -999;
		public Vector3 LastContactPos;
		/// <summary>DAMAGE_TAKEN and SHOULD_ENGAGE_ENEMY: when.</summary>
		public float DamageAt = -999, ShouldEngageAt = -999;
		/// <summary>UNFRIENDLY (8 s): a stranger watched.</summary>
		public bool Unfriendly;
		public float UnfriendlyAt;
		/// <summary>Whether the last ray between them was clear.</summary>
		public bool InSight;
	}

	readonly Dictionary<WorldThing, Belief> _beliefs = new();
	public IReadOnlyDictionary<WorldThing, Belief> Beliefs => _beliefs;
	/// <summary>Its combat target (human +0x974), null for none.</summary>
	public WorldThing Target { get; private set; }
	public string Team => Combat.TeamOf( Thing );
	public Vector3 Velocity => _velocity;

	float _noticeAt, _forgetAt, _allyAt;
	bool _replan;
	/// <summary>Its nearest ally within 50 m (CLOSEST_ALLY), for waiting on its burst.</summary>
	Person _closestAlly;

	Belief BeliefOf( WorldThing who )
	{
		if ( !_beliefs.TryGetValue( who, out var belief ) ) _beliefs[who] = belief = new Belief { Who = who };
		return belief;
	}

	/// <summary>Whether it is far enough from the player to think at half the rate (reduced_processing: 40 m, RM 0x6C3737).</summary>
	bool Far()
	{
		var player = Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		return !player.IsValid() || player.WorldPosition.WithZ( 0 ).Distance( WorldPosition.WithZ( 0 ) ) > 40 * M;
	}

	/// <summary>
	/// How it regards someone (get_effective_disposition RM 0x665AF0): by their teams, but the player is taken for a civilian (his undercover team) by
	/// those who regard civilians better than Guerrillas, unless they are EDF on yellow alert or more or already believe he is an enemy
	/// (treat_as_undercover RM 0x6657B0).
	/// </summary>
	public Disposition Regard( WorldThing other )
	{
		var d = Combat.Between( Team, Combat.TeamOf( other ) );
		if ( other.Kind != ThingKind.Player ) return d;
		var undercover = Combat.Between( Team, "civilian" );
		if ( undercover <= d ) return d;
		bool alerted = Combat.Between( Team, "edf" ) >= Disposition.Friendly && Combat.Alert >= 1;
		bool known = _beliefs.TryGetValue( other, out var belief ) && belief.Exists;
		return alerted || known ? d : undercover;
	}

	/// <summary>Each frame: forgetting, the target kept, looking about when it is time.</summary>
	void Sense( Combat combat )
	{
		CheckTarget();
		if ( Time.Now >= _forgetAt )
		{
			_forgetAt = Time.Now + Game.Random.Float( 0.4f, 0.5f );
			Forget();
		}
		if ( Time.Now < _noticeAt || !combat.MayNotice() ) return;
		float mult = Far() ? 2 : 1;
		_noticeAt = Time.Now + mult * (Combat.NonCombatant( Team ) ? Game.Random.Float( 0.65f, 0.8f ) : Game.Random.Float( 0.35f, 0.45f ));
		Notice( combat );
		if ( Target is null ) UpdateTarget();
	}

	/// <summary>notice_humans (RM 0x6C2940): everyone hostile is looked for; strangers too while it has no enemy's place, or only the player.</summary>
	void Notice( Combat combat )
	{
		bool strangers = !_beliefs.Values.Any( x => x.HasPosition );
		bool allies = Time.Now >= _allyAt;
		if ( allies ) { _allyAt = Time.Now + (Far() ? 2 : 1); _closestAlly = null; }
		float nearest = 50 * M;
		foreach ( var other in combat.Humans() )
		{
			if ( other == Thing ) continue;
			var d = Regard( other );
			if ( d == Disposition.Hostile ) NoticeEnemy( combat, other );
			else if ( d == Disposition.Unfriendly && (strangers || other.Kind == ThingKind.Player) ) NoticeStranger( combat, other );
			else if ( d == Disposition.Allied && allies && other.GetComponent<Person>() is { } ally && ally.WorldPosition.Distance( WorldPosition ) is var far && far < nearest )
				(nearest, _closestAlly) = (far, ally);
		}
	}

	/// <summary>
	/// The view cone (target_in_fov RM 0x6650F0, get_view_frustum_params RM 0x63D990): 35 m, 150° across and 80° high; once it has spotted someone (an
	/// enemy believed in, surely) 80 m, 190° and 140°; on orange alert and up 45 and 90 m. Twice as far with a scope, 2.5 times at one in a vehicle; half
	/// as far and two thirds as wide for the player crouched (unless EDF on alert); 75 m more for one it should engage. Ours: from its body's facing,
	/// not its head's.
	/// </summary>
	bool InView( WorldThing other )
	{
		if ( CombatTables.Now is not { } t ) return false;
		_beliefs.TryGetValue( other, out var belief );
		bool spotted = belief is { Exists: true } && belief.ExistsRel <= 1;
		bool high = Combat.Alert >= 2 && (other.Kind == ThingKind.Player || spotted);
		float length = spotted ? (high ? t.FovHighSpotted : t.FovLowSpotted) : (high ? t.FovHigh : t.FovLow);
		float width = spotted ? t.FovWidthSpotted : t.FovWidth, height = spotted ? t.FovHeightSpotted : t.FovHeight;
		if ( _held?.Data.MayScope ?? false ) length *= 2;
		if ( other.GetComponent<GuerrillaPlayer>() is { Crouching: true } && (Combat.Between( Team, "edf" ) < Disposition.Friendly || Combat.Alert == 0) )
		{
			length *= 0.5f;
			width *= 2f / 3;
		}
		if ( belief is not null && Time.Now - belief.ShouldEngageAt < 15 ) length += 75;
		var eye = Combat.EyeOf( Thing );
		var to = Combat.HeadOf( other ) - eye;
		float dist = to.Length / M;
		if ( dist > length ) return false;
		if ( dist < 0.01f ) return true;
		var local = WorldRotation.Inverse * to;
		float across = MathF.Abs( MathF.Atan2( local.y, local.x ) ), up = MathF.Abs( MathF.Atan2( local.z, local.WithZ( 0 ).Length ) );
		float margin = 0.5f / dist;
		return across - margin <= MathX.DegreeToRadian( width ) / 2 && up - margin <= MathX.DegreeToRadian( height ) / 2;
	}

	/// <summary>notice_enemy (RM 0x6BD910): in the cone, a ray is asked for; seen, it is believed in at once.</summary>
	void NoticeEnemy( Combat combat, WorldThing other )
	{
		if ( !InView( other ) ) { NotSeen( other ); return; }
		switch ( combat.Sees( Thing, other, !Combat.NonCombatant( Team ) ) )
		{
			case true: Seen( other ); break;
			case false: NotSeen( other ); break;
		}
	}

	/// <summary>
	/// An enemy seen (record_enemy_is_visible RM 0x6A71A0): with r its distance / 3.5, that it exists (r / 20, at most 1), where (r), last and first
	/// contact. The first enemy whose place it knows makes it react and replan.
	/// </summary>
	void Seen( WorldThing other )
	{
		float r = WorldPosition.Distance( other.WorldPosition ) / M / 3.5f;
		bool first = !_beliefs.Values.Any( x => x.HasPosition );
		var belief = BeliefOf( other );
		belief.Exists = true;
		belief.ExistsRel = MathF.Min( r / 20, 1 );
		belief.ExistsAt = Time.Now;
		belief.ExistsPos = other.WorldPosition;
		belief.HasPosition = true;
		belief.Position = other.WorldPosition;
		belief.PositionRel = r;
		belief.PositionAt = Time.Now;
		belief.LastContactAt = Time.Now;
		belief.LastContactPos = other.WorldPosition;
		belief.FirstContact = true;
		belief.Unfriendly = false;
		belief.InSight = true;
		ConsiderSwitching( other );
		if ( first ) _replan = true;
	}

	/// <summary>Out of sight (record_enemy_not_visible RM 0x63E340): first contact goes once where it was is a second old.</summary>
	void NotSeen( WorldThing other )
	{
		if ( !_beliefs.TryGetValue( other, out var belief ) ) return;
		belief.InSight = false;
		if ( !belief.HasPosition || Time.Now - belief.PositionAt > 1 ) belief.FirstContact = false;
	}

	/// <summary>
	/// A stranger watched (record_los_result_unfriendly RM 0x6A73F0): an EDF trooper within 3 m of the player with an obvious weapon goes after him
	/// (start_beatdown; ours: as an enemy at once).
	/// </summary>
	void NoticeStranger( Combat combat, WorldThing other )
	{
		if ( !InView( other ) || combat.Sees( Thing, other, false ) != true ) return;
		var belief = BeliefOf( other );
		belief.Unfriendly = true;
		belief.UnfriendlyAt = Time.Now;
		if ( Team == "edf" && other.GetComponent<PlayerWeapons>() is { Current.Data: { } weapon } && weapon.Flag( "is obvious weapon" )
			&& WorldPosition.Distance( other.WorldPosition ) <= (CombatTables.Now?.ObviousWeaponDist ?? 3) * M )
			GoHostile( other );
	}

	/// <summary>A stranger proved an enemy (go_hostile_on_unfriendly_target RM 0x6A6E60).</summary>
	void GoHostile( WorldThing other )
	{
		var belief = BeliefOf( other );
		belief.Unfriendly = false;
		belief.Exists = true;
		belief.ExistsRel = 1;
		belief.ExistsAt = Time.Now;
		belief.ExistsPos = other.WorldPosition;
		belief.HasPosition = true;
		belief.Position = other.WorldPosition;
		belief.PositionRel = WorldPosition.Distance( other.WorldPosition ) / M / 3.5f;
		belief.PositionAt = Time.Now;
		ConsiderSwitching( other );
		_replan = true;
	}

	/// <summary>
	/// Told of an enemy without seeing it (note_possible_enemy_location RM 0x6B8520): a stranger becomes an enemy; one whose place it knows is put
	/// where it truly is; else it is believed in, and its place known if surely (relevance 1).
	/// </summary>
	void NoteEnemy( WorldThing enemy, float rel )
	{
		if ( enemy is null || enemy == Thing || enemy.Dead ) return;
		if ( enemy.Kind == ThingKind.Player && Combat.Between( Team, "guerrilla" ) == Disposition.Allied ) return;
		var belief = BeliefOf( enemy );
		if ( belief.Unfriendly ) { GoHostile( enemy ); return; }
		bool fresh = !belief.Exists;
		belief.Exists = true;
		belief.ExistsRel = MathF.Min( belief.ExistsRel, rel );
		belief.ExistsAt = Time.Now;
		belief.ExistsPos = enemy.WorldPosition;
		if ( belief.HasPosition || rel <= 1 )
		{
			belief.HasPosition = true;
			belief.Position = enemy.WorldPosition;
			belief.PositionRel = WorldPosition.Distance( enemy.WorldPosition ) / M / 3.5f;
			belief.PositionAt = Time.Now;
		}
		ConsiderSwitching( enemy );
		if ( fresh ) _replan = true;
	}

	/// <summary>Only that an enemy is about, where a noise was (suggest_enemy_exists RM 0x6B82D0).</summary>
	void SuggestEnemy( WorldThing enemy, Vector3 at, float rel )
	{
		if ( enemy is null || enemy == Thing || enemy.Dead ) return;
		var belief = BeliefOf( enemy );
		if ( belief.Unfriendly ) { GoHostile( enemy ); return; }
		bool fresh = !belief.Exists;
		belief.Exists = true;
		belief.ExistsRel = MathF.Min( belief.ExistsRel, rel );
		belief.ExistsAt = Time.Now;
		belief.ExistsPos = at;
		ConsiderSwitching( enemy );
		if ( fresh ) _replan = true;
	}

	/// <summary>
	/// A sound it heard (Combat.Heard). Gunfire (weapon_sound_heard RM 0x6BE230): an ally's tells it of the ally's target, an enemy's of the enemy, surely
	/// if within half the sound's reach (at most 15 m), else vaguely. Pain (pain_sound_heard RM 0x6B8E10, 15 m): an enemy's tells where it is; an
	/// ally's that whoever hurt it is about, and should be engaged. A shout (alert_enemy RM 0x6B9680, 25 m): an ally's enemy, surely.
	/// </summary>
	public void Hear( Combat.Sound sound, Vector3 at, WorldThing source, WorldThing other, WeaponData weapon )
	{
		if ( Thing is not { Dead: false } ) return;
		switch ( sound )
		{
			case Combat.Sound.Gunfire when source is not null:
				{
					var d = Regard( source );
					float radius = weapon?.Values.Number( "sounds/sound_radius", 50 ) ?? 50, near = MathF.Min( radius / 2, 15 );
					float dist = Combat.EyeOf( Thing ).Distance( at ) / M;
					// Ours: the player's own target isn't known, so his allies take nothing from his shots yet
					if ( d == Disposition.Allied && source.GetComponent<Person>()?.Target is { } theirs ) NoteEnemy( theirs, 1 );
					else if ( d == Disposition.Hostile ) NoteEnemy( source, dist <= near ? 1 : 10 );
					break;
				}
			case Combat.Sound.Pain when source is not null:
				{
					var d = Regard( source );
					if ( d == Disposition.Hostile ) NoteEnemy( source, 20 );
					else if ( d >= Disposition.Friendly && other is not null && Combat.Between( Team, Combat.TeamOf( other ) ) == Disposition.Hostile )
					{
						SuggestEnemy( other, other.WorldPosition, 20 );
						BeliefOf( other ).ShouldEngageAt = Time.Now;
					}
					break;
				}
			case Combat.Sound.Shout when source is not null && other is not null:
				if ( Combat.Between( Team, Combat.TeamOf( source ) ) == Disposition.Allied ) NoteEnemy( other, 1 );
				break;
		}
	}

	/// <summary>
	/// It was hurt (register_hit RM 0x6B9270), by the teams as they truly are: by a weapon that isn't explosive it knows exactly where its attacker is,
	/// else only that it is about; it should engage it either way.
	/// </summary>
	void Struck( Hurt hurt )
	{
		if ( WorldThing.Of( hurt.From ) is not { } attacker || attacker == Thing ) return;
		if ( Combat.Between( Team, Combat.TeamOf( attacker ) ) != Disposition.Hostile ) return;
		var belief = BeliefOf( attacker );
		belief.DamageAt = Time.Now;
		belief.ShouldEngageAt = Time.Now;
		if ( hurt.By == DamagedBy.Explosion || hurt.Weapon is null ) SuggestEnemy( attacker, attacker.WorldPosition, 15 );
		else NoteEnemy( attacker, 1 );
	}

	/// <summary>
	/// Forgetting, every 400-500 ms (belief_should_expire RM 0x664760): where an enemy is, 30 s after it was last known; a stranger, 8 s; the dead at
	/// once. That an enemy exists is kept while on alert, and of the player forgotten when the search time its surety gives has gone (5 minutes for
	/// the surest, down to half a minute at 20; remaining_enemy_search_time RM 0x63DEE0).
	/// </summary>
	void Forget()
	{
		foreach ( var (who, belief) in _beliefs.ToList() )
		{
			if ( !who.IsValid() || who.Dead ) { _beliefs.Remove( who ); continue; }
			if ( belief.HasPosition && Time.Now - belief.PositionAt > 30 ) belief.HasPosition = false;
			if ( belief.Unfriendly && Time.Now - belief.UnfriendlyAt > 8 ) belief.Unfriendly = false;
			bool onAlert = Combat.Between( Team, "edf" ) >= Disposition.Friendly && Combat.Alert >= 1;
			if ( belief.Exists && !onAlert && who.Kind == ThingKind.Player && Time.Now - belief.ExistsAt > SearchMinutes( belief.ExistsRel ) * 60 ) belief.Exists = false;
			if ( !belief.Exists && !belief.HasPosition && !belief.Unfriendly && Time.Now - belief.DamageAt > 60 ) _beliefs.Remove( who );
		}
	}

	/// <summary>Cover_blown_time_table: minutes by relevance, {1: 5, 3: 4, 5: 3, 10: 2, 15: 1, 20: 0.5}, none past 20.</summary>
	static float SearchMinutes( float rel )
	{
		(float Rel, float Minutes)[] table = { (1, 5), (3, 4), (5, 3), (10, 2), (15, 1), (20, 0.5f) };
		if ( rel <= table[0].Rel ) return table[0].Minutes;
		for ( int k = 1; k < table.Length; k++ )
			if ( rel <= table[k].Rel ) return MathX.Lerp( table[k - 1].Minutes, table[k].Minutes, (rel - table[k - 1].Rel) / (table[k].Rel - table[k - 1].Rel) );
		return 0;
	}

	static bool Armed( WorldThing who ) => who.GetComponent<Person>() is { Weapon: not null } || who.GetComponent<PlayerWeapons>() is { Current: not null };

	/// <summary>The target dropped (check_combat_target RM 0x682AF0): gone, dead, no longer believed in, or no longer an enemy.</summary>
	void CheckTarget()
	{
		if ( Target is null ) return;
		if ( !Target.IsValid() || Target.Dead || !_beliefs.TryGetValue( Target, out var belief ) || !belief.Exists || Regard( Target ) > Disposition.Unfriendly )
		{
			Target = null;
			_replan = true;
		}
	}

	/// <summary>
	/// A target when it has none (update_combat_target RM 0x682D60): of the enemies whose place it knows, the first in sight and armed; else an armed one
	/// before one that isn't, one in sight before one that isn't; else the first believed in.
	/// </summary>
	void UpdateTarget()
	{
		Belief best = null;
		foreach ( var belief in _beliefs.Values )
		{
			if ( !belief.HasPosition || !belief.Who.IsValid() || belief.Who.Dead || Regard( belief.Who ) > Disposition.Unfriendly ) continue;
			bool armed = Armed( belief.Who );
			if ( belief.InSight && armed ) { best = belief; break; }
			if ( best is null || armed && !Armed( best.Who ) || armed == Armed( best.Who ) && belief.InSight && !best.InSight ) best = belief;
		}
		best ??= _beliefs.Values.FirstOrDefault( x => x.Exists && x.Who.IsValid() && !x.Who.Dead && Regard( x.Who ) <= Disposition.Unfriendly );
		if ( best is null ) return;
		SetTarget( best.Who );
	}

	void SetTarget( WorldThing who )
	{
		if ( Target == who ) return;
		Target = who;
		_acquiredAt = Time.Now;
		_replan = true;
	}

	/// <summary>
	/// Whether to take someone for its target (should_switch_targets RM 0x683060): one believed in before one that isn't, one whose place it knows before
	/// one whose isn't, the dangerous (the player, the armed) before the harmless; else the nearer, its own target counting 2 m nearer, one that hurt it
	/// in the last 1.5 s or that it should engage (×1.2 + 2) before one that didn't, and 1.5 m more for one not after it.
	/// </summary>
	void ConsiderSwitching( WorldThing c )
	{
		if ( c == Target || Regard( c ) > Disposition.Unfriendly ) return;
		var cur = Target;
		if ( cur is null || !cur.IsValid() || cur.Dead ) { SetTarget( c ); return; }
		var bc = BeliefOf( c );
		_beliefs.TryGetValue( cur, out var bk );
		bool? Pick( bool forC, bool forCur ) => forC == forCur ? null : forC;
		if ( Pick( bc.Exists, bk?.Exists ?? false ) is { } a ) { if ( a ) SetTarget( c ); return; }
		if ( Pick( bc.HasPosition, bk?.HasPosition ?? false ) is { } b ) { if ( b ) SetTarget( c ); return; }
		bool Dangerous( WorldThing w ) => w.Kind == ThingKind.Player || Armed( w );
		if ( Pick( Dangerous( c ), Dangerous( cur ) ) is { } e ) { if ( e ) SetTarget( c ); return; }
		float dc = WorldPosition.Distance( c.WorldPosition ) / M + 2, dk = WorldPosition.Distance( cur.WorldPosition ) / M;
		bool Matches( Belief x, ref float d )
		{
			if ( x is null ) return false;
			if ( Time.Now - x.ShouldEngageAt < 5 ) { d = d * 1.2f + 2; return true; }
			return x.FirstContact || Time.Now - x.DamageAt < 1.5f;
		}
		bool mc = Matches( bc, ref dc ), mk = Matches( bk, ref dk );
		if ( mc != mk ) { if ( mc ) SetTarget( c ); return; }
		bool AfterMe( WorldThing w ) => w.GetComponent<Person>()?.Target == Thing || w.Kind == ThingKind.Player;
		if ( !AfterMe( c ) ) dc += 1.5f;
		if ( !AfterMe( cur ) ) dk += 1.5f;
		if ( dk > dc ) SetTarget( c );
	}
}
