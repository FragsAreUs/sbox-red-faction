using System.Globalization;
using System.Threading.Tasks;
using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>What a vehicle's model is made of, as the mount's VehicleLoader lists it, and the places on it.</summary>
public sealed class VehicleShape
{
	/// <summary>How many of s&amp;box's inches a metre is.</summary>
	public const float M = 39.37f;

	/// <param name="On">The bone it is on.</param>
	/// <param name="Place">Where it is on the vehicle, in s&amp;box's units and axes.</param>
	/// <param name="Size">What it looks like fills, about its place.</param>
	/// <param name="Durability">VCDT_ 0 to 6: invalid, weakest, weak, medium, strong, strongest, infinite.</param>
	/// <param name="Flags">0x4 hinged, 0x40 glass, 0x80 goes without debris, 0x100 blows the vehicle up.</param>
	/// <param name="Volume">In cubic metres.</param>
	/// <param name="Density">Its material's, in kilograms a cubic metre; 0 if not known.</param>
	public sealed record Part( int Bone, string Name, string Type, int On, Transform Place, BBox Size, int Durability = 0, uint Flags = 0, float Volume = 0, float Density = 0 )
	{
		/// <summary>In Guerrilla's axes and metres.</summary>
		public Vec3 Position => ToGame( Place.Position );
	}

	/// <param name="Axis">What it turns on, and where that goes through, in the axes of the bone it is on.</param>
	/// <param name="Most">In degrees.</param>
	public sealed record Hinge( int Bone, Vector3 Axis, Vector3 Through, float Most );

	/// <param name="Parent">The bone it is on.</param>
	public sealed record Light( string Kind, int Off, int On, int Parent, Vector3 Place );

	/// <param name="Link">How long one of its links is.</param>
	public sealed record Track( Vector3 Centre, float Link, List<(int Bone, Vector3 Place)> Points );

	/// <param name="Place">Where it is from the part, in its axes.</param>
	public sealed record Tag( string Name, int Bone, Transform Place );

	/// <summary>In Guerrilla's axes and metres.</summary>
	public Vec3 CentreOfMass { get; private set; }
	/// <summary>How hard it is to turn about its right, up and forward for each kilogramme.</summary>
	public Vec3 Inertia { get; private set; }
	public List<Part> Parts { get; } = new();
	public List<Hinge> Hinges { get; } = new();
	/// <summary>The boxes the chassis' own shape's hulls fill, in its axes.</summary>
	public List<BBox> ChassisHulls { get; } = new();
	public List<Light> Lights { get; } = new();
	public List<Track> Tracks { get; } = new();
	public List<Tag> Tags { get; } = new();

	// Loops, not Find with a lambda: posing vehicles asks these for each bone each frame, and each lambda that took its argument made a closure
	public Part OnBone( int bone )
	{
		foreach ( var part in Parts )
			if ( part.Bone == bone ) return part;
		return null;
	}

	public Part Named( string name )
	{
		foreach ( var part in Parts )
			if ( part.Name == name ) return part;
		return null;
	}

	public Tag Find( string tag )
	{
		foreach ( var each in Tags )
			if ( each.Name == tag ) return each;
		return null;
	}

	/// <summary>A place or direction in Guerrilla's axes and metres.</summary>
	public static Vec3 ToGame( Vector3 v ) => new Vec3( -v.y, v.z, v.x ) / M;
	public static Vector3 FromGame( Vec3 v ) => new Vector3( v.Z, -v.X, v.Y ) * M;
	/// <summary>How something spins: Guerrilla's axes are left-handed.</summary>
	public static Vec3 SpinToGame( Vector3 v ) => new( v.y, -v.z, -v.x );
	public static Vector3 SpinFromGame( Vec3 v ) => new( -v.Z, v.X, -v.Y );

	public VehicleShape( string parts, string tags )
	{
		foreach ( var line in parts.Split( '\n' ) )
		{
			var words = line.TrimEnd( '\r' ).Split( '\t' );
			float F( int n ) => float.Parse( words[n], CultureInfo.InvariantCulture );
			int I( int n ) => int.Parse( words[n], CultureInfo.InvariantCulture );
			Vector3 V( int n ) => new( F( n ), F( n + 1 ), F( n + 2 ) );
			Transform T( int n ) => new( V( n ), new Rotation( F( n + 3 ), F( n + 4 ), F( n + 5 ), F( n + 6 ) ) );
			switch ( words[0] )
			{
				case "body":
					CentreOfMass = ToGame( V( 1 ) );
					Inertia = new Vec3( F( 4 ), F( 5 ), F( 6 ) );
					break;
				case "part":
					bool more = words.Length > 21;
					Parts.Add( new Part( I( 1 ), words[2], words[3], I( 4 ), T( 5 ), new BBox( V( 12 ), V( 15 ) ), more ? I( 18 ) : 0, more ? uint.Parse( words[19], CultureInfo.InvariantCulture ) : 0,
						more ? F( 20 ) : 0, more ? F( 21 ) : 0 ) );
					break;
				case "hull": ChassisHulls.Add( new BBox( V( 1 ), V( 4 ) ) ); break;
				case "hinge": Hinges.Add( new Hinge( I( 1 ), V( 2 ), V( 5 ), F( 8 ).RadianToDegree() ) ); break;
				case "light": Lights.Add( new Light( words[1], I( 2 ), I( 3 ), I( 4 ), V( 5 ) ) ); break;
				case "track": Tracks.Add( new Track( V( 1 ), F( 4 ), new() ) ); break;
				case "point": Tracks[^1].Points.Add( (I( 1 ), V( 2 )) ); break;
			}
		}
		foreach ( var line in tags.Split( '\n' ) )
		{
			var words = line.TrimEnd( '\r' ).Split( '\t' );
			if ( words.Length < 9 ) continue;
			float F( int n ) => float.Parse( words[n], CultureInfo.InvariantCulture );
			Tags.Add( new Tag( words[0], int.Parse( words[1] ), new Transform( new Vector3( F( 2 ), F( 3 ), F( 4 ) ), new Rotation( F( 5 ), F( 6 ), F( 7 ), F( 8 ) ) ) ) );
		}
	}

	/// <param name="model">The model's path.</param>
	public static async Task<VehicleShape> Load( string model )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		async Task<string> Text( string name ) => mount?.GetByPath( $"{model}/{name}" ) is { } loader ? await loader.GetOrCreate() as string : null;
		return await Text( "parts.txt" ) is { } parts && await Text( "tags.txt" ) is { } tags ? new VehicleShape( parts, tags ) : null;
	}
}
