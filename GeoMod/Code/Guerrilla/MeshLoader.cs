using GeoMod.Characters;

namespace GeoMod.Guerrilla;

/// <summary>
/// A mesh file as a model: one that doesn't bend (.csmesh_pc), or one that does (.ccmesh_pc), on its skeleton if one is known, else as it is at rest.
/// Those with a skeleton have animations as characters do.
/// </summary>
public class MeshLoader : CharacterLoader
{
	readonly string _file;
	readonly bool _bends;

	/// <param name="mesh">The file without its ending.</param>
	/// <param name="rig">Its skeleton; null or empty: none.</param>
	/// <param name="set">Its animations, if it has any.</param>
	/// <param name="rigid">Whether it is a .csmesh_pc.</param>
	public MeshLoader( string mesh, string rig, string set, bool rigid ) : base( new Character( mesh, rig ?? "", string.IsNullOrEmpty( set ) ? new() : new() { set + ".xtbl" } ) )
	{
		_file = mesh + (rigid ? ".csmesh_pc" : ".ccmesh_pc");
		_bends = !rigid && !string.IsNullOrEmpty( rig );
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		if ( _bends || name == TagsLoader.FileName ) return base.ResolveChild( name, out type );
		type = ResourceType.Text;
		return null;
	}

	public override string ReadTags() => _bends ? base.ReadTags() : _file.EndsWith( ".csmesh_pc" ) ? TagsLoader.Write( Host.ReadFile( _file ) ) : "";

	protected override object Load()
	{
		if ( _bends ) return base.Load();
		var file = new CharacterFile( Host.ReadFile( _file ), Host.ReadFile( _file.Replace( "mesh_pc", "" ).Replace( ".c", ".g" ) + "mesh_pc" ), null );
		var builder = Model.Builder.WithName( Path );
		// No bones: s&box draws nothing of a model whose only bone never moves; and no bones in its vertices, which the editor's thumbnails draw nothing of
		foreach ( var shown in file.Parts )
			foreach ( var part in file.Submeshes[shown.Submesh] )
				AddPart( builder, _file, file, part, bare: true );
		return builder.Create();
	}
}

/// <summary>A weapon, or a thing that is part of one, or any other of items_3d.xtbl's things.</summary>
public class WeaponLoader : MeshLoader
{
	public WeaponLoader( WeaponTable.Thing thing ) : base( thing.Bending.Length > 0 ? thing.Bending : thing.Mesh, thing.Rig, thing.Set, thing.Bending.Length == 0 ) { }
}
