using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>A thing of the world with effects on it: a generator, a fire barrel, a lamp, a console.</summary>
public sealed class EffectHost
{
	/// <summary>An effect on it, and where that is from the thing's own place.</summary>
	public sealed class Slot
	{
		public EffectLists.On On;
		public Transform Local = global::Transform.Zero;
		public GuerrillaEffect Effect;
		/// <summary>The kiosk screen it shows.</summary>
		public string Screen;
		/// <summary>Whether it is there no more.</summary>
		public bool Dead;
	}

	const float M = 39.37f;
	/// <summary>How far something has gone when it counts as moved.</summary>
	const float Moved = 0.3f * M;

	/// <summary>What a fire barrel needs to be up by, and how many seconds it burns on once it isn't.</summary>
	const float Upright = 0.9f, BurnsOn = 3;

	/// <summary>Things whose effects end once they move.</summary>
	static readonly HashSet<string> s_endWhenMoved = new() { "ind_vent_wall01", "res_vent_wall_a", "res_vent_roof_a", "edf_antenna", "pa_speaker", "edf_portable_comm_a", "smokestack_a", "0102smokestack_a", "0105smokestack_a" };

	public string Zone { get; }
	public int Number { get; }
	public ZoneData.Thing Thing { get; }
	public List<Slot> Slots { get; } = new();
	/// <summary>Whether its named places are known by now.</summary>
	public bool Ready { get; private set; }
	public Transform Place { get; private set; }

	readonly EffectLists _lists;
	/// <summary>How much of it must be gone for it to count as destroyed.</summary>
	const float MostGone = 0.5f;

	public bool Destroyed { get; private set; }

	bool _moved;
	float _tipped;

	public EffectHost( EffectLists lists, string zone, int number, ZoneData.Thing thing, List<EffectLists.On> effects )
	{
		_lists = lists;
		Zone = zone;
		Number = number;
		Thing = thing;
		Place = thing.Place;
		foreach ( var on in effects ) Slots.Add( new Slot { On = on } );
		_ = FindPoints();
	}

	async Task FindPoints()
	{
		if ( Slots.Any( x => x.On.Point != "" ) )
		{
			var points = await EffectLists.PointsOf( Thing.Name );
			foreach ( var slot in Slots )
			{
				if ( slot.On.Point == "" ) continue;
				if ( points.TryGetValue( slot.On.Point, out var local ) ) slot.Local = local;
				// Without the place, one that hangs on that isn't there at all
				else if ( slot.On.IsPoint ) slot.Dead = true;
			}
		}
		Ready = true;
	}

	public Transform PlaceOf( Slot slot ) => Place.ToWorld( slot.Local );

	/// <summary>Starts an effect of its instead of the one that runs there; null for none.</summary>
	public void Run( Slot slot, string effect )
	{
		slot.Effect?.Stop();
		slot.Effect = !slot.Dead && effect is not null && _lists.Kinds.TryGetValue( effect, out var kind ) ? new GuerrillaEffect( kind, PlaceOf( slot ), true, seen: true ) : null;
	}

	/// <summary>Starts all that run from the start.</summary>
	public void Start( bool night )
	{
		for ( int n = 0; n < Slots.Count; n++ )
			if ( Starts( n ) && (!NightOnly( Slots[n] ) || night) ) Run( Slots[n], Slots[n].On.Effect );
	}

	/// <summary>Night came or went: those that run only at night start or stop.</summary>
	public void SetNight( bool night )
	{
		for ( int n = 0; n < Slots.Count; n++ )
		{
			var slot = Slots[n];
			if ( !NightOnly( slot ) || slot.Dead || !Starts( n ) ) continue;
			if ( !night ) Run( slot, null );
			else if ( slot.Effect is null ) Run( slot, slot.On.Effect );
		}
	}

	static bool NightOnly( Slot slot ) => (slot.On.Flags & EffectLists.PointFlags.NightOnly) != 0;

	/// <summary>Whether one runs from the start, night or not.</summary>
	bool Starts( int n )
	{
		if ( Slots[n].On.Effect == "" ) return false;
		// The second of these runs while someone is at it
		if ( Thing.Kind == "miss_comp_adv_a" && n == 1 ) return false;
		return Thing.Kind != "tank_fire01_a" || Place.Rotation.Up.z >= Upright;
	}

	/// <param name="where">Where it is now.</param>
	public void Update( Transform where, float delta )
	{
		Place = where;
		foreach ( var slot in Slots )
		{
			if ( slot.Effect is null ) continue;
			slot.Effect.Place = PlaceOf( slot );
			slot.Effect.Update();
		}
		if ( Thing.Prop is null ) return;

		if ( !_moved && where.Position.Distance( Thing.Place.Position ) > Moved )
		{
			_moved = true;
			bool all = s_endWhenMoved.Contains( Thing.Kind );
			foreach ( var slot in Slots.Where( x => all || (x.On.Flags & EffectLists.PointFlags.KillOnMove) != 0 ) )
			{
				slot.Dead = true;
				Run( slot, null );
			}
		}
		if ( Thing.Kind != "tank_fire01_a" ) return;
		_tipped = where.Rotation.Up.z < Upright ? _tipped + delta : 0;
		if ( _tipped < BurnsOn ) return;
		foreach ( var slot in Slots )
		{
			slot.Dead = true;
			Run( slot, null );
		}
	}

	/// <summary>
	/// What it stands on broke: what is at a piece that came off goes with it, the rest once most of it is gone. One at a named place
	/// (a kiosk's screen) goes too once the piece there came off, though it isn't destroyed by itself: a toppled kiosk is loose, not gone.
	/// </summary>
	public void Check( Structure structure, EffectSystem effects )
	{
		if ( structure is not { Touched: true } || structure.File.Pieces.Count == 0 ) return;
		Destroyed = structure.LostShare >= MostGone;
		foreach ( var slot in Slots )
		{
			if ( slot.Dead ) continue;
			bool dies = Destroyed;
			if ( slot.On.IsPoint ) dies = structure.PartOf( structure.PieceAt( slot.Local.Position ) ) != 0;
			else if ( slot.On.Point != "" ) dies |= structure.PartOf( structure.PieceAt( slot.Local.Position ) ) != 0;
			if ( !dies ) continue;
			slot.Dead = true;
			Run( slot, null );
			if ( slot.On.IsPoint ) _ = Die( slot, effects );
		}
	}

	/// <summary>What dies may first burn, and then end with an effect.</summary>
	async Task Die( Slot slot, EffectSystem effects )
	{
		var before = slot.On.Prefix != "" ? effects.Run( slot.On.Prefix, PlaceOf( slot ), goes: (slot.On.Flags & EffectLists.PointFlags.PrefixOnce) != 0 ) : null;
		if ( slot.On.Most > 0 || slot.On.Least > 0 ) await GameTask.DelaySeconds( Game.Random.Float( slot.On.Least, MathF.Max( slot.On.Least, slot.On.Most ) ) );
		before?.Stop();
		if ( slot.On.Death != "" ) effects.Run( slot.On.Death, PlaceOf( slot ) );
	}

	public void Stop()
	{
		foreach ( var slot in Slots ) Run( slot, null );
	}

	/// <summary>
	/// The prop went from the world (it was destroyed): what runs on it ends for good, as Guerrilla's object_mover::free_this (RM 0xAA2530) has
	/// lopm_free_instance (0xAA12B0) stop each of its script point effects (object_effect::stop, 0x7465A0). It counts as destroyed, so a broadcast at
	/// it ends too (kiosk_building_destroyed_callback, 0xB3AAD0, on the destroyed event free_this posts).
	/// </summary>
	public void Gone()
	{
		Destroyed = true;
		foreach ( var slot in Slots )
		{
			slot.Dead = true;
			Run( slot, null );
		}
	}
}
