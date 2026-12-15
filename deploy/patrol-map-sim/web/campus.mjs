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
  home=[name,pos];
  map.setZoomAndCenter(17,pos);
  say(name+"\n点击地图标注核验点");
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
const line=(path,color)=>new AMap.Polyline({path,strokeColor:color,strokeWeight:5,strokeOpacity:0.9});
function draw(){
  version++;
  if(marks.length) map.remove(marks);
  marks=points.map((position,i)=>new AMap.CircleMarker({center:position,radius:7,strokeColor:"#fff",strokeWeight:2,fillColor:i?"#d76221":"#008563",fillOpacity:1,zIndex:150}));
  if($("mode").value==="zone" && points.length>=3)
    marks.push(new AMap.Polygon({path:points,strokeColor:"#008563",fillColor:"#008563",fillOpacity:0.16}));
  else if(points.length>=2) marks.push(line(points,"#17846b"));
  if(marks.length) map.add(marks);
  $("points").textContent=points.length?points.length+" 点 · "+points.at(-1).map(v=>v.toFixed(6)).join(", "):"";
  $("detail").textContent="步行路线只供参考，路口数为零不代表没有路口。";
  say(points.length?"标注已更新 · GCJ-02":"请点击地图选点");
}
function bind(){
  $("east").onclick=()=>search(campus("东"));
  $("west").onclick=()=>search(campus("西"));
  $("find").onsubmit=e=>{e.preventDefault();search($("q").value)};
  $("reset").onclick=()=>{version++;if(home)locate(home);else search(campus("东"))};
  map.on("click",e=>{
    if($("mode").value==="walk" && points.length===2) points=[];
    points.push([e.lnglat.getLng(),e.lnglat.getLat()]);
    draw();
  });
  $("undo").onclick=()=>{points.pop();draw()};
  $("mode").onchange=$("clear").onclick=()=>{points=[];draw()};
  $("walk").onclick=()=>{
    if(points.length!==2 || $("mode").value!=="walk")return say("请在步行模式点选两个位置");
    run(async()=>{
      const d=await api("walk",{a:points[0],b:points[1]});
      return ()=>{
        draw();
        if(!d.line.length)return say("查询成功，未返回可用路线");
        const path=line(d.line,"#215ed5");
        marks.push(path);map.add(path);map.setFitView([path]);
        say("步行参考 "+d.distance+" 米 · "+d.code);
      };
    });
  };
  $("check").onclick=()=>{
    if(!points.length)return say("请先点选位置");
    run(async()=>{
      const d=await api("check",{a:points.at(-1)});
      return ()=>{
        say("150 米内 · 道路 "+d.roads+" 条 · 路口 "+d.roadinters+" 个 · "+d.code);
        $("detail").textContent=d.address+"。返回数量不能证明路网完整。";
      };
    });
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
      $("count").textContent="已显示 "+roads.length+" 条自有道路";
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

