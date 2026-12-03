using GeoMod.Formats;
using System.Text;
using System.Text.RegularExpressions;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;


/// <summary>
/// A building's pieces and links for game code to break it by: mount://rfg/buildings/&lt;name&gt;.pieces. A byte array of
/// little-endian int32 and float32, in s&amp;box's inches and axes, round the building's own origin:
///   "RFGP", version 2, groups, pieces, links, materials; a material: its name (length, bytes), as "steel"
///   a group: first piece, how many
///   a piece: its group, centre (3), box from (3), to (3), kilograms, its links' strength a square metre, flags,
///     its material's number, 1 if it can be drawn, hulls; for each hull its corners and then each corner (3) from the centre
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
		return building is null || chunk.PartsOf( building ) is not { } parts ? null : Write( parts, CollisionShapes.Read( Host.ReadFile( _file ) ), Host.LinkStrength, Host.EffectMaterial );
	}

	/// <param name="strength">A material's strength a square metre, by its name hash.</param>
	/// <param name="effect">What a material counts as for sounds and effects.</param>
	public static byte[] Write( Breakable breakable, List<List<Vec3[]>> shapes, Func<uint, float> strength, Func<uint, string> effect )
	{
		var bytes = new List<byte>();
		void I( int value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void F( float value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void V( Vector3 v ) { F( v.x ); F( v.y ); F( v.z ); }

		I( 0x50474652 );
		I( 2 );
		I( breakable.Groups.Count );
		I( breakable.Pieces.Count );
		I( breakable.Links.Count );
		var materials = breakable.Pieces.Select( x => effect( x.Material ) ).Distinct().ToList();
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
			F( piece.Mass * 1000f );
			F( strength( piece.Material ) );
			I( piece.Flags );
			I( materials.IndexOf( effect( piece.Material ) ) );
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

/// <summary>How strongly Guerrilla's materials hold: rfg_materials.xtbl's LinkStrength, × 1,000 as the game stores it.</summary>
public static class Materials
{
	public const float Default = 200_000f;

	/// <summary>What each counts as for sounds and effects: its EffectMaterial, in lower case.</summary>
	public static Dictionary<uint, string> Effects( string table )
	{
		var effects = new Dictionary<uint, string>();
		foreach ( var row in Table.Elements( Table.Rows( table ), "Material" ) )
			if ( Table.First( row, "EffectMaterial" ) is { Length: > 0 } effect ) effects[Bytes.Hash( Table.First( row, "Name" ) )] = effect.ToLowerInvariant();
		return effects;
	}

	public static Dictionary<uint, float> Strengths( string table )
	{
		var strengths = new Dictionary<uint, float>();
		foreach ( Match m in Regex.Matches( table, "<Material>(.*?)</Material>", RegexOptions.Singleline ) )
		{
			var name = Regex.Match( m.Groups[1].Value, "<Name>(.*?)</Name>" );
			var strength = Regex.Match( m.Groups[1].Value, "<LinkStrength>(.*?)</LinkStrength>" );
			if ( name.Success && strength.Success && float.TryParse( strength.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value ) )
				strengths[Bytes.Hash( name.Groups[1].Value.Trim() )] = value * 1000f;
		}
		return strengths;
	}
}
