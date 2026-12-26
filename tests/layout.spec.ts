import {expect,test,type Page} from '@playwright/test'
import {newSamples,prepareSamples} from '../ui/sample'
import {newPrefs,preferenceKey} from '../ui/types'

// Exercise the space reserved for the real desktop scrollbar in layout checks.
test.use({launchOptions:{ignoreDefaultArgs:['--hide-scrollbars']}})

async function pixels(page:Page) {
  const shot=await page.screenshot({scale:'css',animations:'disabled'})
  return page.evaluateHandle(async png=>{
    const image=new Image()
    image.src='data:image/png;base64,'+png
    await image.decode()
    const canvas=document.createElement('canvas')
    canvas.width=image.width
    canvas.height=image.height
    const ctx=canvas.getContext('2d')!
    ctx.drawImage(image,0,0)
    return ctx
  },shot.toString('base64'))
}

// Seed the same browser-only sample data used by the app. Keep unusually long
// labels, a large reading size and several status icons in play during resizes.
async function openMail(page:Page) {
  const prefs=newPrefs(), demo=newSamples()
  prepareSamples(prefs)
  prefs.layout='side'
  prefs.size=29
  prefs.showCounts=prefs.addresses=true
  const account=prefs.accounts[preferenceKey('sample-work')]
  account.alias='Architecture and planning studio '.repeat(2)
  account.signatures[0].name='My standard work signature with details'
  const {item}=demo['sample-work'].mail[0]
  account.messagePins={[preferenceKey(item.folder)]:{[preferenceKey(item.id)]:true}}
  item.from.name='Alexandra von Example '.repeat(6)
  item.flagged=item.hasFiles=true
  item.subject='Project documentation '+ 'X'.repeat(90)
  await page.addInitScript(({prefs,demo})=>{
    localStorage.setItem('letter.prefs',JSON.stringify(prefs))
    localStorage.setItem('letter.demo',JSON.stringify(demo))
  },{prefs,demo})
  await page.goto('/')
  await expect(page.locator('.reader-page h1')).toHaveText(item.subject)
  await page.evaluate(()=>document.fonts.ready)
}

test('row actions stay clear of text and the divider has its own drag area',async({page})=>{
  await page.setViewportSize({width:1600,height:790})
  await openMail(page)
  const divider=page.getByRole('separator')
  const row=page.locator('.mail-row.current')
  for(const key of ['Home','End']){
    await divider.press(key)
    const list=await page.locator('.list-page').boundingBox()
    const handle=await divider.boundingBox()
    const pane=await page.locator('.reader-page').boundingBox()
    expect(list!.x+list!.width).toBeLessThanOrEqual(handle!.x)
    expect(handle!.x+handle!.width).toBeLessThanOrEqual(pane!.x)
    for(const single of [false,true]){
      const toggle=page.getByRole('button',{name:'Single-line view'})
      if(await toggle.getAttribute('aria-pressed')!==String(single))await toggle.click()
      await row.hover()
      await expect(row.locator('.row-actions')).toHaveCSS('opacity','1')
      const collision=await row.evaluate(node=>{
        const actions=node.querySelector('.row-actions')!.getBoundingClientRect()
        return [...node.querySelectorAll('.ellip')].some(el=>{
          const text=el.getBoundingClientRect()
          return text.right>actions.left && text.top<actions.bottom && text.bottom>actions.top
        })
      })
      expect(collision).toBe(false)
      await page.mouse.move(0,0)
      await expect(row.locator('.row-meta')).toBeVisible()
    }
  }
})

test('selection and hover have clean edges and balanced padding',async({page})=>{
  await page.setViewportSize({width:1425,height:460})
  await page.goto('/')
  await page.getByRole('button',{name:'Switch to dark theme'}).click()
  await page.getByRole('button',{name:'Single-line view'}).click()
  await page.evaluate(()=>document.fonts.ready)
  const rows=page.locator('.mail-row')
  // Select a middle row. Both dividers used to cross its rounded highlight.
  const selected=rows.nth(1)
  await selected.locator('.row-open').click()
  await selected.hover()
  await expect(selected.locator('.row-actions')).toHaveCSS('opacity','1')
  const padding=await selected.evaluate(el=>{
    const view=el.closest('.content-scroll')!
    const box=el.getBoundingClientRect()
    const left=box.left-view.getBoundingClientRect().left-view.clientLeft
    return {
      left,right:view.clientWidth-left-box.width,
      sender:el.querySelector('.row-author')!.getBoundingClientRect().left-box.left,
      lastIcon:box.right-el.querySelector('.row-actions button:last-child svg')!.getBoundingClientRect().right
    }
  })
  expect(padding.left).toBeGreaterThanOrEqual(10)
  expect(Math.abs(padding.left-padding.right)).toBeLessThan(1)
  expect(padding.sender).toBe(16)
  expect(padding.lastIcon).toBe(padding.sender)

  await rows.nth(2).hover()
  const ctx=await pixels(page)
  const edges=await selected.evaluate((el,ctx)=>{
    const box=el.getBoundingClientRect()
    const x=Math.round(box.left)+32, top=Math.round(box.top), bottom=Math.round(box.bottom)
    const pixel=(y:number,at=x)=>ctx.getImageData(at,y,1,1).data.join()
    return {
      paper:pixel(top,x-36),selected:pixel(top+5),hover:pixel(bottom+5),
      upper:[pixel(top-1),pixel(top),pixel(top+1)],
      lower:[pixel(bottom-2),pixel(bottom-1),pixel(bottom),pixel(bottom+1)]
    }
  },ctx)
  await ctx.dispose()
  const {paper,selected:fill,hover}=edges
  expect(new Set([paper,fill,hover]).size).toBe(3)
  expect(edges.upper).toEqual([paper,paper,fill])
  expect(edges.lower).toEqual([fill,paper,paper,hover])

  await page.setViewportSize({width:1425,height:900})
  const list=await page.locator('.list-page').boundingBox()
  const row=await selected.boundingBox()
  expect(Math.abs((row!.x-list!.x)*2+row!.width-list!.width)).toBeLessThan(1)
})

test('visible sender and subject sit on the centerline of the action icons',async({page})=>{
  await page.setViewportSize({width:1540,height:500})
  const prefs=newPrefs(),demo=newSamples()
  prepareSamples(prefs)
  prefs.theme='dark'
  prefs.singleLine=true
  prefs.listFraction=718/1264
  const {item}=demo['sample-work'].mail[1]
  item.from.name='Oak Notes'
  item.subject='NEW AUTUMN PRINTS'
  await page.addInitScript(({prefs,demo})=>{
    localStorage.setItem('letter.prefs',JSON.stringify(prefs))
    localStorage.setItem('letter.demo',JSON.stringify(demo))
  },{prefs,demo})
  await page.goto('/')
  const row=page.locator('.mail-row').filter({hasText:item.subject})
  await row.hover()
  await page.evaluate(()=>document.fonts.ready)
  const ctx=await pixels(page)
  const offsets=await row.evaluate((el,ctx)=>{
    const row=el.getBoundingClientRect(),center=row.top+row.height/2
    // Scan the full height, including pixels beyond the font's cap box.
    return ['.row-author .ellip','.row-title','.unread-mark','.row-actions button:last-child svg'].map(selector=>{
      const box=el.querySelector(selector)!.getBoundingClientRect()
      const {data,width}=ctx.getImageData(Math.round(box.left),Math.round(row.top),Math.round(box.width),row.height)
      const lit=(value:number,i:number)=>i%4===1 && value>90
      const first=data.findIndex(lit),last=data.findLastIndex(lit)
      if(first<0)throw Error('Missing pixels for '+selector)
      const midpoint=(Math.floor(first/(4*width))+Math.floor(last/(4*width))+1)/2
      return Math.abs(Math.round(row.top)+midpoint-center)
    })
  },ctx)
  await ctx.dispose()
  expect(Math.max(...offsets)).toBeLessThanOrEqual(.5)

  const toggle=page.getByRole('button',{name:'Single-line view'})
  for(const key of ['','Home','End']){
    if(key)await page.getByRole('separator').press(key)
    for(const single of [true,false]){
      if(await toggle.getAttribute('aria-pressed')!==String(single))await toggle.click()
      await row.hover()
      const layout=await row.evaluate(el=>{
        const box=el.getBoundingClientRect()
        const rect=(selector:string)=>el.querySelector(selector)!.getBoundingClientRect()
        const middle=(r:DOMRect)=>r.top+r.height/2
        const dot=rect('.unread-mark'),sender=rect('.row-author .ellip')
        const title=rect('.row-title'),preview=rect('.row-preview')
        const icons=[...el.querySelectorAll('.row-actions svg')].map(svg=>svg.getBoundingClientRect())
        return {
          left:dot.left-box.left,right:box.right-icons.at(-1)!.right,gap:sender.left-dot.right,
          centers:[dot,rect('time'),...icons].map(r=>Math.abs(middle(r)-middle(sender))),
          subject:Math.abs(middle(title)-middle(box)),
          stacked:title.top>sender.bottom,
          textMargins:Math.abs((title.top-box.top)-(box.bottom-preview.bottom))
        }
      })
      expect(layout.left).toBe(16)
      expect(layout.right).toBe(layout.left)
      expect(layout.gap).toBe(6)
      expect(Math.max(...layout.centers)).toBeLessThan(.05)
      if(single||layout.stacked)expect(layout.subject).toBeLessThan(.05)
      else expect(layout.textMargins).toBeLessThan(1)
    }
  }
})

test('toolbars, attachments and settings fit without sideways scrolling',async({page})=>{
  await openMail(page)
  await page.locator('input[type=file]').setInputFiles({
    name:'Presentation-'+'x'.repeat(120)+'.pdf',mimeType:'application/pdf',buffer:Buffer.from('test')
  })
  await expect(page.locator('.file')).toBeVisible()
  for(const width of [360,461,641,720,851,1080,1366,1920]){
    await page.setViewportSize({width,height:580})
    const overflow=await page.locator('.toolbar,.trigger,.byline,.writer,.content-scroll,.sidebar-scroll,.file')
      .evaluateAll(all=>all.filter(el=>el.scrollWidth>el.clientWidth+1).map(el=>el.className))
    expect(overflow,'Window width '+width).toEqual([])
  }
  await page.getByRole('button',{name:'Settings'}).click()
  await page.getByRole('button',{name:'Appearance'}).click()
  for(const width of [320,561,650,800]){
    await page.setViewportSize({width,height:480})
    await expect(page.locator('.choices')).toHaveCount(3)
    const fits=await page.locator('.sheet-body,.tabs,.choices button,.option').evaluateAll(all=>
      all.every(el=>el.scrollWidth<=el.clientWidth+1))
    expect(fits,'Settings width '+width).toBe(true)
  }
})

test('menus stay in their pane and status messages leave the editor accessible',async({page})=>{
  await page.setViewportSize({width:1080,height:480})
  await openMail(page)
  await page.getByRole('separator').press('End')
  const pane=page.locator('.reader-page')
  await pane.getByRole('button',{name:'Unpin message'}).click()
  const status=page.locator('.toast')
  await expect(status).toBeVisible()
  await pane.locator('.send-main').scrollIntoViewIfNeeded()
  const send=(await pane.locator('.send-main').boundingBox())!
  expect(send.y+send.height).toBeLessThanOrEqual((await status.boundingBox())!.y)
  for(const name of ['Sending account','Choose signature','More actions','Filter messages']){
    await page.getByRole('button',{name,exact:true}).click()
    const menu=page.locator('.popover-menu')
    await expect(menu).toBeVisible()
    const contained=await menu.evaluate(el=>{
      const outer=el.closest('.page')!.getBoundingClientRect()
      const inner=el.getBoundingClientRect()
      return inner.left>=outer.left && inner.top>=outer.top && inner.right<=outer.right && inner.bottom<=outer.bottom
    })
    expect(contained,name).toBe(true)
    await page.keyboard.press('Escape')
  }
})

test('widening an open folder drawer restores mail controls and shortcuts',async({page})=>{
  await page.setViewportSize({width:720,height:540})
  await page.goto('/')
  await page.getByRole('button',{name:'Show folders'}).click()
  await expect(page.getByRole('button',{name:'Close folders'})).toBeFocused()
  await expect(page.locator('main')).toHaveJSProperty('inert',true)
  await page.setViewportSize({width:1450,height:780})
  await expect(page.locator('main')).toHaveJSProperty('inert',false)
  await page.keyboard.press('j')
  await expect(page.locator('.reader-page h1')).toHaveText('Paper samples')
  await page.setViewportSize({width:720,height:540})
  await expect(page.locator('.sidebar')).toBeHidden()
  await expect(page.getByRole('button',{name:'Show folders'})).toBeVisible()
})
