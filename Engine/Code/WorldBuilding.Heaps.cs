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
/// takes over, what joins is still drawn alone beside the old model, and once a piece has left, the old model is gone (a moment
/// after, <see cref="HandOver"/>) and the rest are drawn alone, not to show the piece that left where it was.
/// Heaps that have lain still a while are drawn together a block of them at a time (ours): a heap costs a draw for each of its
/// materials, and a building's rubble lay in tens of heaps of much the same materials. Their own models are kept, not drawn: once
/// one of them changes, the block is gone and they are drawn again at once. A model's mesh can't be changed once it is made.
/// Ours: once a heap's model draws its pieces, their own objects are let go of (<see cref="LetGoOfPieces"/>): each kept switched off cost the
/// renderer every frame (about 50 ns; 10,000 in a town's rubble) and didn't keep its mesh either (s&amp;box frees a model nothing draws
/// after 10 s, hidden or not). Whether such a piece is still where it was is worked out from its part (<see cref="WhereNow"/>), and one
/// drawn alone again is made anew there (<see cref="Show"/>).
/// </summary>
public sealed partial class WorldBuilding
{
	sealed class Heap
	{
		/// <summary>Its pieces: what each is drawn with when it is drawn alone (null once let go of), and where that was when it joined.</summary>
		public readonly Dictionary<int, (SceneObject Drawn, Transform At)> Pieces = new();
		public SceneObject Drawn;
		/// <summary>Its next model, drawn out of sight till its mesh is made; and when it takes over.</summary>
		public SceneObject Next;
		public float ReadyAt;
		/// <summary>How often it has been made: a model made for an earlier one is thrown away.</summary>
		public int Made;
		/// <summary>When its model took over; and the block it is drawn in, if any.</summary>
		public float Since;
		public Block In;
	}

	/// <summary>Heaps that lay still, drawn as one model (ours).</summary>
	sealed class Block
	{
		public (int, int, int) Key;
		public readonly List<Heap> Heaps = new();
		public SceneObject Drawn, Next;
		public float ReadyAt;
		public int Made;
	}

	/// <summary>One material's part of a heap, put together on another thread.</summary>
	sealed record Merged( Material Material, SurfaceVertex[] Vertices, int[] Indices, BBox Bounds );

	/// <summary>Heaps being put together on other threads, and how many at most (ours).</summary>
	static int s_making;
	const int MostMaking = 2;

	readonly Dictionary<(int, int, int), Heap> _heaps = new();
	readonly Dictionary<(int, int, int), Block> _blocks = new();
	readonly Dictionary<(int, int, int), List<Heap>> _still = new();
	readonly Dictionary<int, (int, int, int)> _heapOf = new();
	PieceMeshes _meshes;
	bool _loadingMeshes;
	float _heapIn;
	/// <summary>Pieces whose objects are let go of or drawn again, looked at one heap at a time; where loose parts are this frame.</summary>
	readonly List<int> _letGo = new();
	readonly Dictionary<Chunk, Transform> _bodyAt = new();
	float _bodyAtFrame = -1;
	/// <summary>Where each piece that rests but isn't in a heap was at the last look: it joins if it is still there at the next.</summary>
	Dictionary<int, Transform> _waitingAt = new();
	/// <summary>What is to join a heap, made a few a frame.</summary>
	readonly List<((int, int, int) Cell, List<int> Pieces)> _joins = new();
	/// <summary>Heaps a piece has left, to be made again, with when one last left; and which quarter of the heaps is looked over this frame.</summary>
	readonly Dictionary<(int, int, int), float> _left = new();
	readonly List<(int, int, int)> _quiet = new();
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
	/// <summary>
	/// How long no piece may have left a heap before it is made again, in seconds (ours): while a building comes down its pieces leave
	/// one after the other, and each heap made again for each cost hundreds of megabytes a second, and the collections they bring.
	/// </summary>
	const float HeapQuiet = 2;
	/// <summary>How many heaps wide a block is; how long a heap has lain still before it is drawn in one, in seconds (ours).</summary>
	const int BlockCells = 4;
	const float BlockQuiet = 5;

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

	/// <summary>
	/// Whether the pieces of broken buildings are drawn in heaps (ours); off, each building's pieces are drawn alone again, for measuring.
	/// Made for Source 2's renderer, where each piece drawn alone cost the CPU its draws, they still pay under Borealis: round three towers
	/// that came down, 10,400 pieces in 276 heaps, frames took 9.3 ms with them and 22 ms without, 12 ms of it waiting on its render thread
	/// for 10,000 more objects, its GPU time 3.1 ms and 6.2; heaps cost 1.1 ms a frame.
	/// </summary>
	[ConVar( "rfg_heaps" )]
	public static bool HeapsDrawn { get; set; } = true;

	void UpdateHeaps( float delta )
	{
		if ( !Broken || _removed ) return;
		if ( !HeapsDrawn )
		{
			if ( _heaps.Count > 0 || _blocks.Count > 0 )
			{
				foreach ( var heap in _heaps.Values ) ShowAll( heap );
				RemoveHeaps();
			}
			return;
		}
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
				if ( !Unmoved( n, drawn ) && !Kept( n, drawn, at ) ) (leaving ??= new()).Add( n );
			if ( leaving is null ) continue;
			foreach ( int n in leaving )
			{
				var drawn = heap.Pieces[n].Drawn;
				heap.Pieces.Remove( n );
				_heapOf.Remove( n );
				Show( n, drawn );
			}
			// Its model would still show what left: the rest are drawn alone till it is made again, once none has left for a while
			Scatter( heap );
			_left[cell] = Time.Now;
		}

		// New models whose meshes are made by now take over
		foreach ( var heap in _heaps.Values )
		{
			if ( heap.Next is null || Time.Now < heap.ReadyAt ) continue;
			Unblock( heap );
			heap.Drawn?.Delete();
			(heap.Drawn, heap.Next, heap.Since) = (heap.Next, null, Time.Now);
			heap.Drawn.Transform = Place;
			LetGoOfPieces( heap );
		}
		foreach ( var block in _blocks.Values )
		{
			if ( block.Next is null || Time.Now < block.ReadyAt ) continue;
			block.Drawn?.Delete();
			(block.Drawn, block.Next) = (block.Next, null);
			block.Drawn.Transform = Place;
			foreach ( var heap in block.Heaps )
				if ( heap.Drawn.IsValid() ) heap.Drawn.RenderingEnabled = false;
		}

		// As many heaps made as the frame has time for: first those left, then those joined
		_quiet.Clear();
		foreach ( var (cell, at) in _left )
			if ( Time.Now - at >= HeapQuiet ) _quiet.Add( cell );
		foreach ( var cell in _quiet )
		{
			if ( _heapSpent >= HeapBudget || s_making >= MostMaking ) break;
			if ( _heaps.TryGetValue( cell, out var heap ) ) MakeTimed( cell, heap, null );
			else _left.Remove( cell );
		}
		for ( int j = _joins.Count - 1; j >= 0 && _heapSpent < HeapBudget && s_making < MostMaking; j-- )
		{
			var (cell, list) = _joins[j];
			// One a piece has just left waits till it is quiet
			if ( _left.ContainsKey( cell ) ) continue;
			_joins.RemoveAt( j );
			if ( !_heaps.TryGetValue( cell, out var heap ) ) _heaps[cell] = heap = new Heap();
			MakeTimed( cell, heap, list );
		}
		if ( _joins.Count > 0 || (_heapIn -= delta) > 0 ) return;
		_heapIn = HeapEvery;
		MakeBlock();
		// What rests, isn't in a heap yet and hasn't moved since the last look: one that only seems to rest, jittering, would leave
		// its heap as soon as it joined, and the heap would be made twice
		var seen = new Dictionary<int, Transform>();
		Dictionary<(int, int, int), List<int>> joining = null;
		foreach ( var (n, drawn) in _pieces )
		{
			// One that can't be put in a heap would join again at each look, and its heap be made again each time
			if ( _heapOf.ContainsKey( n ) || !drawn.IsValid() || !Resting( n ) || !Fits( n ) ) continue;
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

	void MakeTimed( (int, int, int) cell, Heap heap, List<int> joining )
	{
		long start = Stopwatch.GetTimestamp();
		Make( cell, heap, joining );
		_heapSpent += (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
	}

	/// <summary>Its model gone, and any being made thrown away: its pieces drawn alone.</summary>
	void Scatter( Heap heap )
	{
		Unblock( heap );
		HandOver( heap.Drawn );
		heap.Next?.Delete();
		(heap.Drawn, heap.Next) = (null, null);
		heap.Made++;
		ShowAll( heap );
	}

	/// <summary>Lets go of the objects its pieces were drawn with alone, now that its model draws them (ours).</summary>
	void LetGoOfPieces( Heap heap )
	{
		_letGo.Clear();
		foreach ( var (n, (drawn, _)) in heap.Pieces )
			if ( drawn is not null ) _letGo.Add( n );
		foreach ( int n in _letGo )
		{
			var (drawn, at) = heap.Pieces[n];
			if ( _pieces.TryGetValue( n, out var now ) && now == drawn ) _pieces.Remove( n );
			if ( drawn.IsValid() ) drawn.Delete();
			heap.Pieces[n] = (null, at);
		}
	}

	/// <summary>Its pieces drawn alone again, where they are.</summary>
	void ShowAll( Heap heap )
	{
		_letGo.Clear();
		_letGo.AddRange( heap.Pieces.Keys );
		foreach ( int n in _letGo )
		{
			var (drawn, at) = heap.Pieces[n];
			var shown = Show( n, drawn );
			if ( shown != drawn ) heap.Pieces[n] = (shown, at);
		}
	}

	/// <summary>A piece drawn alone again: its object switched on, or, let go of, made again where it is now (ours). What draws it; null for none.</summary>
	SceneObject Show( int n, SceneObject drawn )
	{
		if ( drawn is not null )
		{
			if ( drawn.IsValid() ) drawn.RenderingEnabled = true;
			// Its part puts it where it is again
			_drawings++;
			return drawn;
		}
		if ( _pieces.TryGetValue( n, out var there ) ) return there;
		if ( WhereNow( n, true ) is not { } at || Draw( _pieceModels.GetValueOrDefault( n ), at ) is not { } made ) return null;
		_pieces[n] = made;
		return made;
	}

	/// <summary>
	/// Where a piece is drawn now as its part has it: where the building has it while it stands, else as its loose part lies. Null if it is
	/// gone, or its part fades and <paramref name="fading"/> isn't asked for (ours, for pieces in a heap whose objects were let go of).
	/// </summary>
	Transform? WhereNow( int piece, bool fading = false )
	{
		int part = Structure.PartOf( piece );
		if ( part == 0 ) return Place.ToWorld( new Transform( File.Pieces[piece].Centre ) );
		if ( part == Structure.Gone || ChunkOf( part ) is not { } chunk || !chunk.Body.IsValid() || chunk.Going > 0 && !fading ) return null;
		// Each loose part's place read once a frame: many pieces lie in one
		if ( _bodyAtFrame != Time.Now )
		{
			_bodyAtFrame = Time.Now;
			_bodyAt.Clear();
		}
		if ( !_bodyAt.TryGetValue( chunk, out var place ) ) _bodyAt[chunk] = place = chunk.Body.Transform;
		return place.ToWorld( new Transform( File.Pieces[piece].Centre ) );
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
	bool Kept( int piece, SceneObject drawn, Transform at ) => drawn is null
		? !_pieces.ContainsKey( piece ) && WhereNow( piece ) is { } where && Same( where, at )
		: _pieces.TryGetValue( piece, out var now ) && now == drawn && drawn.IsValid() && Same( drawn.Transform, at );

	/// <summary>A look at a heap comes round to it in so many frames (HeapLook), more if heaps come and go: what has lain longer was looked at since.</summary>
	const int LookedSince = HeapLook * 8;

	/// <summary>
	/// Whether a piece of a heap whose object was let go of can't have moved, its body not asked (ours: of 28,000 pieces in heaps in a town's
	/// rubble 27,000 stood or lay in parts held still, and asking each part's body where it was cost 3.5 to 5 ms a frame): one that stands,
	/// where the building is, or lies in a part held still that has lain since a look found it where it was (Chunk.Lies).
	/// </summary>
	bool Unmoved( int piece, SceneObject drawn )
	{
		if ( drawn is not null || _pieces.ContainsKey( piece ) ) return false;
		int part = Structure.PartOf( piece );
		return part == 0 || part != Structure.Gone && ChunkOf( part ) is { Lies: true, Going: <= 0 } chunk && _heapTurn - chunk.LiesFrom > LookedSince;
	}

	/// <summary>Within about 5 cm and 2 degrees: what a piece at rest creeps when something nudges it awake for a moment; in rubble the
	/// eye doesn't tell it, and each heap made again costs.</summary>
	static bool Same( Transform a, Transform b ) =>
		(a.Position - b.Position).LengthSquared < 4 && (a.Rotation.Forward - b.Rotation.Forward).LengthSquared < 0.0012f
		&& (a.Rotation.Up - b.Rotation.Up).LengthSquared < 0.0012f && a.Scale == b.Scale;

	/// <summary>Makes a heap again: without what left it, with what joins it.</summary>
	void Make( (int, int, int) cell, Heap heap, List<int> joining )
	{
		_left.Remove( cell );
		Unblock( heap );
		bool changed = false;
		foreach ( var (n, (drawn, at)) in heap.Pieces.ToList() )
		{
			if ( Kept( n, drawn, at ) ) continue;
			heap.Pieces.Remove( n );
			_heapOf.Remove( n );
			Show( n, drawn );
			changed = true;
		}
		if ( joining is not null )
			foreach ( int n in joining )
				if ( !_heapOf.ContainsKey( n ) && _pieces.TryGetValue( n, out var drawn ) && Fits( n ) )
				{
					heap.Pieces[n] = (drawn, drawn.Transform);
					_heapOf[n] = cell;
					changed = true;
				}
		// Nothing joined or left: the model it has, or is making, still shows it
		if ( joining is not null && !changed && (heap.Drawn is not null || heap.Next is not null) ) return;

		heap.Next?.Delete();
		heap.Next = null;
		// Made again because a piece left: the old model would still show it, so the rest are drawn alone till the new one takes over
		if ( joining is null || heap.Pieces.Count == 0 )
		{
			HandOver( heap.Drawn );
			heap.Drawn = null;
			ShowAll( heap );
		}
		if ( heap.Pieces.Count == 0 )
		{
			_heaps.Remove( cell );
			return;
		}

		var pieces = new List<(int Piece, Transform Place, Material[] Materials)>( heap.Pieces.Count );
		AddPieces( heap, pieces );
		_ = MakeModel( cell, heap, ++heap.Made, pieces );
	}

	void AddPieces( Heap heap, List<(int Piece, Transform Place, Material[] Materials)> pieces )
	{
		foreach ( var (n, (_, at)) in heap.Pieces ) pieces.Add( (n, Place.ToLocal( at ), _pieceModels[n].Materials.ToArray()) );
	}

	/// <summary>Whether a heap has a model of its own and has lain still long enough to be drawn in a block.</summary>
	bool Still( (int, int, int) cell, Heap heap ) =>
		heap.Drawn.IsValid() && heap.Next is null && Time.Now - heap.Since >= BlockQuiet && !_left.ContainsKey( cell );

	/// <summary>
	/// Draws in one model the heaps that lie still in a block where one isn't drawn in it yet, one block a look; the block's model
	/// takes over once its mesh is made, like a heap's.
	/// </summary>
	void MakeBlock()
	{
		if ( s_making >= MostMaking ) return;
		foreach ( var list in _still.Values ) list.Clear();
		foreach ( var (cell, heap) in _heaps )
		{
			if ( !Still( cell, heap ) ) continue;
			var key = ((int)MathF.Floor( cell.Item1 / (float)BlockCells ), (int)MathF.Floor( cell.Item2 / (float)BlockCells ),
				(int)MathF.Floor( cell.Item3 / (float)BlockCells ));
			if ( !_still.TryGetValue( key, out var list ) ) _still[key] = list = new();
			list.Add( heap );
		}
		(int, int, int) found = default;
		bool any = false;
		foreach ( var (key, list) in _still )
		{
			if ( list.Count < 2 ) continue;
			foreach ( var heap in list ) any |= heap.In is null;
			if ( !any ) continue;
			found = key;
			break;
		}
		if ( !any ) return;
		if ( _blocks.TryGetValue( found, out var old ) && old.Heaps.Count > 0 ) Unblock( old.Heaps[0] );
		var block = new Block { Key = found };
		var pieces = new List<(int Piece, Transform Place, Material[] Materials)>();
		foreach ( var heap in _still[found] )
		{
			heap.In = block;
			block.Heaps.Add( heap );
			AddPieces( heap, pieces );
		}
		_blocks[found] = block;
		_ = MakeBlockModel( block, ++block.Made, pieces );
	}

	/// <summary>A block no longer drawn, nor being made: its heaps drawn again.</summary>
	void Unblock( Heap heap )
	{
		if ( heap.In is not { } block ) return;
		HandOver( block.Drawn );
		block.Next?.Delete();
		(block.Drawn, block.Next) = (null, null);
		block.Made++;
		foreach ( var each in block.Heaps )
		{
			each.In = null;
			if ( each.Drawn.IsValid() ) each.Drawn.RenderingEnabled = true;
		}
		block.Heaps.Clear();
		if ( _blocks.TryGetValue( block.Key, out var now ) && now == block ) _blocks.Remove( block.Key );
	}

	async Task MakeBlockModel( Block block, int made, List<(int Piece, Transform Place, Material[] Materials)> pieces )
	{
		s_making++;
		try
		{
			var merged = await MergeAside( pieces );
			if ( _removed || block.Made != made || !_blocks.TryGetValue( block.Key, out var now ) || now != block ) return;
			var model = Build( $"{_path}/block_{_uid}_{block.Key.Item1}_{block.Key.Item2}_{block.Key.Item3}", merged );
			block.Next = new SceneObject( Scene.SceneWorld, model, new Transform( Vector3.Down * OutOfSight ) );
			block.ReadyAt = Time.Now + HeapWarm;
		}
		finally
		{
			s_making--;
		}
	}

	/// <summary>Puts pieces together on another thread.</summary>
	async Task<List<Merged>> MergeAside( List<(int Piece, Transform Place, Material[] Materials)> pieces )
	{
		var meshes = _meshes;
		var merged = await GameTask.RunInThreadAsync( () => Merge( meshes, pieces ) );
		await GameTask.MainThread();
		return merged;
	}

	static Model Build( string name, List<Merged> merged )
	{
		var builder = Model.Builder.WithName( name );
		foreach ( var part in merged )
		{
			var mesh = new Mesh( part.Material );
			mesh.CreateVertexBuffer<SurfaceVertex>( part.Vertices.Length, part.Vertices.AsSpan() );
			mesh.CreateIndexBuffer( part.Indices.Length, part.Indices.AsSpan() );
			mesh.Bounds = part.Bounds;
			builder.AddMesh( mesh );
		}
		return builder.Create();
	}

	/// <summary>
	/// Puts a heap's pieces together on another thread, and makes its model of them here: a heap of thousands of pieces took tens of
	/// milliseconds of a frame. One made again meanwhile, or gone, keeps none of it.
	/// </summary>
	async Task MakeModel( (int, int, int) cell, Heap heap, int made, List<(int Piece, Transform Place, Material[] Materials)> pieces )
	{
		s_making++;
		try
		{
			var merged = await MergeAside( pieces );
			if ( _removed || heap.Made != made || !_heaps.TryGetValue( cell, out var now ) || now != heap ) return;
			var model = Build( $"{_path}/heap_{_uid}_{cell.Item1}_{cell.Item2}_{cell.Item3}", merged );
			heap.Next?.Delete();
			heap.Next = new SceneObject( Scene.SceneWorld, model, new Transform( Vector3.Down * OutOfSight ) );
			heap.ReadyAt = Time.Now + HeapWarm;
		}
		finally
		{
			s_making--;
		}
	}

	/// <summary>Each material's vertices and indices of the pieces, where each lies in the building: counted first, so each array is made once.</summary>
	static List<Merged> Merge( PieceMeshes meshes, List<(int Piece, Transform Place, Material[] Materials)> pieces )
	{
		var sizes = new Dictionary<Material, (int Vertices, int Indices)>();
		foreach ( var (n, _, materials) in pieces )
		{
			var parts = meshes.Pieces[n];
			for ( int k = 0; k < parts.Count; k++ )
			{
				var (v, i) = sizes.GetValueOrDefault( materials[k] );
				sizes[materials[k]] = (v + parts[k].Vertices.Length, i + parts[k].Indices.Length);
			}
		}
		var filling = new Dictionary<Material, (SurfaceVertex[] Vertices, int[] Indices, int V, int I, Vector3 Low, Vector3 High)>();
		foreach ( var (material, (v, i)) in sizes )
			filling[material] = (new SurfaceVertex[v], new int[i], 0, 0, new Vector3( float.MaxValue ), new Vector3( float.MinValue ));
		foreach ( var (n, place, materials) in pieces )
		{
			var parts = meshes.Pieces[n];
			for ( int k = 0; k < parts.Count; k++ )
			{
				var (vertices, indices, at, ia, low, high) = filling[materials[k]];
				int first = at;
				foreach ( var v in parts[k].Vertices )
				{
					var along = place.Rotation * new Vector3( v.Tangent.x, v.Tangent.y, v.Tangent.z );
					var position = place.PointToWorld( v.Position );
					vertices[at++] = v with
					{
						Position = position,
						Normal = place.Rotation * v.Normal,
						Tangent = new Vector4( along.x, along.y, along.z, v.Tangent.w ),
					};
					(low, high) = (Vector3.Min( low, position ), Vector3.Max( high, position ));
				}
				foreach ( int index in parts[k].Indices ) indices[ia++] = first + index;
				filling[materials[k]] = (vertices, indices, at, ia, low, high);
			}
		}
		var merged = new List<Merged>( filling.Count );
		foreach ( var (material, (vertices, indices, _, _, low, high)) in filling ) merged.Add( new Merged( material, vertices, indices, new BBox( low, high ) ) );
		return merged;
	}

	/// <summary>Whether a piece's meshes are there and match its model's materials; else it is drawn alone.</summary>
	bool Fits( int piece ) =>
		piece < _meshes.Pieces.Length && _meshes.Pieces[piece].Count > 0 && _pieceModels.GetValueOrDefault( piece ) is { } model
		&& model.Materials.Length == _meshes.Pieces[piece].Count;

	void RemoveHeaps()
	{
		foreach ( var block in _blocks.Values )
		{
			block.Drawn?.Delete();
			block.Next?.Delete();
		}
		_blocks.Clear();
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
