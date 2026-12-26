// Create the local report and its browser reference after timing is complete.
// Playwright runs in a separate test process. The Rust apps never start a browser.
import {chromium} from "@playwright/test";
import {readFile, writeFile, mkdir} from "node:fs/promises";
import {fileURLToPath,pathToFileURL} from "node:url";
import {dirname,join,resolve} from "node:path";
import assert from "node:assert/strict";

const here=dirname(fileURLToPath(import.meta.url));
const dir=resolve(process.argv[2]||join(here,"../../../artifacts/rust-comparison"));
const src=resolve(here,"..");
const read=(p)=>readFile(p,"utf8");
const data=JSON.parse(await read(join(dir,"data/summary.json")));
if (data.system.quick) throw new Error("Use full timing runs for the report.");
const screens=join(dir,"screens");
await mkdir(screens,{recursive:true});
const report=join(dir,"index.html");
await writeFile(report,(await read(join(here,"report.html"))).replace("__SUMMARY__",JSON.stringify(data)));
const browser=await chromium.launch({channel:"chrome",headless:true});
try {
    const context=await browser.newContext({viewport:{width:1480,height:1100},deviceScaleFactor:1,offline:true});
    const page=await context.newPage();
    const errors=[];
    page.on("pageerror",e=>errors.push(e.message));
    page.on("console",msg=>{if(msg.type()==="error")errors.push(msg.text())});
    page.on("request",request=>{if(/^https?:/.test(request.url()))errors.push(request.url())});
    const font=async name=>"data:font/ttf;base64,"+(await readFile(join(src,"assets/fonts",name+".ttf"))).toString("base64");
    const css='@font-face{font-family:Inter;src:url('+await font("inter-400")+')}'+
        '@font-face{font-family:Inter;src:url('+await font("inter-600")+');font-weight:600 900}'+
        '@font-face{font-family:Newsreader;src:url('+await font("newsreader-500")+')}'+
        'body{font:16px/1.6 Inter;color:#222720;background:#fffefa;width:560px;margin:0}'+
        'p{margin:0 0 16px}.kicker{font:600 11px/1.5 Inter;letter-spacing:1.3px;color:#25553c;margin-bottom:12px}'+
        'h1{font:37px/1.2 Newsreader;margin:0 0 15px;letter-spacing:0}td{line-height:1.4}';
    const ticket=await read(join(src,"core/mail/ticket.html"));
    await page.setContent('<!doctype html><meta charset="utf-8"><style>'+css+'</style>'+ticket);
    await page.evaluate(()=>document.fonts.ready);
    await page.locator("body").screenshot({path:join(screens,"reference-ticket.png")});
    const waitImages=async()=>page.evaluate(async()=>{
        await document.fonts.ready;
        await Promise.all([...document.images].filter(img=>img.getAttribute("src")).map(img=>img.decode()));
    });
    await page.goto(pathToFileURL(report).href);
    await waitImages();
    assert.equal(await page.locator("#gallery img").count(),2);
    assert.equal(await page.locator("#cases tr").count(),5);
    // Proof sheets refer directly to real, unmodified desktop captures.
    const proof=await context.newPage();
    await proof.goto(pathToFileURL(report).href);
    for (const [name,detail] of [["film",false],["ticket",true],["compact",false]]){
        await proof.setViewportSize({width:detail?1448:2968,height:1040});
        const shot=(id,label,caption,color)=>'<section><header><i style="background:'+color+'"></i><h2>'+label+
             '</h2><span>'+caption+'</span></header><div><img src="screens/'+id+'-'+name+'.png"></div></section>';
        const fontBase=pathToFileURL(dir+"/").href;
        const style='@font-face{font-family:Inter;src:url(Slint/assets/fonts/inter-600.ttf)}'+
            '*{margin:0;box-sizing:border-box}body{background:#edece3;color:#25322b;font:20px Inter,sans-serif}'+
            'main{display:grid;grid-template-columns:1fr 1fr;gap:28px;padding:24px 30px 30px}'+
            'header{display:flex;align-items:center;height:52px;gap:13px;padding:0 4px 13px}'+
            'i{width:14px;height:14px;border-radius:50%}h2{font-size:26px;font-weight:400}'+
            'span{font-size:17px;color:#647064;margin-left:auto}section{min-width:0}div{border-radius:11px;overflow:hidden;position:relative;outline:1px solid #26372b25}img{display:block;width:100%}'+
            (detail?'div{aspect-ratio:680/418}img{width:211.764706%;position:absolute;left:-98.088235%;top:-59.808612%}':'');
        await proof.setContent('<!doctype html><base href="'+fontBase+'"><style>'+style+'</style><main>'+
            shot('slint','Rust + Slint',detail?'Native layout':'Slint 1.19.1','#26684e')+
            shot('qt','Rust + Qt',detail?'QTextDocument':'Qt Quick 6.12.1','#99502c')+'</main>');
        await proof.evaluate(async()=>{await document.fonts.ready;await Promise.all([...document.images].map(i=>i.decode()))});
        await proof.locator('main').screenshot({path:join(screens,'compare-'+name+'.png')});
    }
    await proof.close();
    const checkWidth=async()=>assert(await page.evaluate(()=>document.documentElement.scrollWidth<=window.innerWidth));
    await checkWidth();
    for(const id of await page.locator("#tabs button").evaluateAll(nodes=>nodes.map(n=>n.dataset.id))){
        await page.locator('[data-id="'+id+'"]').click();
        await waitImages();
        assert.equal(await page.locator("#reference").isVisible(),id==="ticket");
        await page.locator("#crop").click();
        await checkWidth();
        await page.locator(".canvas").first().click();
        await waitImages();
        assert(await page.locator("dialog").isVisible());
        await page.locator("#pixel").click();
        await page.keyboard.press("Escape");
        await page.locator("#wide").click();
    }
    await page.locator("details").first().locator("summary").click();
    await page.locator('[data-id="ticket"]').click();
    await page.locator("#crop").click();
    await waitImages();
    await page.evaluate(()=>window.scrollTo(0,0));
    if(process.argv[3])await page.screenshot({path:join(process.argv[3],"report-preview.png")});
    for(const width of [1280,1040,850,600,390,340]) {
        await page.setViewportSize({width,height:840});
        await checkWidth();
    }
    assert.deepEqual(errors,[]);
    console.log("Checked 9 gallery modes, browser reference, zoom, keyboard dismissal and 7 viewport widths.");
    console.log(report);
} finally { await browser.close(); }
