import test from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs/promises";
import vm from "node:vm";

test("native capacity bars show available station stock and actual vehicle cargo", async () => {
  const code = await fs.readFile(new URL("./bikeshareprototype.mjs", import.meta.url), "utf8");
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
  const code=await fs.readFile(new URL("./bikeshareprototype.mjs",import.meta.url),"utf8");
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
  const code=await fs.readFile(new URL("./bikeshareprototype.mjs",import.meta.url),"utf8");
  const context=vm.createContext({console,window:{React:{createElement:(type,props,...children)=>({type,props:props||{},children})}}});
  const mod=new vm.SourceTextModule(code,{context});await mod.link(()=>{});await mod.evaluate();let components={};
  mod.namespace.default({get:(path,name)=>name,extend:(path,name,apply)=>{components=apply(components);}});
  const render=components["Bikeshareprototype.BikeInventorySection"],destination={name:"Central station"};
  const delivery=render({kind:"vehicle",amount:3,capacity:8,status:"Delivering bikes",destination,destinationLabel:"Delivery destination"});
  assert.equal(delivery.children[2].props.left,"Status");assert.equal(delivery.children[2].props.right,"Delivering bikes");
  assert.equal(delivery.children[3].props.left,"Delivery destination");assert.equal(delivery.children[3].props.right.props.value,destination);
  const home=render({kind:"vehicle",amount:0,capacity:8,status:"Returning to depot",destination,destinationLabel:"Depot"});
  assert.equal(home.children[2].props.right,"Returning to depot");assert.equal(home.children[3].props.left,"Depot");
  const station=render({kind:"station",amount:3,capacity:30});assert.equal(station.children[2],false);
});
