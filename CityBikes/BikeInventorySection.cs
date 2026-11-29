using Colossal.UI.Binding;
using Game.UI.InGame;
using Unity.Entities;
namespace Bikeshareprototype;

// SelectedInfoUISystem owns refresh and serialization; this section never mutates simulation state.
public sealed partial class BikeInventorySection : InfoSectionBase
{
    private BikeshareProbeSystem _service=null!;
    private string _kind="";
    private int _amount,_capacity,_publicParked,_publicCapacity;
    private ValueBinding<bool> _parkingSplit=null!;
    private ValueBinding<string> _vehicleStates=null!;
    private string _status="",_destinationLabel="",_destinationText="";
    private Entity _destination;
    protected override string group=>"CityBikesInventory";
    protected override void OnCreate()
    {
        base.OnCreate();
        _service=World.GetOrCreateSystemManaged<BikeshareProbeSystem>();
        m_InfoUISystem.AddMiddleSection(this);
        AddBinding(_parkingSplit=new ValueBinding<bool>("CityBikes","stationParkingSplit",false));
        AddBinding(_vehicleStates=new ValueBinding<string>("CityBikes","distributionVehicleStates","{}"));
    }
    protected override void Reset(){_kind=_status=_destinationLabel=_destinationText="";_destination=Entity.Null;_amount=_capacity=_publicParked=_publicCapacity=0;_parkingSplit?.Update(false);_vehicleStates?.Update("{}");}
    protected override void OnUpdate()
    {
        visible=_service.TryGetBikeInventory(selectedEntity,out _kind,out _amount,out _capacity);
        _status=_destinationLabel=_destinationText="";_destination=Entity.Null;
        _publicParked=_publicCapacity=0;
        var station=visible&&(_kind=="station"||_kind=="stationPending");
        _parkingSplit.Update(station);
        _vehicleStates.Update(station?_service.StationVehicleStatesJson(selectedEntity):"{}");
        if(station)
        {
            var parking=_service.StationParking(selectedEntity);_publicParked=parking.PublicParked;_publicCapacity=parking.PublicCapacity;
            if(_kind=="stationPending")_status="Station initializing";
        }
        if(visible&&_kind=="vehicle")_service.DistributionInspector(selectedEntity,out _status,out _destination,out _destinationLabel,out _destinationText);
    }
    protected override void OnProcess(){}
    public override void OnWriteProperties(IJsonWriter writer)
    {
        writer.PropertyName("publicParked");writer.Write(_publicParked);
        writer.PropertyName("publicCapacity");writer.Write(_publicCapacity);
        writer.PropertyName("status");writer.Write(_status);
        writer.PropertyName("destinationLabel");writer.Write(_destinationLabel);
        writer.PropertyName("destinationText");writer.Write(_destinationText);
        writer.PropertyName("destination");if(_destination==Entity.Null)writer.WriteNull();else m_NameSystem.BindName(writer,_destination);
        writer.PropertyName("kind");writer.Write(_kind);
        writer.PropertyName("amount");writer.Write(_amount);
        writer.PropertyName("capacity");writer.Write(_capacity);
    }
}
