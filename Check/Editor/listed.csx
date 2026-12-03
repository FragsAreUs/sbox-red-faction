var all = Editor.AssetSystem.All.Where( x => x.Path != null && x.Path.StartsWith( "mount://" ) ).ToList();
var by = all.GroupBy( x => string.Join( "/", x.Path.Split( '/' ).Take( 4 ) ) + " " + ( x.AssetType?.FriendlyName ?? "?" ) ).OrderByDescending( g => g.Count() ).Take( 12 ).Select( g => $"{g.Key}: {g.Count()}" ).ToArray();
var m = Sandbox.Mounting.Directory.Get( "rfg" ); var f = m.RootFolder;
return new { listed = all.Count, by, rfgFolders = f.Folders.Select( x => $"{x.Name} {x.Files.Count}" ).ToArray(), rfaFolders = Sandbox.Mounting.Directory.Get( "rfa" ).RootFolder.Folders.Select( x => $"{x.Name} {x.Files.Count}" ).ToArray(), thumb = all.FirstOrDefault( x => x.Path.Contains( "edfpillbox" ) )?.Path };
