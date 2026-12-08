using GeoMod.Formats;
using Quat = System.Numerics.Quaternion;
using Vec2 = System.Numerics.Vector2;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>Which way something lies and where.</summary>
public readonly record struct PartPlace( Vec3 Right, Vec3 Up, Vec3 Forward, Vec3 Position )
{
	public static readonly PartPlace None = new( Vec3.UnitX, Vec3.UnitY, Vec3.UnitZ, Vec3.Zero );

	public Vec3 Direction( Vec3 v ) => Right * v.X + Up * v.Y + Forward * v.Z;
	public Vec3 Point( Vec3 v ) => Direction( v ) + Position;

	/// <summary>Something placed on it.</summary>
	public PartPlace Of( PartPlace x ) => new( Direction( x.Right ), Direction( x.Up ), Direction( x.Forward ), Point( x.Position ) );
}

/// <summary>A place on one of a vehicle's parts: its name's hash.</summary>
public sealed record VehicleTag( uint Name, PartPlace Place );

/// <summary>A light: how it looks off and on, as submeshes of what it is on (-1: nothing).</summary>
public sealed record VehicleLight( VehicleLightKind Kind, PartPlace Place, int Off, int On, List<VehicleTag> Tags );

public enum VehicleLightKind { Other, Head, Fog, Tail, Brake, Reverse, Emergency, Strobe }

/// <summary>What a door turns on: an axis and a place in its parent's axes, and how far, in radians.</summary>
public sealed record VehicleHinge( Vec3 Axis, Vec3 Place, float Most );

/// <summary>A track's line: points round it, and which part each moves with (-1: none).</summary>
public sealed record VehicleTrack( Vec3 Centre, List<(Vec3 Point, int Part)> Points );

/// <summary>One of a vehicle's parts.</summary>
/// <param name="Parent">The part it is on; -1: the vehicle.</param>
/// <param name="Place">Where it is on that.</param>
/// <param name="Submesh">What it looks like, about its own place; -1: nothing.</param>
/// <param name="Shape">Its collision; -1: none.</param>
/// <param name="Durability">How tough it is: VCDT_ 0 to 6, invalid, weakest, weak, medium, strong, strongest, infinite.</param>
/// <param name="Material">Its physical material (m_mass_type): the hash, as its type's, of one of rfg_materials.xtbl's names.</param>
/// <param name="Flags">0x4 hinged, 0x20 has shapes in its parent's, 0x40 glass, 0x80 goes without debris, 0x100 blows the vehicle up.</param>
/// <param name="Volume">In cubic metres.</param>
public sealed record VehiclePart( string Name, VehiclePartType Type, int Parent, PartPlace Place, int Submesh, int Shape, VehicleHinge Hinge, List<VehicleTag> Tags, List<VehicleLight> Lights,
	int Durability = 0, uint Material = 0, uint Flags = 0, float Volume = 0 );

/// <summary>The kinds of parts, by the names whose hash the file has.</summary>
public enum VehiclePartType
{
	Other, Misc, FrontWheel, RearWheel, AxleWheel3, AxleWheel4, TreadWheelGround, TreadWheelIdler, TreadSegment, TrackSpline, Door, SteeringWheel, ExhaustPipe, Spotlight,
	DownThruster, Turret, SwingArm, SteeringJoint, WheelHub, WheelCollision, WheelBumpers, ChassisCollision, Wing, Light, Piston
}

/// <summary>
/// A vehicle (.ccar_pc with its .gcar_pc): its mesh, the parts it is made of and their places, lights, hinges, tracks and collision.
/// </summary>
/// <remarks>
/// Version 27; Re-Mars-tered's is 28, whose pointers are 8 bytes. Header: the collision (0x10; 0x20), the mesh block (0x24; 0x48), the list of materials
/// (0x2C; 0x58), how many (0x30; 0x60) and the texture names (0x34; 0x68), the chassis' submesh (0x40; 0x7C) and tags (0x44; 0x80), its collision shape
/// (0x4C; 0x98), volume, centre of mass (0x58; 0xAC) and inertia for each kilogramme (0x64; 0xB8), lights (0x8C and 0x90; 0xE8 and 0xF0), tracks (0x94,
/// the width of one of their links, 0x9C; 0xF8, 0xFC, 0x100), how many parts (0xA4; 0x10C), which follow (0xA8; 0x110), 240 bytes each (296): type,
/// flags (0x0C), parent (0x10), rotation (0x1C; 0x20), position (0x40; 0x44), name (0x4C; 0x50), submesh (0x74; 0x78), tags (0x78; 0x80), lights
/// (0x80; 0x98), hinge (0x88; 0xA8), collision shape (0xB4; 0xE0); both: durability (0x04), material (0x08), flags (0x0C); volume (0xBC; 0xF0, the
/// vehicle_component_data of Re-Mars-tered's PDB; the Steam Edition's EDF_Scout1 has the same volumes there).
/// Armageddon's version 30: the mesh block (0x24, version 9: <see cref="ModelMesh"/>), the list of materials (0x2C), how many (0x30), the texture names
/// (0x34), the chassis' submesh (0x40), how many parts (0x144), which follow, 264 bytes each: type (as Guerrilla's), parent (0x10), rotation (0x1C),
/// position (0x40), name (0x4C, cut off by a control letter), submesh (0xCC).
/// Its lights, tracks, tags and collision aren't read.
/// </remarks>
public sealed class VehicleFile
{
	public Vec3[] Positions { get; private set; }
	public Vec3[] Normals { get; private set; }
	public Vec3[] Tangents { get; private set; }
	public float[] TangentSigns { get; private set; }
	/// <summary>Three sets a vertex, those it has.</summary>
	public Vec2[][] Uvs { get; private set; }
	public List<List<MeshPart>> Submeshes { get; } = new();
	public List<GameMaterial> Materials { get; }

	public List<VehiclePart> Parts { get; } = new();
	/// <summary>Where each is on the vehicle.</summary>
	public List<PartPlace> Places { get; } = new();
	public int Chassis { get; }
	public List<VehicleTag> Tags { get; }
	public List<VehicleLight> Lights { get; }
	public List<VehicleTrack> Tracks { get; } = new();
	public float TrackLink { get; }
	public Vec3 CentreOfMass { get; }
	/// <summary>How hard it is to turn about x, y and z for each kilogramme.</summary>
	public Vec3 Inertia { get; }
	/// <summary>The chassis' collision shape.</summary>
	public int Shape { get; }

	/// <summary>Whether it is Armageddon's.</summary>
	public bool IsArmageddon { get; }

	const int ArmageddonVersion = 30, ArmageddonParts = 0x148, ArmageddonPartSize = 0x108;

	readonly byte[] _c;
	readonly bool _remastered;

	int I( int at ) => Bytes.I32( _c, at );
	int Field( int at, int remastered ) => I( _remastered ? remastered : at );
	Vec3 V( int at ) => new( Bytes.F32( _c, at ), Bytes.F32( _c, at + 4 ), Bytes.F32( _c, at + 8 ) );

	public VehicleFile( byte[] c, byte[] g )
	{
		_c = c;
		if ( I( 0 ) == ArmageddonVersion )
		{
			IsArmageddon = true;
			var mesh = new ModelMesh( c, I( 0x24 ), g );
			(Positions, Normals, Tangents, TangentSigns, Uvs) = (mesh.Positions, mesh.Normals, mesh.Tangents, mesh.TangentSigns, mesh.Uvs);
			foreach ( var parts in mesh.Submeshes ) Submeshes.Add( parts.Select( x => new MeshPart( x.Material, x.Triangles ) ).ToList() );
			Materials = GameMaterial.Read( c, I( 0x2C ), I( 0x30 ), I( 0x34 ), 0x24 );
			Chassis = Checked( I( 0x40 ) );
			Tags = new();
			Lights = new();
			Shape = -1;
			ReadArmageddonParts( I( 0x144 ) );
			return;
		}
		if ( I( 0 ) is not (27 or 28) ) throw new InvalidDataException( $"vehicle version {I( 0 )}" );
		_remastered = I( 0 ) == 28;
		ReadMesh( Field( 0x24, 0x48 ), g );
		Materials = GameMaterial.Read( c, Field( 0x2C, 0x58 ), Field( 0x30, 0x60 ), Field( 0x34, 0x68 ), 0x20, _remastered ? 8 : 4 );
		Chassis = Checked( Field( 0x40, 0x7C ) );
		Tags = ReadTags( Field( 0x44, 0x80 ) );
		Shape = Field( 0x4C, 0x98 );
		CentreOfMass = V( _remastered ? 0xAC : 0x58 );
		int inertia = _remastered ? 0xB8 : 0x64;
		Inertia = new Vec3( Bytes.F32( c, inertia ), Bytes.F32( c, inertia + 16 ), Bytes.F32( c, inertia + 32 ) );
		Lights = ReadLights( Field( 0x8C, 0xE8 ), Field( 0x90, 0xF0 ) );
		ReadParts( Field( 0xA4, 0x10C ) );
		TrackLink = Bytes.F32( c, _remastered ? 0xFC : 0x98 );
		ReadTracks( Field( 0x94, 0xF8 ), Field( 0x9C, 0x100 ) );
	}

	/// <summary>Its collision shapes' hulls; none of Armageddon's.</summary>
	public List<List<Vec3[]>> ReadShapes() => IsArmageddon ? new() : CollisionShapes.Read( _c, Field( 0x10, 0x20 ) );

	void ReadMesh( int m, byte[] g )
	{
		if ( I( m ) is not (6 or 4) ) throw new InvalidDataException( $"mesh block version {I( m )}" );
		int submeshes = Count( I( m + 0x10 ), 10_000 ), table = MeshBuffers.TableAt( m ), vertices = Count( I( m + 0x18 ), 10_000_000 );
		int size = Bytes.U8( _c, m + 0x1C ), uvSets = Bytes.U8( _c, m + 0x1E );
		int indices = Count( I( m + 0x24 ), 30_000_000 ), indexSize = Bytes.U8( _c, m + 0x2C ), topology = Bytes.U8( _c, m + 0x2D ), blocks = Bytes.U16( _c, m + 0x2E );
		if ( indexSize is not (2 or 4) || size < 16 + uvSets * 4 ) throw new InvalidDataException( $"{size}-byte vertices with {uvSets} UV sets, {indexSize}-byte indices" );
		int indexAt = MeshBuffers.IndexAt( 0 ), vertexAt = MeshBuffers.VertexAt( 0, indexSize, indices ), uvAt = size - 4 * uvSets;
		bool tangents = size >= 20 + uvSets * 4;

		Positions = new Vec3[vertices];
		Normals = new Vec3[vertices];
		Tangents = new Vec3[vertices];
		TangentSigns = new float[vertices];
		Uvs = new[] { new Vec2[vertices], new Vec2[vertices], new Vec2[vertices] };
		Vec3 Direction( int p ) => new Vec3( Bytes.U8( g, p ), Bytes.U8( g, p + 1 ), Bytes.U8( g, p + 2 ) ) / 127.5f - Vec3.One;
		for ( int i = 0; i < vertices; i++ )
		{
			int p = vertexAt + i * size;
			Positions[i] = new Vec3( Bytes.F32( g, p ), Bytes.F32( g, p + 4 ), Bytes.F32( g, p + 8 ) );
			Normals[i] = Vec3.Normalize( Direction( p + 12 ) );
			if ( tangents ) Tangents[i] = Direction( p + 16 );
			TangentSigns[i] = tangents && Bytes.U8( g, p + 19 ) < 128 ? -1 : 1;
			for ( int k = 0; k < Math.Min( uvSets, 3 ); k++ ) Uvs[k][i] = new Vec2( Bytes.I16( g, p + uvAt + 4 * k ), Bytes.I16( g, p + uvAt + 4 * k + 2 ) ) / 1024f;
		}

		int blockAt = table + submeshes * 44, next = 0;
		for ( int s = 0; s < submeshes; s++ )
		{
			var parts = new List<MeshPart>();
			int count = I( table + s * 44 );
			for ( int b = 0; b < count && next < blocks; b++, next++ )
			{
				int r = blockAt + next * 20, first = I( r + 4 ), many = I( r + 8 );
				if ( first < 0 || many < 0 || first + many > indices ) throw new InvalidDataException( $"render block {next} runs past the indices" );
				int Index( int i )
				{
					int v = indexSize == 2 ? Bytes.U16( g, indexAt + i * 2 ) : Bytes.I32( g, indexAt + i * 4 );
					return v >= 0 && v < vertices ? v : throw new InvalidDataException( $"vertex {v} of {vertices}" );
				}
				var triangles = new List<int>( many );
				for ( int i = 0; i + 2 < many; i += topology == 0 ? 1 : 3 )
				{
					int x = Index( first + i ), y = Index( first + i + 1 ), z = Index( first + i + 2 );
					if ( x == y || y == z || x == z ) continue;
					bool turned = topology == 0 && i % 2 != 0;
					triangles.Add( turned ? x : y );  // the other way round from Guerrilla's: s&box's front is anticlockwise
					triangles.Add( turned ? y : x );
					triangles.Add( z );
				}
				parts.Add( new MeshPart( Bytes.U16( _c, r ), triangles ) );
			}
			Submeshes.Add( parts );
		}
		if ( I( blockAt + blocks * 20 ) != I( m + 4 ) ) throw new InvalidDataException( "the mesh block doesn't end with its checksum" );
	}

	PartPlace ReadPlace( int at ) => new( V( at ), V( at + 12 ), V( at + 24 ), V( at + 36 ) );

	List<VehicleTag> ReadTags( int at )
	{
		var tags = new List<VehicleTag>();
		if ( at <= 0 ) return tags;
		int count = Count( I( at ), 1024 );
		for ( int k = 0, t = at + 4; k < count; k++, t += 52 ) tags.Add( new VehicleTag( Bytes.U32( _c, t ), ReadPlace( t + 4 ) ) );
		return tags;
	}

	List<VehicleLight> ReadLights( int count, int at )
	{
		var lights = new List<VehicleLight>();
		int size = _remastered ? 0x70 : 0x4C, on = _remastered ? 0x50 : 0x40, tags = _remastered ? 8 : 4;
		for ( int k = 0; k < Count( count, 64 ); k++, at += size )
		{
			var both = ReadTags( I( at + 0x34 + tags ) );
			both.AddRange( ReadTags( I( at + on + tags ) ) );
			lights.Add( new VehicleLight( s_lights.GetValueOrDefault( Bytes.U32( _c, at ) ), ReadPlace( at + 4 ), Checked( I( at + 0x34 ) ), Checked( I( at + on ) ), both ) );
		}
		return lights;
	}

	void ReadParts( int count )
	{
		for ( int k = 0; k < Count( count, 255 ); k++ )
		{
			int at = _remastered ? 0x110 + 0x128 * k : 0xA8 + 0xF0 * k;
			int F( int own, int remastered ) => I( at + (_remastered ? remastered : own) );
			int parent = F( 0x10, 0x10 ), hinge = F( 0x88, 0xA8 );
			if ( parent < -1 || parent >= count || parent == k ) throw new InvalidDataException( $"part {k} is on part {parent}" );
			Parts.Add( new VehiclePart(
				Bytes.Name( _c, at + (_remastered ? 0x50 : 0x4C), 40 ).ToLowerInvariant(), TypeOf( Bytes.U32( _c, at ) ), parent,
				new PartPlace( V( at + (_remastered ? 0x20 : 0x1C) ), V( at + (_remastered ? 0x2C : 0x28) ), V( at + (_remastered ? 0x38 : 0x34) ), V( at + (_remastered ? 0x44 : 0x40) ) ),
				Checked( F( 0x74, 0x78 ) ), F( 0xB4, 0xE0 ),
				hinge > 0 ? new VehicleHinge( V( hinge ), V( hinge + 12 ), Bytes.F32( _c, hinge + 24 ) ) : null,
				ReadTags( F( 0x78, 0x80 ) ), ReadLights( F( 0x80, 0x98 ), F( 0x84, 0xA0 ) ),
				I( at + 0x04 ), Bytes.U32( _c, at + 0x08 ), Bytes.U32( _c, at + 0x0C ), Bytes.F32( _c, at + (_remastered ? 0xF0 : 0xBC) ) ) );
		}
		PlaceParts();
	}

	void ReadArmageddonParts( int count )
	{
		for ( int k = 0; k < Count( count, 255 ); k++ )
		{
			int at = ArmageddonParts + ArmageddonPartSize * k, parent = I( at + 0x10 );
			if ( parent < -1 || parent >= count || parent == k ) throw new InvalidDataException( $"part {k} is on part {parent}" );
			var name = Bytes.Name( _c, at + 0x4C, 0x80 );
			int end = Array.FindIndex( name.ToCharArray(), x => x < ' ' );
			Parts.Add( new VehiclePart( (end < 0 ? name : name.Substring( 0, end )).ToLowerInvariant(), TypeOf( Bytes.U32( _c, at ) ), parent,
				new PartPlace( V( at + 0x1C ), V( at + 0x28 ), V( at + 0x34 ), V( at + 0x40 ) ), Checked( I( at + 0xCC ) ), -1, null, new(), new() ) );
		}
		PlaceParts();
	}

	/// <summary>Where each part is on the vehicle: on its parent, on its parent's and so on.</summary>
	void PlaceParts()
	{
		for ( int k = 0; k < Parts.Count; k++ )
		{
			var place = Parts[k].Place;
			int depth = 0;
			for ( int up = Parts[k].Parent; up >= 0; up = Parts[up].Parent )
			{
				if ( ++depth > Parts.Count ) throw new InvalidDataException( "parts on themselves" );
				place = Parts[up].Place.Of( place );
			}
			Places.Add( place );
		}
	}

	void ReadTracks( int count, int at )
	{
		int size = _remastered ? 0x20 : 0x18;
		for ( int k = 0; k < Count( count, 4 ); k++, at += size )
		{
			int points = Count( I( at ), 64 ), where = I( at + 0x10 ), parts = I( at + (_remastered ? 0x18 : 0x14) );
			var track = new VehicleTrack( V( at + 4 ), new() );
			for ( int p = 0; p < points; p++ ) track.Points.Add( (V( where + 12 * p ), I( parts + 4 * p )) );
			Tracks.Add( track );
		}
	}

	int Checked( int submesh ) => submesh >= -1 && submesh < Submeshes.Count ? submesh : throw new InvalidDataException( $"submesh {submesh} of {Submeshes.Count}" );

	static int Count( int value, int most ) => value >= 0 && value <= most ? value : throw new InvalidDataException( $"a count of {value}" );

	/// <summary>The types' names are hashed another way than its tags', which are as <see cref="Bytes.Hash"/> has it.</summary>
	internal static uint TurnedHash( string name )
	{
		uint hash = 0;
		foreach ( char c in name.ToLowerInvariant() ) hash = (hash << 6 | hash >> 26) ^ c;
		return hash;
	}

	static VehiclePartType TypeOf( uint hash ) => s_types.GetValueOrDefault( hash, VehiclePartType.Other );

	static readonly Dictionary<uint, VehiclePartType> s_types = Types();

	static readonly Dictionary<uint, VehicleLightKind> s_lights =
		new[] { VehicleLightKind.Head, VehicleLightKind.Fog, VehicleLightKind.Tail, VehicleLightKind.Brake, VehicleLightKind.Reverse, VehicleLightKind.Emergency, VehicleLightKind.Strobe }
			.ToDictionary( x => TurnedHash( $"{x}light_Mesh" ), x => x );

	static Dictionary<uint, VehiclePartType> Types()
	{
		var names = new (string Name, VehiclePartType Type)[]
		{
			("Misc.", VehiclePartType.Misc), ("Front Wheel", VehiclePartType.FrontWheel), ("Rear Wheel", VehiclePartType.RearWheel), ("Axel Wheel 3", VehiclePartType.AxleWheel3),
			("Axel Wheel 4", VehiclePartType.AxleWheel4), ("Tread Wheel Ground", VehiclePartType.TreadWheelGround), ("Tread Wheel Idler", VehiclePartType.TreadWheelIdler),
			("Tread Segment", VehiclePartType.TreadSegment), ("Track Spline", VehiclePartType.TrackSpline), ("Door", VehiclePartType.Door), ("Steering Wheel", VehiclePartType.SteeringWheel),
			("Exhaust Pipe", VehiclePartType.ExhaustPipe), ("Spotlight", VehiclePartType.Spotlight), ("Down Thruster", VehiclePartType.DownThruster), ("Turret Component", VehiclePartType.Turret),
			("Swing Arm", VehiclePartType.SwingArm), ("Steering Joint", VehiclePartType.SteeringJoint), ("Wheel Hub", VehiclePartType.WheelHub), ("Wheel Collision", VehiclePartType.WheelCollision),
			("Wheel_Bumpers", VehiclePartType.WheelBumpers), ("Chassis_Collision", VehiclePartType.ChassisCollision), ("Wing", VehiclePartType.Wing), ("Piston", VehiclePartType.Piston),
			("Headlight_Mesh", VehiclePartType.Light), ("Foglight_Mesh", VehiclePartType.Light), ("Taillight_Mesh", VehiclePartType.Light), ("Brakelight_Mesh", VehiclePartType.Light),
			("Reverselight_Mesh", VehiclePartType.Light), ("Emergencylight_Mesh", VehiclePartType.Light), ("Strobelight_Mesh", VehiclePartType.Light),
			("Taillight_Glare", VehiclePartType.Light), ("Brakelight_Glare", VehiclePartType.Light), ("Emergencylight_Glare", VehiclePartType.Light), ("Reverselight_Glare", VehiclePartType.Light),
		};
		return names.ToDictionary( x => TurnedHash( x.Name ), x => x.Type );
	}
}
