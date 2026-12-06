namespace RfgMountTest;

/// <summary>
/// Guerrilla's rocks over the zone that is voxels: one a cut has taken the ground from under settles onto what is left (Guerrilla's rocks never
/// move). The world lets go of it (WorldStreamer.TakeRock); it drops and turns as the ground under it now lies, a plane through it, seen to fall,
/// and is solid again where it lands, with its own collision. Not a body that falls: the rocks stand half in the ground, and one let go inside
/// the ground left is thrown out of it. Rocks bigger than <see cref="Biggest"/> across are cliffs and outcrops, and stay.
/// </summary>
public sealed partial class VoxelTerrain
{
	/// <summary>Rocks wider than this along x or y stay, in inches.</summary>
	const float Biggest = 12 * M;
	/// <summary>How far below a rock's bottom, or its ground as it was, the ground may be under a place of it before that place is no longer held, in inches.</summary>
	const float Sunk = 0.3f * M;
	/// <summary>How many of a rock's five places (its middle and four round it) must stay held for it to stay.</summary>
	const int Held = 3;
	/// <summary>How often the zone's rocks are looked at again, in seconds: those drawn after a cut, or again when the zone came back.</summary>
	const float LookEvery = 1;
	/// <summary>Further than this from the camera, a settled rock is gone, in inches.</summary>
	const float SettledWithin = 600 * M;
	/// <summary>The most a rock turns as it settles, in degrees.</summary>
	const float MostTurn = 40;
	/// <summary>How fast things fall, in inches a second a second.</summary>
	const float Gravity = 9.81f * M;

	sealed class Settling
	{
		public Model Model;
		public SceneObject Drawn;
		/// <summary>Null while it falls.</summary>
		public PhysicsBody Body;
		public Transform From, To;
		public float Since, Taking;
		/// <summary>How many of the zone's cuts it has settled after: only a later one moves it again.</summary>
		public int Cuts;
	}

	readonly List<Settling> _settling = new();
	bool _lookAtRocks;
	float _lookedAt = -1000;

	/// <summary>Lets the rocks settle that have lost their ground, and moves those falling.</summary>
	void Drop( WorldStreamer world )
	{
		var camera = Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : Vector3.Zero;
		for ( int n = _settling.Count - 1; n >= 0; n-- )
		{
			var rock = _settling[n];
			if ( !rock.Drawn.IsValid() || rock.To.Position.Distance( camera ) > SettledWithin )
			{
				Remove( rock );
				_settling.RemoveAt( n );
			}
			else if ( rock.Body is null ) Fall( rock );
		}

		var zone = _zone;
		if ( zone is not { Ready: true } || !_cuts.TryGetValue( zone.Name, out var cuts ) || cuts.Count == 0 ) return;
		if ( !_lookAtRocks && Time.Now - _lookedAt < LookEvery ) return;
		_lookAtRocks = false;
		_lookedAt = Time.Now;
		var corner = zone.Data.Corner;
		foreach ( var (index, model, place) in world.Rocks( zone.Name ) )
		{
			if ( model is null || model.IsError ) continue;
			var box = model.Bounds.Transform( place );
			if ( box.Size.x > Biggest || box.Size.y > Biggest || Holds( zone, cuts, box, corner ) ) continue;
			world.TakeRock( zone.Name, index );
			var rock = new Settling { Model = model, To = place, Drawn = new SceneObject( Scene.SceneWorld, model, place ) };
			// From the ground as the file has it, which it lay on
			Settle( zone, cuts, rock, corner, null );
			_settling.Add( rock );
		}
		// Those settled already, if a cut took more from under them
		foreach ( var rock in _settling )
		{
			if ( rock.Body is null || rock.Cuts >= cuts.Count ) continue;
			var box = rock.Model.Bounds.Transform( rock.To );
			var before = cuts.GetRange( 0, rock.Cuts );
			rock.Cuts = cuts.Count;
			if ( !Near( cuts.GetRange( before.Count, cuts.Count - before.Count ), box, corner ) ) continue;
			var (was, wasHeight) = GroundUnder( zone, before, box, corner );
			var (now, height) = GroundUnder( zone, cuts, box, corner );
			if ( height > wasHeight - Sunk && Vector3.GetAngle( now, was ) < 5 ) continue;
			rock.Body.Remove();
			rock.Body = null;
			Settle( zone, cuts, rock, corner, before );
		}
	}

	/// <summary>
	/// Where a rock comes to lie: turned from the ground under it with the cuts it lay on (<paramref name="lay"/>; none, the file's) to the ground
	/// under it now, and lowered with it. It starts to fall from where it is.
	/// </summary>
	void Settle( Zone zone, List<VoxelGround.Cut> cuts, Settling rock, Vector3 corner, List<VoxelGround.Cut> lay )
	{
		var box = rock.Model.Bounds.Transform( rock.To );
		var (was, wasHeight) = GroundUnder( zone, lay, box, corner );
		var (facing, height) = GroundUnder( zone, cuts, box, corner );
		var turn = Rotation.FromToRotation( was, facing );
		if ( Vector3.GetAngle( was, facing ) > MostTurn ) turn = Rotation.FromAxis( Vector3.Cross( was, facing ).Normal, MostTurn );
		var middle = new Vector3( box.Center.x, box.Center.y, wasHeight + corner.z );
		var now = middle.WithZ( height + corner.z );
		rock.From = rock.To;
		rock.To = new Transform( now + turn * (rock.From.Position - middle), turn * rock.From.Rotation );
		rock.Cuts = cuts.Count;
		rock.Since = Time.Now;
		float drop = MathF.Max( 0, rock.From.Position.z - rock.To.Position.z );
		rock.Taking = Math.Clamp( MathF.Sqrt( 2 * drop / Gravity ), 0.25f, 1.5f );
	}

	/// <summary>A rock on its way down: faster as it goes; solid once it lies still.</summary>
	void Fall( Settling rock )
	{
		float t = Math.Clamp( (Time.Now - rock.Since) / rock.Taking, 0, 1 );
		rock.Drawn.Transform = new Transform( Vector3.Lerp( rock.From.Position, rock.To.Position, t * t ), Rotation.Slerp( rock.From.Rotation, rock.To.Rotation, t ) );
		if ( t < 1 ) return;
		rock.Body = new PhysicsBody( Scene.PhysicsWorld ) { BodyType = PhysicsBodyType.Static, Transform = rock.To };
		if ( rock.Model.Physics is { } physics )
			foreach ( var part in physics.Parts )
				foreach ( var mesh in part.Meshes ) rock.Body.AddShape( mesh, Transform.Zero, false, false );
	}

	static bool Near( List<VoxelGround.Cut> cuts, BBox box, Vector3 corner )
	{
		var middle = box.Center - corner;
		float wide = box.Size.WithZ( 0 ).Length / 2;
		return cuts.Any( x => (x.Center - middle).WithZ( 0 ).Length < x.Radius + wide );
	}

	/// <summary>Whether enough of the ground under a rock is left: its middle and four places round it, each held where the ground still reaches its bottom.</summary>
	static bool Holds( Zone zone, List<VoxelGround.Cut> cuts, BBox box, Vector3 corner )
	{
		if ( !Near( cuts, box, corner ) ) return true;
		var middle = box.Center - corner;
		float bottom = box.Mins.z - corner.z;
		int held = 0;
		foreach ( var (fx, fy) in new[] { (0f, 0f), (-0.35f, -0.35f), (0.35f, -0.35f), (-0.35f, 0.35f), (0.35f, 0.35f) } )
		{
			var at = middle + new Vector3( fx * box.Size.x, fy * box.Size.y, 0 );
			float was = zone.Ground.HeightAt( at.x, at.y ), now = VoxelGround.Lowered( cuts, at, was );
			if ( now >= MathF.Min( was, bottom ) - Sunk ) held++;
		}
		return held >= Held;
	}

	/// <summary>
	/// The ground under a rock as a plane, fitted to its height at 5 × 5 places across 80% of the rock: which way it faces, and its height under the
	/// rock's middle, from the zone's corner. As the file has it without cuts, or with them as seen from above.
	/// </summary>
	static (Vector3 Facing, float Height) GroundUnder( Zone zone, List<VoxelGround.Cut> cuts, BBox box, Vector3 corner )
	{
		var middle = box.Center - corner;
		float sum = 0, slopeX = 0, slopeY = 0, across = 0;
		for ( int j = -2; j <= 2; j++ )
			for ( int i = -2; i <= 2; i++ )
			{
				float dx = i * 0.2f * box.Size.x, dy = j * 0.2f * box.Size.y;
				var at = middle + new Vector3( dx, dy, 0 );
				float height = zone.Ground.HeightAt( at.x, at.y );
				if ( cuts is not null ) height = VoxelGround.Lowered( cuts, at, height );
				sum += height;
				slopeX += dx * height;
				slopeY += dy * height;
				across += i * i;
			}
		// On a square grid the slopes along x and y are apart: each is Σ d h / Σ d², with the same Σ i² for both
		float a = across > 0 ? slopeX / (across * 0.04f * box.Size.x * box.Size.x) : 0, b = across > 0 ? slopeY / (across * 0.04f * box.Size.y * box.Size.y) : 0;
		return (new Vector3( -a, -b, 1 ).Normal, sum / 25);
	}

	static void Remove( Settling rock )
	{
		if ( rock.Body.IsValid() ) rock.Body.Remove();
		if ( rock.Drawn.IsValid() ) rock.Drawn.Delete();
	}

	void FreeRocks()
	{
		foreach ( var rock in _settling ) Remove( rock );
		_settling.Clear();
	}
}
