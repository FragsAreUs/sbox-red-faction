using System.Globalization;

namespace RedFaction;

/// <summary>
/// A zone's dynamic links between its buildings, from the mount's listing of its objects (zones/&lt;zone&gt;.objects, ZoneObjects.Listing):
/// each rfg_mover's "dynamic_links" (rfg_mover::serialize 0x725DE0), every link it is in, 20 bytes each (rfg_dynamic_link, Guerrilla's PDB):
/// shape_key[2] (u16: the piece in each mover; 0xFFFF the whole of it), anchor_depth[2] (u16), mover_handle[2] (u32) and yield_limit (u32: an
/// area in 22.10 fixed point, its top bit set once worked out: rfg_mover_process_dynamic_link 0x72E781). Checked over all 270 of Guerrilla's
/// zones: 5,864 of its 22,963 movers have links, always a multiple of 20 bytes.
/// </summary>
public static class ZoneLinks
{
	/// <summary>A piece held up by another building's: the one nearer the ground holds (the lower anchor_depth, rfg_dyn_link_get_state 0x724250).</summary>
	/// <param name="Area">How much it holds: the link's area, in square metres.</param>
	public readonly record struct Link( int Piece, uint By, int ByPiece, float Area );

	const int Whole = 0xFFFF;

	/// <summary>
	/// The links that hold up each building's pieces, by the building's handle (ZoneData.Thing.Handle), as the links name movers. Not by uid:
	/// that is which object of its file a mover is, and many share it (83 of terr01_03_12's 167 movers have A1DF327E).
	/// </summary>
	public static Dictionary<uint, List<Link>> Read( string listing )
	{
		var movers = new HashSet<uint>();
		var records = new HashSet<(uint, uint, int, int, int, int, uint)>();
		uint handle = 0;
		bool mover = false;
		foreach ( var line in listing.Split( '\n' ) )
		{
			if ( !line.StartsWith( '\t' ) )
			{
				var words = line.Split( ' ', 3 );
				mover = words[0] == "rfg_mover";
				if ( mover && (words.Length < 2 || !uint.TryParse( words[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out handle )) ) mover = false;
				if ( mover ) movers.Add( handle );
				continue;
			}
			if ( !mover ) continue;
			// A property: its name, its type, its value (hex for what isn't text)
			var parts = line.Substring( 1 ).TrimEnd( '\r' ).Split( ' ', 3 );
			if ( parts.Length < 3 ) continue;
			if ( parts[0] != "dynamic_links" || parts[2].Length % 40 != 0 ) continue;
			var bytes = Convert.FromHexString( parts[2] );
			for ( int at = 0; at + 20 <= bytes.Length; at += 20 )
			{
				int key0 = BitConverter.ToUInt16( bytes, at ), key1 = BitConverter.ToUInt16( bytes, at + 2 );
				int depth0 = BitConverter.ToUInt16( bytes, at + 4 ), depth1 = BitConverter.ToUInt16( bytes, at + 6 );
				uint mover0 = BitConverter.ToUInt32( bytes, at + 8 ), mover1 = BitConverter.ToUInt32( bytes, at + 12 );
				uint yield = BitConverter.ToUInt32( bytes, at + 16 ) & 0x7FFFFFFF;
				records.Add( (mover0, mover1, key0, key1, depth0, depth1, yield) );
			}
		}
		var links = new Dictionary<uint, List<Link>>();
		foreach ( var (mover0, mover1, key0, key1, depth0, depth1, yield) in records )
		{
			if ( depth0 == depth1 || !movers.Contains( mover0 ) || !movers.Contains( mover1 ) ) continue;
			// The deeper end is held; equal depths hold neither (NEUTRAL)
			var (held, piece, by, byPiece) = depth0 > depth1 ? (mover0, key0, mover1, key1) : (mover1, key1, mover0, key0);
			if ( piece == Whole ) continue;
			if ( !links.TryGetValue( held, out var list ) ) links[held] = list = new();
			list.Add( new Link( piece, by, byPiece == Whole ? -1 : byPiece, yield / 1024f ) );
		}
		return links;
	}

	/// <summary>
	/// The pieces each building holds on to the world by, by its handle: its "world_anchors", u16 piece numbers (rfg_mover::serialize 0x725DE0
	/// keeps them, rfg_mover::decompress_state 0x73C3F0 anchors each with rfg_destroyable_shape::create_world_anchor). A building without them
	/// finds its anchors as it loads (rfg_mover::find_anchor_points 0x726540). Checked over Guerrilla's 41 zones with ground: 12,027 movers list
	/// 114,470, all of them pieces they have, 99.4% within half a metre of the ground; 4,516 list none.
	/// </summary>
	public static Dictionary<uint, int[]> Anchors( string listing )
	{
		var anchors = new Dictionary<uint, int[]>();
		uint handle = 0;
		bool mover = false;
		foreach ( var line in listing.Split( '\n' ) )
		{
			if ( !line.StartsWith( '\t' ) )
			{
				var words = line.Split( ' ', 3 );
				mover = words[0] == "rfg_mover" && words.Length >= 2 && uint.TryParse( words[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out handle );
				continue;
			}
			if ( !mover ) continue;
			var parts = line.Substring( 1 ).TrimEnd( '\r' ).Split( ' ', 3 );
			if ( parts.Length < 3 || parts[0] != "world_anchors" || parts[2].Length % 4 != 0 ) continue;
			var bytes = Convert.FromHexString( parts[2] );
			anchors[handle] = Enumerable.Range( 0, bytes.Length / 2 ).Select( x => (int)BitConverter.ToUInt16( bytes, x * 2 ) ).ToArray();
		}
		return anchors;
	}

	/// <summary>What each building is in gameplay_properties.xtbl (its gameplay_props), by its handle.</summary>
	public static Dictionary<uint, string> Uses( string listing )
	{
		var uses = new Dictionary<uint, string>();
		string use = null;
		uint handle = 0;
		bool mover = false;
		foreach ( var line in listing.Split( '\n' ) )
		{
			if ( !line.StartsWith( '\t' ) )
			{
				if ( mover && use is not null ) uses[handle] = use;
				var words = line.Split( ' ', 3 );
				mover = words[0] == "rfg_mover" && words.Length >= 2 && uint.TryParse( words[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out handle );
				use = null;
				continue;
			}
			if ( !mover ) continue;
			var parts = line.Substring( 1 ).TrimEnd( '\r' ).Split( ' ', 3 );
			if ( parts.Length == 3 && parts[0] == "gameplay_props" ) use = parts[2].Trim();
		}
		if ( mover && use is not null ) uses[handle] = use;
		return uses;
	}
}
