// Match the installed UI toolchain: React is a window external.
const { createElement } = window.React;

export default function register(registry) {
  const base="game-ui/game/components/selected-info-panel/";
  const InfoSection=registry.get(base+"shared-components/info-section/info-section.tsx","InfoSection");
  const InfoRow=registry.get(base+"shared-components/info-row/info-row.tsx","InfoRow");
  const CapacityBar=registry.get(base+"shared-components/capacity-bar/capacity-bar.tsx","CapacityBar");
  const BikeInventorySection=({kind,amount,capacity,status,destination,destinationLabel}) => createElement(InfoSection,null,
    createElement(InfoRow,{left:kind==="station"?"Bikes available":"Bikes onboard"}),
    createElement(CapacityBar,{progress:amount,max:capacity,plain:true},`${amount} / ${capacity} bikes`),
    kind==="vehicle"&&!!status&&createElement(InfoRow,{left:"Status",right:status}),
    kind==="vehicle"&&!!destinationLabel&&createElement(InfoRow,{left:destinationLabel,right:destination?createElement(LocalizedEntityName,{value:destination}):"Awaiting destination"}));
  const LocalizedEntityName=registry.get("game-ui/common/localization/localized-entity-name.tsx","LocalizedEntityName");
  const SharedRentalSection=({renter,station,status})=>createElement(InfoSection,null,
    createElement(InfoRow,{left:"Owner",right:renter?createElement(LocalizedEntityName,{value:renter}):"Available"}),
    createElement(InfoRow,{left:"Home station",right:station?createElement(LocalizedEntityName,{value:station}):"Station removed"}),
    createElement(InfoRow,{left:"Rental status",right:status}));
  registry.extend(base+"selected-info-sections/selected-info-sections.tsx","selectedInfoSectionComponents",current=>({
    ...current,"Bikeshareprototype.BikeInventorySection":BikeInventorySection,
    "Bikeshareprototype.SharedRentalSection":SharedRentalSection
  }));
  console.log("City Bikes inventory bars registered");
}
