using System.Globalization;
using GeoMod.Characters;
using GeoMod.Formats;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// A vehicle as a model: a bone for what doesn't move, one for each part, and one for each of its lights as they look off and on. Below it there are its
/// parts (parts.txt, see <see cref="PartsText"/>), the places on them (tags.txt), and one link of its tracks (link.vmdl).
/// </summary>
public class VehicleLoader : ResourceLoader<GuerrillaMount>
{
	readonly string _mesh;
	readonly string _kind;

	/// <param name="kind">Its Special_Vehicle_Type.</param>
	public VehicleLoader( string mesh, string kind )
	{
		_mesh = mesh;
		_kind = kind;
	}

	string File => _mesh + ".ccar_pc";

	VehicleFile Read() => new( Host.ReadFile( File ), Host.ReadFile( _mesh + ".gcar_pc" ) ?? throw new InvalidDataException( $"{File} has no buffers" ) );

	/// <summary>rfg_materials.xtbl's Density (kilograms a cubic metre) by its name's hash as a part's material has it.</summary>
	Dictionary<uint, float> Densities()
	{
		var densities = new Dictionary<uint, float>();
		foreach ( var row in Table.Elements( Table.Rows( Host.TableText( "rfg_materials.xtbl" ) ), "Material" ) )
			if ( float.TryParse( Table.First( row, "Density" ), NumberStyles.Float, CultureInfo.InvariantCulture, out float density ) )
				densities.TryAdd( VehicleFile.TurnedHash( Table.First( row, "Name" ) ), density );
		return densities;
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = name.StartsWith( "link" ) ? ResourceType.Model : ResourceType.Text;
		return name switch
		{
			"parts.txt" => new VehicleTextLoader( () => PartsText( Read(), Densities() ) ),
			"tags.txt" => new VehicleTextLoader( () => TagsText( Read() ) ),
			"link.vmdl" or "link" => new VehicleLinkLoader( this ),
			_ => null,
		};
	}

	protected override object Load()
	{
		var file = Read();
		var bones = BonesOf( file );
		var meshes = new Dictionary<int, (List<CharacterVertex> Vertices, List<int> Indices)>();
		for ( int b = 0; b < bones.Count; b++ )
			if ( IsDrawn( bones[b] ) ) Add( file, bones[b].Submesh, bones[b].Place, b, meshes );

		var builder = Model.Builder.WithName( Path );
		foreach ( var bone in bones ) builder.AddBone( bone.Name, Units.Point( bone.Place.Position ), Rotation.Identity, bone.Parent < 0 ? null : bones[bone.Parent].Name );
		AddMeshes( builder, file, meshes );
		AddHulls( builder, file );
		return builder.Create();
	}

	/// <summary>A link of its tracks, about its own place.</summary>
	public Model LoadLink( string path )
	{
		var file = Read();
		if ( file.Parts.Find( x => x.Type == VehiclePartType.TreadSegment && x.Submesh >= 0 ) is not { } link ) return null;
		var meshes = new Dictionary<int, (List<CharacterVertex> Vertices, List<int> Indices)>();
		Add( file, link.Submesh, PartPlace.None, 0, meshes );
		var builder = Model.Builder.WithName( path );
		AddMeshes( builder, file, meshes );
		return builder.Create();
	}

	/// <param name="Part">What it is; null for the chassis' and the lights'.</param>
	/// <param name="Light">The light it is, as it looks off or on.</param>
	sealed record Bone( string Name, int Parent, PartPlace Place, int Submesh, VehiclePart Part, VehicleLight Light, bool On );

	static List<Bone> BonesOf( VehicleFile file )
	{
		var bones = new List<Bone> { new( "chassis", -1, PartPlace.None, file.Chassis, null, null, false ) };
		var names = new HashSet<string> { "chassis" };
		for ( int k = 0; k < file.Parts.Count; k++ )
		{
			var part = file.Parts[k];
			// Two bones may not share a name
			var name = part.Name;
			for ( int n = 2; !names.Add( name ); n++ ) name = $"{part.Name}_{n}";
			bones.Add( new Bone( name, part.Parent + 1, file.Places[k], part.Submesh, part, null, false ) );
		}
		void AddLight( VehicleLight light, int parent )
		{
			var place = bones[parent].Place.Of( light.Place );
			int number = bones.Count;
			bones.Add( new Bone( $"light_{number}_off", parent, place, light.Off, null, light, false ) );
			bones.Add( new Bone( $"light_{number}_on", parent, place, light.On, null, light, true ) );
		}
		foreach ( var light in file.Lights ) AddLight( light, 0 );
		for ( int k = 0; k < file.Parts.Count; k++ )
			foreach ( var light in file.Parts[k].Lights ) AddLight( light, k + 1 );
		return bones;
	}

	/// <summary>What is there only for collision isn't drawn, nor are the wheels a tank rolls on, which has others and tracks to be seen.</summary>
	bool IsDrawn( Bone bone ) => bone.Submesh >= 0 && bone.Part?.Type switch
	{
		VehiclePartType.WheelCollision or VehiclePartType.WheelBumpers or VehiclePartType.ChassisCollision or VehiclePartType.TreadSegment or VehiclePartType.TrackSpline => false,
		VehiclePartType.FrontWheel or VehiclePartType.RearWheel => _kind is not ("Tank" or "Artillery Tank"),
		_ => true,
	};

	static void Add( VehicleFile file, int submesh, PartPlace place, int bone, Dictionary<int, (List<CharacterVertex> Vertices, List<int> Indices)> meshes )
	{
		foreach ( var part in file.Submeshes[submesh] )
		{
			if ( !meshes.TryGetValue( part.Material, out var mesh ) ) meshes[part.Material] = mesh = (new(), new());
			var numbers = new Dictionary<int, int>();
			foreach ( int from in part.Triangles )
			{
				if ( !numbers.TryGetValue( from, out int to ) )
				{
					numbers[from] = to = mesh.Vertices.Count;
					var normal = Units.Direction( place.Direction( file.Normals[from] ) );
					var along = Units.Direction( place.Direction( file.Tangents[from] ) );
					if ( along.LengthSquared < 0.01f ) along = Vector3.Cross( normal, MathF.Abs( normal.z ) > 0.9f ? Vector3.Forward : Vector3.Up ).Normal;
					Vector2 Uv( int set ) => new( file.Uvs[set][from].X, file.Uvs[set][from].Y );
					mesh.Vertices.Add( new CharacterVertex
					{
						Position = Units.Point( place.Point( file.Positions[from] ) ),
						Normal = normal,
						Tangent = new Vector4( along.x, along.y, along.z, -file.TangentSigns[from] ),
						Uv0 = Uv( 0 ),
						Uv1 = Uv( 1 ),
						Uv2 = Uv( 2 ),
						Bones = new Color32( (byte)bone, 0, 0, 0 ),
						Weights = new Color32( 255, 0, 0, 0 ),
					} );
				}
				mesh.Indices.Add( to );
			}
		}
	}

	void AddMeshes( ModelBuilder builder, VehicleFile file, Dictionary<int, (List<CharacterVertex> Vertices, List<int> Indices)> meshes )
	{
		foreach ( var (material, (vertices, indices)) in meshes )
		{
			if ( indices.Count == 0 ) continue;
			var mesh = new Mesh( Host.VehicleMaterial( File, material < file.Materials.Count ? file.Materials[material] : new GameMaterial() ) );
			mesh.CreateVertexBuffer<CharacterVertex>( vertices.Count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = BBox.FromPoints( vertices.Select( x => x.Position ) );
			builder.AddMesh( mesh );
		}
	}

	/// <summary>Its collision, but for the wheels', which roll.</summary>
	static void AddHulls( ModelBuilder builder, VehicleFile file )
	{
		var shapes = file.ReadShapes();
		void AddShape( int shape, PartPlace place )
		{
			if ( shape < 0 || shape >= shapes.Count ) return;
			foreach ( var hull in shapes[shape] )
				if ( hull.Length >= 4 ) builder.AddCollisionHull( hull.Select( x => Units.Point( place.Point( x ) ) ).ToList() );
		}
		AddShape( file.Shape, PartPlace.None );
		for ( int k = 0; k < file.Parts.Count; k++ )
		{
			var part = file.Parts[k];
			if ( part.Type is VehiclePartType.FrontWheel or VehiclePartType.RearWheel or VehiclePartType.AxleWheel3 or VehiclePartType.AxleWheel4 or VehiclePartType.TreadWheelGround
				or VehiclePartType.TreadWheelIdler or VehiclePartType.TreadSegment or VehiclePartType.WheelCollision or VehiclePartType.WheelBumpers or VehiclePartType.ChassisCollision ) continue;
			if ( part.Shape != file.Shape ) AddShape( part.Shape, file.Places[k] );
		}
	}

	static string Text( params float[] numbers ) => string.Join( '\t', numbers.Select( x => x.ToString( "R", CultureInfo.InvariantCulture ) ) );
	static string Text( Vector3 v ) => Text( v.x, v.y, v.z );

	static string Text( PartPlace place )
	{
		var turn = Rotation.LookAt( Units.Direction( Vec3.Normalize( place.Forward ) ), Units.Direction( Vec3.Normalize( place.Up ) ) );
		return $"{Text( Units.Point( place.Position ) )}\t{Text( turn.x, turn.y, turn.z, turn.w )}";
	}

	/// <summary>
	/// What it is made of, for game code, in s&amp;box's inches and axes. A line each, with tabs between:
	/// "body", its centre of mass (3) and its inertia for each kilogramme about its right, up and forward (Guerrilla's, in square metres);
	/// "part", its bone, its name, what it is (VehiclePartType's names), the bone it is on, where it is on the vehicle (3) and how it is turned (4: x, y, z, w), the box it
	/// fills about its place (3 and 3), its durability, flags, volume (cubic metres) and its material's density (rfg_materials.xtbl's Density, 0 if not
	/// known); "hinge", the bone, what it turns on (3) and where that goes through (3) in its parent's axes and how far it turns (radians);
	/// "light", its kind, its bones off and on, the bone it is on and where it is (3); "track", the middle (3) and how long one of its links is, then for each point round it "point", the bone it moves
	/// with and where it is (3).
	/// </summary>
	static string PartsText( VehicleFile file, Dictionary<uint, float> densities )
	{
		var lines = new List<string> { $"body\t{Text( Units.Point( file.CentreOfMass ) )}\t{Text( file.Inertia.X, file.Inertia.Y, file.Inertia.Z )}" };
		// The chassis' own shape, each of its hulls as the box it fills (a walker's chassis is a body of its own)
		var shapes = file.ReadShapes();
		if ( file.Shape >= 0 && file.Shape < shapes.Count )
			foreach ( var hull in shapes[file.Shape] )
				if ( hull.Length >= 4 && BBox.FromPoints( hull.Select( x => Units.Point( x ) ) ) is var box ) lines.Add( $"hull\t{Text( box.Mins )}\t{Text( box.Maxs )}" );
		var bones = BonesOf( file );
		for ( int b = 0; b < bones.Count; b++ )
		{
			var (name, parent, place, submesh, part, light, on) = bones[b];
			if ( part is not null )
			{
				var box = BoxOf( file, submesh );
				lines.Add( $"part\t{b}\t{name}\t{part.Type}\t{parent}\t{Text( place )}\t{Text( box.Mins )}\t{Text( box.Maxs )}\t{part.Durability}\t{part.Flags}\t{Text( part.Volume )}\t{Text( densities.GetValueOrDefault( part.Material ) )}" );
				if ( part.Hinge is { } hinge ) lines.Add( $"hinge\t{b}\t{Text( Units.Direction( hinge.Axis ) )}\t{Text( Units.Point( hinge.Place ) )}\t{Text( hinge.Most )}" );
			}
			else if ( light is not null && on ) lines.Add( $"light\t{light.Kind}\t{b - 1}\t{b}\t{parent}\t{Text( Units.Point( place.Position ) )}" );
		}
		foreach ( var track in file.Tracks )
		{
			lines.Add( $"track\t{Text( Units.Point( track.Centre ) )}\t{Text( Units.Point( new Vec3( 0, file.TrackLink, 0 ) ).z )}" );
			foreach ( var (point, part) in track.Points ) lines.Add( $"point\t{part + 1}\t{Text( Units.Point( point ) )}" );
		}
		return string.Join( '\n', lines );
	}

	/// <summary>The box a submesh fills.</summary>
	static BBox BoxOf( VehicleFile file, int submesh )
	{
		var points = new List<Vector3>();
		if ( submesh >= 0 )
			foreach ( var part in file.Submeshes[submesh] ) points.AddRange( part.Triangles.Select( x => Units.Point( file.Positions[x] ) ) );
		return points.Count == 0 ? new BBox( Vector3.Zero, Vector3.Zero ) : BBox.FromPoints( points );
	}

	/// <summary>The places on it, as a character's TagsLoader writes them. Those whose name isn't known have its hash.</summary>
	static string TagsText( VehicleFile file )
	{
		var names = s_names.ToDictionary( Bytes.Hash );
		var lines = new List<string>();
		void Add( List<VehicleTag> tags, int bone )
		{
			foreach ( var tag in tags ) lines.Add( $"{names.GetValueOrDefault( tag.Name, tag.Name.ToString( "x8" ) )}\t{bone}\t{Text( tag.Place )}" );
		}
		var bones = BonesOf( file );
		Add( file.Tags, 0 );
		for ( int b = 1; b < bones.Count; b++ )
		{
			if ( bones[b].Part is { } part ) Add( part.Tags, b );
			else if ( bones[b].On ) Add( bones[b].Light.Tags, b );
		}
		return string.Join( '\n', lines );
	}

	static readonly string[] s_names =
	{
		"driver", "passenger_1", "passenger_2", "passenger_3", "passenger_4", "passenger_5", "passenger_6", "passenger_7", "passenger_8", "passenger_9", "passenger_10",
		"turret_1", "turret_2", "turret_3", "turret_4", "turret_body", "turret_body_2", "turret_head", "turret_swivel", "turret_swivel_2", "altturretfx", "mg_effect", "muzzle_flash", "suspension_pivot", "engine", "gas_tank", "exhaust",
		"headlight", "headlightsecondary_glar", "taillight_glare", "brakelight_glare", "reverselight_glare", "emergencylight_glare",
		"large_thruster_1", "large_thruster_2", "med_thruster_1", "med_thruster_2", "contrail_1", "contrail_2",
	};
}

/// <summary>A text made when it is asked for.</summary>
public class VehicleTextLoader : ResourceLoader<GuerrillaMount>
{
	readonly Func<string> _text;

	public VehicleTextLoader( Func<string> text ) => _text = text;

	protected override object Load() => _text();
}

/// <summary>One link of a vehicle's tracks.</summary>
public class VehicleLinkLoader : ResourceLoader<GuerrillaMount>
{
	readonly VehicleLoader _of;

	public VehicleLinkLoader( VehicleLoader of ) => _of = of;

	protected override object Load() => _of.LoadLink( Path );
}
