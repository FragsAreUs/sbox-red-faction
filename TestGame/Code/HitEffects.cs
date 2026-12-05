namespace RfgMountTest;

/// <summary>Runs the effects of what happens to Guerrilla's materials, no more of them than it would.</summary>
public sealed class HitEffects : GameObjectSystem<HitEffects>, IHitEffects
{
	const float M = 39.37f;
	/// <summary>All that is nearer is heard; small ones aren't beyond the second, nor any there that isn't seen. In metres.</summary>
	const float Near = 20, SmallWithin = 75;
	/// <summary>How far one covers others, in metres; Guerrilla has this of how big the effect looks.</summary>
	const float Covers = 1;
	/// <summary>The seconds one that goes on does after the last touch.</summary>
	const float GoesOn = 0.5f;
	/// <summary>So many start in a frame.</summary>
	const int EachFrame = 5;

	/// <summary>How many there may be at once of those of a kind, small to large.</summary>
	static readonly int[] s_collisions = { 30, 10, 10 }, s_stress = { 10, 10, 10 }, s_load = { 10, 15, 20 };

	sealed class One
	{
		public string Effect, What;
		public int Size;
		public int[] Kind;
		public Vector3 Place;
		public Rotation? Goes;
		public float Volume, At, Until;
		public bool Started, First;
		public object Owner;
		public GuerrillaEffect Runs;
	}

	readonly List<One> _all = new();

	public HitEffects( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 4, Update, "Guerrilla's hits" );
	}

	static bool Loops( string what ) => what is "roll" or "slide";

	static int[] KindOf( string what ) => what switch
	{
		"explode" or "load_balance" => s_load,
		"stress" or "detach" or "groan" => s_stress,
		_ => s_collisions
	};

	/// <summary>Something happens to a material.</summary>
	/// <param name="size">0 small to 2 large.</param>
	/// <param name="first">Whether it goes before others.</param>
	/// <param name="after">In how many seconds.</param>
	/// <param name="owner">What it happens to, for what goes on.</param>
	/// <param name="its">Its own effect, instead of its material's.</param>
	public bool Happens( string material, string what, int size, string shape, Vector3 place, string other = null, float volume = 1, bool first = false, float after = 0, object owner = null, Rotation? goes = null, string its = null )
	{
		if ( HitEffectLists.Now is not { } lists || (its ?? lists.EffectOf( material, what, size, shape, other )) is not { } effect ) return false;
		return Add( new One { Effect = effect, What = what, Size = size, Kind = KindOf( what ), Place = place, Goes = goes, Volume = volume, First = first, At = Time.Now + after, Owner = owner } );
	}

	/// <summary>A weapon's shot hits something.</summary>
	public void Shot( WeaponHit hit, (string Material, string Shape) on )
	{
		if ( HitEffectLists.Now?.BulletOn( hit.Weapon.Values.Text( "bullet_group" ), on.Material, on.Shape ) is { } effect )
			Scene.GetSystem<EffectSystem>()?.Run( effect, new Transform( hit.Place, EffectSystem.Upward( hit.Normal ) ) );
	}

	/// <summary>Its blow does.</summary>
	public void Blow( WeaponHit hit, (string Material, string Shape) on )
	{
		if ( HitEffectLists.Now?.BlowOn( hit.Weapon.Values.Text( "melee_group" ), on.Material, on.Shape ) is { } effect )
			Scene.GetSystem<EffectSystem>()?.Run( effect, new Transform( hit.Place, EffectSystem.Upward( hit.Normal ) ) );
	}

	/// <summary>Something that moves hits something.</summary>
	/// <param name="largest">The longest side of it, in metres.</param>
	/// <param name="speed">How fast it goes against that, along it, and how it turns (the squares of them, in metres and in turns a second).</param>
	/// <param name="atRest">Whether what it hit is at rest; otherwise the energy is of both.</param>
	/// <param name="hasHit">Whether it has hit something before: it doesn't roll or slide until it has.</param>
	/// <param name="least">The least size that counts.</param>
	public bool Collide( (string Material, string Shape) a, (string Material, string Shape) b, Vector3 place, float mass, float largest, float speed, float along, float turns, bool atRest, float energy, bool hasHit, int least, object owner, HitEffectLists.Thing thing = null )
	{
		if ( HitEffectLists.Now is not { } lists ) return false;
		string what = "impact";
		int size = 0;
		if ( atRest )
		{
			if ( speed < turns ) (what, speed) = ("roll", along);
			else if ( speed < along ) (what, speed) = ("slide", along);
			if ( speed < 1 ) (what, speed) = ("shift", speed * 20);
			if ( !hasHit && Loops( what ) ) what = "impact";
			energy = mass * speed * 0.5f;
			size = lists.SizeOf( a.Material, "load_balance", largest );
		}
		int its = lists.SizeOf( a.Material, what, energy );
		if ( its < 0 && thing is { Least: >= 0 } && energy >= thing.Least ) its = 0;
		if ( its < 0 ) return false;
		size = Math.Max( size, its );
		if ( size < least ) return false;
		bool made = Happens( a.Material, what, size, a.Shape, place, b.Material, (speed / 100).Clamp( 0, 1 ), owner: owner, its: what is "impact" or "roll" or "slide" ? thing?.Impact : null );
		return made && what == "impact";
	}

	bool Add( One one )
	{
		int there = _all.Count( x => x.Kind == one.Kind && x.Size == one.Size );
		if ( there >= one.Kind[one.Size] )
		{
			if ( !one.First ) return false;
			if ( _all.Where( x => !x.Started && !x.First ).MinBy( x => x.Size ) is { } other ) _all.Remove( other );
		}
		return Seen( one ) && !Covered( one ) && Keep( one );
	}

	bool Keep( One one )
	{
		_all.Add( one );
		return true;
	}

	bool Seen( One one )
	{
		if ( !Scene.Camera.IsValid() ) return true;
		var way = one.Place - Scene.Camera.WorldPosition;
		float away = way.Length / M;
		if ( away < Near ) return true;
		if ( away > SmallWithin && one.Size < 1 ) return false;
		// About what the picture shows
		return way.Normal.Dot( Scene.Camera.WorldRotation.Forward ) > 0.5f;
	}

	/// <summary>Whether another is so near that this one isn't needed.</summary>
	bool Covered( One one )
	{
		foreach ( var other in _all.ToList() )
		{
			if ( other.Place.Distance( one.Place ) > Covers * M ) continue;
			if ( one.First && !other.First )
			{
				if ( !other.Started ) _all.Remove( other );
				continue;
			}
			if ( one.First ) continue;
			if ( other.Started && Loops( other.What ) && other.What == one.What && other.Owner == one.Owner )
			{
				if ( other.Runs is not null ) other.Runs.Place = new Transform( one.Place );
				other.Place = one.Place;
				other.Until = Time.Now + GoesOn;
			}
			return true;
		}
		return false;
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		int begun = 0;
		foreach ( var one in _all.ToList() )
		{
			if ( one.Started )
			{
				if ( Time.Now < one.Until ) continue;
				if ( Loops( one.What ) ) one.Runs?.Stop();
				_all.Remove( one );
			}
			else if ( Time.Now >= one.At && begun < EachFrame )
			{
				begun++;
				one.Started = true;
				one.Runs = Scene.GetSystem<EffectSystem>()?.Run( one.Effect, new Transform( one.Place, one.Goes ?? Rotation.FromYaw( Game.Random.Float( 0, 360 ) ) * EffectSystem.Upward( Vector3.Up ) ), one.Volume, Loops( one.What ) );
				one.Until = Time.Now + (Loops( one.What ) ? GoesOn : Covers * 0.5f);
				if ( one.Runs is null ) _all.Remove( one );
			}
		}
	}
}
