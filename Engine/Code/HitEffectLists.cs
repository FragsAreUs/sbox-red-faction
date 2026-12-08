using System.Globalization;
using System.Threading.Tasks;

namespace RedFaction;

/// <summary>What the game's materials sound and look like when something happens to them, and how what stands holds, as the mount gives it (mount://rfg/hit_effects.txt; see the mount's HitEffectLoader). Empty where the mount has none.</summary>
public sealed class HitEffectLists
{
	/// <summary>What happens to a material.</summary>
	public sealed class Event
	{
		/// <summary>How much of it is small, medium and large.</summary>
		public float[] Sizes = new float[3];
		/// <summary>The effects by the other material (empty: any) and the shape, small to large.</summary>
		public readonly Dictionary<(string Other, string Shape), string[]> Effects = new();
		/// <summary>The shape that stands in for those it has none for, by the other material.</summary>
		public readonly Dictionary<string, string> Standard = new();
	}

	/// <summary>What a group of weapons does to a material.</summary>
	public sealed class Mark
	{
		public string Any;
		public readonly Dictionary<string, string> ByShape = new();
	}

	/// <summary>A thing of its own kind.</summary>
	/// <param name="Material">What it is of; null if that isn't given.</param>
	/// <param name="Impact">Its own effect as it hits something, rolls or slides; null for its material's.</param>
	/// <param name="Least">The least energy that is heard, if its material has none so small; below 0 for none.</param>
	public sealed record Thing( string Material, string Impact, float Least );

	readonly Dictionary<string, Thing> _things = new();

	/// <summary>A thing by its name in level_objects.xtbl; null if there is nothing about it.</summary>
	public Thing ThingOf( string kind ) => string.IsNullOrEmpty( kind ) ? null : _things.GetValueOrDefault( kind.ToLowerInvariant() );

	readonly Dictionary<string, string> _physical = new();

	/// <summary>What one of the game's physical materials counts as ("stone-indestructo": "stone", its EffectMaterial in rfg_materials.xtbl); null if it isn't there.</summary>
	public string OfPhysical( string name ) => _physical.GetValueOrDefault( name.ToLowerInvariant() );

	readonly Dictionary<string, string> _shapes = new();
	readonly Dictionary<(string Material, string What), Event> _events = new();
	readonly Dictionary<(string Group, string Material), Mark> _bullets = new(), _blows = new(), _holes = new();
	string _bulletGroup = "", _blowGroup = "";

	/// <summary>The settings of what stands.</summary>
	public Dictionary<string, float> Stress { get; } = new();

	static Task<HitEffectLists> s_read;
	static HitEffectLists s_lists;

	/// <summary>The lists if they are read by now.</summary>
	public static HitEffectLists Now
	{
		get
		{
			if ( s_lists is null ) _ = Read();
			return s_lists;
		}
	}

	/// <summary>The lists, read once.</summary>
	public static Task<HitEffectLists> Read() => s_read ??= ReadOnce();

	/// <summary>Reads them again: they are another edition's.</summary>
	public static void Forget() => (s_read, s_lists) = (null, null);

	static async Task<HitEffectLists> ReadOnce()
	{
		var lists = new HitEffectLists();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/hit_effects.txt" ) is { } loader && await loader.GetOrCreate() is string text ) lists.Fill( text );
		return s_lists = lists;
	}

	public void Fill( string text )
	{
		foreach ( var line in text.Split( '\n' ) )
		{
			var p = line.Split( '\t' );
			float F( int n ) => float.TryParse( p[n], NumberStyles.Float, CultureInfo.InvariantCulture, out float value ) ? value : 0;
			switch ( p[0] )
			{
				case "material":
					_shapes[p[1]] = p[2] == "" ? "solid" : p[2];
					break;
				case "event":
					EventOf( p[1], p[2] ).Sizes = new[] { F( 3 ), F( 4 ), F( 5 ) };
					break;
				case "effect":
					var its = EventOf( p[1], p[2] );
					its.Effects[(p[3], p[4])] = new[] { p[5], p[6], p[7] };
					if ( !its.Standard.ContainsKey( p[3] ) || p[4] == _shapes.GetValueOrDefault( p[1] ) ) its.Standard[p[3]] = p[4];
					break;
				case "bullet":
					if ( p[2] == "1" ) _bulletGroup = p[1];
					Add( _bullets, p[1], p[3], p[4], p[5] );
					if ( p.Length > 6 ) Add( _holes, p[1], p[3], p[4], p[6] );
					break;
				case "blow":
					if ( p[2] == "1" ) _blowGroup = p[1];
					Add( _blows, p[1], p[3], p[4], p[5] );
					break;
				case "thing":
					_things.TryAdd( p[1], new Thing( p[2] == "" ? null : p[2], p[3] == "" ? null : p[3], p[4] == "" ? -1 : F( 4 ) ) );
					break;
				case "stress":
					Stress[p[1]] = F( 2 );
					break;
				case "physical":
					if ( p[2] != "" ) _physical[p[1]] = p[2];
					break;
			}
		}
	}

	Event EventOf( string material, string what )
	{
		if ( !_events.TryGetValue( (material, what), out var its ) ) _events[(material, what)] = its = new Event();
		return its;
	}

	static void Add( Dictionary<(string, string), Mark> marks, string group, string material, string shape, string effect )
	{
		if ( effect == "" ) return;
		if ( !marks.TryGetValue( (group, material), out var mark ) ) marks[(group, material)] = mark = new Mark { Any = effect };
		else mark.ByShape[shape] = effect;
	}

	/// <summary>The size of something that happens to a material: 0 small to 2 large; below 0 it is nothing.</summary>
	public int SizeOf( string material, string what, float much )
	{
		if ( !_events.TryGetValue( (material ?? "", what), out var its ) ) return -1;
		for ( int n = 2; n >= 0; n-- )
			if ( much > its.Sizes[n] ) return n;
		return -1;
	}

	/// <summary>The effect of something that happens to a material; null for none.</summary>
	/// <param name="shape">Null for what the material usually is.</param>
	/// <param name="other">The other material, if there is one.</param>
	public string EffectOf( string material, string what, int size, string shape = null, string other = null )
	{
		if ( size < 0 || material is null || !_events.TryGetValue( (material, what), out var its ) ) return null;
		shape ??= _shapes.GetValueOrDefault( material, "solid" );
		if ( !string.IsNullOrEmpty( other ) && its.Effects.TryGetValue( (other, shape), out var pair ) ) return pair[size];
		if ( its.Effects.TryGetValue( ("", shape), out var any ) ) return any[size];
		// A shape without any is as one that has some, with any material before with this one
		if ( its.Standard.TryGetValue( "", out var standard ) && its.Effects.TryGetValue( ("", standard), out any ) ) return any[size];
		return !string.IsNullOrEmpty( other ) && its.Standard.TryGetValue( other, out standard ) && its.Effects.TryGetValue( (other, standard), out pair ) ? pair[size] : null;
	}

	/// <summary>The effect of a weapon's shot on a material, and of its blow; null for none.</summary>
	public string BulletOn( string group, string material, string shape ) => On( _bullets, group ?? _bulletGroup, material, shape );
	public string BlowOn( string group, string material, string shape ) => On( _blows, group ?? _blowGroup, material, shape );
	/// <summary>The decal a shot leaves on a material (rfg_bullet_groups.xtbl's Bullet_Hole, a decal_info.xtbl entry); null for none.</summary>
	public string HoleOn( string group, string material, string shape ) => On( _holes, group ?? _bulletGroup, material, shape );

	static string On( Dictionary<(string, string), Mark> marks, string group, string material, string shape ) =>
		marks.TryGetValue( (group.ToLowerInvariant(), material ?? ""), out var mark ) ? mark.ByShape.GetValueOrDefault( shape ?? "", mark.Any ) : null;
}
