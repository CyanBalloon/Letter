import {expect,test,type Page} from '@playwright/test'
import {newsletter} from './newsletter'

// Exercise the desktop client at the web messaging boundary with no network,
// reproducing conflicting changes and failures from a second Outlook device.
type Box = {
  pos:string;failMove:boolean;failSend:boolean;lag:boolean
  remotePin?:boolean;older?:boolean;html?:string;text?:string;inlineImages?:Record<string,string>; slowRead?:boolean;sender?:string
  operations:{method:string,args:Record<string,unknown>}[]
}
declare global {interface Window { testBox:Box }}
const controls=(page:Page)=>{
  const b=(name:string)=>page.getByRole('button',{name,exact:true})
  const click=(name:string)=>b(name).click()
  return {b,click,refresh:()=>page.keyboard.press('F5')}
}
test.beforeEach(async({page})=>{
  await page.addInitScript(()=>{
    const box:Box = window.testBox={pos:'in',failMove:false,failSend:false,lag:false,operations:[]}
    const accounts=['alpha','beta'].map(id=>({id,name:id,address:id+'@example.com'}))
    const prefs={
      accounts:Object.fromEntries(accounts.map(({id})=>['id:'+id,{alias:id==='alpha'?'Office':'Home',folderNames:{},signatures:[],defaultSignature:''}])),
      pins:accounts.flatMap(a=>['in','box'].map(folder=>({account:a.id,folder})))
    }
    const folders=[{id:'in',role:'inbox',name:'Inbox'},{id:'box',role:'archive',name:'Archive'},{id:'sent',role:'sentitems',name:'Sent'},{id:'deleted',role:'deleteditems',name:'Deleted'}]
      .map(f=>({...f,unread:0,depth:0}))
    const origin={name:'Clara',address:'clara@example.invalid'}
    let respond:(event:unknown)=>void
    const host = window as Window & {chrome?:object}
    Object.defineProperty(host.chrome??(host.chrome={}),'webview',{value:{
      addEventListener(_name:string,action:(event:unknown)=>void){respond=action},
      postMessage({id,method,args}:{id:number,method:string,args:Record<string,string>}){
        box.operations.push({method,args:structuredClone(args)})
        const ok=(data:unknown)=>respond({data:{id,ok:true,data}})
        const fail=(reason:string)=>respond({data:{id,ok:false,error:reason,code:'graph'}})
        const isWork=args.account==='alpha'
        const item={id:'shared',folder:isWork?box.pos:'in',subject:isWork?'A unique proposal':'Private correspondence',
          from:{...origin,address:box.sender??origin.address},to:[],date:new Date().toISOString(),preview:'Hello',read:true,flagged:false,isDraft:false,hasFiles:false}
        const wait=isWork&&((method==='messages'&&box.lag)||(method==='read'&&box.slowRead))?450:10
        window.setTimeout(()=>{
          switch(method){
            case 'boot':return ok({clientId:'00000000-0000-0000-0000-000000000001',accounts,prefs:JSON.parse(sessionStorage.getItem('testPrefs')||'null')??prefs})
            case 'save':sessionStorage.setItem('testPrefs',JSON.stringify(args.prefs));return ok(true)
            case 'folders':return ok(folders)
            case 'messages':return ok({items:item.folder===args.folder && (!box.older || args.next || !isWork)?[item]:[],next:box.older && !args.next?'next':null})
            case 'messagePins':{
              const asked=args.ids?.includes(item.id)
              return ok({
                saved:asked && item.folder===args.folder?[item]:[],
                missing:asked && item.folder!==args.folder?[item.id]:[], partial:false,
                outlook:box.remotePin && isWork?[item,{...item,id:'nonsense',subject:'Wrong folder',folder:'other'}]:[]
              })
            }
            case 'read':return ok({item,text:box.text??'An ordinary <script>alert(0)</script> letter.',html:box.html,inlineImages:box.inlineImages,cc:[],replyTo:[],files:[],webLink:''})
            case 'pictures':return ok({'https://img.example.invalid/banner':box.inlineImages?.logo})
            case 'move':
              if(!isWork || box.failMove || args.source!==box.pos) return fail('Outlook rejected the move.')
              box.pos=args.destination
              return ok({id:'shared',folder:box.pos})
            case 'send':return box.failSend?fail('Outlook could not send this message.'):ok(true)
            default:return ok(true)
          }
        },wait)
      }
    }})
  })
  await page.goto('/')
  await expect(page.locator('.message-list')).toContainText('A unique proposal')
})
test('out-of-order requests cannot cross account boundaries or resurrect stale mail',async({page})=>{
  const {click,refresh}=controls(page)
  await page.evaluate(()=>window.testBox.lag=true)
  await refresh()
  await click('Home · Inbox')
  await expect(page.locator('h1')).toHaveText('Inbox')
  await expect(page.locator('.message-list')).toContainText('Private correspondence')
  await page.waitForTimeout(500)
  await expect(page.locator('.message-list')).not.toContainText('A unique proposal')
})
test('an archive in Outlook while a reply is being drafted keeps the draft with that same message',async({page})=>{
  const {click,refresh}=controls(page)
  await page.getByText('A unique proposal').click()
  const reply=page.getByLabel('Reply text')
  await reply.fill('Draft that must survive')
  await page.evaluate(()=>window.testBox.pos='box')
  await refresh()
  await expect(page.getByRole('status')).toContainText('Moved in Outlook')
  await expect(page.locator('.message-list')).not.toContainText('A unique proposal')
  await click('View folder')
  await page.getByText('A unique proposal').click()
  await expect(reply).toHaveValue('Draft that must survive')
  await click('Move to inbox')
  await expect(page.getByRole('status')).toContainText('Moved to Office · Inbox')
  await expect.poll(()=>page.evaluate(()=>window.testBox.pos)).toBe('in')
})
test('rejected archive never hides the item or reports success',async({page})=>{
  const {click}=controls(page)
  await page.evaluate(()=>window.testBox.failMove=true)
  await page.getByText('A unique proposal').click()
  await click('Archive')
  await expect(page.getByRole('alert')).toContainText('rejected')
  await expect(page.locator('h1')).toHaveText('A unique proposal')
  await expect(page.getByText('Undo')).toHaveCount(0)
  await click('Back to folder')
  await expect(page.locator('.message-list')).toContainText('A unique proposal')
})
test('send failure leaves a reply and the message in place',async({page})=>{
  const {click}=controls(page)
  await page.evaluate(()=>window.testBox.failSend=true)
  await page.getByText('A unique proposal').click()
  await page.getByLabel('Reply text').fill('Please try again')
  await click('Send & archive')
  await expect(page.getByRole('alert')).toContainText('could not send')
  await expect(page.getByLabel('Reply text')).toHaveValue('Please try again')
  expect(await page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='move'))).toHaveLength(0)
})
test('successful send followed by failed move cannot accidentally send twice',async({page})=>{
  const {click}=controls(page)
  await page.evaluate(()=>window.testBox.failMove=true)
  await page.getByText('A unique proposal').click()
  await page.getByLabel('Reply text').fill('Just once')
  await click('Send & archive')
  await expect(page.getByRole('alert')).toContainText('Sent, but')
  await expect(page.getByLabel('Reply text')).toHaveValue('')
  const body=await page.evaluate(()=>window.testBox.operations.filter(o=>['send','move'].includes(o.method)))
  expect(body.map(op=>op.method)).toEqual(['send','move'])
  expect(body[1].args).toMatchObject({source:'in',destination:'box',account:'alpha',id:'shared'})
})
test('an unrelated Outlook move cannot close an active new message',async({page})=>{
  const {click,refresh}=controls(page)
  await page.getByText('A unique proposal').click()
  await click('Compose')
  await page.getByLabel('Message text').fill('New message still open')
  await page.evaluate(()=>window.testBox.pos='box')
  await refresh()
  await page.waitForTimeout(130)
  await expect(page.getByLabel('Message text')).toHaveValue('New message still open')
  await click('Close compose')
  await expect(page.locator('.message-list')).not.toContainText('A unique proposal')
})

test('out-of-page local pins are hydrated, deduplicated and removed when archived in Outlook',async({page})=>{
  const {click,refresh}=controls(page)
  await page.getByText('A unique proposal').click()
  await click('Pin message')
  await click('Back to folder')
  await page.evaluate(()=>window.testBox.older=true)
  await refresh()
  await expect(page.getByRole('button',{name:'Load more'})).toBeEnabled()
  await expect(page.locator('.pinned-mark')).toHaveCount(1)
  const recent=await page.evaluate(()=>window.testBox.operations.filter(op=>op.method==='messagePins').at(-1))
  expect(recent?.args).toMatchObject({account:'alpha',folder:'in',ids:['shared']})
  await click('Load more')
  await expect(page.locator('.row-open')).toHaveCount(1)
  await click('Home · Inbox')
  await expect(page.locator('.pinned-mark')).toHaveCount(0)
  await click('Office · Inbox')
  await expect(page.locator('.pinned-mark')).toHaveCount(1)
  await page.evaluate(()=>{window.testBox.pos='box';window.testBox.older=false})
  await refresh()
  await expect(page.locator('.message-list')).not.toContainText('A unique proposal')
  await click('Office · Archive')
  await expect(page.locator('.message-list')).toContainText('A unique proposal')
  await expect(page.locator('.pinned-mark')).toHaveCount(0)
})
test('read-only Outlook pin hints follow refresh, local unpin does not flag or modify the message',async({page})=>{
  const {click,refresh}=controls(page)
  await page.evaluate(()=>window.testBox.remotePin=true)
  await refresh()
  await expect(page.locator('.pinned-mark')).toHaveCount(1)
  await expect(page.locator('.row-open')).toHaveCount(1)
  await expect(page.locator('.message-list')).not.toContainText('Wrong folder')
  await page.getByText('A unique proposal').click()
  await click('Unpin message')
  await click('Back to folder')
  await refresh()
  await expect(page.getByRole('button',{name:'Refresh'})).toBeEnabled()
  await expect(page.locator('.pinned-mark')).toHaveCount(0)
  await page.evaluate(()=>window.testBox.remotePin=false)
  await refresh()
  await expect(page.getByRole('button',{name:'Refresh'})).toBeEnabled()
  await page.evaluate(()=>window.testBox.remotePin=true)
  await refresh()
  await expect(page.locator('.pinned-mark')).toHaveCount(1)
  expect(await page.evaluate(()=>window.testBox.operations.filter(o=>['update','send','move'].includes(o.method)))).toHaveLength(0)
})

test('rich email keeps tables, styled buttons, links and inline images inside a restricted frame',async({page})=>{
  const {click}=controls(page)
  const external:string[]=[]
  await page.route('https://*.example.invalid/**',route=>{external.push(route.request().url());return route.abort()})
  const url='https://links.example.invalid/?url=https%3A%2F%2Fexample.org%2Fmanage&token='+'a'.repeat(238)
  await page.evaluate(url=>{
    window.testBox.html=`<html><head>
      <style>.heading{font:300 38px/1.2 "Segoe UI"; color:#2672ec}.body{font:15px/1.5 Arial;color:#282828}
        .button{background-color:#0067b8;color:#ffffff;display:inline-block;padding:8px 14px}
        .heading{background-image:url(https://img.example.invalid/style.png);position:fixed}
      </style></head>
      <body style="background-color:white"><script>document.body.textContent = "script ran"</script>
      <form><input value="Hello"></form><iframe src="https://img.example.invalid/iframe"></iframe>
      <table><tr><td class="heading">A formatted heading</td></tr>
      <tr><td class="body"><p>First paragraph</p><p>Second paragraph</p>
      <img src="cid:Logo" alt="Embedded"><img src="https://img.example.invalid/banner" alt="Banner"><img width="1" height="1" src="https://img.example.invalid/pixel">
      <a class="button" href="${url}" onclick="return false"><span>Manage your apps</span></a>
      <a href="mailto:contact@example.org">Reply to us</a>
      <a href="javascript:void(0)">Invalid link</a>
      </td></tr></table></body></html>`
    window.testBox.inlineImages={logo:'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a5ZkAAAAASUVORK5CYII='}
  },url)
  await page.getByText('A unique proposal').click()
  const frame=page.frameLocator('iframe')
  await expect(frame.getByText('A formatted heading')).toHaveCSS('font-size','38px')
  await expect(frame.locator('script,iframe,form,input,[onclick],[onload]')).toHaveCount(0)
  await expect(frame.locator('.heading')).toHaveCSS('background-image','none')
  await expect(frame.locator('.heading')).toHaveCSS('position','static')
  await expect(frame.locator('.button')).toHaveCSS('background-color','rgb(0, 103, 184)')
  await expect(frame.locator('img')).toHaveCount(1)
  await expect(frame.locator('img')).toHaveAttribute('src',/^data:image\/png;base64,/)
  await expect(frame.locator('body')).not.toContainText('links.example.invalid')
  await expect(frame.getByText('Invalid link')).not.toHaveAttribute('href')
  await expect(page.locator('.image-note')).toContainText('External images are hidden')
  expect(await page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='pictures'))).toHaveLength(0)
  await click('Load pictures')
  await expect(frame.locator('img')).toHaveCount(2)
  expect(await page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='pictures').map(o=>o.args.urls))).toEqual([['https://img.example.invalid/banner']])
  await expect(page.locator('.image-note')).toHaveCount(0)
  await frame.locator('.heading').click()
  await page.keyboard.press('p')
  await expect(page.getByRole('button',{name:'Unpin message'})).toHaveAttribute('aria-pressed','true')
  await click('Switch to dark theme')
  await expect(frame.locator('body')).toHaveCSS('background-color','rgb(29, 32, 29)')
  await expect(frame.locator('.button span')).toHaveCSS('color','rgb(255, 255, 255)')
  await frame.getByText('Manage your apps').click()
  await expect.poll(()=>page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='open').map(o=>o.args.url))).toEqual([url])
  await click('More actions')
  await click('Use original colors')
  await expect(frame.locator('body')).toHaveCSS('background-color','rgb(255, 255, 255)')
  await click('More actions')
  await click('Show simplified text')
  await expect(page.locator('.letter-body')).toContainText('Manage your apps')
  expect(await page.locator('.letter-body').textContent()).toMatch(/First paragraph\n+Second paragraph/)
  await expect(page.locator('.letter-body')).not.toContainText('links.example.invalid')
  await click('More actions')
  await click('Show formatted message')
  await expect(frame.locator('.heading')).toBeVisible()
  expect(external).toEqual([])
  await frame.getByText('Reply to us').click()
  await expect(page.getByLabel('To',{exact:true})).toHaveValue('contact@example.org')
  expect(await page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='send'))).toHaveLength(0)
})

test('plain text fallback converts Outlook angle-bracket links to readable labels',async({page})=>{
  const url='https://links.example.invalid/?url=https%3A%2F%2Fexample.org%2Fmanage&token='+'x'.repeat(228)
  await page.evaluate(href=>{
    window.testBox.text='A new app\nHello user@example.org<mailto:user@example.org>.\nManage your apps<'+href+'>\nA short link https://example.org/help.'
  },url)
  await page.getByText('A unique proposal').click()
  await expect(page.locator('.letter-body')).toHaveText('A new app\nHello user@example.org.\nManage your apps\nA short link https://example.org/help.')
  await page.getByRole('link',{name:'Manage your apps'}).click()
  await expect.poll(()=>page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='open').map(o=>o.args.url))).toEqual([url])
})

test('a stale folder refresh does not undo a flag or pin set while loading',async({page})=>{
  const {click,refresh}=controls(page)
  await page.evaluate(()=>window.testBox.lag=true)
  await refresh()
  await page.locator('.mail-row').hover()
  await click('Flag')
  await click('Pin message')
  await expect(page.getByRole('button',{name:'Refresh'})).toBeEnabled()
  await expect(page.locator('.pinned-mark')).toHaveCount(1)
  await expect(page.locator('.row-meta .flag')).toHaveCount(1)
})

test('a delayed message cannot replace a newer selection with the same ID in another mailbox',async({page})=>{
  await page.setViewportSize({width:1720,height:900})
  const pane=page.locator('.reader-page')
  await page.evaluate(()=>window.testBox.slowRead=true)
  await page.locator('.row-open').click()
  await expect(pane).toContainText('Opening message')
  await controls(page).click('Home · Inbox')
  await expect(pane).toContainText('Select a message')
  await page.locator('.row-open').click()
  await expect(pane.locator('h1')).toHaveText('Private correspondence')
  await page.getByLabel('Reply text').fill('Only for this mailbox')
  await page.waitForTimeout(500)
  await expect(pane.locator('h1')).toHaveText('Private correspondence')
  await expect(page.getByLabel('Reply text')).toHaveValue('Only for this mailbox')
  await expect(page.locator('.mail-row.current')).toContainText('Private correspondence')
  expect(await page.evaluate(()=>window.testBox.operations.filter(o=>['move','send','update'].includes(o.method)))).toHaveLength(0)
})

test('the reading pane closes on an external move and retains the matching draft',async({page})=>{
  const {click,refresh}=controls(page)
  await page.setViewportSize({width:1800,height:900})
  const pane=page.locator('.reader-page')
  await page.locator('.row-open').click()
  await page.getByLabel('Reply text').fill('Reply for this conversation')
  await page.evaluate(()=>window.testBox.pos='box')
  await refresh()
  await expect(pane).toContainText('Select a message')
  await expect(page.locator('.mail-row.current')).toHaveCount(0)
  await click('View folder')
  await page.locator('.row-open').click()
  await expect(page.getByLabel('Reply text')).toHaveValue('Reply for this conversation')
  await page.keyboard.press('a')
  await expect(pane).toContainText('Select a message')
  const moves=await page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='move'))
  expect(moves).toHaveLength(1)
  expect(moves[0].args).toMatchObject({account:'alpha',source:'box',destination:'in',id:'shared'})
})

test('formatted email forwards a single keyboard action and keeps its frame when expanded',async({page})=>{
  await page.setViewportSize({width:1800,height:900})
  await page.evaluate(()=>window.testBox.html='<p>A formatted message</p><p>Second paragraph</p>')
  await page.locator('.row-open').click()
  const content=page.frameLocator('iframe').getByText('A formatted message')
  await content.click()
  await page.keyboard.press('v')
  await expect(page.locator('.list-page')).toHaveCount(0)
  await expect(content).toBeVisible()
  await content.click()
  await page.keyboard.press('v')
  await expect(page.locator('.list-page')).toBeVisible()
  await content.click()
  await page.keyboard.press('a')
  await expect(page.locator('.pane-empty')).toBeVisible()
  const actions=await page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='move'||o.method==='read').map(o=>o.method))
  expect(actions).toEqual(['read','move'])
})

async function openNewsletter(page:Page) {
  await page.setViewportSize({width:1540,height:975})
  const report=await page.evaluate(newsletter)
  await page.evaluate(report=>Object.assign(window.testBox,report),report)
  await page.locator('.row-open').click()
  const frame=page.frameLocator('iframe')
  await expect(frame.locator('.logo')).toBeVisible()
  return frame
}

test('a fixed seven-column report fits in both themes and returns to full size after resizing',async({page})=>{
  const {click}=controls(page)
  const frame=await openNewsletter(page)
  const size=()=>page.locator('iframe').evaluate((el:HTMLIFrameElement)=>{
    const w=el.contentDocument!,root=w.documentElement
    const box=(s:string)=>w.querySelector(s)!.getBoundingClientRect()
    return {
      width:root.clientWidth,overflow:root.scrollWidth-root.clientWidth,
      logo:box('.logo').height,scale:Number(w.body.style.zoom||1),
      titleHeight:box('.title').height,
      rightEdge:Math.max(box('.stats').right,box('.days td:last-child').right)-root.clientWidth,
      bottom:el.clientHeight-box('.report').bottom
    }
  })
  const fit=async()=>{
    await expect.poll(async()=>(await size()).overflow).toBeLessThanOrEqual(1)
    await expect.poll(async()=>(await size()).rightEdge).toBeLessThanOrEqual(1)
    await expect.poll(async()=>(await size()).bottom).toBeGreaterThanOrEqual(0)
    await expect.poll(async()=>(await size()).bottom).toBeLessThan(8)
    const {logo,scale,titleHeight}=await size()
    expect(logo/scale).toBeCloseTo(24,0)
    expect(titleHeight/scale).toBeLessThan(36)
  }
  await expect(frame.locator('.logo')).toHaveCSS('max-width','28px')
  await expect(frame.locator('.avatar')).toHaveCSS('border-radius','50%')
  await expect(frame.locator('.card')).toHaveCSS('border-top-left-radius','42px')
  await expect(frame.locator('.tag')).toHaveCSS('border-bottom-right-radius','40px')
  await expect(frame.locator('.days td')).toHaveCount(7)
  await fit()
  expect((await size()).scale).toBeLessThan(1)
  await click('Switch to dark theme')
  await expect(frame.locator('body')).toHaveCSS('background-color','rgb(29, 32, 29)')
  const panel=await frame.locator('.card').evaluate(node=>getComputedStyle(node).backgroundColor)
  expect(panel).not.toBe('rgb(237, 241, 246)')
  expect(Number(panel.match(/\d+/)?.[0])).toBeGreaterThan(60)
  await fit()
  await click('More actions')
  await click('Use original colors')
  await expect(frame.locator('.card')).toHaveCSS('background-color','rgb(237, 241, 246)')
  await fit()
  const divider=page.getByRole('separator',{name:'Resize reading pane'})
  await divider.press('End')
  await expect.poll(async()=>(await size()).width).toBeLessThan(400)
  await fit()
  await divider.press('Home')
  await expect.poll(async()=>(await size()).width).toBeGreaterThan(700)
  await fit()
  expect((await size()).scale).toBe(1)
  await frame.getByText('View weekly report').click()
  await expect.poll(()=>page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='open').length)).toBe(1)
})

test('height-only logos, CSS caps, fitted avatars and large banners respect the sender dimensions',async({page})=>{
  const {inlineImages}=await page.evaluate(newsletter)
  await page.evaluate(inlineImages=>{
    window.testBox.inlineImages=inlineImages
    window.testBox.html=`<style>.small{max-width:26px}.avatar{object-fit:cover;border-radius:50%}</style>
      <div style="width:100%;max-width:320px">
      <img class="height" src="cid:logo" height="26">
      <img class="small" src="cid:logo">
      <img class="css" src="cid:logo" style="height:13px">
      <img class="avatar" src="cid:logo" width="42" height="42">
      <img class="banner" src="cid:avatar" width="800" height="400" style="display:block">
      <span>End of message</span></div>`
  },inlineImages)
  await page.locator('.row-open').click()
  const frame=page.frameLocator('iframe')
  await expect(frame.locator('img')).toHaveCount(5)
  await expect(frame.locator('.height')).toHaveCSS('height','26px')
  await expect(frame.locator('.height')).toHaveCSS('width','30px')
  await expect(frame.locator('.small')).toHaveCSS('max-width','26px')
  await expect.poll(()=>frame.locator('.small').evaluate(el=>el.getBoundingClientRect().width)).toBeCloseTo(26,0)
  await expect(frame.locator('.css')).toHaveCSS('height','13px')
  await expect(frame.locator('.avatar')).toHaveCSS('object-fit','cover')
  await expect(frame.locator('.avatar')).toHaveCSS('height','42px')
  await expect(frame.locator('.banner')).toHaveCSS('width','320px')
  await expect(frame.locator('.banner')).toHaveCSS('height','160px')
  await expect(frame.locator('body')).toHaveCSS('zoom','1')
})

test('responsive newsletter rules take precedence over scaling and react to the split divider',async({page})=>{
  await page.setViewportSize({width:1540,height:850})
  await page.evaluate(()=>{
    window.testBox.html=`<style>
      .news {width:760px;min-width:760px}
      @media only screen and (max-width: 760px){.news {width:100%;min-width:0}.wide{display:none}}
      .tile {overflow:hidden;border-radius:14px 18px 22px 28px}
      </style><div class="news"><div class="tile">A fluid layout</div><span class="wide">Desktop</span></div>`
  })
  await page.locator('.row-open').click()
  const frame=page.frameLocator('iframe')
  await expect(frame.locator('.tile')).toHaveCSS('border-bottom-right-radius','22px')
  await expect(frame.locator('.tile')).toHaveCSS('overflow-x','hidden')
  await expect(frame.locator('.wide')).toBeHidden()
  await expect(frame.locator('body')).toHaveCSS('zoom','1')
  const divider=page.getByRole('separator',{name:'Resize reading pane'})
  await divider.press('Home')
  await expect(frame.locator('.wide')).toBeVisible()
  await expect(frame.locator('body')).toHaveCSS('zoom','1')
  await divider.press('End')
  await expect(frame.locator('.wide')).toBeHidden()
  await expect(frame.locator('body')).toHaveCSS('zoom','1')
})

test('remote picture loading uses the same sizing rules and never fetches CSS or tracking pixels',async({page})=>{
  const {click}=controls(page)
  const {inlineImages}=await page.evaluate(newsletter)
  const outside:string[]=[]
  await page.route('https://*.example.invalid/**',route=>{outside.push(route.request().url());return route.abort()})
  await page.evaluate(inlineImages=>{
    window.testBox.inlineImages=inlineImages
    window.testBox.html=`<style>
      .brand{border-radius:6px;max-width:32px;background-image:url(https://img.example.invalid/css)}
      </style><img class="brand" src="https://img.example.invalid/banner" height="26" alt="Weekly">
      <img width="1" height="1" src="https://img.example.invalid/pixel"><p>Report ready</p>`
  },inlineImages)
  await page.locator('.row-open').click()
  const frame=page.frameLocator('iframe')
  await expect(frame.locator('body')).toContainText('Weekly')
  await expect(frame.locator('img')).toHaveCount(0)
  await click('Load pictures')
  await expect(frame.locator('.brand')).toHaveCSS('width','30px')
  await expect(frame.locator('.brand')).toHaveCSS('height','26px')
  await expect(frame.locator('.brand')).toHaveCSS('border-radius','6px')
  await expect(frame.locator('.brand')).toHaveCSS('background-image','none')
  await expect(frame.locator('img')).toHaveCount(1)
  await expect(page.locator('.image-note')).toHaveCount(0)
  await click('Back to folder')
  await page.locator('.row-open').click()
  await expect(page.getByRole('button',{name:'Load pictures',exact:true})).toBeEnabled()
  await expect(frame.locator('img')).toHaveCount(0)
  expect(await page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='pictures').map(o=>o.args.urls))).toEqual([['https://img.example.invalid/banner']])
  expect(outside).toEqual([])
})

test('automatic pictures persist for one address in one mailbox and can be removed',async({page})=>{
  const {click,b}=controls(page)
  const {inlineImages}=await page.evaluate(newsletter)
  const open=async(sender:string)=>{
    await page.evaluate(({sender,inlineImages})=>{
      Object.assign(window.testBox,{sender,inlineImages,html:'<img alt="Report" src="https://img.example.invalid/banner">'})
    },{sender,inlineImages})
    await page.locator('.row-open').click()
  }
  const image=page.frameLocator('iframe').locator('img')
  const requests=()=>page.evaluate(()=>window.testBox.operations.filter(o=>o.method==='pictures').length)
  await open('Clara@example.invalid')
  await click('Always load from this sender')
  await expect(image).toBeVisible()
  await click('Switch to dark theme')
  await expect(image).toBeVisible()
  expect(await requests()).toBe(1)
  await page.reload()
  await expect(page.locator('.row-open')).toBeVisible()
  expect(await requests()).toBe(0)
  await open('clara@EXAMPLE.invalid')
  await expect(image).toBeVisible()
  await click('Back to folder')
  await open('other@example.invalid')
  await expect(b('Always load from this sender')).toBeVisible()
  await click('Home · Inbox')
  await open('clara@example.invalid')
  await expect(b('Always load from this sender')).toBeVisible()
  expect(await requests()).toBe(1)
  await click('Office · Inbox')
  await click('Settings')
  const panel=page.locator('.account-setting').filter({hasText:'alpha@example.com'})
  await panel.locator('summary').click()
  await click('Stop loading pictures from clara@example.invalid')
  await click('Close settings')
  await open('clara@example.invalid')
  await expect(b('Always load from this sender')).toBeVisible()
  expect(await requests()).toBe(1)
})

test('sender picture settings reject wildcards and allow a single address',async({page})=>{
  const {click,b}=controls(page)
  await click('Settings')
  await page.locator('.account-setting').first().locator('summary').click()
  const field=page.getByLabel('Sender address for alpha@example.com')
  await field.fill('*@example.invalid')
  await expect(b('Add sender')).toBeDisabled()
  await field.fill('Clara@example.invalid')
  await click('Add sender')
  await expect(b('Stop loading pictures from clara@example.invalid')).toBeVisible()
  await field.fill('clara@example.invalid')
  await expect(b('Already added')).toBeDisabled()
  await click('Close settings')
  const {inlineImages}=await page.evaluate(newsletter)
  await page.evaluate(inlineImages=>Object.assign(window.testBox,{inlineImages,html:'<img src="https://img.example.invalid/banner">'}),inlineImages)
  await page.locator('.row-open').click()
  await expect(page.frameLocator('iframe').locator('img')).toBeVisible()
})

test('a newsletter uses its theme-specific logo and keeps translucent badges across modes',async({page})=>{
  const {click}=controls(page)
  await page.emulateMedia({colorScheme:'dark'})
  const {inlineImages}=await page.evaluate(newsletter)
  await page.evaluate(inlineImages=>{
    window.testBox.inlineImages=inlineImages
    window.testBox.html=`<style>
      .night{display:none}
      .badge{border-radius:40px;background:rgba(5,90,62,.16);color:rgba(8,88,49,.9);padding:6px}
      @media (prefers-color-scheme: dark) {
        .night{display:inline-block}.daylight{display:none}
        .panel{background-color:#233044;color:#f7fafa}
      }
      @media screen and (prefers-color-scheme: light) and (min-width:300px){
        .panel{background-color:#edf2f9}
      }
    </style><div class="panel">
      <img height="20" class="daylight" src="cid:logo"><img height="20" class="night" src="cid:avatar">
      <span class="badge">Best day</span>
    </div>`
  },inlineImages)
  await page.locator('.row-open').click()
  const frame=page.frameLocator('iframe')
  const light=async()=>{
    await expect(frame.locator('.daylight')).toBeVisible()
    await expect(frame.locator('.night')).toBeHidden()
    await expect(frame.locator('.panel')).toHaveCSS('background-color','rgb(237, 242, 249)')
    await expect(frame.locator('.badge')).toHaveCSS('background-color','rgba(5, 90, 62, 0.16)')
  }
  await light()
  await page.emulateMedia({colorScheme:'light'})
  await click('Switch to dark theme')
  await expect(frame.locator('.daylight')).toBeHidden()
  await expect(frame.locator('.night')).toBeVisible()
  await expect(frame.locator('.panel')).toHaveCSS('background-color','rgb(35, 48, 68)')
  await expect(frame.locator('.badge')).toHaveCSS('background-color','rgba(5, 90, 62, 0.16)')
  await expect(frame.locator('.badge')).toHaveCSS('color',/rgba\(.+, 0\.9\)/)
  await click('More actions')
  await click('Use original colors')
  await light()
})

test('an enormous table keeps a horizontal fallback without shrinking the whole letter to illegible text',async({page})=>{
  await page.evaluate(()=>{
    window.testBox.html=`<p>Start</p><table style="min-width:2600px"><tr><td align="right">Table end</td></tr></table>
      <p>End</p>`
  })
  await page.locator('.row-open').click()
  const frame=page.frameLocator('iframe')
  await expect(frame.getByText('Table end')).toBeVisible()
  const geometry=await frame.locator('body').evaluate(body=>{
    const root=body.ownerDocument.documentElement
    const width=root.clientWidth
    root.scrollLeft=5000
    const end=body.querySelector('td')!.getBoundingClientRect().right
    return {zoom:Number(body.style.zoom),scroll:root.scrollLeft,end,width}
  })
  expect(geometry.zoom).toBeGreaterThanOrEqual(.55)
  expect(geometry.scroll).toBeGreaterThan(0)
  expect(geometry.end).toBeLessThanOrEqual(geometry.width+1)
  expect(await page.locator('.reader-page .content-scroll').evaluate(n=>n.scrollWidth-n.clientWidth)).toBeLessThanOrEqual(1)
})
