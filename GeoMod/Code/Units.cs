using Quat = System.Numerics.Quaternion;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod;

/// <summary>The games' lengths and directions as s&amp;box's: metres to inches; right, up, forward to forward, left, up.</summary>
public static class Units
{
	public const float Inches = 39.37f;

	public static Vector3 Direction( Vec3 v ) => new( v.Z, -v.X, v.Y );
	public static Vector3 Point( Vec3 v ) => Direction( v ) * Inches;

	/// <summary>The same turn seen in s&amp;box's axes: they are the other hand, so its axis points the other way too.</summary>
	public static Rotation Turn( Quat q ) => new( -q.Z, q.X, -q.Y, q.W );
}
