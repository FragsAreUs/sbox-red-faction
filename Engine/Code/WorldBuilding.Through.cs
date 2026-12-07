using Sandbox;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RedFaction;

/// <summary>
/// What is heavy goes through what stands in its way: it breaks off all its pieces will reach, and each costs it as much of what moves it
/// as that takes. The physics only tell of a few places that touch, and stop a falling tower there.
/// </summary>
public sealed partial class WorldBuilding
{
	/// <summary>From what weight (in kilograms) and speed (in metres a second) a part does, and how far ahead it looks, in seconds and metres.</summary>
	const float ThroughFrom = 20000, ThroughAt = 2, Ahead = 0.1f, Reach = 0.3f;
	/// <summary>How often it looks, in seconds, how many pieces it breaks at once, and how much of what moves it that may take.</summary>
	const float ThroughEvery = 1 / 30f, SpendsMost = 0.25f;
	const int ThroughMost = 40;
	/// <summary>How much of what it breaks a piece with hits back at its own, and how much of its speed that piece gets.</summary>
	const float HitsBack = 0.35f, GoesAlong = 0.7f;
	/// <summary>So young a part is still among what it came off, in seconds.</summary>
	const float ClearAfter = 0.5f;
	const float Cell = 1 * M;

	static (int, int, int) CellOf( Vector3 at ) => ((int)MathF.Floor( at.x / Cell ), (int)MathF.Floor( at.y / Cell ), (int)MathF.Floor( at.z / Cell ));

	/// <summary>Which of a part's pieces are where.</summary>
	Dictionary<(int, int, int), List<int>> CellsOf( Chunk chunk )
	{
		if ( chunk.Cells is not null && chunk.CellsOf == chunk.Pieces.Count ) return chunk.Cells;
		var cells = new Dictionary<(int, int, int), List<int>>();
		foreach ( int n in chunk.Pieces )
		{
			var (from, to) = (CellOf( File.Pieces[n].Box.Mins ), CellOf( File.Pieces[n].Box.Maxs ));
			for ( int x = from.Item1; x <= to.Item1; x++ )
				for ( int y = from.Item2; y <= to.Item2; y++ )
					for ( int z = from.Item3; z <= to.Item3; z++ )
					{
						if ( !cells.TryGetValue( (x, y, z), out var list ) ) cells[(x, y, z)] = list = new();
						list.Add( n );
					}
		}
		(chunk.Cells, chunk.CellsOf) = (cells, chunk.Pieces.Count);
		return cells;
	}

	/// <summary>The piece of a part that is in a box, -1 if none.</summary>
	int PieceIn( Chunk chunk, BBox box )
	{
		var cells = CellsOf( chunk );
		var (from, to) = (CellOf( box.Mins ), CellOf( box.Maxs ));
		for ( int x = from.Item1; x <= to.Item1; x++ )
			for ( int y = from.Item2; y <= to.Item2; y++ )
				for ( int z = from.Item3; z <= to.Item3; z++ )
					if ( cells.TryGetValue( (x, y, z), out var list ) )
						foreach ( int n in list )
							if ( Structure.PartOf( n ) == chunk.Part && File.Pieces[n].Box.Overlaps( box ) ) return n;
		return -1;
	}

	/// <summary>Breaks what is in a heavy part's way.</summary>
	void GoThrough( WorldStreamer world, Chunk chunk, float delta )
	{
		chunk.Slowed = 1;
		if ( !GoesThrough || chunk.Mass < ThroughFrom || chunk.Held || Turns( chunk ) || (chunk.ThroughIn -= delta) > 0 ) return;
		var body = chunk.Body;
		float speed = body.Velocity.Length / M, turns = body.AngularVelocity.Length * chunk.Largest / 2;
		if ( body.Sleeping || MathF.Max( speed, turns ) < ThroughAt ) return;
		chunk.ThroughIn = ThroughEvery;
		var bounds = body.GetBounds();
		var sweep = bounds.AddBBox( bounds.Translate( body.Velocity * Ahead ) ).Grow( (turns * Ahead + Reach) * M );
		var met = new List<(WorldBuilding Building, int Piece, int Own, Vector3 Place, Vector3 Speed, float When)>();
		foreach ( var building in world.Buildings )
		{
			if ( building._removed || building.Sturdy || !building.Box.Overlaps( sweep ) ) continue;
			if ( building == this && (chunk.Leans is not null || chunk.Age < ClearAfter) ) continue;
			var pieces = building.File.Pieces;
			for ( int n = 0; n < pieces.Count; n++ )
			{
				if ( building.Structure.PartOf( n ) != 0 ) continue;
				var box = pieces[n].Box.Transform( building.Place );
				if ( !box.Overlaps( sweep ) ) continue;
				var at = box.Center;
				var moves = body.GetVelocityAtPoint( at );
				if ( moves.Length < ThroughAt * M ) continue;
				// Its box turned into the part's own, not much too big
				var own = box.Size * 0.5f + Reach * M;
				for ( int k = 0; k < 3; k++ )
				{
					float when = Ahead * k / 2;
					int by = PieceIn( chunk, BBox.FromPositionAndSize( body.Transform.PointToLocal( at - moves * when ), own ) );
					if ( by < 0 ) continue;
					met.Add( (building, n, by, at, moves, when) );
					break;
				}
			}
		}
		if ( met.Count == 0 ) return;
		float energy = chunk.Mass / 2 * (speed * speed + turns * turns / 3), spent = 0, along = 0;
		int broke = 0;
		foreach ( var (building, n, own, place, moves, _) in met.OrderBy( x => x.When ) )
		{
			if ( broke >= ThroughMost ) break;
			var at = building.File.Pieces[n].Centre;
			float takes = building.Structure.Takes( n, at );
			if ( takes >= float.MaxValue || spent + takes > energy * SpendsMost ) continue;
			building.Structure.Give( n, building.Place.NormalToLocal( moves.Normal ) * moves.Length / M * GoesAlong );
			building.Structure.Damage( n, takes * 1.05f, at );
			building._heavyUntil = Time.Now + StandsHeavyFor;
			Structure.Damage( own, takes * HitsBack, File.Pieces[own].Centre );
			spent += takes;
			along += MathF.Max( 1, building.File.Pieces[n].Mass ) * GoesAlong;
			broke++;
		}
		if ( broke == 0 ) return;
		SetHeavy( chunk );
		chunk.Slowed = MathF.Sqrt( 1 - spent / energy ) * chunk.Mass / (chunk.Mass + along);
		(body.Velocity, body.AngularVelocity) = (body.Velocity * chunk.Slowed, body.AngularVelocity * chunk.Slowed);
	}
}
