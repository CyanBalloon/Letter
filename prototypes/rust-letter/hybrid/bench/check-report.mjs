import { chromium } from '@playwright/test';
import {readFile} from 'node:fs/promises';
import assert from 'node:assert/strict';
import { fileURLToPath,pathToFileURL } from 'node:url';
import { dirname,join,resolve } from 'node:path';
const here=dirname(fileURLToPath(import.meta.url));
const out=resolve(process.argv[2]||join(here,'../../../../artifacts/rust-hybrid'));
const browser=await chromium.launch({channel:'chrome',headless:true});
try{
  const context=await browser.newContext({viewport:{width:1480,height:1080},deviceScaleFactor:1,offline:true});
  const page=await context.newPage();
  const errors=[];
  page.on("pageerror",err=>errors.push(err.message));
  page.on("console",msg=>{if(msg.type()==="error")errors.push(msg.text())});
  page.on("request",req=>{if(/^https?:/.test(req.url()))errors.push(req.url())});
  await page.goto(pathToFileURL(join(out,'index.html')).href);
  const wait=async()=>await page.evaluate(async()=>{
    await document.fonts.ready;
    await Promise.all(Array.from(document.images).filter(i=>i.src).map(i=>i.decode()));
  });
  const widthCheck=async()=>assert(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth));
  await wait();
  assert.equal(await page.locator('#costs tr').count(),7);
  const defaults=await page.locator('#costs').innerText();
  const originalCycles=await page.locator('#cyclesdata').innerText();
  assert.equal(await page.locator('#cyclesdata tr').count(),5);
  const lengthDefault=await page.locator('#lengthrows').innerText();
  assert.equal(await page.locator('#lengthrows tr').count(),4);
  for(const key of ['added','reading_ms','after_private_ws','reading_ws','reading_private_ws']){
    await page.locator('#lengthmeasure').selectOption(key);
    assert.equal(await page.locator('#lengthrows').innerText()===lengthDefault,key==='reading_private_ws');
    await widthCheck();
  }
  if(process.argv[3])await page.locator('#lengths').screenshot({path:join(process.argv[3],"hy-lengths.png")});
  await page.locator('#lengths summary').click();
  for(const pick of ['endzone','fullzone']){
    await page.locator('#'+pick).click();
    await wait();
    assert(await page.locator('dialog').isVisible());
    assert.equal(await page.locator('#full').evaluate(img=>img.naturalWidth),1440);
    await page.locator('#close').click();
  }
  for(const [selector,file] of [['#csv','runs.csv'],['#lengthfile','lengths.csv'],['#cyclesfile','cycles.csv'],['footer a','summary.json']]){
    const scheduled=page.waitForEvent('download');
    await page.locator(selector).click();
    const download=await scheduled;
    assert.deepEqual(await readFile(await download.path()),await readFile(join(out,'data',file)));
    await download.delete();
  }
  await page.evaluate(()=>window.scrollTo({top:0,behavior:'instant'}));
  await widthCheck();
  if(process.argv[3])await page.screenshot({path:join(process.argv[3],"hy-report.png")});
  for(const config of ['system','offscreen']){
    await page.locator('#'+config).click();
    assert.equal(await page.locator('#costs').innerText()===defaults,config==='offscreen');
    const round=await page.locator('#cyclesdata').innerText();
    assert.equal(round===originalCycles,config==='offscreen');
    for(const value of ['ws','peak_ws','commit','private_ws']){
      await page.locator('#counter').selectOption(value);
      assert.equal(round===await page.locator('#cyclesdata').innerText(),value==='private_ws');
    }
    if(config==='offscreen' && process.argv[3])await page.locator('#cycles').screenshot({path:join(process.argv[3],"hy-cycles.png")});
    for(const value of ['private_ws','visited_private_ws','visited_ws','first_language_ms','startup_ms']){
      await page.locator('#measure').selectOption(value);
      assert.equal(await page.locator('#scatter .points i').count(),60);
    }
    for(const name of ['language','plain','film','weekly','ticket']){
      await page.locator('[data-id="'+name+'"]').click();
      await wait();
      await page.locator('#showcase .picture').nth(1).click();
      assert(await page.locator('dialog').isVisible());
      await wait();
      await page.locator('#pixels').click();
      await page.keyboard.press("Escape");
      await page.locator('#window').click();
      await widthCheck();
      await page.locator('#detail').click();
      await widthCheck();
    }
  }
  await page.locator('details summary').first().click();
  await page.locator('details summary').last().click();
  for(const width of [1200,1000,780,670,390,330]){
    await page.setViewportSize({width,height:875});
    await widthCheck();
  }
  await page.setViewportSize({width:2120,height:1040});
  await page.addStyleTag({content:'body{width:2007px;max-width:none}#appearance h2,#appearance .mode,#messages,#shownote,#readerFigure{display:none}#appearance{margin:0;padding:18px 24px 24px;border:none;box-sizing:content-box;width:2007px;background:#f1f1e9}body{width:2055px}#showcase .title small{display:none}#showcase .title{font-size:21px;margin:2px 0 13px}#showcase .picture{aspect-ratio:657/443}#showcase .picture img{top:-56.433%;left:-103.196%}'});
  await wait();
  await page.locator('#appearance').screenshot({path:join(out,'screens/three-readers.png')});
  assert.deepEqual(errors,[]);
  console.log("Verified both hybrid modes, five messages, all five plots, all length and memory tables, downloads, zoom and seven display widths offline.");
} finally {await browser.close()}
