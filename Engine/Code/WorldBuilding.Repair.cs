using System.Threading.Tasks;

namespace RedFaction;

/// <summary>Guerrilla's repair of a building: what comes back leaves the part it lay in and appears again in its place.</summary>
public sealed partial class WorldBuilding
{
	/// <summary>
	/// How long a piece that comes back takes to appear, in seconds: Guerrilla fades it in over that (process_repair_events sets the
	/// mover_fader's fade_duration to 1.0, RM 0x73E196). Here it grows from its middle instead.
	/// </summary>
	const float ComesBackIn = 1;

	/// <summary>Pieces coming back, and how long until they are all there.</summary>
	readonly Dictionary<int, float> _returning = new();

	/// <summary>Repairs what stands within reach of a place in the world (<see cref="Structure.Repair"/>). Returns how many pieces came back.</summary>
	/// <param name="radius">In inches.</param>
	public int Repair( Vector3 at, float radius, float amount )
	{
		var back = Structure.Repair( Place.PointToLocal( at ), radius, amount );
		foreach ( var (n, was) in back ) ComeBack( n, was );
		return back.Count;
	}

	/// <summary>A piece stands again: out of the part it lay in, and solid and drawn where it was.</summary>
	void ComeBack( int n, int was )
	{
		_dissolving.Remove( n );
		if ( was > 0 && Lists( n, ChunkOf( was ) ) is { } chunk )
		{
			chunk.Pieces.Remove( n );
			if ( chunk.Pieces.Count == 0 ) Drop( chunk );
			else
			{
				Weigh( chunk );
				// What it lay on may have been that piece: the part is updated again, and what lies round it isn't put to sleep as it falls
				chunk.Wake();
				if ( !chunk.Held && chunk.Body.IsValid() )
				{
					Stir( Place.PointToWorld( File.Pieces[n].Centre ) );
					chunk.Body.Sleeping = false;
				}
			}
		}
		if ( _shapes.Remove( n, out var shapes ) )
			foreach ( var shape in shapes )
			{
				_held.Remove( shape );
				if ( shape.IsValid() ) shape.Remove();
			}
		AddShapes( n );
		// What isn't drawn in its pieces yet draws it whole
		if ( !Broken ) return;
		if ( _heapOf.Remove( n, out var cell ) && _heaps.TryGetValue( cell, out var heap ) )
		{
			heap.Pieces.Remove( n );
			Scatter( heap );
			_left[cell] = Time.Now;
		}
		_returning[n] = ComesBackIn;
		if ( _pieces.TryGetValue( n, out var drawn ) )
		{
			drawn.RenderingEnabled = true;
			Grow( n, drawn, 0 );
		}
		else _ = DrawBack( n );
	}

	/// <summary>Draws a piece that was gone, once its model is there.</summary>
	async Task DrawBack( int n )
	{
		if ( !File.Pieces[n].Drawn ) return;
		if ( !_pieceModels.ContainsKey( n ) ) await LoadModels( new[] { File.Pieces[n].Group } );
		if ( _removed || Structure.IsLoose( n ) || _pieces.ContainsKey( n ) ) return;
		if ( Draw( _pieceModels.GetValueOrDefault( n ), Place.ToWorld( new Transform( File.Pieces[n].Centre ) ) ) is not { } drawn ) return;
		_pieces[n] = drawn;
		Grow( n, drawn, _returning.TryGetValue( n, out float left ) ? 1 - left / ComesBackIn : 1 );
	}

	/// <summary>Pieces coming back grow into their places.</summary>
	void Grow( float delta )
	{
		if ( _returning.Count == 0 ) return;
		foreach ( var (n, left) in _returning.ToList() )
		{
			float now = left - delta;
			// One that came off again goes with its part
			if ( Structure.IsLoose( n ) || now <= 0 ) _returning.Remove( n );
			else _returning[n] = now;
			if ( Structure.IsLoose( n ) || !_pieces.TryGetValue( n, out var drawn ) ) continue;
			Grow( n, drawn, 1 - MathF.Max( 0, now ) / ComesBackIn );
		}
	}

	void Grow( int n, SceneObject drawn, float grown ) =>
		drawn.Transform = Place.ToWorld( new Transform( File.Pieces[n].Centre, Rotation.Identity, MathF.Max( 0.01f, grown * (2 - grown) ) ) );
}
