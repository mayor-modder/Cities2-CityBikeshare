using Colossal.UI.Binding;
using Game.UI.InGame;
using Unity.Entities;
namespace Bikeshareprototype;

// SelectedInfoUISystem owns refresh and serialization; this section never mutates simulation state.
public sealed partial class BikeInventorySection : InfoSectionBase
{
    private BikeshareProbeSystem _service=null!;
    private string _kind="";
    private int _amount,_capacity;
    private string _status="",_destinationLabel="";
    private Entity _destination;
    protected override string group=>"CityBikesInventory";
    protected override void OnCreate()
    {
        base.OnCreate();
        _service=World.GetOrCreateSystemManaged<BikeshareProbeSystem>();
        m_InfoUISystem.AddMiddleSection(this);
    }
    protected override void Reset(){_kind=_status=_destinationLabel="";_destination=Entity.Null;_amount=_capacity=0;}
    protected override void OnUpdate()
    {
        visible=_service.TryGetBikeInventory(selectedEntity,out _kind,out _amount,out _capacity);
        _status=_destinationLabel="";_destination=Entity.Null;
        if(visible&&_kind=="vehicle")_service.DistributionInspector(selectedEntity,out _status,out _destination,out _destinationLabel);
    }
    protected override void OnProcess(){}
    public override void OnWriteProperties(IJsonWriter writer)
    {
        writer.PropertyName("status");writer.Write(_status);
        writer.PropertyName("destinationLabel");writer.Write(_destinationLabel);
        writer.PropertyName("destination");if(_destination==Entity.Null)writer.WriteNull();else m_NameSystem.BindName(writer,_destination);
        writer.PropertyName("kind");writer.Write(_kind);
        writer.PropertyName("amount");writer.Write(_amount);
        writer.PropertyName("capacity");writer.Write(_capacity);
    }
}
