using System.Globalization;
using System.Threading.Tasks;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>Guerrilla's vehicles in its own numbers (the mount's VehicleTable.Listing is the list).</summary>
public sealed class VehicleData
{
	/// <summary>Values by their path, one after the other where there are more.</summary>
	public sealed class Row
	{
		readonly Dictionary<string, List<string>> _values = new();
		readonly Dictionary<string, float> _numbers = new();

		public void Add( string path, string value )
		{
			if ( !_values.TryGetValue( path, out var list ) ) _values[path] = list = new();
			list.Add( value );
		}

		public string Text( string path ) => _values.TryGetValue( path, out var list ) ? list[0] : null;
		public List<string> All( string path ) => _values.TryGetValue( path, out var list ) ? list : new();
		/// <summary>Whether a path has a value. A loop, no lambda and no list: vehicles ask theirs each frame.</summary>
		public bool Has( string path, string value )
		{
			if ( !_values.TryGetValue( path, out var list ) ) return false;
			foreach ( var each in list )
				if ( string.Equals( each, value, StringComparison.OrdinalIgnoreCase ) ) return true;
			return false;
		}
		public bool Yes( string path ) => Has( path, "true" );

		public float Number( string path, float without = 0 )
		{
			if ( !_numbers.TryGetValue( path, out float value ) ) _numbers[path] = value = Parse( Text( path ), float.NaN );
			return float.IsNaN( value ) ? without : value;
		}

		public List<float> Numbers( string path ) => All( path ).Select( x => Parse( x, 0 ) ).ToList();
		public bool Any( string path )
		{
			foreach ( var key in _values.Keys )
				if ( key.StartsWith( path ) ) return true;
			return false;
		}
		/// <summary>Something's x, y and z, in Guerrilla's axes and metres.</summary>
		public Vec3 Vector( string path ) => new( Number( $"{path}/x" ), Number( $"{path}/y" ), Number( $"{path}/z" ) );

		static float Parse( string text, float without ) => float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : without;
	}

	/// <summary>A turret it has.</summary>
	/// <param name="Seat">The place of who fires it.</param>
	/// <param name="Tag">Where on the vehicle it is.</param>
	public sealed record Mount( string Turret, string Seat, string Tag );

	public string Name { get; init; }
	public string Mesh { get; private set; }
	public Row Values { get; } = new();
	/// <summary>The list it is in.</summary>
	public List Of { get; private init; }

	public string Model => $"mount://{Edition.Ident}/vehicles/{Mesh}.vmdl";
	/// <summary>Automobile, Walker, Flyer or Tharsis_gun.</summary>
	public string Class => Values.Text( "vehicleclass" ) ?? "Automobile";
	public bool IsTank => Values.Text( "special_vehicle_type" ) is "Tank" or "Artillery Tank";
	public float Mass => Values.Number( "mass", 1000 );

	public List<Mount> Mounts
	{
		get
		{
			var mounts = new List<Mount>();
			for ( int k = 0; Values.Any( $"turrets/{k}/" ); k++ )
				if ( Values.Text( $"turrets/{k}/attachedturret" ) is { } turret )
					mounts.Add( new Mount( turret.ToLowerInvariant(), Values.Text( $"turrets/{k}/seat" ) ?? "", (Values.Text( $"turrets/{k}/proppoint" ) ?? "").ToLowerInvariant() ) );
			return mounts;
		}
	}

	/// <summary>All of them.</summary>
	public sealed class List
	{
		public Dictionary<string, VehicleData> Vehicles { get; } = new();
		public Dictionary<string, Row> Turrets { get; } = new();
		public Dictionary<string, Row> Engines { get; } = new();
		public Dictionary<string, Row> Tires { get; } = new();
		public Dictionary<string, Row> Interactions { get; } = new();
		public Row Tweaks { get; } = new();
		/// <summary>What wheels sound like on the ground.</summary>
		public Row Surface { get; } = new();

		public List( string text )
		{
			Row row = null;
			VehicleData vehicle = null;
			Row Named( Dictionary<string, Row> rows, string name ) => rows[name] = new Row();
			foreach ( var line in text.Split( '\n' ) )
			{
				var parts = line.TrimEnd( '\r' ).Split( '\t' );
				if ( parts.Length < 2 ) continue;
				var kind = parts[0] switch { "turret" => Turrets, "engine" => Engines, "tires" => Tires, "interaction" => Interactions, _ => null };
				if ( kind is null && parts[0] is not ("vehicle" or "tweaks" or "surface") )
				{
					if ( vehicle is not null && parts[0] == "mesh" ) vehicle.Mesh = parts[1];
					else row?.Add( parts[0], parts[1] );
					continue;
				}
				vehicle = null;
				if ( parts[0] == "vehicle" )
				{
					Vehicles[parts[1]] = vehicle = new VehicleData { Name = parts[1], Of = this };
					row = vehicle.Values;
				}
				else row = parts[0] == "tweaks" ? Tweaks : parts[0] == "surface" ? Surface : Named( kind, parts[1] );
			}
		}

		/// <summary>The vehicle of a name, or the first whose name has it in it. Null if there is none.</summary>
		public VehicleData Find( string name )
		{
			name = name.ToLowerInvariant();
			if ( Vehicles.TryGetValue( name, out var vehicle ) ) return vehicle;
			return Vehicles.Keys.Where( x => x.Contains( name ) ).OrderBy( x => x ).Select( x => Vehicles[x] ).FirstOrDefault();
		}
	}

	static Task<List> s_list;
	static string s_edition;

	/// <summary>The edition's, read once. Null if the mount has none.</summary>
	public static Task<List> Load()
	{
		if ( s_edition != Edition.Ident ) s_list = null;
		s_edition = Edition.Ident;
		return s_list ??= Read( Edition.Ident );
	}

	static async Task<List> Read( string edition )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( edition );
		return mount?.GetByPath( $"mount://{edition}/vehicles.txt" ) is { } loader && await loader.GetOrCreate() is string list ? new List( list ) : null;
	}
}
