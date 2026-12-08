using GeoMod.Formats;

namespace RedFaction;

/// <summary>
/// How far Guerrilla draws its world. Its camera's far clip is 475 m (near 0.1 m, set once by camera_system_init RM 0x6E0C91 and given the
/// camera each frame by game_render_setup_frame RM 0x7CFC12; only the debug word lod_level changes it, to 101 to 1000 m), so buildings, props
/// and rocks aren't drawn past 475 m along the view. Its landmarks (<see cref="_landmarks"/>) are drawn after, with the near plane at the far
/// clip less 20 m and the far plane at LANDMARK_FAR_CLIP, 8192 m (rl_terrain_renderer::render_landmarks_internal RM 0x533F99): from 455 m on,
/// for loaded zones as well, so the distance is the landmarks'. Ours drew every thing of the loaded zones at any distance, and a loaded zone's
/// landmark not at all.
/// <para>
/// Guerrilla's objects also have a distance to stop drawing at (rl_scene_entity +0x44): rfg_mover::create_deferred_ri (RM 0x73CA06) and
/// general_mover::create_deferred_ri (RM 0xAA22DC) give it lod_off_distance of the LOD_Properties (lod_properties.xtbl: 25 to 200 m, Default 0)
/// that the object's gameplay_props row names (gameplay_properties.xtbl, gpm_parse_gameplay_property RM 0xA7AD37; a row without one has Default).
/// rl_visibility_manager::perform_visibility_pass (RM 0x5615C0) hides an object whose distance is 1 or more once it is farther than that past
/// the near plane along the view (plane 5 of the view frustum, rl_view_frustum::init RM 0x4E6639), but only while Rl_lod_off_enabled is set,
/// and not while the player looks through a scope (game_render_setup_frame RM 0x7CFE48). Re-Mars-tered never sets Rl_lod_off_enabled (zero,
/// read once, written nowhere), so it draws them all: that is <see cref="LodOff"/>, off unless asked for. Whether the Steam Edition of 2009 set
/// it wasn't read (its code is packed).
/// </para>
/// </summary>
public sealed partial class WorldStreamer
{
	/// <summary>
	/// How far along the view zone things are drawn, in metres: Guerrilla's far clip. A thing is hidden once all of its box is farther; a loaded
	/// zone's landmark is then drawn from 20 m nearer on, as Guerrilla's. 0 draws them all, as ours did. Guerrilla's only.
	/// </summary>
	[ConVar( "rfg_far_clip", ConVarFlags.Saved, Min = 0, Max = 5000 )]
	public static float FarClip { get; set; } = 475;

	/// <summary>Whether zone things stop drawing at their lod_off_distance, which Re-Mars-tered leaves off. Ours, as an option.</summary>
	[ConVar( "rfg_lod_off", ConVarFlags.Saved )]
	public static bool LodOff { get; set; }

	/// <summary>Guerrilla's near clip, in metres: lod_off_distance counts from it.</summary>
	const float NearClip = 0.1f;

	/// <summary>How much nearer than the far clip the landmarks start, in metres.</summary>
	const float LandmarksBefore = 20;

	/// <summary>Whether things past the far clip are hidden and landmarks drawn in their place.</summary>
	static bool FarClips => FarClip > 0 && !Edition.IsArmageddon;

	/// <summary>The things hidden here, so only those are shown again.</summary>
	readonly HashSet<SceneObject> _clipped = new();
	float _clippedTidied;

	/// <summary>A quarter of the things is looked at each frame (reading a box costs): which. Ours.</summary>
	int _clipTurn;

	/// <summary>lod_off_distance by gameplay_props, once read; null until then.</summary>
	Dictionary<string, float> _lodOffs;
	bool _lodOffsAsked;

	/// <summary>Hides the zones' things past the far clip, or past their own distance (<see cref="LodOff"/>), and shows them again nearer.</summary>
	void ClipFar()
	{
		bool lodOff = LodOff && !Edition.IsArmageddon;
		var camera = Scene.Camera;
		if ( !FarClips && !lodOff || !camera.IsValid() )
		{
			foreach ( var drawn in _clipped )
				if ( drawn.IsValid() ) drawn.RenderingEnabled = true;
			_clipped.Clear();
			return;
		}
		if ( lodOff && !_lodOffsAsked )
		{
			_lodOffsAsked = true;
			_ = ReadLodOffs();
		}
		var eye = camera.WorldPosition;
		var forward = camera.WorldRotation.Forward;
		var across = new Vector3( MathF.Abs( forward.x ), MathF.Abs( forward.y ), MathF.Abs( forward.z ) );
		float far = FarClips ? FarClip * 39.37f : float.MaxValue;
		int turn = _clipTurn++ & 3;
		foreach ( var zone in _zones.Values )
		{
			if ( !zone.Ready ) continue;
			var lods = lodOff ? LodOffsOf( zone ) : null;
			foreach ( var (index, drawn) in zone.Drawn )
			{
				if ( (index & 3) != turn || !drawn.IsValid() ) continue;
				// A loose prop moving is drawn as itself, its whole hidden: that stays as it is
				if ( zone.Loose.ContainsKey( index ) )
				{
					_clipped.Remove( drawn );
					continue;
				}
				// The nearest of its box along the view
				var box = drawn.Bounds;
				var half = box.Size * 0.5f;
				bool hide = Vector3.Dot( box.Center - eye, forward ) - Vector3.Dot( half, across ) > far;
				if ( !hide && lods is not null && lods[index] >= 1 )
					hide = Vector3.Dot( drawn.Position - eye, forward ) / 39.37f - NearClip > lods[index];
				if ( hide )
				{
					if ( drawn.RenderingEnabled && _clipped.Add( drawn ) ) drawn.RenderingEnabled = false;
				}
				else if ( _clipped.Remove( drawn ) ) drawn.RenderingEnabled = true;
			}
		}
		// What was deleted meanwhile (its zone unloaded, it broke)
		if ( _clipped.Count > 0 && Time.Now - _clippedTidied > 5 )
		{
			_clippedTidied = Time.Now;
			_clipped.RemoveWhere( x => !x.IsValid() );
		}
	}

	/// <summary>Whether a zone's landmark is drawn, and from how far: Guerrilla's from 20 m short of the far clip, loaded or not, cut there by its shader.</summary>
	/// <param name="loaded">Whether its zone is loaded.</param>
	bool LandmarkShown( SceneObject landmark, bool loaded, Vector3 at )
	{
		if ( !FarClips || !Scene.Camera.IsValid() )
		{
			landmark.Attributes.Set( "RfgNearClip", 0f );
			return !loaded && FarFrom( landmark.Bounds, at, LandmarksFrom );
		}
		float from = FarClip - LandmarksBefore;
		landmark.Attributes.Set( "RfgNearClip", from );
		// Drawn if any of it is past where it starts along the view
		var camera = Scene.Camera;
		var forward = camera.WorldRotation.Forward;
		var box = landmark.Bounds;
		var half = box.Size * 0.5f;
		var across = new Vector3( MathF.Abs( forward.x ), MathF.Abs( forward.y ), MathF.Abs( forward.z ) );
		return Vector3.Dot( box.Center - camera.WorldPosition, forward ) + Vector3.Dot( half, across ) > from * 39.37f;
	}

	/// <summary>Each of a zone's things' lod_off_distance; null while the tables are being read.</summary>
	float[] LodOffsOf( Zone zone )
	{
		if ( zone.LodOffs is not null || _lodOffs is null ) return zone.LodOffs;
		var lods = new float[zone.Data.Things.Count];
		for ( int n = 0; n < lods.Length; n++ )
			if ( zone.Uses.TryGetValue( zone.Data.Things[n].Handle, out var use ) && use is not null ) lods[n] = _lodOffs.GetValueOrDefault( use.ToLowerInvariant() );
		return zone.LodOffs = lods;
	}

	/// <summary>lod_off_distance by gameplay_props: the LOD_Properties each row names, Default for one that names none (gpm_parse_gameplay_property).</summary>
	async Task ReadLodOffs()
	{
		var mount = await Sandbox.Mounting.Directory.Mount( Edition.Ident );
		async Task<string> Text( string table ) =>
			mount?.GetByPath( $"mount://{Edition.Ident}/tables/{table}" ) is { } loader && await loader.GetOrCreate() is string text ? text : null;
		var distances = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
		foreach ( var row in Table.Elements( Table.Rows( await Text( "lod_properties.xtbl" ) ), "LOD" ) )
			distances[Table.First( row, "Name" )] = Distance( Table.First( row, "lod_off_distance" ) );
		var lodOffs = new Dictionary<string, float>();
		foreach ( var table in new[] { "gameplay_properties.xtbl", "dlc01_gameplay_properties.xtbl" } )
			foreach ( var row in Table.Elements( Table.Rows( await Text( table ) ), "Gameplay" ) )
			{
				string lod = Table.First( row, "LOD_Properties" );
				lodOffs.TryAdd( Table.First( row, "Name" ).ToLowerInvariant(), distances.GetValueOrDefault( lod == "" ? "Default" : lod ) );
			}
		if ( !this.IsValid() ) return;
		Log.Info( $"lod_off_distance: {distances.Count} kinds, {lodOffs.Count( x => x.Value >= 1 )} of {lodOffs.Count} gameplay_props have one" );
		_lodOffs = lodOffs;
	}

	static float Distance( string text ) =>
		float.TryParse( text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value ) ? value : 0;
}
