namespace RfgMountTest;

/// <summary>
/// Plays a character's animations over one another the way Guerrilla does: states fade into each other, each a clip or a blend of several by an input
/// such as its speed, all of them in step; actions are played once over that.
/// </summary>
public sealed class AnimationMixer
{
	/// <summary>A state that is played, however little.</summary>
	sealed class Playing
	{
		public AnimationSet.Entry Entry;
		/// <summary>How far it is faded in.</summary>
		public float Share;
		/// <summary>How far through it is, 0 to 1; one that is played once stops at 1.</summary>
		public float Phase;
		public bool Once;
		public float Input;
		public AnimationClip[] Clips;
		/// <summary>How much of each of its clips.</summary>
		public float[] Parts;
	}

	sealed class Acting
	{
		public AnimationClip Clip;
		public float Time;
		/// <summary>Set once it is to end: from then it fades out.</summary>
		public float Until;
	}

	readonly AnimationSet _set;
	readonly List<Playing> _states = new();
	readonly List<Acting> _actions = new();
	Playing _now;
	float _fade = 0.4f;

	/// <summary>What the state's blend goes by; its own rate takes it there.</summary>
	public float Input { get; set; }
	/// <summary>How fast the character moves, in s&amp;box's units a second, for the clips to be played as fast; below 0: they are played as they are.</summary>
	public float Speed { get; set; } = -1;
	/// <summary>How fast the clips are played.</summary>
	public float Rate { get; private set; } = 1;
	public string State => _now?.Entry.Id;
	/// <summary>Where the state's blend has got to.</summary>
	public float InputNow => _now?.Input ?? 0;
	/// <summary>How far through the state is.</summary>
	public float Phase => _now?.Phase ?? 0;
	public bool IsActing => _actions.Count > 0;
	public bool IsPlaying => _now is not null;

	public AnimationMixer( AnimationSet set ) => _set = set;

	/// <summary>Whether these states and actions are all loaded; if not, they are asked for.</summary>
	public bool Load( IEnumerable<string> states, IEnumerable<string> actions )
	{
		bool ready = true;
		foreach ( var id in states )
			if ( _set.State( id ) is { } entry ) ready &= _set.Ready( entry );
		foreach ( var id in actions )
			if ( _set.Action( id ) is { } entry ) ready &= _set.Ready( entry );
		return ready;
	}

	/// <summary>The states and clips that are played and how much of each, for testing.</summary>
	public IEnumerable<string> Shown()
	{
		foreach ( var state in _states )
			for ( int n = 0; n < state.Parts.Length; n++ )
				if ( state.Parts[n] > 0 ) yield return $"{state.Entry.Id} {state.Share:0.00} {state.Clips[n].Name} {state.Parts[n]:0.00} at {state.Phase:0.00}";
		foreach ( var action in _actions ) yield return $"{action.Clip.Name} {ShareOf( action ):0.00} at {action.Time:0.00}";
	}

	/// <summary>Fades to a state, if the character has it.</summary>
	/// <param name="seconds">How long that takes.</param>
	/// <param name="input">Where its blend starts.</param>
	/// <param name="once">Whether it is played once, from its start, and then holds.</param>
	public void Play( string id, float seconds, float input = 0, bool once = false )
	{
		if ( _now?.Entry.Id == id ) return;
		if ( _set.State( id ) is not { } entry || entry.Blend.Parts.Count == 0 || !_set.Ready( entry ) ) return;
		_fade = seconds;
		var before = _now;
		_now = _states.FirstOrDefault( x => x.Entry.Id == id );
		// What it last faded out of it fades back to; what is played once starts again
		if ( _now is not null && !once ) return;
		if ( _now is null )
		{
			_now = new Playing { Entry = entry, Once = once, Input = input, Clips = entry.Blend.Parts.Select( x => _set.Clip( x.Clip ) ).ToArray() };
			_now.Parts = entry.Blend.Parts.Select( x => x.ShareAt( Within( entry.Blend, input ) ) ).ToArray();
			_states.Add( _now );
		}
		if ( once ) _now.Phase = 0;
		else if ( before is not null && !before.Once && LeftFoot( before ) is { } had && LeftFoot( _now ) is { } has ) _now.Phase = Wrap( before.Phase - had + has );
		if ( before is null ) _now.Share = 1;
	}

	/// <summary>Puts the state's clips half way through, as after a landing.</summary>
	public void SetPhase( float phase )
	{
		if ( _now is not null ) _now.Phase = phase;
	}

	/// <summary>Does something once over the states, if the character has it. How long it takes.</summary>
	public float Act( string id )
	{
		if ( _set.Action( id ) is not { } entry || !_set.Ready( entry ) ) return 0;
		var clip = _set.Clip( entry.Blend.Parts[0].Clip );
		_actions.Add( new Acting { Clip = clip, Until = clip.Length } );
		return clip.Length;
	}

	/// <summary>Fades out what is being done.</summary>
	public void StopActing()
	{
		foreach ( var action in _actions ) action.Until = MathF.Min( action.Until, action.Time + action.Clip.BlendOut );
	}

	/// <summary>The clip that is played most, and how far through it is.</summary>
	public AnimationClip Most( out float phase )
	{
		AnimationClip most = null;
		float share = 0;
		phase = 0;
		foreach ( var state in _states )
			for ( int n = 0; n < state.Parts.Length; n++ )
				if ( Eased( state.Share ) * state.Parts[n] is var part && part > share ) (most, share, phase) = (state.Clips[n], part, state.Phase);
		return most;
	}

	/// <summary>What is done over the states, and how far through it is.</summary>
	public IEnumerable<(AnimationClip Clip, float Phase)> Actions
	{
		get
		{
			foreach ( var action in _actions ) yield return (action.Clip, action.Time / action.Clip.Length);
		}
	}

	static float Within( AnimationSet.Blend blend, float input ) => input.Clamp( blend.Low, MathF.Max( blend.Low, blend.High ) );
	static float Wrap( float phase ) => phase - MathF.Floor( phase );
	static float Towards( float from, float to, float by ) => from < to ? MathF.Min( to, from + by ) : MathF.Max( to, from - by );

	/// <summary>Faded slowly at first and at the end.</summary>
	static float Eased( float x ) => x < 0.5f ? 2 * x * x : 1 - 2 * (1 - x) * (1 - x);

	/// <summary>When the left foot comes down in what a state plays most.</summary>
	static float? LeftFoot( Playing state )
	{
		float most = 0;
		float? foot = null;
		for ( int n = 0; n < state.Parts.Length; n++ )
			if ( state.Clips[n].LeftFoot >= 0 && state.Parts[n] > most ) (most, foot) = (state.Parts[n], state.Clips[n].LeftFoot);
		return foot;
	}

	static float ShareOf( Acting action )
	{
		float share = 1;
		if ( action.Clip.BlendIn > 0 ) share = MathF.Min( share, action.Time / action.Clip.BlendIn );
		if ( action.Clip.BlendOut > 0 ) share = MathF.Min( share, (action.Until - action.Time) / action.Clip.BlendOut );
		return share.Clamp( 0, 1 );
	}

	public void Update( float delta )
	{
		if ( _now is null ) return;
		float rate = _fade > 0 ? delta / _fade : 1;
		float less = rate * Math.Max( 1, _states.Count - 1 );
		foreach ( var state in _states ) state.Share = (state.Share + (state == _now ? rate : -less)).Clamp( 0, 1 );
		_states.RemoveAll( x => x != _now && x.Share <= 0 );

		float all = 0, length = 0, movement = 0;
		foreach ( var state in _states )
		{
			var blend = state.Entry.Blend;
			if ( blend.Rate > 0 )
			{
				if ( state == _now ) state.Input = Towards( state.Input, Within( blend, Input ), blend.Rate * delta );
				for ( int n = 0; n < state.Parts.Length; n++ )
				{
					var part = blend.Parts[n];
					state.Parts[n] = Towards( state.Parts[n], part.ShareAt( state.Input ), part.Time > 0 ? delta / part.Time : 1 );
				}
			}
			float parts = state.Parts.Sum();
			if ( parts <= 0 ) continue;
			for ( int n = 0; n < state.Parts.Length; n++ )
			{
				float share = Eased( state.Share ) * state.Parts[n] / parts;
				all += share;
				length += share * state.Clips[n].Length;
				movement += share * state.Clips[n].Movement.Length;
			}
		}
		if ( all > 0 && length > 0 )
		{
			SetRate( movement / length, delta );
			float by = Rate * delta * all / length;
			foreach ( var state in _states ) state.Phase = state.Once ? MathF.Min( 1, state.Phase + by ) : Wrap( state.Phase + by );
		}

		foreach ( var action in _actions ) action.Time += delta;
		_actions.RemoveAll( x => x.Time >= x.Until );
	}

	/// <summary>The clips' rate goes to what makes them as fast as the character, not at once: slower down than up.</summary>
	/// <param name="clips">How fast the clips go as they are.</param>
	void SetRate( float clips, float delta )
	{
		float wanted = 1;
		if ( Speed >= 0 && clips > 1 )
		{
			wanted = Speed / clips;
			if ( wanted > 3 ) wanted = 1;
		}
		else if ( Speed < 0 )
		{
			Rate = 1;
			return;
		}
		float by = wanted > Rate ? delta : 1.4f * delta;
		if ( Rate < 1 ) by *= 2;
		Rate = Towards( Rate, wanted, by ).Clamp( 0.1f, 1.5f );
	}

	/// <summary>How the bones are, each from its parent.</summary>
	public void Pose( Transform[] bones )
	{
		for ( int b = 0; b < bones.Length; b++ )
		{
			float all = 0;
			var place = Vector3.Zero;
			float x = 0, y = 0, z = 0, w = 0;
			AnimationClip any = null;
			foreach ( var state in _states )
			{
				float parts = state.Parts.Sum();
				if ( state.Share <= 0 || parts <= 0 ) continue;
				for ( int n = 0; n < state.Parts.Length; n++ )
				{
					any = state.Clips[n];
					if ( state.Parts[n] <= 0 ) continue;
					float share = Eased( state.Share ) * state.Parts[n] / parts * any.At( b, state.Phase * any.Length, out var at, out var turn );
					if ( share <= 0 ) continue;
					all += share;
					place += at * share;
					// A turn and its opposite are the same: the nearer is added
					if ( x * turn.x + y * turn.y + z * turn.z + w * turn.w < 0 ) share = -share;
					x += turn.x * share;
					y += turn.y * share;
					z += turn.z * share;
					w += turn.w * share;
				}
			}
			var bone = new Transform( any is null ? Vector3.Zero : any.Rest[b], Rotation.Identity );
			if ( all > 0 ) bone = new Transform( place / all, new Rotation( x, y, z, w ).Normal );
			foreach ( var action in _actions )
			{
				float share = ShareOf( action ) * action.Clip.At( b, action.Time, out var at, out var turn );
				if ( share <= 0 ) continue;
				bone.Position = Vector3.Lerp( bone.Position, at, share );
				bone.Rotation = Rotation.Slerp( bone.Rotation, turn, share );
			}
			bones[b] = bone;
		}
	}

	/// <summary>Each bone's parent, or -1.</summary>
	public int[] Parents => _now?.Clips[0].Parents;
}
