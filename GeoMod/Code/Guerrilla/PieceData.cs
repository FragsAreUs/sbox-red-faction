using GeoMod.Formats;
using System.Globalization;
using System.Text;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;


/// <summary>
/// A building's pieces and links for game code to break it by: mount://rfg/buildings/&lt;name&gt;.pieces. A byte array of
/// little-endian int32 and float32, in s&amp;box's inches and axes, round the building's own origin:
///   "RFGP", version 3, groups, pieces, links, materials; a material: its name (length, bytes), as "steel"
///   a group: first piece, how many
///   a piece: its group, centre (3), box from (3), to (3), kilograms, its links' strength a square metre, flags,
///     its material's number, that one's density and its flags (1 shots damage it, 2 blows do, 4 it shatters, 8 nothing breaks it), 1 if it can be drawn, hulls; for each hull its corners and then each corner (3) from the centre
///   a link: piece, piece, square metres
/// Piece n is drawn with &lt;name&gt;.vmdl/piece_n.vmdl, centred on the piece, and group n, while whole, with
/// &lt;name&gt;.vmdl/group_n.vmdl, at the building's origin.
/// </summary>
public class PiecesLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _file;
	readonly uint _uid;

	public PiecesLoader( string file, uint uid = 0 )
	{
		_file = file;
		_uid = uid;
	}

	protected override object Load()
	{
		var chunk = Host.ReadChunk( _file );
		var building = chunk.ObjectOf( _uid );
		return building is null || chunk.PartsOf( building ) is not { } parts ? null : Write( parts, CollisionShapes.Read( Host.ReadFile( _file ) ), Host.Solid );
	}

	/// <param name="solid">A material by its name hash.</param>
	public static byte[] Write( Breakable breakable, List<List<Vec3[]>> shapes, Func<uint, SolidMaterial> solid )
	{
		var bytes = new List<byte>();
		void I( int value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void F( float value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void V( Vector3 v ) { F( v.x ); F( v.y ); F( v.z ); }

		I( 0x50474652 );
		I( 3 );
		I( breakable.Groups.Count );
		I( breakable.Pieces.Count );
		I( breakable.Links.Count );
		var materials = breakable.Pieces.Select( x => solid( x.Material ).Effect ).Distinct().ToList();
		I( materials.Count );
		foreach ( var material in materials )
		{
			I( material.Length );
			bytes.AddRange( Encoding.ASCII.GetBytes( material ) );
		}

		var groupOf = new int[breakable.Pieces.Count];
		Array.Fill( groupOf, -1 );
		for ( int g = 0; g < breakable.Groups.Count; g++ )
		{
			var group = breakable.Groups[g];
			I( group.First );
			I( group.Count );
			for ( int k = 0; k < group.Count; k++ ) groupOf[group.First + k] = g;
		}

		for ( int n = 0; n < breakable.Pieces.Count; n++ )
		{
			var piece = breakable.Pieces[n];
			var box = BBox.FromPoints( new[] { Units.Point( piece.BoxMin ), Units.Point( piece.BoxMax ) } );
			var hulls = new List<List<Vector3>>();
			if ( groupOf[n] >= 0 && piece.Shape < shapes.Count )
			{
				var placed = breakable.Groups[groupOf[n]].Whole;
				foreach ( var hull in shapes[piece.Shape] )
					if ( hull.Length >= 4 ) hulls.Add( hull.Select( x => Units.Point( placed.Turn( x ) + piece.Position ) - box.Center ).ToList() );
			}
			I( groupOf[n] );
			V( box.Center );
			V( box.Mins );
			V( box.Maxs );
			var material = solid( piece.Material );
			F( piece.Mass > 0.004f ? piece.Mass * material.Density : piece.Mass );
			F( material.Strength );
			// Guerrilla marks the pieces that shatter as it loads them, and those of an indestructible material as it works out their links'
			// strength (rfg_shape_calc_link_strength 0x720320: the piece's flags +0x3F get 0x20)
			I( piece.Flags | ((material.Flags & 4) != 0 ? 0x42 : 0) | ((material.Flags & 8) != 0 ? 0x20 : 0) );
			I( materials.IndexOf( material.Effect ) );
			F( material.Density );
			I( material.Flags );
			I( piece.Submesh >= 0 ? 1 : 0 );
			I( hulls.Count );
			foreach ( var hull in hulls )
			{
				I( hull.Count );
				foreach ( var corner in hull ) V( corner );
			}
		}

		foreach ( var link in breakable.Links )
		{
			I( link.A );
			I( link.B );
			F( link.Area );
		}
		return bytes.ToArray();
	}
}

/// <summary>One of Guerrilla's materials (rfg_materials.xtbl).</summary>
/// <param name="Effect">What it counts as for sounds and effects, in lower case.</param>
/// <param name="Strength">How strongly a square metre of it holds: its LinkStrength × 1,000, as the game stores it.</param>
/// <param name="Flags">1 shots damage it, 2 blows do, 4 it shatters, 8 nothing breaks it ("indestructible": Indestructo, Stone-Indestructo).</param>
public sealed record SolidMaterial( string Effect, float Strength, float Density, int Flags )
{
	public static readonly SolidMaterial Default = new( "terrain", 200_000f, 2000f, 0 );

	/// <summary>All of them by their names' hashes.</summary>
	public static Dictionary<uint, SolidMaterial> Read( string table )
	{
		var all = new Dictionary<uint, SolidMaterial>();
		foreach ( var row in Table.Elements( Table.Rows( table ), "Material" ) )
		{
			float Number( string name, float otherwise ) => float.TryParse( Table.First( row, name ), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : otherwise;
			var flags = Table.Elements( Table.First( row, "Flags" ), "Flag" ).ToList();
			var effect = Table.First( row, "EffectMaterial" ) is { Length: > 0 } its ? its.ToLowerInvariant() : Default.Effect;
			all[Bytes.Hash( Table.First( row, "Name" ) )] = new SolidMaterial( effect, Number( "LinkStrength", 200 ) * 1000, Number( "Density", Default.Density ),
				(flags.Contains( "bullet_damage" ) ? 1 : 0) | (flags.Contains( "melee_damage" ) ? 2 : 0) | (flags.Contains( "shatter" ) ? 4 : 0) |
				(flags.Contains( "indestructible" ) ? 8 : 0) );
		}
		return all;
	}
}
