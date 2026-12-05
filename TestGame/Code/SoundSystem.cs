namespace RfgMountTest;

/// <summary>Keeps Guerrilla's sounds as they are to be heard, and the wind.</summary>
public sealed class SoundSystem : GameObjectSystem<SoundSystem>
{
	/// <summary>Where sounds are heard from, and which way the listener faces.</summary>
	public static Vector3 Ear { get; private set; }
	public static Vector3 Facing { get; private set; } = Vector3.Forward;

	readonly Wind _wind = new();

	public SoundSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 10, Update, "Guerrilla's sounds" );
	}

	void Update()
	{
		if ( Scene.IsEditor || !Game.IsPlaying ) return;
		var person = Scene.GetAllComponents<PersonSounds>().FirstOrDefault();
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		Ear = person.IsValid() ? person.Ear : camera.WorldPosition;
		Facing = camera.WorldRotation.Forward;

		var world = Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();
		Surroundings.Update( Scene, world, person?.GameObject, Ear );
		_wind.Update( world, Time.Delta );

		GuerrillaSounds.Playing.RemoveAll( x => x.Over );
		foreach ( var sound in GuerrillaSounds.Playing ) sound.Update( Time.Delta );
	}

	public override void Dispose()
	{
		GuerrillaSounds.StopAll();
		base.Dispose();
	}
}
