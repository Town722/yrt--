import {editor} from "./selection.mjs";
const $ = id => document.getElementById(id);
const say = s => $("status").textContent = s;
let map, home, marks=[], roads=[], points=[], version=0;
const campus = zone => "中国石油大学华东古镇口校区"+zone+"区";
async function api(path, params={}) {
  const r = await fetch("/amap/"+path+"?"+new URLSearchParams(params),{headers:{"X-Patrol":"campus"},signal:AbortSignal.timeout(12000)});
  const d = await r.json();
  if(!r.ok) throw Error(d.error || "请使用 127.0.0.1 打开页面");
  return d;
}
async function run(fn) {
  const token=++version;
  say("查询中…");
  try { const apply=await fn(); if(token===version) apply(); }
  catch(e){if(token===version) say(e.message);}
}
function locate([name,pos]){
  clear();home=[name,pos];
  map.setZoomAndCenter(17,pos);
  say(name+"\n按住左键拖框");
}
function search(q){
  run(async()=>{
    const d=await api("search",{q});
    return ()=>{
      $("places").replaceChildren();
      if(!d.places.length) return say("未找到结果，请修改关键词");
      for(const place of d.places.slice(0,3)){
        const button=document.createElement("button");
        button.textContent=place[0];
        button.onclick=()=>{version++;locate(place)};
        $("places").append(button);
      }
      locate(d.places[0]);
    };
  });
}
const line=(path,color)=>new AMap.Polyline({path,strokeColor:color,strokeWeight:5,strokeOpacity:0.9,bubble:true});
let network=null, start=null, history=[], task=null, frame=0, car=null;
const mode=()=>$("mode").value;
const dot=(center,color,radius=6)=>new AMap.CircleMarker({center,radius,strokeColor:"#fff",strokeWeight:2,fillColor:color,fillOpacity:1,zIndex:160,bubble:true});
function label(position,text){
  return new AMap.Marker({position,content:'<div class="tag">'+text+'</div>',offset:new AMap.Pixel(-11,-12),bubble:true});
}
function snapshot(){history.push(structuredClone({points,start}));}
let station=null, pin=null, gpsID=0, sync=()=>{}, draft=[], additions=[], active=[];
function setStation(p,text){
  if(pin)map.remove(pin);
  station=p;
  pin=new AMap.Marker({position:p,content:'<div class="tag" style="background:#692fa0;width:68px">地面站</div>',offset:new AMap.Pixel(-34,-13),zIndex:250});
  map.add(pin);
  $("station").textContent=text+"\n"+p.map(v=>v.toFixed(6)).join(", ");
  const v=version;redraw();if(!home)version=v;
}
function gps(){
  const id=++gpsID;
  const fail=()=>{if(id===gpsID)$("station").textContent=station?"定位失败，保留之前的标记":"定位不可用，请允许定位或手动标记模拟站点"};
  $("station").textContent="正在获取浏览器位置…";
  if(!navigator.geolocation)return fail();
  navigator.geolocation.getCurrentPosition(async ({coords:c})=>{
    if(id!==gpsID)return;
    try{
      const {position}=await api("station",{a:[c.longitude,c.latitude]});
      if(id===gpsID)setStation(position,"浏览器定位 · 精度约 "+Math.ceil(c.accuracy)+" 米");
    }catch{fail()}
  },fail,{enableHighAccuracy:true,maximumAge:0,timeout:12000});
}
function redraw(){
  version++;task=null;cancelAnimationFrame(frame);
  if(car)map.remove(car);
  car=null;$("play").hidden=true;
  if(marks.length)map.remove(marks);
  marks=[];
  if(points.length>=3)marks.push(new AMap.Polygon({path:points,strokeColor:"#008563",fillColor:"#008563",fillOpacity:.06,bubble:true}));
  if(start)marks.push(dot(start,"#222",8));
  for(const path of additions)marks.push(line(path,"#996225"));
  if(draft.length>1)marks.push(line(draft,"#ff9d00"));
  draft.forEach(p=>marks.push(dot(p,"#ff9d00")));
  if(marks.length)map.add(marks);
  $("points").textContent=points.length>=3?"范围已选，可继续调整":points.length?"请继续点选":"";
  $("result").textContent="";$("trips").replaceChildren();
  $("detail").textContent="蓝线巡逻 · 绿虚线返航 · 红线需转场 · 橙点路口";
  say(points.length>=3?"已选范围，点击规划":"按住鼠标左键拖出巡逻范围");
  sync();
}
function clear(){
  points=[];start=null;history=[];draft=[];$("mode").value="rect";$("save").hidden=true;redraw();
}
function show(r){
  task=r;
  const extra=[];
  r.route.forEach((path,i)=>{
    const back=i>=r.return_index;
    const segment=line(path,back?(r.closed?"#00805a":"#818181"):"#185ec6");
    if(back)segment.setOptions({strokeStyle:"dashed",strokeWeight:4,zIndex:90});
    extra.push(segment);
  });
  for(const path of r.missing)extra.push(line(path,"#cc4433"));
  for(const p of r.junctions)extra.push(dot(p,"#ea790e",8));
  extra.push(label(r.route[0][0],"起"));
  map.add(extra);marks.push(...extra);
  say((r.degraded?"开放数据加载失败，仅规划补录道路\n":"")+"框内已知路段 "+r.count+" 条 · 路口 "+r.junctions.length+" 处\n"+(r.complete?"单次可覆盖已知路网":"分为 "+r.trips.length+" 个区域，需要转场"));
  $("result").textContent="已知道路 "+Math.round(r.total)+" 米 · 首次巡逻覆盖 "+(r.complete?100:Math.floor(1000*r.covered/r.total)/10)+"%\n"+
    (r.reason||"返航至地面站 "+Math.round(r.return_m)+" 米")+"\n"+(network?"仅按导入路网统计":"开放数据存在缺口，不代表实地全覆盖");
  active=r.closed?r.route:r.trips[0].route;
  $("play").hidden=false;$("play").textContent=r.closed?"播放巡逻和返航":"播放首段巡逻";
  for(const [i,t] of r.trips.entries()){
    if(!i)continue;
    const btn=document.createElement("button");btn.textContent="转场 "+i+" · "+Math.round(t.covered)+" 米";
    btn.onclick=()=>play(t.route);
    $("trips").append(btn);
  }
}
function inspect(p){
  run(async()=>{
    const d=await api("check",{a:p});
    return ()=>{
      const overlay=[dot(p,"#444"),...d.locations.map(q=>dot(q,"#823bb4",9))];
      marks.push(...overlay);map.add(overlay);
      const nearby=(task?.junctions||[]).map(q=>Math.hypot((q[0]-p[0])*90400,(q[1]-p[1])*111000)).filter(x=>x<=150);
      const local=task?(task.mode==="owned"?"路网路口":"路线分岔候选")+" "+nearby.length+" 处"+(nearby.length?"，最近约 "+Math.round(Math.min(...nearby))+" 米":""):"先规划可补查路线分岔";
      say((d.roadinters?"高德返回 "+d.roadinters+" 条路口记录":"高德未返回路口记录")+"\n"+local);
      $("detail").textContent=d.address+" · 查询半径 150 米";
    };
  });
}
function play(paths){
  if(!task)return;
  cancelAnimationFrame(frame);if(car)map.remove(car);
  const segments=[];let sum=0;
  for(const path of paths)for(let i=1;i<path.length;i++){
    const a=path[i-1],b=path[i],len=Math.hypot((a[0]-b[0])*90400,(a[1]-b[1])*111000);
    if(len)segments.push({a,b,len,end:sum+=len});
  }
  if(!segments.length)return;
  car=dot(segments[0].a,"#10263b",10);car.setOptions({zIndex:999});map.add(car);
  const t=performance.now();
  function tick(now){
    const d=sum*Math.min(1,(now-t)/30000);
    const s=segments.find(v=>v.end>=d)||segments.at(-1);
    car.setCenter(s.a.map((x,i)=>x+(s.b[i]-x)*(1-(s.end-d)/s.len)));
    if(d<sum)frame=requestAnimationFrame(tick);
  }
  frame=requestAnimationFrame(tick);
}
function bind(){
  $("east").onclick=()=>search(campus("东"));
  $("west").onclick=()=>search(campus("西"));
  $("find").onsubmit=e=>{e.preventDefault();search($("q").value)};
  $("reset").onclick=()=>{if(home)map.setZoomAndCenter(17,home[1])};
  $("clear").onclick=clear;
  $("undo").onclick=()=>{if(draft.length){draft.pop();redraw()}else if(mode()==="add"&&additions.length){additions.pop();redraw()}else if(history.length){({points,start}=history.pop());redraw()}};
  $("demo").onclick=()=>{
    clear();points=[[120.016,35.768],[120.022,35.768],[120.022,35.763],[120.016,35.763]];
    redraw();map.setFitView([marks[0]]);
  };
  sync=editor(map,()=>points,p=>{snapshot();points=p;redraw()});
  $("gps").onclick=gps;gps();
  $("mode").onchange=()=>{
    const m=mode();
    if(m==="zone"||m==="rect"&&points.length!==4){clear();$("mode").value=m}
    draft=[];$("save").hidden=m!=="add";sync();
    say($("mode").selectedOptions[0].textContent);
  };
  map.on("click",e=>{
    const p=[e.lnglat.getLng(),e.lnglat.getLat()];
    if(mode()==="check")return inspect(p);
    if(mode()==="manual"){gpsID++;return setStation(p,"手动模拟站点")}
    if(mode()==="add"){draft.push(p);redraw();say("已选 "+draft.length+" 个道路点，端点将吸附至 3 米内的已有道路");return}
    if(!["zone","start"].includes(mode()))return;
    snapshot();
    if(mode()==="start")start=p;else points.push(p);
    redraw();
  });
  $("save").onclick=()=>{
    if(draft.length<2)return say("请点选至少两个道路点");
    additions.push(draft);draft=[];redraw();say("已补录 "+additions.length+" 条，请导出保存");
  };
  $("export").onclick=()=>{
    const a=document.createElement("a");
    a.href=URL.createObjectURL(new Blob([JSON.stringify({source:"owned",crs:"GCJ-02",lines:[...(network?.lines||[]),...additions],at_grade:network?.at_grade===true})],{type:"application/json"}));
    a.download="patrol-roads.json";a.click();setTimeout(()=>URL.revokeObjectURL(a.href),1000);
  };
  $("play").onclick=()=>play(active);
  $("plan").onclick=async()=>{
    if(points.length<3)return say("请先框选巡逻区域");
    redraw();$("plan").disabled=true;
    try{await run(async()=>{
      const res=await fetch("/area",{method:"POST",headers:{"Content-Type":"application/json","X-Patrol":"campus"},
        body:JSON.stringify({polygon:points,start,network,station,additions}),signal:AbortSignal.timeout(75000)});
      const r=await res.json();if(!res.ok)throw Error(r.error||"规划失败");
      return ()=>show(r);
    })}finally{$("plan").disabled=false}
  };
  $("remove").onclick=()=>{
    if(roads.length)map.remove(roads);
    roads=[];network=null;additions=[];$("roads").value="";$("source").textContent="开放路网可能缺路。覆盖率仅按已知路段统计。";redraw();
  };

  $("roads").onchange=async e=>{
    const f=e.target.files[0]; if(!f)return;
    try{
      if(f.size>2000000)throw Error();
      const g=JSON.parse(await f.text());
      if(g.crs!=="GCJ-02" || g.source!=="owned" || !Array.isArray(g.lines) || !g.lines.length || g.lines.length>500)throw Error();
      const layer=g.lines.map(path=>{
        if(!Array.isArray(path)||path.length<2||path.length>500||!path.every(p=>Array.isArray(p)&&p.length===2&&p.every(Number.isFinite)&&p[0]>119&&p[0]<122&&p[1]>35&&p[1]<38))throw Error();
        return line(path,"#ac4a16");
      });
      if(roads.length)map.remove(roads);
      roads=layer;map.add(roads);map.setFitView(roads);
      network=g;additions=[];clear();$("source").textContent="全路段覆盖 · 已导入 "+roads.length+" 条道路，请框选";
    }catch{say("文件或坐标不符合自有路网格式，未替换图层")}
  };
}
async function boot(){
  const cfg=await api("config");
  if(!cfg.key)throw Error("未配置高德 JS Key 或安全密钥，请返回离线仿真");
  window._AMapSecurityConfig={serviceHost:location.origin+"/_AMapService"};
  await new Promise((ok,fail)=>{
    const s=document.createElement("script");
    s.src="https://webapi.amap.com/loader.js";s.onload=ok;s.onerror=fail;
    document.head.append(s);
  });
  const sdk=await AMapLoader.load({key:cfg.key,version:"2.0"});
  map=new sdk.Map("map",{viewMode:"2D",zoom:11,center:[120.05,35.78]});
  bind();
  if(cfg.web) search(campus("东")); else say("地图已初始化，检索需配置 Web 服务 Key");
}
Promise.race([boot(),new Promise((_,reject)=>setTimeout(()=>reject(Error("地图加载超时")),18000))])
  .catch(e=>say((e instanceof Error?e.message:"高德地图加载失败")+"，可返回离线仿真。"));

