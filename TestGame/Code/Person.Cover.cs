using System.Threading.Tasks;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// A person in cover, as Guerrilla's cover actions take one there and keep it (cover-research-npc.md §4-5): go to cover (cost 100, running and firing
/// on the way: go_to_cover RM 0x694C50), slide in (20: transition_to_cover RM 0x657C50, its INTO action taking it onto the node, facing away from the
/// threat side), step out (20, 300 ms: cover_step_out RM 0x658260) to lean or pop up and fire (attack from cover 100: attack_cover RM 0x6948A0), step
/// back in (20, 300 ms: cover_step_in RM 0x6580B0) to reload or dodge, and switch sides (cover_switch_stance RM 0x657F80). It leaves by abandoning
/// the node: leave_cover's side step (RM 0x676E00) is in no plan, nothing wanting what it gives. One person to a node (reserve RM 0xA9D190, abandon
/// RM 0xA9D060).
/// </summary>
public sealed partial class Person
{
	/// <summary>Where it is with its node: going there, sliding in, stepped in, stepped out; or at it in the open (attack_defensive_cover).</summary>
	public enum CoverStep { None, Going, Into, In, Out, Open }

	/// <summary>
	/// What it does at its node: attack from cover (attack_cover); aim at a place, not firing (cover_last_location); stay stepped in (dodge_cover);
	/// reload stepped in (reload_cover); step out and look, not firing (combat_support_cover); go there and step out, then fight from it a while
	/// (advance_using_cover); fight in the open beside it (attack_defensive_cover).
	/// </summary>
	enum CoverUse { Attack, Aim, Dodge, Reload, Support, Advance, Open }

	public Cover.Node CoverNode { get; private set; }
	public CoverStep InCover { get; private set; }
	public WeaponData HeldData => _held?.Data;
	Cover.Stance _stance = Cover.Stance.None;
	bool _popup;
	float _coverUntil;
	Vector3 _slideFrom;
	Rotation _slideTurn;
	float _slideFor;
	/// <summary>When it last stopped using a node (not_using_cover_timer).</summary>
	float _leftCoverAt = -999;
	/// <summary>Whether its node is fought from in the open (attack_defensive_cover's), and whether advancing to it is done.</summary>
	bool _openNode, _advanced;

	/// <summary>Reserve a node (abandoning any other first).</summary>
	void Reserve( Cover.Node node )
	{
		if ( CoverNode == node ) return;
		AbandonCover();
		CoverNode = node;
		node.Holder = this;
		InCover = CoverStep.Going;
	}

	/// <summary>Out of cover (abandon RM 0xA9D060): the node free again, standing as before.</summary>
	public void AbandonCover()
	{
		if ( CoverNode is { } node && node.Holder == this ) node.Holder = null;
		if ( CoverNode is not null ) _leftCoverAt = Time.Now;
		EndCoveringRequest();
		CoverNode = null;
		InCover = CoverStep.None;
		_stance = Cover.Stance.None;
		_openNode = _advanced = false;
	}

	bool Crouched => _stance is Cover.Stance.CrouchLeft or Cover.Stance.CrouchRight;
	bool RightSide => _stance is Cover.Stance.StandRight or Cover.Stance.CrouchRight;
	string CoverName => $"cover {(Crouched ? "crouch" : "stand")} {(RightSide ? "right" : "left")}";

	/// <summary>
	/// The node to fight from (cover_get_cost_common RM 0x6C2170): the one it holds while it still gives cover against the threat (offensive, or defensive
	/// only for defensive use; the line of fire looked at only before it is in), else the search's, within 20 m for attacking and 15 for dodging and
	/// reloading. Never for Marauders (go_to_cover's -1) nor against civilians. Against a place where the threat is believed to be, 1.9 m over it.
	/// </summary>
	Cover.Node CoverFor( WorldThing threat, bool defensive, Vector3? place = null )
	{
		if ( Team == "marauder" || Combat.TeamOf( threat ) == "civilian" || Scene.GetSystem<Cover>() is not { } cover ) return null;
		var aim = AimOf( threat, place );
		if ( CoverNode is { } held )
		{
			var gives = cover.Check( held, aim, this, false, InCover is CoverStep.None or CoverStep.Going, !defensive );
			if ( gives == Cover.Gives.Offensive || gives == Cover.Gives.DefensiveOnly && defensive ) return held;
		}
		// Giving covering fire it may not go to cover (go_to_cover's -1, RM 0x657BF1)
		if ( Providing ) return null;
		return cover.Search( this, threat, defensive ? 15 : 20, false, CoverNode, place );
	}

	/// <summary>
	/// A node to advance to (advance_using_cover's get_cost RM 0x677B90): not for Marauders; standing on the mesh, with a weapon, the target 20 to 75 m
	/// off. In cover it looks for the next; going to one that is ahead and still offensive it keeps it; else a node in the box toward the target, an
	/// offensive one before the one it holds if that is defensive only.
	/// </summary>
	Cover.Node AdvanceCover( WorldThing target )
	{
		if ( Team == "marauder" || _held is null || Scene.GetSystem<Cover>() is not { } cover || Scene.GetSystem<Navigation>() is not { } nav ) return null;
		var me = Navigation.FromWorld( WorldPosition );
		if ( nav.CellFrom( Asker.Hint, me, Navigation.Traversal.Enabled, false, out _ ) < 0 ) return null;
		float d = WorldPosition.Distance( target.WorldPosition ) / M;
		if ( d < 20 || d > 75 ) return null;
		var aim = AimOf( target, null );
		Cover.Node keep = null;
		if ( CoverNode is { } held && InCover is CoverStep.None or CoverStep.Going or CoverStep.Open )
		{
			var ahead = Vec3.Dot( held.Pos - me, Navigation.FromWorld( target.WorldPosition ) - me ) > 0;
			var gives = ahead ? cover.Check( held, aim, this, false, true, false ) : Cover.Gives.None;
			if ( gives == Cover.Gives.Offensive ) return held;
			if ( gives == Cover.Gives.DefensiveOnly ) keep = held;
		}
		var (node, defensiveOnly) = cover.ForAdvance( this, target, aim );
		return defensiveOnly && keep is not null ? keep : node;
	}

	/// <summary>
	/// A node to fight beside in the open (find_attack_defensive_cover_node RM 0x676800): one that doesn't shield from the target but from another enemy
	/// it has met, been shot at or hurt by (at most the 3 nearest; none, no node): the one it holds, else the nearest free within 1.5 m that isn't more
	/// than 0.7 m nearer the target than it is (evaluate_attack_defensive_cover_node RM 0x61FCF0). Ours: met is in sight now or hurt by in the last 1.5 s.
	/// </summary>
	Cover.Node DefensiveNode( WorldThing target )
	{
		if ( Scene.GetSystem<Cover>() is not { } cover ) return null;
		var others = _beliefs.Values
			.Where( x => x.Who != target && x.Who.IsValid() && !x.Who.Dead && x.Who.Kind is ThingKind.Player or ThingKind.Person && Regard( x.Who ) == Disposition.Hostile
				&& (x.FirstContact || Time.Now - x.DamageAt < 1.5f) )
			.OrderBy( x => x.Who.WorldPosition.DistanceSquared( WorldPosition ) ).Take( 3 ).Select( x => Navigation.FromWorld( x.Who.WorldPosition ) ).ToList();
		if ( others.Count == 0 ) return null;
		var t = Navigation.FromWorld( target.WorldPosition );
		bool Fits( Cover.Node node ) => cover.Check( node, t, this, false, false, false ) == Cover.Gives.None && !cover.Occupied( node, this )
			&& others.Any( o => cover.Check( node, o, this, false, false, false ) != Cover.Gives.None );
		if ( CoverNode is { } held && Fits( held ) ) return held;
		var me = Navigation.FromWorld( WorldPosition );
		float d = Vec3.Distance( me, t );
		return cover.Nodes.Where( n => Vec3.DistanceSquared( n.Pos, me ) <= 2.25f && Vec3.Distance( n.Pos, t ) >= d - 0.7f )
			.OrderBy( n => Vec3.DistanceSquared( n.Pos, me ) ).Take( 10 ).FirstOrDefault( Fits );
	}

	/// <summary>
	/// Support from cover (combat_support_cover RM 0x6BC990): only at the node it is in, while that still shields from the target (its search for another
	/// could never be done, go_to_cover being barred from support).
	/// </summary>
	Cover.Node SupportNode( WorldThing target )
	{
		if ( CoverNode is not { } held || InCover is not (CoverStep.In or CoverStep.Out) || Scene.GetSystem<Cover>() is not { } cover ) return null;
		_beliefs.TryGetValue( target, out var belief );
		var aim = belief is { HasPosition: true } ? Navigation.FromWorld( belief.Position ) + new Vec3( 0, 1.6f, 0 ) : AimOf( target, null );
		return cover.Check( held, aim, this, false, false, false ) != Cover.Gives.None ? held : null;
	}

	/// <summary>What it aims at in cover, in Guerrilla's axes: the threat's head, or 1.9 m over the place it is believed at.</summary>
	static Vec3 AimOf( WorldThing threat, Vector3? place ) =>
		place is { } at ? Navigation.FromWorld( at ) + new Vec3( 0, 1.9f, 0 ) : Navigation.FromWorld( Combat.HeadOf( threat ) );

	/// <summary>
	/// The cover chain, each frame, while its goal is fought from a node: there, in, and out to fire when it attacks; out and aiming, not firing, at a
	/// place it believes the target at; in to reload or dodge; out and looking in support; there and out, then a while fighting from it, advancing;
	/// there and fighting in the open beside a node that shields from another enemy.
	/// </summary>
	void InCoverDo( WorldThing target, CoverUse use, Vector3? place = null )
	{
		var node = CoverNode;
		if ( node is null ) return;
		var at = Navigation.World( node.Pos );
		var aim = AimOf( target, place );
		switch ( InCover )
		{
			case CoverStep.Going:
				{
					// Arrived within 0.8 m; on the way it runs, and fires at what it sees unless advancing (go_to_cover.do_action RM 0x694DA0) or covered
					if ( WorldPosition.WithZ( 0 ).Distance( at.WithZ( 0 ) ) <= 0.8f * M )
					{
						Stop();
						EndCoveringRequest();
						if ( use == CoverUse.Open ) StartOpen( node );
						else StartInto( node, aim );
						break;
					}
					if ( !Going || Navigation.World( Goal ).Distance( at ) > 0.3f * M ) GoTo( at, true );
					if ( !Going && LastResult != PathResult.Success )
					{
						// Unreachable: off 20 s (go_to_cover's cover_generate_path_to_node failure)
						Cover.Disable( node, Cover.Off.Unreachable, 20 );
						AbandonCover();
						_replan = true;
						break;
					}
					KeepCoveringRequest();
					if ( use != CoverUse.Advance && !Receiving && _beliefs.TryGetValue( target, out var b ) && b.InSight ) FireAt( target, true );
					break;
				}
			case CoverStep.Into:
				{
					float t = _slideFor > 0 ? Math.Clamp( 1 - (_coverUntil - Time.Now) / _slideFor, 0, 1 ) : 1;
					WorldPosition = Vector3.Lerp( _slideFrom, at, t );
					WorldRotation = Rotation.Slerp( WorldRotation, _slideTurn, t );
					if ( Time.Now >= _coverUntil ) InCover = CoverStep.In;
					break;
				}
			case CoverStep.In:
				FaceAlong( -node.Forward );
				if ( use == CoverUse.Reload )
				{
					if ( !_reloading && _magazine < (_held?.Data.Magazine ?? 0) ) StartCoverReload();
					break;
				}
				if ( Time.Now < _coverUntil || use == CoverUse.Dodge ) break;
				// Advancing to a node it can't fire from is done once in (no step out in its plan)
				if ( use == CoverUse.Advance && node.DefenseOnly ) { Advanced(); break; }
				if ( use is CoverUse.Attack or CoverUse.Aim or CoverUse.Advance || use == CoverUse.Support && !node.DefenseOnly ) StepOut( node, aim );
				break;
			case CoverStep.Out:
				FaceAlong( _popup ? node.Forward : RightSide ? node.Right : -node.Right );
				if ( Time.Now < _coverUntil ) break;
				if ( use is CoverUse.Dodge or CoverUse.Reload ) { StepIn(); break; }
				if ( use == CoverUse.Advance ) { Advanced(); break; }
				if ( use == CoverUse.Support ) break;
				// attack_cover and cover_last_location: the node must stay offensive against it (the range looked at, not the line of fire), else replan
				if ( Scene.GetSystem<Cover>()?.Check( node, aim, this, false, false, true ) != Cover.Gives.Offensive )
				{
					StepIn();
					_replan = true;
					break;
				}
				if ( place is null ) FireAt( target, false );
				break;
			case CoverStep.Open:
				// attack_defensive_cover (RM 0x694AA0): aimed fire as in the open, the node not looked at again; reload_defensive_cover reloads there
				Face( target.WorldPosition );
				if ( use == CoverUse.Reload ) StartReload();
				else FireAt( target, false );
				break;
		}
	}

	/// <summary>advance_using_cover.do_action (RM 0x5E6140): there, it fights from the node 3-5 s before advancing again (combat_maneuver_timestamp).</summary>
	void Advanced()
	{
		if ( _advanced ) return;
		_advanced = true;
		_maneuverUntil = Time.Now + Game.Random.Float( 3, 5 );
		_replan = true;
	}

	/// <summary>At a node to fight beside in the open (attack_defensive_cover.enter RM 0x694A10): stopped, out of the cover state, crouched by the node.</summary>
	void StartOpen( Cover.Node node )
	{
		_stance = node.Crouch ? Cover.Stance.CrouchRight : Cover.Stance.StandRight;
		InCover = CoverStep.Open;
	}

	// Covering fire (cover-research-npc-3.md §2): the one going to cover and the one covering it, linked 3 s at a time
	Person _coveredBy, _covering;
	float _coveredUntil, _coveringUntil;

	/// <summary>Whether it gives someone covering fire, and whether someone gives it covering fire.</summary>
	bool Providing => _covering.IsValid() && _covering.Thing is { Dead: false } && Time.Now < _coveringUntil;
	bool Receiving => _coveredBy.IsValid() && _coveredBy.Thing is { Dead: false } && Time.Now < _coveredUntil;

	/// <summary>
	/// Going to cover to fight, it asks for covering fire (go_to_cover.enter RM 0x676B80, ai_combat_should_request_covering_fire RM 0x61E0E0): the node at
	/// least 5 m off, the threat facing it, it or the node within the threat's max_engagement_distance; of the people within 15 m who may give it, the
	/// nearest (ai_combat_find_someone_to_cover_me RM 0x657770). Its request is heard ("cover me"), and answered.
	/// </summary>
	void RequestCoveringFire( WorldThing threat )
	{
		if ( CoverNode is not { } node || Receiving || Providing ) return;
		var at = Navigation.World( node.Pos );
		if ( WorldPosition.Distance( at ) < 5 * M ) return;
		if ( Vector3.Dot( threat.WorldRotation.Forward, WorldPosition - threat.WorldPosition ) < 0 ) return;
		var theirs = threat.GetComponent<Person>()?.HeldData ?? threat.GetComponent<PlayerWeapons>()?.Current?.Data;
		float reach = (theirs?.Values.Number( "max_engagement_distance", 20 ) ?? 20) * M;
		if ( WorldPosition.Distance( threat.WorldPosition ) > reach && at.Distance( threat.WorldPosition ) > reach ) return;
		var helper = Scene.GetAllComponents<Person>().Where( p => p != this && p.WorldPosition.Distance( WorldPosition ) <= 15 * M && p.MayCover( this ) )
			.MinBy( p => p.WorldPosition.DistanceSquared( WorldPosition ) );
		if ( helper is null ) return;
		_coveredBy = helper;
		_coveredUntil = Time.Now + 3;
		helper._covering = this;
		helper._coveringUntil = Time.Now + 3;
		// request_covering_fire RM 0x674420: its magazine full, and it replans
		if ( helper._held?.Data is { } data ) helper._magazine = Math.Max( helper._magazine, data.Magazine );
		helper._replan = true;
		_ = AskCover( helper );
	}

	/// <summary>"Cover me" (VOICE_LINE_COMBAT_REQUEST_COVER_ME), and the helper's yes only if it was heard.</summary>
	async Task AskCover( Person helper )
	{
		var asked = await GuerrillaSounds.Say( Persona, "com_req_cover_fire", WorldPosition + Vector3.Up * 1.6f * M, GameObject );
		if ( asked is not null && helper.IsValid() && helper.Thing is { Dead: false } )
			_ = GuerrillaSounds.Say( helper.Persona, "com_req_cover_fire_res_pos", helper.WorldPosition + Vector3.Up * 1.6f * M, helper.GameObject );
	}

	/// <summary>
	/// Whether it may cover someone (can_provide_covering_fire RM 0x64EDD0): allied, on foot, a loaded gun, neither covering nor covered, not limp, after
	/// the same target, and in cover or in sight of that target.
	/// </summary>
	bool MayCover( Person asker )
	{
		if ( Thing is not { Dead: false } || GetComponent<BodyRagdoll>() is { Limp: true } || Combat.Between( Team, asker.Team ) != Disposition.Allied ) return false;
		if ( _held?.Data is not { IsFirearm: true } || _magazine <= 0 || _reloading || Providing || Receiving ) return false;
		if ( Target is null || Target != asker.Target ) return false;
		return InCover is CoverStep.In or CoverStep.Out || _beliefs.TryGetValue( Target, out var b ) && b.FirstContact;
	}

	/// <summary>Renewed each frame it goes (request_covering_fire(null) from go_to_cover.do_action).</summary>
	void KeepCoveringRequest()
	{
		if ( !Receiving ) return;
		_coveredUntil = Time.Now + 3;
		_coveredBy._coveringUntil = Time.Now + 3;
	}

	/// <summary>Ended when it stops going (end_covering_fire_request RM 0x60B730).</summary>
	void EndCoveringRequest()
	{
		if ( _coveredBy.IsValid() && _coveredBy._covering == this ) _coveredBy._coveringUntil = 0;
		_coveredBy = null;
		_coveredUntil = 0;
	}

	/// <summary>
	/// Sliding in (transition_to_cover RM 0x657C50): the stance picked against the threat; its INTO action (human_combat_cover_get_transition_action RM
	/// 0xA09DE0: "into" when it faces along the 45° diagonal toward its side, else "into side") brings it onto the node facing away from the threat side.
	/// </summary>
	void StartInto( Cover.Node node, Vec3 aim )
	{
		_stance = Cover.PickStance( node, aim );
		_popup = Cover.PickFiring( node, aim, _stance );
		var diagonal = Vec3.Normalize( node.Forward + node.Right * (RightSide ? 1 : -1) );
		var facing = Facing();
		bool along = facing.X * diagonal.X + facing.Y * diagonal.Z >= 0;
		float length = _mixed?.Mixer?.Act( $"{CoverName} into{(along ? "" : " side")}" ) ?? 0;
		_slideFor = MathF.Max( 0.3f, length );
		_coverUntil = Time.Now + _slideFor;
		_slideFrom = WorldPosition;
		_slideTurn = Rotation.FromYaw( YawOf( -node.Forward ) );
		InCover = CoverStep.Into;
	}

	/// <summary>Out to fire, 300 ms (cover_step_out): leaning, or popping up over a crouch node.</summary>
	void StepOut( Cover.Node node, Vec3 aim )
	{
		_popup = Cover.PickFiring( node, aim, _stance );
		if ( !Crouched ) _mixed?.Mixer?.Act( $"{CoverName} stepout" );
		_coverUntil = Time.Now + 0.3f;
		InCover = CoverStep.Out;
	}

	/// <summary>Back in, 300 ms (cover_step_in).</summary>
	void StepIn()
	{
		EndBurst();
		_coverUntil = Time.Now + 0.3f;
		InCover = CoverStep.In;
	}

	/// <summary>A reload stepped in (reload_cover RM 0x5E3C20): its cover reload action.</summary>
	void StartCoverReload()
	{
		if ( _reloading || _held?.Data is not { } data ) return;
		EndBurst();
		_reloading = true;
		_emptyAt = -1;
		float length = _mixed?.Mixer?.Act( $"cover {(Crouched ? "crouch" : "stand")} reload {(RightSide ? "right" : "left")}" ) ?? 0;
		_reloadUntil = Time.Now + (length > 0 ? length : 1);
		if ( data.Values.Text( "sounds/reload_sound" ) is { Length: > 0 } sound ) _ = GuerrillaSounds.Play( sound, WorldPosition, GameObject );
	}

	/// <summary>
	/// Its side changed when the threat crosses over (adjust_cover_stance_goal 2800, cover_switch_stance): stepped in, its transition across played. Whether
	/// it changed.
	/// </summary>
	bool SwitchSides( Vec3 aim )
	{
		if ( CoverNode is not { } node || InCover is not (CoverStep.In or CoverStep.Out) ) return false;
		var now = Cover.NewStance( node, aim, _stance, _popup && InCover == CoverStep.Out );
		if ( now == _stance ) return false;
		if ( InCover == CoverStep.Out ) StepIn();
		if ( !Crouched ) _mixed?.Mixer?.Act( $"cover stand transition {(RightSide ? "right left" : "left right")}" );
		_stance = now;
		return true;
	}

	/// <summary>A hit while stepped in at a node (RM 0x6B92DC): the cover failed; the fifth turns it off 10 s, and it replans.</summary>
	void CoverHit()
	{
		if ( CoverNode is { } node && InCover == CoverStep.In && Cover.Hit( node ) ) _replan = true;
	}

	/// <summary>
	/// Its eye or head in cover, which Guerrilla takes from its bones (human_get_head_pos RM 0xA7CE60), so the lean carries it round the cover. Ours, without
	/// bones: stepped out, at the firing position its lean or pop up gives (get_approximate_firing_position); stepped in at a crouch node, at the
	/// crouched height. Null when not in cover.
	/// </summary>
	public Vector3? CoverEye( float standing, float crouched )
	{
		if ( CoverNode is not { } node || InCover is CoverStep.None or CoverStep.Going ) return null;
		if ( InCover == CoverStep.Out )
		{
			var at = node.Pos + new Vec3( 0, _popup ? 1.32f : Crouched ? 0.9f : 1.2f, 0 ) + (_popup ? Vec3.Zero : node.Right * (RightSide ? 0.7f : -0.7f));
			return Navigation.World( at );
		}
		return WorldPosition + Vector3.Up * (Crouched ? crouched : standing) * M;
	}

	void FaceAlong( Vec3 way )
	{
		var flat = new Vec2( way.X, way.Z );
		if ( flat.LengthSquared() > 1e-6f ) _steer = Vec2.Normalize( flat );
	}

	/// <summary>An s&amp;box yaw for a way in Guerrilla's axes.</summary>
	static float YawOf( Vec3 way ) => GeoMod.Units.Direction( way ).WithZ( 0 ).EulerAngles.yaw;

	/// <summary>The state it plays in cover: stepped in "cover stand right"; leaning "... leaning idle"; popped up "cover crouch right leanup idle".</summary>
	string CoverState() => InCover switch
	{
		CoverStep.In or CoverStep.Into => CoverName,
		CoverStep.Out when _popup => $"cover crouch {(RightSide ? "right" : "left")} leanup idle",
		CoverStep.Out => $"{CoverName} leaning idle",
		// Beside a crouch node in the open (human_set_stance CROUCH), ready where the set has it
		CoverStep.Open when Crouched => _mixed?.Mixer?.Has( "crouch ready" ) == true ? "crouch ready" : "crouch",
		_ => null,
	};

	/// <summary>Its shot's action in cover: "... lean shoot", or "cover crouch right leanup shoot" popped up.</summary>
	string CoverShot() => _popup ? $"cover crouch {(RightSide ? "right" : "left")} leanup shoot" : $"{CoverName} lean shoot";
}
