namespace RedFaction;

/// <summary>What is round the listener, by a ray or two a frame: how closed in it is there, and what is in a sound's way.</summary>
public static class Surroundings
{
	const float M = 39.37f;
	const int Rays = 26;
	/// <summary>How far the rays go, how near what they meet closes in, and how near it is in a sound's way, in metres.</summary>
	const float Length = 50, Near = 20, InTheWay = 45;

	static readonly Vector3[] s_directions = new Vector3[Rays];
	/// <summary>How much each counts for how closed in it is: overhead most, underfoot hardly.</summary>
	static readonly float[] s_weights = new float[Rays];
	/// <summary>How far away what each met is, 0 for nothing, and what that is: 1 clear to 5 the ground.</summary>
	static readonly float[] s_met = new float[Rays];
	static readonly int[] s_kinds = new int[Rays];
	static int s_next;

	/// <summary>How closed in the listener is: 0 in the open, 1 all round.</summary>
	public static float Enclosed { get; private set; }

	/// <summary>Where the listener hears from, as the game last told it.</summary>
	public static Vector3 Ear { get; private set; }

	static Surroundings()
	{
		(s_directions[0], s_weights[0]) = (Vector3.Up, 2);
		(s_directions[1], s_weights[1]) = (Vector3.Down, 0.1f);
		for ( int ring = 0; ring < 3; ring++ )
			for ( int n = 0; n < 8; n++ )
			{
				// Eight ways round, level, up and down; the corners of Guerrilla's are on a square
				var flat = Rotation.FromYaw( n * 45 ).Forward;
				int at = 2 + ring * 8 + n;
				s_directions[at] = flat.WithZ( ring == 0 ? 0 : ring == 1 ? 0.707f : -0.353f );
				s_weights[at] = ring == 0 ? 0.5f : ring == 1 ? 1 : 0.1f;
			}
	}

	/// <param name="ear">Where the listener hears from.</param>
	public static void Update( Scene scene, WorldStreamer world, GameObject listener, Vector3 ear )
	{
		Ear = ear;
		for ( int n = Time.Delta < 0.04f ? 2 : 1; n > 0; n-- ) Cast( scene, world, listener );
		float all = 0, hit = 0;
		for ( int n = 0; n < Rays; n++ )
		{
			all += s_weights[n];
			if ( s_met[n] > 0 && s_met[n] < Near ) hit += s_weights[n];
		}
		Enclosed = hit / all;
	}

	static void Cast( Scene scene, WorldStreamer world, GameObject listener )
	{
		int n = s_next;
		s_next = (n + 1) % Rays;
		var from = Ear;
		var hit = scene.Trace.Sphere( 0.1f * M, from, from + s_directions[n] * Length * M ).IgnoreGameObjectHierarchy( listener ).IgnoreDynamic().Run();
		s_met[n] = hit.Hit ? MathF.Max( hit.Fraction * Length, 0.01f ) : 0;
		s_kinds[n] = hit.Hit && world.IsValid() ? KindOf( world.SurfaceOf( hit ).Material ) : 1;
	}

	/// <summary>How much a material keeps off: thin sheets little, what is solid more, the ground most.</summary>
	static int KindOf( string material ) => material switch
	{
		"terrain" or "gravel" or "ice" or "sand" or "stone" => Ground,
		"steel" or "concrete" or "electronics" or "flesh" or "invisible_barrier" => Thick,
		_ => Thin
	};

	const int Thin = 2, Thick = 4, Ground = 5;

	static readonly float[] s_level = { 0.1f, 0.05f, 0.05f, 0.05f, 0.02f }, s_above = { 0.2f, 0.1f, 0.1f, 0.05f, 0.05f };

	/// <summary>How much is between the listener and a place, 0 to 5.</summary>
	/// <param name="min">How near a sound there is heard in full, in metres.</param>
	/// <param name="indoorsFrom">How closed in the listener must be to be indoors (Guerrilla's minimum_reverb_fov).</param>
	public static float Blocked( Vector3 place, float min, float indoorsFrom )
	{
		var to = place - Ear;
		float away = to.Length / M;
		if ( away < 0.1f ) return 0;
		to = to.Normal;
		float limit = away >= min ? away - (1 - min / away) * min : away * 0.9f;

		float sum = 0;
		int count = 0;
		for ( int n = 0; n < Rays; n++ )
		{
			float along = s_directions[n].Dot( to ), met = s_met[n];
			if ( along <= 0.7f || met <= 0 || met >= InTheWay || met >= limit ) continue;
			float weight = 0.1f;
			if ( along > 0.866f ) weight += 0.1f;
			if ( along > 0.9659f ) weight += 0.1f;
			if ( along > 0.9848f && met < 2 ) weight += (2 - met) * 0.6f;
			bool down = n is 1 or >= 18, up = n is 0 or >= 10 and < 18;
			if ( down && s_kinds[n] == Ground ) weight = 0;
			else
				for ( int step = 5 - s_kinds[n]; step < 5; step++ ) weight += (up || down ? s_above : s_level)[step];
			sum += along * weight;
			count++;
		}
		if ( count == 0 ) return 0;
		float blocked = sum / count;
		// Indoors, what is outside is the further off the more closed in it is
		if ( blocked > 0.1f && Enclosed > indoorsFrom ) blocked += Enclosed * 0.5f;
		return blocked.Clamp( 0, 5 );
	}
}
