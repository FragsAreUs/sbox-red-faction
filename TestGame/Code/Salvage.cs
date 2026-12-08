using System.Globalization;
using System.Threading.Tasks;
using GeoMod.Formats;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's salvage: pieces that come of what is broken, which Mason gets by touching them.
/// A building has salvage_num_pieces of its salvage_material (gameplay_properties.xtbl). Each time a part of it breaks off, one may come
/// (rfg_dyn_shardify_work, 0x73CECC to 0x73D190): as likely as its pieces left times the square of how much of it is gone over its
/// game_destroyed_pct (a percentage), and sure once it is dead; one that comes is one less it has.
/// An explosion makes up to its MaxSalvagePieces of its SalvageMaterial, each as likely as its SalvageProbability (explosions.xtbl;
/// explosion_create_internal, 0x6EFEF0), thrown off a random way.
/// Each is one of its material's Item_3d (salvage.xtbl), worth its Value; it can be touched Salvage_touch_delay_ms after it is made
/// (tweak_table.xtbl), giving salvage (item_touch_give_salvage, 0xA3B510) and playing its Touch_Sound.
/// Ours: how much of a building is gone is by weight (Guerrilla counts its pieces); dead is when that reaches game_destroyed_pct, or all of it
/// for one without; the item is one of the list at random; it is thrown up at 2 to 5 m/s; a building keeps what it has left while the game runs.
/// </summary>
public sealed class Salvage : GameObjectSystem
{
	const float M = 39.37f;

	/// <summary>The salvage Mason has.</summary>
	public static int Held { get; private set; }

	/// <summary>Called when he gets some, with how much.</summary>
	public static Action<int> Got { get; set; }

	sealed record Use( int Pieces, string Material, float DestroyedPct );
	sealed record Material( string[] Items, int Value );
	sealed record Blasts( string Material, int Most, float Chance );

	sealed class Tables
	{
		public readonly Dictionary<string, Use> Uses = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, Material> Materials = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, Blasts> Explosions = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, string> TouchSounds = new( StringComparer.OrdinalIgnoreCase );
		public float TouchAfter;
	}

	sealed class Piece
	{
		public GameObject Made;
		public int Value;
		public string Sound;
		public float From;
	}

	static Task<Tables> s_tables;
	/// <summary>What each building has left, by handle (its uid is shared).</summary>
	static readonly Dictionary<uint, int> s_left = new();
	readonly List<Piece> _pieces = new();

	public Salvage( Scene scene ) : base( scene )
	{
		s_tables ??= Read();
		WorldBuilding.CameOff = ( building, at ) => CameOff( building, at );
		Listen( Stage.FinishUpdate, 5, Touch, "Guerrilla's salvage" );
	}

	/// <summary>Forgets what was read, for a mount that was read again.</summary>
	public static void Forget() => s_tables = null;

	static float Number( string text, float without = 0 ) =>
		float.TryParse( text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : without;

	static async Task<Tables> Read()
	{
		var tables = new Tables { TouchAfter = await PlayerWeapons.Tweak( "Salvage_touch_delay_ms", 1000 ) / 1000 };
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		async Task<string> Text( string table ) =>
			mount?.GetByPath( $"mount://{Edition.Ident}/tables/{table}" ) is { } loader && await loader.GetOrCreate() is string text ? text : null;
		foreach ( var table in new[] { "gameplay_properties.xtbl", "dlc01_gameplay_properties.xtbl" } )
			foreach ( var row in Table.Elements( Table.Rows( await Text( table ) ), "Gameplay" ) )
			{
				int pieces = (int)Number( Table.First( row, "salvage_num_pieces" ) );
				if ( pieces > 0 )
					tables.Uses.TryAdd( Table.First( row, "Name" ).Trim(), new Use( pieces, Table.First( row, "salvage_material" ).Trim(), Number( Table.First( row, "game_destroyed_pct" ), -1 ) ) );
			}
		foreach ( var row in Table.Elements( Table.Rows( await Text( "salvage.xtbl" ) ), "Material" ) )
		{
			var items = Table.Elements( Table.First( row, "Item_list" ), "Item_3d" ).Select( x => x.Trim() ).Where( x => x != "" ).ToArray();
			if ( items.Length > 0 ) tables.Materials[Table.First( row, "Name" ).Trim()] = new Material( items, (int)Number( Table.First( row, "Value" ) ) );
		}
		foreach ( var table in new[] { "explosions.xtbl", "dlc01_explosions.xtbl" } )
			foreach ( var row in Table.Elements( Table.Rows( await Text( table ) ), "Explosion" ) )
			{
				int most = (int)Number( Table.First( row, "MaxSalvagePieces" ) );
				float chance = Number( Table.First( row, "SalvageProbability" ) );
				if ( most > 0 && chance > 0 ) tables.Explosions.TryAdd( Table.First( row, "Name" ).Trim(), new Blasts( Table.First( row, "SalvageMaterial" ).Trim(), most, chance ) );
			}
		foreach ( var row in Table.Elements( Table.Rows( await Text( "items_3d.xtbl" ) ), "Item" ) )
			if ( Table.First( row, "Touch_Script" ).Trim() == "give_salvage" )
				tables.TouchSounds[Table.First( row, "Name" ).Trim()] = Table.First( row, "Touch_Sound" ).Trim();
		return tables;
	}

	void CameOff( WorldBuilding building, Vector3 at )
	{
		if ( building.Scene != Scene || string.IsNullOrEmpty( building.Use ) || s_tables is not { IsCompletedSuccessfully: true } read ) return;
		var tables = read.Result;
		if ( !tables.Uses.TryGetValue( building.Use, out var use ) ) return;
		int left = s_left.TryGetValue( building.Thing.Handle, out int had ) ? had : use.Pieces;
		if ( left <= 0 ) return;
		float lost = building.Structure.LostShare, dead = use.DestroyedPct > 0 ? use.DestroyedPct / 100 : 1;
		float chance = lost >= dead ? 1 : left * (lost / dead) * (lost / dead);
		if ( chance < 1 && Game.Random.Float() > chance ) return;
		s_left[building.Thing.Handle] = left - 1;
		_ = Make( tables, use.Material, at );
	}

	/// <summary>An explosion may leave salvage where it went off.</summary>
	public static void Blast( Scene scene, string explosion, Vector3 at )
	{
		if ( s_tables is not { IsCompletedSuccessfully: true } read || !read.Result.Explosions.TryGetValue( explosion, out var blasts ) ) return;
		if ( scene.GetSystem<Salvage>() is not { } salvage ) return;
		for ( int n = 0; n < blasts.Most; n++ )
			if ( Game.Random.Float() <= blasts.Chance ) _ = salvage.Make( read.Result, blasts.Material, at );
	}

	async Task Make( Tables tables, string materialName, Vector3 at )
	{
		if ( !tables.Materials.TryGetValue( materialName ?? "", out var material ) ) return;
		var item = material.Items[Game.Random.Int( 0, material.Items.Length - 1 )];
		var model = await Model.LoadAsync( $"mount://{Edition.Ident}/items/{item}.vmdl" );
		if ( model is null || model.IsError || !Scene.IsValid() ) return;
		var made = Scene.CreateObject();
		made.Name = item;
		made.WorldPosition = at;
		made.WorldRotation = Rotation.Random;
		made.AddComponent<ModelRenderer>().Model = model;
		// It shines until it is taken (salvage_sheen, its items_3d MaterialEffect: object_item_process RM 0xAA775E)
		MaterialEffects.Apply( made, "salvage_sheen" );
		var box = made.AddComponent<BoxCollider>();
		box.Center = model.Bounds.Center;
		box.Scale = model.Bounds.Size;
		made.Tags.Add( WorldBuilding.LooseTag );
		var body = made.AddComponent<Rigidbody>();
		var way = Vector3.Random.Normal;
		body.Velocity = way.WithZ( MathF.Abs( way.z ) ) * Game.Random.Float( 2, 5 ) * M;
		_pieces.Add( new Piece { Made = made, Value = material.Value, Sound = tables.TouchSounds.GetValueOrDefault( item, "" ), From = Time.Now + tables.TouchAfter } );
	}

	void Touch()
	{
		if ( _pieces.Count == 0 ) return;
		foreach ( var piece in _pieces.ToList() )
		{
			if ( !piece.Made.IsValid() )
			{
				_pieces.Remove( piece );
				continue;
			}
			if ( Time.Now < piece.From ) continue;
			foreach ( var player in Scene.GetAllComponents<GuerrillaPlayer>() )
			{
				if ( !AmmoCrates.CloseEnough( piece.Made, player.WorldPosition ) ) continue;
				Held += piece.Value;
				Got?.Invoke( piece.Value );
				if ( piece.Sound.Length > 0 ) _ = GuerrillaSounds.Play( piece.Sound, piece.Made.WorldPosition );
				piece.Made.Destroy();
				_pieces.Remove( piece );
				break;
			}
		}
	}

	/// <summary>Gives salvage, for testing.</summary>
	[ConCmd( "rfg_salvage" )]
	public static void Give( int amount )
	{
		Held = Math.Max( 0, Held + amount );
		Log.Info( $"salvage: {Held}" );
	}
}
