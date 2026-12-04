using System.Threading.Tasks;
using GeoMod.Guerrilla;

namespace RfgMountTest;

/// <summary>A building's pieces' meshes (the mount's object_uid.meshes), to draw many pieces as one.</summary>
public sealed class PieceMeshes
{
	/// <summary>One of a piece's meshes, round the piece's centre as its model is.</summary>
	public readonly record struct Part( SurfaceVertex[] Vertices, int[] Indices );

	/// <summary>Each piece's meshes, in its model's order: mesh k is drawn with the model's material k. Empty if it isn't drawn.</summary>
	public List<Part>[] Pieces { get; }

	public static async Task<PieceMeshes> Load( string path )
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		var loader = mount?.GetByPath( path );
		return loader is null ? null : (await loader.GetOrCreate()) is byte[] bytes ? new PieceMeshes( bytes ) : null;
	}

	public PieceMeshes( byte[] bytes )
	{
		int at = 0;
		int I()
		{
			int value = BitConverter.ToInt32( bytes, at );
			at += 4;
			return value;
		}
		if ( I() != 0x4D474652 || I() != 1 ) throw new Exception( "not a version 1 meshes file" );
		Pieces = new List<Part>[I()];
		for ( int n = 0; n < Pieces.Length; n++ )
		{
			var parts = Pieces[n] = new();
			for ( int meshes = I(); meshes > 0; meshes-- )
			{
				int vertexCount = I(), indexCount = I();
				var floats = new float[vertexCount * 16];
				Buffer.BlockCopy( bytes, at, floats, 0, floats.Length * 4 );
				at += floats.Length * 4;
				var vertices = new SurfaceVertex[vertexCount];
				for ( int v = 0, f = 0; v < vertexCount; v++, f += 16 )
					vertices[v] = new SurfaceVertex
					{
						Position = new Vector3( floats[f], floats[f + 1], floats[f + 2] ),
						Normal = new Vector3( floats[f + 3], floats[f + 4], floats[f + 5] ),
						Tangent = new Vector4( floats[f + 6], floats[f + 7], floats[f + 8], floats[f + 9] ),
						Uv0 = new Vector2( floats[f + 10], floats[f + 11] ),
						Uv1 = new Vector2( floats[f + 12], floats[f + 13] ),
						Uv2 = new Vector2( floats[f + 14], floats[f + 15] ),
					};
				var indices = new int[indexCount];
				Buffer.BlockCopy( bytes, at, indices, 0, indexCount * 4 );
				at += indexCount * 4;
				parts.Add( new Part( vertices, indices ) );
			}
		}
	}
}
