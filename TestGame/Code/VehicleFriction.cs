using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>
/// How a vehicle's two axles hold the ground, as Guerrilla's physics has it: for each axle one contact, what its wheels push forward with and what holds
/// it sideways, both at once within what friction allows.
/// </summary>
public sealed class VehicleFriction
{
	/// <summary>What an axle does in a step.</summary>
	public struct Axle
	{
		public Vec3 Contact, Side, Forward;
		public float Friction, Viscosity, MostFriction, Down, Force;
		/// <summary>Whether its wheels don't turn.</summary>
		public bool Fixed;
	}

	/// <summary>An axle from step to step.</summary>
	public struct State
	{
		public float ForwardSlip, SideSlip;
		internal float Delayed, SideRest, ForwardRest;
	}

	public State[] Axles { get; } = new State[2];
	/// <summary>The inverse of what it is hard to turn about its right, up and forward while it holds the ground.</summary>
	public Vec3 InverseInertia { get; set; }

	const float MostRestSpeed = 10;

	readonly float _massInverse;
	readonly float[] _surfaceInverse = new float[2], _downOwn = new float[2], _downBoth = new float[2], _start = new float[2], _step = new float[2];
	readonly float[][] _circle = { new float[16], new float[16] };

	/// <param name="positions">Where each axle's wheels are, at rest, from the centre of mass.</param>
	/// <param name="along">Where that is along the vehicle.</param>
	/// <param name="wheels">Each axle's wheels' masses × radii.</param>
	/// <param name="equal">How much of the weight both axles share.</param>
	public VehicleFriction( float mass, Vec3 inverseInertia, Vec3[] positions, float[] along, float[] radii, float[] wheels, float equal )
	{
		_massInverse = 1 / mass;
		InverseInertia = inverseInertia;
		float apart = MathF.Abs( along[0] - along[1] );
		for ( int a = 0; a < 2; a++ )
		{
			float surface = wheels[a] / radii[a];
			_surfaceInverse[a] = 1 / surface;
			_downOwn[a] = 1 - equal;
			_downBoth[a] = equal * MathF.Abs( along[1 - a] / apart );

			var turned = Vec3.Cross( positions[a] - Vec3.UnitY * radii[a], Vec3.UnitX );
			float ratio = (Vec3.Dot( turned * inverseInertia, turned ) + _massInverse) * surface;
			float x = _start[a] = ratio / 16;
			_step[a] = MathF.Pow( 1 / x, 1 / 15f );
			for ( int i = 0; i < 15; i++, x *= _step[a] ) _circle[a][i] = 1 - MathF.Pow( 1 - x, 1 / ratio );
			_circle[a][15] = 1;
		}
	}

	struct Work
	{
		public Vec3 ForwardTurn, SideTurn;
		public float ForwardInverse, SideInverse, ForwardSpeed, SideSpeed, ForwardSlip, Most, Forward, Side, Rest;

		public readonly float MostInverse => 1 / (Most + 1.4210855e-14f);
	}

	/// <param name="velocity">The vehicle's, in the world.</param>
	/// <param name="spin">About its right, up and forward.</param>
	/// <param name="lastVelocity">Those it last moved with.</param>
	/// <param name="local">Turns a direction in the world into the vehicle's axes.</param>
	public void Solve( float time, Axle[] axles, Vec3 centre, ref Vec3 velocity, ref Vec3 spin, Vec3 lastVelocity, Vec3 lastSpin, Func<Vec3, Vec3> local )
	{
		var work = new Work[2];
		for ( int a = 0; a < 2; a++ )
		{
			ref var w = ref work[a];
			var arm = axles[a].Contact - centre;
			w.ForwardTurn = local( Vec3.Cross( arm, axles[a].Forward ) );
			w.SideTurn = local( Vec3.Cross( arm, axles[a].Side ) );
			w.ForwardInverse = Vec3.Dot( w.ForwardTurn * InverseInertia, w.ForwardTurn ) + _massInverse + _surfaceInverse[a];
			w.SideInverse = Vec3.Dot( w.SideTurn * InverseInertia, w.SideTurn ) + _massInverse;
			Axles[a].SideRest += Vec3.Dot( axles[a].Side, lastVelocity ) + Vec3.Dot( w.SideTurn, lastSpin );
			Axles[a].ForwardRest += Vec3.Dot( axles[a].Forward, lastVelocity ) + Vec3.Dot( w.ForwardTurn, lastSpin );
		}
		float both = Vec3.Dot( axles[0].Side, axles[1].Side ) * _massInverse + Vec3.Dot( work[0].SideTurn * InverseInertia, work[1].SideTurn );

		// What was left of the last step's push
		for ( int a = 0; a < 2; a++ )
		{
			velocity += axles[a].Forward * (_massInverse * Axles[a].Delayed);
			spin += work[a].ForwardTurn * InverseInertia * Axles[a].Delayed;
		}

		float down = axles[0].Down + axles[1].Down;
		for ( int a = 0; a < 2; a++ )
		{
			ref var w = ref work[a];
			ref var state = ref Axles[a];
			w.ForwardSpeed = Vec3.Dot( axles[a].Forward, velocity ) + Vec3.Dot( w.ForwardTurn, spin );
			w.SideSpeed = state.SideRest * 0.25f + Vec3.Dot( axles[a].Side, velocity ) + Vec3.Dot( w.SideTurn, spin );
			float pressed = MathF.Abs( _downBoth[a] * down + _downOwn[a] * axles[a].Down ) * time;
			float force = axles[a].Force, slip = state.ForwardSlip;
			if ( !axles[a].Fixed )
			{
				state.ForwardRest = 0;
				w.ForwardSlip = slip;
			}
			else
			{
				slip = -w.ForwardSpeed;
				float held = (state.ForwardRest * 0.5f + w.ForwardSpeed) / w.SideInverse * w.ForwardInverse * 0.5f;
				float most = axles[a].Friction * pressed * w.ForwardInverse;
				w.ForwardSlip = slip - Math.Clamp( held, -most, most );
				force = 0;
			}
			float friction = axles[a].Friction;
			if ( axles[a].Viscosity != 0 )
				friction = MathF.Max( 0, MathF.Min( axles[a].MostFriction, friction + axles[a].Viscosity * MathF.Sqrt( w.SideSpeed * w.SideSpeed + slip * slip ) ) );
			w.Most = friction * pressed;
			w.Forward = w.ForwardSlip / w.ForwardInverse + time * force;
		}

		float k0 = work[0].SideInverse, k1 = work[1].SideInverse, det = k0 * k1 - both * both;
		if ( MathF.Abs( det ) > 0 )
		{
			work[0].Side = -(k1 * work[0].SideSpeed - both * work[1].SideSpeed) / det;
			work[1].Side = -(k0 * work[1].SideSpeed - both * work[0].SideSpeed) / det;
		}
		else for ( int a = 0; a < 2; a++ ) work[a].Side = -work[a].SideSpeed;

		Span<float> needed = stackalloc float[2];
		for ( int a = 0; a < 2; a++ ) needed[a] = Squared( work[a].Side * work[a].MostInverse ) + Squared( work[a].Forward * work[a].MostInverse );
		if ( MathF.Abs( work[0].ForwardSpeed ) >= MostRestSpeed )
			for ( int a = 0; a < 2; a++ ) Axles[a].SideRest = Axles[a].ForwardRest = 0;

		if ( needed[0] <= 1 && needed[1] <= 1 )
		{
			for ( int a = 0; a < 2; a++ )
			{
				ref var w = ref work[a];
				float side = w.Side * w.MostInverse, forward = w.Forward * w.MostInverse;
				if ( side * side + forward * forward < 1 ) w.Side = -w.SideSpeed / w.SideInverse;
				else
				{
					float most = MathF.Abs( w.Most * OnCircle( a, side, forward ).Side );
					w.Side = Math.Clamp( w.Side, -most, most );
				}
				work[1].SideSpeed += w.Side * both;
				Axles[a].ForwardSlip = Axles[a].SideSlip = 0;
			}
		}
		else
		{
			for ( int a = 0; a < 2; a++ )
			{
				if ( needed[a] <= 1 ) continue;
				Axles[a].SideRest /= needed[a];
				Axles[a].ForwardRest /= needed[a];
			}
			// The one further past what it can hold goes first
			int first = needed[0] > needed[1] ? 0 : 1;
			for ( int i = 0; i < 2; i++ )
			{
				ref var w = ref work[i == 0 ? first : 1 - first];
				w.Side = -w.SideSpeed / w.SideInverse;
				Clip( i == 0 ? first : 1 - first, ref w );
				work[1 - first].SideSpeed += w.Side * both;
			}
			for ( int a = 0; a < 2; a++ )
			{
				Axles[a].ForwardSlip = work[a].ForwardInverse * work[a].Rest;
				Axles[a].SideSlip = work[a].SideSpeed;
			}
		}

		for ( int a = 0; a < 2; a++ )
		{
			Axles[a].Delayed = work[a].Forward;
			velocity += axles[a].Side * (_massInverse * work[a].Side);
			spin += work[a].SideTurn * InverseInertia * work[a].Side;
		}
	}

	static float Squared( float x ) => x * x;

	void Clip( int a, ref Work w )
	{
		const float Most = 1e6f;
		float side = Math.Clamp( w.Side * w.MostInverse, -Most, Most ), forward = Math.Clamp( w.Forward * w.MostInverse, -Most, Most );
		w.Rest = 0;
		if ( side * side + forward * forward < 1 ) return;
		var (sideways, ahead) = OnCircle( a, side, forward );
		float before = w.Forward;
		w.Side = w.Most * sideways;
		w.Forward = w.Most * ahead;
		w.Rest = before - w.Forward;
	}

	/// <summary>How much of what it can hold goes sideways and ahead: more of it sideways than the wheel's own weight would have it.</summary>
	(float Side, float Forward) OnCircle( int a, float side, float forward )
	{
		float x = _start[a] * side, y = _circle[a][0] * forward, far = x * x + y * y, lastX = 0, lastY = 0, lastFar = 0;
		for ( int i = 1; far <= 1 && i < 16; i++ )
		{
			(lastX, lastY, lastFar) = (x, y, far);
			x *= _step[a];
			y = _circle[a][i] * forward;
			far = x * x + y * y;
		}
		float past = MathF.Sqrt( far ) - 1, before = MathF.Sqrt( lastFar ) - 1, apart = past - before;
		if ( MathF.Abs( apart ) <= 1.1920929e-7f ) apart = 1.1920929e-7f;
		float weight = -before / apart, lastWeight = past / apart;
		return (Math.Clamp( weight * x + lastWeight * lastX, -1.1f, 1.1f ), Math.Clamp( weight * y + lastWeight * lastY, -1.1f, 1.1f ));
	}
}
