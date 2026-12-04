using GeoMod.Formats;

namespace GeoMod.Guerrilla;

/// <summary>Guerrilla's vehicles: their models (mount://rfg/vehicles/...) and the list of them for game code (mount://rfg/vehicles.txt).</summary>
public partial class GuerrillaMount
{
	/// <returns>How many vehicles there are.</returns>
	int AddVehicles( MountContext context )
	{
		List<Vehicle> vehicles;
		try
		{
			vehicles = VehicleTable.Read( ReadTable ).Where( x => HasFile( x.Mesh + ".ccar_pc" ) ).ToList();
		}
		catch ( Exception e )
		{
			Log.Warning( $"the vehicles: {e.Message}" );
			return 0;
		}

		var meshes = new HashSet<string>();
		foreach ( var vehicle in vehicles )
			if ( meshes.Add( vehicle.Mesh ) )
				context.Add( ResourceType.Model, $"vehicles/{vehicle.Mesh}", new VehicleLoader( vehicle.Mesh, vehicle.Value( "special_vehicle_type" ) ) );
		context.Add( ResourceType.Text, "vehicles.txt", new VehicleTextLoader( () => VehicleTable.Listing( ReadTable, vehicles ) ) );
		return vehicles.Count;
	}

	/// <summary>One of a vehicle's materials. Their colours are as dark as buildings'.</summary>
	public Material VehicleMaterial( string file, GameMaterial material ) => MaterialFor( Surface.Of( material ), file, Exposure );
}
