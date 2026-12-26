import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath,pathToFileURL} from 'node:url';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {chromium} from '@playwright/test';
const root=path.dirname(fileURLToPath(import.meta.url));
const folder=path.resolve(root,'../../artifacts/inbox-comparison');
const fontfile=name=>path.join(root,'../rust-letter/assets/fonts',name);
const base64=f=>fs.readFileSync(f).toString('base64');
const read=name=>JSON.parse(fs.readFileSync(path.join(folder,name+'.json'),'utf8'));
const vpn=read('vpn');
assert(vpn.length>0 && vpn.every(b=>b.exit===0 && b.connected && b.tcp.length===1 && b.tcp[0]==='vpn'));
const totals={requests:vpn.reduce((s,b)=>s+b.newUrls,0),images:vpn.reduce((s,b)=>s+b.newImages,0),batches:vpn.length};
const cards={},lookup={},png=[],hashes=new Map();
const modes=['dark','light','compact-dark','compact-light'];
const groups=['current','raw','flow'];
let engine;
for(const mode of modes){
 const file=read(mode+'-source');
 assert.equal(file.external,0);
 assert.equal(file.attempts,0);
 assert.equal(file.version,'0.6.9');
 assert.match(file.engine,/^[0-9.]+$/);
 engine=file.engine;
 for(const current of file.items){
   const key=mode+'-'+current.id;
   assert.equal(current.width,mode.startsWith("compact")?488:560);
   assert.equal(current.width,current.pixelsWide);
   assert.equal(current.inline,current.images.available);
   assert.equal(current.images.available,5);
   assert.equal(current.images.requested,6);
   assert.equal(current.zoom,100);
   if(current.id!==4)assert.equal(current.images.poster,false);
   const raw=read(key+'-raw'),flow=read(key+'-flow');
   for(const qt of [raw,flow]){
       assert.equal(qt.received,current.inline);
       assert.equal(qt.used,current.inline);
       assert.equal(qt.decoded,current.inline);
       assert.equal(qt.failed,0);
   }
   assert.equal(flow.width,current.width);
   assert.equal(flow.sizes.length,6);
   for(const size of flow.sizes){
      assert.equal(size.images,current.inline);
      assert.equal(size.overlaps,0);
      assert.equal(size.outside,0);
   }
   cards[key]={current,raw,flow};
   for(const id of groups)for(const part of ['','-window']){
      const img=key+'-'+id+part;
      const payload=fs.readFileSync(path.join(folder,img+'.png'));
      const expected=part?(mode.startsWith("compact")?[1200,800]:[1440,900]):[current.width,cards[key][id].height];
      assert.deepEqual([payload.readUInt32BE(16),payload.readUInt32BE(20)],expected,img);
      const hash=createHash('sha256').update(payload).digest('hex');
      if(!hashes.has(hash)){
         hashes.set(hash,png.length);
         png.push(payload.toString('base64'));
      }
      lookup[img]=hashes.get(hash);
   }
 }
 for(const id of groups)assert.equal(lookup[mode+'-2-'+id],lookup[mode+'-3-'+id],"second video copy differs");
}
assert.equal(Object.keys(lookup).length,96);
const bundle={lookup,png,totals,stats:cards};
const report=fs.readFileSync(path.join(root,'compare.html'),'utf8')
 .replace('%%SANS%%',base64(fontfile("inter-400.ttf"))).replace("%%BOLD%%",base64(fontfile("inter-600.ttf")))
 .replace('%%SERIF%%',base64(fontfile('newsreader-500.ttf')))
 .replace('%%ENGINE%%',engine)
 .replace('%%BUNDLE%%',()=>JSON.stringify(bundle).replaceAll('<','\\u003c'));
assert(!/https?:\/\/|[a-z0-9]+@[\w-]+\.\w{2,}|%%(ENGINE|SERIF|SANS|BOLD|BUNDLE)%%/i.test(report));
const index=path.join(folder,'index.html');
fs.writeFileSync(index,report);
console.log("Verified",Object.keys(lookup).length,"captures and",Object.keys(cards).length,"matched sets",totals);
const browser=await chromium.launch({channel:'chrome',headless:true,args:['--disable-background-networking','--disable-component-update','--host-resolver-rules=MAP * ~NOTFOUND']});
const context=await browser.newContext({offline:true,serviceWorkers:'block',viewport:{width:1376,height:950},deviceScaleFactor:1});
const blocked=[];
await context.route(/^https?:\/\//i,route=>{blocked.push(route.request().resourceType());return route.abort()});
const page=await context.newPage();
const errors=[];
page.on('pageerror',e=>errors.push(e.message.slice(0,96)));
page.on('console',e=>{if(e.type()==='error')errors.push(e.text().slice(0,96))});
const open=async query=>{
  await page.goto(pathToFileURL(index).href+'?'+query);
  await ready();
};
async function ready(){
  await page.evaluate(async()=>{
    await document.fonts.ready;
    await Promise.all([...document.images].filter(i=>i.hasAttribute("src")&&i.getBoundingClientRect().width>0).map(i=>i.decode()));
    await new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(()=>resolve())));
  });
}
async function snap(name,query){
 const win=query.includes('view=window');
 const wide=!query.includes('size=compact');
 const w=win?(wide?1440:1200):(wide?560:488);
 await page.setViewportSize({width:(w+(win?2:42))*2+68,height:800});
 await open('still=1&'+query);
 const values=await page.locator('#pair .picture img').evaluateAll(nodes=>nodes.map(n=>[n.naturalWidth,n.getBoundingClientRect().width,n.getBoundingClientRect().top]));
 assert.equal(values[0][2],values[1][2]);
 assert(values.every(([n,s])=>n===w&&s===w),"The screenshots must be displayed at native resolution");
 await page.screenshot({path:path.join(folder,name+'.png'),fullPage:true,animations:'disabled'});
}
try{
 await snap("video","subject=2");
 await snap("video-first-pass","subject=2&variant=raw");
 await snap("video-windows","subject=2&view=window");
 await snap("podcast","subject=0");
 await snap("newsletter","subject=4");
 await snap("newsletter-first-pass","subject=4&variant=raw");
 await snap("video-light","subject=2&tone=light");
 await snap("video-compact","subject=2&size=compact");
 await page.setViewportSize({width:1376,height:950});
 await open('');
 await page.screenshot({path:path.join(folder,"viewer.png"),fullPage:true});

 const tests=await page.evaluate(async()=>{
   let views=0;
   function choose(group,option){
      document.querySelector('#'+group+' button[data-v="'+option+'"]').click();
   }
   const move=(id)=>{const s=document.getElementById("subject");s.value=String(id);s.dispatchEvent(new Event("change"))};
   for(const id of [2,0,4,3])for(const tone of ["dark","light"])for(const size of ["wide","compact"]){
     move(id);choose("tone",tone);choose("size",size);
     for(const variant of ["flow","raw"])for(const view of ["body","window","overlay"]){
        choose("variant",variant);choose("view",view);
        if($("pair").hidden!==(view==="overlay")||$("overlay").hidden!==(view!=="overlay"))throw Error("pane visibility");
        const pics=view==="overlay"?[$("base"),$("above")]:[$("current"),$("hybrid")];
        for(const [idx,img] of pics.entries()){
           const expected=(size==="compact"?"compact-":"")+tone+"-"+id+"-"+(idx?variant:"current")+(view==="window"?"-window":"");
           await img.decode();
           if(img.dataset.key!==expected||img.src!==sourceFor(expected)||img.naturalHeight<100)throw Error("Capture selection mismatch");
        }
        ++views;
     }
   }
   return views;
 });
 assert.equal(tests,96);
 await page.getByRole('button',{name:'Test details'}).click();
 assert.equal(await page.locator('#notes').isVisible(),true);
 await page.keyboard.press('Escape');
 assert.equal(await page.locator('#notes').isVisible(),false);
 await page.getByRole('button',{name:'Message',exact:true}).click();
 await page.locator('[data-open=hybrid].enlarge').click();
 assert.equal(await page.locator('#zoom').isVisible(),true);
 await page.locator('#zoom button.close').click();
 assert.equal(await page.locator('#zoom').isVisible(),false);
 await page.getByRole('button',{name:'Overlay',exact:true}).click();
 await page.locator('#divider').press("ArrowLeft");
 assert.equal(await page.locator('#divider').inputValue(),'49');
 console.log(tests,'interactive states verified, both dialogs, range control and keyboard checked.');
 await open('');
 for(const width of [320,360,390,700,720,820,900,1024,1120,1220,1440,1780]){
   await page.setViewportSize({width,height:860});
   const bad=await page.evaluate(()=>{
      const issues=[];
      for(const view of ["body","window","overlay"])for (const variant of ["flow","raw"]){
         state.view=view;state.variant=variant;draw();
         if(document.documentElement.scrollWidth>document.documentElement.clientWidth+1)issues.push("page wider than viewport");
         const controls=[...document.querySelectorAll('main .tools button, main select, .row button, .name, .heading .enlarge, nav h1, nav button, .lock')].filter(e=>e.getBoundingClientRect().width>0);
         controls.forEach((a,i)=>{
           const r=a.getBoundingClientRect();
           if(r.left<0||r.right>innerWidth+1 || a.scrollWidth>a.clientWidth+1)issues.push("control "+a.className);
           controls.slice(i+1).forEach(b=>{
              const s=b.getBoundingClientRect();
              if(Math.min(s.right,r.right)-Math.max(s.left,r.left)>.75&&Math.min(s.bottom,r.bottom)-Math.max(s.top,r.top)>.75)issues.push("controls overlap");
           });
         });
      }
      state.view="body";state.variant="flow";draw();
      return [...new Set(issues)];
   });
   assert.deepEqual(bad,[],"width "+width+" "+bad);
   if(width===390) {
     await ready();
     await page.screenshot({path:path.join(folder,"viewer-mobile.png")});
   }
 }
 console.log('Control bounds and overlap tests passed at 12 viewport widths.');
 // Compare the photographed top of each document with its own app's
 // window frame. This validation does not compare fonts across engines.
 const residuals=await page.evaluate(async()=>{
    const grab=async (key)=>{
      const img=new Image();img.src=sourceFor(key);await img.decode();
      const canvas=document.createElement("canvas");canvas.width=img.naturalWidth;canvas.height=img.naturalHeight;
      const ctx=canvas.getContext("2d",{willReadFrequently:true});ctx.drawImage(img,0,0);
      return {w:canvas.width,h:canvas.height,rgb:ctx.getImageData(0,0,canvas.width,canvas.height).data};
    };
    const results=[];
    for(const key of Object.keys(evidence.lookup)){
       if(key.endsWith('-window'))continue;
       const b=await grab(key),w=await grab(key+'-window');
       const narrow=w.w===1200,old=key.endsWith('-current');
       let x0=old?(narrow?679:841):(narrow?688:787);
       const points=[];
       for(let y=5;y<200;y+=3)for(let x=2;x<b.w-2;x+=3){
          const idx=(b.w*y+x)*4;
          if(Math.abs(b.rgb[idx+1]-b.rgb[idx-7])>28||Math.abs(b.rgb[idx+1]-b.rgb[idx+1+b.w*4])>28)
             points.push([idx+1,(y*w.w+x)*4+1]);
       }
       if(points.length<5)throw Error("flat screenshot "+key);
       let min=Infinity,offset;
       for(let col=x0-3;col<=x0+3;col++)for(let row=140;row<=390;row++){
          const step=(row*w.w+col)*4;
          let sum=0;
          for(let p=0;p<points.length;p+=Math.max(1,Math.floor(points.length/100))){
             const [a,i]=points[p];sum+=Math.abs(b.rgb[a]-w.rgb[i+step]);
          }
          if(sum<min){min=sum;offset=[col,row]}
       }
       let [col,row]=offset;
       let diff=0,bad=0;
       const height=Math.min(b.h,w.h-row-5);
       for(let y=0;y<height;y++)for(let x=0;x<b.w;x++){
           let a=(x+y*b.w)*4,idx=(x+col+(row+y)*w.w)*4;
           const delta=Math.abs(b.rgb[a]-w.rgb[idx])+Math.abs(b.rgb[a+1]-w.rgb[idx+1])+Math.abs(b.rgb[a+2]-w.rgb[idx+2]);
           if(delta>24)bad++;
           diff+=delta;
       }
       results.push({key,col,row,height,mae:+(diff/(b.w*height*3)).toFixed(4),badRatio:+(bad/(b.w*height)).toFixed(5)});
    }
    return results;
 });
 const worst=residuals.sort((a,b)=>b.mae-a.mae)[0];
 console.log("Checked",residuals.length,"visible body layers against app capture. Maximum average channel difference",worst.mae,"of 255.");
 if(worst.mae>1)console.log(residuals.slice(0,3));
 assert(worst.mae<1,"Unexpected difference between body and window");
 fs.writeFileSync(path.join(folder,"verification.json"),JSON.stringify({states:tests,captures:Object.keys(lookup).length,
   vpn:totals,bodiesAgainstWindows:residuals,layoutChecks:Object.values(cards).reduce((n,c)=>n+c.flow.sizes.length,0),
   networkRequests:blocked.length,errors:errors.length},null,2));

 assert.deepEqual(blocked,[]);
 assert.deepEqual(errors,[]);
 console.log('Standalone report and equal-scale stills rendered with network disabled.');
}finally{await browser.close()}
