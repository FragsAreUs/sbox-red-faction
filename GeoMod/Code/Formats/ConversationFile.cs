namespace GeoMod.Formats;

/// <summary>A line of a conversation: who says it and which line it is (Wwise's ids of their names), and the pause before it.</summary>
/// <param name="Pause">In milliseconds; less than 0 when it starts before the line before it ends.</param>
public readonly record struct ConversationLine( uint Persona, uint Line, int Pause );

/// <summary>
/// One of Armageddon's conversations (.ctdg_pc, in sounds.vpp_pc): who says which of their voice lines, in what order. The lines themselves are in
/// its Wwise sound banks, which the mount doesn't read yet.
/// </summary>
/// <remarks>"DCAV", 1, its name (32 bytes), how many lines (the game plays 1 to 30), then 12 bytes a line: persona, line, pause.</remarks>
public sealed class ConversationFile
{
	const uint Magic = 0x56414344;

	public string Name { get; }
	public List<ConversationLine> Lines { get; } = new();

	public ConversationFile( byte[] b )
	{
		if ( Bytes.U32( b, 0 ) != Magic || Bytes.I32( b, 4 ) != 1 ) throw new InvalidDataException( "not a conversation (version 1)" );
		Name = Bytes.Name( b, 8, 32 );
		int count = Bytes.I32( b, 0x28 );
		if ( count < 0 || 0x2C + count * 12L > b.Length ) throw new InvalidDataException( $"{count} lines don't fit" );
		for ( int k = 0; k < count; k++ )
		{
			int at = 0x2C + k * 12;
			Lines.Add( new ConversationLine( Bytes.U32( b, at ), Bytes.U32( b, at + 4 ), Bytes.I32( b, at + 8 ) ) );
		}
	}
}
