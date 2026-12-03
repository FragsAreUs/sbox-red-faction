using System.Diagnostics;
namespace RfgMountTest;

/// <summary>
/// Times breaking a building in a physics world of its own, stepped by hand, so drawing and the rest of the game aren't in the numbers.
/// </summary>
public static class Bench
{
	public sealed class Result
	{
		public string Building { get; set; }
		public int Pieces { get; set; }
		public int Links { get; set; }
		public double ReadMs { get; set; }
		public double ShapesMs { get; set; }
		/// <summary>One blast that reaches about 100 pieces, and its parts: the links, the walk to the ground, taking shapes out, making bodies.</summary>
		public double CutMs { get; set; }
		public double LinksMs { get; set; }
		public double WalkMs { get; set; }
		public double RemoveMs { get; set; }
		public double BodiesMs { get; set; }
		public int Reached { get; set; }
		public int LoosePieces { get; set; }
		public int LooseBodies { get; set; }
		public double StepAfterMs { get; set; }
		public List<Step> Steps { get; set; } = new();
	}

	public sealed class Step
	{
		public int Bodies { get; set; }
		public double MeanMs { get; set; }
		public double WorstMs { get; set; }
		public int AwakeAtEnd { get; set; }
		/// <summary>The lowest and the mean height of the bodies' centres (the ground is 0), and how fast they still move.</summary>
		public double LowestZ { get; set; }
		public double MeanZ { get; set; }
		public double MeanSpeed { get; set; }
		public int FellThrough { get; set; }
	}

	public static async System.Threading.Tasks.Task<Result> Run( string building, int[] counts )
	{
		var watch = Stopwatch.StartNew();
		var file = await PieceFile.Load( building );
		if ( file is null ) return null;
		var result = new Result { Building = building, Pieces = file.Pieces.Count, Links = file.Links.Count, ReadMs = watch.Elapsed.TotalMilliseconds };

		// The building's shapes, then 100 pieces cut out of it: the links followed, the shapes taken out and the new bodies made
		{
			var world = NewWorld();
			var body = new PhysicsBody( world ) { BodyType = PhysicsBodyType.Static };
			watch = Stopwatch.StartNew();
			var shapes = new List<List<PhysicsShape>>();
			foreach ( var piece in file.Pieces )
			{
				var list = new List<PhysicsShape>();
				foreach ( var hull in piece.Hulls )
					if ( body.AddHullShape( piece.Centre, Rotation.Identity, hull, false ) is { } shape ) list.Add( shape );
				shapes.Add( list );
			}
			result.ShapesMs = watch.Elapsed.TotalMilliseconds;
			world.Step( 1f / 60f );

			// A blast in the middle of the first group, as wide as reaches about 100 pieces
			var structure = new Structure( file );
			var at = file.Pieces[0].Centre;
			float radius = file.Pieces.Select( x => x.Box.ClosestPoint( at ).Distance( at ) ).OrderBy( x => x ).ElementAt( Math.Min( 99, file.Pieces.Count - 1 ) );

			var whole = Stopwatch.StartNew();
			watch = Stopwatch.StartNew();
			result.Reached = structure.Blast( at, radius );
			result.LinksMs = watch.Elapsed.TotalMilliseconds;
			watch = Stopwatch.StartNew();
			var islands = structure.TakeLoose();
			result.WalkMs = watch.Elapsed.TotalMilliseconds;
			watch = Stopwatch.StartNew();
			foreach ( var island in islands )
				foreach ( int n in island )
					foreach ( var shape in shapes[n] ) shape.Remove();
			result.RemoveMs = watch.Elapsed.TotalMilliseconds;
			watch = Stopwatch.StartNew();
			foreach ( var island in islands )
			{
				result.LooseBodies++;
				result.LoosePieces += island.Count;
				var loose = new PhysicsBody( world ) { BodyType = PhysicsBodyType.Dynamic };
				foreach ( int n in island )
					foreach ( var hull in file.Pieces[n].Hulls ) loose.AddHullShape( file.Pieces[n].Centre, Rotation.Identity, hull, false );
				loose.RebuildMass();
			}
			result.BodiesMs = watch.Elapsed.TotalMilliseconds;
			result.CutMs = whole.Elapsed.TotalMilliseconds;
			watch = Stopwatch.StartNew();
			world.Step( 1f / 60f );
			result.StepAfterMs = watch.Elapsed.TotalMilliseconds;
			world.Delete();
		}

		// Loose pieces, a body each, falling where they stood onto the ground: 4 seconds
		foreach ( int count in counts )
		{
			var world = NewWorld();
			var bodies = new List<PhysicsBody>();
			foreach ( var piece in file.Pieces.Take( count ) )
			{
				if ( piece.Hulls.Count == 0 ) continue;
				var loose = new PhysicsBody( world ) { BodyType = PhysicsBodyType.Dynamic, Position = piece.Centre + Vector3.Up * 40f };
				foreach ( var hull in piece.Hulls ) loose.AddHullShape( Vector3.Zero, Rotation.Identity, hull, false );
				loose.RebuildMass();
				bodies.Add( loose );
			}
			double total = 0, worst = 0;
			const int steps = 240;
			for ( int s = 0; s < steps; s++ )
			{
				watch = Stopwatch.StartNew();
				world.Step( 1f / 60f );
				double ms = watch.Elapsed.TotalMilliseconds;
				total += ms;
				worst = Math.Max( worst, ms );
			}
			result.Steps.Add( new Step { Bodies = bodies.Count, MeanMs = total / steps, WorstMs = worst, AwakeAtEnd = bodies.Count( x => !x.Sleeping ), LowestZ = bodies.Min( x => x.MassCenter.z ), MeanZ = bodies.Average( x => x.MassCenter.z ), MeanSpeed = bodies.Average( x => x.Velocity.Length ), FellThrough = bodies.Count( x => x.MassCenter.z < -5f ) } );
			world.Delete();
		}
		return result;
	}

	static PhysicsWorld NewWorld()
	{
		var world = new PhysicsWorld { Gravity = Vector3.Down * 386f };
		var ground = new PhysicsBody( world ) { BodyType = PhysicsBodyType.Static };
		ground.AddBoxShape( new Vector3( 0, 0, -50 ), Rotation.Identity, new Vector3( 8000, 8000, 50 ), false );
		return world;
	}
}
