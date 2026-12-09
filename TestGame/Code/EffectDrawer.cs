using System.Runtime.InteropServices;
using GeoMod;
using GeoMod.Effects;
using Vec3 = System.Numerics.Vector3;
using Quat = System.Numerics.Quaternion;
using Particle = GeoMod.Effects.Particle;

namespace RfgMountTest;

/// <summary>
/// One of Guerrilla's effects as it is seen: its particles, flying from where it is. They are the world's once sent: when it moves,
/// what it sent stays where it was (a rocket leaves its smoke). A ribbon's particle with tails (a tracer's head) goes with it instead,
/// and draws its trail through where it has been.
/// </summary>
public sealed class EffectVisual
{
	public EffectSimulation Simulation { get; }
	public EffectLook Look { get; }
	/// <summary>Where it is, the effect's up (Guerrilla's y) this's up.</summary>
	public Transform Place { get; set; }
	/// <summary>Where it was when its particles were last moved.</summary>
	internal Transform Was;
	/// <summary>Where each particle with tails has been, the newest first, with how far through its life it was and when.</summary>
	internal readonly Dictionary<Particle, List<(Vector3 At, float Life, float When)>> Tails = new();
	/// <summary>Seconds since it started.</summary>
	internal float Clock;
	public bool Over => !Simulation.Emitting && Simulation.Particles.Count == 0;
	/// <summary>How much of it shows: less as it fades out once killed.</summary>
	public float Opacity { get; private set; } = 1;
	/// <summary>What its colours are multiplied by (Guerrilla's object_effect::set_material_tint, which glass that shatters sets).</summary>
	public Vector3 Tint { get; set; } = Vector3.One;
	float _fade, _fading;

	internal EffectVisual( EffectLook look, Transform place, bool loops, int seed )
	{
		Look = look;
		Place = Was = place;
		Simulation = new EffectSimulation( look.Bytes, seed ) { Loop = loops };
	}

	/// <summary>It sends no more; what it sent dies out.</summary>
	public void Stop()
	{
		Simulation.Loop = false;
		Simulation.StopEmitting();
	}

	/// <summary>
	/// It sends no more, and what it sent goes, faded out over so many seconds: Guerrilla's object_effect::stop with vfx_kill_particles (RM 0x7465A0),
	/// which then each frame sets the visual's opacity to the time left over the fade's (0x74A3E0) and destroys it at the end.
	/// </summary>
	public void Kill( float fade )
	{
		Stop();
		if ( _fading > 0 ) return;
		_fade = _fading = MathF.Max( fade, 1e-4f );
		Fade( 0 );
	}

	internal void Fade( float delta )
	{
		if ( _fading <= 0 ) return;
		_fading -= delta;
		Opacity = MathF.Max( _fading / _fade, 0 );
		if ( _fading > 0 ) return;
		Simulation.Particles.Clear();
		Tails.Clear();
	}
}

/// <summary>
/// Draws Guerrilla's effects' particles, as its editor's player (EffectPlayer.cs) works them out: each a square facing the camera,
/// turned by its angle or stretched along its flight; one an orientor turns lying in the world; a ribbon a strip through its
/// particles. Back to front, with rfg_particle.shader.
/// </summary>
public sealed partial class EffectDrawer : GameObjectSystem<EffectDrawer>
{
	const float M = 39.37f;
	/// <summary>The most squares drawn at once.</summary>
	const int Most = 6000;

	/// <summary>"rfg_effects_seen 0" shows no effect's particles.</summary>
	[ConVar( "rfg_effects_seen" )] public static bool Seen { get; set; } = true;
	/// <summary>
	/// How bright they are: 1 as Guerrilla's, whose particles are added to the picture after its tone mapping, each clamped to 0-1 (rl_hdr pass 19,
	/// mul_sat): as bright on the screen as their colours (EffectDrawer.Picture.cs).
	/// </summary>
	[ConVar( "rfg_effect_brightness" )] public static float Brightness { get; set; } = 1;
	/// <summary>The opacity of the one being drawn.</summary>
	float _opacity = 1;
	Vector3 _tint = Vector3.One;

	/// <summary>A vertex as rfg_particle.shader reads it.</summary>
	[StructLayout( LayoutKind.Sequential )]
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.TexCoord( 0 )] public Vector2 Uv;
		/// <summary>The particle's colour and alpha, which may be over 1.</summary>
		[VertexLayout.TexCoord( 1 )] public Vector4 Colour;
		/// <summary>How much it is added, how many times as bright, its saturation.</summary>
		[VertexLayout.TexCoord( 2 )] public Vector4 Blend;
	}

	/// <summary>Two triangles to draw, how far off they are and with what.</summary>
	struct Piece
	{
		public float Depth;
		public Texture Texture;
		public Vertex A, B, C, D;
	}

	readonly List<EffectVisual> _running = new();
	/// <summary>Those too far off to be drawn this frame.</summary>
	readonly HashSet<EffectVisual> _far = new();
	readonly List<Piece> _pieces = new();
	readonly List<(Texture Texture, int Start, int Count)> _batches = new();
	readonly List<RenderAttributes> _attributes = new();
	readonly Vertex[] _vertices = new Vertex[Most * 6];
	GpuBuffer<Vertex> _buffer;
	SceneCustomObject _drawn;
	Material _material;
	Texture _dot;
	int _seed;
	Vector3 _eye, _right, _up, _ahead;

	readonly EffectLights _lights;

	public EffectDrawer( Scene scene ) : base( scene )
	{
		_lights = new EffectLights( scene );
		Listen( Stage.FinishUpdate, 20, Update, "Guerrilla's effects seen" );
		EffectLook.Forget();
	}

	/// <summary>Starts one.</summary>
	/// <param name="loops">Whether it goes on until it is stopped.</param>
	public EffectVisual Start( EffectLook look, Transform place, bool loops )
	{
		if ( look is null || !Seen ) return null;
		try
		{
			var visual = new EffectVisual( look, place, loops, ++_seed );
			_running.Add( visual );
			return visual;
		}
		catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException )
		{
			Log.Warning( $"effect {look.Name}: {e.Message}" );
			return null;
		}
	}

	/// <summary>"rfg_effects_shown" says how many are seen and how many particles they have.</summary>
	[ConCmd( "rfg_effects_shown" )]
	public static void Shown()
	{
		if ( Game.ActiveScene?.GetSystem<EffectDrawer>() is not { } drawer ) return;
		Log.Info( $"{drawer._running.Count} effects seen, {drawer._running.Sum( x => x.Simulation.Particles.Count )} particles, {drawer._pieces.Count} squares drawn" );
		foreach ( var group in drawer._running.GroupBy( x => x.Look.Name ).OrderByDescending( x => x.Count() ).Take( 10 ) )
			Log.Info( $"  {group.Count()} × {group.Key}" );
	}

	/// <summary>
	/// "rfg_effect_reach": how far off, in metres, one that goes on and whose vfx.xtbl entry gives no distance is still worked out and drawn.
	/// A guess: Guerrilla's own for those isn't read.
	/// </summary>
	[ConVar( "rfg_effect_reach" )] public static float DefaultReach { get; set; } = 150;

	/// <summary>
	/// Whether one is too far off to be drawn: past its Fading_end, or its Spawning distance, or <see cref="DefaultReach"/> for one that goes on.
	/// It isn't faded in between yet. One that goes on and is out of reach isn't worked out either; one whose LOD doesn't Restore stops for good.
	/// </summary>
	static bool OutOfReach( EffectVisual visual, Vector3 eye )
	{
		var reach = visual.Look.Seen;
		float end = reach is { End: > 0 } ? reach.End : reach is { Spawns: > 0 } ? reach.Spawns : visual.Simulation.Loop ? DefaultReach : 0;
		if ( end <= 0 || visual.Place.Position.Distance( eye ) / M <= end ) return false;
		if ( reach is { Restore: false } && visual.Simulation.Loop )
		{
			visual.Stop();
			visual.Simulation.Particles.Clear();
		}
		return true;
	}

	void Update()
	{
		if ( Scene.IsEditor || !Scene.Camera.IsValid() ) return;
		float delta = MathF.Min( Time.Delta, 0.1f );
		var eye = Scene.Camera.WorldPosition;
		_far.Clear();
		for ( int n = _running.Count - 1; n >= 0; n-- )
		{
			var visual = _running[n];
			if ( OutOfReach( visual, eye ) )
			{
				_far.Add( visual );
				// One that ends still runs its course
				if ( visual.Simulation.Loop ) continue;
			}
			Follow( visual );
			visual.Simulation.Step( delta );
			visual.Clock += delta;
			visual.Fade( delta );
			KeepTails( visual );
			if ( visual.Over || !Seen ) _running.RemoveAt( n );
		}

		_eye = Scene.Camera.WorldPosition;
		var turn = Scene.Camera.WorldRotation;
		(_right, _up, _ahead) = (turn.Right, turn.Up, turn.Forward);
		_pieces.Clear();
		_lights.Begin();
		BeginCoronas();
		foreach ( var visual in _running )
		{
			if ( _far.Contains( visual ) ) continue;
			_opacity = visual.Opacity;
			_tint = visual.Tint;
			Add( visual );
			_lights.Light( visual );
			AddCoronas( visual );
			AddMeshes( visual );
		}
		_lights.End();
		PlaceMeshes();
		_opacity = 1;
		_tint = Vector3.One;
		Draw();
		DrawCoronas();
	}

	/// <summary>
	/// Keeps what it sent where it was in the world, as it moves; what an emitter flagged local space sent goes with it (local_space_emission,
	/// <see cref="GeoMod.Effects.EmitterSettings.LocalSpace"/>), as a muzzle flash's core goes with the gun.
	/// </summary>
	static void Follow( EffectVisual visual )
	{
		var (was, now) = (visual.Was, visual.Place);
		visual.Was = now;
		if ( was.Position.AlmostEqual( now.Position, 0.01f ) && was.Rotation == now.Rotation ) return;
		foreach ( var p in visual.Simulation.Particles )
		{
			var emitter = visual.Simulation.Emitters[p.Emitter];
			if ( emitter.Tails > 0 || emitter.LocalSpace ) continue;
			p.Position = FromWorld( now.Rotation.Inverse * (was.Position + was.Rotation * Units.Point( p.Position ) - now.Position) ) / M;
			p.Velocity = FromWorld( now.Rotation.Inverse * (was.Rotation * Units.Direction( p.Velocity )) );
		}
	}

	/// <summary>Takes one along a way at once, a step of its time at each point, as Guerrilla's object_effect::update along an arc's curve.</summary>
	public static void Drag( EffectVisual visual, IReadOnlyList<Vector3> points, Rotation turn, float step )
	{
		foreach ( var point in points )
		{
			visual.Place = new Transform( point, turn );
			Follow( visual );
			visual.Simulation.Step( step );
			visual.Clock += step;
			KeepTails( visual );
		}
	}

	/// <summary>Keeps where each particle with tails is, as often a second as its emitter is worked out, as many times as it has tails.</summary>
	static void KeepTails( EffectVisual visual )
	{
		var simulation = visual.Simulation;
		foreach ( var p in simulation.Particles )
		{
			var e = simulation.Emitters[p.Emitter];
			if ( e.ParticleType != 2 || e.Tails <= 0 ) continue;
			if ( !visual.Tails.TryGetValue( p, out var tail ) ) visual.Tails[p] = tail = new();
			if ( tail.Count > 0 && visual.Clock - tail[0].When < 1 / MathF.Max( e.PerSecond, 1 ) ) continue;
			tail.Insert( 0, (World( visual.Place, p.Position ), p.Life, visual.Clock) );
			if ( tail.Count > e.Tails ) tail.RemoveAt( tail.Count - 1 );
		}
		if ( visual.Tails.Count == 0 ) return;
		foreach ( var p in visual.Tails.Keys.Where( x => x.Age >= x.Lifetime ).ToList() ) visual.Tails.Remove( p );
	}

	/// <summary>A direction in s&amp;box's axes as Guerrilla's (Units.Direction the other way).</summary>
	static Vec3 FromWorld( Vector3 v ) => new( -v.y, v.z, v.x );

	static Vector3 World( Transform place, Vec3 at ) => place.Position + place.Rotation * Units.Point( at );
	static Vector3 WorldWay( Transform place, Vec3 way ) => place.Rotation * Units.Direction( way );

	/// <summary>Where on a flip book a frame is.</summary>
	static (float Left, float Top, float Width, float Height) Tile( EffectLook.Sprite sprite, Particle p )
	{
		if ( sprite is null ) return (0, 0, 1, 1);
		int index = p.Frame( sprite.Across * sprite.Down );
		float w = 1f / sprite.Across, h = 1f / sprite.Down;
		return (index % sprite.Across * w, index / sprite.Across % sprite.Down * h, w, h);
	}

	/// <summary>
	/// How much it is added (0 laid over by its alpha, 1 added, below 0 darker than its alpha alone: the nano swarm's -0.5), how many times as bright,
	/// and its saturation.
	/// </summary>
	static Vector4 BlendOf( EmitterSettings e, float life )
	{
		float added = e.UseAdditive ? e.Additive.At( life ) : 0;
		// Not clamped: Guerrilla's shader takes 2 (more vivid, the kiosks' news) and -0.5 (the Enforcer's tracer) as they are
		float saturation = e.UseSaturation ? e.Saturation.At( life ) : 1;
		return new Vector4( MathF.Min( 1, added ), MathF.Max( 1, added ), saturation, 0 );
	}

	static Vector4 Colour( System.Numerics.Vector4 c ) => new( c.X, c.Y, c.Z, c.W );

	void Add( EffectVisual visual )
	{
		var simulation = visual.Simulation;
		var place = visual.Place;
		foreach ( var p in simulation.Particles )
		{
			if ( _pieces.Count >= Most ) return;
			if ( visual.Look.IsHidden( p.Emitter ) ) continue;
			var e = simulation.Emitters[p.Emitter];
			// Ribbons below; node particles aren't drawn, nor meshes yet
			if ( e.ParticleType is 2 or 6 or 10 ) continue;
			float life = p.Life;
			var tint = e.ColourAt( life );
			float size = p.Size.At( life ) * M;
			if ( tint.W <= 0.002f || size <= 0 ) continue;
			var sprite = p.Emitter < visual.Look.Sprites.Length ? visual.Look.Sprites[p.Emitter] : null;
			var centre = World( place, p.Position );
			var frame = Tile( sprite, p );
			var colour = Colour( tint );
			var blend = BlendOf( e, life );

			// An orientor's particle lies flat in the world, turned the orientor's way. Guerrilla draws it as a billboard whose
			// axes are the orientor's (rl_particle_standard_billboard's vertex shader: a corner (u, v) of 0 or 1 is placed at
			// (u - 0.5) × its width along its X and (v - 0.5) × its length against its Y, its texture at (u, v)), so the texture's
			// top lies on +Y. Its width is its size and its length its length, or its size without one (billboard_vertex
			// current_width and current_length from the particle's current_size and current_length, filler_billboard RM 0x4EAE08;
			// current_length = current_size unless use_length, vfx_particle_system_emitter_instance::update RM 0xCB6F1C): a news
			// kiosk's screen is 0.8 m wide and 0.4 m high, its lines of text 0.4 m by 0.09 m, its scanline 0.02 m high.
			if ( simulation.OrientorOf( p.Emitter ) is { } facing )
			{
				var turned = facing * Quat.CreateFromAxisAngle( Vec3.UnitZ, p.Angle );
				float high = e.ParticleType == 0 && e.UseLength ? MathF.Max( p.Length.At( life ) * M, 0 ) : size;
				var side = WorldWay( place, Vec3.Transform( Vec3.UnitX, turned ) ) * size / 2;
				var length = WorldWay( place, Vec3.Transform( Vec3.UnitY, turned ) ) * high / 2;
				AddSquare( sprite, centre, centre - side + length, centre + side + length, centre + side - length, centre - side - length,
					new Vector2( frame.Left, frame.Top ), new Vector2( frame.Left + frame.Width, frame.Top ),
					new Vector2( frame.Left + frame.Width, frame.Top + frame.Height ), new Vector2( frame.Left, frame.Top + frame.Height ), colour, colour, blend );
				continue;
			}

			// The square's half-axes: turned by its angle on the screen, or along its flight when stretched
			Vector3 along, across;
			if ( e.UseLength && e.ParticleType is 7 or 8 && p.Velocity.LengthSquared() > 1e-6f )
			{
				var view = (centre - _eye).Normal;
				var flight = WorldWay( place, p.Velocity ).Normal;
				var way = flight - view * flight.Dot( view );
				way = way.Length > 1e-4f ? way.Normal : _up;
				along = way * MathF.Max( size, p.Length.At( life ) * M ) / 2;
				across = Vector3.Cross( view, way ).Normal * size / 2;
			}
			else
			{
				float c = MathF.Cos( p.Angle ), s = MathF.Sin( p.Angle );
				along = (_right * c - _up * s) * size / 2;
				across = (-_right * s - _up * c) * size / 2;
			}
			// The texture's across is the square's across, its down along it
			Vector2 Uv( float u, float v ) => new( frame.Left + (v + 1) / 2 * frame.Width, frame.Top + (u + 1) / 2 * frame.Height );
			AddSquare( sprite, centre, centre - along - across, centre + along - across, centre + along + across, centre - along + across,
				Uv( -1, -1 ), Uv( 1, -1 ), Uv( 1, 1 ), Uv( -1, 1 ), colour, colour, blend );
		}

		// The ribbons: a strip through each one's particles in the order they were made, one strip for each node
		for ( int r = 0; r < simulation.Emitters.Count; r++ )
		{
			var e = simulation.Emitters[r];
			if ( e.ParticleType != 2 || visual.Look.IsHidden( r ) ) continue;
			var sprite = r < visual.Look.Sprites.Length ? visual.Look.Sprites[r] : null;
			// One with tails: a strip from each particle back through where it has been, the texture down along it
			if ( e.Tails > 0 )
			{
				foreach ( var p in simulation.Particles )
				{
					if ( p.Emitter != r || !visual.Tails.TryGetValue( p, out var tail ) || tail.Count == 0 ) continue;
					var frame = Tile( sprite, p );
					(Vector3 At, float Life) before = (World( place, p.Position ), p.Life);
					for ( int k = 0; k < tail.Count && _pieces.Count < Most; k++ )
					{
						float v0 = frame.Top + frame.Height * k / tail.Count, v1 = frame.Top + frame.Height * (k + 1) / tail.Count;
						AddRibbon( e, sprite, p.Size, before.At, before.Life, v0, tail[k].At, tail[k].Life, v1, frame.Left, frame.Width );
						before = (tail[k].At, tail[k].Life);
					}
				}
				continue;
			}
			foreach ( var strip in simulation.Particles.Where( x => x.Emitter == r ).GroupBy( x => x.Node ) )
			{
				var points = strip.OrderBy( x => x.Id ).ToList();
				for ( int k = 0; k + 1 < points.Count && _pieces.Count < Most; k++ )
				{
					var (from, to) = (points[k], points[k + 1]);
					AddRibbon( e, sprite, from.Size, World( place, from.Position ), from.Life, from.Life, World( place, to.Position ), to.Life, to.Life, 0, 1, to.Size );
				}
			}
		}
	}

	/// <summary>A piece of a ribbon between two places, as wide as the particles' sizes then, its texture across it and down it from <paramref name="vA"/> to <paramref name="vB"/>.</summary>
	/// <param name="sizeB">The size at the second place, when another particle's.</param>
	void AddRibbon( EmitterSettings e, EffectLook.Sprite sprite, LifeCurve sizeA, Vector3 a, float lifeA, float vA, Vector3 b, float lifeB, float vB,
		float left, float width, LifeCurve? sizeB = null )
	{
		var view = ((a + b) / 2 - _eye).Normal;
		var way = b - a;
		way -= view * way.Dot( view );
		if ( way.Length < 1e-3f ) return;
		var side = Vector3.Cross( view, way.Normal ).Normal;
		float halfA = MathF.Max( 0, sizeA.At( lifeA ) ) * M / 2, halfB = MathF.Max( 0, (sizeB ?? sizeA).At( lifeB ) ) * M / 2;
		var blend = BlendOf( e, (lifeA + lifeB) / 2 );
		AddSquare( sprite, (a + b) / 2, a + side * halfA, a - side * halfA, b - side * halfB, b + side * halfB,
			new Vector2( left, vA ), new Vector2( left + width, vA ), new Vector2( left + width, vB ), new Vector2( left, vB ),
			Colour( e.ColourAt( lifeA ) ), Colour( e.ColourAt( lifeB ) ), blend );
	}

	/// <param name="first">The colour of the first two corners; <paramref name="last"/> the others'.</param>
	void AddSquare( EffectLook.Sprite sprite, Vector3 centre, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 uvA, Vector2 uvB, Vector2 uvC, Vector2 uvD,
		Vector4 first, Vector4 last, Vector4 blend )
	{
		if ( (centre - _eye).Dot( _ahead ) <= 1 ) return;
		first = new Vector4( first.x * _tint.x, first.y * _tint.y, first.z * _tint.z, first.w * _opacity );
		last = new Vector4( last.x * _tint.x, last.y * _tint.y, last.z * _tint.z, last.w * _opacity );
		_pieces.Add( new Piece
		{
			Depth = (centre - _eye).LengthSquared,
			Texture = sprite?.Texture,
			A = new Vertex { Position = a, Uv = uvA, Colour = first, Blend = blend },
			B = new Vertex { Position = b, Uv = uvB, Colour = first, Blend = blend },
			C = new Vertex { Position = c, Uv = uvC, Colour = last, Blend = blend },
			D = new Vertex { Position = d, Uv = uvD, Colour = last, Blend = blend },
		} );
	}

	/// <summary>A round, soft-edged dot, for an emitter whose texture isn't found.</summary>
	Texture Dot()
	{
		if ( _dot.IsValid() ) return _dot;
		const int Size = 32;
		var pixels = new byte[Size * Size * 4];
		for ( int y = 0; y < Size; y++ )
			for ( int x = 0; x < Size; x++ )
			{
				float u = (x + 0.5f) / Size * 2 - 1, v = (y + 0.5f) / Size * 2 - 1;
				int at = (y * Size + x) * 4;
				pixels[at] = pixels[at + 1] = pixels[at + 2] = 255;
				pixels[at + 3] = (byte)(Math.Clamp( 1 - MathF.Sqrt( u * u + v * v ), 0, 1 ) * 255);
			}
		return _dot = Texture.Create( Size, Size, ImageFormat.RGBA8888 ).WithData( pixels ).Finish();
	}

	void Draw()
	{
		_batches.Clear();
		if ( _pieces.Count == 0 )
		{
			if ( _drawn.IsValid() ) _drawn.RenderingEnabled = false;
			// The meshes alone, if there are any
			DrawLate( _meshBatches.Count > 0 && AfterToneMapping );
			return;
		}
		// Back to front, those of one texture one after the other together
		_pieces.Sort( ( x, y ) => y.Depth.CompareTo( x.Depth ) );
		var dot = Dot();
		var low = _pieces[0].A.Position;
		var high = low;
		int count = 0;
		void Put( in Vertex corner )
		{
			_vertices[count++] = corner;
			low = Vector3.Min( low, corner.Position );
			high = Vector3.Max( high, corner.Position );
		}
		foreach ( var piece in _pieces )
		{
			var texture = piece.Texture ?? dot;
			if ( _batches.Count == 0 || _batches[^1].Texture != texture ) _batches.Add( (texture, count, 0) );
			Put( piece.A );
			Put( piece.B );
			Put( piece.C );
			Put( piece.A );
			Put( piece.C );
			Put( piece.D );
			_batches[^1] = (texture, _batches[^1].Start, count - _batches[^1].Start);
		}

		_material ??= Material.Create( "rfg particle", "shaders/rfg_particle.shader" );
		_buffer ??= new GpuBuffer<Vertex>( _vertices.Length, GpuBuffer.UsageFlags.Vertex );
		_buffer.SetData( new ReadOnlySpan<Vertex>( _vertices, 0, count ), 0 );
		if ( !_drawn.IsValid() )
		{
			_drawn = new SceneCustomObject( Scene.SceneWorld ) { RenderOverride = Render };
			_drawn.Flags.IsOpaque = false;
			_drawn.Flags.IsTranslucent = true;
			_drawn.Flags.CastShadows = false;
		}
		_drawn.RenderingEnabled = !AfterToneMapping;
		_drawn.Bounds = new BBox( low, high );
		while ( _attributes.Count < _batches.Count ) _attributes.Add( new RenderAttributes() );
		for ( int n = 0; n < _batches.Count; n++ )
		{
			_attributes[n].Set( "RfgParticleTexture", _batches[n].Texture );
			_attributes[n].Set( "RfgParticleBrightness", Brightness );
		}
		DrawLate( AfterToneMapping );
	}

	void Render( SceneObject _ )
	{
		for ( int n = 0; n < _batches.Count; n++ )
		{
			var (_, start, count) = _batches[n];
			Graphics.Draw( _buffer, _material, start, count, _attributes[n], Graphics.PrimitiveType.Triangles );
		}
	}

	public override void Dispose()
	{
		if ( _drawn.IsValid() ) _drawn.Delete();
		RemoveLate();
		_buffer?.Dispose();
		RemoveCoronas();
		RemoveMeshes();
		_running.Clear();
		_lights.Clear();
		base.Dispose();
	}
}
