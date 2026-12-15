export function editor(map,read,commit){
  const layer=document.getElementById("drag"), rect=document.getElementById("selection");
  let action;
  for(const dir of ["nw","n","ne","e","se","s","sw","w"]){
    const h=document.createElement("i");
    h.dataset.dir=dir;
    Object.assign(h.style,{left:dir.includes("w")?"0%":dir.includes("e")?"100%":"50%",
      top:dir.includes("n")?"0%":dir.includes("s")?"100%":"50%",cursor:dir+"-resize"});
    rect.append(h);
  }
  function paint([x,y,X,Y]){
    rect.hidden=false;
    Object.assign(rect.style,{left:Math.min(x,X)+"px",top:Math.min(y,Y)+"px",
      width:Math.abs(X-x)+"px",height:Math.abs(Y-y)+"px"});
  }
  function bounds(){
    return [read()[0],read()[2]].flatMap(p=>{
      const px=map.lngLatToContainer(new AMap.LngLat(...p));
      return [px.x,px.y];
    });
  }
  function sync(){
    if(action)return;
    layer.hidden=document.getElementById("mode").value!=="rect";
    if(!layer.hidden && read().length===4)paint(bounds());else rect.hidden=true;
  }
  for(const event of ["mapmove","zoomchange","resize","complete"])map.on(event,sync);
  const pos=e=>{
    const b=layer.getBoundingClientRect();
    return [Math.max(0,Math.min(b.width,e.clientX-b.left)),Math.max(0,Math.min(b.height,e.clientY-b.top))];
  };
  layer.onpointerdown=e=>{
    if(e.button || action)return;
    const [x,y]=pos(e),d=e.target===layer?"draw":e.target.dataset.dir||"move";
    action={d,x,y,b:d==="draw"?[x,y,x,y]:bounds(),id:e.pointerId};
    layer.setPointerCapture(e.pointerId);
    e.preventDefault();
  };
  layer.onpointermove=e=>{
    if(!action||action.id!==e.pointerId)return;
    const [a,b]=pos(e),{x,y,d,b:[l,t,r,f]}=action;
    const dx=a-x,dy=b-y;
    action.next=d==="draw"?[x,y,a,b]:d==="move"?[l+dx,t+dy,r+dx,f+dy]:
      [d.includes("w")?a:l,d.includes("n")?b:t,d.includes("e")?a:r,d.includes("s")?b:f];
    paint(action.next);
  };
  layer.onpointerup=e=>{
    if(!action||action.id!==e.pointerId)return;
    const next=action.next;action=null;
    if(next){
      const [x,y,X,Y]=next;
      if(Math.abs(X-x)>=10&&Math.abs(Y-y)>=10){
        const l=Math.min(x,X),r=Math.max(x,X),t=Math.min(y,Y),b=Math.max(y,Y);
        commit([[l,t],[r,t],[r,b],[l,b]].map(p=>{
          const q=map.containerToLngLat(new AMap.Pixel(...p));return [q.lng,q.lat];
        }));
      }
    }
    sync();
  };
  layer.onpointercancel=()=>{action=null;sync()};
  layer.onwheel=e=>{e.preventDefault();map.setZoom(map.getZoom()+(e.deltaY<0?1:-1))};
  sync();return sync;
}
