namespace RfgMountTest;

/// <summary>A vehicle's tracks: links laid along a curve round its wheels, which go round as the ground goes by.</summary>
public sealed class VehicleTracks
{
	const float M = VehicleShape.M;
	/// <summary>How many straight pieces there are between two points of a curve.</summary>
	const int Pieces = 4;

	readonly VehicleShape _shape;
	readonly Model _link;
	readonly List<SceneObject>[] _links;
	readonly float[] _starts;

	public VehicleTracks( VehicleShape shape, Model link )
	{
		_shape = shape;
		_link = link;
		_links = new List<SceneObject>[shape.Tracks.Count];
		_starts = new float[shape.Tracks.Count];
		for ( int n = 0; n < _links.Length; n++ ) _links[n] = new();
	}

	public void Clear()
	{
		foreach ( var links in _links )
		{
			foreach ( var link in links ) link.Delete();
			links.Clear();
		}
	}

	public void Update( SceneWorld world, VehicleBones bones, Transform place, float delta )
	{
		for ( int n = 0; n < _links.Length; n++ ) Update( n, world, bones, place, delta );
	}

	void Update( int n, SceneWorld world, VehicleBones bones, Transform place, float delta )
	{
		var track = _shape.Tracks[n];
		if ( track.Points.Count < 3 || track.Link <= 0 ) return;
		// Its points move with the wheels they are at
		var points = new List<Vector3>();
		foreach ( var (bone, at) in track.Points )
		{
			var moved = at;
			if ( _shape.OnBone( bone ) is { } part ) moved += bones.Place( part ).Position - part.Place.Position;
			points.Add( moved );
		}

		var along = new List<Vector3>();
		var normals = new List<Vector3>();
		var lengths = new List<float>();
		float total = 0;
		for ( int p = 0; p <= points.Count; p++ )
			for ( int q = 0; q < Pieces && (p < points.Count || q == 0); q++ )
			{
				Curve( points, p, (float)q / Pieces, out var at, out var way );
				float length = along.Count > 0 ? at.Distance( along[^1] ) : 0;
				along.Add( at );
				normals.Add( Normal( way ) );
				lengths.Add( length );
				total += length;
			}

		var links = _links[n];
		if ( links.Count == 0 )
			for ( int k = (int)(total / track.Link); k > 0; k-- ) links.Add( new SceneObject( world, _link, place ) );
		if ( links.Count == 0 ) return;
		float space = total / links.Count;
		float by = bones.SpeedAt( track.Centre ) * M * delta / space;
		// So fast it would seem to stand still
		if ( MathF.Abs( by ) > 0.8f ) by = Game.Random.Float( 0.3f, 0.7f );
		_starts[n] += by;
		_starts[n] -= MathF.Floor( _starts[n] );

		float left = space * _starts[n];
		int piece = 1;
		foreach ( var link in links )
		{
			while ( piece < along.Count - 1 && left >= lengths[piece] ) left -= lengths[piece++];
			float part = lengths[piece] > 0 ? (left / lengths[piece]).Clamp( 0, 1 ) : 0;
			var up = Vector3.Lerp( normals[piece - 1], normals[piece], part ).Normal;
			var at = Vector3.Lerp( along[piece - 1], along[piece], part );
			link.Transform = place.ToWorld( new Transform( at, Rotation.LookAt( Vector3.Cross( up, Vector3.Right ), up ) ) );
			left += space;
		}
	}

	/// <summary>The outside of a curve that goes a way.</summary>
	static Vector3 Normal( Vector3 way ) => Vector3.Cross( Vector3.Right, way.Normal );

	/// <summary>A curve through points that are in a ring, some way from one to the next.</summary>
	static void Curve( List<Vector3> points, int from, float part, out Vector3 at, out Vector3 way )
	{
		int count = points.Count;
		Vector3 P( int n ) => points[((n % count) + count) % count];
		var (a, b, c, d) = (P( from ), P( from + 1 ), P( from + 2 ), P( from + 3 ));
		float t = part, t2 = t * t, t3 = t2 * t;
		at = 0.5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t2 + (3 * b - a - 3 * c + d) * t3);
		way = 0.5f * (c - a + 2 * (2 * a - 5 * b + 4 * c - d) * t + 3 * (3 * b - a - 3 * c + d) * t2);
	}
}
