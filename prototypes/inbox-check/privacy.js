function protect(names){
  const s=document.querySelector('#reading-pane .content-scroll');
  if(s)s.scrollTop=0;
  const d=document.querySelector('iframe').contentDocument;
  const cleanups=names.filter(name=>name.length>=3).sort((a,b)=>b.length-a.length);
  let n=0;
  const hide=txt=>{
    let str=txt.replace(/\b[^\s<>()@]+@[^\s<>()@]+\.[a-zA-Z]{2,}\b/gu,'[email]')
      .replace(/https?:\/\/\S{40,}/gi,'[link]');
    for(const name of cleanups){
      const safe=name.replace(/[.*+?^$()|[\]\\]/g,'\\$&');
      str=str.replace(new RegExp(safe,'giu'),'[reader]');
    }
    if(str!==txt)n++;
    return str;
  };
  const tree=d.createTreeWalker(d.body,NodeFilter.SHOW_TEXT);
  while(tree.nextNode()){
    const text=tree.currentNode;
    const safe=hide(text.nodeValue);
    if(safe!==text.nodeValue)text.nodeValue=safe;
  }
  for(const img of d.images)if(img.alt)img.alt=hide(img.alt);
  return n;
}
