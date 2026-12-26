function transfer(){
  const frame=document.querySelector('#reading-pane iframe');
  const doc=frame.contentDocument;
  // Use the sanitized, themed message for both clients. Do not copy coordinates,
  // line boxes, glyphs, screenshots, tracking links or live image URLs into Qt.
  const attrs=new Set('align valign width height color bgcolor colspan rowspan cellspacing cellpadding border size start type lang dir face nowrap'.split(' '));
  const rasters=[],imgs=[];
  let count=0;
  const safe=v=>v && v.length<=360 && !/(?:url|image|attr|element|var|calc|env|expression|paint|src)\s*\(|[@\\<>{}]|(?:[a-z]+:)?\/\/|[\x00-\x08]/i.test(v);
  const rules=[];
  function styles(list){
    for(const rule of list){
      if(rule.type===1){
        if(rule.selectorText.length<512&&!/[\\@{}:<>]/.test(rule.selectorText))rules.push(rule);
      }else if(rule.type===4&&doc.defaultView.matchMedia(rule.conditionText).matches)styles(rule.cssRules);
    }
  }
  for(const sheet of doc.styleSheets)styles(sheet.cssRules);
  const styleFor=node=>{
    const result={};
    const add=style=>{
      for(const key of style) {
        const val=style.getPropertyValue(key);
        if(key.length<35&&/^[a-z-]+$/.test(key)&&safe(val))result[key]=val;
      }
    }
    for(const rule of rules)if(node.matches(rule.selectorText))add(rule.style);
    add(node.style);
    return result;
  };
  function walk(node,level){
    if(node.nodeType===3)return node.textContent;
    if(node.nodeType!==1||level>75)return '';
    const t=node.localName;
    const a={};
    for(const {name,value} of node.attributes)if(attrs.has(name)&&safe(value))a[name]=value;
    const s=styleFor(node);
    count++;
    if(t==='img'){
      const src=node.getAttribute('src')||'';
      if(!node.naturalWidth||!node.naturalHeight||!/^data:image\/(png|jpeg|gif|webp);base64,/i.test(src)||src.length>9000000)return node.alt||'';
      let ref=rasters.indexOf(src);
      if(ref<0){ref=rasters.length;rasters.push(src)}
      imgs.push([ref,node.naturalWidth,node.naturalHeight]);
      return {t,a,s,ref,w:node.naturalWidth,h:node.naturalHeight};
    }
    return {t,a,s,c:[...node.childNodes].map(child=>walk(child,level+1)).filter(v=>v!=='')};
  }
  const nodes=walk(doc.body,0);
  const r=frame.getBoundingClientRect();
  return {nodes,rasters,imgs,elements:count,rasterCount:imgs.length,tables:doc.querySelectorAll('table').length,
    width:Math.round(r.width),height:Math.round(r.height),visibleWidth:doc.documentElement.scrollWidth,
    zoom:Math.round((Number(doc.body.style.zoom)||1)*100),words:doc.body.innerText.trim().split(/\s+/).length};
}
