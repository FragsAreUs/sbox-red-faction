namespace RfgMountTest;

/// <summary>
/// A dev tool of TestGame's own, not Guerrilla's: Q (the project's Menu action) opens a menu with Guerrilla's vehicles and weapons, in place of
/// typing the console commands. A vehicle clicked is spawned in front of Mason as rfg_vehicle does (<see cref="GuerrillaVehicle.Spawn"/>) and
/// the menu closes, so he can get in. A weapon clicked is given to him and taken in his hand as rfg_weapon does (<see cref="PlayerWeapons.Take"/>):
/// he carries <see cref="PlayerWeapons.Most"/>, so it takes the place of the one in his hand, and the sledgehammer stays last. Q again, Esc or
/// Tab close it; Q held and let go closes it too. Its box Unlimited ammo is a testing option (<see cref="UnlimitedAmmo"/>). While it is open the game is paused and the mouse shown, as for the world map. The lists are
/// vehicles.txt's (<see cref="VehicleData"/>) and weapons.txt's (<see cref="WeaponData"/>), by their names there.
/// </summary>
public sealed class DevMenu : GameObjectSystem<DevMenu>
{
	/// <summary>Held longer than this, Q closes the menu as it is let go; a tap leaves it open.</summary>
	const float HoldToClose = 0.3f;

	/// <summary>The game's time while it is open: as good as stopped (see GuerrillaMap.Paused).</summary>
	const float Paused = 1e-6f;

	/// <summary>Rows a notch of the mouse wheel scrolls.</summary>
	const float RowsPerNotch = 3;

	/// <summary>How long a line saying what was done stays.</summary>
	const float SaidFor = 3;

	static readonly Color Back = new( 0.05f, 0.05f, 0.06f, 0.92f ), Edge = new( 0.2f, 0.85f, 1 ), Title = new( 0.2f, 0.85f, 1 );
	static readonly Color Row = Color.White, Dim = new( 0.55f, 0.55f, 0.55f ), Hover = new( 0.2f, 0.85f, 1, 0.25f ), Carried = new( 0.45f, 1, 0.45f );

	public bool Open { get; private set; }

	/// <summary>
	/// A testing option, not Guerrilla's: every weapon in his slots is kept full each frame, its magazine and its reserve as a weapon given has
	/// them (<see cref="PlayerWeapons.Give"/>), so he never runs out and never needs to reload; and what he holds doesn't heat, so the repair tool
	/// never overheats. Kept while the game runs, off at the start.
	/// </summary>
	public static bool UnlimitedAmmo { get; set; }

	/// <summary>A list's names, in the order shown, and which are greyed (a vehicle that can't be driven yet, a weapon not for the inventory).</summary>
	sealed class Column
	{
		public string Heading;
		public readonly List<(string Name, bool Grey)> Rows = new();
		public float Scroll;
	}

	readonly Column _vehicles = new() { Heading = "Vehicles: click to spawn in front of Mason" };
	readonly Column _weapons = new() { Heading = "Weapons: click to give, in his hand" };
	bool _vehiclesRead, _weaponsRead, _holding;
	float _heldFor, _timeScaleWas = 1, _saidAt = -1000;
	string _said;
	MouseVisibility _mouseWas;
	readonly List<GuerrillaSound> _hushed = new();

	public DevMenu( Scene scene ) : base( scene )
	{
		// Before the weapon cabinet (-101) and the maps (-100), so they don't see the keys while it is open
		Listen( Stage.StartUpdate, -102, Keys, "TestGame's dev menu: keys" );
		// After Guerrilla's HUD (100), over it
		Listen( Stage.FinishUpdate, 101, Draw, "TestGame's dev menu: drawing" );
	}

	public override void Dispose()
	{
		if ( Open ) Close();
		base.Dispose();
	}

	static bool IsGuerrilla => Edition.Ident is "rfg" or "rfgr";

	/// <summary>Fills the lists once the files are read.</summary>
	void ReadLists()
	{
		if ( !_vehiclesRead && VehicleData.Load() is { IsCompletedSuccessfully: true } vehicles )
		{
			_vehiclesRead = true;
			if ( vehicles.Result is { } list )
				foreach ( var data in list.Vehicles.Values.OrderBy( x => x.Class != "Automobile" ).ThenBy( x => x.Name ) )
					_vehicles.Rows.Add( (data.Name, data.Class != "Automobile") );
		}
		if ( !_weaponsRead && WeaponData.Load() is { IsCompletedSuccessfully: true } weapons )
		{
			_weaponsRead = true;
			if ( weapons.Result is { } list )
				foreach ( var data in list.Weapons.Values.OrderBy( x => x.Flag( "non-inventory" ) ).ThenBy( x => x.Name ) )
					_weapons.Rows.Add( (data.Name, data.Flag( "non-inventory" )) );
		}
	}

	void Keys()
	{
		if ( Scene.IsEditor || !IsGuerrilla ) return;
		ReadLists();
		var player = GuerrillaHud.Player( Scene );
		if ( UnlimitedAmmo && player.IsValid() ) KeepFull( player );
		if ( !Open )
		{
			if ( !Input.Pressed( "menu" ) || !player.IsValid() ) return;
			if ( Scene.GetSystem<GuerrillaMap>() is { Open: true } || Scene.GetSystem<WeaponCabinet>() is { Open: true } ) return;
			Show();
			GuerrillaMap.Hold();
			return;
		}
		if ( !player.IsValid() )
		{
			Close();
			return;
		}

		_heldFor += RealTime.Delta;
		bool close = Input.EscapePressed || Input.Pressed( "score" ) || Input.Pressed( "menu" );
		if ( _holding && Input.Released( "menu" ) )
		{
			_holding = false;
			if ( _heldFor > HoldToClose ) close = true;
		}
		Input.EscapePressed = false;

		var layout = new Layout();
		float wheel = Input.MouseWheel.y;
		if ( wheel != 0 )
		{
			if ( layout.VehicleList.IsInside( Mouse.Position ) ) Scroll( _vehicles, layout.VehicleList, -wheel );
			if ( layout.WeaponList.IsInside( Mouse.Position ) ) Scroll( _weapons, layout.WeaponList, -wheel );
		}
		string vehicle = null, weapon = null;
		bool toggle = false;
		if ( Input.Pressed( "attack1" ) )
		{
			toggle = layout.Unlimited.IsInside( Mouse.Position );
			vehicle = Under( _vehicles, layout.VehicleList )?.Name;
			weapon = Under( _weapons, layout.WeaponList )?.Name;
		}
		GuerrillaMap.Hold();

		if ( close )
		{
			Close();
			return;
		}
		if ( toggle )
		{
			UnlimitedAmmo = !UnlimitedAmmo;
			if ( UnlimitedAmmo ) KeepFull( player );
		}
		else if ( vehicle is not null )
		{
			// Closed first, so it is spawned in the game's own time
			Close();
			GuerrillaVehicle.Spawn( vehicle );
			Say( $"spawned {vehicle}" );
		}
		else if ( weapon is not null ) GiveWeapon( player, weapon );
	}

	void GiveWeapon( GuerrillaPlayer player, string name )
	{
		if ( Drives( player ) )
		{
			Say( "not while he drives" );
			return;
		}
		if ( player.GetComponent<PlayerWeapons>() is not { } weapons )
		{
			Say( "he has no weapons component" );
			return;
		}
		_ = weapons.Take( name );
		Say( $"gave {name}" );
	}

	/// <summary>Fills every weapon in his slots (<see cref="UnlimitedAmmo"/>); melee weapons and those without a magazine need none.</summary>
	static void KeepFull( GuerrillaPlayer player )
	{
		if ( player.GetComponent<PlayerWeapons>() is not { } weapons ) return;
		foreach ( var slot in weapons.Slots )
		{
			if ( slot.Endless ) continue;
			var data = slot.Data;
			slot.Magazine = data.Magazine;
			slot.Reserve = Math.Min( data.Reserve, data.Magazine * Math.Max( 0, data.Magazines - 1 ) );
		}
	}

	static bool Drives( GuerrillaPlayer player ) => player.GetComponent<VehicleDriver>() is { Drives: true };

	void Say( string text )
	{
		_said = text;
		_saidAt = RealTime.Now;
		Log.Info( $"dev menu: {text}" );
	}

	static void Scroll( Column column, Rect list, float rows )
	{
		float most = MathF.Max( 0, column.Rows.Count - list.Height / Layout.RowHeight );
		column.Scroll = (column.Scroll + rows * RowsPerNotch).Clamp( 0, most );
	}

	/// <summary>The row under the mouse, if any.</summary>
	static (string Name, bool Grey)? Under( Column column, Rect list )
	{
		if ( !list.IsInside( Mouse.Position ) ) return null;
		int row = (int)MathF.Floor( (Mouse.Position.y - list.Top) / Layout.RowHeight + column.Scroll );
		return row >= 0 && row < column.Rows.Count ? column.Rows[row] : null;
	}

	void Show()
	{
		Open = true;
		_holding = true;
		_heldFor = 0;
		_timeScaleWas = Scene.TimeScale;
		Scene.TimeScale = Paused;
		foreach ( var sound in GuerrillaSounds.Playing )
		{
			if ( !sound.Handle.IsValid() || sound.Handle.Paused ) continue;
			sound.Handle.Paused = true;
			_hushed.Add( sound );
		}
		_mouseWas = Mouse.Visibility;
		Mouse.Visibility = MouseVisibility.Visible;
	}

	void Close()
	{
		Open = false;
		Scene.TimeScale = _timeScaleWas;
		foreach ( var hushed in _hushed )
		{
			if ( !hushed.Handle.IsValid() ) continue;
			hushed.Handle.Paused = false;
			if ( !GuerrillaSounds.Playing.Contains( hushed ) ) GuerrillaSounds.Playing.Add( hushed );
		}
		_hushed.Clear();
		Mouse.Visibility = _mouseWas;
	}

	// ---- The screen ----

	/// <summary>Where everything is, in screen pixels: laid out for a screen 1080 high and scaled to the real one.</summary>
	readonly struct Layout
	{
		public static float Unit => Screen.Height / 1080f;
		public static float RowHeight => 26 * Unit;

		public readonly Rect Panel, VehicleHeading, VehicleList, WeaponHeading, WeaponList, Footer;

		/// <summary>The box Unlimited ammo with its words: a click on either changes it.</summary>
		public readonly Rect Unlimited;

		public Layout()
		{
			float u = Unit, pad = 20 * u;
			var size = new Vector2( MathF.Min( 1200 * u, Screen.Width * 0.94f ), MathF.Min( 900 * u, Screen.Height * 0.94f ) );
			Panel = new Rect( (Screen.Size - size) / 2, size );
			float top = Panel.Top + 70 * u, bottom = Panel.Bottom - 90 * u, width = (Panel.Width - pad * 3) / 2;
			VehicleHeading = new Rect( Panel.Left + pad, top, width, 34 * u );
			WeaponHeading = new Rect( Panel.Left + pad * 2 + width, top, width, 34 * u );
			VehicleList = new Rect( VehicleHeading.Left, VehicleHeading.Bottom + 6 * u, width, bottom - VehicleHeading.Bottom - 6 * u );
			WeaponList = new Rect( WeaponHeading.Left, WeaponHeading.Bottom + 6 * u, width, bottom - WeaponHeading.Bottom - 6 * u );
			Footer = new Rect( Panel.Left + pad, bottom + 10 * u, Panel.Width - pad * 2, Panel.Bottom - bottom - 20 * u );
			Unlimited = new Rect( Footer.Left, Footer.Top + Footer.Height / 2, 190 * u, Footer.Height / 2 );
		}
	}

	void Draw()
	{
		if ( !Open || Scene.IsEditor || !Scene.Camera.IsValid() ) return;
		var player = GuerrillaHud.Player( Scene );
		if ( !player.IsValid() ) return;
		var weapons = player.GetComponent<PlayerWeapons>();
		var layout = new Layout();
		float u = Layout.Unit;
		var painter = Scene.Camera.BeginHud();
		try
		{
			Fill( ref painter, layout.Panel, Back );
			Fill( ref painter, layout.Panel with { Height = 3 * u }, Edge );
			Text( ref painter, "DEV MENU", new Rect( layout.Panel.Left + 20 * u, layout.Panel.Top + 14 * u, 300 * u, 40 * u ), 30, Title );
			Text( ref painter, "TestGame's testing tool, not Guerrilla's.   Q, Esc or Tab: close.   Wheel: scroll.", new Rect( layout.Panel.Left + 220 * u, layout.Panel.Top + 14 * u, layout.Panel.Width - 240 * u, 40 * u ), 17, Dim );

			DrawColumn( ref painter, _vehicles, layout.VehicleHeading, layout.VehicleList, _vehiclesRead, "(not driven yet)", null );
			DrawColumn( ref painter, _weapons, layout.WeaponHeading, layout.WeaponList, _weaponsRead, "(not for the inventory)", weapons );

			var carried = weapons is null ? "none" : string.Join( ",  ", weapons.Slots.Select( x => x.Data.Name ) );
			Text( ref painter, $"Carried ({PlayerWeapons.Most} at most; a new one takes the place of the one in his hand, the sledgehammer stays): {carried}",
				layout.Footer with { Height = layout.Footer.Height / 2 }, 17, Row );
			DrawCheckbox( ref painter, layout.Unlimited, "Unlimited ammo", UnlimitedAmmo );
			if ( _said is not null && RealTime.Now - _saidAt < SaidFor )
				Text( ref painter, _said, new Rect( layout.Unlimited.Right + 20 * u, layout.Unlimited.Top, layout.Footer.Right - layout.Unlimited.Right - 20 * u, layout.Unlimited.Height ), 17, Carried );
		}
		finally
		{
			painter.Dispose();
		}
	}

	static void DrawColumn( ref Painter painter, Column column, Rect heading, Rect list, bool read, string greyNote, PlayerWeapons weapons )
	{
		float u = Layout.Unit, row = Layout.RowHeight;
		Text( ref painter, column.Heading, heading, 20, Title );
		Fill( ref painter, list, Color.Black.WithAlpha( 0.4f ) );
		if ( !read )
		{
			Text( ref painter, "reading the game's files...", list with { Height = row }, 17, Dim );
			return;
		}
		if ( column.Rows.Count == 0 )
		{
			Text( ref painter, "none: the mount has none", list with { Height = row }, 17, Dim );
			return;
		}
		var under = Under( column, list );
		using ( painter.Scope() )
		{
			painter.Clip( list, default );
			int first = (int)MathF.Floor( column.Scroll );
			for ( int n = first; n < column.Rows.Count; n++ )
			{
				float y = list.Top + (n - column.Scroll) * row;
				if ( y > list.Bottom ) break;
				var (name, grey) = column.Rows[n];
				var box = new Rect( list.Left, y, list.Width, row );
				if ( under is { } hovered && hovered.Name == name ) Fill( ref painter, box, Hover );
				bool carried = weapons is not null && weapons.Slots.Any( x => x.Data.Name == name );
				string shown = carried ? $"{name}   (carried)" : grey ? $"{name}   {greyNote}" : name;
				Text( ref painter, shown, new Rect( box.Left + 10 * u, box.Top, box.Width - 14 * u, box.Height ), 17, carried ? Carried : grey ? Dim : Row );
			}
		}
		// How far down the list is: a bar at its right
		float shownRows = list.Height / row;
		if ( column.Rows.Count > shownRows )
		{
			float part = shownRows / column.Rows.Count, at = column.Scroll / column.Rows.Count;
			Fill( ref painter, new Rect( list.Right - 4 * u, list.Top + at * list.Height, 4 * u, part * list.Height ), Edge.WithAlpha( 0.6f ) );
		}
	}

	/// <summary>A box to tick and its words, lit under the mouse.</summary>
	static void DrawCheckbox( ref Painter painter, Rect box, string words, bool on )
	{
		float u = Layout.Unit, side = 18 * u;
		if ( box.IsInside( Mouse.Position ) ) Fill( ref painter, box, Hover );
		var tick = new Rect( box.Left + 6 * u, box.Top + (box.Height - side) / 2, side, side );
		Fill( ref painter, tick, Edge );
		Fill( ref painter, new Rect( tick.Left + 2 * u, tick.Top + 2 * u, side - 4 * u, side - 4 * u ), Back );
		if ( on ) Fill( ref painter, new Rect( tick.Left + 5 * u, tick.Top + 5 * u, side - 10 * u, side - 10 * u ), Edge );
		Text( ref painter, words, new Rect( tick.Right + 8 * u, box.Top, box.Right - tick.Right - 8 * u, box.Height ), 17, on ? Carried : Row );
	}

	static void Fill( ref Painter painter, Rect box, Color colour )
	{
		using ( painter.Scope() )
		{
			painter.Fill = colour;
			painter.Rect( box, default );
		}
	}

	/// <summary>A line of text, left aligned and centred in its box's height; its size in pixels on a screen 1080 high.</summary>
	static void Text( ref Painter painter, string text, Rect box, float size, Color colour )
	{
		using ( painter.Scope() )
		{
			painter.TextStyle = TextStyle.Default.WithSize( size * Layout.Unit ).WithColor( colour ).WithAlignment( TextFlag.LeftCenter );
			painter.Text( text, box );
		}
	}
}
