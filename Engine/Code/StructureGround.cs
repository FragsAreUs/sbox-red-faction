namespace RedFaction;

public sealed partial class Structure
{
	/// <summary>
	/// The ground went from under some of what stands, as a crater dug under it: those pieces no longer hold on to it. Settle then sets loose
	/// what that leaves with nothing leading to the ground. Returns how many let go.
	/// </summary>
	/// <param name="lost">Whether a piece's box, in the building's own places, lost its ground.</param>
	public int LetGo( Func<BBox, bool> lost )
	{
		int many = 0;
		for ( int n = 0; n < _part.Length; n++ )
		{
			if ( _part[n] != 0 || !_anchored[n] || !lost( File.Pieces[n].Box ) ) continue;
			_anchored[n] = false;
			many++;
		}
		if ( many > 0 )
		{
			Touched = true;
			_broken.Add( 0 );
		}
		return many;
	}
}
