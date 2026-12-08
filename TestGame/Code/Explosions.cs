using System.Globalization;
using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>Guerrilla's explosions: what they damage, push and set off, and their effects.</summary>
public sealed class Explosions : GameObjectSystem<Explosions>
{
	const float M = 39.37f;

	/// <summary>One of Guerrilla's kinds (the mount's ExplosionLoader is the list). Lengths are in metres, times in seconds.</summary>
	/// <param name="Duration">How long it takes to cut out all in its radius; below 0 it is at once, by how strong that is.</param>
	/// <param name="Knockdown">Within how far it knocks people down; Flinch, makes them flinch.</param>
	/// <param name="HumanLeast">The damage it does to people at the edge of its radius; HumanMost, at its middle.</param>
	/// <param name="PlayerTimes">How much of that the player takes.</param>
	/// <param name="VehicleLeast">The damage it does to vehicles and props at the edge of its crumble radius; VehicleMost, at its middle.</param>
	/// <param name="PlayerVehicleTimes">How much of its damage a vehicle the player is in takes (player_veh_mult).</param>
	/// <param name="Shake">How it shakes the camera (camera_shake_type), ShakeTimes how much (camera_shake_multiplier), to nothing at ShakeFalloff metres away (camera_shake_falloff).</param>
	public sealed record Kind( string Name, float Radius, float Crumble, float Impulse, float Structural, float VehicleMost, float Duration, float Delay, HashSet<string> Flags,
		string[] Effects, Dictionary<string, string> MaterialEffects, float Knockdown, float Flinch, float HumanLeast, float HumanMost, float PlayerTimes, float VehicleLeast,
		string Shake, float ShakeTimes, float ShakeFalloff, float PlayerVehicleTimes );

	sealed class Waiting
	{
		public Kind Kind;
		public Transform Place;
		public GameObject Owner;
		public string Material;
	}

	/// <summary>One that cuts as it grows.</summary>
	sealed class Cutter
	{
		public Waiting From;
		public float Time;
		public bool Begun;
	}

	readonly List<Waiting> _waiting = new();
	readonly List<Cutter> _cutters = new();
	float _until;

	static Task<Dictionary<string, Kind>> s_kinds;

	public Explosions( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 4, Update, "Guerrilla's explosions" );
	}

	/// <summary>Reads them again: they are another edition's.</summary>
	public static void Forget() => s_kinds = null;

	static async Task<Dictionary<string, Kind>> Read()
	{
		var kinds = new Dictionary<string, Kind>();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/explosions.txt" ) is not { } loader || await loader.GetOrCreate() is not string text ) return kinds;
		foreach ( var line in text.Split( '\n' ) )
		{
			var p = line.Split( '\t' );
			if ( p.Length < 20 ) continue;
			float F( int n, float otherwise = 0 ) => float.TryParse( p[n], NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : otherwise;
			string[] List( int n ) => p[n].Split( ',', StringSplitOptions.RemoveEmptyEntries );
			float radius = F( 1 ), impulse = F( 5 ), structural = F( 6 );
			kinds.TryAdd( p[0], new Kind( p[0], radius, MathF.Max( radius, F( 2 ) ), impulse, structural < 0 ? impulse : structural, F( 8 ), F( 12, -1000 ) / 1000, F( 13 ) / 1000, List( 17 ).ToHashSet(),
				List( 18 ), List( 19 ).Select( x => x.Split( '=' ) ).GroupBy( x => x[0] ).ToDictionary( x => x.Key, x => x.First()[1] ), F( 3 ), F( 4 ), F( 9 ), F( 10 ), F( 11, 1 ), F( 7 ), p[16], F( 14, 1 ), F( 15 ), p.Length > 20 ? F( 20, 1 ) : 1 ) );
		}
		return kinds;
	}

	/// <summary>Sets one off.</summary>
	/// <param name="place">Where, its forward away from what it is on.</param>
	/// <param name="material">What it is on, if that is known.</param>
	public async Task Explode( string name, Transform place, GameObject owner, string material = null )
	{
		if ( string.IsNullOrEmpty( name ) ) return;
		if ( (await (s_kinds ??= Read())).TryGetValue( name.ToLowerInvariant(), out var kind ) ) _waiting.Add( new Waiting { Kind = kind, Place = place, Owner = owner, Material = material } );
		else Log.Warning( $"there is no explosion {name}" );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		if ( Scene.GetAllComponents<WorldStreamer>().FirstOrDefault() is not { } world ) return;
		// One after the other, a moment in between
		if ( _waiting.Count > 0 && Time.Now >= _until )
		{
			var next = _waiting[0];
			_waiting.RemoveAt( 0 );
			_until = Time.Now + Game.Random.Float( 0.05f, 0.125f );
			GoOff( world, next );
		}
		foreach ( var cutter in _cutters.ToList() ) Cut( world, cutter );
	}

	void GoOff( WorldStreamer world, Waiting one )
	{
		var kind = one.Kind;
		CameraShakes.Near( Scene, kind.Shake, one.Place.Position, kind.ShakeTimes, kind.ShakeFalloff );
		Decals.Blast( Scene, kind, one.Place, one.Material );
		Salvage.Blast( Scene, kind.Name, one.Place.Position );
		VoxelTerrain.Blast( Scene, one.Place.Position, kind.Radius );
		if ( kind.Duration > -1 ) _cutters.Add( new Cutter { From = one } );
		else
		{
			using ( Slow.Time( "explosion" ) ) WorldDamage.Explode( world, one.Place.Position, kind );
			WorldDamage.Push( Scene, one.Place.Position, kind, one.Owner );
		}
		using var slow = Slow.Time( "effects" );
		var effects = Scene.GetSystem<EffectSystem>();
		if ( one.Material is not null && kind.MaterialEffects.TryGetValue( one.Material, out var its ) ) effects?.Run( its, one.Place );
		foreach ( var effect in kind.Effects ) effects?.Run( effect, one.Place );
	}

	void Cut( WorldStreamer world, Cutter cutter )
	{
		var (kind, at) = (cutter.From.Kind, cutter.From.Place.Position);
		cutter.Time += Time.Delta;
		if ( cutter.Time < kind.Delay ) return;
		if ( !cutter.Begun )
		{
			cutter.Begun = true;
			foreach ( var (building, parts) in world.BuildingsNear( at, kind.Radius * M ) )
				foreach ( int part in parts ) building.Structure.Shatter( part, building.ToPart( part, at ), kind.VehicleMost, Vector3.Zero );
			WorldDamage.Push( Scene, at, kind, cutter.From.Owner );
		}
		float grown = kind.Duration > 0 ? ((cutter.Time - kind.Delay) / kind.Duration).Clamp( 0, 1 ) : 1;
		using ( Slow.Time( "explosion" ) )
		{
			if ( kind.Flags.Contains( "nano dissolve" ) ) WorldDamage.Dissolve( world, at, kind.Radius * grown );
			else WorldDamage.Cut( world, at, kind, kind.Radius * grown );
		}
		if ( grown >= 1 ) _cutters.Remove( cutter );
	}

	/// <summary>Sets one off where the camera looks, for testing.</summary>
	[ConCmd( "rfg_explode" )]
	public static void Try( string name = "remote_charge" )
	{
		var scene = Game.ActiveScene;
		if ( !Game.IsPlaying || !scene.IsValid() || !scene.Camera.IsValid() ) return;
		var from = scene.Camera.WorldPosition;
		var hit = scene.Trace.Ray( from + scene.Camera.WorldRotation.Forward * 3 * M, from + scene.Camera.WorldRotation.Forward * 300 * M ).Run();
		if ( !hit.Hit ) return;
		var world = scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		_ = scene.GetSystem<Explosions>()?.Explode( name, new Transform( hit.HitPosition, EffectSystem.Upward( hit.Normal ) ), null, world?.SurfaceOf( hit ).Material );
	}
}
