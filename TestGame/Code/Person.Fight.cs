using System.Threading.Tasks;
using Vec2 = System.Numerics.Vector2;

namespace RfgMountTest;

/// <summary>
/// How a person fights, as Guerrilla's planner ranks its combat goals (do_replan RM 0x6BA160, a new plan every 1.5-3 s, 4-6 s far from the player, 8
/// replans a frame for everyone) and its actions do them: reload (3700 at a fifth of a magazine, 1500 at half), melee (3500 within 2.24 m, else 3200,
/// within 3 m or 5 m with little ammo), advance (2600, out of range or at long range when it may maneuver), kill the enemy (2500, in sight:
/// stand and shoot, keeping its distance), acquire the target (1700, out of sight: go where it was), combat support (1300, too many attacking the
/// player already), search (1100) and return to its post (40). Cover and grenades come later (cover-research-*.md).
/// </summary>
public sealed partial class Person
{
	public enum Intent { None, Reload, Melee, Advance, Kill, Acquire, Support, Search, Return, Dodge }

	public Intent Doing { get; private set; }
	float _replanAt, _maneuverUntil, _noPathUntil, _checkAt, _adjustAt, _meleeAt, _acquiredAt;
	Vector3 _home;
	bool _homeSet;
	int _flank = Game.Random.Int( 0, 1 ) * 2 - 1;

	/// <summary>Why it can't engage its target (can_engage_target_reason RM 0x668C90).</summary>
	enum Engage { Allowed, TooMany, Distance }

	/// <summary>
	/// Whether it may engage someone: the EDF and their allies may attack the player only as the attacker limit allows (unless they should engage him),
	/// and nobody beyond 40, 60, 80 m on green, yellow, orange alert (none on red).
	/// </summary>
	Engage MayEngage( WorldThing target )
	{
		float dist = WorldPosition.Distance( target.WorldPosition ) / M;
		_beliefs.TryGetValue( target, out var belief );
		if ( Combat.Alert < 3 && dist > new[] { 40f, 60f, 80f }[Math.Clamp( Combat.Alert, 0, 2 )] ) return Engage.Distance;
		if ( target.Kind == ThingKind.Player && Combat.Between( Team, "edf" ) == Disposition.Allied && !(belief is not null && Time.Now - belief.ShouldEngageAt < 15) )
			if ( Scene.GetSystem<Combat>() is { } combat && !combat.MayAttackPlayer( this, dist, belief is not null && Time.Now - belief.LastContactAt < 10 ) ) return Engage.TooMany;
		return Engage.Allowed;
	}

	/// <summary>The weapon's range category for a distance (weapon::get_range_category RM 0xBD9C50): close, optimal, long, out of range.</summary>
	int RangeOf( float dist )
	{
		if ( _held?.Data is not { } data ) return 3;
		var v = data.Values;
		if ( dist < v.Number( "min_engagement_distance" ) ) return 0;
		if ( dist <= v.Number( "max_engagement_distance", 20 ) ) return 1;
		return dist <= v.Number( "range_max", 35 ) ? 2 : 3;
	}

	float MagazineShare => _held?.Data is { } data && data.Magazine > 0 && !data.IsMelee && !data.IsThrown ? (float)_magazine / data.Magazine : 1;

	/// <summary>Each frame, once it is dressed: perceive, replan when it is time, and do what it chose.</summary>
	void Fight( float delta )
	{
		if ( !Combat.Thinks || Thing is not { Dead: false } || GetComponent<BodyRagdoll>() is { Limp: true } || Scene.GetSystem<Combat>() is not { } combat ) return;
		if ( !_homeSet ) (_home, _homeSet) = (WorldPosition, true);
		Sense( combat );
		Drift( delta );
		if ( (_replan || Time.Now >= _replanAt) && combat.MayReplan() )
		{
			_replan = false;
			_replanAt = Time.Now + (Far() ? Game.Random.Float( 4, 6 ) : Game.Random.Float( 1.5f, 3 ));
			var was = Doing;
			Doing = Choose();
			if ( Doing != was ) Begin( was );
		}
		Do( delta );
		Arms( delta );
	}

	/// <summary>The goal of most fitness whose conditions hold.</summary>
	Intent Choose()
	{
		var goal = Intent.None;
		float best = 0;
		void Offer( Intent g, float fitness )
		{
			if ( fitness > best ) (best, goal) = (fitness, g);
		}
		bool combatant = !Combat.NonCombatant( Team ) && _held?.Data is { IsFirearm: true };
		if ( combatant && !_reloading )
		{
			float share = MagazineShare;
			if ( share <= 0.2f ) Offer( Intent.Reload, 3700 );
			else if ( share <= 0.5f && Target is null ) Offer( Intent.Reload, 1500 );
		}
		if ( combatant && Target is { Dead: false } target && _beliefs.TryGetValue( target, out var belief ) )
		{
			float dist = WorldPosition.Distance( target.WorldPosition ) / M;
			var engage = MayEngage( target );
			if ( belief.InSight )
			{
				float reach = MagazineShare < 0.25f ? 5 : 3;
				if ( dist <= reach && engage == Engage.Allowed ) Offer( Intent.Melee, dist <= 2.24f ? 3500 : 3200 );
				int range = RangeOf( dist );
				// Advance: not within 3 s of leaving cover unless already advancing (advance_goal::get_fitness RM 0x6A10F1)
				if ( engage == Engage.Allowed && (range == 3 || range == 2 && Time.Now >= _maneuverUntil) && Time.Now >= _noPathUntil
					&& (Doing == Intent.Advance || Time.Now - _leftCoverAt >= 3) ) Offer( Intent.Advance, 2600 );
				if ( engage == Engage.Allowed ) Offer( Intent.Kill, 2500 );
				// Dodge (dodge_goal 3400: shot at in the last second; ours, struck by it): stepped in at a node that still shields; not while it covers
				// someone (dodge_cover RM 0x6C26A3)
				if ( Time.Now - belief.DamageAt < 1 && CoverNode is not null && InCover is CoverStep.In or CoverStep.Out && !Providing ) Offer( Intent.Dodge, 3400 );
			}
			// Acquire: not while going to cover (acquire_target_goal::get_fitness RM 0x67C855); ours: unless going there for acquiring itself, which every
			// replan would otherwise end
			else if ( belief.HasPosition && engage == Engage.Allowed && (InCover != CoverStep.Going || Doing == Intent.Acquire) ) Offer( Intent.Acquire, 1700 );
			if ( belief.HasPosition && engage == Engage.TooMany ) Offer( Intent.Support, 1300 );
			if ( !belief.FirstContact && belief.Exists && !belief.InSight ) Offer( Intent.Search, 1100 );
		}
		if ( combatant && Target is null && _beliefs.Values.Any( x => x.Exists && x.Who.IsValid() && !x.Who.Dead && Regard( x.Who ) == Disposition.Hostile ) ) Offer( Intent.Search, 1100 );
		if ( _homeSet && goal == Intent.None && WorldPosition.Distance( _home ) > 10 * M && Time.Now - _lastFought < 60 ) Offer( Intent.Return, 40 );
		return CoverPlan( goal );
	}

	/// <summary>
	/// Whether the goal is fought from cover, as the planner's cheapest plan is: killing the enemy beside a node that shields from another enemy, in the
	/// open (attack /w def. cover 50), else from a node (go to 100 + slide in 20 + step out 20 + attack 100), before standing to shoot (500), asking
	/// for covering fire on the way; advancing by cover (1000 + 120-140) before advancing in the open (2500), which in cover at long range it can't;
	/// acquiring from a node against the believed place; reloading and dodging stepped in at the node it holds (15 m defensive search for dodging),
	/// reloading at its node in the open; supporting stepped out at the node it is in; sides switched when the enemy crosses over
	/// (adjust_cover_stance_goal 2800). Any other goal leaves the node. The goal, which may become killing.
	/// </summary>
	Intent CoverPlan( Intent goal )
	{
		var target = Target;
		Cover.Node node = null;
		bool open = false;
		if ( target is { Dead: false } && goal is Intent.Kill )
		{
			node = DefensiveNode( target );
			open = node is not null;
			node ??= CoverFor( target, false );
		}
		else if ( target is { Dead: false } && goal is Intent.Advance )
		{
			node = AdvanceCover( target );
			// Plain advance can't be planned in cover at long range (advance RM 0x624250): it fights from where it is
			if ( node is null && InCover is CoverStep.In or CoverStep.Out && RangeOf( WorldPosition.Distance( target.WorldPosition ) / M ) == 2 )
			{
				goal = Intent.Kill;
				node = CoverFor( target, false );
			}
		}
		// Acquire: from cover against where it was last believed (cover_last_location 500) before going there (go_to_believed_location 1600, RM 0x616CF5)
		else if ( target is { Dead: false } && goal is Intent.Acquire && _beliefs.TryGetValue( target, out var belief ) && belief.HasPosition )
			node = CoverFor( target, false, belief.Position );
		else if ( target is { Dead: false } && goal is Intent.Dodge ) node = CoverFor( target, true );
		else if ( goal is Intent.Reload && CoverNode is not null && InCover is CoverStep.In or CoverStep.Out or CoverStep.Open ) (node, open) = (CoverNode, _openNode);
		else if ( target is { Dead: false } && goal is Intent.Support ) node = SupportNode( target );
		if ( node is null )
		{
			if ( CoverNode is not null ) AbandonCover();
			return goal;
		}
		if ( node != CoverNode || goal != Doing ) _lastLocationUntil = -1;
		if ( node != CoverNode || goal != Doing ) _advanced = false;
		if ( node != CoverNode )
		{
			Reserve( node );
			_openNode = open;
			if ( goal == Intent.Kill && !open && target is not null ) RequestCoveringFire( target );
		}
		else if ( open != _openNode )
		{
			// The same node used the other way: going there again (attack_defensive_cover's plan goes to it without the cover state; attack_cover's slides in)
			_openNode = open;
			InCover = CoverStep.Going;
		}
		else if ( target is not null && !open ) SwitchSides( Navigation.FromWorld( Combat.HeadOf( target ) ) );
		return goal;
	}

	float _lastFought = -999;

	/// <summary>A new goal: what the last one left is stopped.</summary>
	void Begin( Intent was )
	{
		if ( CoverNode is null && Doing is Intent.Kill or Intent.Support or Intent.Melee or Intent.Reload or Intent.None ) Stop();
		if ( Doing != Intent.Kill && Doing != Intent.Advance ) EndBurst();
		_checkAt = 0;
		if ( Doing == Intent.Reload && CoverNode is null ) StartReload();
		if ( Doing == Intent.Dodge ) _dodgeUntil = Time.Now + Game.Random.Float( 1, 2 );
	}

	/// <summary>When covering the last location ends (-1 until it has stepped out there).</summary>
	float _lastLocationUntil = -1;

	/// <summary>How long a dodge stays stepped in. Ours: 1-2 s (dodge_cover ends with a timer whose length wasn't read).</summary>
	float _dodgeUntil;

	/// <summary>The goal's action, each frame.</summary>
	void Do( float delta )
	{
		var target = Target;
		_beliefs.TryGetValue( target ?? Thing, out var belief );
		switch ( Doing )
		{
			case Intent.Kill when target is not null && CoverNode is not null:
				_lastFought = Time.Now;
				InCoverDo( target, _openNode ? CoverUse.Open : CoverUse.Attack );
				break;
			case Intent.Advance when target is not null && CoverNode is not null:
				_lastFought = Time.Now;
				InCoverDo( target, CoverUse.Advance );
				break;
			case Intent.Kill when target is not null:
				_lastFought = Time.Now;
				Face( target.WorldPosition );
				Attack( target );
				break;
			case Intent.Dodge when target is not null && CoverNode is not null:
				InCoverDo( target, CoverUse.Dodge );
				if ( Time.Now >= _dodgeUntil ) _replan = true;
				break;
			case Intent.Reload when CoverNode is not null:
				InCoverDo( target ?? Thing, CoverUse.Reload );
				break;
			case Intent.Support when target is not null && CoverNode is not null:
				// combat_support_cover (RM 0x679440): ready, never firing nor moving, until it may engage again
				_lastFought = Time.Now;
				InCoverDo( target, CoverUse.Support );
				if ( MayEngage( target ) == Engage.Allowed ) _replan = true;
				break;
			case Intent.Advance when target is not null:
				_lastFought = Time.Now;
				Advance( target );
				if ( belief is { InSight: true } ) FireAt( target, true );
				break;
			case Intent.Acquire when target is not null && belief is { HasPosition: true } && CoverNode is { } node:
				{
					// cover_last_location (RM 0x6756E0, 0x675750): stepped out it aims at the place, combat ready; 3-5 s on, it leaves and the node is off 12 s
					InCoverDo( target, CoverUse.Aim, belief.Position );
					if ( InCover == CoverStep.Out && _lastLocationUntil < 0 ) _lastLocationUntil = Time.Now + Game.Random.Float( 3, 5 );
					if ( _lastLocationUntil >= 0 && Time.Now >= _lastLocationUntil )
					{
						Cover.Disable( node, Cover.Off.Temporary, 12 );
						AbandonCover();
						_replan = true;
					}
					break;
				}
			case Intent.Acquire when belief is { HasPosition: true }:
				_lastFought = Time.Now;
				if ( !Going || Navigation.World( Goal ).Distance( belief.Position ) > 3 * M ) GoTo( belief.Position, true );
				if ( Path is null && !_wants && WorldPosition.Distance( belief.Position ) < 3 * M ) _replan = true;
				break;
			case Intent.Support when target is not null:
				_lastFought = Time.Now;
				Face( target.WorldPosition );
				break;
			case Intent.Search:
				{
					var search = belief is { Exists: true } ? belief : _beliefs.Values.FirstOrDefault( x => x.Exists );
					if ( search is not null && !Going && WorldPosition.Distance( search.ExistsPos ) > 2 * M ) GoTo( search.ExistsPos, false );
					break;
				}
			case Intent.Melee when target is not null:
				_lastFought = Time.Now;
				Melee( target );
				break;
			case Intent.Return:
				if ( !Going && WorldPosition.Distance( _home ) > 2 * M ) GoTo( _home, false );
				break;
		}
	}

	/// <summary>Turns it toward a place where it stands.</summary>
	void Face( Vector3 at )
	{
		var way = Navigation.FromWorld( at ) - Navigation.FromWorld( WorldPosition );
		var flat = new Vec2( way.X, way.Z );
		if ( flat.LengthSquared() > 1e-6f ) _steer = Vec2.Normalize( flat );
	}

	/// <summary>
	/// Standing and shooting (attack_action RM 0x6B6100): it fires when it can, and every 1-1.5 s keeps its distance (combat_position_adjust_do_frame RM
	/// 0x693C40): pushed away from a target nearer than 3.25 m by 2.5 times the shortfall, and from allies within 10 m that fired in the last 8 s; it
	/// moves only for a push of 2 or more, 1.5 times its walk speed along it. A target within 3 m sends it to melee (every 0.5 s).
	/// </summary>
	void Attack( WorldThing target )
	{
		float dist = WorldPosition.Distance( target.WorldPosition ) / M;
		if ( Time.Now >= _checkAt )
		{
			_checkAt = Time.Now + 0.5f;
			if ( dist < 3 ) _replan = true;
		}
		FireAt( target, false );
		if ( Time.Now < _adjustAt || Time.Now < _maneuverUntil ) return;
		_adjustAt = Time.Now + Game.Random.Float( 1, 1.5f );
		var push = Vector3.Zero;
		var away = (WorldPosition - target.WorldPosition).WithZ( 0 );
		if ( dist < 3.25f && away.Length > 0.01f ) push += away.Normal * 2.5f * (3.25f - dist);
		foreach ( var ally in Scene.GetAllComponents<Person>() )
		{
			if ( ally == this || ally.Thing is not { Dead: false } || Time.Now - ally._firedAt > 8 ) continue;
			var off = (WorldPosition - ally.WorldPosition).WithZ( 0 ) / M;
			float d = off.Length;
			if ( d > 10 || d < 0.01f || Regard( ally.Thing ) != Disposition.Allied ) continue;
			if ( d < 4 ) push += off.Normal * (4 - d);
		}
		if ( push.Length < 2 ) return;
		var to = WorldPosition + push.Normal * 1.5f * Speed() * M;
		GoTo( to, false );
		_maneuverUntil = Time.Now + 3;
	}

	/// <summary>
	/// Closing in (advance RM 0x698090): to the target, or past 15 m to a point 7.5 m to one side of it (Advance_flanking_min_dist,
	/// Advance_flanking_spread), running; looked at again every 2.5-4 s: done at optimal range or nearer, and at long range it stops and maneuvers no
	/// sooner than 3-5 s later. A way it can't find stops it advancing for 4 s.
	/// </summary>
	void Advance( WorldThing target )
	{
		float dist = WorldPosition.Distance( target.WorldPosition ) / M;
		if ( Time.Now < _checkAt && Going ) return;
		_checkAt = Time.Now + Game.Random.Float( 2.5f, 4 );
		int range = RangeOf( dist );
		if ( range <= 1 )
		{
			Stop();
			_replan = true;
			return;
		}
		if ( range == 2 && Path is not null )
		{
			Stop();
			_maneuverUntil = Time.Now + Game.Random.Float( 3, 5 );
			_replan = true;
			return;
		}
		var place = target.WorldPosition;
		if ( dist > 15 )
		{
			var way = (target.WorldPosition - WorldPosition).WithZ( 0 ).Normal;
			place += new Vector3( -way.y, way.x, 0 ) * _flank * 7.5f * M;
		}
		GoTo( place, true );
		if ( LastResult != PathResult.Success && Path is null && !_wants ) _noPathUntil = Time.Now + 4;
	}

	/// <summary>
	/// Melee (melee_action::enter RM 0x699BF0): a target going away at 1.5 m/s or more is run at; within the move's MaxAttackDist (1.5 m) and 1.2 m up
	/// or down it stops, faces it and strikes, the player taking PlayerDamageFromNPC and others DefaultDamage (human_combat_get_melee_damage RM 0xA09850),
	/// thrown by its RagdollImpulse. Ours: a strike every time the move has played, its hit at half way, and the Male set's ar_melee for every weapon.
	/// </summary>
	void Melee( WorldThing target )
	{
		var move = CombatTables.Now?.Melees.GetValueOrDefault( "ar_melee" );
		float reach = move?.MaxAttackDist ?? 1.5f;
		var off = target.WorldPosition - WorldPosition;
		float across = off.WithZ( 0 ).Length / M, up = MathF.Abs( off.z ) / M;
		if ( across > reach || up > 1.2f )
		{
			if ( !Going || Time.Now >= _checkAt )
			{
				_checkAt = Time.Now + 0.5f;
				GoTo( target.WorldPosition, true );
			}
			return;
		}
		Stop();
		Face( target.WorldPosition );
		if ( Time.Now < _meleeAt || _mixed?.Mixer is not { } mixer ) return;
		float length = mixer.Act( move?.Anim ?? "melee" );
		_meleeAt = Time.Now + MathF.Max( length, 1 );
		_ = Strike( target, move, length * 0.5f );
	}

	async Task Strike( WorldThing target, CombatTables.Melee move, float after )
	{
		await Task.DelaySeconds( after );
		if ( !this.IsValid() || Thing is not { Dead: false } || !target.IsValid() || target.Dead ) return;
		var off = target.WorldPosition - WorldPosition;
		if ( off.WithZ( 0 ).Length / M > (move?.MaxAttackDist ?? 1.5f) + 0.5f ) return;
		float amount = target.Kind == ThingKind.Player ? move?.PlayerDamage ?? 100 : move?.Damage ?? 320;
		target.Take( new Hurt( amount, DamagedBy.Melee, GameObject, Combat.HeadOf( target ) - Vector3.Up * 0.4f * M, off.Normal, _held?.Data, move?.RagdollImpulse ?? 70 ) );
	}

	// The weapon: its magazine, bursts, spread and aim error
	int _magazine = -1;
	bool _reloading, _bursting;
	float _reloadUntil, _pauseUntil, _refireAt, _firedAt = -999, _spreadNow, _emptyAt = -1;
	int _burstSize, _burstFired;
	Task<GuerrillaLoop> _fireLoop;

	/// <summary>Reloading, and reloading by itself once empty after Empty_Reload_Delay (human_weapons_process_human RM 0xACB3E0).</summary>
	void Arms( float delta )
	{
		if ( _held?.Data is not { } data ) return;
		if ( _magazine < 0 ) _magazine = data.Magazine;
		if ( _reloading && Time.Now >= _reloadUntil )
		{
			_reloading = false;
			_magazine = data.Magazine;
			_replan = true;
		}
		if ( !_reloading && _magazine <= 0 && !data.IsMelee && !data.IsThrown )
		{
			if ( _emptyAt < 0 ) _emptyAt = Time.Now + data.Values.Number( "empty_reload_delay", 500 ) / 1000;
			else if ( Time.Now >= _emptyAt ) StartReload();
		}
		// The spread goes back to its least over To_Spread_Min ms
		var (least, most) = Spread();
		float back = data.Values.Number( "to_spread_min", 500 ) / 1000;
		_spreadNow = Math.Clamp( _spreadNow - (most - least) / MathF.Max( back, 0.01f ) * delta, least, most );
	}

	/// <summary>
	/// A reload (ai_combat_do_reload RM 0x5E3090): its reload action played, the magazine full again when it ends, or after 1 s without one; the
	/// reserve never runs out (weapon::do_reload RM 0xBE2850 keeps two magazines for people).
	/// </summary>
	void StartReload()
	{
		if ( _reloading || _held?.Data is not { } data || _magazine >= data.Magazine ) return;
		EndBurst();
		_reloading = true;
		_emptyAt = -1;
		float length = _mixed?.Mixer?.Act( Moving ? "walk reload" : "reload" ) ?? 0;
		_reloadUntil = Time.Now + (length > 0 ? length : 1);
		if ( data.Values.Text( "sounds/reload_sound" ) is { Length: > 0 } sound ) _ = GuerrillaSounds.Play( sound, WorldPosition, GameObject );
	}

	/// <summary>
	/// The spread cone people fire in (human_weapons_get_spread RM 0xA83670): NPC_Spread_Min and _Max, the least widened by its own speed (speed / 5.75
	/// × Spread_Multiplier_Run) and the target's (1 + speed / 8, at most twice), narrower crouched. In radians.
	/// </summary>
	(float Least, float Most) Spread()
	{
		if ( _held?.Data is not { } data ) return (0, 0);
		float least = data.Values.Number( "npc_spread_min" ), most = MathF.Max( least, data.Values.Number( "npc_spread_max", least ) );
		float moving = Moving ? _speed / 5.75f * data.Values.Number( "spread_multiplier_run", 1 ) : 0;
		float f = 1 + Math.Clamp( (Target is { } t ? Combat.VelocityOf( t ).Length / M : 0) * 0.125f, 0, 1 );
		least = MathF.Min( most, MathF.Max( least, least * f + moving ) );
		return (MathX.DegreeToRadian( least ), MathX.DegreeToRadian( most ));
	}

	/// <summary>
	/// Firing at the target (ai_combat_fire_at_target RM 0x693F20, ai_combat_fire_burst RM 0x5E2E50): not while it pauses between bursts, nor when its gun
	/// isn't on the target (12°, 18° running: aiming_at RM 0x680EE0); it waits 200-400 ms when its nearest ally within 15 m has just begun a burst. A
	/// burst's size and the pause after it come from the weapon's NPC_Firing_Pattern at the range share (distance / Range_Max, by the alert modifier on
	/// green and yellow, at least the ammo minimum), the size times the difficulty's ENEMY_BURST_SIZE but never past the pattern's most; its rounds
	/// are NPC_Refire_Delay apart (Default_Refire_Delay without one).
	/// </summary>
	void FireAt( WorldThing target, bool moving )
	{
		if ( _held?.Data is not { IsFirearm: true } data || _reloading || _magazine <= 0 || CombatTables.Now is not { } tables ) { EndBurst(); return; }
		if ( Time.Now < _pauseUntil ) return;
		var to = (Combat.HeadOf( target ) - Combat.EyeOf( Thing )).WithZ( 0 );
		var facing = Facing();
		var flat = Vec2.Normalize( new Vec2( -to.y, to.x ) + new Vec2( 1e-6f, 0 ) );
		float off = MathF.Acos( Math.Clamp( Vec2.Dot( facing, flat ), -1, 1 ) );
		// Stepped out the lean or pop up aims the gun round its cover (ours: no facing test then)
		if ( InCover != CoverStep.Out && off > MathX.DegreeToRadian( _running && _speed > 0.5f ? 18 : 12 ) )
		{
			if ( _bursting ) EndBurst();
			return;
		}
		var pattern = tables.Patterns.GetValueOrDefault( data.Values.Text( "npc_firing_pattern" ) ?? "Other" ) ?? tables.Patterns.GetValueOrDefault( "Other" );
		float dist = WorldPosition.Distance( target.WorldPosition ) / M;
		float r = dist / MathF.Max( 1, data.Values.Number( "range_max", 35 ) );
		var (mult, adj) = Combat.Alert <= 1 && pattern is not null ? pattern.Alert : (1f, 0f);
		// Covering someone, its bursts and pauses go by Covering_Fire_Modifier as well (get_effective_range_percent RM 0x6576C8)
		if ( Providing && pattern is not null ) (mult, adj) = (mult * pattern.Covering.Multiplier, adj + pattern.Covering.Adjustment);
		r = r * mult + adj;
		if ( pattern is not null ) r = MathF.Max( r, CombatTables.AmmoMinimum( pattern, MagazineShare ) );
		var point = pattern is not null ? CombatTables.At( pattern, r ) : new CombatTables.Point( 0, 1, 1, 1, 1 );
		if ( !_bursting )
		{
			// Waiting on a near ally's burst (CLOSEST_ALLY within 15 m, firing, 3 rounds or fewer)
			if ( _closestAlly is { _bursting: true } ally && ally._burstFired <= 3 && ally.WorldPosition.Distance( WorldPosition ) < 15 * M )
			{
				_pauseUntil = Time.Now + Game.Random.Float( 0.2f, 0.4f );
				return;
			}
			float times = PeopleTables.Now?.Hard( BurstSize ) ?? 1;
			float least = MathF.Max( 1, point.MinBurst * times ), most = MathF.Max( 1, point.MaxBurst * times );
			_burstSize = Math.Max( 1, (int)MathF.Round( Game.Random.Float( least, most ) ) );
			_burstFired = 0;
			_bursting = true;
		}
		if ( _burstFired >= _burstSize || _burstFired >= (int)MathF.Ceiling( point.MaxBurst ) )
		{
			EndBurst();
			_pauseUntil = Time.Now + Game.Random.Float( point.MinPause, point.MaxPause );
			return;
		}
		if ( Time.Now < _refireAt ) return;
		float refire = data.Values.Number( "npc_refire_delay", data.Values.Number( "default_refire_delay", 250 ) ) / 1000;
		_refireAt = Time.Now + refire;
		_burstFired++;
		Shoot( data, target, moving );
	}

	/// <summary>difficulty.xtbl's ENEMY_WEAPON_SPREAD, ENEMY_AIM_DRIFT, ENEMY_BURST_SIZE.</summary>
	const int WeaponSpread = 2, AimDrift = 3, BurstSize = 4;

	void EndBurst()
	{
		_bursting = false;
		if ( _fireLoop is { } loop ) _ = StopLoop( loop );
		_fireLoop = null;
	}

	static async Task StopLoop( Task<GuerrillaLoop> loop )
	{
		if ( await loop is { } playing ) playing.Stop();
	}

	/// <summary>
	/// One round (weapon::fire RM 0xBEB270): from the muzzle at the target's head turned by the aim error, then within the spread cone (a random angle out
	/// to the spread now), which grows by (most - least) / To_Spread_Max each round; struck as the player's shots strike. Its muzzle flash, tracer and
	/// NPC_Fire_Sound, and everyone within Sound_Radius hears it.
	/// </summary>
	void Shoot( WeaponData data, WorldThing target, bool moving )
	{
		_magazine--;
		_firedAt = Time.Now;
		var eye = Combat.EyeOf( Thing );
		var from = _held is not null && _held.Tag( "muzzle_flash", out var muzzle ) ? muzzle.Position : eye;
		var aim = Combat.HeadOf( target );
		var way = (aim - from).Normal;
		// The aim error (calculate_drift_params RM 0xA0F6C0): across by the wander's side, up and down mostly down, at most MaxVertMeters at the target
		float a = MathX.DegreeToRadian( _drift );
		var profile = DriftProfile();
		float dist = MathF.Max( 0.1f, (aim - from).Length / M );
		float v = MathF.Atan2( profile?.MaxVertMeters ?? 1.5f, dist );
		float upMost = MathF.Min( (profile?.PosVertScale ?? 0.2f) * a, v ), downMost = MathF.Max( -(profile?.NegVertScale ?? 1.2f) * a, -v );
		float heading = _wander.X * a, pitch = -MathX.Lerp( downMost, upMost, _wander.Y );
		var aimed = Rotation.LookAt( way ) * Rotation.FromYaw( MathX.RadianToDegree( heading ) ) * Rotation.FromPitch( MathX.RadianToDegree( pitch ) );
		// The cone, the radius uniform so rounds bunch at its middle
		var (least, most) = Spread();
		if ( _spreadNow < least ) _spreadNow = least;
		float cone = Game.Random.Float( 0, _spreadNow );
		var shot = (aimed * Rotation.FromRoll( Game.Random.Float( 0, 360 ) ) * Rotation.FromYaw( MathX.RadianToDegree( cone ) )).Forward;
		_spreadNow = MathF.Min( most, _spreadNow + (most - least) / MathF.Max( 1, data.Values.Number( "to_spread_max", 1 ) ) );
		if ( Regard( Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault()?.Thing ?? Thing ) == Disposition.Hostile )
			_spreadNow = Math.Clamp( _spreadNow * (PeopleTables.Now?.Hard( WeaponSpread ) ?? 1), least, most );

		var mixer = _mixed?.Mixer;
		mixer?.Do( InCover == CoverStep.Out ? CoverShot() : moving ? (_running ? "run fire" : "walk fire") : "stand fire", 0, true );
		_held?.Fire();
		var effects = Scene.GetSystem<EffectSystem>();
		if ( data.Values.Text( "visuals/muzzle_flash" ) is { Length: > 0 } flash ) effects?.Run( flash, new Transform( from, Rotation.LookAt( shot ) ) );
		string cue = NpcFireSound( data );
		if ( cue is not null )
		{
			if ( data.Trigger == "automatic" ) _fireLoop ??= GuerrillaLoop.StartWith( cue, from, GameObject );
			else _ = GuerrillaSounds.Play( cue, from, GameObject );
		}
		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		var hit = Scene.Trace.Ray( from, from + shot * 250 * M ).IgnoreGameObjectHierarchy( GameObject ).UseHitboxes().Run();
		if ( Scene.GetSystem<Combat>()?.PlayerAlong( from, shot, hit.Hit ? hit.Distance : 250 * M, out float along ) is { } player )
		{
			var place = from + shot * along;
			var struck = new WeaponHit( data, null, place, -shot, shot, player.GameObject, null, From: from, By: GameObject );
			if ( world is not null ) WorldDamage.Shot( world, struck );
			_endAt = place;
		}
		else if ( hit.Hit )
		{
			var struck = new WeaponHit( data, null, hit.HitPosition, hit.Normal, shot, hit.GameObject, hit.Shape, From: from, By: GameObject );
			Scene.GetSystem<HitEffects>()?.Shot( struck, HitEffects.Struck( world, hit ) );
			if ( world is not null ) WorldDamage.Shot( world, struck );
			_endAt = hit.HitPosition;
		}
		else _endAt = from + shot * 250 * M;
		int every = (int)data.Values.Number( "visuals/tracer_frequency", 1 );
		if ( every > 0 && _shots++ % every == 0 && !data.Flag( "auto-aim curved trail" ) )
			effects?.Fly( data.Values.Text( "visuals/tracer_effect" ) is { Length: > 0 } own ? own : "wep_bullet_tracer_a", from, _endAt );
		Scene.GetSystem<Combat>()?.Heard( Combat.Sound.Gunfire, from, Thing, data.Values.Number( "sounds/sound_radius", 50 ), weapon: data );
	}

	int _shots;
	Vector3 _endAt;

	/// <summary>One of the weapon's NPC_Fire_Sounds at random, else its Fire_Sound.</summary>
	static string NpcFireSound( WeaponData data )
	{
		var row = data.Values;
		var first = row.Text( "sounds/npc_fire_sounds/npc_fire_sound" );
		return first ?? data.FireSound;
	}

	// The aim error (npc::weapon_drift_process RM 0xAB82B0): its size in degrees, and the wander's place between its sides
	float _drift, _changeAt, _changeFor = 1;
	Vec2 _wander, _wanderFrom = new( -1, 0 ), _wanderTo = new( 1, 0 );

	CombatTables.Drift DriftProfile() => _held?.Data is { } data && CombatTables.Now is { } t
		? t.Drifts.GetValueOrDefault( data.Values.Text( "npc_aim_drift" ) ?? "Default" ) ?? t.Drifts.GetValueOrDefault( "Default" ) : null;

	/// <summary>
	/// The aim error each frame, while it has a target: it wanders from side to side every DirectionChange (2-4 s), up and down at random; its size goes
	/// toward MinDegrees, plus Player for the player, plus Acquire.Penalty falling away over Acquire.Time after a new target, plus MySpeed and
	/// TargetSpeed times their speeds, at most MaxDegrees, times the character's AimErrorPct, times Kneeling crouched; at GrowRate up and DecayRate
	/// down (degrees a second), the step times the difficulty's ENEMY_AIM_DRIFT.
	/// </summary>
	void Drift( float delta )
	{
		if ( Target is not { } target || DriftProfile() is not { } p ) return;
		if ( Time.Now >= _changeAt )
		{
			_wanderFrom = _wanderTo;
			_wanderTo = new Vec2( -_wanderTo.X, Game.Random.Float( 0, 1 ) );
			_changeFor = Game.Random.Float( p.ChangeMin, p.ChangeMax ) / 1000;
			_changeAt = Time.Now + _changeFor;
		}
		float left = Math.Clamp( (_changeAt - Time.Now) / _changeFor, 0, 1 );
		_wander = _wanderFrom * left + _wanderTo * (1 - left);
		float desired = p.MinDegrees;
		if ( target.Kind == ThingKind.Player ) desired += p.Player;
		float acquire = p.AcquireTime > 0 ? Math.Clamp( 1 - (Time.Now - _acquiredAt) / (p.AcquireTime / 1000), 0, 1 ) : 0;
		desired += acquire * p.AcquirePenalty;
		desired += p.MySpeed * _speed + p.TargetSpeed * Combat.VelocityOf( target ).Length / M;
		desired = Math.Clamp( desired, 0, p.MaxDegrees );
		desired *= (CombatTables.Now?.AimError.GetValueOrDefault( Character ?? "", 100 ) ?? 100) / 100;
		float step = (desired - _drift) * (PeopleTables.Now?.Hard( AimDrift ) ?? 1);
		_drift += Math.Clamp( step, -p.DecayRate * delta, p.GrowRate * delta );
	}
}
