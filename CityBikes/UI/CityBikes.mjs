// Match the installed UI toolchain: React is a window external.
const { createElement } = window.React;

export default function register(registry) {
  const base="game-ui/game/components/selected-info-panel/";
  const InfoSection=registry.get(base+"shared-components/info-section/info-section.tsx","InfoSection");
  const InfoRow=registry.get(base+"shared-components/info-row/info-row.tsx","InfoRow");
  const CapacityBar=registry.get(base+"shared-components/capacity-bar/capacity-bar.tsx","CapacityBar");
  const BikeInventorySection=({kind,amount,capacity,status,destination,destinationLabel,destinationText,publicParked=0,publicCapacity=0}) => createElement(InfoSection,null,
    createElement(InfoRow,{left:kind!=="vehicle"?"Bikes available":"Bikes onboard"}),
    createElement(CapacityBar,{progress:amount,max:capacity,plain:true},`${amount} / ${capacity} bikes`),
    !!status&&createElement(InfoRow,{left:"Status",right:status}),
    kind==="vehicle"&&!!destinationLabel&&createElement(InfoRow,{left:destinationLabel,right:destination?createElement(LocalizedEntityName,{value:destination}):destinationText||"Awaiting destination"}),
    kind!=="vehicle"&&createElement(InfoRow,{left:"Public bicycle parking"}),
    kind!=="vehicle"&&createElement(CapacityBar,{progress:publicParked,max:publicCapacity,plain:true},`${publicParked} / ${publicCapacity} spaces`));
  const LocalizedEntityName=registry.get("game-ui/common/localization/localized-entity-name.tsx","LocalizedEntityName");
  const SharedRentalSection=({renter,station,status})=>createElement(InfoSection,null,
    createElement(InfoRow,{left:"Owner",right:renter?createElement(LocalizedEntityName,{value:renter}):"Available"}),
    createElement(InfoRow,{left:"Home station",right:station?createElement(LocalizedEntityName,{value:station}):"Station removed"}),
    createElement(InfoRow,{left:"Rental status",right:status}));
  const api=window["cs2/api"];
  const split=api?.bindValue("CityBikes","stationParkingSplit",false);
  registry.extend(base+"selected-info-sections/selected-info-sections.tsx","selectedInfoSectionComponents",current=>({
    ...current,
    ...(split&&current["Game.UI.InGame.ParkingSection"]?{"Game.UI.InGame.ParkingSection":props=>api.useValue(split)?null:createElement(current["Game.UI.InGame.ParkingSection"],props)}:{}),"Bikeshareprototype.BikeInventorySection":BikeInventorySection,
    "Bikeshareprototype.SharedRentalSection":SharedRentalSection
  }));
  if(api){
    const states=api.bindValue("CityBikes","distributionVehicleStates","{}");
    registry.extend(base+"selected-info-sections/shared-sections/vehicles-section/vehicles-section.tsx","VehicleItem",NativeVehicleItem=>props=>{
      const encoded=api.useValue(states);let values={};
      try{values=JSON.parse(encoded)||{};}catch{}
      const vehicle=props.vehicle,entity=vehicle?.entity;
      const status=entity&&values[`${entity.index}:${entity.version}`];
      return createElement(NativeVehicleItem,typeof status==="string"?{...props,vehicle:{...vehicle,stateKey:status}}:props);
    });
  }
  console.log("City Bikes inventory bars registered");
}
