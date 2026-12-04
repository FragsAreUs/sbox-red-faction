using GeoMod.Characters;

namespace GeoMod.Guerrilla;

/// <summary>A weapon, or a thing that is part of one, as a model. Those with a skeleton have animations as characters do.</summary>
public class WeaponLoader : CharacterLoader
{
	readonly WeaponTable.Thing _thing;

	public WeaponLoader( WeaponTable.Thing thing ) : base( new Character( thing.Bending, thing.Rig, new() { thing.Set + ".xtbl" } ) ) => _thing = thing;

	bool Bends => _thing.Bending.Length > 0;

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		if ( Bends || name == TagsLoader.FileName ) return base.ResolveChild( name, out type );
		type = ResourceType.Text;
		return null;
	}

	public override string ReadTags() => Bends ? base.ReadTags() : TagsLoader.Write( Host.ReadFile( _thing.Mesh + ".csmesh_pc" ) );

	protected override object Load()
	{
		if ( Bends ) return base.Load();
		var file = new CharacterFile( Host.ReadFile( _thing.Mesh + ".csmesh_pc" ), Host.ReadFile( _thing.Mesh + ".gsmesh_pc" ), null );
		var builder = Model.Builder.WithName( Path );
		// No bones: s&box draws nothing of a model whose only bone never moves
		foreach ( var shown in file.Parts )
			foreach ( var part in file.Submeshes[shown.Submesh] )
				AddPart( builder, _thing.Mesh + ".csmesh_pc", file, part );
		return builder.Create();
	}
}
