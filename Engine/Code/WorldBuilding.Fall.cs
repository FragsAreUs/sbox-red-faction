using System.Threading.Tasks;

namespace RedFaction;

/// <summary>What a building's loose parts hit and how they break on that, and how what stands gives way, by Guerrilla's rules.</summary>
public sealed partial class WorldBuilding
{
	/// <summary>The damage from which a hit shatters the glass round it, and from which it cuts what is loose and has so many pieces in two.</summary>
	const float ShattersFrom = 200000, SlicesFrom = 1000000;
	const int SlicedPieces = 100;
	/// <summary>What is heavier (in kilograms) breaks more, for so many seconds.</summary>
	const float Heavy = 50000, VeryHeavy = 250000, HeavyFor = 10, VeryHeavyFor = 30, StandsHeavyFor = 3;
	/// <summary>A tall part isn't cut so near its ends, nor one that is shorter than this, in metres.</summary>
	const float SafeEnd = 0.2f, ShortestCut = 7.5f;
	/// <summary>What a new wide part is tipped over by.</summary>
	const float TipsWide = 0.22f;
	/// <summary>How much must be gone before it is heard, and the loads from which that is small, medium and large.</summary>
	const float HeardFrom = 0.1f, SmallLoad = 50000, MediumLoad = 900000, LargeLoad = 3000000;
	const float FullyDestroyed = 0.5f;
	const int MostTests = 9;
	/// <summary>So many hits of a part count in a frame.</summary>
	const int MostHits = 48;
	/// <summary>What is so heavy (in kilograms) and fast (in metres a second) hits again what it touches still, once that is so far off, in metres.</summary>
	const float PloughsFrom = 2000, PloughsAt = 2, HitsAgain = 0.3f;
	/// <summary>What is so heavy (in kilograms) breaks what stands under it by its weight alone, if so much of it is on each piece: as if that had fallen so far, in metres, so often.</summary>
	const float PressesFrom = 20000, PressesWith = 5000, PressesAs = 0.5f, PressesEvery = 0.25f, PressesUnder = 3;
	const int MostRests = 400;
	/// <summary>How fast parts of one building must come together to break each other, in metres a second, and how much of its force a hit has that only rubs.</summary>
	const float OwnFrom = 2, Rubs = 0.1f;
	/// <summary>How much of its speed a part keeps when only its own piece came off, from what share of its weight on another loose part can break it, and how much more than the weaker of two takes both get.</summary>
	const float GroundGives = 0.3f, LightShare = 0.05f, WeakerTakes = 1.5f;

	/// <summary>A very heavy part may burst where it hits: from so much damage, so often, no sooner than so long after the last.</summary>
	const float BurstsFrom = 5000000, BurstChance = 0.05f, BurstEvery = 1 / 3f;

	static float s_burstAt;

	/// <summary>Whether it is not yet time. What is static outlives a game, whose clock begins anew.</summary>
	static bool Waits( float till ) => Time.Now < till && till < Time.Now + 2;

	/// <summary>Whether what falls goes on through what it breaks.</summary>
	[ConVar( "rfg_plough" )]
	public static bool GoesThrough { get; set; } = true;

	/// <summary>The earliest moment one may be cut again.</summary>
	static float s_sliceAt;
	static int s_numbers;

	/// <summary>Until when what stands takes more damage, and isn't tested.</summary>
	float _heavyUntil, _testAt = -1, _againAt = -1;
	int _tests;
	bool _under;

	/// <summary>How the game finds what runs the effects of what happens to materials in a scene. None, if it isn't set.</summary>
	public static Func<Scene, IHitEffects> HitEffectsOf { get; set; }

	IHitEffects Hits => HitEffectsOf?.Invoke( Scene );

	/// <summary>Has a new part tell what it touches.</summary>
	void Watch( Chunk chunk )
	{
		chunk.Number = ++s_numbers;
		chunk.Body.EnableTouch = true;
		chunk.Body.EnableCollisionSounds = false;
		void Add( PhysicsIntersection touch, bool first )
		{
			if ( chunk.Touches.Count >= MostHits || touch.Self.Shape is not { } shape || !_held.TryGetValue( shape, out var held ) ) return;
			chunk.Touches.Add( (held.Piece, touch.Other.Shape, touch.Contact.Point, touch.Contact.Normal, first) );
			// It is looked at again
			chunk.Wake();
		}
		void Rests( PhysicsIntersection touch )
		{
			if ( chunk.Mass >= PressesFrom && chunk.Rests.Count < MostRests && touch.Self.Shape is { } shape && _held.TryGetValue( shape, out var held ) )
				chunk.Rests[(held.Piece, touch.Other.Shape)] = touch.Contact.Point;
		}
		chunk.Body.OnIntersectionStart = touch =>
		{
			Add( touch, true );
			Rests( touch );
		};
		chunk.Body.OnIntersectionUpdate = touch =>
		{
			Rests( touch );
			if ( chunk.Ploughs ) Add( touch, false );
		};
	}

	/// <summary>What is heavy and fast goes on hitting what it touches.</summary>
	static void Plough( Chunk chunk )
	{
		bool ploughs = GoesThrough && chunk.Mass >= PloughsFrom && !chunk.Held && chunk.Velocity.Length >= PloughsAt * M;
		if ( ploughs == chunk.Ploughs ) return;
		chunk.Ploughs = ploughs;
		chunk.LastHits.Clear();
	}

	/// <summary>What lies on what stands breaks it, if it is too heavy for that.</summary>
	void Press( Chunk chunk, float delta )
	{
		// What is light and doesn't plough tells nothing, and isn't asked whether it turns on a joint
		bool tells = (chunk.Ploughs || GoesThrough && chunk.Mass >= PressesFrom) && !chunk.Held && !Turns( chunk );
		if ( tells != chunk.Tells ) chunk.Body.EnableTouchPersists = chunk.Tells = tells;
		if ( !tells || chunk.Mass < PressesFrom || (chunk.PressIn -= delta) > 0 ) return;
		chunk.PressIn = PressesEvery;
		var rests = chunk.Rests.ToList();
		chunk.Rests.Clear();
		float share = rests.Count == 0 ? 0 : chunk.Mass / rests.Count;
		if ( share < PressesWith || chunk.Velocity.Length > PressesUnder * M ) return;
		foreach ( var ((piece, shape), place) in rests.OrderBy( _ => Game.Random.Float() ).Take( MostHits ) )
		{
			if ( !shape.IsValid() || !_held.TryGetValue( shape, out var held ) || chunk.Age < 1 && held.Building == this || held.Building.Sturdy || held.Building.Structure.PartOf( held.Piece ) != 0 ) continue;
			float damage = share * 9.81f * PressesAs;
			held.Building.Strike( null, held.Piece, place, Vector3.Up, damage );
			Strike( chunk, piece, place, Vector3.Up, damage );
		}
	}

	/// <summary>
	/// What a part breaks off doesn't hold it up: Guerrilla breaks before the physics solve a contact and takes that contact
	/// out if a piece came off there. Here they are solved already, so it gets back the speed it had, by how much of what it hit gave way.
	/// </summary>
	public void GoOn()
	{
		_goingOn.Clear();
		_goingOn.AddRange( Chunks );
		foreach ( var chunk in _goingOn )
		{
			if ( chunk.Blows.Count == 0 ) continue;
			float all = 0, gave = 0;
			foreach ( var blow in chunk.Blows )
			{
				all += blow.Weight;
				if ( blow.Other?._removed == false ) blow.Other.Settle();
				bool struck = blow.Other is not null && blow.Other.Structure.PartOf( blow.Struck ) != blow.StruckPart, own = Structure.PartOf( blow.Piece ) != chunk.Part;
				// What lies in its way for good stops it, even if it breaks on that
				if ( struck || own ) gave += blow.Weight * (struck ? 1 : GroundGives);
			}
			chunk.Blows.Clear();
			if ( !GoesThrough || gave <= 0 || !chunk.Body.IsValid() || chunk.Held ) continue;
			var (velocity, spin) = chunk.Before( chunk.Body.MassCenter );
			if ( velocity.LengthSquared > chunk.Body.Velocity.LengthSquared ) chunk.Body.Velocity = Vector3.Lerp( chunk.Body.Velocity, velocity, gave / all );
			if ( spin.LengthSquared > chunk.Body.AngularVelocity.LengthSquared ) chunk.Body.AngularVelocity = Vector3.Lerp( chunk.Body.AngularVelocity, spin, gave / all );
			(chunk.Velocity, chunk.Spin, chunk.Middle) = (chunk.Body.Velocity, chunk.Body.AngularVelocity, chunk.Body.MassCenter);
		}
	}

	Chunk ChunkOf( int part ) => _byPart.GetValueOrDefault( part );

	/// <summary>Lists kept for the next time; made as they are first wanted, as an object hotloaded with old code has none.</summary>
	List<(int Piece, PhysicsShape Other, Vector3 Place, Vector3 Normal, bool First)> _touched;
	List<int> _standing, _overlapping;

	/// <summary>What a part has hit since the last time.</summary>
	void Hit( WorldStreamer world, Chunk chunk )
	{
		if ( chunk.Touches.Count == 0 ) return;
		// What it touched is gone through in a list kept for it, not one made a frame
		var touches = _touched ??= new();
		touches.Clear();
		touches.AddRange( chunk.Touches );
		chunk.Touches.Clear();
		foreach ( var touch in touches )
		{
			if ( !touch.Other.IsValid() || !chunk.Body.IsValid() || Structure.PartOf( touch.Piece ) != chunk.Part ) continue;
			var last = (touch.Piece, touch.Other);
			if ( !touch.First && chunk.LastHits.TryGetValue( last, out var at ) && at.Distance( touch.Place ) < HitsAgain * M ) continue;
			if ( chunk.LastHits.Count > 1000 ) chunk.LastHits.Clear();
			if ( chunk.Ploughs ) chunk.LastHits[last] = touch.Place;
			var other = _held.TryGetValue( touch.Other, out var held ) ? held : (Held?)null;
			var loose = other is { } its ? its.Building.ChunkOf( its.Building.Structure.PartOf( its.Piece ) ) : null;
			// Two parts tell of each other
			if ( loose == chunk || loose is not null && loose.Number < chunk.Number && loose.Body.IsValid() ) continue;
			var body = touch.Other.Body;
			bool moves = body.IsValid() && body.BodyType == PhysicsBodyType.Dynamic;
			var va = chunk.SpeedAt( touch.Place );
			var vb = loose is not null ? loose.SpeedAt( touch.Place ) : moves ? body.GetVelocityAtPoint( touch.Place ) / M : Vector3.Zero;
			float ma = chunk.Mass, mb = moves ? body.Mass : 0;
			bool struckOwn = other?.Building == this;
			var middle = moves ? (va * ma + vb * mb) / (ma + mb) : Vector3.Zero;
			float a = (va - middle).LengthSquared, b = moves ? (vb - middle).LengthSquared : 0;
			float energy = (a * ma + b * mb) / 2;
			var normal = touch.Normal.Length > 0.1f ? touch.Normal.Normal : Vector3.Up;
			if ( touch.First ) Sound( world, chunk, touch.Piece, touch.Place, other, touch.Other, body, va, vb, moves, normal );
			if ( a + b < 1 || energy < 200 || struckOwn && Sturdy ) continue;
			// What only rubs along the other, or comes apart from its own building, doesn't break it
			float against = (va - vb).Dot( normal ), apart = (va - vb).LengthSquared;
			if ( struckOwn && MathF.Abs( against ) < OwnFrom ) continue;
			if ( GoesThrough ) energy *= MathF.Max( Rubs, against * against / apart );
			if ( energy < 200 ) continue;

			SetHeavy( chunk );
			if ( loose is not null ) other.Value.Building.SetHeavy( loose );
			else if ( other is { } stands && chunk.Heavy > 0 ) stands.Building._heavyUntil = Time.Now + StandsHeavyFor;
			var blow = new Blow( touch.Piece, other?.Building, other?.Piece ?? 0, loose?.Part ?? 0, against * against );
			chunk.Blows.Add( blow );
			loose?.Blows.Add( new Blow( other.Value.Piece, this, touch.Piece, chunk.Part, against * against ) );
			if ( other is not { } struck || struck.Building.Sturdy )
			{
				Strike( chunk, touch.Piece, touch.Place, normal, energy );
				continue;
			}
			float most = float.MaxValue, mostStruck = float.MaxValue;
			if ( GoesThrough )
			{
				// The weaker of two breaks first, and nothing holds against the stronger any more
				most = struck.Building.Structure.Takes( struck.Piece, struck.Building.ToOwn( loose, touch.Place ) ) * WeakerTakes;
				mostStruck = Structure.Takes( touch.Piece, ToOwn( chunk, touch.Place ) ) * WeakerTakes;
				// A heavy part comes down on what it stood on, and rubble doesn't break it
				if ( loose is null ? struckOwn && ma > Heavy : mb < ma * LightShare ) most = 0;
				if ( loose is not null && ma < mb * LightShare ) mostStruck = 0;
			}
			if ( most > 0 ) Strike( chunk, touch.Piece, touch.Place, normal, energy, most: most );
			if ( mostStruck > 0 ) struck.Building.Strike( loose, struck.Piece, touch.Place, -normal, energy, against < 0 ? -normal : normal, mostStruck );
			// What stands sees it come down: rfg_mover::play_collapse (RM 0x72ECA0), from rfg_dyn_apply_object_complex (0x73A4A1-0x73A537) for two
			// movers that struck each other with 1,000,000 or more, either faster than 1 m/s; the standing one plays it once for the falling one
			// (its flag 4 at +0x10C), Concrete's collapse (the material rfg_mover_system_init sets, 0x741C6A: des_building_collapse_*), sized by
			// its footprint, at its middle and the standing one's height. Not only for large parts: nothing there asks how big it is
			if ( loose is null && energy >= SlicesFrom && !chunk.Collapsed && chunk.Velocity.Length > M )
			{
				chunk.Collapsed = true;
				var box = chunk.Body.GetBounds();
				var foot = box.Size / M;
				if ( HitEffectLists.Now is { } lists ) Hits?.Happens( "concrete", "collapse", lists.SizeOf( "concrete", "collapse", foot.x * foot.y ), null, box.Center.WithZ( struck.Building.Place.Position.z ) );
			}
		}
	}

	void Sound( WorldStreamer world, Chunk chunk, int number, Vector3 place, Held? other, PhysicsShape of, PhysicsBody body, Vector3 va, Vector3 vb, bool moves, Vector3 normal )
	{
		bool restA = va.LengthSquared < 0.01f, restB = vb.LengthSquared < 0.01f;
		if ( restA && restB ) return;
		var apart = va - vb;
		float against = apart.Dot( normal );
		against *= against;
		var piece = File.Pieces[number];
		var on = other is { } held ? (held.Building.File.Pieces[held.Piece].Material, held.Building.File.Pieces[held.Piece].Shape) : world.SurfaceOf( of, body.IsValid() ? body.GameObject : null, place );
		float energy = 0;
		if ( !restA && !restB && moves )
		{
			var middle = (va * chunk.Mass + vb * body.Mass) / (chunk.Mass + body.Mass);
			float a = (va - middle).Dot( normal ), b = (vb - middle).Dot( normal );
			energy = (a * a * chunk.Mass + b * b * body.Mass) / 2;
		}
		if ( Hits?.Collide( (piece.Material, piece.Shape), on, place, chunk.Mass, chunk.Largest, against, apart.LengthSquared - against, chunk.Spin.LengthSquared, restA || restB, energy, chunk.HasHit, chunk.Heavy, chunk, HitEffectLists.Now?.ThingOf( Kind ) ) == true ) chunk.HasHit = true;
	}

	void SetHeavy( Chunk chunk )
	{
		if ( chunk.Mass <= Heavy ) return;
		chunk.Heavy = chunk.Mass > VeryHeavy ? 2 : 1;
		chunk.HeavyFor = chunk.Heavy > 1 ? VeryHeavyFor : HeavyFor;
		if ( chunk.Heavy > 1 && chunk.SliceIn <= 0 ) chunk.SliceIn = 1.5f;
	}

	/// <summary>A place as the pieces of a loose part have it, or of what stands.</summary>
	Vector3 ToOwn( Chunk chunk, Vector3 place ) => chunk?.Body.IsValid() == true ? chunk.Body.Transform.PointToLocal( place ) : Place.PointToLocal( place );

	/// <summary>A hit of a piece.</summary>
	/// <param name="chunk">The loose part it is of; null if it stands.</param>
	/// <param name="normal">Away from what hit it.</param>
	/// <param name="way">Where what stands is knocked to.</param>
	/// <param name="most">What it was hit with holds no more than that.</param>
	void Strike( Chunk chunk, int piece, Vector3 place, Vector3 normal, float damage, Vector3? way = null, float most = float.MaxValue, bool breakAll = false )
	{
		int part = Structure.PartOf( piece );
		if ( part == Structure.Gone || chunk is null && part != 0 ) return;
		var body = chunk?.Body;
		var at = ToOwn( chunk, place );
		if ( damage > ShattersFrom ) Structure.Shatter( part, at, damage, Vector3.Zero );
		if ( chunk is not null && damage > SlicesFrom && chunk.Pieces.Count > SlicedPieces && chunk.Leans is null )
		{
			float least = Game.Random.Float( 1, 10 ) * (chunk.Heavy > 1 ? 0.33f : chunk.Heavy > 0 ? 0.66f : 1);
			if ( MathF.Abs( chunk.Velocity.Dot( normal ) / M ) > least && Slice( chunk, File.Pieces[piece].Centre ) ) return;
		}
		if ( chunk is { Heavy: > 1 } && damage > BurstsFrom && !Waits( s_burstAt ) && Game.Random.Float() < BurstChance )
		{
			s_burstAt = Time.Now + BurstEvery;
			int roll = Game.Random.Int( 0, 99 );
			Hits?.Happens( File.Pieces[piece].Material, "explode", roll < 52 ? 0 : roll < 97 ? 1 : 2, null, body.Transform.PointToWorld( File.Pieces[piece].Centre ) );
			Structure.ComeOff( piece );
			return;
		}
		int times = chunk is null ? Time.Now < _heavyUntil ? 2 : 1 : 1 + chunk.Heavy;
		damage = MathF.Min( MathF.Min( damage * times, most ), int.MaxValue );
		if ( Structure.Damage( piece, damage, at, breakAll ) && chunk is null && way is { } goes ) Structure.Knock( piece, damage, Place.NormalToLocal( goes ) );
	}

	/// <summary>
	/// Something that isn't of a building, as a vehicle, hit a piece that stands with so much energy, in kilogram metres² a second²: the piece takes it as
	/// damage, as Guerrilla's object-collision step has it (rfg_dyn_apply_single_object_collision, Re-Mars-tered 0x739DF0, times the level object's
	/// Damage_Scalar, which is 1 unless it says otherwise; that isn't read here).
	/// </summary>
	/// <param name="way">Where it is pushed: the way what hit it went.</param>
	/// <returns>The mass of what came off with it, in kilograms; 0 if it holds.</returns>
	/// <param name="breakAll">It breaks all the piece's links (<see cref="Structure.Damage"/>).</param>
	public float Struck( int piece, Vector3 place, float energy, Vector3 way, bool breakAll = false )
	{
		if ( Sturdy || Structure.PartOf( piece ) != 0 ) return 0;
		Strike( null, piece, place, way, energy, way, breakAll: breakAll );
		Settle();
		int part = Structure.PartOf( piece );
		return part == 0 ? 0 : ChunkOf( part )?.Mass ?? MathF.Max( 1, File.Pieces[piece].Mass );
	}

	/// <summary>A loose part that isn't large is debris under so many pieces.</summary>
	const int DebrisUnder = 10;

	/// <summary>
	/// Whether a piece is of a loose part that vehicles go through: one of fewer than 10 pieces that isn't <see cref="Chunk.Large"/>. Guerrilla moves such
	/// a shard as ULTRA_LITE (get_move_type_for_new_shard, Re-Mars-tered 0x712590, by the shard's piece count and its large flag 0x10, which
	/// rfg_dyn_shardify_setup 0x7380C0 sets over Small_shard_length_limit 3 m or Small_shard_volume_limit 10 m³), a layer vehicles don't collide with.
	/// </summary>
	public bool IsDebris( int piece )
	{
		int part = piece >= 0 && piece < File.Pieces.Count ? Structure.PartOf( piece ) : 0;
		return part > 0 && ChunkOf( part ) is { } chunk && !chunk.Large && chunk.Pieces.Count < DebrisUnder;
	}

	/// <summary>Cuts a loose part in two.</summary>
	bool Slice( Chunk chunk, Vector3 at )
	{
		if ( Waits( s_sliceAt ) ) return false;
		chunk.SliceIn = Game.Random.Float( 0.5f, 1.5f );
		var box = Structure.BoxOf( chunk.Part );
		var size = box.Size;
		int axis = 2;
		if ( size.z <= size.x || size.z <= size.y ) axis = Game.Random.Int( 0, 1 );
		else if ( at.z < box.Mins.z + SafeEnd * size.z || at.z > box.Maxs.z - SafeEnd * size.z ) return false;
		if ( size[axis] < ShortestCut * M ) return false;
		// Guerrilla lets ten frames go by
		s_sliceAt = Time.Now + 1 / 3f;
		return Structure.Slice( chunk.Part, at, axis, Game.Random.Float( -MathF.PI / 4, MathF.PI / 4 ), Game.Random.Float( -MathF.PI / 4, MathF.PI / 4 ) );
	}

	void UpdateHeavy( Chunk chunk, float delta )
	{
		// What leans over comes down whole
		if ( chunk.Heavy == 0 || chunk.Leans is not null ) return;
		chunk.HeavyFor -= delta;
		if ( chunk.HeavyFor <= 0 ) chunk.Heavy = 0;
		if ( chunk.Heavy < 2 || chunk.SliceIn <= 0 || (chunk.SliceIn -= delta) > 0 || chunk.Pieces.Count <= SlicedPieces ) return;
		// Somewhere in the middle half of it
		var box = Structure.BoxOf( chunk.Part );
		var at = box.Center + new Vector3( Game.Random.Float( -0.25f, 0.25f ) * box.Size.x, Game.Random.Float( -0.25f, 0.25f ) * box.Size.y, Game.Random.Float( -0.25f, 0.25f ) * box.Size.z );
		Slice( chunk, at );
		if ( chunk.SliceIn <= 0 ) chunk.SliceIn = 0.5f;
	}

	/// <summary>How heavy (in kilograms) a tall part that leans over must be, how fast it starts to (in radians a second), from what angle on it falls by itself, for how long it is held at most, in seconds, and how slow it is when something stopped it; up to what angle and how often it finds something else to lean on, if that is gone.</summary>
	const float LeansFrom = 5000, LeanSpeed = 0.06f, LeansUntil = 40, LeansFor = 15, LeansStill = 0.02f, LeansAgainUntil = 15;
	const int MostLeans = 20;

	/// <summary>
	/// A tall part stays on what it stood on and leans over on the edge of it. Guerrilla gives it a push at its top, which
	/// throws its foot the other way.
	/// </summary>
	bool Lean( Chunk chunk, List<int> pieces )
	{
		if ( chunk.Mass < LeansFrom || !_body.IsValid() ) return false;
		if ( Structure.PivotOf( pieces, Place.PointToLocal( chunk.Body.MassCenter ) ) is not { } pivot ) return false;
		var place = Place.PointToWorld( pivot.Place );
		// It goes on over as it did
		var over = chunk.LeansAgain > 0 ? chunk.Body.AngularVelocity.WithZ( 0 ) : Vector3.Zero;
		chunk.Body.AngularVelocity = over.Length > LeanSpeed ? over : Vector3.Cross( Vector3.Up, Place.Rotation * pivot.Way ) * LeanSpeed;
		chunk.Body.Velocity = Vector3.Cross( chunk.Body.AngularVelocity, chunk.Body.MassCenter - place );
		var joint = Sandbox.Physics.PhysicsJoint.CreateBallSocket( Sandbox.Physics.PhysicsPoint.World( _body, place ), Sandbox.Physics.PhysicsPoint.World( chunk.Body, place ) );
		joint.Collisions = false;
		(chunk.Leans, chunk.Pivot) = (joint, pivot);
		if ( chunk.LeansAgain == 0 ) (chunk.Upright, chunk.LeansTill) = (chunk.Body.Rotation, Time.Now + LeansFor);
		return true;
	}

	/// <summary>It is let go once it is far enough over, or what it leans on is gone.</summary>
	void UpdateLean( Chunk chunk )
	{
		if ( chunk.Leans is null ) return;
		float angle = Vector3.GetAngle( chunk.Body.Rotation * chunk.Upright.Inverse * Vector3.Up, Vector3.Up );
		if ( angle < LeansUntil && Time.Now < chunk.LeansTill && (chunk.Age < 1 || chunk.Body.AngularVelocity.Length > LeansStill) && Structure.PartOf( chunk.Pivot.Piece ) == chunk.Part && Structure.PartOf( chunk.Pivot.Stump ) == 0 ) return;
		bool gone = Structure.PartOf( chunk.Pivot.Piece ) != chunk.Part || Structure.PartOf( chunk.Pivot.Stump ) != 0;
		if ( gone && angle < LeansAgainUntil && Time.Now < chunk.LeansTill && chunk.LeansAgain++ < MostLeans )
		{
			chunk.Leans.Remove();
			chunk.Leans = null;
			if ( Lean( chunk, StillOf( chunk ) ) ) return;
		}
		chunk.Leans?.Remove();
		chunk.Leans = null;
		// What it went into gives way
		foreach ( int n in chunk.Pieces )
		{
			var box = File.Pieces[n].Box;
			var now = new BBox( box.Mins - File.Pieces[n].Centre, box.Maxs - File.Pieces[n].Centre ).Transform( Place.ToLocal( chunk.Body.Transform.ToWorld( new Transform( File.Pieces[n].Centre ) ) ) );
			if ( now.Center.z < chunk.Pivot.Place.z + box.Size.Length ) Structure.Crumble( now );
		}
	}

	/// <summary>
	/// The pieces of a part that are still of it. Its own method, with no lambda: one in UpdateLean that took its chunk made a closure each time
	/// UpdateLean was called, for each part each frame, leaning or not.
	/// </summary>
	List<int> StillOf( Chunk chunk )
	{
		var still = new List<int>();
		foreach ( int n in chunk.Pieces )
			if ( Structure.PartOf( n ) == chunk.Part ) still.Add( n );
		return still;
	}

	/// <summary>A wide part that came off what stands tips over the way it was torn.</summary>
	void Tip( Chunk chunk, Vector3 torn )
	{
		var diff = (Place.PointToLocal( chunk.Body.MassCenter ) - torn) / M;
		// A tall one leans by its own weight
		if ( diff.z > MathF.Abs( diff.x ) && diff.z > MathF.Abs( diff.y ) ) return;
		var impulse = Vector3.Down * MathF.Sqrt( MathF.Abs( diff.x ) + MathF.Abs( diff.y ) ) * TipsWide * chunk.Mass * M;
		chunk.Body.ApplyImpulseAt( chunk.Body.MassCenter + Place.Rotation * diff.WithZ( MathF.Abs( diff.z ) ) * M, impulse );
	}

	/// <summary>The sound of a part that comes off what stands.</summary>
	void ComesOff( Chunk chunk, Vector3 torn, List<int> pieces, bool pushed )
	{
		if ( HitEffectLists.Now is not { } lists ) return;
		var ends = pieces.Where( n => File.Pieces[n].Links.Any( x => !Structure.Whole( x ) ) ).ToList();
		var material = ends.GroupBy( n => File.Pieces[n].Material ).MaxBy( x => x.Count() )?.Key;
		if ( material is null ) return;
		var size = Structure.BoxOf( chunk.Part ).Size;
		var shape = PieceFile.ShapeOf( size );
		var at = Place.PointToWorld( torn );
		int groan = lists.SizeOf( material, "groan", chunk.Mass );
		if ( groan >= 0 && lists.EffectOf( material, "groan", groan, shape ) is not null )
		{
			Hits?.Happens( material, "groan", groan, shape, at );
			return;
		}
		int detach = lists.SizeOf( material, "detach", MathF.Max( size.x, MathF.Max( size.y, size.z ) ) / M );
		if ( detach >= (pushed ? 1 : 0) ) Hits?.Happens( material, "detach", detach, shape, at );
	}

	/// <summary>The sound of a piece that is gone at once.</summary>
	void Vanishes( int piece, Vector3 place )
	{
		var its = File.Pieces[piece];
		if ( HitEffectLists.Now is { } lists ) Hits?.Happens( its.Material, "load_balance", lists.SizeOf( its.Material, "load_balance", MathF.Max( its.Box.Size.x, MathF.Max( its.Box.Size.y, its.Box.Size.z ) ) / M ), null, place );
	}

	/// <summary>
	/// What stands is tested once some of it broke, and again for a while when it nearly gives way. Not what is <see cref="Sturdy"/>: a rock
	/// lies on the ground whole and isn't hung from its few pieces that hold it, so the test wore it down at load. What is cut off falls.
	/// </summary>
	void Test()
	{
		if ( Sturdy )
		{
			Structure.TakeStandingBroke();
			return;
		}
		if ( Structure.TakeStandingBroke() )
		{
			_under = false;
			_againAt = -1;
			// Guerrilla does 400 pieces a frame
			if ( _testAt < 0 ) _testAt = Time.Now + MathF.Max( 1, Structure.Standing / Setting( "objects_per_frame", 400 ) ) / 30;
		}
		if ( Time.Now < _heavyUntil ) return;
		if ( _under && _againAt > 0 && Time.Now >= _againAt )
		{
			_againAt = -1;
			_tests--;
			if ( _testAt < 0 ) _testAt = Time.Now;
		}
		if ( _testAt < 0 || Time.Now < _testAt ) return;
		_testAt = -1;
		var slow = Slow.Time( "weighing" );
		var lies = LiesOnIt();
		var strains = Structure.Evaluate( lies );
		_ = Topple( lies );
		slow.Dispose();
		float lost = Structure.LostShare;
		bool nearly = lost > FullyDestroyed - HeardFrom;
		if ( lost > HeardFrom && HitEffectLists.Now is { } lists )
			foreach ( var strain in strains ) Strained( lists, strain, nearly );
		if ( _tests <= 0 ) _under = false;
		if ( !_under || _againAt > 0 ) return;
		float least = Setting( "repeat_delay_min", 100 ), most = Setting( "repeat_delay_max", 5000 );
		_againAt = Time.Now + ((1 - _tests / (float)MostTests) * (most - least) + least) / 1000 * Game.Random.Float( 0.5f, 1.5f );
	}

	bool _toppling, _toppleAgain;
	Structure _toppled;

	/// <summary>Has what hangs over too far come off, which is found out on the side.</summary>
	async Task Topple( float[] lies )
	{
		if ( _toppling )
		{
			_toppleAgain = true;
			return;
		}
		_toppling = true;
		// Whatever goes wrong on the worker, it may topple again after
		try
		{
			// The copy is kept for the next time, its arrays filled anew: one made each time was hundreds of kilobytes a test
			var copy = _toppled = Structure.CopyInto( _toppled );
			var links = await GameTask.RunInThreadAsync( () => copy.Tears( lies ) );
			await GameTask.MainThread();
			_toppling = false;
			if ( _removed ) return;
			Structure.Learn( copy );
			Structure.Tear( links );
		}
		finally
		{
			_toppling = false;
		}
		if ( !_toppleAgain ) return;
		_toppleAgain = false;
		_ = Topple( LiesOnIt() );
	}

	/// <summary>What lies on each piece, in kilograms.</summary>
	float[] LiesOnIt()
	{
		if ( Lying is null || Sturdy ) return null;
		// Only what stands is looked at, found once: of a building that came down few of its thousands of pieces stand, and each of a
		// hundred boxes went through all of them (2 ms a test of a retail tower)
		var standing = _standing ??= new();
		standing.Clear();
		for ( int n = 0; n < File.Pieces.Count; n++ )
			if ( Structure.PartOf( n ) == 0 ) standing.Add( n );
		if ( standing.Count == 0 ) return null;
		var around = Box;
		around.Maxs.z += 0.25f * M;
		float[] weighs = null;
		var under = _overlapping ??= new();
		foreach ( var (box, mass) in Lying( around ).Take( 100 ) )
		{
			var own = box.Transform( new Transform( Place.Rotation.Inverse * -Place.Position, Place.Rotation.Inverse ) );
			under.Clear();
			foreach ( int n in standing )
				if ( File.Pieces[n].Box.Overlaps( own ) ) under.Add( n );
			foreach ( int n in under ) (weighs ??= new float[File.Pieces.Count])[n] += mass / under.Count;
		}
		return weighs;
	}

	static float Setting( string name, float otherwise ) => HitEffectLists.Now?.Stress.GetValueOrDefault( name, otherwise ) ?? otherwise;

	void Strained( HitEffectLists lists, Structure.Strain strain, bool nearly )
	{
		if ( strain.Ratio >= 1 && nearly ) (_under, _tests) = (true, Math.Max( _tests, 1 ));
		var piece = File.Pieces[strain.Piece];
		int size = strain.Force > LargeLoad ? 2 : strain.Force > MediumLoad ? 1 : strain.Force > SmallLoad ? 0 : -1;
		size = Math.Min( size, lists.SizeOf( piece.Material, "stress", strain.Ratio ) );
		if ( size < 0 ) return;
		if ( !_under ) (_under, _tests) = (true, (_tests + Game.Random.Int( size * 3 + 1, size * 3 + 5 )).Clamp( 1, MostTests ));
		else
		{
			float left = _tests / (float)MostTests;
			size = Math.Min( size, left > 0.66f ? 2 : left > 0.33f ? 1 : 0 );
		}
		Hits?.Happens( piece.Material, "stress", size, piece.Shape, Place.PointToWorld( piece.Centre ), after: Game.Random.Float( 0, 10 ) );
	}
}
