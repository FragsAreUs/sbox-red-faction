namespace RfgMountTest;

/// <summary>A zone of the campaign map, as the mount gives it (mount://rfg/zones/&lt;zone&gt;.zone; its layout is in the mount's ZoneLoader.cs).</summary>
public sealed class ZoneData
{
	/// <param name="Prop">How it moves, if it is a loose prop.</param>
	public readonly record struct Thing( bool Rock, uint Uid, string Name, Transform Place, LooseProp Prop );

	/// <param name="Loose">Whether it isn't fixed to anything from the start.</param>
	/// <param name="Pushed">Whether people push it out of their way.</param>
	public sealed record LooseProp( bool Loose, bool Pushed, float Mass, float Friction, float Bounce, float Damping, float TurnDamping );

	public int Samples { get; }
	public float Step { get; }
	public Vector3 Corner { get; }
	public float[] Heights { get; }
	public List<Thing> Things { get; } = new();

	readonly byte[] _bytes;
	int _at;

	public ZoneData( byte[] bytes )
	{
		_bytes = bytes;
		if ( I() != 0x5A474652 || I() != 2 ) throw new Exception( "not a version 2 zone" );
		Samples = I();
		Step = F();
		Corner = V();
		Heights = new float[Samples * Samples];
		for ( int n = 0; n < Heights.Length; n++ ) Heights[n] = F();
		int count = I();
		for ( int n = 0; n < count; n++ )
		{
			bool rock = I() != 0;
			uint uid = unchecked((uint)I());
			int length = I();
			var name = System.Text.Encoding.ASCII.GetString( bytes, _at, length );
			_at += length;
			var position = V();
			Vector3 forward = V(), up = V();
			int flags = I();
			var prop = (flags & 1) == 0 ? null : new LooseProp( (flags & 2) != 0, (flags & 4) != 0, F(), F(), F(), F(), F() );
			Things.Add( new Thing( rock, uid, name, new Transform( position, Rotation.LookAt( forward, up ) ), prop ) );
		}
		_bytes = null;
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
}
