namespace RedFaction;

/// <summary>
/// The shadows of falling debris, on a budget (ours). Each object that moves is collected and recorded again for each of the sun's
/// shadow cascades, every frame (Borealis' Shadow Record): as three towers came down, about 5,600 loose parts cost 49 ms a frame of shadow
/// work on the render's threads, against 17 ms with none of them casting (71 to 41 ms a frame). So only the small loose parts that
/// look biggest, their size over their distance, cast shadows while they fall, so many at most (<see cref="DebrisShadows"/>); a large part,
/// one asleep and one lying still casts its own again, and heaps theirs (their own models).
/// </summary>
public sealed partial class WorldBuilding
{
	/// <summary>How many small falling parts cast shadows at most; −1 all of them.</summary>
	[ConVar( "rfg_debris_shadows" )]
	public static int DebrisShadows { get; set; } = 300;

	/// <summary>How often the parts that cast shadows are picked again, in seconds.</summary>
	const float ShadowsEvery = 0.25f;

	static float s_shadowsAt;
	static readonly List<Shading> s_shading = new();

	readonly record struct Shading( float Looks, Chunk Chunk, WorldBuilding Building );

	/// <summary>The biggest looking first (a comparer, not a lambda: a new lambda breaks hotloading).</summary>
	sealed class BiggestFirst : IComparer<Shading>
	{
		public static readonly BiggestFirst Instance = new();
		public int Compare( Shading a, Shading b ) => b.Looks.CompareTo( a.Looks );
	}

	/// <summary>Once a frame, after the buildings are updated: which small falling parts cast shadows.</summary>
	/// <param name="eye">Where they are seen from.</param>
	public static void BudgetShadows( List<WorldBuilding> buildings, Vector3 eye )
	{
		if ( Time.Now >= s_shadowsAt && Time.Now - s_shadowsAt < ShadowsEvery ) return;
		s_shadowsAt = Time.Now;
		s_shading.Clear();
		foreach ( var building in buildings )
		{
			if ( building._removed ) continue;
			foreach ( var chunk in building.ActiveChunks )
			{
				if ( chunk.Going > 0 || !chunk.Body.IsValid() ) continue;
				if ( DebrisShadows < 0 || chunk.Large || chunk.Body.Sleeping )
				{
					if ( chunk.Shadowless ) building.Shade( chunk, true );
					continue;
				}
				s_shading.Add( new Shading( chunk.Largest * M / MathF.Max( M, chunk.Middle.Distance( eye ) ), chunk, building ) );
			}
		}
		s_shading.Sort( BiggestFirst.Instance );
		for ( int k = 0; k < s_shading.Count; k++ )
		{
			var (_, chunk, building) = s_shading[k];
			bool casts = k < DebrisShadows;
			// One that doesn't cast is gone over each time: a piece drawn anew meanwhile casts as drawn
			if ( !casts || chunk.Shadowless ) building.Shade( chunk, casts );
		}
		s_shading.Clear();
	}

	/// <summary>Whether a part's pieces cast shadows.</summary>
	void Shade( Chunk chunk, bool casts )
	{
		chunk.Shadowless = !casts;
		foreach ( int n in chunk.Pieces )
			if ( _pieces.TryGetValue( n, out var drawn ) && drawn.IsValid() && drawn.Flags.CastShadows != casts ) drawn.Flags.CastShadows = casts;
	}
}
