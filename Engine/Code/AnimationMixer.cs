namespace RedFaction;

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
		/// <summary>Whether it is played as much as Weigh gives it, without fading.</summary>
		public bool Weighed;
		public float Input;
		public AnimationClip[] Clips;
		/// <summary>How much of each of its clips.</summary>
		public float[] Parts;
	}

	/// <summary>Something that is done once.</summary>
	public sealed class Acting
	{
		public string Id { get; init; }
		public AnimationClip Clip { get; init; }
		public ClipNotes Notes { get; init; }
		/// <summary>Those of a higher level go over those of a lower.</summary>
		public int Level { get; init; }
		/// <summary>Whether what it changes from its start is added to the rest, instead of going over it.</summary>
		public bool Adds { get; init; }
		/// <summary>How fast it is played.</summary>
		public float Rate { get; set; } = 1;
		public float Time { get; set; }
		/// <summary>Set once it is to end: from then it fades out.</summary>
		public float Until { get; set; }
		/// <summary>Up to where its marks were passed.</summary>
		public float Passed { get; set; } = -1;
		/// <summary>How long one that stands still takes to fade out, and how long it has.</summary>
		public float Out { get; set; }
		public float OutFor { get; set; }
		public bool Fading => Out > 0 || Time > Until - Clip.BlendOut;
	}

	AnimationSet _set;
	float _changing;
	readonly List<Playing> _states = new();
	readonly List<Acting> _actions = new();
	/// <summary>The actions as Update found them, gone through for their marks: one list kept, not a copy each frame.</summary>
	List<Acting> _passing;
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

	/// <summary>Something done passes one of its clip's marks.</summary>
	public Action<Acting, ClipNotes.Mark> Passed { get; set; }

	public AnimationSet Set => _set;

	/// <summary>Takes the animations for another kind of weapon: the state becomes that one's once it is next played.</summary>
	public void Use( AnimationSet set, float seconds )
	{
		_changing = seconds;
		_set = set;
	}

	public bool Has( string state ) => _set.State( state ) is not null;
	/// <summary>The state's notes, of the clip it plays most.</summary>
	public ClipNotes StateNotes
	{
		get
		{
			if ( _now is null ) return null;
			int most = 0;
			for ( int n = 1; n < _now.Parts.Length; n++ )
				if ( _now.Parts[n] > _now.Parts[most] ) most = n;
			return _set.Notes( _now.Clips[most].Name );
		}
	}
	/// <summary>How far the state is faded in.</summary>
	public float StateShare => _now is null ? 0 : ShareOf( _now );
	/// <summary>How long until the state is the only one.</summary>
	public float FadeLeft => _now is null ? 0 : (1 - _now.Share) * _fade;
	/// <summary>How far a state's clips move the whole character forward: below 0, it goes backwards.</summary>
	public float Forward( string id ) => _set.State( id ) is { } entry && entry.Blend.Parts.Count > 0 && _set.Clip( entry.Blend.Parts[^1].Clip ) is { } clip ? clip.Movement.x : 0;
	/// <summary>What is done, the latest last.</summary>
	public IReadOnlyList<Acting> Actions => _actions;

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
		if ( _set.State( id ) is not { } entry || _now?.Entry == entry && !_now.Weighed || entry.Blend.Parts.Count == 0 || !_set.Ready( entry ) ) return;
		foreach ( var state in _states ) state.Weighed = false;
		// The same with another weapon goes on where it was
		bool same = _now?.Entry.Id == id;
		_fade = same ? _changing : seconds;
		var before = _now;
		_now = null;
		foreach ( var state in _states )
			if ( state.Entry == entry ) _now = state;
		// What it last faded out of it fades back to; what is played once starts again
		if ( _now is not null && !once ) return;
		if ( _now is null )
		{
			_now = new Playing { Entry = entry, Once = once, Input = input, Clips = entry.Blend.Parts.Select( x => _set.Clip( x.Clip ) ).ToArray() };
			_now.Parts = entry.Blend.Parts.Select( x => x.ShareAt( Within( entry.Blend, input ) ) ).ToArray();
			_states.Add( _now );
		}
		if ( same ) _now.Phase = before.Phase;
		else if ( once ) _now.Phase = 0;
		else if ( before is not null && !before.Once && LeftFoot( before ) is { } had && LeftFoot( _now ) is { } has ) _now.Phase = Wrap( before.Phase - had + has );
		if ( before is null ) _now.Share = 1;
	}

	/// <summary>
	/// Plays these states at once, each as much as it is given, as Guerrilla's vanim_set_state_blend_pose sets each state's share: their blends go
	/// by Input, all in step; the others fade out. The most given is the state. Play fades from them again.
	/// </summary>
	public void Weigh( IReadOnlyList<(string Id, float Share)> shares, float seconds )
	{
		Playing most = null;
		foreach ( var state in _states ) state.Weighed = false;
		foreach ( var (id, share) in shares )
		{
			if ( _set.State( id ) is not { } entry || entry.Blend.Parts.Count == 0 || !_set.Ready( entry ) ) continue;
			Playing state = null;
			foreach ( var playing in _states )
				if ( playing.Entry == entry ) state = playing;
			if ( state is null )
			{
				var parts = entry.Blend.Parts;
				state = new Playing { Entry = entry, Input = Input, Clips = new AnimationClip[parts.Count], Parts = new float[parts.Count] };
				for ( int n = 0; n < parts.Count; n++ ) (state.Clips[n], state.Parts[n]) = (_set.Clip( parts[n].Clip ), parts[n].ShareAt( Within( entry.Blend, Input ) ));
				if ( _now is not null ) state.Phase = _now.Phase;
				_states.Add( state );
			}
			state.Weighed = true;
			state.Once = false;
			state.Share = share.Clamp( 0, 1 );
			if ( most is null || state.Share > most.Share ) most = state;
		}
		if ( most is null ) return;
		_fade = seconds;
		_now = most;
	}

	/// <summary>Puts the state's clips half way through, as after a landing.</summary>
	public void SetPhase( float phase )
	{
		if ( _now is not null ) _now.Phase = phase;
	}

	/// <summary>Does something once over the states, if the character has it. How long it takes.</summary>
	public float Act( string id ) => Do( id )?.Clip.Length ?? 0;

	/// <summary>The same, over or added to the rest. One that is being done starts again. Null if the character hasn't it.</summary>
	/// <param name="variant">When it is to be another clip instead, if it has one for that.</param>
	public Acting Do( string id, int level = 0, bool adds = false, string variant = null, float rate = 1 )
	{
		if ( _set.Action( id ) is not { } entry || !_set.Ready( entry ) ) return null;
		var clip = _set.Clip( entry.Blend.Parts[0].Clip );
		if ( variant is not null && _set.Notes( clip.Name ).Variants.TryGetValue( variant, out var other ) && _set.Clip( other ) is { } instead ) clip = instead;
		var notes = _set.Notes( clip.Name );
		_actions.RemoveAll( x => x.Id == id );
		var action = new Acting { Id = id, Clip = clip, Notes = notes, Level = level, Adds = adds || notes.Additive, Rate = rate, Until = clip.Length };
		_actions.Add( action );
		return action;
	}

	/// <summary>Fades something out that is being done.</summary>
	public void Stop( Acting action )
	{
		if ( action is not null ) action.Until = MathF.Min( action.Until, action.Time + action.Clip.BlendOut );
	}

	/// <summary>Has something stand still at where it is.</summary>
	public void Hold( Acting action ) => action.Rate = 0;

	/// <summary>Fades out one that stands still.</summary>
	public void LetGo( Acting action, float seconds )
	{
		if ( action.Out <= 0 ) action.Out = seconds;
	}

	/// <summary>Whether it is still being done.</summary>
	public bool IsDoing( Acting action ) => action is not null && _actions.Contains( action );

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
				if ( ShareOf( state ) * state.Parts[n] is var part && part > share ) (most, share, phase) = (state.Clips[n], part, state.Phase);
		return most;
	}

	static float Within( AnimationSet.Blend blend, float input ) => input.Clamp( blend.Low, MathF.Max( blend.Low, blend.High ) );
	static float Wrap( float phase ) => phase - MathF.Floor( phase );
	static float Towards( float from, float to, float by ) => from < to ? MathF.Min( to, from + by ) : MathF.Max( to, from - by );

	/// <summary>Faded slowly at first and at the end.</summary>
	static float Eased( float x ) => x < 0.5f ? 2 * x * x : 1 - 2 * (1 - x) * (1 - x);

	/// <summary>How much of a state is played: one that fades eased, one that is weighed as it is.</summary>
	static float ShareOf( Playing state ) => state.Weighed ? state.Share : Eased( state.Share );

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
		if ( action.Out > 0 ) share *= 1 - action.OutFor / action.Out;
		return share.Clamp( 0, 1 );
	}

	public void Update( float delta )
	{
		if ( _now is null ) return;
		float rate = _fade > 0 ? delta / _fade : 1;
		float less = rate * Math.Max( 1, _states.Count - 1 );
		foreach ( var state in _states )
			if ( !state.Weighed ) state.Share = (state.Share + (state == _now ? rate : -less)).Clamp( 0, 1 );
		// Loops rather than lambdas: one that reads _now is made anew at each call, for each of fifty people each frame
		for ( int k = _states.Count - 1; k >= 0; k-- )
			if ( _states[k] != _now && _states[k].Share <= 0 ) _states.RemoveAt( k );

		float all = 0, length = 0, movement = 0;
		foreach ( var state in _states )
		{
			var blend = state.Entry.Blend;
			if ( blend.Rate > 0 )
			{
				if ( state == _now || state.Weighed ) state.Input = Towards( state.Input, Within( blend, Input ), blend.Rate * delta );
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
				float share = ShareOf( state ) * state.Parts[n] / parts;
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

		foreach ( var action in _actions )
		{
			action.Time += delta * action.Rate;
			if ( action.Out > 0 ) action.OutFor += delta;
		}
		if ( Passed is not null )
		{
			// What a mark does may start or stop actions: they are gone through as they were, in a list kept for the next time
			// (made as first wanted: a mixer hotloaded with old code has none)
			var passing = _passing ??= new();
			passing.Clear();
			passing.AddRange( _actions );
			foreach ( var action in passing )
			{
				float from = action.Passed, to = MathF.Min( action.Time, action.Until );
				action.Passed = to;
				foreach ( var mark in action.Notes.Marks )
					if ( mark.Time > from && mark.Time <= to ) Passed( action, mark );
			}
		}
		_actions.RemoveAll( x => x.Time >= x.Until || x.Out > 0 && x.OutFor >= x.Out );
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

	/// <summary>Of actions: reloading, drawing, throwing and blows are on it, what else there is on 0.</summary>
	public const int HighestLevel = 1;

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
					float share = ShareOf( state ) * state.Parts[n] / parts * any.At( b, state.Phase * any.Length, out var at, out var turn );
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
			for ( int level = 0; level <= HighestLevel; level++ )
				foreach ( var action in _actions )
				{
					if ( action.Level != level || action.Adds ) continue;
					float share = ShareOf( action ) * action.Clip.At( b, action.Time, out var at, out var turn );
					if ( share <= 0 ) continue;
					bone.Position = Vector3.Lerp( bone.Position, at, share );
					bone.Rotation = Rotation.Slerp( bone.Rotation, turn, share );
				}
			foreach ( var action in _actions )
			{
				if ( !action.Adds ) continue;
				float share = ShareOf( action ) * action.Clip.At( b, action.Time, out var at, out var turn );
				if ( share <= 0 ) continue;
				action.Clip.At( b, 0, out var from, out var start );
				bone.Position += (at - from) * share;
				bone.Rotation = Rotation.Slerp( bone.Rotation, bone.Rotation * (start.Inverse * turn), share );
			}
			bones[b] = bone;
		}
	}

	/// <summary>Each bone's parent, or -1.</summary>
	public int[] Parents => _now?.Clips[0].Parents;
}
