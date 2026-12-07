using GeoMod.Characters;
using GeoMod.Formats;
using System.Text;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Guerrilla;

/// <summary>
/// Guerrilla's clouds and far mountains round its sky, for game code to draw with its own shaders: mount://rfg/meshes/skybox_clouds.sky.
/// skybox.vpp_pc's skybox_clouds mesh holds them, each part with its own material: a dome of clouds overhead and a ring of them along the
/// horizon (rfg-skybox-clouds-2_s and rfg-skybox-clouds_s: textures Layer01_map and Layer23_map, two cloud layers each, numbers
/// Cloud_Fade_Height and Cloud_Full_Height), and a ring of far mountains, the backdrop (rfg-skybox-matte_s: Diffuse_map, Diffuse_Color).
/// A byte array of little-endian int32 and float32, its points as the file has them (Guerrilla's metres and axes: x east, y up, z north,
/// round the eye):
///   "RFGS", version 1, parts; a part: its kind (0 the clouds overhead, 1 those along the horizon, 2 the backdrop), the height of the look
///   its clouds fade in from and are full at, its Diffuse_Color (3), its two textures' names (length, bytes; the backdrop's second empty),
///   its corners (three a triangle), then each corner: point (3), normal (3), texture place (2; 1 a texture's width)
/// </summary>
public class SkyLoader : ResourceLoader<GuerrillaMount>
{
	public const string Mesh = "skybox_clouds";

	protected override object Load()
	{
		var file = new CharacterFile( Host.ReadFile( Mesh + ".csmesh_pc" ), Host.ReadFile( Mesh + ".gsmesh_pc" ), null );
		var bytes = new List<byte>();
		void I( int value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void F( float value ) => bytes.AddRange( BitConverter.GetBytes( value ) );
		void V( Vec3 v ) { F( v.X ); F( v.Y ); F( v.Z ); }
		void S( string text )
		{
			I( text.Length );
			bytes.AddRange( Encoding.ASCII.GetBytes( text ) );
		}

		// Every submesh: the three are the parts, not levels of detail (Guerrilla's header names the first alone as its level)
		var parts = new List<(GameMaterial Material, CharacterFile.Part Part)>();
		foreach ( var submesh in file.Submeshes )
			foreach ( var part in submesh )
				if ( part.Material >= 0 && part.Material < file.Materials.Count ) parts.Add( (file.Materials[part.Material], part) );

		I( 0x53474652 );
		I( 1 );
		I( parts.Count );
		foreach ( var (material, part) in parts )
		{
			string layer01 = material.Texture( "Layer01_map" ), layer23 = material.Texture( "Layer23_map" );
			int kind = layer01 is null || layer23 is null ? 2 : layer01.Contains( "overhead", StringComparison.OrdinalIgnoreCase ) ? 0 : 1;
			I( kind );
			F( material.Constant( "Cloud_Fade_Height", Vec3.Zero ).X );
			F( material.Constant( "Cloud_Full_Height", Vec3.One ).X );
			V( material.Constant( "Diffuse_Color", Vec3.One ) );
			S( kind == 2 ? material.Texture( "Diffuse_map" ) ?? "" : layer01 );
			S( kind == 2 ? "" : layer23 );
			I( part.Triangles.Count );
			foreach ( int n in part.Triangles )
			{
				V( file.Positions[n] );
				V( file.Normals[n] );
				F( file.Uvs[n].X );
				F( file.Uvs[n].Y );
			}
		}
		return bytes.ToArray();
	}
}
