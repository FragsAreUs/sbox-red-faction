namespace RedFaction;

/// <summary>A zone of the game's map, as the mount gives it (mount://rfg/zones/&lt;zone&gt;.zone, also rfgr's and rfa's; its layout is in the mount's ZoneLoader.cs).</summary>
public sealed class ZoneData
{
	/// <param name="Kind">What it is in level_objects.xtbl, in lower case; empty if it isn't there.</param>
	/// <param name="Prop">How it moves, if it is a loose prop.</param>
	/// <param name="Kiosk">Whether it shows the news.</param>
	/// <param name="Uid">Which object of its file it is: many share it. Handle is its own (0 for a rock), what links name it by.</param>
	public readonly record struct Thing( bool Rock, uint Uid, uint Handle, string Name, Transform Place, string Kind, LooseProp Prop, bool Kiosk );

	/// <summary>An effect the zone places by itself: what it looks like, sounds like and goes on sounding like; empty for none.</summary>
	/// <param name="Goes">Whether it goes on.</param>
	public readonly record struct PlacedEffect( string Visual, string Sound, string Loop, bool Goes, Transform Place );

	/// <param name="Loose">Whether it isn't fixed to anything from the start.</param>
	/// <param name="Pushed">Whether people push it out of their way.</param>
	public sealed record LooseProp( bool Loose, bool Pushed, float Mass, float Friction, float Bounce, float Damping, float TurnDamping );

	public int Samples { get; }
	public float Step { get; }
	public Vector3 Corner { get; }
	public float[] Heights { get; }
	public List<Thing> Things { get; } = new();
	public List<PlacedEffect> Effects { get; } = new();

	readonly byte[] _bytes;
	int _at;

	public ZoneData( byte[] bytes )
	{
		_bytes = bytes;
		if ( I() != 0x5A474652 || I() != 5 ) throw new Exception( "not a version 5 zone" );
		Samples = I();
		Step = F();
		Corner = V();
		Heights = new float[Samples * Samples];
		for ( int n = 0; n < Heights.Length; n++ ) Heights[n] = F();
		int count = I();
		for ( int n = 0; n < count; n++ )
		{
			bool rock = I() != 0;
			uint uid = unchecked((uint)I()), handle = unchecked((uint)I());
			var name = S();
			var place = Place();
			var kind = S().ToLowerInvariant();
			int flags = I();
			var prop = (flags & 1) == 0 ? null : new LooseProp( (flags & 2) != 0, (flags & 4) != 0, F(), F(), F(), F(), F() );
			Things.Add( new Thing( rock, uid, handle, name, place, kind, prop, (flags & 8) != 0 ) );
		}
		count = I();
		for ( int n = 0; n < count; n++ ) Effects.Add( new PlacedEffect( S(), S(), S(), I() == 1, Place() ) );
		LeastWind = F();
		MostWind = F();
		var materials = new string[I()];
		for ( int n = 0; n < materials.Length; n++ ) materials[n] = S();
		if ( materials.Length > 0 )
		{
			_materials = materials;
			_cells = new byte[512 * 512 / 4];
			Array.Copy( bytes, _at, _cells, 0, _cells.Length );
		}
		_bytes = null;
	}

	readonly string[] _materials;
	readonly byte[] _cells;

	/// <summary>How fast its wind blows, in miles an hour.</summary>
	public float LeastWind { get; }
	public float MostWind { get; }

	/// <summary>The width of a cell of the material map in s&amp;box's units: 512 cells cover a zone, a metre each in Guerrilla's.</summary>
	static float Cell => Edition.IsArmageddon ? Edition.ArmageddonZoneSize / 511 : 39.37f;

	/// <summary>What the ground is made of at a place in the world ("terrain", "stone"), as far as sounds and effects go.</summary>
	public string MaterialAt( Vector3 at )
	{
		if ( _cells is null ) return "terrain";
		// The game's x is s&box's -y, its z s&box's x; both counted from the lowest
		int x = (int)((Corner.y + Edition.ZoneSize - at.y) / Cell + 0.5f).Clamp( 0, 510 ), z = (int)((at.x - Corner.x) / Cell + 0.5f).Clamp( 0, 510 );
		int cell = z * 512 + x;
		return _materials[Math.Min( _cells[cell / 4] >> (cell & 3) * 2 & 3, _materials.Length - 1 )];
	}

	/// <summary>The ground's height at a place in the world, or null outside the zone.</summary>
	public float? HeightAt( Vector3 at )
	{
		if ( Samples == 0 ) return null;
		float x = (at.x - Corner.x) / Step, y = (at.y - Corner.y) / Step;
		if ( x < 0 || y < 0 || x > Samples - 1 || y > Samples - 1 ) return null;
		int column = Math.Min( (int)x, Samples - 2 ), row = Math.Min( (int)y, Samples - 2 );
		float H( int c, int r ) => Heights[r * Samples + c];
		float fx = x - column, fy = y - row;
		return MathX.Lerp( MathX.Lerp( H( column, row ), H( column + 1, row ), fx ), MathX.Lerp( H( column, row + 1 ), H( column + 1, row + 1 ), fx ), fy );
	}

	int I() { _at += 4; return BitConverter.ToInt32( _bytes, _at - 4 ); }
	float F() { _at += 4; return BitConverter.ToSingle( _bytes, _at - 4 ); }
	Vector3 V() => new( F(), F(), F() );

	string S()
	{
		int length = I();
		_at += length;
		return System.Text.Encoding.ASCII.GetString( _bytes, _at - length, length );
	}

	/// <summary>A position, forward and up.</summary>
	Transform Place()
	{
		var position = V();
		Vector3 forward = V(), up = V();
		return new Transform( position, Rotation.LookAt( forward, up ) );
	}
}
