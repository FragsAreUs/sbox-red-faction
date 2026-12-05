using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// The HUD's and maps' pictures and fonts through the mount, by their paths in it ("textures/terr01_map", "pictures/ui_map_overlay"): loaded when first asked
/// for, null until then and for one the edition hasn't. The minimap reads some of them pixel by pixel too.
/// </summary>
public static class HudPictures
{
	static readonly Dictionary<string, Texture> s_textures = new();
	static readonly Dictionary<string, (Color32[] Pixels, int Width, int Height, float Used)> s_pixels = new();
	static string s_edition;

	/// <summary>Pixel copies kept at most: the world picture, the mask and the zones around the player.</summary>
	const int MostPixels = 20;

	public static Texture Get( string path )
	{
		if ( s_edition != Edition.Ident )
		{
			s_textures.Clear();
			s_pixels.Clear();
			s_edition = Edition.Ident;
		}
		if ( s_textures.TryGetValue( path, out var texture ) ) return texture;
		s_textures[path] = null;
		_ = Load( path, s_edition );
		return null;
	}

	/// <summary>A picture's pixels, a row after another from its top; null until it is loaded.</summary>
	public static Color32[] Pixels( string path, out int width, out int height )
	{
		width = height = 0;
		if ( Get( path ) is not { } texture ) return null;
		if ( !s_pixels.TryGetValue( path, out var copy ) )
		{
			if ( s_pixels.Count >= MostPixels )
			{
				string oldest = null;
				float least = float.MaxValue;
				foreach ( var (name, kept) in s_pixels )
					if ( kept.Used < least )
					{
						least = kept.Used;
						oldest = name;
					}
				s_pixels.Remove( oldest );
			}
			copy = (texture.GetPixels( 0 ), texture.Width, texture.Height, 0);
		}
		s_pixels[path] = copy with { Used = RealTime.Now };
		width = copy.Width;
		height = copy.Height;
		return copy.Pixels;
	}

	static async Task Load( string path, string edition )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( edition );
		if ( mount?.GetByPath( $"mount://{edition}/{path}.vtex" ) is { } loader && await loader.GetOrCreate() is Texture texture && s_edition == edition )
			s_textures[path] = texture;
	}
}
