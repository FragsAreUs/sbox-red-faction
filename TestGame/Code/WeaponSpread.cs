namespace RfgMountTest;

/// <summary>How far a weapon's shots stray, in degrees: more with each shot and with moving, less with time.</summary>
public sealed class WeaponSpread
{
	public float Now { get; private set; }

	float _least, _most;

	/// <param name="speed">In metres a second.</param>
	/// <param name="blind">Firing blind from cover: the weapon's own spread, crouched or not (human_weapons_get_spread RM 0xA83670).</param>
	/// <param name="leaning">Leaning out of cover: halfway to the fine aim's, as crouched.</param>
	public void Update( WeaponData weapon, WeaponStance stance, float speed, bool inAir, bool scoped, float delta, bool blind = false, bool leaning = false )
	{
		var values = weapon.Values;
		float least = values.Number( "spread_min" ), most = values.Number( "spread_max" );
		float fineLeast = values.Number( "spread_fine_aim_min", least ), fineMost = values.Number( "spread_fine_aim_max", most );
		if ( !blind && stance.Fine ) (least, most) = (fineLeast, fineMost);
		else if ( !blind && (stance.Crouching || leaning) ) (least, most) = ((least + fineLeast) / 2, (most + fineMost) / 2);
		float times = values.Number( "spread_multiplier_run" );
		if ( inAir ) times *= 2;
		float low = MathF.Max( least, least * (stance.Crouching ? 0.8f : 1) + speed / 5.75f * times );
		_most = MathF.Max( most, least );
		_least = MathF.Min( low, _most );
		float back = values.Number( "to_spread_min" ) is > 0 and var ms ? delta * 1000 / ms * (_most - _least) : _most;
		Now = scoped ? 0 : (Now - back).Clamp( _least, _most );
	}

	public void Shot( WeaponData weapon ) => Now = MathF.Min( _most, Now + (_most - _least) / MathF.Max( 1, weapon.Values.Number( "to_spread_max", 1 ) ) );

	/// <summary>How far it is between its least and its most.</summary>
	public float Part => _most > _least ? ((Now - _least) / (_most - _least)).Clamp( 0, 1 ) : 0;

	/// <summary>The ways a shot's bullets go.</summary>
	public IEnumerable<Vector3> Ways( WeaponData weapon, Vector3 ahead, Random random )
	{
		float F() => random.Float( 0, 1 );
		var centre = Off( ahead, F() * MathF.PI * 2, F() * Now );
		int shots = weapon.ShotsAtOnce;
		float cone = weapon.Values.Number( "fire_cone_angle" );
		if ( shots <= 1 )
		{
			yield return centre;
			yield break;
		}
		bool even = weapon.Flag( "use even spread" );
		float turned = F() * MathF.PI / 2, jitter = weapon.Values.Number( "even_spread_accuracy_angle" );
		for ( int n = 0; n < shots; n++ )
		{
			if ( !even ) yield return Off( centre, F() * MathF.PI * 2, F() * cone );
			else if ( n == 0 && shots > 3 ) yield return centre;
			else
			{
				float round = shots > 3 ? (n - 1) * 2 * MathF.PI / (shots - 1) : n * 2 * MathF.PI / shots;
				yield return Off( Off( centre, round + turned, cone ), F() * MathF.PI * 2, F() * jitter );
			}
		}
	}

	/// <param name="round">Which way it strays, in radians.</param>
	/// <param name="degrees">How far.</param>
	static Vector3 Off( Vector3 ahead, float round, float degrees )
	{
		var turn = Rotation.LookAt( ahead );
		var axis = turn.Up * MathF.Cos( round ) + turn.Right * MathF.Sin( round );
		return Rotation.FromAxis( axis, degrees ) * ahead;
	}
}
