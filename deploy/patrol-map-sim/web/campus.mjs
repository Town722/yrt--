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
  say(name+"\n点选矩形两个对角，或选择多边形");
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
let network=null, start=null, stops=[], box=[], history=[], task=null, frame=0, car=null;
const mode=()=>$("mode").value;
const dot=(center,color,radius=6)=>new AMap.CircleMarker({center,radius,strokeColor:"#fff",strokeWeight:2,fillColor:color,fillOpacity:1,zIndex:160,bubble:true});
function label(position,text){
  return new AMap.Marker({position,content:'<div class="tag">'+text+'</div>',offset:new AMap.Pixel(-11,-12),bubble:true});
}
function snapshot(){history.push(structuredClone({points,box,start,stops}));}
function redraw(){
  version++;task=null;cancelAnimationFrame(frame);
  if(car) map.remove(car);
  car=null;$("play").hidden=true;
  if(marks.length)map.remove(marks);
  marks=[];
  if(points.length>=3)marks.push(new AMap.Polygon({path:points,strokeColor:"#008563",fillColor:"#008563",fillOpacity:.09,bubble:true}));
  for(const p of points)marks.push(dot(p,"#008563",5));
  if(start)marks.push(dot(start,"#222",8));
  stops.forEach((p,i)=>marks.push(label(p,i+1)));
  if(marks.length)map.add(marks);
  $("points").textContent=points.length>=3?"已框选 · "+points.length+" 个顶点":points.length?"请继续点选":"";
  $("result").textContent="";
  $("detail").textContent="蓝线为巡逻路线，橙点为分岔候选，紫点为高德路口。红线表示越界或未覆盖。";
  say(points.length>=3?"已选范围，点击生成路线": "在地图上点选矩形的两个对角");
}
function clear(){
  points=[];box=[];start=null;stops=[];history=[];$("mode").value="rect";redraw();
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
function show(r){
  task=r;
  const extra=[];
  const red=new Set((r.outside||[]).map(l=>JSON.stringify(l)));
  r.route.forEach((path,i)=>{
    const back=i>=r.return_index;
    const segment=line(path,red.has(JSON.stringify(path))?"#cc4433":back?"#00805a":"#185ec6");
    if(back)segment.setOptions({strokeStyle:"dashed",strokeWeight:4,zIndex:90});
    extra.push(segment);
  });
  for(const path of r.missing||[])extra.push(line(path,"#cc4433"));
  for(const p of r.junctions)extra.push(dot(p,"#ea790e",8));
  r.stops.forEach(([,p],i)=>extra.push(label(r.mode==="poi"?r.route[i][0]:p,i+1)));
  map.add(extra);marks.push(...extra);
  const owned=r.mode==="owned";
  say((r.closed?"闭环返航":"未形成区内闭环，禁止播放")+" · 约 "+Math.round(r.distance)+" 米\n"+
    (owned?"路网路口 ":"途经分岔候选 ")+r.junctions.length+" 处");
  $("result").textContent=owned?
    r.method+" · 区内路长覆盖 "+(100*r.covered/r.total).toFixed(1)+"%\n未连通 "+r.missing.length+" 段 · 仅按导入路网统计":
    "巡查顺序 · "+r.stops.length+" 个点位，括号为到道路的偏移\n"+
    r.stops.map(([n],i)=>(i+1)+"　"+n+"（"+r.offsets[i]+" m）").join("\n")+
    "\n"+(r.closed?"返回 1 号点":"越界 "+r.outside.length+" 段，最大接缝 "+r.gap.toFixed(1)+" m，请调整范围")+"\n仅统计本次路线分岔，未核实实际通行性。";
  $("result").textContent+="\n绿虚线 · "+(owned?"路网最短返航":"高德点到点参考返航")+" "+Math.round(r.return_m)+" 米";
  $("play").hidden=!r.closed;
}
function play(){
  if(!task?.closed)return;
  cancelAnimationFrame(frame);if(car)map.remove(car);
  const segments=[];let sum=0;
  for(const path of task.route)for(let i=1;i<path.length;i++){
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
  $("undo").onclick=()=>{if(history.length){({points,box,start,stops}=history.pop());redraw()}};
  $("demo").onclick=()=>{
    clear();points=[[120.016,35.768],[120.022,35.768],[120.022,35.763],[120.016,35.763]];
    redraw();map.setFitView([marks[0]]);
  };
  $("mode").onchange=()=>{
    if(["rect","zone"].includes(mode())){
      const m=mode();clear();$("mode").value=m;
      if(m==="zone")say("依次点击区界，至少三个顶点");
    }else say($("mode").selectedOptions[0].textContent);
  };
  map.on("click",e=>{
    const p=[e.lnglat.getLng(),e.lnglat.getLat()];
    if(mode()==="check")return inspect(p);
    if(mode()==="stops" && (network||stops.length>=6))return say("自选点仅用于地点模式，最多 6 个");
    snapshot();
    if(mode()==="rect"){
      if(points.length>=3){box=[];start=null;stops=[]}
      box.push(p);
      const [[x,y],[X,Y]=[]]=box;
      points=box.length===2?[[x,y],[X,y],[X,Y],[x,Y]]:[p];
    }else if(mode()==="start")start=p;
    else if(mode()==="stops")stops.push(p);
    else points.push(p);
    redraw();
  });
  $("play").onclick=play;
  $("plan").onclick=async()=>{
    if(points.length<3)return say("请先框选巡逻区域");
    redraw();$("plan").disabled=true;
    try{await run(async()=>{
      const res=await fetch("/area",{method:"POST",headers:{"Content-Type":"application/json","X-Patrol":"campus"},
        body:JSON.stringify({polygon:points,start,network,stops}),signal:AbortSignal.timeout(75000)});
      const r=await res.json();if(!res.ok)throw Error(r.error||"规划失败");
      return ()=>show(r);
    })}finally{$("plan").disabled=false}
  };
  $("remove").onclick=()=>{
    if(roads.length)map.remove(roads);
    roads=[];network=null;$("roads").value="";$("source").textContent="高德地点巡查 · 最多 6 处，不保证全路段覆盖";redraw();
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
      network=g;clear();$("source").textContent="全路段覆盖 · 已导入 "+roads.length+" 条道路，请框选";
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

