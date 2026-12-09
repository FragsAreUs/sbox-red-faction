namespace RfgMountTest;

/// <summary>
/// Draws each character at Guerrilla's detail level for how far off it looks. human::update_render (RM 0xA9BB90) takes the apparent distance from
/// the camera (game_render_get_apparent_distance_from_camera RM 0x7C3310: the distance × tan(fov / 2) / tan(22.5°), so a narrower view brings
/// people nearer), the first of character_instance::ms_char_lod_distances {10, 30, 50, 100} m (RM 0x165F3AC) it is within, at most 3
/// (0xA9BFC0-0xA9BFE6); character_instance::update_render then clamps that to the mesh's own levels (RM 0x80BD34). The mount gives a character's
/// model its files' levels as LODs that s&amp;box never switches by itself (CharacterLoader.AddLevels).
/// </summary>
public sealed class CharacterLevels : GameObjectSystem<CharacterLevels>
{
	const float M = 39.37f;

	/// <summary>character_instance::ms_char_lod_distances, in metres.</summary>
	static readonly float[] s_distances = { 10, 30, 50, 100 };

	/// <summary>tan(22.5°): the view the distances are for (0x12EDAB8, π/8).</summary>
	static readonly float s_tanAt = MathF.Tan( MathF.PI / 8 );

	/// <summary>Ours: 0 draws every character at its most detailed level, as before.</summary>
	[ConVar( "rfg_character_levels", ConVarFlags.Saved )]
	public static bool Levels { get; set; } = true;

	/// <summary>Each model's last LOD: 0 for one with a single level, else the mount's (a model asked for a LOD past its last answers for its last).</summary>
	readonly Dictionary<Model, int> _last = new();

	public CharacterLevels( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 95, Pick, "Guerrilla's character levels" );
	}

	int LastOf( Model model )
	{
		if ( _last.TryGetValue( model, out int last ) ) return last;
		return _last[model] = model.GetIndexCountForLod( 1 ) > 0 ? GeoMod.Characters.CharacterLoader.MostLevels - 1 : 0;
	}

	void Pick()
	{
		if ( Scene.IsEditor || Scene.Camera is not { } camera ) return;
		float half = camera.FieldOfView.DegreeToRadian() / 2;
		// Guerrilla's view is vertical, as ours (GuerrillaCamera)
		if ( camera.FovAxis == CameraComponent.Axis.Horizontal ) half = MathF.Atan( MathF.Tan( half ) * Screen.Height / Math.Max( 1, Screen.Width ) );
		float scale = MathF.Tan( half ) / s_tanAt;
		var eye = camera.WorldPosition;
		foreach ( var body in Scene.GetAllComponents<SkinnedModelRenderer>() )
		{
			if ( body.Model is not { } model || model.IsError ) continue;
			int last = LastOf( model );
			if ( last < 1 ) continue;
			int? level = null;
			if ( Levels )
			{
				// From where the human is, as vec_dist( camera, its position ) (0x7C334D)
				float apparent = body.WorldPosition.Distance( eye ) / M * scale;
				int at = 0;
				while ( at < s_distances.Length && s_distances[at] < apparent ) at++;
				level = Math.Min( Math.Min( at, 3 ), last );
			}
			if ( body.LodOverride != level ) body.LodOverride = level;
		}
	}
}
