using System.Runtime.InteropServices;

namespace RfgMountTest;

/// <summary>
/// A pane that shattered, by Guerrilla's rules: rings of triangles round where it was hit, cut to the pane, each flying off on its own. Lengths are metres,
/// from the piece's centre, turned as the world is.
/// </summary>
public sealed class GlassShards
{
	const float M = 39.37f;
	/// <summary>How long they are seen, how many there are of a pane, and how many of all.</summary>
	const float Lasts = 5;
	const int MostOfOne = 300, MostOfAll = 750, MostPanes = 20;
	const int Rings = 50, Corners = 10, Hole = 5;
	const float Growth = 2.2f, Least = 0.05f;
	const float SlowestWay = 1.3f, FastestWay = 100, SlowestTurn = 1, Gravity = 8, Damping = 0.15f, AlongWay = 0.2f;

	/// <summary>A vertex as rfg_surface.shader reads it.</summary>
	[StructLayout( LayoutKind.Sequential )]
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord( 0 )] public Vector2 Uv0;
		[VertexLayout.TexCoord( 1 )] public Vector2 Uv1;
		[VertexLayout.TexCoord( 4 )] public Vector2 Uv2;
	}

	struct Shard
	{
		public Vector2 A, B, C;
		public Vector3 Centre, Velocity, Axis;
		/// <summary>Degrees a second.</summary>
		public float Turn;
		/// <summary>Where it flies from since when; how far it is then.</summary>
		public Vector3 From, At;
		public float Since;
		/// <summary>It lies somewhere, turned like this.</summary>
		public bool Lies;
		public Rotation Lying;
		/// <summary>It goes with the one before it.</summary>
		public bool Joined;
	}

	static readonly List<GlassShards> s_all = new();

	readonly List<Shard> _shards = new();
	readonly List<Vertex> _vertices = new();
	readonly Vector3 _centre;
	Vector3 _normal, _across, _up;
	Vector2 _least, _most;
	float _thick, _depth, _time;
	int _next;
	Scene _scene;
	GpuBuffer<Vertex> _buffer;
	GpuBuffer<int> _indices;
	SceneCustomObject _drawn;

	GlassShards( Vector3 centre ) => _centre = centre;

	/// <summary>Shatters a pane.</summary>
	/// <param name="place">Where its piece is.</param>
	/// <param name="hull">Its corners, from there, in s&amp;box's units.</param>
	/// <param name="at">Where it is hit.</param>
	/// <param name="push">What it is hit with, in kilograms × metres a second.</param>
	public static void Shatter( Scene scene, Transform place, List<Vector3> hull, Material material, Vector3 at, Vector3 push )
	{
		s_all.RemoveAll( x => !x._drawn.IsValid() );
		if ( material is null || s_all.Count >= MostPanes ) return;
		var made = new GlassShards( place.Position );
		var corners = hull.Select( x => place.Rotation * (x * place.Scale) / M ).ToList();
		if ( !made.SetPane( corners, out var pane ) ) return;
		made.Cut( pane, (at - place.Position) / M );
		if ( made._shards.Count == 0 ) return;
		made.Push( (at - place.Position) / M, push );
		made._scene = scene;
		made.Draw( scene, material );
		s_all.Add( made );
	}

	/// <summary>The pane's plane is across where it is thinnest.</summary>
	bool SetPane( List<Vector3> corners, out List<Vector2> pane )
	{
		pane = null;
		_thick = float.MaxValue;
		int most = Math.Min( corners.Count, 24 );
		for ( int a = 0; a < most; a++ )
			for ( int b = a + 1; b < most; b++ )
				for ( int c = b + 1; c < most; c++ )
				{
					var cross = Vector3.Cross( corners[b] - corners[a], corners[c] - corners[a] );
					if ( cross.Length < 1e-4f ) continue;
					var normal = cross.Normal;
					float low = float.MaxValue, high = float.MinValue;
					foreach ( var corner in corners )
					{
						float along = corner.Dot( normal );
						low = MathF.Min( low, along );
						high = MathF.Max( high, along );
					}
					if ( high - low >= _thick - 1e-5f ) continue;
					_thick = high - low;
					_depth = (low + high) / 2;
					_normal = normal;
				}
		if ( _thick == float.MaxValue ) return false;
		_across = Vector3.Cross( MathF.Abs( _normal.z ) > 0.9f ? Vector3.Forward : Vector3.Up, _normal ).Normal;
		_up = Vector3.Cross( _normal, _across );
		pane = Around( corners.Select( OnPane ).ToList() );
		if ( pane.Count < 3 ) return false;
		(_least, _most) = (pane[0], pane[0]);
		foreach ( var corner in pane )
		{
			_least = Vector2.Min( _least, corner );
			_most = Vector2.Max( _most, corner );
		}
		return true;
	}

	Vector2 OnPane( Vector3 at ) => new( at.Dot( _across ), at.Dot( _up ) );
	Vector3 OffPane( Vector2 at ) => _across * at.x + _up * at.y;

	static float Side( Vector2 from, Vector2 to, Vector2 at ) => (to.x - from.x) * (at.y - from.y) - (to.y - from.y) * (at.x - from.x);

	/// <summary>The outermost of some places, anticlockwise.</summary>
	static List<Vector2> Around( List<Vector2> places )
	{
		var sorted = places.OrderBy( x => x.x ).ThenBy( x => x.y ).ToList();
		var half = new List<Vector2>();
		var found = new List<Vector2>();
		for ( int round = 0; round < 2; round++ )
		{
			half.Clear();
			foreach ( var at in sorted )
			{
				while ( half.Count > 1 && Side( half[^2], half[^1], at ) <= 1e-6f ) half.RemoveAt( half.Count - 1 );
				half.Add( at );
			}
			if ( half.Count > 0 ) half.RemoveAt( half.Count - 1 );
			found.AddRange( half );
			sorted.Reverse();
		}
		return found;
	}

	/// <summary>Rings round where it is hit, the further the wider, until one is round all of it; each two of them make a ring of triangles.</summary>
	void Cut( List<Vector2> pane, Vector3 hit )
	{
		var at = Vector2.Max( _least, Vector2.Min( _most, OnPane( hit ) ) );
		var rings = new List<Vector2[]>();
		float t = 0;
		for ( bool done = false; !done && rings.Count < Rings; )
		{
			float radius = MathF.Pow( t, Growth );
			t += 0.1f + Game.Random.Float( -0.025f, 0.025f );
			var ring = new Vector2[Corners];
			for ( int n = 0; n < Corners; n++ )
			{
				float angle = MathF.PI * 2 * n / Corners + Game.Random.Float( -0.22f, 0.22f );
				ring[n] = at + new Vector2( MathF.Sin( angle ), MathF.Cos( angle ) ) * (Least + radius * 0.9f);
			}
			rings.Add( ring );
			done = pane.All( x => x.Distance( at ) < radius );
		}

		int others = s_all.Sum( x => x._shards.Count );
		var cut = new List<Shard>();
		for ( int n = 1; n + 1 < rings.Count; n++ )
		{
			// What is nearest to where it is hit goes to dust
			if ( n < Hole ) continue;
			for ( int k = 0; k < Corners; k++ )
			{
				int next = (k + 1) % Corners;
				var (a, b, c, d) = (rings[n][k], rings[n + 1][k], rings[n + 1][next], rings[n][next]);
				bool other = Game.Random.Int( 0, 1 ) == 1;
				Add( pane, a, b, other ? d : c, others, cut );
				if ( other ) Add( pane, b, c, d, others, cut );
				else Add( pane, a, c, d, others, cut );
			}
		}
		_shards.AddRange( cut.Take( MostOfOne - _shards.Count ) );
	}

	/// <summary>Adds a triangle, or what is left of it inside the pane.</summary>
	void Add( List<Vector2> pane, Vector2 a, Vector2 b, Vector2 c, int others, List<Shard> cut )
	{
		int all = others + _shards.Count + cut.Count;
		if ( all >= MostOfAll || all > MostOfAll / 2 && Game.Random.Int( 0, 1 ) == 1 ) return;
		var left = new List<Vector2> { a, b, c };
		bool whole = true;
		for ( int n = 0; n < pane.Count && left.Count > 2; n++ )
		{
			var (from, to) = (pane[n], pane[(n + 1) % pane.Count]);
			var inside = new List<Vector2>();
			for ( int k = 0; k < left.Count; k++ )
			{
				var (one, two) = (left[k], left[(k + 1) % left.Count]);
				float first = Side( from, to, one ), second = Side( from, to, two );
				if ( first >= 0 ) inside.Add( one );
				else whole = false;
				if ( first * second < 0 ) inside.Add( one + (two - one) * (first / (first - second)) );
			}
			left = inside;
		}
		for ( int n = 1; n + 1 < left.Count; n++ )
		{
			var shard = new Shard { A = left[0], B = left[n], C = left[n + 1] };
			float side = Side( shard.A, shard.B, shard.C );
			if ( MathF.Abs( side ) < 1e-5f ) continue;
			if ( side < 0 ) (shard.B, shard.C) = (shard.C, shard.B);
			(whole ? _shards : cut).Add( shard );
		}
	}

	void Push( Vector3 hit, Vector3 push )
	{
		float size = push.Length;
		var way = size > 0.01f ? push / size : _normal;
		if ( size <= 0.01f ) size = 40;
		// Most of it goes the way the pane faces
		var force = _normal * (1 - AlongWay) * (way.Dot( _normal ) < 0 ? -1 : 1) + way * AlongWay;
		size = (force.Length * size / 100).Clamp( SlowestWay, FastestWay );
		way = force.Normal;
		for ( int n = 0; n < _shards.Count; n++ )
		{
			var shard = _shards[n];
			var centre = OffPane( (shard.A + shard.B + shard.C) / 3 ) + _normal * _depth;
			shard.Centre = centre;
			if ( n > 0 && !_shards[n - 1].Joined && SharesSide( shard, _shards[n - 1] ) )
			{
				var before = _shards[n - 1];
				shard.Joined = true;
				(shard.Velocity, shard.Turn) = (before.Velocity, before.Turn);
				shard.Centre = before.Centre = (before.Centre + centre) / 2;
				shard.Axis = before.Axis = shard.Centre.Normal;
				_shards[n - 1] = before;
				_shards[n] = shard;
				continue;
			}
			float varies = Game.Random.Float( -1, 1 );
			var to = centre - hit;
			float away = to.Length;
			float falls = MathF.Min( FastestWay, 1 / MathF.Max( away * away, 1e-6f ) );
			float outwards = (away / size * (1 + 0.15f * varies)).Clamp( 0, 1 );
			var velocity = Vector3.Lerp( way, to.Normal, outwards ) * size * falls;
			float speed = velocity.Length.Clamp( SlowestWay, FastestWay );
			shard.Velocity = velocity.Normal * speed;
			speed = MathF.Max( SlowestTurn, speed );
			shard.Turn = speed * (1 + (varies * 0.5f + 0.5f) * 0.15f) * 100;
			shard.Axis = centre.Normal;
			_shards[n] = shard;
		}
	}

	static bool SharesSide( Shard one, Shard other )
	{
		int same = 0;
		foreach ( var a in new[] { one.A, one.B, one.C } )
			foreach ( var b in new[] { other.A, other.B, other.C } )
				if ( a.Distance( b ) < 1e-4f ) same++;
		return same > 1;
	}

	void Draw( Scene scene, Material material )
	{
		Place();
		var indices = new List<int>();
		for ( int n = 0; n < _vertices.Count; n += Each )
		{
			void Triangle( int a, int b, int c ) { indices.Add( n + a ); indices.Add( n + b ); indices.Add( n + c ); }
			Triangle( 0, 1, 2 );
			Triangle( 5, 4, 3 );
			for ( int side = 6; side < Each; side += 4 )
			{
				Triangle( side, side + 2, side + 1 );
				Triangle( side + 1, side + 2, side + 3 );
			}
		}
		// Not a Mesh: s&box's new renderer takes no notice of what is set in one later
		_buffer = new GpuBuffer<Vertex>( _vertices.Count, GpuBuffer.UsageFlags.Vertex );
		_buffer.SetData( _vertices );
		_indices = new GpuBuffer<int>( indices.Count, GpuBuffer.UsageFlags.Index );
		_indices.SetData( indices );
		_drawn = new SceneCustomObject( scene.SceneWorld ) { Bounds = BBox.FromPositionAndSize( _centre, 200 * M ) };
		_drawn.RenderOverride = _ =>
		{
			if ( _buffer.IsValid() ) Graphics.Draw( _buffer, _indices, material );
		};
	}

	/// <summary>A shard's vertices: its front, its back and three sides.</summary>
	const int Each = 18;

	static float Flown( float time ) => (MathF.Pow( Damping, time ) - 1) / MathF.Log( Damping );

	/// <summary>How far from where it was in the pane a shard has got.</summary>
	Vector3 Moved( in Shard shard )
	{
		if ( shard.Lies ) return shard.From;
		float time = _time - shard.Since;
		return shard.From + shard.Velocity * Flown( time ) + Vector3.Down * Gravity * 0.5f * time * time;
	}

	/// <summary>The shards come down on what is under them, and don't go through walls. A third of them are looked at each time: that Guerrilla's fall through
	/// is this game's one change to its glass.</summary>
	void Land()
	{
		_next = (_next + 1) % 3;
		for ( int n = 0; n < _shards.Count; n++ )
		{
			var shard = _shards[n];
			if ( shard.Lies ) continue;
			if ( shard.Joined && n > 0 )
			{
				var before = _shards[n - 1];
				(shard.From, shard.At, shard.Since, shard.Velocity, shard.Lies, shard.Lying) = (before.From, before.At, before.Since, before.Velocity, before.Lies, before.Lying);
				_shards[n] = shard;
				continue;
			}
			if ( n % 3 != _next ) continue;
			var to = Moved( shard );
			var from = _centre + (shard.Centre + shard.At) * M;
			var hit = _scene.Trace.Ray( from, _centre + (shard.Centre + to) * M ).IgnoreDynamic().WithoutTags( "player" ).Run();
			shard.At = to;
			if ( hit.Hit && !hit.StartedSolid )
			{
				shard.From = shard.At = (hit.HitPosition - _centre) / M + hit.Normal * (_thick / 2 + 0.005f) - shard.Centre;
				shard.Since = _time;
				shard.Lies = hit.Normal.z > 0.6f;
				if ( shard.Lies ) shard.Lying = Flat( hit.Normal );
				else shard.Velocity = Vector3.Reflect( shard.Velocity, hit.Normal ) * 0.1f;
			}
			_shards[n] = shard;
		}
	}

	/// <summary>The turn from how the pane was to how something lies.</summary>
	Rotation Flat( Vector3 up )
	{
		var normal = _normal.Dot( up ) < 0 ? -_normal : _normal;
		var axis = Vector3.Cross( normal, up );
		return axis.Length < 1e-4f ? Rotation.Identity : Rotation.FromAxis( axis.Normal, MathF.Acos( normal.Dot( up ).Clamp( -1, 1 ) ).RadianToDegree() );
	}

	/// <summary>Sets the vertices for where the shards have got to.</summary>
	void Place()
	{
		_vertices.Clear();
		float flown = Flown( _time );
		var size = Vector2.Max( _most - _least, new Vector2( 0.01f ) );
		foreach ( var shard in _shards )
		{
			// About a way through its middle from the pane's
			var turn = shard.Lies ? shard.Lying : Rotation.FromAxis( shard.Axis, shard.Turn * flown );
			var middle = shard.Centre + Moved( shard );
			void Add( Vector2 corner, float depth, Vector3 normal, Vector3 along )
			{
				var uv = (corner - _least) / size;
				uv.y = 1 - uv.y;
				var tangent = turn * along;
				_vertices.Add( new Vertex
				{
					Position = _centre + (middle + turn * (OffPane( corner ) + _normal * (_depth + depth) - shard.Centre)) * M,
					Normal = turn * normal,
					Tangent = new Vector4( tangent.x, tangent.y, tangent.z, 1 ),
					Uv0 = uv,
					Uv1 = uv,
					Uv2 = uv,
				} );
			}
			float half = _thick / 2;
			Vector2 a = shard.A, b = shard.B, c = shard.C;
			Add( a, half, _normal, _across );
			Add( b, half, _normal, _across );
			Add( c, half, _normal, _across );
			Add( a, -half, -_normal, -_across );
			Add( b, -half, -_normal, -_across );
			Add( c, -half, -_normal, -_across );
			void Edge( Vector2 from, Vector2 to )
			{
				var along = OffPane( to - from ).Normal;
				var normal = Vector3.Cross( along, _normal );
				Add( from, half, normal, along );
				Add( to, half, normal, along );
				Add( from, -half, normal, along );
				Add( to, -half, normal, along );
			}
			Edge( a, b );
			Edge( b, c );
			Edge( c, a );
		}
	}

	/// <summary>Takes them all away: what is static would keep their scene.</summary>
	public static void Clear()
	{
		foreach ( var one in s_all ) one.Remove();
		s_all.Clear();
	}

	void Remove()
	{
		if ( _drawn.IsValid() ) _drawn.Delete();
		_buffer.Dispose();
		_indices.Dispose();
	}

	/// <summary>Moves them all on.</summary>
	public static void Update( float delta )
	{
		for ( int n = s_all.Count - 1; n >= 0; n-- )
		{
			var one = s_all[n];
			one._time += delta;
			if ( one._time < Lasts && one._drawn.IsValid() )
			{
				one.Land();
				one.Place();
				one._buffer.SetData( one._vertices );
				continue;
			}
			one.Remove();
			s_all.RemoveAt( n );
		}
	}
}
