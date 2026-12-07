using System.Threading.Tasks;
using GeoMod.Effects;

namespace RfgMountTest;

/// <summary>
/// What one of Guerrilla's effects looks like: it as Armageddon's effect file (the mount's effects/&lt;name&gt;.effect, which
/// <see cref="EffectSimulation"/> plays), and each emitter's colour texture with its flip book's tiles (effects/&lt;name&gt;.tiles). An effect's
/// visual is a name in vfx.xtbl, whose Filename is the file (wep_edf_rifle_flash_a is wep_edf_rifle_muzzle_flash_a.effectx).
/// </summary>
public sealed class EffectLook
{
	/// <summary>The sampler every particle shader takes its colours from.</summary>
	const uint ColourSampler = 0x79A00DFF;

	/// <summary>An emitter's texture and how many tiles across and down it is.</summary>
	public sealed record Sprite( Texture Texture, int Across, int Down );

	sealed record Parts( byte[] Bytes, string[] Lines, EffectSummary Summary, IReadOnlyList<LightSettings> Lights, IReadOnlyList<CoronaSettings> Coronas );

	/// <summary>
	/// How far off it is seen, in metres, from vfx.xtbl's LOD: it fades from Fading_start to Fading_end (0 without), whether it comes back
	/// once nearer again (Restore), and how far off it may start at all (Spawning's Distance, 0 without).
	/// </summary>
	public sealed record Reach( float Start, float End, bool Restore, float Spawns );

	/// <summary>Its reach; null for one whose vfx.xtbl entry has no LOD.</summary>
	public Reach Seen { get; private init; }

	public string Name { get; }
	public byte[] Bytes { get; }
	/// <summary>By emitter: null for one whose texture can't be read.</summary>
	public Sprite[] Sprites { get; }
	/// <summary>By emitter: whether it isn't drawn. A distortion bends what is behind it, which isn't done yet.</summary>
	public bool[] Hidden { get; }

	/// <summary>Its lights (most have none: Guerrilla's 23 are in muzzle flashes, explosions and the multiplayer flags).</summary>
	public IReadOnlyList<LightSettings> Lights { get; private init; } = [];

	/// <summary>Its coronas (60 of Guerrilla's 434 visuals have some, 188 in all), and each one's texture, null where it can't be read.</summary>
	public IReadOnlyList<CoronaSettings> Coronas { get; private init; } = [];
	public Sprite[] CoronaSprites { get; private init; } = [];

	/// <summary>Whether an emitter isn't drawn.</summary>
	public bool IsHidden( int emitter ) => Hidden is { } hidden && emitter < hidden.Length && hidden[emitter];

	EffectLook( string name, byte[] bytes, Sprite[] sprites, bool[] hidden )
	{
		Name = name;
		Bytes = bytes;
		Sprites = sprites;
		Hidden = hidden;
	}

	static readonly Dictionary<string, Task<EffectLook>> s_looks = new();
	static readonly Dictionary<string, Texture> s_textures = new();
	static Task<Dictionary<string, string>> s_files;
	static readonly Dictionary<string, Reach> s_reaches = new();
	static string s_edition;

	/// <summary>Reads them all again when next asked for: what was read is kept by the editor between plays, and through code reloads.</summary>
	public static void Forget()
	{
		s_looks.Clear();
		s_textures.Clear();
		s_reaches.Clear();
		s_files = null;
	}

	/// <summary>An effect's look, read once; null if it has none that can be read.</summary>
	/// <param name="name">An effect's visual: its name in vfx.xtbl.</param>
	public static Task<EffectLook> Of( string name )
	{
		if ( s_edition != Edition.Ident )
		{
			s_edition = Edition.Ident;
			s_looks.Clear();
			s_textures.Clear();
			s_files = null;
		}
		name = name.ToLowerInvariant();
		if ( !s_looks.TryGetValue( name, out var look ) ) s_looks[name] = look = Read( name );
		return look;
	}

	/// <summary>vfx.xtbl: each visual's file, by its name (both lower case, the file without its .effectx).</summary>
	static async Task<Dictionary<string, string>> Files()
	{
		var files = new Dictionary<string, string>();
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		if ( mount?.GetByPath( $"mount://{Edition.Ident}/tables/vfx.xtbl" ) is not { } loader ) return files;
		var text = await GameTask.RunInThreadAsync( async () => await loader.GetOrCreate() as string );
		await GameTask.MainThread();
		if ( text is null ) return files;
		static string Inside( string entry, string tag )
		{
			int from = entry.IndexOf( $"<{tag}>", StringComparison.OrdinalIgnoreCase ), to = entry.IndexOf( $"</{tag}>", StringComparison.OrdinalIgnoreCase );
			return from < 0 || to < from ? null : entry.Substring( from + tag.Length + 2, to - from - tag.Length - 2 ).Trim().ToLowerInvariant();
		}
		foreach ( var entry in text.Split( "<Effect>" ) )
		{
			if ( Inside( entry, "Name" ) is not { Length: > 0 } visual || Inside( entry, "Filename" ) is not { Length: > 0 } file ) continue;
			files.TryAdd( visual, file.EndsWith( ".effectx" ) ? file[..^8] : file );
			if ( Inside( entry, "LOD" ) is not { } lod ) continue;
			static float Number( string text ) => float.TryParse( text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value ) ? value : 0;
			var spawning = Inside( lod, "Spawning" );
			s_reaches.TryAdd( visual, new Reach( Number( Inside( lod, "Fading_start" ) ), Number( Inside( lod, "Fading_end" ) ), Inside( lod, "Restore" ) != "false",
				spawning is null ? 0 : Number( Inside( spawning, "Distance" ) ) ) );
		}
		return files;
	}

	static async Task<EffectLook> Read( string visual )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		var name = (await (s_files ??= Files())).TryGetValue( visual, out var file ) ? file : visual;
		var path = $"mount://{Edition.Ident}/effects/{name}";
		if ( mount?.GetByPath( path + ".effect" ) is not { } effect || mount.GetByPath( path + ".tiles" ) is not { } tiles ) return null;
		var parts = await GameTask.RunInThreadAsync( async () =>
		{
			if ( await effect.GetOrCreate() is not byte[] bytes || await tiles.GetOrCreate() is not string lines ) return null;
			try
			{
				return new Parts( bytes, lines.Split( '\n', StringSplitOptions.RemoveEmptyEntries ), EffectSummary.Read( bytes ), LightSettings.ReadAll( bytes ),
					CoronaSettings.ReadAll( bytes ) );
			}
			catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException )
			{
				Log.Warning( $"effect {name}: {e.Message}" );
				return null;
			}
		} );
		await GameTask.MainThread();
		if ( parts is null ) return null;

		var sprites = new Sprite[parts.Summary.Emitters.Count];
		var hidden = new bool[sprites.Length];
		for ( int n = 0; n < sprites.Length; n++ )
		{
			hidden[n] = parts.Summary.Emitters[n].Material?.Distorts == true;
			sprites[n] = SpriteOf( mount, parts.Lines, parts.Summary.Emitters[n].Material );
		}
		var coronaSprites = new Sprite[parts.Coronas.Count];
		for ( int n = 0; n < coronaSprites.Length && n < parts.Summary.Coronas.Count; n++ )
			coronaSprites[n] = SpriteOf( mount, parts.Lines, parts.Summary.Coronas[n].Material );
		return new EffectLook( name, parts.Bytes, sprites, hidden )
		{
			Seen = s_reaches.GetValueOrDefault( visual ),
			Lights = parts.Lights,
			Coronas = parts.Coronas,
			CoronaSprites = coronaSprites,
		};
	}

	/// <summary>A material's colour texture, as a flip book of its tiles; null if it has none or it can't be read.</summary>
	static Sprite SpriteOf( Sandbox.Mounting.BaseGameMount mount, string[] lines, EffectSummary.Material material )
	{
		var textures = material?.Textures;
		if ( textures is not { Count: > 0 } ) return null;
		int bitmap = textures[0].Bitmap;
		foreach ( var (sampler, each, _) in textures )
			if ( sampler == ColourSampler )
			{
				bitmap = each;
				break;
			}
		if ( bitmap < 0 || bitmap >= lines.Length ) return null;
		var line = lines[bitmap].Split( '\t' );
		if ( line.Length < 3 || Load( mount, line[0] ) is not { } texture ) return null;
		return new Sprite( texture, Math.Max( 1, int.Parse( line[1] ) ), Math.Max( 1, int.Parse( line[2] ) ) );
	}

	/// <summary>A texture by its name, or null.</summary>
	static Texture Load( Sandbox.Mounting.BaseGameMount mount, string name )
	{
		if ( s_textures.TryGetValue( name, out var known ) ) return known;
		var path = $"mount://{Edition.Ident}/textures/{name}.vtex";
		var texture = mount.GetByPath( path ) is null ? null : Texture.Load( path, false );
		return s_textures[name] = texture is { IsValid: true } ? texture : null;
	}
}
