namespace RfgMountTest;

/// <summary>
/// Ours, for <see cref="VoxelTerrain"/>: a zone's ground as Guerrilla's height grid less spheres cut out of it, and the meshes made of it. Places
/// are in s&amp;box's inches from the zone's corner (<see cref="ZoneData.Corner"/>), heights from 0 as the zone's are. Nothing here needs a scene,
/// so it runs on any thread and can be timed outside s&amp;box.
///
/// The ground is cut into columns, 16 m square, and those into blocks of 4 × 4. A block is a mesh of the height grid's squares. A column a cut
/// comes near is made apart from its block, and the squares in it that a cut comes within <see cref="Reach"/> of are voxels: the ground less the
/// cuts is sampled 0.5 m apart and remeshed by marching tetrahedra, so it can have overhangs and tunnels. The voxels' grid is the height grid's
/// split evenly, and between samples the ground is the same two triangles a square is drawn with, so where voxels meet a plain square their surface
/// runs along its edge and there is no gap.
/// </summary>
public sealed class VoxelGround
{
	/// <summary>A sphere cut out of the ground, from the zone's corner.</summary>
	public readonly record struct Cut( Vector3 Center, float Radius );

	/// <summary>A mesh: places from the zone's corner, their normals, and triangles that turn anticlockwise seen from the air.</summary>
	public sealed class Made
	{
		public readonly List<Vector3> Positions = new(), Normals = new();
		public readonly List<int> Indices = new();
		/// <summary>How many places the ground was sampled at, for voxels; how long that and the meshing took, in milliseconds.</summary>
		public int Samples;
		public double FieldMs, MeshMs;
	}

	const float M = 39.37f;
	/// <summary>How wide a column is and how far apart its voxels are, in metres: both rounded to the height grid.</summary>
	const float ColumnMetres = 16, VoxelMetres = 0.5f;
	/// <summary>How many columns along each side of a block.</summary>
	public const int BlockColumns = 4;
	/// <summary>How much further than its radius a cut makes squares voxels: past that the ground less the cuts is the plain ground.</summary>
	public const float Reach = 2 * M;
	/// <summary>
	/// How far outside its sphere a cut counts: further than any voxel's edge is long, so that wherever the surface crosses one, both its ends are
	/// worked out alike. Past that the ground is as the file has it, to the last bit, also where voxels meet plain squares. Whether it counts depends
	/// on the place alone, so two columns get the same where they meet.
	/// </summary>
	public const float Counted = 1 * M;
	/// <summary>
	/// How far the ground and a cut are blended where they meet, in inches: the crease is rounded, and a lip thinner than about half this is gone,
	/// as voxels 0.5 m apart would only break it up into flaps and slivers. No more than <see cref="Counted"/>, so past that nothing changes.
	/// </summary>
	const float Round = 0.75f * M;
	/// <summary>How near a sample, as a share of the way along an edge (1 mm of 0.5 m), a place on the surface is taken to be the sample: no slivers.</summary>
	const float Snap = 0.002f;

	readonly float[] _heights, _slopeX, _slopeY;
	readonly int _samples;
	readonly float _step;

	/// <summary>Squares of the height grid along each side; along a column; voxels along a square.</summary>
	public int Cells => _samples - 1;
	public int ColumnCells { get; }
	public int Split { get; }
	/// <summary>The voxels' width in inches.</summary>
	public float Voxel => _step / Split;
	public int Columns => (Cells + ColumnCells - 1) / ColumnCells;
	public int Blocks => (Columns + BlockColumns - 1) / BlockColumns;
	/// <summary>How wide a block is, in inches.</summary>
	public float BlockSize => BlockColumns * ColumnCells * _step;

	/// <summary>The block a place is over, by bx + by × blocks, from the zone's corner.</summary>
	public int BlockAt( Vector3 at ) => Math.Clamp( (int)(at.x / BlockSize), 0, Blocks - 1 ) + Math.Clamp( (int)(at.y / BlockSize), 0, Blocks - 1 ) * Blocks;

	/// <param name="heights">Row by row along y, each row along x, as <see cref="ZoneData.Heights"/>.</param>
	public VoxelGround( float[] heights, int samples, float step )
	{
		_heights = heights;
		_samples = samples;
		_step = step;
		ColumnCells = Math.Max( 1, (int)MathF.Round( ColumnMetres * M / step ) );
		Split = Math.Max( 1, (int)MathF.Round( step / (VoxelMetres * M) ) );
		// Each sample's slope, from its neighbours on both sides, for normals that are smooth across the plain mesh and the voxels alike
		_slopeX = new float[heights.Length];
		_slopeY = new float[heights.Length];
		for ( int r = 0; r < samples; r++ )
			for ( int c = 0; c < samples; c++ )
			{
				int c0 = Math.Max( c - 1, 0 ), c1 = Math.Min( c + 1, samples - 1 ), r0 = Math.Max( r - 1, 0 ), r1 = Math.Min( r + 1, samples - 1 );
				_slopeX[r * samples + c] = (H( c1, r ) - H( c0, r )) / ((c1 - c0) * step);
				_slopeY[r * samples + c] = (H( c, r1 ) - H( c, r0 )) / ((r1 - r0) * step);
			}
	}

	float H( int c, int r ) => _heights[r * _samples + c];

	/// <summary>The ground in a square of the height grid: its two triangles, split from its lowest corner to its highest as the plain mesh is.</summary>
	float InSquare( int c, int r, float fx, float fy )
	{
		float h00 = H( c, r ), h11 = H( c + 1, r + 1 );
		return fx >= fy ? h00 + fx * (H( c + 1, r ) - h00) + fy * (h11 - H( c + 1, r )) : h00 + fy * (H( c, r + 1 ) - h00) + fx * (h11 - H( c, r + 1 ));
	}

	/// <summary>The height of the ground as the file has it, at a place from the zone's corner.</summary>
	public float HeightAt( float x, float y )
	{
		float u = Math.Clamp( x / _step, 0, Cells ), v = Math.Clamp( y / _step, 0, Cells );
		int c = Math.Min( (int)u, Cells - 1 ), r = Math.Min( (int)v, Cells - 1 );
		return InSquare( c, r, u - c, v - r );
	}

	/// <summary>The same at a voxel's corner: from whole numbers, so that columns side by side get the same.</summary>
	float HeightAtVoxel( int x, int y )
	{
		int c = Math.Min( x / Split, Cells - 1 ), r = Math.Min( y / Split, Cells - 1 );
		return InSquare( c, r, (x - c * Split) / (float)Split, (y - r * Split) / (float)Split );
	}

	/// <summary>Which way the ground faces at a place: the samples' slopes between them.</summary>
	Vector3 NormalAt( float x, float y )
	{
		float u = Math.Clamp( x / _step, 0, Cells ), v = Math.Clamp( y / _step, 0, Cells );
		int c = Math.Min( (int)u, Cells - 1 ), r = Math.Min( (int)v, Cells - 1 );
		float fx = u - c, fy = v - r;
		float S( float[] s ) => MathX.Lerp( MathX.Lerp( s[r * _samples + c], s[r * _samples + c + 1], fx ), MathX.Lerp( s[(r + 1) * _samples + c], s[(r + 1) * _samples + c + 1], fx ), fy );
		return new Vector3( -S( _slopeX ), -S( _slopeY ), 1 ).Normal;
	}

	/// <summary>The height grid's squares a column covers along each side: from, and to (not taken).</summary>
	public (int From, int To) Along( int column ) => (column * ColumnCells, Math.Min( (column + 1) * ColumnCells, Cells ));

	/// <summary>How far a place is from some of the height grid's squares across the ground, in inches: 0 over them.</summary>
	float AcrossTo( int c0, int c1, int r0, int r1, Vector3 at )
	{
		float dx = MathF.Max( 0, MathF.Max( c0 * _step - at.x, at.x - c1 * _step ) ), dy = MathF.Max( 0, MathF.Max( r0 * _step - at.y, at.y - r1 * _step ) );
		return MathF.Sqrt( dx * dx + dy * dy );
	}

	/// <summary>The same from a column.</summary>
	public float AcrossTo( int cx, int cy, Vector3 at )
	{
		var (c0, c1) = Along( cx );
		var (r0, r1) = Along( cy );
		return AcrossTo( c0, c1, r0, r1, at );
	}

	/// <summary>The highest the ground is within a distance of a place, as the file has it.</summary>
	public float HighestNear( Vector3 at, float within )
	{
		int c0 = Math.Clamp( (int)((at.x - within) / _step), 0, Cells ), c1 = Math.Clamp( (int)MathF.Ceiling( (at.x + within) / _step ), 0, Cells );
		int r0 = Math.Clamp( (int)((at.y - within) / _step), 0, Cells ), r1 = Math.Clamp( (int)MathF.Ceiling( (at.y + within) / _step ), 0, Cells );
		float high = float.MinValue;
		for ( int r = r0; r <= r1; r++ )
			for ( int c = c0; c <= c1; c++ ) high = MathF.Max( high, H( c, r ) );
		return high;
	}

	/// <summary>
	/// The height of what is left from above: where a cut breaks through the ground, its floor; a cut wholly under the ground (a tunnel) leaves
	/// the ground over it as it was. What the world's height lookups give, as a height grid can't tell of anything under the top.
	/// </summary>
	public static float Lowered( IReadOnlyList<Cut> cuts, Vector3 at, float height )
	{
		for ( int times = 0; times < 8; times++ )
		{
			bool lower = false;
			foreach ( var cut in cuts )
			{
				float dx = at.x - cut.Center.x, dy = at.y - cut.Center.y, across = cut.Radius * cut.Radius - dx * dx - dy * dy;
				if ( across <= 0 ) continue;
				float half = MathF.Sqrt( across ), floor = cut.Center.z - half;
				if ( height > floor + 0.01f && height <= cut.Center.z + half )
				{
					height = floor;
					lower = true;
				}
			}
			if ( !lower ) break;
		}
		return height;
	}

	/// <summary>Adds plain squares of the height grid, those from c0, r0 up to c1, r1 that aren't left out.</summary>
	void Plain( Made made, int c0, int c1, int r0, int r1, Func<int, int, bool> leftOut )
	{
		if ( c0 >= c1 || r0 >= r1 ) return;
		int across = c1 - c0 + 1;
		var numbers = new int[across * (r1 - r0 + 1)];
		Array.Fill( numbers, -1 );
		int Vertex( int c, int r )
		{
			ref int n = ref numbers[(r - r0) * across + c - c0];
			if ( n >= 0 ) return n;
			n = made.Positions.Count;
			made.Positions.Add( new Vector3( c * _step, r * _step, H( c, r ) ) );
			made.Normals.Add( new Vector3( -_slopeX[r * _samples + c], -_slopeY[r * _samples + c], 1 ).Normal );
			return n;
		}
		for ( int r = r0; r < r1; r++ )
			for ( int c = c0; c < c1; c++ )
			{
				if ( leftOut( c, r ) ) continue;
				int a = Vertex( c, r ), b = Vertex( c + 1, r ), d = Vertex( c + 1, r + 1 ), e = Vertex( c, r + 1 );
				made.Indices.AddRange( [a, b, d, a, d, e] );
			}
	}

	/// <summary>A block: its columns but those made apart.</summary>
	public Made Block( int bx, int by, Func<int, int, bool> apart )
	{
		var made = new Made();
		int c0 = bx * BlockColumns * ColumnCells, c1 = Math.Min( (bx + 1) * BlockColumns * ColumnCells, Cells );
		int r0 = by * BlockColumns * ColumnCells, r1 = Math.Min( (by + 1) * BlockColumns * ColumnCells, Cells );
		Plain( made, c0, c1, r0, r1, ( c, r ) => apart( c / ColumnCells, r / ColumnCells ) );
		return made;
	}

	/// <summary>The six tetrahedra of a cube, all round its diagonal from corner 0 to 7 (corner bits: 1 x, 2 y, 4 z), so that cubes side by side split their shared faces alike.</summary>
	static readonly int[] s_tetrahedra = [0, 1, 3, 7, 0, 1, 5, 7, 0, 2, 3, 7, 0, 2, 6, 7, 0, 4, 5, 7, 0, 4, 6, 7];

	/// <summary>A column made apart: its plain squares, and as voxels those a cut comes near, where the ground less the cuts is below 0 solid.</summary>
	/// <param name="cuts">The zone's: those that count here are picked out.</param>
	public Made Column( int cx, int cy, IReadOnlyList<Cut> cuts )
	{
		var made = new Made();
		var watch = System.Diagnostics.Stopwatch.StartNew();
		var (c0, c1) = Along( cx );
		var (r0, r1) = Along( cy );
		var near = cuts.Where( x => AcrossTo( c0, c1, r0, r1, x.Center ) < x.Radius + Counted ).ToList();
		// Which of its squares are voxels, and the box round them
		int across = c1 - c0;
		var voxels = new bool[across * (r1 - r0)];
		int vc0 = int.MaxValue, vc1 = int.MinValue, vr0 = int.MaxValue, vr1 = int.MinValue;
		for ( int r = r0; r < r1; r++ )
			for ( int c = c0; c < c1; c++ )
			{
				if ( !near.Any( x => AcrossTo( c, c + 1, r, r + 1, x.Center ) < x.Radius + Reach ) ) continue;
				voxels[(r - r0) * across + c - c0] = true;
				(vc0, vc1, vr0, vr1) = (Math.Min( vc0, c ), Math.Max( vc1, c + 1 ), Math.Min( vr0, r ), Math.Max( vr1, r + 1 ));
			}
		Plain( made, c0, c1, r0, r1, ( c, r ) => voxels[(r - r0) * across + c - c0] );
		if ( vc0 > vc1 ) return made;

		// Voxels' corners along x and y from the zone's corner; along z from the ground, from below the lowest ground or cut to above the highest ground
		int x0 = vc0 * Split, x1 = vc1 * Split, y0 = vr0 * Split, y1 = vr1 * Split;
		float low = float.MaxValue, high = float.MinValue;
		for ( int r = vr0; r <= vr1; r++ )
			for ( int c = vc0; c <= vc1; c++ )
			{
				low = MathF.Min( low, H( c, r ) );
				high = MathF.Max( high, H( c, r ) );
			}
		foreach ( var cut in near ) low = MathF.Min( low, cut.Center.z - cut.Radius );
		float size = Voxel;
		int z0 = (int)MathF.Floor( low / size ) - 1, z1 = (int)MathF.Ceiling( high / size ) + 1;
		int nx = x1 - x0 + 1, ny = y1 - y0 + 1, nz = z1 - z0 + 1;
		made.Samples = nx * ny * nz;

		var field = new float[made.Samples];
		var counted = new List<Cut>();
		for ( int j = 0; j < ny; j++ )
			for ( int i = 0; i < nx; i++ )
			{
				float x = (x0 + i) * size, y = (y0 + j) * size, height = HeightAtVoxel( x0 + i, y0 + j );
				counted.Clear();
				foreach ( var cut in near )
				{
					float dx = cut.Center.x - x, dy = cut.Center.y - y, within = cut.Radius + Counted;
					if ( dx * dx + dy * dy < within * within ) counted.Add( cut );
				}
				for ( int k = 0; k < nz; k++ )
				{
					float z = (z0 + k) * size, d = z - height;
					foreach ( var cut in counted )
					{
						float into = cut.Radius - Vector3.DistanceBetween( new Vector3( x, y, z ), cut.Center );
						if ( into > -Counted ) d = Joined( d, into ).Value;
					}
					// Never exactly on it, so that no corner is both
					field[(k * ny + j) * nx + i] = d == 0 ? 0.001f : d;
				}
			}
		LeaveOutFloating( field, nx, ny, nz, size );
		made.FieldMs = watch.Elapsed.TotalMilliseconds;
		watch.Restart();

		Vector3 Place( int n ) => new( (x0 + n % nx) * size, (y0 + n / nx % ny) * size, (z0 + n / (nx * ny)) * size );
		// A place on the surface: once for each edge between two samples, from the lower one so that columns side by side agree; at a sample if it is all but there
		var onEdges = new Dictionary<long, int>();
		int Add( long key, Vector3 at )
		{
			int n = made.Positions.Count;
			made.Positions.Add( at );
			made.Normals.Add( Facing( at, near ) );
			onEdges[key] = n;
			return n;
		}
		int OnEdge( int a, int b )
		{
			if ( a > b ) (a, b) = (b, a);
			float t = field[a] / (field[a] - field[b]);
			if ( t < Snap || t > 1 - Snap )
			{
				int at = t < Snap ? a : b;
				return onEdges.TryGetValue( -1 - at, out int there ) ? there : Add( -1 - at, Place( at ) );
			}
			long key = (long)a * made.Samples + b;
			if ( onEdges.TryGetValue( key, out int n ) ) return n;
			var pa = Place( a );
			return Add( key, pa + (Place( b ) - pa) * t );
		}
		void Triangle( int p, int q, int r, Vector3 outward )
		{
			if ( p == q || q == r || p == r ) return;
			var a = made.Positions[p];
			if ( Vector3.Dot( Vector3.Cross( made.Positions[q] - a, made.Positions[r] - a ), outward ) < 0 ) (q, r) = (r, q);
			made.Indices.AddRange( [p, q, r] );
		}

		int[] corner = new int[8], inside = new int[4], outside = new int[4];
		for ( int j = 0; j < ny - 1; j++ )
			for ( int i = 0; i < nx - 1; i++ )
			{
				if ( !voxels[((y0 + j) / Split - r0) * across + (x0 + i) / Split - c0] ) continue;
				for ( int k = 0; k < nz - 1; k++ )
				{
					int solid = 0;
					for ( int b = 0; b < 8; b++ )
					{
						corner[b] = ((k + (b >> 2)) * ny + j + (b >> 1 & 1)) * nx + i + (b & 1);
						if ( field[corner[b]] < 0 ) solid++;
					}
					if ( solid == 0 || solid == 8 ) continue;
					for ( int t = 0; t < 24; t += 4 )
					{
						int ins = 0, outs = 0;
						for ( int v = 0; v < 4; v++ )
						{
							int n = corner[s_tetrahedra[t + v]];
							if ( field[n] < 0 ) inside[ins++] = n;
							else outside[outs++] = n;
						}
						if ( ins == 0 || outs == 0 ) continue;
						// Toward the air: from the solid corners' middle to the others'
						var outward = Vector3.Zero;
						for ( int v = 0; v < outs; v++ ) outward += Place( outside[v] ) / outs;
						for ( int v = 0; v < ins; v++ ) outward -= Place( inside[v] ) / ins;
						if ( ins == 1 ) Triangle( OnEdge( inside[0], outside[0] ), OnEdge( inside[0], outside[1] ), OnEdge( inside[0], outside[2] ), outward );
						else if ( outs == 1 ) Triangle( OnEdge( outside[0], inside[0] ), OnEdge( outside[0], inside[1] ), OnEdge( outside[0], inside[2] ), outward );
						else
						{
							int a = OnEdge( inside[0], outside[0] ), b = OnEdge( inside[0], outside[1] ), c = OnEdge( inside[1], outside[1] ), d = OnEdge( inside[1], outside[0] );
							Triangle( a, b, c, outward );
							Triangle( a, c, d, outward );
						}
					}
				}
			}
		made.MeshMs = watch.Elapsed.TotalMilliseconds;
		return made;
	}

	/// <summary>
	/// The ground and a cut together, both below 0 solid: the higher of the two, but where they are within <see cref="Round"/> of each other more,
	/// which rounds the crease (a polynomial smooth maximum). How much of the cut's there is, from 0 to 1, for the normals.
	/// </summary>
	static (float Value, float Cut) Joined( float ground, float cut )
	{
		float share = Math.Clamp( 0.5f + 0.5f * (cut - ground) / Round, 0, 1 );
		return (MathX.Lerp( ground, cut, share ) + Round * share * (1 - share), share);
	}

	/// <summary>
	/// Makes air of solid samples that touch nothing reaching the box's sides or bottom (corners and edges count as touching): pieces a cut left
	/// floating. Samples on the box's sides are never changed, so columns side by side still agree; a piece across them stays.
	/// </summary>
	static void LeaveOutFloating( float[] field, int nx, int ny, int nz, float air )
	{
		var held = new bool[field.Length];
		var next = new Stack<int>();
		for ( int k = 0; k < nz; k++ )
			for ( int j = 0; j < ny; j++ )
				for ( int i = 0; i < nx; i++ )
				{
					int n = (k * ny + j) * nx + i;
					if ( field[n] >= 0 || (k > 0 && i > 0 && j > 0 && i < nx - 1 && j < ny - 1) ) continue;
					held[n] = true;
					next.Push( n );
				}
		while ( next.TryPop( out int n ) )
		{
			int i = n % nx, j = n / nx % ny, k = n / (nx * ny);
			for ( int dk = -1; dk <= 1; dk++ )
				for ( int dj = -1; dj <= 1; dj++ )
					for ( int di = -1; di <= 1; di++ )
					{
						int a = i + di, b = j + dj, c = k + dk;
						if ( a < 0 || b < 0 || c < 0 || a >= nx || b >= ny || c >= nz ) continue;
						int m = (c * ny + b) * nx + a;
						if ( held[m] || field[m] >= 0 ) continue;
						held[m] = true;
						next.Push( m );
					}
		}
		for ( int n = 0; n < field.Length; n++ )
			if ( field[n] < 0 && !held[n] ) field[n] = air;
	}

	/// <summary>Which way the surface faces at a place on it: the ground's way and the cuts' (into the sphere), blended as the field is.</summary>
	Vector3 Facing( Vector3 at, List<Cut> cuts )
	{
		float d = at.z - HeightAt( at.x, at.y );
		var facing = NormalAt( at.x, at.y );
		foreach ( var cut in cuts )
		{
			var inward = cut.Center - at;
			float into = cut.Radius - inward.Length;
			if ( into <= -Counted ) continue;
			(d, float share) = Joined( d, into );
			facing = Vector3.Lerp( facing, inward.LengthSquared > 1e-6f ? inward.Normal : Vector3.Up, share );
		}
		return facing.LengthSquared > 1e-6f ? facing.Normal : Vector3.Up;
	}
}
