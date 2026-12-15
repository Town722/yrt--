const {chromium}=require('playwright');
const assert=require('node:assert/strict');
(async()=>{
 const browser=await chromium.launch({channel:'msedge'});
 try{
 const p=await browser.newPage({permissions:['geolocation'],geolocation:{longitude:120.015,latitude:35.765,accuracy:5}});
 p.on('pageerror',e=>console.log(e.name));
 p.setDefaultTimeout(16000);
 await p.goto('http://127.0.0.1:8765/campus.html');
 await p.locator('#station').filter({hasText:'精度'}).waitFor();
 await p.click('#west');
 await p.waitForTimeout(1500);
 async function drag(x,y,u,v){
   await p.mouse.move(x,y);await p.mouse.down();await p.mouse.move(u,v,{steps:8});await p.mouse.up();
 }
 await drag(520,180,950,470);
 const rect=()=>p.locator('#selection').boundingBox();
 let r=await rect();
 console.log('draw',r);assert.ok(r.width>420);
 await drag(730,300,780,340);
 let moved=await rect();console.log('move',moved);assert.ok(moved.x-r.x>45);
 const handle=await p.locator('[data-dir=se]').boundingBox();
 await drag(handle.x+6,handle.y+6,1090,590);
 console.log('resize',await rect());assert.ok((await rect()).width>500);
 await p.click('#demo');
 const res=p.waitForResponse(r=>r.url().endsWith('/area'),{timeout:60000});
 await p.click('#plan');
 const d=await (await res).json();
 console.log(d.error||{count:d.count,parts:d.trips.length,closed:d.closed,reason:d.reason});
 assert.ok(d.station && d.count>0 && d.trips.reduce((n,t)=>n+t.count,0)===d.count);
 await p.click('#play');await p.waitForTimeout(500);
 console.log('PASS');
 }finally{await browser.close()}
})().catch(e=>{console.error(e.name,e.message.split('\n')[0].slice(0,100));process.exitCode=1});
