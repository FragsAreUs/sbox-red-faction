using System.Diagnostics;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>One of Guerrilla's buildings, broken by our own rules: one static body of hulls, and loose parts as bodies of their own.</summary>
public sealed class BreakableBuilding : Component
{
	[Property] public string Building { get; set; } = "edfpillbox_a";
	[Property] public bool ShowLinks { get; set; }

	public Structure Structure { get; private set; }
	public bool Ready => Structure is not null;
	public List<LoosePart> Parts { get; } = new();

	/// <summary>How long the last things took, in milliseconds.</summary>
	public float LoadMs { get; private set; }
	public float ShapesMs { get; private set; }
	public float CutMs { get; private set; }

	PhysicsBody _body;
	readonly Dictionary<int, List<PhysicsShape>> _shapes = new();
	readonly Dictionary<int, GameObject> _groups = new(), _pieces = new();

	protected override void OnStart() => _ = Build();

	public async Task Build()
	{
		var watch = Stopwatch.StartNew();
		var file = await PieceFile.Load( Building );
		if ( file is null )
		{
			Log.Warning( $"{Building}: no pieces (is the mount there?)" );
			return;
		}
		Structure = new Structure( file );
		LoadMs = (float)watch.Elapsed.TotalMilliseconds;

		watch = Stopwatch.StartNew();
		_body = new PhysicsBody( Scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Static, Transform = WorldTransform };
		for ( int n = 0; n < file.Pieces.Count; n++ )
		{
			var list = new List<PhysicsShape>();
			foreach ( var hull in file.Pieces[n].Hulls )
				if ( _body.AddHullShape( file.Pieces[n].Centre, Rotation.Identity, hull, false ) is { } shape ) list.Add( shape );
			_shapes[n] = list;
		}
		ShapesMs = (float)watch.Elapsed.TotalMilliseconds;

		for ( int n = 0; n < file.Groups.Count; n++ )
			_groups[n] = Draw( GameObject, $"group_{n}", Vector3.Zero );
		_ = LoadPieces();
		Log.Info( $"{Building}: {file.Pieces.Count} pieces, {file.Links.Count} links, {Structure.AnchoredCount} on the ground; read in {LoadMs:0.0} ms, shapes in {ShapesMs:0.0} ms" );
	}

	/// <summary>Loads what the pieces are drawn with, a few a frame, so nothing is built at the moment something breaks.</summary>
	async Task LoadPieces()
	{
		var file = Structure.File;
		for ( int n = 0; n < file.Pieces.Count && this.IsValid(); n++ )
		{
			if ( file.Pieces[n].Drawn ) _models[n] = await Model.LoadAsync( $"mount://{Edition.Ident}/buildings/{Building}.vmdl/piece_{n}.vmdl" );
			if ( n % 20 == 19 ) await GameTask.DelaySeconds( 0.005f );
		}
		PiecesLoaded = true;
	}

	readonly Dictionary<int, Model> _models = new();
	public bool PiecesLoaded { get; private set; }

	/// <summary>What the last cut spent, in milliseconds: following links, taking shapes out, drawing groups as pieces, making bodies.</summary>
	public string CutParts { get; private set; }

	/// <summary>A blast at a place in the world. Returns how many pieces it reached.</summary>
	public int Blast( Vector3 at, float radius )
	{
		if ( !Ready ) return 0;
		int reached = Structure.Blast( WorldTransform.PointToLocal( at ), radius );
		Release( at );
		return reached;
	}

	/// <summary>Sets loose what no longer leads to the ground.</summary>
	void Release( Vector3 blast )
	{
		var watch = Stopwatch.StartNew();
		var islands = Structure.TakeLoose();
		double walked = watch.Elapsed.TotalMilliseconds, removed = 0, drew = 0, made = 0;
		foreach ( var island in islands )
		{
			double from = watch.Elapsed.TotalMilliseconds;
			foreach ( int piece in island )
			{
				foreach ( var shape in _shapes[piece] ) shape.Remove();
				_shapes[piece].Clear();
			}
			double a = watch.Elapsed.TotalMilliseconds;
			foreach ( int piece in island ) BreakGroup( Structure.File.Pieces[piece].Group );
			double b = watch.Elapsed.TotalMilliseconds;
			Parts.Add( new LoosePart( this, island, blast ) );
			removed += a - from;
			drew += b - a;
			made += watch.Elapsed.TotalMilliseconds - b;
		}
		CutParts = $"links {walked:0.00}, shapes out {removed:0.00}, drawing {drew:0.00}, bodies {made:0.00}";
		CutMs = (float)watch.Elapsed.TotalMilliseconds;
	}

	/// <summary>Draws a group as its pieces from now on.</summary>
	void BreakGroup( int group )
	{
		if ( !_groups.Remove( group, out var whole ) ) return;
		whole.Destroy();
		var (first, count) = Structure.File.Groups[group];
		for ( int n = first; n < first + count; n++ )
			if ( Structure.File.Pieces[n].Drawn ) _pieces[n] = Draw( GameObject, $"piece_{n}", Structure.File.Pieces[n].Centre, _models.GetValueOrDefault( n ) );
	}

	GameObject Draw( GameObject parent, string part, Vector3 at, Model model = null )
	{
		var drawn = new GameObject( parent, true, part );
		drawn.LocalPosition = at;
		drawn.AddComponent<ModelRenderer>().Model = model ?? Model.Load( $"mount://{Edition.Ident}/buildings/{Building}.vmdl/{part}.vmdl" );
		return drawn;
	}

	/// <summary>The thing a piece is drawn with, for the loose part it now belongs to.</summary>
	public GameObject TakePiece( int piece ) => _pieces.Remove( piece, out var drawn ) ? drawn : null;

	protected override void OnUpdate()
	{
		foreach ( var part in Parts ) part.Follow();

		if ( !ShowLinks || !Ready ) return;
		Gizmo.Transform = WorldTransform;
		Gizmo.Draw.IgnoreDepth = true;
		for ( int n = 0; n < Structure.File.Links.Count; n++ )
		{
			var (a, b, _) = Structure.File.Links[n];
			if ( Structure.IsLoose( a ) || Structure.IsLoose( b ) ) continue;
			Gizmo.Draw.Color = Structure.Whole( n ) ? Color.Green : Color.Red;
			Gizmo.Draw.Line( Structure.File.Pieces[a].Centre, Structure.File.Pieces[b].Centre );
		}
		Gizmo.Draw.Color = Color.Yellow;
		for ( int n = 0; n < Structure.File.Pieces.Count; n++ )
			if ( Structure.IsAnchored( n ) ) Gizmo.Draw.SolidSphere( Structure.File.Pieces[n].Centre, 3f );
	}

	protected override void OnDestroy()
	{
		foreach ( var part in Parts ) part.Remove();
		Parts.Clear();
		_body?.Remove();
		_body = null;
	}
}

/// <summary>Pieces that came loose together: a body of their hulls, and what they are drawn with.</summary>
public sealed class LoosePart
{
	readonly GameObject _drawn;

	public PhysicsBody Body { get; }
	public int PieceCount { get; }

	public LoosePart( BreakableBuilding building, List<int> island, Vector3 blast )
	{
		var file = building.Structure.File;
		PieceCount = island.Count;
		Body = new PhysicsBody( building.Scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Dynamic, Transform = building.WorldTransform };
		float mass = 0;
		foreach ( int piece in island )
		{
			mass += file.Pieces[piece].Mass;
			foreach ( var hull in file.Pieces[piece].Hulls )
				Body.AddHullShape( file.Pieces[piece].Centre, Rotation.Identity, hull, false );
		}
		Body.RebuildMass();
		Body.Mass = MathF.Max( 1f, mass );

		_drawn = new GameObject( building.GameObject, true, "loose" );
		_drawn.WorldTransform = building.WorldTransform;
		foreach ( int piece in island )
		{
			if ( building.TakePiece( piece ) is not { } part ) continue;
			part.SetParent( _drawn, false );
			part.LocalPosition = file.Pieces[piece].Centre;
		}

		// A push away from the blast for what was in it
		var away = Body.MassCenter - blast;
		if ( away.Length < 160f ) Body.Velocity = away.Normal * 120f;
	}

	public void Follow()
	{
		if ( Body.IsValid() && _drawn.IsValid() ) _drawn.WorldTransform = Body.Transform;
	}

	public void Remove()
	{
		Body?.Remove();
		_drawn?.Destroy();
	}
}
