using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>A building's pieces and links, as the mount gives them (mount://rfg/buildings/&lt;name&gt;.pieces; its layout is in the mount's PieceData.cs).</summary>
public sealed class PieceFile
{
	public sealed class Piece
	{
		public int Group;
		public Vector3 Centre;
		public BBox Box;
		public float Mass, Strength, Density;
		public int Flags;
		/// <summary>Whether shots and blows damage its material.</summary>
		public bool ByShots, ByBlows;
		/// <summary>What it counts as for sounds and effects ("steel"), and its shape by its box's sides ("solid", "sheet", "pole").</summary>
		public string Material, Shape;
		public bool Drawn;
		public List<List<Vector3>> Hulls = new();
		/// <summary>The numbers of its links.</summary>
		public List<int> Links = new();
	}

	public readonly record struct Group( int First, int Count );
	public readonly record struct Link( int A, int B, float Area );

	public List<Group> Groups { get; } = new();
	public List<Piece> Pieces { get; } = new();
	public List<Link> Links { get; } = new();

	public static async Task<PieceFile> Load( string building )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		var loader = mount?.GetByPath( $"mount://{Edition.Ident}/buildings/{building}.pieces" );
		return loader is null ? null : (await loader.GetOrCreate()) is byte[] bytes ? new PieceFile( bytes ) : null;
	}

	/// <summary>One without pieces.</summary>
	public static PieceFile None { get; } = new();

	PieceFile() { }

	readonly byte[] _bytes;
	int _at;

	public PieceFile( byte[] bytes )
	{
		_bytes = bytes;
		if ( I() != 0x50474652 || I() != 3 ) throw new Exception( "not a version 3 piece file" );
		int groups = I(), pieces = I(), links = I();
		var materials = new string[I()];
		for ( int n = 0; n < materials.Length; n++ )
		{
			int length = I();
			materials[n] = System.Text.Encoding.ASCII.GetString( bytes, _at, length );
			_at += length;
		}
		for ( int n = 0; n < groups; n++ ) Groups.Add( new Group( I(), I() ) );
		for ( int n = 0; n < pieces; n++ )
		{
			var piece = new Piece { Group = I(), Centre = V() };
			piece.Box = new BBox( V(), V() );
			piece.Mass = F();
			piece.Strength = F();
			piece.Flags = I();
			piece.Material = materials[I()];
			piece.Density = F();
			int material = I();
			(piece.ByShots, piece.ByBlows) = ((material & 1) != 0, (material & 2) != 0);
			piece.Shape = ShapeOf( piece.Box.Size );
			piece.Drawn = I() != 0;
			int hulls = I();
			for ( int h = 0; h < hulls; h++ )
			{
				var hull = new List<Vector3>();
				int corners = I();
				for ( int c = 0; c < corners; c++ ) hull.Add( V() );
				piece.Hulls.Add( hull );
			}
			Pieces.Add( piece );
		}
		for ( int n = 0; n < links; n++ )
		{
			var link = new Link( I(), I(), F() );
			Pieces[link.A].Links.Add( n );
			Pieces[link.B].Links.Add( n );
			Links.Add( link );
		}
		_bytes = null;
	}

	/// <summary>A pole is over five times as long as it is wide, a sheet less than a tenth as thick.</summary>
	public static string ShapeOf( Vector3 size )
	{
		float most = MathF.Max( size.x, MathF.Max( size.y, size.z ) ), least = MathF.Min( size.x, MathF.Min( size.y, size.z ) );
		float middle = size.x + size.y + size.z - most - least;
		return most > 5 * middle ? "pole" : least < 0.1f * middle ? "sheet" : "solid";
	}

	int I() { _at += 4; return BitConverter.ToInt32( _bytes, _at - 4 ); }
	float F() { _at += 4; return BitConverter.ToSingle( _bytes, _at - 4 ); }
	Vector3 V() => new( F(), F(), F() );
}
