using Editor;
using Sandbox;
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace RfgMountTest;

/// <summary>
/// For the editor only, and only until s&amp;box does it itself: its new renderer draws skinned models made in code as they are at rest
/// (Facepunch/sbox-public issue 12500), as their saved form has neither which of the model's bones each of a mesh's is nor the bones' places at rest.
/// </summary>
public static class RuntimeSkins
{
	const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

	static readonly PropertyInfo Drawn = typeof( SceneObject ).GetProperty( "RenderObject", Any );
	/// <summary>A mesh's copy with its skin: the world that drew it before it had one goes on drawing it as a rigid one.</summary>
	static readonly ConditionalWeakTable<object, object> Copies = new();
	static bool _failed;

	[EditorEvent.Frame]
	public static void Frame()
	{
		if ( _failed || Drawn is null || Game.ActiveScene is not { } scene ) return;
		try
		{
			foreach ( var renderer in scene.GetAllComponents<SkinnedModelRenderer>() )
				if ( renderer.SceneModel is { } model && model.IsValid() && model.Model is { IsProcedural: true, BoneCount: > 0 } ) Give( model );
		}
		catch ( Exception e )
		{
			_failed = true;
			Log.Warning( $"Skins of models made in code: {e.Message}" );
		}
	}

	static void Give( SceneModel model )
	{
		if ( Drawn.GetValue( model ) is not { } shown ) return;
		var meshOf = shown.GetType().GetProperty( "Mesh", Any );
		if ( meshOf?.GetValue( shown ) is not { } mesh ) return;
		if ( Copies.TryGetValue( mesh, out var copy ) )
		{
			meshOf.SetValue( shown, copy );
			return;
		}
		var type = mesh.GetType();
		var rest = type.GetProperty( "BindPose", Any );
		if ( ((Array)rest.GetValue( mesh )).Length > 0 ) return;

		if ( type.GetProperty( "Geometry", Any ).GetValue( mesh ) is not { } geometry ) return;
		var file = geometry.GetType().GetProperty( "File", Any ).GetValue( geometry );
		int bones = model.Model.BoneCount, meshes = ((ICollection)file.GetType().GetProperty( "Meshes", Any ).GetValue( file )).Count;
		file.GetType().GetField( "remapping", Any ).SetValue( file, Enumerable.Range( 0, bones ).Select( x => (short)x ).ToArray() );
		file.GetType().GetField( "remappingStarts", Any ).SetValue( file, new ushort[meshes] );

		var skin = geometry.GetType().GetMethod( "Skin", Any );
		var skins = Array.CreateInstance( type.GetNestedType( "MeshSkin", Any ), meshes );
		for ( int n = 0; n < meshes; n++ ) skins.SetValue( skin.Invoke( null, new[] { file, (object)n } ), n );

		var matrix = rest.PropertyType.GetElementType();
		var from = matrix.GetMethods( Any ).First( x => x.Name == "From" && x.GetParameters() is [var only] && only.ParameterType.Name.StartsWith( "Transform" ) );
		var places = Array.CreateInstance( matrix, bones );
		for ( int n = 0; n < bones; n++ ) places.SetValue( from.Invoke( null, new object[] { model.Model.GetBoneTransform( n ) } ), n );
		var make = type.GetConstructors( Any ).First( x => x.GetParameters() is [var first, _, _, _] && first.ParameterType.Name == "GpuMesh" );
		object Field( string name ) => type.GetField( name, Any ).GetValue( mesh );
		copy = make.Invoke( new[] { geometry, type.GetProperty( "Bounds", Any ).GetValue( mesh ), Field( "lods" ), Field( "switchDistances" ) } );
		foreach ( var one in new[] { mesh, copy } ) type.GetMethod( "SetSkinning", Any ).Invoke( one, new object[] { skins, places } );
		Copies.Add( mesh, copy );
		meshOf.SetValue( shown, copy );
		Log.Info( $"gave {model.Model.Name} its skin, {bones} bones" );
	}
}
