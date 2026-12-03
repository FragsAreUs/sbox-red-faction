using System.Threading.Tasks;

namespace RfgMountTest;

/// <summary>
/// One of Armageddon's aliens, from its own game's files, walking about on s&amp;box's navigation: it picks a place, runs there with its own
/// animation, and stands a while.
/// </summary>
public sealed class AlienWalker : Component
{
	[Property] public string Character { get; set; } = "ch_leg_ass_grunt";
	[Property] public string Stand { get; set; } = "grnt_b_std";
	[Property] public string Run { get; set; } = "grnt_b_rn_frwd";
	/// <summary>How fast its run clip moves it, in metres a second.</summary>
	[Property] public float RunSpeed { get; set; } = 9.7f;
	[Property] public float Roam { get; set; } = 25f;

	public SkinnedModelRenderer Renderer { get; private set; }
	public NavMeshAgent Agent { get; private set; }
	public bool Ready { get; private set; }
	public int Trips { get; private set; }
	public float Walked { get; private set; }
	public string Playing { get; private set; }

	Vector3 _home, _last;
	TimeUntil _next;

	protected override void OnStart() => _ = Start();

	async Task Start()
	{
		await Sandbox.Mounting.Directory.Mount( "rfa" );
		var model = await Model.LoadAsync( $"mount://rfa/characters/{Character}.vmdl" );
		if ( !this.IsValid() ) return;
		if ( model is null || model.IsError )
		{
			Log.Warning( $"{Character} didn't load" );
			return;
		}
		Renderer = AddComponent<SkinnedModelRenderer>();
		Renderer.Model = model;
		Renderer.UseAnimGraph = false;
		Agent = AddComponent<NavMeshAgent>();
		Agent.Radius = 20;
		Agent.Height = 80;
		Agent.MaxSpeed = RunSpeed * 39.37f;
		Agent.Acceleration = 600;
		_home = _last = WorldPosition;
		_next = 0.5f;
		Play( Stand );
		Ready = true;
	}

	void Play( string clip )
	{
		if ( Playing == clip ) return;
		Playing = clip;
		Renderer.Sequence.Name = clip;
		Renderer.Sequence.Looping = true;
	}

	protected override void OnUpdate()
	{
		if ( !Ready ) return;
		Walked += (WorldPosition - _last).WithZ( 0 ).Length / 39.37f;
		_last = WorldPosition;

		float speed = Agent.Velocity.WithZ( 0 ).Length / 39.37f;
		if ( speed > 0.3f )
		{
			Play( Run );
			var facing = Rotation.FromYaw( Agent.Velocity.WithZ( 0 ).EulerAngles.yaw );
			WorldRotation = Rotation.Slerp( WorldRotation, facing, 1 - MathF.Exp( -8 * Time.Delta ) );
			Renderer.PlaybackRate = (speed / RunSpeed).Clamp( 0.2f, 1.5f );
			_next = Game.Random.Float( 1f, 2.5f );
			return;
		}
		Play( Stand );
		Renderer.PlaybackRate = 1;
		if ( !_next ) return;
		if ( Scene.NavMesh.GetRandomPoint( _home, Roam * 39.37f ) is { } place )
		{
			Agent.MoveTo( place );
			Trips++;
		}
		_next = 3f;
	}
}
