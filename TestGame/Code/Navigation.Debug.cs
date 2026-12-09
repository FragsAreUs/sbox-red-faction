using Vec3 = System.Numerics.Vector3;

namespace RfgMountTest;

/// <summary>Seeing the navigation, and sending people about with it.</summary>
public sealed partial class Navigation
{
	/// <summary>
	/// "rfg_nav_debug 1" draws the people's mesh within 40 m of the camera (green on, red switched off, yellow made impassable), the navpoints and
	/// their links (blue, magenta a transition; a link switched off red, blocked orange), the detour hulls (white), and each person's path (cyan); 2 also
	/// logs each hull a walker found no way round, and what searching again with its cells impassable gave.
	/// </summary>
	[ConVar( "rfg_nav_debug" )]
	public static int Shown { get; set; }

	void Draw()
	{
		if ( Shown <= 0 || !Scene.Camera.IsValid() ) return;
		var overlay = Scene.DebugOverlay;
		var eye = FromWorld( Scene.Camera.WorldPosition );
		const float Within = 40;
		var lift = Vector3.Up * 0.05f * M;
		var on = new List<Vector3>();
		var off = new List<Vector3>();
		var shut = new List<Vector3>();
		foreach ( int cell in CellsIn( eye - new Vec3( Within, 60, Within ), eye + new Vec3( Within, 60, Within ) ) )
		{
			var list = _impassable.Contains( cell ) ? shut : (CellOf( cell ).Flags & 0x08) != 0 ? off : on;
			for ( int e = 0; e < 3; e++ )
			{
				list.Add( World( Corner( cell, e ) ) + lift );
				list.Add( World( Corner( cell, (e + 1) % 3 ) ) + lift );
			}
		}
		void Lines( List<Vector3> points, Color colour )
		{
			for ( int k = 0; k + 1 < points.Count; k += 2 ) overlay.Line( points[k], points[k + 1], colour, 0, default, false );
		}
		Lines( off, Color.Red.WithAlpha( 0.5f ) );
		Lines( on, Color.Green.WithAlpha( 0.6f ) );
		Lines( shut, Color.Yellow );
		foreach ( var point in _points.Values )
		{
			if ( point.Deleted || Vec3.DistanceSquared( point.Pos, eye ) > Within * Within * 4 ) continue;
			var at = World( point.Pos );
			overlay.Sphere( new Sphere( at, MathF.Max( 0.1f, point.Radius ) * M ), point.Off != 0 ? Color.Orange : point.Transition ? Color.Magenta : Color.Cyan.Darken( 0.3f ), 0, default, false );
			for ( int k = 0; k < point.Links.Count; k++ )
			{
				var link = point.Links[k];
				if ( link.Handle < point.Handle ) continue;
				var colour = (point.LinkOff[k] & 4) != 0 ? Color.Orange : point.LinkOff[k] != 0 ? Color.Red : Color.Blue;
				overlay.Line( at, World( link.Pos ), colour, 0, default, false );
			}
		}
		foreach ( var compound in _compounds )
		{
			float y = compound.Bottom + 0.1f;
			for ( int k = 0; k < compound.Corners.Length; k++ )
			{
				var a = compound.Corners[k];
				var b = compound.Corners[(k + 1) % compound.Corners.Length];
				overlay.Line( World( new Vec3( a.X, y, a.Y ) ), World( new Vec3( b.X, y, b.Y ) ), Color.White, 0, default, false );
			}
		}
		foreach ( var person in Scene.GetAllComponents<Person>() )
		{
			if ( person.Path is not { Count: > 0 } path ) continue;
			var last = person.WorldPosition + Vector3.Up * 0.2f * M;
			foreach ( var node in path )
			{
				var at = World( node.Pos ) + Vector3.Up * 0.2f * M;
				overlay.Line( last, at, Color.Cyan, 0, default, false );
				last = at;
			}
		}
	}

	/// <summary>
	/// "rfg_nav_goto [people] [run]" sends the people nearest where the camera looks (5 if not said, within 60 m) to that place, walking, or running
	/// with run 1.
	/// </summary>
	[ConCmd( "rfg_nav_goto" )]
	public static void GoTo( int people = 5, int run = 0 )
	{
		var scene = Game.ActiveScene;
		if ( !Game.IsPlaying || !scene.IsValid() || !scene.Camera.IsValid() ) return;
		var from = scene.Camera.WorldPosition;
		var hit = scene.Trace.Ray( from + scene.Camera.WorldRotation.Forward * 3 * M, from + scene.Camera.WorldRotation.Forward * 500 * M ).WithoutTags( BodyRagdoll.Tag ).Run();
		if ( !hit.Hit ) return;
		var sent = scene.GetAllComponents<Person>().Where( x => x.Thing is { Dead: false } && x.WorldPosition.Distance( hit.HitPosition ) < 60 * M )
			.OrderBy( x => x.WorldPosition.Distance( hit.HitPosition ) ).Take( people ).ToList();
		foreach ( var person in sent ) person.GoTo( hit.HitPosition, run != 0 );
		Log.Info( $"rfg_nav_goto: {sent.Count} sent to {FromWorld( hit.HitPosition )}" );
	}

	/// <summary>"rfg_nav_stop": everyone stops where they are.</summary>
	[ConCmd( "rfg_nav_stop" )]
	public static void StopAll()
	{
		foreach ( var person in Game.ActiveScene?.GetAllComponents<Person>() ?? Enumerable.Empty<Person>() ) person.Stop();
	}

	/// <summary>"rfg_nav_info": what is in, and each person going somewhere.</summary>
	[ConCmd( "rfg_nav_info" )]
	public static void Info()
	{
		if ( Game.ActiveScene?.GetSystem<Navigation>() is not { } nav ) return;
		Log.Info( $"navigation: {nav._zones.Count} zones, {nav._zones.Values.Sum( x => x.Cells.Length )} cells, {nav._points.Count} navpoints ({nav._points.Values.Count( x => x.Deleted )} gone, {nav._points.Values.Count( x => x.LinkOff.Any( b => b != 0 ) )} with a link off), {nav._compounds.Count} hulls" );
		foreach ( var person in nav.Scene.GetAllComponents<Person>().Where( x => x.Going ) )
			Log.Info( $"  {person.Character}: {person.Path?.Count ?? 0} points left, last {person.LastResult}, {(person.IsStuck ? "stuck" : "")} {person.Why}" );
	}
}
