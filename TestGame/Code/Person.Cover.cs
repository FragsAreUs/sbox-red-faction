using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// A person in cover, as Guerrilla's cover actions take one there and keep it (cover-research-npc.md §4-5): go to cover (cost 100, running and firing
/// on the way: go_to_cover RM 0x694C50), slide in (20: transition_to_cover RM 0x657C50, its INTO action taking it onto the node, facing away from the
/// threat side), step out (20, 300 ms: cover_step_out RM 0x658260) to lean or pop up and fire (attack from cover 100: attack_cover RM 0x6948A0), step
/// back in (20, 300 ms: cover_step_in RM 0x6580B0) to reload or dodge, switch sides (cover_switch_stance RM 0x657F80) and leave (leave_cover RM
/// 0x676E00). One person to a node (reserve RM 0xA9D190, abandon RM 0xA9D060).
/// </summary>
public sealed partial class Person
{
	public enum CoverStep { None, Going, Into, In, Out }

	public Cover.Node CoverNode { get; private set; }
	public CoverStep InCover { get; private set; }
	public WeaponData HeldData => _held?.Data;
	Cover.Stance _stance = Cover.Stance.None;
	bool _popup;
	float _coverUntil;
	Vector3 _slideFrom;
	Rotation _slideTurn;
	float _slideFor;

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
		CoverNode = null;
		InCover = CoverStep.None;
		_stance = Cover.Stance.None;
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
		return cover.Search( this, threat, defensive ? 15 : 20, false, CoverNode, place );
	}

	/// <summary>What it aims at in cover, in Guerrilla's axes: the threat's head, or 1.9 m over the place it is believed at.</summary>
	static Vec3 AimOf( WorldThing threat, Vector3? place ) =>
		place is { } at ? Navigation.FromWorld( at ) + new Vec3( 0, 1.9f, 0 ) : Navigation.FromWorld( Combat.HeadOf( threat ) );

	/// <summary>
	/// The cover chain, each frame, while its goal is fought from a node: there, in, and out to fire when it attacks; out and aiming, not firing, at a
	/// place it believes the target at.
	/// </summary>
	void InCoverDo( WorldThing target, bool attack, bool reload, Vector3? place = null )
	{
		var node = CoverNode;
		if ( node is null ) return;
		var at = Navigation.World( node.Pos );
		var aim = AimOf( target, place );
		switch ( InCover )
		{
			case CoverStep.Going:
				{
					// Arrived within 0.8 m; on the way it runs, and fires at what it sees
					if ( WorldPosition.WithZ( 0 ).Distance( at.WithZ( 0 ) ) <= 0.8f * M )
					{
						Stop();
						StartInto( node, aim );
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
					if ( _beliefs.TryGetValue( target, out var b ) && b.InSight ) FireAt( target, true );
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
				if ( reload )
				{
					if ( !_reloading && _magazine < (_held?.Data.Magazine ?? 0) ) StartCoverReload();
					break;
				}
				if ( attack && Time.Now >= _coverUntil ) StepOut( node, aim );
				break;
			case CoverStep.Out:
				FaceAlong( _popup ? node.Forward : RightSide ? node.Right : -node.Right );
				if ( Time.Now < _coverUntil ) break;
				if ( !attack || reload ) { StepIn(); break; }
				// attack_cover and cover_last_location: the node must stay offensive against it (the range looked at, not the line of fire), else replan
				if ( Scene.GetSystem<Cover>()?.Check( node, aim, this, false, false, true ) != Cover.Gives.Offensive )
				{
					StepIn();
					_replan = true;
					break;
				}
				if ( place is null ) FireAt( target, false );
				break;
		}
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
		_ => null,
	};

	/// <summary>Its shot's action in cover: "... lean shoot", or "cover crouch right leanup shoot" popped up.</summary>
	string CoverShot() => _popup ? $"cover crouch {(RightSide ? "right" : "left")} leanup shoot" : $"{CoverName} lean shoot";
}
