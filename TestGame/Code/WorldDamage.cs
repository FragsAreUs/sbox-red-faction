namespace RfgMountTest;

/// <summary>What explosions, shots, blows and falls do to Guerrilla's world, in its numbers.</summary>
public static class WorldDamage
{
	const float M = 39.37f;
	/// <summary>How much a shot's and a blow's damage counts on what is built; a shot's on glass.</summary>
	const float Shots = 200, Blows = 100, ShotsOnGlass = 7.5f;

	/// <summary>An explosion that breaks what is weaker than it.</summary>
	public static void Explode( WorldStreamer world, Vector3 at, Explosions.Kind kind )
	{
		foreach ( var (building, parts) in world.BuildingsNear( at, kind.Crumble * M ) )
		{
			foreach ( int part in parts )
			{
				var place = building.ToPart( part, at );
				if ( kind.Structural > 0 ) building.Structure.Shatter( part, place, kind.Structural, Vector3.Zero );
				building.Structure.Explode( part, place, kind.Radius * M, kind.Crumble * M, kind.Structural, kind.Impulse );
			}
			building.PushLoose( at );
			building.Settle();
		}
	}

	/// <summary>One that cuts out all within reach.</summary>
	public static void Cut( WorldStreamer world, Vector3 at, Explosions.Kind kind, float radius )
	{
		if ( radius <= 0 ) return;
		foreach ( var (building, parts) in world.BuildingsNear( at, radius * M ) )
		{
			foreach ( int part in parts ) building.Structure.Cut( part, building.ToPart( part, at ), radius * M, kind.Impulse );
			building.Settle();
		}
	}

	/// <summary>One that takes away all within reach, what the ground holds too: "nano dissolve", the nano rifle's.</summary>
	public static void Dissolve( WorldStreamer world, Vector3 at, float radius )
	{
		if ( radius <= 0 ) return;
		foreach ( var (building, parts) in world.BuildingsNear( at, radius * M ) )
		{
			foreach ( int part in parts ) building.Dissolve( part, building.ToPart( part, at ), radius * M );
			building.Settle();
		}
	}

	/// <summary>An explosion's push on what lies about, and what else it sets off.</summary>
	public static void Push( Scene scene, Vector3 at, Explosions.Kind kind, GameObject owner )
	{
		BodyDamage.Explode( scene, at, kind, owner );
		PropDamage.Explode( scene, at, kind, owner );
		LooseWeapons.Explode( scene, at, kind, owner );
		foreach ( var prop in scene.GetAllComponents<PushedProp>().ToList() )
		{
			if ( prop.GetComponent<Rigidbody>() is not { } body ) continue;
			var box = prop.GameObject.GetBounds();
			var near = box.ClosestPoint( at );
			float away = near.Distance( at ) / M;
			if ( away >= kind.Radius ) continue;
			var way = away > 0.01f ? (near - at).Normal : (box.Center - at).Normal;
			// Some of it goes up
			if ( way.z > 0 ) way.z += (1 - way.z) * 0.5f;
			float falls = (1 - away / kind.Crumble).Clamp( 0, 1 );
			float speed = MathF.Min( 20, kind.Impulse * falls / MathF.Max( 1, prop.Prop?.Mass ?? body.Mass ) );
			body.Velocity += way * speed * M;
			body.AngularVelocity += Vector3.Cross( Vector3.Up, way ) * 2.5f * falls;
		}
		foreach ( var vehicle in scene.GetAllComponents<GuerrillaVehicle>().ToList() ) Blast( vehicle, at, kind, owner );
		if ( kind.Flags.Contains( "ignore projectiles" ) ) return;
		foreach ( var other in scene.GetAllComponents<WeaponProjectile>().ToList() )
			if ( other.Weapon.ProjectileFlag( "detonate on explosion impact" ) && other.WorldPosition.Distance( at ) < kind.Crumble * M ) other.End( null );
	}

	/// <summary>
	/// An explosion's push on a vehicle (explosion_get_damage_and_impulse, Re-Mars-tered 0x6E76E0, and vehicle_process_explosion_hit 0xBC2AD0). Within its
	/// radius of the nearest side of the vehicle's box, it pushes it away by its impulse, falling to nothing at its crumble radius (fl_parameter on
	/// m_secondary_radius), and what points up points 0.7071 nearer straight up (0x3F3504F3, a vehicle's); it turns it as hard about the level line across
	/// that. The player's driving would times it by player_vehicle_impulse_mult, which is 1 in every explosion. Its damage is the vehicle's
	/// (<see cref="VehicleHealth.Blasted"/>), to its crumble radius.
	/// </summary>
	static void Blast( GuerrillaVehicle vehicle, Vector3 at, Explosions.Kind kind, GameObject owner )
	{
		if ( vehicle.Waiting || vehicle.NearestOnBox( at ) is not { } near ) return;
		float away = near.Distance( at ) / M;
		var health = vehicle.GetComponent<VehicleHealth>();
		health?.Blasted( kind, away, owner, at );
		if ( away >= kind.Radius || health is { JustBlewUp: true } ) return;
		float falls = (1 - away / kind.Crumble).Clamp( 0, 1 ), push = kind.Impulse * falls;
		if ( push <= 0 ) return;
		var way = (away > 0.001f ? near - at : vehicle.Middle - at).Normal;
		if ( way.z > 0 ) way.z += (1 - way.z) * 0.70710677f;
		// Ours: the order of the cross isn't read out; this one rolls it away from the blast
		var turn = Vector3.Cross( Vector3.Up, way ).Normal;
		if ( PlayerWeapons.Tells ) Log.Info( $"{kind.Name} on {vehicle.Data.Name} {away:0.0} m off: {push:0} kg m/s" );
		vehicle.Blast( way * push, turn * push );
	}

	/// <summary>A shot hit something. What flies does its damage by its explosion.</summary>
	public static void Shot( WorldStreamer world, WeaponHit hit )
	{
		if ( VehicleHealth.Shot( hit ) || BodyDamage.Shot( hit ) || PropDamage.Shot( world, hit ) || LooseWeapons.Shot( world.Scene, hit ) ) return;
		if ( hit.Weapon.HasProjectile || hit.Weapon.IsThrown || world.PieceOf( hit.Shape ) is not { } held ) return;
		var (building, structure) = (held.Building, held.Building.Structure);
		// What is loose is pushed as a prop is (object_mover::process_bullet_hit, PropDamage.Shot)
		building.Push( held.Piece, hit.Place, -hit.Normal * BodyDamage.ShotDamage( hit, false ) * PropDamage.ShotPush );
		int part = structure.PartOf( held.Piece );
		var at = building.ToPart( part, hit.Place );
		float damage = MathF.Max( 1, hit.Weapon.Values.Number( "damage_scaling_min/npc_damage", hit.Weapon.Values.Number( "damage_scaling_max/npc_damage", 1 ) ) );
		var piece = structure.File.Pieces[held.Piece];
		if ( structure.IsGlass( held.Piece ) && hit.Weapon.Flag( "shatter" ) ) structure.Shatter( part, at, damage * ShotsOnGlass, building.WayToPart( part, hit.Way ) );
		else if ( piece.ByShots ) structure.Damage( held.Piece, damage * (structure.IsGlass( held.Piece ) ? ShotsOnGlass : Shots), at );
		else return;
		building.Settle();
	}

	/// <summary>A blow hit something. What isn't built to be struck only takes the hammer's. Whether it goes on: it is stopped by what it can't break.</summary>
	public static bool Blow( WorldStreamer world, WeaponHit hit )
	{
		if ( world.PieceOf( hit.Shape ) is not { } held ) return true;
		var (building, structure) = (held.Building, held.Building.Structure);
		int part = structure.PartOf( held.Piece );
		var row = hit.Blow.Row;
		bool structural = row.Has( "set/flags/flag", "structural damage" );
		if ( !structural && !structure.File.Pieces[held.Piece].ByBlows && !structure.IsGlass( held.Piece ) ) return false;
		float damage = row.Number( "set/damage/structuredamage", row.Number( "set/damage/defaultdamage", row.Number( "defaultdamage/playerdamage" ) ) ) * hit.Times;
		bool breaks = structure.IsGlass( held.Piece ) || structure.Beats( held.Piece, damage * Blows );
		var at = building.ToPart( part, hit.Place );
		if ( structure.IsGlass( held.Piece ) ) structure.Shatter( part, at, damage, building.WayToPart( part, hit.Way ) );
		structure.Damage( held.Piece, damage * Blows, at );
		building.Settle();
		return breaks;
	}
}
