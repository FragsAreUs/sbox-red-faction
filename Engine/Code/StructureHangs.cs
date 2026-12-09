namespace RedFaction;

public sealed partial class Structure
{
	/// <summary>Nothing holds it to the world (<see cref="WorldBuilding.Hangs"/>): what stands is looked at again, so it all comes loose.</summary>
	public void Unhold()
	{
		_broken.Add( 0 );
		Touched = true;
	}
}
