using System.Globalization;

namespace RfgMountTest;

/// <summary>
/// Guerrilla's material effects (matfx.xtbl, mount://rfg/matfx.txt): layers drawn with a model, as material_effects_apply (Re-Mars-tered 0x6F1DA0) and
/// material_effects_update_render_all (0x6F16C0) do. A model shows the newest of its effects; one ends when its lifetime is over or it is removed, and the
/// one before it shows again. Its time (instanceData's w) is how far through its lifetime it is, 1 to 0 when it counts down (flag 1), 1 without a
/// lifetime. Its added layer is drawn on a copy of each of the model's renderers over it, or of what is drawn alone (a building's piece), with
/// rfg_matfx.shader; its stencil mask by the model's own rfg_surface clipping what isn't left (RfgMask). Ours: no bullet holes are taken away
/// when it counts down (remove_all_decals); the base model's materials are its own, not Guerrilla's layered copies of them.
/// </summary>
public sealed class MaterialEffects : GameObjectSystem<MaterialEffects>
{
	const float M = 39.37f;

	/// <summary>One of an effect's layers: Base (the model) or a material.</summary>
	public sealed class Layer
	{
		public string Shader;
		/// <summary>Stencil_write: it says what of the model is drawn.</summary>
		public bool Mask;
		/// <summary>Additive_blending.</summary>
		public bool Added;
		public Dictionary<string, string> Textures = new( StringComparer.OrdinalIgnoreCase );
		public Dictionary<string, Vector4> Values = new( StringComparer.OrdinalIgnoreCase );

		public Vector4 Value( string name, Vector4 otherwise ) => Values.TryGetValue( name, out var value ) ? value : otherwise;
	}

	public sealed class Effect
	{
		public string Name;
		public List<Layer> Layers = new();
	}

	/// <summary>One put on a model.</summary>
	sealed class Running
	{
		public string Name;
		public float Born;
		/// <summary>In seconds; below 0 until it is removed.</summary>
		public float Lifetime;
		public bool CountDown;
		public Vector3? At;
	}

	/// <summary>A model with effects: its renderers and the copies drawn over them; or one drawn alone, and its copy.</summary>
	sealed class Held
	{
		public List<Running> Effects = new();
		public Running Shown;
		public List<ModelRenderer> Bases = new();
		public List<ModelRenderer> Overs = new();
		public SceneObject Alone, AloneOver;
		/// <summary>How stealthy it is, 0 to 1, when game code says so (human +0xAC0); and the box its line is in.</summary>
		public float? Stealth;
		public BBox StealthBox;
	}

	/// <summary>
	/// A tag: a GameObject under a model with it is a thing of its own, not part of the model, as Guerrilla's player_start_material_effect (RM 0xA34C86) passes
	/// over the weapons, multiplayer objects and object type 10 a person carries: an effect on him isn't on them.
	/// </summary>
	public const string Apart = "matfx_apart";

	Task<Sandbox.Mounting.BaseGameMount> _mount;
	Task<object> _text;
	Dictionary<string, Effect> _effects;
	readonly Dictionary<GameObject, Held> _held = new();
	readonly List<GameObject> _roots = new();
	readonly Dictionary<SceneObject, Held> _alone = new();
	readonly List<SceneObject> _drawnAlone = new();
	readonly Dictionary<string, Texture> _textures = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>When a texture not found is looked for again: the mount may list it later than the effect first wants it.</summary>
	Dictionary<string, float> _missing;
	Material _material;

	public MaterialEffects( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 20, Update, "MaterialEffects" );
	}

	/// <summary>Puts one on a model and what is under it (material_effects_apply).</summary>
	/// <param name="lifetime">In milliseconds; -1 until it is removed.</param>
	/// <param name="countDown">Guerrilla's flag 1: its time runs from 1 to 0.</param>
	/// <param name="at">Where it began in the world (its world_pos), if that matters to it.</param>
	/// <returns>Its handle, to take it off with; null if it couldn't be put on.</returns>
	public static object Apply( GameObject root, string name, int lifetime = -1, bool countDown = false, Vector3? at = null )
	{
		if ( !root.IsValid() || root.Scene?.GetSystem<MaterialEffects>() is not { } system ) return null;
		if ( !system._held.TryGetValue( root, out var held ) ) system._held[root] = held = new Held();
		var running = new Running { Name = name, Born = Time.Now, Lifetime = lifetime < 0 ? -1 : lifetime / 1000f, CountDown = countDown, At = at };
		held.Effects.Add( running );
		return running;
	}

	/// <summary>
	/// Puts one on what is drawn alone, not by a GameObject: a building's piece, its mask set on it and its added layer drawn on a copy of it.
	/// It is taken off once that is deleted.
	/// </summary>
	public static void Apply( Scene scene, SceneObject drawn, string name, int lifetime = -1, bool countDown = false, Vector3? at = null )
	{
		if ( drawn is null || !drawn.IsValid() || scene?.GetSystem<MaterialEffects>() is not { } system ) return;
		if ( !system._alone.TryGetValue( drawn, out var held ) ) system._alone[drawn] = held = new Held { Alone = drawn };
		held.Effects.Add( new Running { Name = name, Born = Time.Now, Lifetime = lifetime < 0 ? -1 : lifetime / 1000f, CountDown = countDown, At = at } );
	}

	/// <summary>
	/// A building's piece a nano swarm took fades with the nano rifle's material effect, reconstructor_shards, counting down (rfg_mover::delete_subpieces
	/// RM 0x72F37A, weapons_get_nano_material_effect 0xBDA160: mat_fx flag 1).
	/// </summary>
	public static void Dissolves( SceneObject drawn, Vector3 at, float seconds ) =>
		Apply( Game.ActiveScene, drawn, "reconstructor_shards", (int)(seconds * 1000), true, at );

	/// <summary>Takes one off a model, every one if no name is given (material_effects_remove).</summary>
	public static void Remove( GameObject root, string name = null )
	{
		if ( !root.IsValid() || root.Scene?.GetSystem<MaterialEffects>() is not { } system || !system._held.TryGetValue( root, out var held ) ) return;
		for ( int k = held.Effects.Count - 1; k >= 0; k-- )
			if ( name is null || held.Effects[k].Name.Equals( name, StringComparison.OrdinalIgnoreCase ) ) held.Effects.RemoveAt( k );
	}

	/// <summary>Takes off the one put on with this handle, as material_effects_remove (RM 0x6F1F50) does.</summary>
	public static void Remove( GameObject root, object handle )
	{
		if ( handle is not Running running || !root.IsValid() || root.Scene?.GetSystem<MaterialEffects>() is not { } system || !system._held.TryGetValue( root, out var held ) ) return;
		held.Effects.Remove( running );
	}

	/// <summary>
	/// How stealthy a model is, 0 to 1, for a stealth mask on it: what human::update_render (RM 0xA9BEDB) writes for it each frame from set_stealth_plus_child_items
	/// (0xA54760); null to go back to the effect's own time. The line is in this box, as Guerrilla's is in the person's.
	/// </summary>
	public static void Stealth( GameObject root, float? stealth, BBox box )
	{
		if ( !root.IsValid() || root.Scene?.GetSystem<MaterialEffects>() is not { } system || !system._held.TryGetValue( root, out var held ) ) return;
		held.Stealth = stealth;
		held.StealthBox = box;
	}

	/// <summary>Whether a model has one.</summary>
	public static bool Has( GameObject root, string name )
	{
		if ( !root.IsValid() || root.Scene?.GetSystem<MaterialEffects>() is not { } system || !system._held.TryGetValue( root, out var held ) ) return false;
		foreach ( var running in held.Effects )
			if ( running.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) ) return true;
		return false;
	}

	void Update()
	{
		if ( Scene.IsEditor ) return;
		Sheen();
		if ( _held.Count + _alone.Count == 0 || !Read() ) return;
		_roots.Clear();
		_roots.AddRange( _held.Keys );
		foreach ( var root in _roots )
		{
			var held = _held[root];
			var (has, anew) = root.IsValid() ? Step( held ) : (false, false);
			if ( !has )
			{
				Clear( held );
				_held.Remove( root );
				continue;
			}
			if ( anew ) Show( root, held );
			Draw( root.WorldPosition, root.GetBounds(), held );
		}
		_drawnAlone.Clear();
		_drawnAlone.AddRange( _alone.Keys );
		foreach ( var drawn in _drawnAlone )
		{
			var held = _alone[drawn];
			var (has, anew) = drawn.IsValid() ? Step( held ) : (false, false);
			if ( !has )
			{
				Clear( held );
				_alone.Remove( drawn );
				continue;
			}
			if ( anew ) ShowAlone( held );
			Draw( drawn.Position, drawn.Bounds, held );
		}
	}

	/// <summary>Takes off its effects that are over. Whether it has one still, and whether that is another than was shown, its copies gone.</summary>
	(bool Has, bool Anew) Step( Held held )
	{
		for ( int k = held.Effects.Count - 1; k >= 0; k-- )
			if ( held.Effects[k].Lifetime >= 0 && Time.Now - held.Effects[k].Born > held.Effects[k].Lifetime ) held.Effects.RemoveAt( k );
		var newest = held.Effects.Count > 0 ? held.Effects[^1] : null;
		if ( newest == held.Shown ) return (newest is not null, false);
		Clear( held );
		held.Shown = newest;
		return (newest is not null, true);
	}

	/// <summary>The effects, once the mount has read them.</summary>
	bool Read()
	{
		if ( _effects is not null ) return true;
		_mount ??= Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( !_mount.IsCompleted ) return false;
		if ( _mount.Result?.GetByPath( $"mount://{Edition.Ident}/matfx.txt" ) is not { } loader )
		{
			_effects = new();
			return true;
		}
		_text ??= loader.GetOrCreate();
		if ( !_text.IsCompleted ) return false;
		_effects = Parse( _text.Result as string ?? "" );
		_material ??= Material.Create( "rfg matfx", "shaders/rfg_matfx.shader" );
		return true;
	}

	static Dictionary<string, Effect> Parse( string text )
	{
		var effects = new Dictionary<string, Effect>( StringComparer.OrdinalIgnoreCase );
		Effect effect = null;
		foreach ( var line in text.Split( '\n' ) )
		{
			var parts = line.TrimEnd( '\r' ).Split( '\t' );
			if ( parts[0] == "effect" && parts.Length > 1 )
			{
				effect = new Effect { Name = parts[1] };
				effects[effect.Name] = effect;
				continue;
			}
			if ( parts[0] != "layer" || effect is null || parts.Length < 2 ) continue;
			var flags = parts.Length > 2 ? parts[2] : "";
			var layer = new Layer { Shader = parts[1], Mask = flags.Contains( "Stencil_write" ), Added = flags.Contains( "Additive_blending" ) };
			if ( parts.Length > 4 )
				foreach ( var pair in parts[4].Split( ',', StringSplitOptions.RemoveEmptyEntries ) )
					if ( pair.Split( '=' ) is { Length: 2 } named ) layer.Textures[named[0]] = named[1];
			if ( parts.Length > 5 )
				foreach ( var pair in parts[5].Split( ',', StringSplitOptions.RemoveEmptyEntries ) )
					if ( pair.Split( '=' ) is { Length: 2 } named && named[1].Split( ' ' ) is { Length: 4 } v )
						layer.Values[named[0]] = new Vector4( Number( v[0] ), Number( v[1] ), Number( v[2] ), Number( v[3] ) );
			effect.Layers.Add( layer );
		}
		return effects;
	}

	static float Number( string text ) => float.TryParse( text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;

	Texture TextureOf( Layer layer, string slot )
	{
		if ( !layer.Textures.TryGetValue( slot, out var name ) ) return null;
		if ( _textures.TryGetValue( name, out var known ) && known is not null ) return known;
		_missing ??= new( StringComparer.OrdinalIgnoreCase );
		if ( _missing.TryGetValue( name, out float again ) && Time.Now < again ) return null;
		var path = $"mount://{Edition.Ident}/textures/{name}.vtex";
		// The mount as it is now: one read again (a remount) lists what the one first asked for may not
		var mount = Sandbox.Mounting.Directory.Mount( Edition.Ident );
		var texture = !mount.IsCompleted || mount.Result?.GetByPath( path ) is null ? null : Texture.Load( path, false );
		if ( texture is { IsValid: true } ) return _textures[name] = texture;
		_missing[name] = Time.Now + 1;
		return null;
	}

	/// <summary>The kind rfg_matfx draws for a shader; -1 for one it doesn't.</summary>
	static int KindOf( string shader ) => shader switch
	{
		"rfg-mp-animated" => 0,
		"rfg-vfx-heal" => 1,
		"rfg-vfx-item-glint" => 2,
		"rfg-vfx-nano-damage" => 3,
		"rfg-vfx-repair-dissolve" => 4,
		_ => -1
	};

	/// <summary>Its renderers get copies for its added layer.</summary>
	void Show( GameObject root, Held held )
	{
		if ( _effects.GetValueOrDefault( held.Shown.Name ) is not { } effect ) return;
		// Those not drawn yet too, a weapon still in its holster: their copies are drawn only while they are (Draw)
		foreach ( var renderer in root.GetComponentsInChildren<ModelRenderer>( true ) )
			if ( renderer.GameObject.Name != Copy && renderer.Model is not null && !IsApart( renderer.GameObject, root ) ) held.Bases.Add( renderer );
		if ( AddedOf( effect ) is null ) return;
		foreach ( var renderer in held.Bases )
		{
			var copy = new GameObject( renderer.GameObject, true, Copy );
			copy.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			ModelRenderer over;
			if ( renderer is SkinnedModelRenderer skinned )
			{
				var bones = copy.AddComponent<SkinnedModelRenderer>();
				bones.Model = skinned.Model;
				bones.UseAnimGraph = false;
				copy.AddComponent<MatfxBones>().From = skinned;
				over = bones;
			}
			else
			{
				over = copy.AddComponent<ModelRenderer>();
				over.Model = renderer.Model;
			}
			over.MaterialOverride = _material;
			over.RenderType = ModelRenderer.ShadowRenderType.Off;
			held.Overs.Add( over );
		}
	}

	/// <summary>What one drawn alone has drawn over it for its added layer: a copy of it.</summary>
	void ShowAlone( Held held )
	{
		if ( _effects.GetValueOrDefault( held.Shown.Name ) is not { } effect || AddedOf( effect ) is null || held.Alone.Model is not { } model ) return;
		var over = new SceneObject( held.Alone.World, model, held.Alone.Transform );
		over.SetMaterialOverride( _material );
		over.Flags.CastShadows = false;
		held.AloneOver = over;
	}

	/// <summary>Whether something under a model is a thing of its own (<see cref="Apart"/>).</summary>
	static bool IsApart( GameObject under, GameObject root )
	{
		for ( var at = under; at.IsValid() && at != root; at = at.Parent )
			if ( at.Tags.Has( Apart ) ) return true;
		return false;
	}

	/// <summary>An effect's added layer that rfg_matfx draws; null if none.</summary>
	static Layer AddedOf( Effect effect )
	{
		Layer added = null;
		foreach ( var layer in effect.Layers )
			if ( layer.Added && KindOf( layer.Shader ) >= 0 ) added = layer;
		return added;
	}

	/// <summary>What a copy drawn over a renderer is called.</summary>
	const string Copy = "matfx";

	void Clear( Held held )
	{
		foreach ( var over in held.Overs )
			if ( over.IsValid() ) over.GameObject.Destroy();
		foreach ( var renderer in held.Bases )
			if ( renderer.IsValid() && renderer.SceneObject is { } scene ) scene.Attributes.Set( "RfgMask", Vector4.Zero );
		held.Overs.Clear();
		held.Bases.Clear();
		if ( held.AloneOver is { } copy && copy.IsValid() ) copy.Delete();
		held.AloneOver = null;
		if ( held.Alone is { } alone && alone.IsValid() ) alone.Attributes.Set( "RfgMask", Vector4.Zero );
	}

	/// <param name="where">Where it is: where its effect began, if that wasn't given.</param>
	/// <param name="box">Its bounds in the world.</param>
	void Draw( Vector3 where, BBox box, Held held )
	{
		if ( _effects.GetValueOrDefault( held.Shown.Name ) is not { } effect ) return;
		var running = held.Shown;
		float w = 1;
		if ( running.Lifetime > 0 )
		{
			w = ((Time.Now - running.Born) / running.Lifetime).Clamp( 0, 1 );
			if ( running.CountDown ) w = 1 - w;
		}
		var at = running.At ?? where;
		if ( held.AloneOver is { } copy && copy.IsValid() && held.Alone.IsValid() ) copy.Transform = held.Alone.Transform;
		// A copy is drawn only while what it is over is
		for ( int n = 0; n < held.Overs.Count && n < held.Bases.Count; n++ )
			if ( held.Overs[n].IsValid() ) held.Overs[n].Enabled = held.Bases[n].IsValid() && held.Bases[n].Enabled;
		if ( held.Stealth is not null ) box = held.StealthBox;
		foreach ( var layer in effect.Layers )
		{
			if ( layer.Mask ) Mask( box, held, layer, w );
			else if ( layer.Added && KindOf( layer.Shader ) is int kind and >= 0 )
			{
				foreach ( var over in held.Overs )
					if ( over.IsValid() && over.SceneObject is { } scene ) Set( scene.Attributes, layer, kind, at, w );
				if ( held.AloneOver is { } alone && alone.IsValid() ) Set( alone.Attributes, layer, kind, at, w );
			}
		}
	}

	/// <summary>A stencil mask: what of the model is drawn.</summary>
	/// <param name="box">Its bounds in the world.</param>
	void Mask( BBox box, Held held, Layer layer, float w )
	{
		bool stealth = layer.Shader == "rfg-vfx-stealth-mask";
		var map = TextureOf( layer, stealth ? "Diffuse_Map" : "Alpha_Map" );
		var tiling = new Vector2( layer.Value( "Alpha_Map_TileU", Vector4.One ).x, layer.Value( "Alpha_Map_TileV", Vector4.One ).x );
		// The stealth line: human::update_render (RM 0xA9BEDB-0xA9BF45) puts it at lerp(top + 0.3 m, bottom - 0.3 m, how stealthy he is), from his box
		// (human::get_bbox 0xA07F90, its minimum first): over his head, wholly drawn, to under his feet, only the glitch. Ours, without a stealth set: by the
		// effect's time, coming down as it counts down
		float height = MathX.Lerp( box.Maxs.z + 0.3f * M, box.Mins.z - 0.3f * M, held.Stealth ?? 1 - w );
		var mask = new Vector4( stealth ? 2 : 1, w, tiling.x, tiling.y );
		foreach ( var renderer in held.Bases )
			if ( renderer.IsValid() && renderer.SceneObject is { } scene ) Masked( scene.Attributes, mask, height, map );
		if ( held.Alone is { } alone && alone.IsValid() ) Masked( alone.Attributes, mask, height, map );
	}

	static void Masked( RenderAttributes attributes, Vector4 mask, float height, Texture map )
	{
		attributes.Set( "RfgMask", mask );
		attributes.Set( "RfgMaskHeight", height );
		if ( map is not null ) attributes.Set( "RfgMaskMap", map );
	}

	/// <summary>An added layer's values for rfg_matfx.</summary>
	void Set( RenderAttributes attributes, Layer layer, int kind, Vector3 at, float w )
	{
		attributes.Set( "MatfxKind", (float)kind );
		attributes.Set( "MatfxInstance", new Vector4( at, w ) );
		var map = TextureOf( layer, kind switch { 0 => "FringeMap", 3 => "Distort_Map", 4 => "Alpha_Map", _ => "Diffuse_Map" } );
		if ( map is not null ) attributes.Set( "MatfxMap", map );
		if ( TextureOf( layer, "Diffuse_Map2" ) is { } map2 ) attributes.Set( "MatfxMap2", map2 );
		switch ( kind )
		{
			case 0:
				attributes.Set( "MatfxColorA", layer.Value( "Diffuse_Color", Vector4.One ) );
				attributes.Set( "MatfxColorB", layer.Value( "Diffuse_Color2", Vector4.One ) );
				attributes.Set( "MatfxValues", new Vector4( layer.Value( "Alpha_1", Vector4.One ).x, layer.Value( "Alpha_2", Vector4.One ).x, layer.Value( "illum_cycle", Vector4.Zero ).x, 0 ) );
				attributes.Set( "MatfxValues2", new Vector4( layer.Value( "Diffuse_Map2_TilingU", Vector4.One ).x, layer.Value( "Diffuse_Map2_TilingV", Vector4.One ).x,
					layer.Value( "Diffuse_Map_OffsetU", Vector4.Zero ).x, layer.Value( "Diffuse_Map_OffsetV", Vector4.Zero ).x ) );
				break;
			case 1:
				attributes.Set( "MatfxValues", new Vector4( layer.Value( "illum_cycle", Vector4.Zero ).x, 0, 0, 0 ) );
				break;
			case 2:
				attributes.Set( "MatfxColorA", layer.Value( "Sweep_Color_A", Vector4.One ) );
				attributes.Set( "MatfxColorB", layer.Value( "Sweep_Color_B", Vector4.One ) );
				break;
			case 3:
				attributes.Set( "MatfxValues", new Vector4( layer.Value( "Distort_Map_TileU", Vector4.One ).x, layer.Value( "Distort_Map_TileV", Vector4.One ).x, 0, 0 ) );
				break;
			default:
				attributes.Set( "MatfxColorA", layer.Value( "Glow_Color_1", Vector4.One ) );
				attributes.Set( "MatfxValues", new Vector4( layer.Value( "Alpha_Map_TileU", Vector4.One ).x, layer.Value( "Alpha_Map_TileV", Vector4.One ).x,
					layer.Value( "Edge_Glow_pct", Vector4.Zero ).x, 0 ) );
				break;
		}
	}

	/// <summary>How near the player a weapon lying about shines (weapon::do_frame_pickup_effect_post, RM 0xBE2D20: 12 m, 0x16EBC58).</summary>
	const float SheenWithin = 12;
	float _sheenAt;

	/// <summary>
	/// Weapons lying about within 12 m of the living player shine with weapon_sheen, those farther don't (weapon_start_pickup_effect 0xBDDCE0,
	/// weapon_stop_pickup_effect 0xBDA1F0). Ours: looked at four times a second; the weapon's class 7 and its info's flag (+0xD bit 0) that keep it
	/// from shining weren't read.
	/// </summary>
	void Sheen()
	{
		if ( Time.Now < _sheenAt || Scene.GetSystem<LooseWeapons>() is not { } loose ) return;
		_sheenAt = Time.Now + 0.25f;
		var player = Scene.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		bool alive = player.IsValid() && player.Thing is not { Dead: true };
		foreach ( var weapon in loose.All )
		{
			if ( !weapon.Made.IsValid() ) continue;
			bool near = alive && !weapon.Carried && weapon.Made.WorldPosition.Distance( player.WorldPosition ) < SheenWithin * M;
			bool has = Has( weapon.Made, "weapon_sheen" );
			if ( near && !has ) Apply( weapon.Made, "weapon_sheen" );
			else if ( !near && has ) Remove( weapon.Made, "weapon_sheen" );
		}
	}

	/// <summary>Puts one of them on the player, to see it: rfg_matfx name [seconds].</summary>
	[ConCmd( "rfg_matfx" )]
	public static void Try( string name = "nanorifle_damage", float seconds = 3 )
	{
		var player = Game.ActiveScene?.GetAllComponents<GuerrillaPlayer>().FirstOrDefault();
		if ( player is null ) return;
		var at = player.WorldPosition + Vector3.Up * M;
		Apply( player.GameObject, name, seconds > 0 ? (int)(seconds * 1000) : -1, true, at );
	}
}

/// <summary>
/// A material effect's copy takes every bone of the model it is drawn over, as that model has them when drawn: the vehicles' parts and their debris put
/// theirs by hand (VehicleBones, VehicleDebris), hiding what is off at no size, which a bone merge doesn't follow.
/// </summary>
public sealed class MatfxBones : Component
{
	public SkinnedModelRenderer From { get; set; }
	SkinnedModelRenderer _look;

	protected override void OnPreRender()
	{
		_look ??= GetComponent<SkinnedModelRenderer>();
		if ( !From.IsValid() || From.SceneModel is not { } from || !from.IsValid() || !_look.IsValid() || _look.SceneModel is not { } to || !to.IsValid() ) return;
		int count = From.Model?.BoneCount ?? 0;
		for ( int b = 0; b < count; b++ ) to.SetBoneWorldTransform( b, from.GetBoneWorldTransform( b ) );
	}
}
