#nullable enable
using System.Collections;
using System.Reflection;
using System.Runtime.Loader;

// s&box's own Roslyn and code rules are loaded from its folder and used by reflection, so nothing of s&box
// is copied here and the version checked against is the installed one.
if ( args.Length < 3 ) { Console.WriteLine( "check <s&box folder> <Guerrilla folder> <project folder>" ); return 2; }
string managed = Path.Combine( args[0], "bin", "managed" ), project = args[2];

AssemblyLoadContext.Default.Resolving += ( context, name ) =>
{
	string path = Path.Combine( managed, name.Name + ".dll" );
	return File.Exists( path ) ? context.LoadFromAssemblyPath( path ) : null;
};

int problems = 0;
// The mount; the engine with the mount, as nothing of it may need a game's code; each game with its copies of both, and SandboxTest with its copy of the mount (copy-mounts.ps1)
problems += Checker.Compile( managed, "GeoMod", Path.Combine( project, "GeoMod", "Code" ) );
problems += Checker.Compile( managed, "Engine", Path.Combine( project, "Engine", "Code" ), Path.Combine( project, "GeoMod", "Code" ) );
foreach ( string name in new[] { "TestGame", "RfaTest", "SandboxTest" } ) problems += Checker.Compile( managed, name, Path.Combine( project, name, "Code" ) );

// The mount's readers on the real archives: every building, and the textures its materials name
var game = new GameFiles( args[1] );
problems += game.Failed.Count;
foreach ( string failed in game.Failed ) Console.WriteLine( $"  {failed}" );
byte[]? Get( string name ) => game.Get( name );

var kinds = new SortedDictionary<GeoMod.Guerrilla.SurfaceKind, int>(); var keys = new HashSet<string>(); var unknown = new Dictionary<uint, int>(); var missingAny = new SortedSet<string>();
long orthogonal = 0, skewed = 0;
int turnedRight = 0, sizeOnly = 0, read = 0, groups = 0, materials = 0, withTexture = 0, badTextures = 0, odd = 0;
long agree = 0, disagree = 0, pieceCount = 0, linkCount = 0, hullCount = 0, inBox = 0, noHull = 0, knownMaterial = 0, undrawn = 0;
var most = (Name: "", Pieces: 0);
var table = System.Text.Encoding.UTF8.GetString( Get( "rfg_materials.xtbl" )! );
var materialNames = System.Text.RegularExpressions.Regex.Matches( table, "<Name>(.*?)</Name>" ).Select( m => GeoMod.Formats.Bytes.Hash( m.Groups[1].Value.Trim() ) ).ToHashSet();
var missing = new SortedSet<string>();
var formats = new SortedDictionary<int, int>();
long chunkVertices = 0, chunkTriangles = 0, wholeTriangles = 0, brokenTriangles = 0;
foreach ( string name in game.Named( ".cchk_pc" ) )
{
	try
	{
		var chunk = new GeoMod.Guerrilla.ChunkFile( Get( name )!, Get( name.Replace( ".cchk_pc", ".gchk_pc" ) )! );
		read++;
		groups += chunk.Objects.Sum( o => o.Whole.Count );
		if ( chunk.Objects.All( o => o.Whole.Count == 0 ) ) { odd++; Console.WriteLine( $"  {name}: nothing to draw" ); }
		chunkVertices += chunk.Positions.Length;
		chunkTriangles += chunk.Submeshes.Sum( x => x.Parts.Sum( p => p.Triangles.Count / 3 ) );
		int Triangles( IEnumerable<int> submeshes ) => submeshes.Sum( s => chunk.Submeshes[s].Parts.Sum( p => p.Triangles.Count / 3 ) );
		wholeTriangles += Triangles( chunk.Objects.SelectMany( o => o.Whole ).Select( w => w.Submesh ) );
		brokenTriangles += Triangles( chunk.Breakables.SelectMany( b => b.Pieces ).Where( p => p.Submesh >= 0 ).Select( p => p.Submesh ) );
		foreach ( var m in chunk.Materials )
		{
			var surface = GeoMod.Guerrilla.Surface.Of( m );
			kinds[surface.Kind] = kinds.GetValueOrDefault( surface.Kind ) + 1;
			keys.Add( surface.Key );
			if ( !GeoMod.Guerrilla.Surface.IsKnown( m ) ) unknown[m.Shader] = unknown.GetValueOrDefault( m.Shader ) + 1;
			foreach ( string? used in new[] { surface.Color, surface.Normal, surface.Specular, surface.Layer1, surface.Layer2, surface.Mask } )
				if ( used != null && !game.Has( used + ".cvbm_pc" ) ) missingAny.Add( used );
			materials++;
			string? t = m.Texture( "Diffuse_Map" );
			if ( t == null ) continue;
			if ( game.Has( t + ".cvbm_pc" ) ) withTexture++; else missing.Add( t );
		}
		// Do triangles turn the way their normals face, once x right, y up, z forward are s&box's forward, left, up?
		foreach ( var part in chunk.Submeshes.SelectMany( x => x.Parts ) )
			for ( int i = 0; i + 2 < part.Triangles.Count; i += 3 )
			{
				System.Numerics.Vector3 S( int k ) { var p = chunk.Positions[part.Triangles[i + k]]; return new( p.Z, -p.X, p.Y ); }
				var n = chunk.Normals[part.Triangles[i]]; var face = System.Numerics.Vector3.Cross( S( 1 ) - S( 0 ), S( 2 ) - S( 0 ) );
				if ( System.Numerics.Vector3.Dot( face, new( n.Z, -n.X, n.Y ) ) > 0 ) agree++; else disagree++;
			}
		for ( int v = 0; v < chunk.Positions.Length; v++ )
			if ( chunk.Tangents[v].Length() > 0.5f && MathF.Abs( System.Numerics.Vector3.Dot( chunk.Tangents[v], chunk.Normals[v] ) ) < 0.2f ) orthogonal++; else skewed++;
		// The pieces: their hulls, placed as their group, lie in their box; their materials are in the table. Armageddon's collision isn't read
		var shapes = chunk.IsArmageddon ? new() : GeoMod.Guerrilla.CollisionShapes.Read( Get( name )! );
		foreach ( var b in chunk.Breakables )
		{
			pieceCount += b.Pieces.Count; linkCount += b.Links.Count;
			if ( b.Pieces.Count > most.Pieces ) most = (name, b.Pieces.Count);
			foreach ( var g in b.Groups )
				for ( int k = g.First; k < g.First + g.Count; k++ )
				{
					var p = b.Pieces[k];
					if ( p.Submesh < 0 ) undrawn++;
					if ( materialNames.Contains( p.Material ) ) knownMaterial++;
					if ( p.Shape >= shapes.Count || shapes[p.Shape].Count == 0 ) { noHull++; continue; }
					hullCount += shapes[p.Shape].Count;
					var at = shapes[p.Shape].SelectMany( h => h ).Select( v => g.Whole.Turn( v ) + p.Position ).ToList();
					const float slack = 0.15f;
					if ( at.All( v => v.X > p.BoxMin.X - slack && v.Y > p.BoxMin.Y - slack && v.Z > p.BoxMin.Z - slack && v.X < p.BoxMax.X + slack && v.Y < p.BoxMax.Y + slack && v.Z < p.BoxMax.Z + slack ) ) inBox++;
				}
		}
		if ( name.Contains( "0204office_councilor_a" ) && args.Contains( "materials" ) )
			for ( int k = 0; k < chunk.Materials.Count; k++ )
			{
				var m = chunk.Materials[k];
				int tris = chunk.Objects[0].Whole.Sum( w => chunk.Submeshes[w.Submesh].Parts.Where( q => q.Material == k ).Sum( q => q.Triangles.Count / 3 ) );
				string Slot( uint h ) => new[] { "Diffuse_Map", "Normal_Map", "Specular_Map", "Environment_Map", "Decal_Map_1", "Decal_Map_2", "Glow_Map", "Diffuse_Map2", "Blend_Map", "Reflection_Map" }.FirstOrDefault( n => GeoMod.Formats.Bytes.Hash( n ) == h ) ?? h.ToString( "X8" );
				string Constants() => string.Join( ", ", m.Constants.Select( c => $"{(new[] { "Diffuse_Color", "Diffuse_Map_TilingU", "Diffuse_Map_TilingV", "Specular_Color", "Specular_Power", "Specular_Alpha", "Environment_Map_Opacity", "Self_Illumination", "Glow_Color", "Normal_Map_Height" }.FirstOrDefault( n => GeoMod.Formats.Bytes.Hash( n ) == c.Key ) ?? c.Key.ToString( "X8" ))}={c.Value:F2}" ) );
				Console.WriteLine( $"  {k} tris {tris} flags {m.Flags} shader {m.Shader:X8}: {string.Join( ", ", m.Textures.Select( t => { var f = Get( t.Value + ".cvbm_pc" ) is { } texture ? GeoMod.Formats.TextureFile.Read( texture )[0] : default; return $"{Slot( t.Key )}={t.Value} ({f.Width}x{f.Height} f{f.Format} l{f.Levels})"; } ) )} | {Constants()}" );
			}
		if ( name.Contains( "pillbox" ) )
		{
			Console.WriteLine( $"  {name}: {chunk.Submeshes.Count} submeshes, {chunk.Positions.Length} vertices, {chunk.Materials.Count} materials" );
			foreach ( var o in chunk.Objects ) Console.WriteLine( $"    object {o.Uid} {o.Name}: breakable {o.Breakable}, {o.Whole.Count} groups" );
			foreach ( var m in chunk.Materials ) Console.WriteLine( $"    material flags {m.Flags}: {string.Join( ", ", m.Textures.Values )}; tiling {m.Constant( "Diffuse_Map_TilingU", default ).X} tint {m.Constant( "Diffuse_Color", default )}" );
			foreach ( int mat in chunk.Submeshes.SelectMany( x => x.Parts ).Select( x => x.Material ).Distinct().Order() )
			{
				var tris = chunk.Submeshes.SelectMany( x => x.Parts ).Where( x => x.Material == mat ).SelectMany( x => x.Triangles.Chunk( 3 ) ).ToList();
				// Repeats of the texture a metre: how much the UVs change against how far apart the corners are
				var rate = tris.Select( t => (chunk.Uvs[t[1]] - chunk.Uvs[t[0]]).Length() / Math.Max( 0.001f, (chunk.Positions[t[1]] - chunk.Positions[t[0]]).Length() ) ).Order().ToList();
				Console.WriteLine( $"    material {mat} {chunk.Materials[mat].Texture( "Diffuse_Map" )}: {tris.Count} triangles, repeats a metre {rate[rate.Count / 2]:F2}, uv {tris.Min( t => chunk.Uvs[t[0]].X ):F1}..{tris.Max( t => chunk.Uvs[t[0]].X ):F1}" );
			}
			var points = chunk.Objects[0].Whole.SelectMany( w => chunk.Submeshes[w.Submesh].Parts.SelectMany( q => q.Triangles ).Distinct().Select( v => w.Turn( chunk.Positions[v] ) + w.Position ) ).ToList();
			Console.WriteLine( $"    size {points.Max( q => q.X ) - points.Min( q => q.X ):F1} x {points.Max( q => q.Y ) - points.Min( q => q.Y ):F1} x {points.Max( q => q.Z ) - points.Min( q => q.Z ):F1} m" );
		}
	}
	catch ( Exception e ) { problems++; Console.WriteLine( $"  {name}: {e.Message}" ); }
}
Console.WriteLine( $"{read} buildings read, {groups} groups, {odd} with nothing to draw" );
if ( !game.Has( "foley.aud_pc" ) ) Console.WriteLine( $"  their {chunkVertices} vertices, {chunkTriangles} triangles; whole objects {wholeTriangles} triangles, their pieces {brokenTriangles}" );
Console.WriteLine( $"{materials} materials, {withTexture} with their colour texture found; not found: {missing.Count} ({string.Join( ", ", missing.Take( 12 ) )})" );
Console.WriteLine( $"{pieceCount} pieces, {linkCount} links, {hullCount} hulls; hulls in their piece's box {inBox}, without {noHull}; material known {knownMaterial}, not drawn {undrawn}; most {most}" );
Console.WriteLine( $"surfaces: {string.Join( ", ", kinds.Select( k => $"{k.Key} {k.Value}" ) )}; {keys.Count} different; shaders without a rule: {string.Join( ", ", unknown.Select( u => $"{u.Key:X8} x{u.Value}" ) )}; textures not found: {string.Join( ", ", missingAny.Take( 12 ) )}" );
Console.WriteLine( $"tangents across their normals: {orthogonal}, not: {skewed}" );
Console.WriteLine( $"triangles facing their normals as stored: {agree}, the other way: {disagree}" );

int bigs = 0;
foreach ( string name in game.Named( ".cvbm_pc" ) )
{
	try
	{
		foreach ( var t in GeoMod.Formats.TextureFile.Read( Get( name )! ).Take( 1 ) )
		{
			formats[t.Format] = formats.GetValueOrDefault( t.Format ) + 1;
			int size = GeoMod.Formats.TextureFile.SizeOf( t.Format, t.Width, t.Height, t.Levels );
			string pixelsName = name.Replace( ".cvbm_pc", ".gvbm_pc" );
			// Unpacking a big container takes a second, so only every 16th texture of those is unpacked
			if ( game.Has( pixelsName ) && game.At( pixelsName ).Archive.IsBig && bigs++ % 16 != 0 )
			{
				if ( size < 0 || t.At + size > game.At( pixelsName ).File.Size ) badTextures++; else sizeOnly++;
				continue;
			}
			byte[]? pixels = Get( pixelsName );
			// The turned pixels end with the whole largest level, and start with the last one
			if ( size > 0 && pixels != null && t.At + size <= pixels.Length )
			{
				var turned = GeoMod.Formats.TextureFile.SmallestFirst( pixels.AsSpan( t.At, size ).ToArray(), t, t.Levels );
				int first = GeoMod.Formats.TextureFile.SizeOf( t.Format, t.Width, t.Height, 1 ), last = GeoMod.Formats.TextureFile.SizeOf( t.Format, Math.Max( 1, t.Width >> (t.Levels - 1) ), Math.Max( 1, t.Height >> (t.Levels - 1) ), 1 );
				if ( !turned.AsSpan( size - first ).SequenceEqual( pixels.AsSpan( t.At, first ) ) || !turned.AsSpan( 0, last ).SequenceEqual( pixels.AsSpan( t.At + size - last, last ) ) ) { problems++; Console.WriteLine( $"  {name}: levels turned wrongly" ); }
				else turnedRight++;
			}
			if ( size < 0 || pixels == null || t.At + size > pixels.Length ) { badTextures++; if ( badTextures < 6 ) Console.WriteLine( $"  {name}: {t}, {size} bytes of {pixels?.Length}" ); }
		}
	}
	catch ( Exception e ) { badTextures++; if ( badTextures < 6 ) Console.WriteLine( $"  {name}: {e.Message}" ); }
}
Console.WriteLine( $"textures by format: {string.Join( ", ", formats.Select( x => $"{x.Key}: {x.Value}" ) )}; unreadable: {badTextures}; levels turned right: {turnedRight}; only their size looked at: {sizeOnly}" );
Kinds.Read( game );
Console.WriteLine( problems == 0 ? "OK" : $"{problems} problems" );
return problems == 0 ? 0 : 1;

static class Checker
{
	/// <summary>Compiles the code in some folders as one project, and runs s&box's code rules over it.</summary>
	public static int Compile( string managed, string name, params string[] folders )
	{
		// Two dynamic assemblies from s&box's folder: Roslyn and the code rules
		Assembly roslyn = Assembly.LoadFrom( Path.Combine( managed, "Microsoft.CodeAnalysis.dll" ) );
		Assembly csharp = Assembly.LoadFrom( Path.Combine( managed, "Microsoft.CodeAnalysis.CSharp.dll" ) );
		Assembly compiling = Assembly.LoadFrom( Path.Combine( managed, "Sandbox.Compiling.dll" ) );

		Type treeType = csharp.GetType( "Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree" )!;
		Type syntaxTree = roslyn.GetType( "Microsoft.CodeAnalysis.SyntaxTree" )!;
		Type reference = roslyn.GetType( "Microsoft.CodeAnalysis.MetadataReference" )!;
		Type compilation = csharp.GetType( "Microsoft.CodeAnalysis.CSharp.CSharpCompilation" )!;
		Type options = csharp.GetType( "Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions" )!;

		MethodInfo parse = treeType.GetMethods().First( m => m.Name == "ParseText" && m.GetParameters()[0].ParameterType == typeof( string ) && m.GetParameters().Length >= 4 );
		object Default( ParameterInfo p ) => p.HasDefaultValue ? p.DefaultValue! : p.ParameterType.IsValueType ? Activator.CreateInstance( p.ParameterType )! : null!;

		// s&box's compiler adds this using to every project itself
		string globals = Path.Combine( Path.GetTempPath(), "sbox-rfg-globals.cs" );
		File.WriteAllText( globals, "global using static Sandbox.Internal.GlobalGameNamespace;" );
		var files = folders.SelectMany( x => Directory.GetFiles( x, "*.cs", SearchOption.AllDirectories ) ).Append( globals ).ToArray();
		Array trees = Array.CreateInstance( syntaxTree, files.Length );
		for ( int i = 0; i < files.Length; i++ )
			trees.SetValue( parse.Invoke( null, parse.GetParameters().Select( p => p.Name switch { "text" => File.ReadAllText( files[i] ), "path" => files[i], _ => p.ParameterType.IsValueType ? Activator.CreateInstance( p.ParameterType ) : null } ).ToArray() ), i );

		MethodInfo fromFile = reference.GetMethods().First( m => m.Name == "CreateFromFile" );
		var paths = ((string)AppContext.GetData( "TRUSTED_PLATFORM_ASSEMBLIES" )!).Split( Path.PathSeparator )
			.Where( p => !Path.GetFileName( p ).StartsWith( "check", StringComparison.OrdinalIgnoreCase ) )
			.Concat( new[] { "Sandbox.Engine", "Sandbox.Mounting", "Sandbox.Filesystem", "Sandbox.System", "Sandbox.Reflection", "Sandbox.Event", "Sandbox.Bind" }
				.Select( n => Path.Combine( managed, n + ".dll" ) ).Where( File.Exists ) ).ToList();
		Array references = Array.CreateInstance( reference, paths.Count );
		for ( int i = 0; i < paths.Count; i++ )
			references.SetValue( fromFile.Invoke( null, fromFile.GetParameters().Select( ( p, n ) => n == 0 ? paths[i] : Default( p ) ).ToArray() ), i );

		Type kind = roslyn.GetType( "Microsoft.CodeAnalysis.OutputKind" )!;
		ConstructorInfo make = options.GetConstructors().OrderByDescending( c => c.GetParameters().Length ).First();
		object settings = make.Invoke( make.GetParameters().Select( p => p.Name == "outputKind" ? Enum.Parse( kind, "DynamicallyLinkedLibrary" ) : Default( p ) ).ToArray() );
		MethodInfo create = compilation.GetMethod( "Create" )!;
		object compiled = create.Invoke( null, ["package.local." + name, trees, references, settings] )!;

		int problems = 0;
		MethodInfo diagnostics = compilation.GetMethods().First( m => m.Name == "GetDiagnostics" && m.GetParameters().Length == 1 );
		foreach ( object d in (IEnumerable)diagnostics.Invoke( compiled, [CancellationToken.None] )! )
			if ( d.GetType().GetProperty( "Severity" )!.GetValue( d )!.ToString() == "Error" ) { problems++; Console.WriteLine( $"{name}: {d}" ); }
		Console.WriteLine( $"{name}: {files.Length - 1} files, {problems} compile errors" );

		// s&box's generator, run before the rules as its compiler does (Compiler.RunGenerators): it sends some calls to safe versions,
		// such as new DeflateStream to SafeDeflateStream and OfType to SafeOfType, and denies the raw ones
		Assembly generator = Assembly.LoadFrom( Path.Combine( managed, "Sandbox.Generator.dll" ) );
		Type processorType = generator.GetType( "Sandbox.Generator.Processor" )!;
		object processor = Activator.CreateInstance( processorType )!;
		processorType.GetProperty( "AddonName" )!.SetValue( processor, "package.local." + name );
		processorType.GetProperty( "EnableCorelibPolyfills" )!.SetValue( processor, true );
		// It names each member's file relative to the project, as s&box's compiler maps them
		var fileMap = (IDictionary)processorType.GetProperty( "AddonFileMap" )!.GetValue( processor )!;
		foreach ( string folder in folders )
			foreach ( string file in Directory.GetFiles( folder, "*.cs", SearchOption.AllDirectories ) )
				fileMap[file] = Path.GetRelativePath( Path.GetDirectoryName( folder )!, file ).Replace( '\\', '/' );
		fileMap[globals] = "globals.cs";
		MethodInfo run = processorType.GetMethods().First( m => m.Name == "Run" && m.GetParameters()[0].ParameterType == compilation );
		run.Invoke( processor, run.GetParameters().Select( ( p, i ) => i == 0 ? compiled : Default( p ) ).ToArray() );
		if ( processorType.GetProperty( "Exception" )!.GetValue( processor ) is Exception failed ) { problems++; Console.WriteLine( $"{name}: generator: {failed}" ); }
		foreach ( object d in (IEnumerable)processorType.GetField( "Diagnostics" )!.GetValue( processor )! )
			if ( d.GetType().GetProperty( "Severity" )!.GetValue( d )!.ToString() == "Error" ) { problems++; Console.WriteLine( $"{name}: generator: {d}" ); }
		compiled = processorType.GetProperty( "Compilation" )!.GetValue( processor )!;
		var generated = ((IEnumerable)compilation.GetProperties().First( p => p.Name == "SyntaxTrees" ).GetValue( compiled )!).Cast<object>().ToList();

		// s&box's code rules, over each file the generator left
		Type? walkerType = compiling.GetTypes().FirstOrDefault( t => t.Name == "AccessWalker" );
		if ( walkerType is null ) { Console.WriteLine( $"{name}: this s&box has no AccessWalker; rules NOT checked" ); return problems + 1; }
		ConstructorInfo walkerMake = walkerType.GetConstructors( BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic ).First();
		MethodInfo model = compilation.GetMethods().First( m => m.Name == "GetSemanticModel" && m.ReturnType.Name == "SemanticModel" );
		int broken = 0;
		foreach ( object tree in generated )
		{
			object semantic = model.Invoke( compiled, model.GetParameters().Select( ( p, i ) => i == 0 ? tree : Default( p ) ).ToArray() )!;
			object walker = walkerMake.Invoke( walkerMake.GetParameters().Select( ( p, i ) => i == 0 ? semantic : p.HasDefaultValue ? p.DefaultValue : p.ParameterType.IsValueType ? Activator.CreateInstance( p.ParameterType ) : null ).ToArray() );
			object root = tree.GetType().GetMethods().First( m => m.Name == "GetRoot" && m.GetParameters().Length == 1 ).Invoke( tree, [CancellationToken.None] )!;
			walkerType.GetMethods().First( m => m.Name == "Visit" && m.GetParameters().Length == 1 ).Invoke( walker, [root] );
			var found = (IEnumerable)(walkerType.GetProperty( "Diagnostics" )?.GetValue( walker ) ?? walkerType.GetField( "Diagnostics", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic )!.GetValue( walker ))!;
			foreach ( object d in found ) { broken++; Console.WriteLine( $"{name}: RULE {d}" ); }
		}
		Console.WriteLine( $"{name}: {broken} broken code rules" );
		return problems + broken;
	}
}
