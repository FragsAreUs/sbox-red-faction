using System.Diagnostics;
using System.Threading.Tasks;
using GeoMod.Guerrilla;

namespace RedFaction;

/// <summary>
/// The pieces of a broken building that lie still, or still stand, drawn as one model for each patch of ground: each piece drawn
/// alone costs a draw for each of its materials, again for depth and for each shadow, and thousands of them cost the renderer more
/// than all else. A heap remembers where each of its pieces was drawn; one that moves, fades or goes leaves it, drawn alone again
/// at once, and the heap is made again without it. What has lain still since the last look, a second before, joins. Heaps are
/// made a few a frame, those a piece left first: until then a heap still shows where that piece was. A model made in code isn't
/// drawn until its mesh has been made, some frames later, so a heap's new model is drawn out of sight for a while first: until it
/// takes over, what joins is still drawn alone beside the old model, and once a piece has left, the old model is gone and the
/// rest are drawn alone, not to show the piece that left where it was.
/// </summary>
public sealed partial class WorldBuilding
{
	sealed class Heap
	{
		/// <summary>Its pieces: what each is drawn with when it is drawn alone, and where that was when it joined.</summary>
		public readonly Dictionary<int, (SceneObject Drawn, Transform At)> Pieces = new();
		public SceneObject Drawn;
		/// <summary>Its next model, drawn out of sight till its mesh is made; and when it takes over.</summary>
		public SceneObject Next;
		public float ReadyAt;
	}

	readonly Dictionary<(int, int, int), Heap> _heaps = new();
	readonly Dictionary<int, (int, int, int)> _heapOf = new();
	PieceMeshes _meshes;
	bool _loadingMeshes;
	float _heapIn;
	/// <summary>Where each piece that rests but isn't in a heap was at the last look: it joins if it is still there at the next.</summary>
	Dictionary<int, Transform> _waitingAt = new();
	/// <summary>What is to join a heap, made a few a frame.</summary>
	readonly List<((int, int, int) Cell, List<int> Pieces)> _joins = new();
	/// <summary>Heaps a piece has left, to be made again; and which quarter of the heaps is looked over this frame.</summary>
	readonly HashSet<(int, int, int)> _left = new();
	int _heapTurn;
	/// <summary>The time all buildings have spent making heaps this frame, in milliseconds.</summary>
	static float _heapFrame;
	static double _heapSpent;

	/// <summary>How wide a patch of ground one heap covers, in metres; how often to look for what has come to rest, in seconds;
	/// how long all buildings together spend making heaps, in milliseconds a frame.</summary>
	const float HeapCell = 8, HeapEvery = 1, HeapBudget = 2;
	/// <summary>A heap's pieces are looked over every so many frames: a piece that starts to move is still for that long at most.</summary>
	const int HeapLook = 4;
	/// <summary>How long a heap's new model is drawn out of sight before it takes over, in seconds.</summary>
	const float HeapWarm = 2;

	async Task LoadMeshes()
	{
		_loadingMeshes = true;
		// A rock cut up by game code has none in the mount: its pieces are drawn one by one
		if ( Models is not null ) return;
		try
		{
			var meshes = await PieceMeshes.Load( $"{_path}/object_{_uid}.meshes" );
			if ( meshes is null ) Log.Warning( $"{_path}/object_{_uid}.meshes: none, its pieces are drawn one by one" );
			_meshes = meshes;
		}
		catch ( Exception e )
		{
			Log.Warning( $"{_path}/object_{_uid}.meshes: {e.Message}; its pieces are drawn one by one" );
		}
	}

	void UpdateHeaps( float delta )
	{
		if ( !Broken || _removed ) return;
		if ( _meshes is null )
		{
			if ( !_loadingMeshes ) _ = LoadMeshes();
			return;
		}
		using var slow = Slow.Time( "heaps" );

		// Out: what moved or went is drawn alone again; its heap is made again below
		if ( Time.Now != _heapFrame ) (_heapFrame, _heapSpent) = (Time.Now, 0);
		int turn = _heapTurn++, k = 0;
		foreach ( var (cell, heap) in _heaps )
		{
			if ( (k++ + turn) % HeapLook != 0 ) continue;
			List<int> leaving = null;
			foreach ( var (n, (drawn, at)) in heap.Pieces )
				if ( !Kept( n, drawn, at ) ) (leaving ??= new()).Add( n );
			if ( leaving is null ) continue;
			foreach ( int n in leaving )
			{
				var drawn = heap.Pieces[n].Drawn;
				heap.Pieces.Remove( n );
				_heapOf.Remove( n );
				if ( drawn.IsValid() ) drawn.RenderingEnabled = true;
			}
			_left.Add( cell );
		}

		// New models whose meshes are made by now take over
		foreach ( var heap in _heaps.Values )
		{
			if ( heap.Next is null || Time.Now < heap.ReadyAt ) continue;
			heap.Drawn?.Delete();
			(heap.Drawn, heap.Next) = (heap.Next, null);
			heap.Drawn.Transform = Place;
			foreach ( var (drawn, _) in heap.Pieces.Values )
				if ( drawn.IsValid() ) drawn.RenderingEnabled = false;
		}

		// As many heaps made as the frame has time for: first those left, then those joined
		while ( _left.Count > 0 && _heapSpent < HeapBudget )
		{
			var cell = _left.First();
			_left.Remove( cell );
			if ( _heaps.TryGetValue( cell, out var heap ) ) Timed( () => Make( cell, heap, null ) );
		}
		while ( _left.Count == 0 && _joins.Count > 0 && _heapSpent < HeapBudget )
		{
			var (cell, list) = _joins[^1];
			_joins.RemoveAt( _joins.Count - 1 );
			if ( !_heaps.TryGetValue( cell, out var heap ) ) _heaps[cell] = heap = new Heap();
			Timed( () => Make( cell, heap, list ) );
		}
		if ( _joins.Count > 0 || (_heapIn -= delta) > 0 ) return;
		_heapIn = HeapEvery;
		// What rests, isn't in a heap yet and hasn't moved since the last look: one that only seems to rest, jittering, would leave
		// its heap as soon as it joined, and the heap would be made twice
		var seen = new Dictionary<int, Transform>();
		Dictionary<(int, int, int), List<int>> joining = null;
		foreach ( var (n, drawn) in _pieces )
		{
			if ( _heapOf.ContainsKey( n ) || !drawn.IsValid() || !Resting( n ) ) continue;
			var now = drawn.Transform;
			if ( !_waitingAt.TryGetValue( n, out var then ) || !Same( now, then ) )
			{
				seen[n] = now;
				continue;
			}
			var at = now.Position / (HeapCell * M);
			var cell = ((int)MathF.Floor( at.x ), (int)MathF.Floor( at.y ), (int)MathF.Floor( at.z ));
			joining ??= new();
			if ( !joining.TryGetValue( cell, out var list ) ) joining[cell] = list = new();
			list.Add( n );
		}
		_waitingAt = seen;
		if ( joining is not null )
			foreach ( var (cell, list) in joining ) _joins.Add( (cell, list) );
	}

	static void Timed( Action make )
	{
		long start = Stopwatch.GetTimestamp();
		make();
		_heapSpent += (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
	}

	/// <summary>Whether a piece stands, or lies in a part that is asleep or held still.</summary>
	bool Resting( int piece )
	{
		int part = Structure.PartOf( piece );
		if ( part == 0 ) return true;
		if ( part == Structure.Gone || ChunkOf( part ) is not { } chunk || !chunk.Body.IsValid() ) return false;
		return chunk.Going <= 0 && (chunk.Held || chunk.Body.Sleeping);
	}

	/// <summary>Whether a piece in a heap is still drawn with the same thing, where it was.</summary>
	bool Kept( int piece, SceneObject drawn, Transform at ) =>
		_pieces.TryGetValue( piece, out var now ) && now == drawn && drawn.IsValid() && Same( drawn.Transform, at );

	/// <summary>Within about 5 cm and 2 degrees: what a piece at rest creeps when something nudges it awake for a moment; in rubble the
	/// eye doesn't tell it, and each heap made again costs.</summary>
	static bool Same( Transform a, Transform b ) =>
		(a.Position - b.Position).LengthSquared < 4 && (a.Rotation.Forward - b.Rotation.Forward).LengthSquared < 0.0012f
		&& (a.Rotation.Up - b.Rotation.Up).LengthSquared < 0.0012f && a.Scale == b.Scale;

	/// <summary>Makes a heap again: without what left it, with what joins it.</summary>
	void Make( (int, int, int) cell, Heap heap, List<int> joining )
	{
		foreach ( var (n, (drawn, at)) in heap.Pieces.ToList() )
		{
			if ( Kept( n, drawn, at ) ) continue;
			heap.Pieces.Remove( n );
			_heapOf.Remove( n );
			if ( drawn.IsValid() ) drawn.RenderingEnabled = true;
		}
		if ( joining is not null )
			foreach ( int n in joining )
				if ( _pieces.TryGetValue( n, out var drawn ) && Fits( n ) )
				{
					heap.Pieces[n] = (drawn, drawn.Transform);
					_heapOf[n] = cell;
				}

		heap.Next?.Delete();
		heap.Next = null;
		// Made again because a piece left: the old model would still show it, so the rest are drawn alone till the new one takes over
		if ( joining is null || heap.Pieces.Count == 0 )
		{
			heap.Drawn?.Delete();
			heap.Drawn = null;
			foreach ( var (drawn, _) in heap.Pieces.Values )
				if ( drawn.IsValid() ) drawn.RenderingEnabled = true;
		}
		if ( heap.Pieces.Count == 0 )
		{
			_heaps.Remove( cell );
			return;
		}

		var meshes = new Dictionary<Material, (List<SurfaceVertex> Vertices, List<int> Indices)>();
		foreach ( var (n, (_, at)) in heap.Pieces )
		{
			var materials = _pieceModels[n].Materials;
			var parts = _meshes.Pieces[n];
			var place = Place.ToLocal( at );
			for ( int k = 0; k < parts.Count; k++ )
			{
				if ( !meshes.TryGetValue( materials[k], out var mesh ) ) meshes[materials[k]] = mesh = (new(), new());
				int first = mesh.Vertices.Count;
				foreach ( var v in parts[k].Vertices )
				{
					var along = place.Rotation * new Vector3( v.Tangent.x, v.Tangent.y, v.Tangent.z );
					mesh.Vertices.Add( v with
					{
						Position = place.PointToWorld( v.Position ),
						Normal = place.Rotation * v.Normal,
						Tangent = new Vector4( along.x, along.y, along.z, v.Tangent.w ),
					} );
				}
				foreach ( int index in parts[k].Indices ) mesh.Indices.Add( first + index );
			}
		}
		var builder = Model.Builder.WithName( $"{_path}/heap_{_uid}_{cell.Item1}_{cell.Item2}_{cell.Item3}" );
		foreach ( var (material, (vertices, indices)) in meshes )
		{
			var mesh = new Mesh( material );
			mesh.CreateVertexBuffer<SurfaceVertex>( vertices.Count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
			builder.AddMesh( mesh );
		}
		heap.Next = new SceneObject( Scene.SceneWorld, builder.Create(), new Transform( Vector3.Down * OutOfSight ) );
		heap.ReadyAt = Time.Now + HeapWarm;
	}

	/// <summary>Whether a piece's meshes are there and match its model's materials; else it is drawn alone.</summary>
	bool Fits( int piece ) =>
		piece < _meshes.Pieces.Length && _meshes.Pieces[piece].Count > 0 && _pieceModels.GetValueOrDefault( piece ) is { } model
		&& model.Materials.Length == _meshes.Pieces[piece].Count;

	void RemoveHeaps()
	{
		foreach ( var heap in _heaps.Values )
		{
			heap.Drawn?.Delete();
			heap.Next?.Delete();
		}
		_heaps.Clear();
		_heapOf.Clear();
		_joins.Clear();
		_left.Clear();
	}
}
