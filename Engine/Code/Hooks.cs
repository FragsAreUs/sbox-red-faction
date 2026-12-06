namespace RedFaction;

/// <summary>
/// What runs the effects of what happens to a game's materials: a building's pieces hitting, coming off, shattering and giving way.
/// A game gives it to <see cref="WorldBuilding.HitEffectsOf"/>.
/// </summary>
public interface IHitEffects
{
	/// <summary>Something happens to a material.</summary>
	/// <param name="size">0 small to 2 large.</param>
	/// <param name="first">Whether it goes before others.</param>
	/// <param name="after">In how many seconds.</param>
	/// <param name="owner">What it happens to, for what goes on.</param>
	/// <param name="its">Its own effect, instead of its material's.</param>
	/// <param name="texture">The colour texture of what it happens to, by its name: glass that shatters tints its effect by it.</param>
	bool Happens( string material, string what, int size, string shape, Vector3 place, string other = null, float volume = 1, bool first = false, float after = 0, object owner = null, Rotation? goes = null, string its = null, string texture = null );

	/// <summary>Something that moves hits something.</summary>
	/// <param name="largest">The longest side of it, in metres.</param>
	/// <param name="speed">How fast it goes against that, along it, and how it turns (the squares of them, in metres and in turns a second).</param>
	/// <param name="atRest">Whether what it hit is at rest; otherwise the energy is of both.</param>
	/// <param name="hasHit">Whether it has hit something before: it doesn't roll or slide until it has.</param>
	/// <param name="least">The least size that counts.</param>
	bool Collide( (string Material, string Shape) a, (string Material, string Shape) b, Vector3 place, float mass, float largest, float speed, float along, float turns, bool atRest, float energy, bool hasHit, int least, object owner, HitEffectLists.Thing thing = null );
}

/// <summary>
/// A game's component on a loose prop that knows what the prop is of, for sounds and effects. <see cref="WorldStreamer.LooseProp"/> gives it
/// to the world, which tells it once that is known and asks it of what a trace hits.
/// </summary>
public interface IWorldSurface : IValid
{
	/// <summary>Its material ("steel") and its shape ("solid"), once that is known.</summary>
	(string Material, string Shape)? Surface { get; set; }
}
