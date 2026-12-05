namespace RfgMountTest;

/// <summary>A loose prop of the world, as Guerrilla's people push those out of their way.</summary>
public sealed class PushedProp : Component, Component.ICollisionListener, IWorldSurface
{
	const float M = GuerrillaPlayer.M;
	/// <summary>What is heavier (in kilograms) or bigger (in metres) than this isn't pushed aside, only a little.</summary>
	const float Light = 300, Small = 1.3f;

	public ZoneData.LooseProp Prop { get; set; }
	/// <summary>What it is in level_objects.xtbl.</summary>
	public string Kind { get; set; }
	/// <summary>What the zone has it as.</summary>
	public ZoneData.Thing Thing { get; set; }
	/// <summary>What it counts as for sounds, once that is known.</summary>
	public (string Material, string Shape)? Surface { get; set; }

	Vector3 _velocity, _spin;
	bool _hasHit;

	/// <summary>Makes a loose prop the world makes one that is pushed: the world asks this of each, before its body (<see cref="WorldStreamer.LooseProp"/>).</summary>
	public static IWorldSurface Add( GameObject made, ZoneData.Thing thing )
	{
		var pushed = made.AddComponent<PushedProp>();
		pushed.Prop = thing.Prop;
		pushed.Kind = thing.Kind;
		pushed.Thing = thing;
		made.Scene?.GetSystem<PropDamage>()?.Moved( pushed );
		return pushed;
	}

	protected override void OnStart()
	{
		// s&box has sounds of its own for what nothing is known of
		if ( GetComponent<Rigidbody>()?.PhysicsBody is { } body ) body.EnableCollisionSounds = false;
	}

	protected override void OnFixedUpdate()
	{
		if ( GetComponent<Rigidbody>() is { } body ) (_velocity, _spin) = (body.Velocity, body.AngularVelocity);
	}

	Vector3 SpeedAt( Vector3 place ) => (_velocity + Vector3.Cross( _spin, place - WorldPosition )) / M;

	/// <summary>It hits something, which is heard.</summary>
	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( Surface is not { } own || Prop is null || Scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world || Scene.GetSystem<HitEffects>() is not { } hits ) return;
		var other = collision.Other;
		var thing = other.GameObject;
		var prop = thing.IsValid() ? thing.GetComponent<PushedProp>() : null;
		// Two of them tell of each other, and a building's parts tell themselves
		if ( prop.IsValid() && prop.Id.CompareTo( Id ) < 0 ) return;
		bool moves = other.Body.IsValid() && other.Body.BodyType == PhysicsBodyType.Dynamic;
		if ( moves && world.PieceOf( other.Shape ) is not null ) return;
		var place = collision.Contact.Point;
		var normal = collision.Contact.Normal.Length > 0.1f ? collision.Contact.Normal.Normal : Vector3.Up;
		Vector3 va = SpeedAt( place ), vb = prop.IsValid() ? prop.SpeedAt( place ) : moves ? other.Body.GetVelocityAtPoint( place ) / M : Vector3.Zero;
		bool restA = va.LengthSquared < 0.01f, restB = vb.LengthSquared < 0.01f;
		if ( restA && restB ) return;
		float against = (va - vb).Dot( normal ), energy = 0;
		against *= against;
		if ( !restA && !restB )
		{
			float mb = other.Body.Mass;
			var middle = (va * Prop.Mass + vb * mb) / (Prop.Mass + mb);
			float a = (va - middle).Dot( normal ), b = (vb - middle).Dot( normal );
			energy = (a * a * Prop.Mass + b * b * mb) / 2;
		}
		var size = GetComponent<ModelRenderer>().Model.Bounds.Size / M;
		if ( hits.Collide( own, world.SurfaceOf( other.Shape, thing, place ), place, Prop.Mass, MathF.Max( size.x, MathF.Max( size.y, size.z ) ), against, (va - vb).LengthSquared - against, _spin.LengthSquared, restA || restB, energy, _hasHit, 0, this, HitEffectLists.Now?.ThingOf( Kind ) ?? HitEffectLists.Now?.ThingOf( prop.IsValid() ? prop.Kind : null ) ) ) _hasHit = true;
	}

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
