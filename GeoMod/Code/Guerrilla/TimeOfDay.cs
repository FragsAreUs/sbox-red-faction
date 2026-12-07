using System.Globalization;
using System.Text.RegularExpressions;
using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// One curve of a time of day: keys over the day in half hours (0 to 47), each one or more numbers. Between keys it runs in a
/// straight line, and from the last key round to the first, as Guerrilla's own (which bakes each into 48 half-hour slots and
/// blends the two either side of the hour).
/// </summary>
public sealed class TimeCurve
{
	readonly (float Time, float[] Value)[] _keys;

	TimeCurve( (float, float[])[] keys ) => _keys = keys;

	public bool Empty => _keys.Length == 0;

	/// <summary>The keys in a curve's element: &lt;key&gt;&lt;time&gt;..&lt;/time&gt;&lt;value&gt;..&lt;/value&gt;&lt;/key&gt;.</summary>
	public static TimeCurve Read( string element ) => new( Regex.Matches( element ?? "", @"<time>\s*([-0-9.]+)\s*</time>\s*<value>([^<]*)</value>" )
		.Select( m => (Number( m.Groups[1].Value ), m.Groups[2].Value.Split( ' ', StringSplitOptions.RemoveEmptyEntries ).Select( Number ).ToArray()) )
		.Where( x => x.Item2.Length > 0 ).OrderBy( x => x.Item1 ).ToArray() );

	static float Number( string text ) => float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out float x ) ? x : 0;

	/// <summary>The value at an hour (0 to 24), or null if the curve has no keys.</summary>
	public float[] At( float hour )
	{
		if ( !Between( hour, out var from, out var to, out float f ) ) return null;
		if ( _keys.Length == 1 ) return _keys[0].Value;
		int count = Math.Min( from.Value.Length, to.Value.Length );
		var value = new float[count];
		for ( int i = 0; i < count; i++ ) value[i] = from.Value[i] + (to.Value[i] - from.Value[i]) * f;
		return value;
	}

	/// <summary>How many numbers the value at an hour has: none if the curve has no keys.</summary>
	public int Parts( float hour ) => Between( hour, out var from, out var to, out _ ) ? Math.Min( from.Value.Length, to.Value.Length ) : 0;

	/// <summary>One number of the value at an hour (below <see cref="Parts"/>), without making an array.</summary>
	public float Part( float hour, int index )
	{
		Between( hour, out var from, out var to, out float f );
		return from.Value[index] + (to.Value[index] - from.Value[index]) * f;
	}

	/// <summary>The keys either side of an hour and how far it is from the first to the second; false if the curve has no keys.</summary>
	bool Between( float hour, out (float Time, float[] Value) from, out (float Time, float[] Value) to, out float f )
	{
		from = to = default;
		f = 0;
		if ( _keys.Length == 0 ) return false;
		if ( _keys.Length == 1 )
		{
			from = to = _keys[0];
			return true;
		}
		float t = ((hour * 2) % 48 + 48) % 48;
		int next = -1;
		for ( int k = 0; k < _keys.Length && next < 0; k++ )
			if ( _keys[k].Time > t ) next = k;
		(from, to) = next switch
		{
			-1 => (_keys[^1], _keys[0]),
			0 => (_keys[^1], _keys[0]),
			_ => (_keys[next - 1], _keys[next]),
		};
		float span = ((to.Time - from.Time) % 48 + 48) % 48, along = ((t - from.Time) % 48 + 48) % 48;
		f = span > 0 ? along / span : 0;
		return true;
	}
}

/// <summary>
/// A district's time of day (a .dtodx: terr01_oasis, terr01_parker, ...): its sky's colours (west0 to 3 and east0 to 3 from the
/// horizon up, zenith), light (tod_light_color, ambient_color), haze (fog_*), clouds, far mountains and the picture's colour
/// correction, each a curve over the day.
/// </summary>
public sealed class TimeOfDaySet
{
	readonly Dictionary<string, TimeCurve> _curves = new();

	public TimeOfDaySet( string text )
	{
		foreach ( Match m in Regex.Matches( text ?? "", @"<([A-Za-z0-9_]+)>((?:\s*<key>.*?</key>)*\s*)</\1>", RegexOptions.Singleline ) )
			_curves[m.Groups[1].Value.ToLowerInvariant()] = TimeCurve.Read( m.Groups[2].Value );
	}

	public IEnumerable<string> Names => _curves.Keys;

	/// <summary>Whether it has keys for a curve: Guerrilla takes its own default for an empty one.</summary>
	public bool Has( string name ) => _curves.TryGetValue( name, out var curve ) && !curve.Empty;

	public float[] At( string name, float hour ) => _curves.TryGetValue( name, out var curve ) ? curve.At( hour ) : null;

	public float Number( string name, float hour, float empty ) => _curves.TryGetValue( name, out var curve ) && curve.Parts( hour ) > 0 ? curve.Part( hour, 0 ) : empty;

	/// <summary>A colour, its red, green and blue times its fourth number (how bright it is), as Guerrilla uses it.</summary>
	public Vec3? Color( string name, float hour )
	{
		if ( !_curves.TryGetValue( name, out var curve ) ) return null;
		int parts = curve.Parts( hour );
		if ( parts < 3 ) return null;
		var colour = new Vec3( curve.Part( hour, 0 ), curve.Part( hour, 1 ), curve.Part( hour, 2 ) );
		return parts >= 4 ? colour * curve.Part( hour, 3 ) : colour;
	}

	/// <summary>A colour's red, green and blue without its brightness (the colour correction's tint, whose fourth number Guerrilla never reads).</summary>
	public Vec3? Hue( string name, float hour ) =>
		_curves.TryGetValue( name, out var curve ) && curve.Parts( hour ) >= 3 ? new Vec3( curve.Part( hour, 0 ), curve.Part( hour, 1 ), curve.Part( hour, 2 ) ) : null;
}

/// <summary>
/// A sun or moon of a world's time of day (a .gtodx: terr01.gtodx has the Sun, Phobos, Deimos and Phobos2): it goes round on a
/// plane turned by plane_rot_x then plane_rot_y, orbit_time_offset hours ahead of the clock.
/// </summary>
public sealed class Orbital
{
	public string Name { get; init; }
	public string Map { get; init; }
	public string Effect { get; init; }
	public float PlaneRotX { get; init; }
	public float PlaneRotY { get; init; }
	public float OffPlane { get; init; }
	public float TimeOffset { get; init; }
	public bool AlphaBlend { get; init; }
	/// <summary>Its size (÷ 100: the half-width of a square one unit from the eye), colour and see-through, over the day.</summary>
	public TimeCurve Scale { get; init; }
	public TimeCurve Tint { get; init; }
	public TimeCurve Opacity { get; init; }

	/// <summary>
	/// Which way it is at an hour, in Guerrilla's axes (x east, y up, z north), as tod_shared_calculate_orbital_position:
	/// r = sin(acos(d)), a = ((hour + offset) mod 24) ÷ 24 × 2π, (r cos a, d, r sin a) turned about x, then about y.
	/// </summary>
	public Vec3 Direction( float hour )
	{
		float d = Math.Clamp( OffPlane, -1, 1 ), r = MathF.Sin( MathF.Acos( d ) );
		float a = (((hour + TimeOffset) % 24 + 24) % 24) / 24 * MathF.Tau;
		var v = new Vec3( r * MathF.Cos( a ), d, r * MathF.Sin( a ) );
		float rx = PlaneRotX * MathF.PI / 180, ry = PlaneRotY * MathF.PI / 180;
		v = new Vec3( v.X, v.Y * MathF.Cos( rx ) - v.Z * MathF.Sin( rx ), v.Z * MathF.Cos( rx ) + v.Y * MathF.Sin( rx ) );
		v = new Vec3( v.X * MathF.Cos( ry ) + v.Z * MathF.Sin( ry ), v.Y, v.Z * MathF.Cos( ry ) - v.X * MathF.Sin( ry ) );
		return Vec3.Normalize( v );
	}
}

/// <summary>A world's own time of day (.gtodx): its suns and moons, and whether the haze's ground follows the camera.</summary>
public sealed class WorldTimeOfDay
{
	public List<Orbital> Orbitals { get; } = new();
	public bool FogCameraFollow { get; }
	public bool HorizonMountains { get; }

	public WorldTimeOfDay( string text )
	{
		text ??= "";
		foreach ( var o in Table.Elements( Table.First( text, "orbitals" ), "orbital" ) )
		{
			float Number( string name ) => float.TryParse( Table.First( o, name ), NumberStyles.Float, CultureInfo.InvariantCulture, out float x ) ? x : 0;
			Orbitals.Add( new Orbital
			{
				Name = Table.First( o, "name" ).Trim(),
				Map = Table.WithoutEnding( Table.First( o, "map_name" ).Trim() ),
				Effect = Table.First( o, "effect_name" ).Trim(),
				PlaneRotX = Number( "plane_rot_x" ),
				PlaneRotY = Number( "plane_rot_y" ),
				OffPlane = Number( "distance_off_plane" ),
				TimeOffset = Number( "orbit_time_offset" ),
				AlphaBlend = Table.First( o, "alpha_blend" ).Trim() == "true",
				Scale = TimeCurve.Read( Table.First( o, "scale" ) ),
				Tint = TimeCurve.Read( Table.First( o, "tint" ) ),
				Opacity = TimeCurve.Read( Table.First( o, "opacity" ) ),
			} );
		}
		var rest = Table.Without( text, "orbitals" );
		FogCameraFollow = Table.First( rest, "fog_camera_follow" ).Trim() == "true";
		HorizonMountains = Table.First( rest, "horizon_mountain_enabled" ).Trim() == "true";
	}
}

/// <summary>
/// Which district each zone is in, from territories.xtbl: a territory's districts list their zones as "CCRR" (column, row), the
/// same numbers as a zone's name (terr01_CC_RR). Each district has its own time of day, &lt;territory&gt;_&lt;district&gt;.dtodx,
/// spaces as underscores (terr01_end_game).
/// </summary>
public sealed class Territory
{
	public string Name { get; }
	public List<string> Districts { get; } = new();
	readonly Dictionary<(int Column, int Row), int> _grid = new();

	public Territory( string table, string name )
	{
		Name = name;
		var territory = Table.Elements( Table.Rows( table ), "Territory" ).FirstOrDefault( x => Table.First( x, "Name" ).Trim().Equals( name, StringComparison.OrdinalIgnoreCase ) );
		if ( territory is null ) return;
		foreach ( var district in Table.Elements( Table.First( territory, "Districts" ), "District" ) )
		{
			int number = Districts.Count;
			Districts.Add( Table.First( district, "Name" ).Trim() );
			foreach ( var item in Table.Elements( Table.First( district, "Grid_index" ), "Grid_item" ) )
			{
				var index = Table.First( item, "Index" ).Trim();
				if ( index.Length == 4 && int.TryParse( index[..2], out int column ) && int.TryParse( index[2..], out int row ) ) _grid[(column, row)] = number;
			}
		}
	}

	public int Zones => _grid.Count;

	/// <summary>The district a zone is in, -1 if none.</summary>
	public int DistrictAt( int column, int row ) => _grid.TryGetValue( (column, row), out int district ) ? district : -1;

	/// <summary>The district's time of day's file.</summary>
	public string SetFile( int district ) => district < 0 ? $"{Name}_default.dtodx" : $"{Name}_{Districts[district].Replace( ' ', '_' )}.dtodx".ToLowerInvariant();

	/// <summary>
	/// The districts round a place and how much of each, as game_time_of_day_update_blend: the place's zone and its neighbours,
	/// weighted bilinearly by where in the zone it is. Place in zones: column and row, whole numbers at zones' middles.
	/// </summary>
	public Dictionary<int, float> Blend( float column, float row )
	{
		int c = (int)MathF.Floor( column ), r = (int)MathF.Floor( row );
		float u = column - c, v = row - r;
		var weights = new Dictionary<int, float>();
		void Add( int cc, int rr, float w )
		{
			if ( w <= 0 ) return;
			int d = DistrictAt( cc, rr );
			weights[d] = weights.GetValueOrDefault( d ) + w;
		}
		Add( c, r, (1 - u) * (1 - v) );
		Add( c + 1, r, u * (1 - v) );
		Add( c, r + 1, (1 - u) * v );
		Add( c + 1, r + 1, u * v );
		return weights;
	}
}
