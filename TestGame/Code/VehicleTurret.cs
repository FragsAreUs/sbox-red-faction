using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// A vehicle's turret, or one that stands on its own (StandingTurret): turns to what it is aimed at, as fast and as far as Guerrilla's. Its weapons are
/// fired by its scene's <see cref="VehicleGuns"/>.
/// </summary>
public sealed class VehicleTurret
{
	const float M = VehicleShape.M;

	/// <summary>A model of it that isn't the vehicle's own, and the places on it.</summary>
	sealed class Piece
	{
		public Model Model;
		public SceneObject Shown;
		public readonly Dictionary<string, Transform> Tags = new();
		/// <summary>Where it is in the world.</summary>
		public Transform Place;

		public void Pose( SceneWorld world )
		{
			if ( Model is null ) return;
			Shown ??= new SceneObject( world, Model, Place );
			Shown.Transform = Place;
		}
	}

	readonly VehicleData.Row _row;
	readonly VehicleData.Mount _mount;
	readonly VehicleShape.Tag _base;
	readonly VehicleShape.Part _middle, _top;
	readonly VehicleShape.Tag _body, _head, _second;
	Piece _middleItem, _gun;
	GuerrillaLoop _turning;
	bool _turns, _wasTurning;
	float _turnedAt = -1;
	/// <summary>How far it turns to the right and to the left, in degrees.</summary>
	readonly float _most, _least;
	/// <summary>Where a standing one is: in the world, the top of its base.</summary>
	readonly Func<Transform> _stands;

	/// <summary>The vehicle it is on; null for one that stands on its own.</summary>
	public GuerrillaVehicle Vehicle { get; }
	/// <summary>What it belongs to: its vehicle, or what stands.</summary>
	public GameObject Owner { get; }
	/// <summary>How fast it goes, in inches a second.</summary>
	public Vector3 Velocity => Vehicle.IsValid() ? Vehicle.Velocity : Vector3.Zero;
	public VehicleData.Mount Mount => _mount;
	/// <summary>Its row of turrets.xtbl.</summary>
	public VehicleData.Row Row => _row;
	/// <summary>Where it stands, in the world: its foot.</summary>
	public Transform Foot => Base;
	/// <summary>The place of who fires it: "driver", "passenger_1" or "none".</summary>
	public string Seat => _mount.Seat;
	public string Weapon { get; }
	public string SecondWeapon { get; }
	/// <summary>To the right, and up, in radians.</summary>
	public float Heading { get; private set; }
	public float Pitch { get; private set; }
	/// <summary>What it is aimed at, in the world; null: at nothing.</summary>
	public Vector3? Aim { get; set; }
	/// <summary>It turns to Aim at once rather than at its speed, as Guerrilla's mouse turns a turret (see TurretGunner).</summary>
	public bool AtOnce { get; set; }
	/// <summary>Whether what it is aimed at is within 15 degrees of where it points.</summary>
	public bool InArc { get; private set; }

	public VehicleTurret( GuerrillaVehicle vehicle, VehicleData.Mount mount, VehicleData.Row row )
	{
		Vehicle = vehicle;
		Owner = vehicle.GameObject;
		_mount = mount;
		_row = row;
		Weapon = row.Text( "weapon" )?.ToLowerInvariant();
		SecondWeapon = row.Text( "secondaryweapon" )?.ToLowerInvariant();
		(_most, _least) = (row.Number( "hfovpos", 180 ), row.Number( "hfovneg", -180 ));
		var shape = vehicle.Shape;
		_base = shape.Find( mount.Tag );
		VehicleShape.Part Part( string name ) => name is null ? null : shape.Parts.Find( x => string.Equals( x.Name, name, StringComparison.OrdinalIgnoreCase ) );
		_middle = Part( row.Text( "turretmiddle/component" ) );
		_top = Part( row.Text( "turrettop/component" ) );
		if ( _middle is not null )
		{
			_body = shape.Tags.Find( x => x.Bone == _middle.Bone && x.Name == "turret_body" );
		}
		if ( _top is not null ) _head = shape.Tags.Find( x => x.Bone == _top.Bone && x.Name == "turret_head" );
		_second = shape.Tags.Find( x => x.Name == "mg_effect" && (x.Bone == _top?.Bone || x.Bone == _middle?.Bone) );
	}

	/// <summary>One that stands on its own, on what <paramref name="stands"/> gives.</summary>
	/// <param name="limit">How far it turns either way, in degrees; null: as far as its row has it.</param>
	public VehicleTurret( GameObject owner, VehicleData.Row row, Func<Transform> stands, float? limit )
	{
		Owner = owner;
		_row = row;
		_stands = stands;
		_mount = new VehicleData.Mount( "", "driver", "" );
		Weapon = row.Text( "weapon" )?.ToLowerInvariant();
		SecondWeapon = row.Text( "secondaryweapon" )?.ToLowerInvariant();
		(_most, _least) = limit is { } either ? (either, -either) : (row.Number( "hfovpos", 180 ), row.Number( "hfovneg", -180 ));
	}

	/// <summary>Its models.</summary>
	public async Task Load()
	{
		if ( _row.Text( "turretmiddle/item" ) is { } item ) _middleItem = await Load( item );
		if ( _row.Text( "weapon_thing" ) is { } thing ) _gun = await Load( thing );
	}

	/// <summary>A thing of items_3d.xtbl: among the weapons if one is made of it, else among the items, where turrets' are.</summary>
	static async Task<Piece> Load( string thing )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		var path = $"mount://{Edition.Ident}/weapons/{thing.ToLowerInvariant()}.vmdl";
		if ( mount?.GetByPath( path ) is null ) path = $"mount://{Edition.Ident}/items/{thing.ToLowerInvariant()}.vmdl";
		if ( mount?.GetByPath( path ) is null ) return null;
		var model = await Model.LoadAsync( path );
		if ( model is null || model.IsError ) return null;
		var piece = new Piece { Model = model };
		if ( mount.GetByPath( $"{path}/tags.txt" ) is { } loader && await loader.GetOrCreate() is string tags )
			foreach ( var line in tags.Split( '\n' ) )
			{
				var words = line.TrimEnd( '\r' ).Split( '\t' );
				if ( words.Length < 9 ) continue;
				float F( int n ) => float.Parse( words[n], CultureInfo.InvariantCulture );
				piece.Tags[words[0]] = new Transform( new Vector3( F( 2 ), F( 3 ), F( 4 ) ), new Rotation( F( 5 ), F( 6 ), F( 7 ), F( 8 ) ) );
			}
		return piece;
	}

	public void Clear()
	{
		_middleItem?.Shown?.Delete();
		_gun?.Shown?.Delete();
		_turning?.Stop();
	}

	/// <summary>Whether a part of the vehicle is one of its own.</summary>
	public bool Has( VehicleShape.Part part ) => part == _middle || part == _top;

	/// <summary>Where it stands on the vehicle, in the world.</summary>
	Transform Base
	{
		get
		{
			if ( _stands is not null ) return _stands();
			if ( _base is null ) return _middle is not null ? Vehicle.WorldTransform.ToWorld( _middle.Place ) : Vehicle.WorldTransform;
			return _base.Bone == _middle?.Bone ? Vehicle.WorldTransform.ToWorld( _middle.Place.ToWorld( _base.Place ) ) : Vehicle.At( _base );
		}
	}

	static Rotation HeadingTurn( float heading ) => Rotation.FromAxis( Vector3.Up, -heading.RadianToDegree() );
	static Rotation PitchTurn( float pitch ) => Rotation.FromAxis( Vector3.Left, -pitch.RadianToDegree() );

	/// <summary>What it turns up and down about, in the world, before that.</summary>
	Transform Body
	{
		get
		{
			if ( _body is not null ) return Vehicle.At( _body );
			var turned = Base.ToWorld( new Transform( Vector3.Zero, HeadingTurn( Heading ) ) );
			return _middleItem is not null && _middleItem.Tags.TryGetValue( "turret_body", out var tag ) ? turned.ToWorld( tag ) : turned;
		}
	}

	/// <summary>Where its gun turns up and down, in the world.</summary>
	public Vector3 Pivot => Body.Position;

	/// <summary>Where its shots come from, in the world.</summary>
	public Transform Muzzle
	{
		get
		{
			if ( _gun is not null && _gun.Tags.TryGetValue( "muzzle_flash", out var tag ) ) return _gun.Place.ToWorld( tag );
			return GunPlace;
		}
	}

	/// <summary>Where a place on its gun is in the world, if it has it: its weapon_handle and secondary_handle are where hands hold it.</summary>
	public bool OnGun( string name, out Vector3 at )
	{
		at = default;
		if ( _gun is null || !_gun.Tags.TryGetValue( name, out var tag ) ) return false;
		at = _gun.Place.ToWorld( tag ).Position;
		return true;
	}

	/// <summary>Where its second weapon's shots come from.</summary>
	public Transform SecondMuzzle => _second is not null ? Vehicle.At( _second ) : Muzzle;

	Transform GunPlace => _head is not null ? Vehicle.At( _head ) : Body.ToWorld( new Transform( Vector3.Zero, PitchTurn( Pitch ) ) );

	/// <summary>How far it goes up or down the way it heads: it may differ to the front, the sides and the back.</summary>
	float Limit( string name )
	{
		float front = _row.Number( name );
		if ( !_row.Any( name + "right" ) && !_row.Any( name + "rear" ) ) return front;
		float side = _row.Number( name + (Heading > 0 ? "right" : "left"), front ), rear = _row.Number( name + "rear", front );
		float away = MathF.Abs( Heading ) / (MathF.PI / 2);
		return away < 1 ? MathX.Lerp( front, side, away ) : MathX.Lerp( side, rear, away - 1 );
	}

	public void Update( float delta )
	{
		Turn( delta );
		var bones = Vehicle?.Bones;
		var shape = Vehicle?.Shape;
		if ( _middle is not null )
		{
			var at = _base is null ? _middle.Place : shape.OnBone( _base.Bone ) is { } part ? part.Place.ToWorld( _base.Place ) : _base.Place;
			bones.Set( _middle.Bone, VehicleBones.About( at.Position, at.Rotation * HeadingTurn( Heading ) * at.Rotation.Inverse ) );
		}
		if ( _top is not null )
		{
			var at = _body is not null && _middle is not null ? _middle.Place.ToWorld( _body.Place ) : _top.Place;
			var up = VehicleBones.About( at.Position, at.Rotation * PitchTurn( Pitch ) * at.Rotation.Inverse );
			bones.Set( _top.Bone, _middle is not null ? bones.Moved( _middle.Bone ).ToWorld( up ) : up, true );
		}
		if ( _middleItem is not null ) _middleItem.Place = Base.ToWorld( new Transform( Vector3.Zero, HeadingTurn( Heading ) ) );
		if ( _gun is not null ) _gun.Place = GunPlace;

		InArc = Aim is { } aim && (aim - Muzzle.Position).Normal.Dot( Muzzle.Rotation.Forward ) >= 0.9659258f;
		Sound();
	}

	void Turn( float delta )
	{
		_turns = false;
		if ( Aim is not { } aim || delta <= 0 ) return;
		float from = Heading, up = Pitch;
		var local = Base.PointToLocal( aim );
		float most = _most, least = _least;
		bool round = most - least >= 360;
		float to = MathF.Atan2( -local.y, local.x );
		if ( !round ) to = to.Clamp( least.DegreeToRadian() * 0.95f, most.DegreeToRadian() * 0.95f );
		float turn = to - Heading;
		if ( round ) turn = MathF.IEEERemainder( turn, MathF.Tau );

		// Up from what it turns up about, which heads the way it does
		var body = Base.PointToLocal( Body.Position );
		var way = local - body;
		float rise = MathF.Atan2( way.z, MathF.Max( 0.01f, way.WithZ( 0 ).Length ) ).Clamp( Limit( "vfovneg" ).DegreeToRadian() * 0.95f, Limit( "vfovpos" ).DegreeToRadian() * 0.95f ) - Pitch;

		float speed = _row.Number( "hrotspeed", _row.Number( "rotspeed", 60 ) ).DegreeToRadian();
		if ( MathF.Abs( turn ) > 0.5f ) speed *= 1.5f * 1.3f;
		else if ( MathF.Abs( turn ) > 0.2f ) speed *= 1.5f;
		float step = speed * delta, all = MathF.Sqrt( turn * turn + rise * rise );
		float part = all > step && !AtOnce ? step / all : 1;
		Heading = MathF.IEEERemainder( Heading + turn * part, MathF.Tau );
		Pitch += rise * part;

		float moved = MathF.Abs( MathF.IEEERemainder( Heading - from, MathF.Tau ) );
		float enough = 15f.DegreeToRadian() * delta;
		_turns = MathF.Max( moved, MathF.Abs( Pitch - up ) ) >= (_wasTurning ? 0.75f : 1) * enough;
	}

	/// <summary>It is heard while it turns.</summary>
	void Sound()
	{
		if ( _turns == _wasTurning ) return;
		_wasTurning = _turns;
		if ( !_turns )
		{
			_turning?.Stop();
			_turning = null;
			return;
		}
		if ( _row.Text( "turning_loop" ) is { } cue ) _ = Start( cue );
	}

	async Task Start( string cue )
	{
		float at = _turnedAt = Time.Now;
		var loop = await GuerrillaLoop.Start( cue, Owner.WorldPosition, Owner );
		if ( _wasTurning && _turnedAt == at && Owner.IsValid() ) _turning = loop;
		else loop?.Stop();
	}

	/// <summary>Asks for its weapons to be fired: each frame a trigger is held, saying whether it has just been pressed.</summary>
	public void Pull( bool first, bool firstPressed, bool second, bool secondPressed )
	{
		var guns = Owner.Scene?.GetSystem<VehicleGuns>();
		if ( first && Weapon is not null ) guns?.Fire( this, Weapon, Muzzle, firstPressed );
		if ( second && SecondWeapon is not null ) guns?.Fire( this, SecondWeapon, SecondMuzzle, secondPressed );
	}

	public void Pose( SceneWorld world )
	{
		_middleItem?.Pose( world );
		_gun?.Pose( world );
	}
}
