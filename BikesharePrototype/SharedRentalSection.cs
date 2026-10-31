using Colossal.UI.Binding;
using Game.Citizens;
using Game.UI.InGame;
using Game.Vehicles;
using Unity.Entities;
namespace Bikeshareprototype;

// Display-only ownership: never replace native keeper/custodian components to label the UI.
public sealed partial class SharedRentalSection : InfoSectionBase
{
    private BikeshareProbeSystem _service=null!;
    private Entity _renter,_station;
    private string _status="";
    protected override string group=>"CityBikesRental";
    protected override void OnCreate()
    {
        base.OnCreate();_service=World.GetOrCreateSystemManaged<BikeshareProbeSystem>();
        m_InfoUISystem.AddMiddleSection(this);
    }
    protected override void Reset(){_renter=_station=Entity.Null;_status="";}
    protected override void OnUpdate()=>visible=_service.TryGetSharedRental(selectedEntity,out _renter,out _station,out _status);
    protected override void OnProcess(){}
    public override void OnWriteProperties(IJsonWriter writer)
    {
        writer.PropertyName("renter");if(_renter==Entity.Null)writer.WriteNull();else m_NameSystem.BindName(writer,_renter);
        writer.PropertyName("station");if(_station==Entity.Null)writer.WriteNull();else m_NameSystem.BindName(writer,_station);
        writer.PropertyName("status");writer.Write(_status);
    }
}
public partial class BikeshareProbeSystem
{
    internal bool TryGetSharedRental(Entity selected,out Entity renter,out Entity station,out string status)
    {
        renter=station=Entity.Null;status="";
        if(!Live(selected)||!EntityManager.HasComponent<PersonalCar>(selected))return false;
        foreach(var lease in _providerLeases.Values)
        {
            if(lease.Bike!=selected)continue;
            return SharedRentalDetails(lease,out renter,out station,out status);
        }
        return false;
    }
    private bool SharedRentalDetails(ProviderLease lease,out Entity renter,out Entity station,out string status)
    {
        renter=station=Entity.Null;status="";
        if(!Live(lease.Bike)||!EntityManager.HasComponent<PersonalCar>(lease.Bike))return false;
        var keeper=EntityManager.GetComponentData<PersonalCar>(lease.Bike).m_Keeper;
        if(keeper!=lease.Citizen&&keeper!=lease.Custodian)return false;
        if(Live(lease.Station.Building))station=lease.Station.Building;
        if(lease.ServiceState==0&&Live(lease.Citizen)&&keeper==lease.Citizen&&
            EntityManager.HasComponent<BicycleOwner>(keeper)&&EntityManager.GetComponentData<BicycleOwner>(keeper).m_Bicycle==lease.Bike)
            renter=lease.Citizen;
        status=renter!=Entity.Null?"Rented":lease.ServiceState==1?"Available":lease.ServiceState==2?"Awaiting collection":"In redistribution";
        return true;
    }

}
