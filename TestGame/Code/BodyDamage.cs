namespace RfgMountTest;

/// <summary>What shots, blows and explosions do to people and the player, in Guerrilla's numbers.</summary>
public static class BodyDamage
{
	const float M = 39.37f;
	/// <summary>A Guerrilla human's mass in kilograms: its ragdoll's parts (get_ragdoll_info, Re-Mars-tered 0x811C00).</summary>
	const float Mass = 91.6f;

	/// <summary>
	/// A shot struck someone: its weapon's damage to people (NPC_Damage) or the player (Player_Damage), from Damage_Scaling_Min's at its Threshold to
	/// Damage_Scaling_Max's at its own, in a straight line by the distance in metres (RFA-Mod's notes on weapon::fire). What flies does its damage
	/// by its explosion. Whether it hit someone.
	/// </summary>
	public static bool Shot( WeaponHit hit )
	{
		if ( WorldThing.Of( hit.Object ) is not { } thing ) return false;
		if ( hit.Weapon.HasProjectile || hit.Weapon.IsThrown ) return true;
		// Ours: a body already limp, dead or knocked down, is moved by every shot that strikes it, by the weapon's Ragdoll_Force_Shoot as the shot
		// that kills does (Person.Die), so the rest of a shotgun's pellets and shots into a body push it too. Guerrilla pushes a ragdoll at a point
		// (havok_ragdoll_apply_point_impulse 0x81D480); which hits call it isn't checked
		if ( thing.GetComponentInChildren<BodyRagdoll>() is { Limp: true } ragdoll && hit.Weapon.Values.Number( "ragdoll_force_shoot" ) is > 0 and var shove )
			ragdoll.Nudge( hit.Place, hit.Way * shove );
		bool wasDead = thing.Dead;
		thing.Take( new Hurt( ShotDamage( hit, thing.Kind == ThingKind.Player ), DamagedBy.Bullet, hit.By, hit.Place, hit.Way, hit.Weapon ) );
		if ( hit.Weapon.Class == "nano_rifle" ) Nano( thing, hit.Place, wasDead );
		return true;
	}

	/// <summary>
	/// The nano rifle struck someone (human::start_nano_rifle_fade_out, Re-Mars-tered 0xAD33A0): nanorifle_damage for 1.5 s from where it struck, or once
	/// he is dead reconstructor_shards for 3.7 s (0xAD3487), the swarm's wep_nanorifle_chunk_a on him as it kills him (0xAD3545). Ours: it plays once at
	/// where it struck, not at six of his bones; and he isn't taken away when it ends (0xA9CEE0).
	/// </summary>
	static void Nano( WorldThing thing, Vector3 at, bool wasDead )
	{
		MaterialEffects.Apply( thing.GameObject, thing.Dead ? "reconstructor_shards" : "nanorifle_damage", thing.Dead ? 3700 : 1500, true, at );
		if ( thing.Dead && !wasDead ) thing.Scene.GetSystem<EffectSystem>()?.Run( "wep_nanorifle_chunk_a", new Transform( at ) );
	}

	/// <summary>
	/// A shot's damage by how far it flew: to the player its Player_Damage, to all else that isn't a vehicle its NPC_Damage (weapons_get_bullet_damage,
	/// Re-Mars-tered 0xBE1AF0).
	/// </summary>
	public static float ShotDamage( WeaponHit hit, bool player )
	{
		string whose = player ? "player_damage" : "npc_damage";
		var values = hit.Weapon.Values;
		float near = values.Number( $"damage_scaling_min/{whose}" ), far = values.Number( $"damage_scaling_max/{whose}", near );
		float from = values.Number( "damage_scaling_min/threshold" ), to = values.Number( "damage_scaling_max/threshold", from );
		float away = hit.From is { } at ? at.Distance( hit.Place ) / M : from;
		return to > from ? MathX.Lerp( near, far, ((away - from) / (to - from)).Clamp( 0, 1 ) ) : near;
	}

	/// <summary>
	/// A blow struck someone: the move's NPCDamage (the player's moves, set/damage/), else its DefaultDamage, less for each thing it struck before, and
	/// its RagdollImpulse throws them. Whether it hit someone.
	/// </summary>
	public static bool Blow( WeaponHit hit )
	{
		if ( WorldThing.Of( hit.Object ) is not { } thing ) return false;
		var row = hit.Blow.Row;
		float amount = row.Number( "set/damage/npcdamage", row.Number( "set/damage/defaultdamage", row.Number( "defaultdamage/npcdamage" ) ) ) * hit.Times;
		float push = row.Number( "set/ragdollimpulse", row.Number( "ragdollimpulse" ) );
		thing.Take( new Hurt( amount, DamagedBy.Melee, hit.By, hit.Place, hit.Way, hit.Weapon, push ) );
		return true;
	}

	/// <summary>
	/// An explosion hurts everyone in its Radius, from Human_Damage_Max at its middle to human_damage_min at its edge (the player player_mult of it, times
	/// the difficulty's), knocks down those within its KnockdownRadius and makes those within FlinchRadius flinch
	/// (human_combat_process_explosion_hit, 0xADBB30). What it throws is thrown as fast as what lies about is.
	/// </summary>
	public static void Explode( Scene scene, Vector3 at, Explosions.Kind kind, GameObject owner )
	{
		var tables = PeopleTables.Now;
		foreach ( var thing in scene.GetAllComponents<WorldThing>().ToList() )
		{
			var middle = thing.WorldPosition + Vector3.Up * 0.9f * M;
			float away = middle.Distance( at ) / M;
			if ( away >= MathF.Max( kind.Radius, MathF.Max( kind.Knockdown, kind.Flinch ) ) ) continue;
			var way = (middle - at).Normal;
			float falls = (1 - away / kind.Crumble).Clamp( 0, 1 );
			float speed = MathF.Min( 20, kind.Impulse * falls / Mass );
			bool down = away < kind.Knockdown;
			if ( away < kind.Radius && !thing.Dead )
			{
				float amount = MathX.Lerp( kind.HumanMost, kind.HumanLeast, away / kind.Radius );
				if ( thing.Kind == ThingKind.Player ) amount *= kind.PlayerTimes * (tables?.Hard( PeopleTables.ExplosionDamage ) ?? 1);
				thing.Take( new Hurt( amount, DamagedBy.Explosion, owner, middle, way ) );
			}
			var ragdoll = thing.GetComponent<BodyRagdoll>();
			if ( !thing.Dead && down )
			{
				if ( thing.GetComponent<Person>() is { } person ) ragdoll = person.KnockDown();
				else if ( thing.GetComponent<GuerrillaPlayer>() is { } player ) ragdoll = player.KnockDown( null );
			}
			else if ( !thing.Dead && away < kind.Flinch ) thing.GetComponent<Person>()?.Flinch( way );
			if ( (ragdoll?.Limp ?? false) && (down || thing.Dead) )
			{
				var thrown = way;
				// Some of it goes up, as with what lies about
				if ( thrown.z > 0 ) thrown.z += (1 - thrown.z) * 0.5f;
				// It turns over away from the blast, about up × its way by as much as it is thrown, beyond 2π a second 4π
				// (human_combat_process_explosion_hit 0xADC480, human_combat_apply_explosion_ragdoll_impulse 0xAD4440)
				var spin = Vector3.Cross( Vector3.Up, way ) * speed;
				if ( spin.Length > 2 * MathF.PI ) spin = spin.Normal * 4 * MathF.PI;
				ragdoll.Blast( at, thrown, speed, spin );
			}
		}
	}
}
