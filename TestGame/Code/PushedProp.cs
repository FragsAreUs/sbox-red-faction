namespace RfgMountTest;

/// <summary>A loose prop of the world, as Guerrilla's people push those out of their way.</summary>
public sealed class PushedProp : Component
{
	const float M = GuerrillaPlayer.M;
	/// <summary>What is heavier (in kilograms) or bigger (in metres) than this isn't pushed aside, only a little.</summary>
	const float Light = 300, Small = 1.3f;

	public ZoneData.LooseProp Prop { get; set; }
	/// <summary>What it counts as for sounds, once that is known.</summary>
	public (string Material, string Shape)? Surface { get; set; }

	/// <summary>How fast it goes along a direction, in metres a second, if that is against it; 0 otherwise.</summary>
	public float SpeedAway( Vector3 normal ) => GetComponent<Rigidbody>() is { } body ? MathF.Min( 0, body.Velocity.Dot( normal ) / M ) : 0;

	/// <summary>Someone walks into it.</summary>
	/// <param name="velocity">Theirs, in metres a second.</param>
	/// <param name="normal">Away from the prop.</param>
	/// <param name="frames">How many of Guerrilla's frames this is.</param>
	public void Push( Vector3 velocity, Vector3 right, Vector3 place, Vector3 normal, float frames )
	{
		if ( Prop is not { Pushed: true } || GetComponent<Rigidbody>() is not { } body ) return;
		var own = body.Velocity / M;
		var side = (-normal).WithZ( 0 );
		if ( side.Length < 0.01f ) return;
		side = side.Normal;
		float into = MathF.Max( 0, velocity.Dot( side ) );
		// One that is already faster goes on as it is
		if ( into <= 0 || own.Dot( side ) > into ) return;

		var size = GetComponent<ModelRenderer>().Model.Bounds.Size / M;
		if ( Prop.Mass < Light && MathF.Max( size.x, MathF.Max( size.y, size.z ) ) < Small )
		{
			// Forward, and to the side it is on
			var push = side * into + right * (right.Dot( side ) < 0 ? -1.5f : 1.5f);
			body.ApplyImpulse( push * Prop.Mass * 0.2f * frames * M );
			return;
		}
		if ( normal.z > 0.7f ) return;
		var way = velocity - body.GetVelocityAtPoint( place ) / M;
		if ( way.Length < 0.01f ) return;
		body.ApplyImpulseAt( place, way.Normal * 75 * MathF.Min( 1, Prop.Mass ) * frames * M );
	}
}
