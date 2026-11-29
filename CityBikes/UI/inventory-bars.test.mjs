import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs/promises";
import vm from "node:vm";

test("native capacity bars show available station stock and actual vehicle cargo", async () => {
  const code = await fs.readFile(new URL("./CityBikes.mjs", import.meta.url), "utf8");
  const createElement = (type, props, ...children) => ({type, props: props || {}, children});
  const context=vm.createContext({console,window:{React:{createElement}}});
  const mod = new vm.SourceTextModule(code,{context});
  await mod.link(name => {throw new Error("UI output must use the game-provided window externals: "+name);});await mod.evaluate();
  let components={existing: "keep"};
  const registry={get(path,name){return name;},extend(path,name,apply){assert.equal(name,"selectedInfoSectionComponents");components=apply(components);}};
  mod.namespace.default(registry);
  assert.equal(components.existing,"keep");
  const render=components["Bikeshareprototype.BikeInventorySection"];
  assert.equal(typeof render,"function");
  for(const [kind,amount,capacity,label] of [["station",22,28,"Bikes available"],["vehicle",5,8,"Bikes onboard"],["vehicle",32,200,"Bikes onboard"],["station",0,28,"Bikes available"]]) {
    const view=render({kind,amount,capacity});
    assert.equal(view.type,"InfoSection");
    assert.equal(view.children[0].type,"InfoRow");assert.equal(view.children[0].props.left,label);
    const bar=view.children[1];assert.equal(bar.type,"CapacityBar");assert.equal(bar.props.progress,amount);assert.equal(bar.props.max,capacity);assert.equal(bar.props.plain,true);
    assert.equal(bar.children[0],`${amount} / ${capacity} bikes`);
  }
});


test("rental inspector displays renter and home station without stale ownership", async () => {
  const code=await fs.readFile(new URL("./CityBikes.mjs",import.meta.url),"utf8");
  const context=vm.createContext({console,window:{React:{createElement:(type,props,...children)=>({type,props:props||{},children})}}});
  const mod=new vm.SourceTextModule(code,{context});await mod.link(()=>{});await mod.evaluate();
  let components={};
  mod.namespace.default({get:(path,name)=>name,extend:(path,name,apply)=>{components=apply(components);}});
  const render=components["Bikeshareprototype.SharedRentalSection"];
  assert.equal(typeof render,"function");
  const renter={name:"Sam Rider"},station={name:"Central Station"};
  const rented=render({renter,station,status:"Rented"});
  assert.equal(rented.children[0].props.left,"Owner");
  assert.equal(rented.children[0].props.right.type,"LocalizedEntityName");
  assert.equal(rented.children[0].props.right.props.value,renter);
  assert.equal(rented.children[1].props.left,"Home station");
  assert.equal(rented.children[1].props.right.props.value,station);
  const returned=render({renter:null,station,status:"Available"});
  assert.equal(returned.children[0].props.right,"Available");
  assert.equal(returned.children[2].props.right,"Available");
});


test("distribution inspector distinguishes delivery destination from depot return", async()=>{
  const code=await fs.readFile(new URL("./CityBikes.mjs",import.meta.url),"utf8");
  const context=vm.createContext({console,window:{React:{createElement:(type,props,...children)=>({type,props:props||{},children})}}});
  const mod=new vm.SourceTextModule(code,{context});await mod.link(()=>{});await mod.evaluate();let components={};
  mod.namespace.default({get:(path,name)=>name,extend:(path,name,apply)=>{components=apply(components);}});
  const render=components["Bikeshareprototype.BikeInventorySection"],destination={name:"Central station"};
  const delivery=render({kind:"vehicle",amount:3,capacity:8,status:"Delivering bikes",destination,destinationLabel:"Delivery destination"});
  assert.equal(delivery.children[2].props.left,"Status");assert.equal(delivery.children[2].props.right,"Delivering bikes");
  assert.equal(delivery.children[3].props.left,"Delivery destination");assert.equal(delivery.children[3].props.right.props.value,destination);
  const home=render({kind:"vehicle",amount:0,capacity:8,status:"Returning to depot",destination,destinationLabel:"Depot"});
  assert.equal(home.children[2].props.right,"Returning to depot");assert.equal(home.children[3].props.left,"Depot");
  const recovery={kind:"vehicle",destinationLabel:"Recovery location",destination:null,status:"Recovering cargo"};
  const location="Map position (X -2200, Z 3400)";
  assert.equal(render({...recovery,destinationText:location}).children[3].props.right,location);
  assert.equal(render(recovery).children[3].props.right,"Awaiting destination");
  const station=render({kind:"station",amount:3,capacity:30});assert.equal(station.children[2],false);
});


test("station split shows public racks and pending registration",async()=>{
  const code=await fs.readFile(new URL("./CityBikes.mjs",import.meta.url),"utf8");
  const context=vm.createContext({console,window:{React:{createElement:(type,props,...children)=>({type,props:props||{},children})}}});
  const mod=new vm.SourceTextModule(code,{context});await mod.link(()=>{});await mod.evaluate();let components={};
  mod.namespace.default({get:(path,name)=>name,extend:(path,name,apply)=>{components=apply(components);}});
  const render=components["Bikeshareprototype.BikeInventorySection"];
  const view=render({kind:"station",amount:400,capacity:400,publicParked:4,publicCapacity:52});
  assert.equal(view.children[4].props.left,"Public bicycle parking");
  assert.equal(view.children[5].props.progress,4);assert.equal(view.children[5].props.max,52);
  const pending=render({kind:"stationPending",amount:0,capacity:0,status:"Station initializing"});
  assert.equal(pending.children[0].props.left,"Bikes available");assert.equal(pending.children[2].props.right,"Station initializing");
});


test("aggregate parking hides only for a selected City Bikes station",async()=>{
  const code=await fs.readFile(new URL("./CityBikes.mjs",import.meta.url),"utf8");let selected=false;
  const createElement=(type,props,...children)=>({type,props:props||{},children});
  const api={bindValue:(group,name,initial)=>{assert.equal(group,"CityBikes");assert.ok(name==="stationParkingSplit"||name==="distributionVehicleStates");return {name};},useValue:binding=>binding.name==="stationParkingSplit"?selected:"{}"};
  const context=vm.createContext({console,window:{React:{createElement},"cs2/api":api}});
  const mod=new vm.SourceTextModule(code,{context});await mod.link(()=>{});await mod.evaluate();
  const native=()=>{};let components={"Game.UI.InGame.ParkingSection":native};
  mod.namespace.default({get:(path,name)=>name,extend:(path,name,apply)=>{if(name==="selectedInfoSectionComponents")components=apply(components);}});
  const render=components["Game.UI.InGame.ParkingSection"];
  assert.equal(render({capacity:10}).type,native); // normal parking building
  selected=true;assert.equal(render({capacity:452}),null); // selected shared station
  selected=false;assert.equal(render({capacity:50}).type,native); // later selection restores native section
});


test("native vehicle row uses verified City Bikes service state and preserves vehicle link data",async()=>{
  const code=await fs.readFile(new URL("./CityBikes.mjs",import.meta.url),"utf8");
  const createElement=(type,props,...children)=>({type,props:props||{},children});
  const bindings={stationParkingSplit:false,distributionVehicleStates:'{"123:4":"CityBikesDelivering"}'};
  const api={bindValue:(group,name)=>({name}),useValue:binding=>bindings[binding.name]};
  const context=vm.createContext({console,window:{React:{createElement},"cs2/api":api}});
  const mod=new vm.SourceTextModule(code,{context});await mod.link(()=>{});await mod.evaluate();
  const native=()=>{};let render;
  mod.namespace.default({get:(path,name)=>name,extend:(path,name,apply)=>{
    if(name==="VehicleItem")render=apply(native);
    else apply({});
  }});
  assert.equal(typeof render,"function");
  const entity={index:123,version:4},name={name:"City Bikes Distribution Van"};
  const vehicle={entity,name,stateKey:"Unknown",vehicleKey:"Vehicle"};
  const view=render({vehicle,extra:"keep"});
  assert.equal(view.type,native);assert.equal(view.props.vehicle.stateKey,"CityBikesDelivering");
  assert.equal(view.props.vehicle.entity,entity);assert.equal(view.props.vehicle.name,name);assert.equal(view.props.extra,"keep");
  assert.equal(vehicle.stateKey,"Unknown");
  const unrelated={...vehicle,entity:{index:555,version:4},stateKey:"EnRoute"};
  assert.equal(render({vehicle:unrelated}).props.vehicle,unrelated);
  bindings.distributionVehicleStates='{"123:5":"CityBikesCollecting"}';
  assert.equal(render({vehicle}).props.vehicle,vehicle,"A reused entity index with another version cannot claim this status");
  bindings.distributionVehicleStates="invalid";
  assert.equal(render({vehicle}).props.vehicle,vehicle,"A malformed binding must not break the native row");
});
