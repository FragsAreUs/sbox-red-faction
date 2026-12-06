using System.Diagnostics;
using System.Threading.Tasks;
using GeoMod.Formats;
using GeoMod.Guerrilla;
using RedFaction;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;
using Vec4 = System.Numerics.Vector4;

namespace RfgMountTest;

/// <summary>
/// Ours, experimental, off unless rfg_rock_fracture is 1: Guerrilla's boulders break as its buildings do (in the game they never break). A rock
/// whose mesh is closed (not the caps, blobs, spikes and cracks laid over the ground) and no longer than 26 m is cut into pieces once for each
/// kind (<see cref="RockFracture"/>), on another thread, when the first of its kind comes near; each one placed is then a building of those
/// pieces, which the world breaks by the same rules as the rest. Its pieces are rfg_materials.xtbl's Stone-Normal; those at its bottom hold on
/// to the ground. A rock that is already solid stays as it is when this is switched, until it is made solid again.
/// </summary>
public static class FracturedRocks
{
	[ConVar( "rfg_rock_fracture" )] public static bool On { get; set; }

	const float M = 39.37f, Longest = 26;
	const string Stone = "Stone-Normal";

	sealed class Cut
	{
		public PieceFile File;
		public Model Whole;
		public Model[] Pieces;
	}

	/// <summary>Each kind's cut, by edition and name; null for one that isn't cut.</summary>
	static readonly Dictionary<string, Task<Cut>> s_cuts = new();

	/// <summary>For <see cref="WorldStreamer.RockPieces"/>.</summary>
	public static Task<(PieceFile File, Func<string, Model> Models)?> Pieces( ZoneData.Thing thing )
	{
		if ( !On ) return null;
		string key = $"{Edition.Ident}/{thing.Name}";
		if ( !s_cuts.TryGetValue( key, out var cut ) ) s_cuts[key] = cut = Make( thing.Name );
		// One that turned out not to be cut is solid as it was at once
		if ( cut.IsCompleted && cut.Result is null ) return null;
		return Of( cut );
	}

	static async Task<(PieceFile File, Func<string, Model> Models)?> Of( Task<Cut> task )
	{
		if ( await task is not { } cut ) return null;
		// Its one group is the rock whole; piece_0_n its pieces
		Model Named( string part ) => part.StartsWith( "group_" ) ? cut.Whole : int.TryParse( part[(part.LastIndexOf( '_' ) + 1)..], out int n ) && n < cut.Pieces.Length ? cut.Pieces[n] : null;
		return (cut.File, Named);
	}

	static async Task<Cut> Make( string name )
	{
		try
		{
			if ( await Sandbox.Mounting.Directory.Mount( Edition.Ident ) is not GuerrillaMount mount ) return null;
			var watch = Stopwatch.StartNew();
			var made = await GameTask.RunInThreadAsync( () => CutUp( mount, name ) );
			double cutMs = watch.Elapsed.TotalMilliseconds;
			await GameTask.MainThread();
			if ( made is not { } result ) return null;
			var (chunk, pieces, links) = result;

			watch.Restart();
			var solid = mount.Solid( Bytes.Hash( Stone ) );
			var cut = new Cut { Whole = Model.Load( $"mount://{Edition.Ident}/rocks/{name}.vmdl" ), Pieces = new Model[pieces.Count] };
			var materials = new Dictionary<int, Material>();
			for ( int n = 0; n < pieces.Count; n++ )
			{
				var centre = Centre( pieces[n] );
				var builder = Model.Builder.WithName( $"{name} piece {n}" );
				foreach ( var part in pieces[n].Parts )
				{
					if ( !materials.TryGetValue( part.Material, out var material ) ) materials[part.Material] = material = mount.MaterialFor( chunk, part.Material );
					var vertices = part.Corners.Select( x => Vertex( x, centre ) ).ToList();
					var mesh = new Mesh( material );
					mesh.CreateVertexBuffer( vertices.Count, vertices );
					mesh.CreateIndexBuffer( part.Indices.Length, part.Indices );
					mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
					builder.AddMesh( mesh );
				}
				cut.Pieces[n] = builder.Create();
			}
			cut.File = new PieceFile( Write( pieces, links, solid ) );
			Log.Info( $"{name}: cut into {pieces.Count} pieces with {links.Count} links in {cutMs:0.0} ms, {pieces.Sum( x => x.Parts.Sum( p => p.Indices.Length / 3 ) )} triangles; models made in {watch.Elapsed.TotalMilliseconds:0.0} ms" );
			return cut;
		}
		catch ( Exception e )
		{
			Log.Warning( $"{name}: not cut: {e.Message}" );
			return null;
		}
	}

	/// <summary>A rock's mesh, as its model has it, cut up; nothing for one that is open or too big.</summary>
	static (ChunkFile Chunk, List<RockFracture.Piece> Pieces, List<RockFracture.Link> Links)? CutUp( GuerrillaMount mount, string name )
	{
		var chunk = mount.ReadChunk( name + ".cstch_pc" );
		if ( chunk.ObjectOf( 0 ) is not { } rock ) return null;
		var mesh = BuildingLoader.Meshes( chunk, rock.Whole, Vector3.Zero )
			.Select( x => new RockFracture.Part( x.Material, x.Vertices.Select( Corner ).ToArray(), x.Indices.ToArray() ) ).ToList();
		var corners = new List<Vec3>();
		foreach ( var part in mesh ) corners.AddRange( part.Corners.Select( x => x.Position ) );
		var size = corners.Aggregate( new Vec3( float.MinValue ), Vec3.Max ) - corners.Aggregate( new Vec3( float.MaxValue ), Vec3.Min );
		if ( MathF.Max( size.X, MathF.Max( size.Y, size.Z ) ) > Longest * M || !RockFracture.IsClosed( mesh ) ) return null;
		int count = RockFracture.CountFor( RockFracture.VolumeOf( mesh ) / (M * M * M) );
		var (pieces, links) = RockFracture.Cut( mesh, count, (int)Bytes.Hash( name ) );
		return pieces.Count < 2 ? null : (chunk, pieces, links);
	}

	static Vec3 Centre( RockFracture.Piece piece ) => (piece.Min + piece.Max) / 2;

	static RockFracture.Corner Corner( SurfaceVertex v ) => new()
	{
		Position = new Vec3( v.Position.x, v.Position.y, v.Position.z ),
		Normal = new Vec3( v.Normal.x, v.Normal.y, v.Normal.z ),
		Tangent = new Vec4( v.Tangent.x, v.Tangent.y, v.Tangent.z, v.Tangent.w ),
		Uv0 = new Vec2( v.Uv0.x, v.Uv0.y ),
		Uv1 = new Vec2( v.Uv1.x, v.Uv1.y ),
		Uv2 = new Vec2( v.Uv2.x, v.Uv2.y ),
	};

	static SurfaceVertex Vertex( RockFracture.Corner c, Vec3 centre ) => new()
	{
		Position = new Vector3( c.Position.X - centre.X, c.Position.Y - centre.Y, c.Position.Z - centre.Z ),
		Normal = new Vector3( c.Normal.X, c.Normal.Y, c.Normal.Z ),
		Tangent = new Vector4( c.Tangent.X, c.Tangent.Y, c.Tangent.Z, c.Tangent.W ),
		Uv0 = new Vector2( c.Uv0.X, c.Uv0.Y ),
		Uv1 = new Vector2( c.Uv1.X, c.Uv1.Y ),
		Uv2 = new Vector2( c.Uv2.X, c.Uv2.Y ),
	};

	/// <summary>
	/// The pieces that hold on to the ground: of those in the bottom tenth of the rock, the quarter nearest its middle. Its other pieces
	/// hang on their links, so a blast at its side sets them loose, and what holds stays as a building's foundation does. Were every piece
	/// at its bottom to hold, nothing of a flat rock would ever come off.
	/// </summary>
	static HashSet<int> Holding( List<RockFracture.Piece> pieces )
	{
		Vec3 low = new( float.MaxValue ), high = new( float.MinValue );
		foreach ( var piece in pieces ) (low, high) = (Vec3.Min( low, piece.Min ), Vec3.Max( high, piece.Max ));
		var middle = (low + high) / 2;
		float bottom = low.Z + 0.1f * (high.Z - low.Z);
		var near = new List<(float Away, int Piece)>();
		for ( int n = 0; n < pieces.Count; n++ )
		{
			if ( pieces[n].Min.Z > bottom ) continue;
			var at = Centre( pieces[n] );
			near.Add( (new Vec2( at.X - middle.X, at.Y - middle.Y ).Length(), n) );
		}
		near.Sort();
		var holding = new HashSet<int>();
		for ( int k = 0; k < Math.Max( 1, (near.Count + 3) / 4 ); k++ ) holding.Add( near[k].Piece );
		return holding;
	}

	/// <summary>The pieces as the mount gives a building's (PieceData.cs): one group of them all, which is the rock drawn whole.</summary>
	static byte[] Write( List<RockFracture.Piece> pieces, List<RockFracture.Link> links, SolidMaterial solid )
	{
		var bytes = new List<byte>();
		void I( int value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void F( float value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void V( Vec3 v ) { F( v.X ); F( v.Y ); F( v.Z ); }

		I( 0x50474652 );
		I( 3 );
		I( 1 );
		I( pieces.Count );
		I( links.Count );
		I( 1 );
		I( solid.Effect.Length );
		bytes.AddRange( System.Text.Encoding.ASCII.GetBytes( solid.Effect ) );
		I( 0 );
		I( pieces.Count );
		var holding = Holding( pieces );
		for ( int n = 0; n < pieces.Count; n++ )
		{
			var piece = pieces[n];
			var centre = Centre( piece );
			I( 0 );
			V( centre );
			V( piece.Min );
			V( piece.Max );
			F( piece.Volume / (M * M * M) * solid.Density );
			F( solid.Strength );
			// The core stays, as a building's foundation does: 0x20 unbreakable; the rest never holds on to the ground, 0x04 (ChunkFile.cs).
			// A core that could break went with the pieces that fell on it.
			I( holding.Contains( n ) ? 0x20 : 0x04 );
			I( 0 );
			F( solid.Density );
			I( solid.Flags );
			I( 1 );
			var hull = CollisionShapes.Fewer( piece.Hull.Select( x => x - centre ).ToArray() );
			I( 1 );
			I( hull.Length );
			foreach ( var corner in hull ) V( corner );
		}
		foreach ( var link in links )
		{
			I( link.A );
			I( link.B );
			F( link.Area / (M * M) );
		}
		return bytes.ToArray();
	}
}
