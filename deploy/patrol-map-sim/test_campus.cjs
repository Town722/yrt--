// Explicit live smoke test. Uses a small number of AMap requests.
const { chromium } = require("playwright");
const assert = require("node:assert/strict");
(async()=>{
 const b=await chromium.launch({channel:"msedge"});
 try {
  const p=await b.newPage();
  const errors=[];
  p.on("pageerror",e=>errors.push(e.name));
  p.setDefaultTimeout(18000);
  await p.goto("http://127.0.0.1:8765/campus.html");
  const status=p.locator("#status");
  await status.filter({hasText:"东区"}).waitFor();
  await p.click("#west");
  await status.filter({hasText:"西区"}).waitFor();
  await p.waitForTimeout(1200);
  async function point(x,y){
    await p.mouse.click(x,y);
    await p.waitForTimeout(550);
  }
  await point(760,340);await point(960,420);
  await p.click("#walk");
  await status.filter({hasText:"步行参考"}).waitFor();
  await p.click("#check");
  await status.filter({hasText:"150 米内"}).waitFor();
  await p.selectOption("#mode","zone");
  await point(700,260);await point(980,320);await point(820,500);
  assert.match(await p.innerText("#points"),/^3 点/);
  await p.click("#undo");
  assert.match(await p.innerText("#points"),/^2 点/);
  await p.setInputFiles("#roads",{name:"wrong.json",mimeType:"application/json",buffer:Buffer.from('{"crs":"LOCAL_ENU_M"}')});
  await status.filter({hasText:"未替换"}).waitFor();
  assert.deepEqual(errors,[]);
  console.log("PASS east, west, walk, reverse, polygon, undo, CRS rejection");
 } finally {await b.close()}
})().catch(()=>{console.error("Live campus check failed");process.exitCode=1});
