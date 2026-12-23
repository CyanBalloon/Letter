import {expect,test,type Page} from '@playwright/test'
import type {Item} from '../ui/types'

type Paging = {
  rows:Item[];size:number;version:number
  hold?:'first'|'more';release?:()=>void
  failMore?:boolean;failMove?:boolean;repeat?:boolean;overlap?:boolean
  requests:{account:string;folder:string;search:string;next?:string}[]
  reads:string[]
}
declare global {interface Window { paging:Paging }}

// Real UI and desktop message boundary, isolated mailboxes. Offsets shift when
// a message moves, just as they do with a server that pages a live collection.
async function start(page:Page,count=8,size=2) {
  await page.setViewportSize({width:1560,height:840})
  await page.addInitScript(({count,size})=>{
    const row=(n:number):Item=>({
      id:'m'+n,folder:'in',subject:'Note '+n,from:{name:'Jamie',address:'jamie@example.invalid'},
      date:new Date(Date.UTC(2026,1,1,12,0)-60000*n).toISOString(),to:[],preview:'Message '+n,
      flagged:n===2 || n===7,read:n!==2 && n!==7,isDraft:false,hasFiles:false
    })
    const box:Paging=window.paging={rows:Array.from({length:count},(_,i)=>row(i+1)),size,version:1,requests:[],reads:[]}
    const accounts=['Work','Home'].map(id=>({id,name:id,address:id+'@example.invalid'}))
    const other=[{...row(1),subject:'Weekend plans'}]
    const prefs={pins:accounts.flatMap(a=>['in','archive'].map(folder=>({account:a.id,folder})))}
    const folders=[{id:'in',role:'inbox',name:'Inbox'},{id:'archive',role:'archive',name:'Archive'},
      {id:'trash',role:'deleteditems',name:'Deleted Items'}].map(f=>({...f,unread:0,depth:0}))
    let reply:(e:unknown)=>void
    const host=window as Window & {chrome?:object}
    Object.defineProperty(host.chrome??(host.chrome={}),'webview',{value:{
      addEventListener(_name:string,cb:(event:unknown)=>void){reply=cb},
      postMessage({id,method,args}:{id:number;method:string;args:Record<string,string>}){
        const ok=(data:unknown)=>reply({data:{id,ok:true,data:structuredClone(data)}})
        const fail=(error:string,code='graph')=>reply({data:{id,ok:false,error,code}})
        const {account,folder,search,next}=args
        const rows=account==='Work'?box.rows:other
        const item=rows.find(m=>m.id===args.id)
        switch(method){
          case 'boot':return ok({accounts,prefs,clientId:'test'})
          case 'folders':return ok(folders)
          case 'messagePins':return ok({saved:[],missing:[],outlook:[],partial:false})
          case 'messages': {
            box.requests.push({account,folder,search,next})
            const run=()=>{
              if(next && box.failMore){box.failMore=false;return fail('Outlook could not load the next page.')}
              if(next && !next.startsWith(box.version+'/'))return fail('Stale page link.','pageExpired')
              const data=rows.filter(m=>m.folder===folder && m.subject.toLowerCase().includes(search.toLowerCase()))
              const pos=next?Number(next.split('/')[1]):0
              const end=pos+box.size
              if(next && box.repeat)return ok({items:[],next})
              if(next && box.overlap && !next.endsWith('/again')) {
                return ok({items:[data[0],{...row(96),folder:'trash'}],next:next+'/again'})
              }
              return ok({items:data.slice(pos,end),next:end<data.length?box.version+'/'+end:null})
            }
            if(account==='Work' && box.hold===(next?'more':'first')){
              box.hold=undefined
              box.release=()=>{box.release=undefined;run()}
              return
            }
            return run()
          }
          case 'read':
            box.reads.push(account+'/'+args.id)
            return item?ok({item,text:item.subject,files:[],replyTo:[],cc:[],webLink:''}):fail('Unavailable')
          case 'move':
            if(box.failMove || !item || item.folder!==args.source)return fail('Move rejected.')
            item.folder=args.destination
            box.version++
            return ok({id:item.id,folder:item.folder})
          case 'update':
            if(item)for(const field of ['flagged','read'] as const)
              if(field in args)item[field]=!!args[field]
            return ok(true)
          default:return ok(true)
        }
      }
    }})
  },{count,size})
  await page.goto('/')
  const list=page.locator('.list-page'),pane=page.locator('.reader-page')
  const rows=list.locator('.row-title'),title=pane.locator('h1')
  const button=(name:string)=>page.getByRole('button',{name,exact:true})
  const more=button('Load more')
  const open=async(n:number)=>{
    await list.locator('[data-message="m'+n+'"]').click()
    await expect(title).toHaveText('Note '+n)
  }
  const release=async()=>{
    await expect.poll(()=>page.evaluate(()=>!!window.paging.release)).toBe(true)
    await page.evaluate(()=>window.paging.release!())
  }
  const requests=()=>page.evaluate(()=>window.paging.requests.map(r=>r.next||'first'))
  await expect(rows).toHaveCount(Math.min(count,size))
  return {list,pane,rows,title,button,more,open,release,requests}
}

test('a real-sized page appends in place, preserves a reply and refreshes the loaded depth',async({page})=>{
  const {list,rows,title,more,open,button,requests}=await start(page,103,50)
  await open(2)
  await page.getByLabel('Reply text').fill('Still typing')
  await more.click()
  await expect(rows).toHaveCount(100)
  await expect(rows.nth(50)).toBeInViewport()
  await expect(title).toHaveText('Note 2')
  await expect(page.getByLabel('Reply text')).toHaveValue('Still typing')
  await more.click()
  await expect(rows).toHaveCount(103)
  await expect(more).toHaveCount(0)
  await expect(list.locator('.list-tail')).toHaveText('End of folder')
  await button('Refresh').click()
  await expect(button('Refresh')).toBeEnabled()
  expect(await requests()).toEqual(['first','1/50','1/100','first','1/50','1/100'])
  await expect(rows.last()).toHaveText('Note 103')
})

test('archive and delete at a boundary refill before choosing the next visible message',async({page})=>{
  const {title,more,open,rows,pane,list,button,requests}=await start(page)
  await open(2)
  await pane.getByRole('button',{name:'Archive',exact:true}).click()
  await expect(title).toHaveText('Note 3')
  await expect(rows).toHaveText(['Note 1','Note 3'])
  await more.click()
  await expect(rows).toHaveText(['Note 1','Note 3','Note 4','Note 5'])
  await open(5)
  await page.keyboard.press('Delete')
  await expect(title).toHaveText('Note 6')
  await expect(list.locator('.current .row-title')).toHaveText('Note 6')
  expect(await requests()).toEqual(['first','first','2/2','first','3/2'])
  await button('Undo').click()
  await expect(rows).toHaveText(['Note 1','Note 3','Note 4','Note 5','Note 6','Note 7'])
  await expect(title).toHaveText('Note 6')
  await expect(list.locator('.current .row-title')).toHaveText('Note 6')
})

test('automatic paging skips nonmatches and honors the current filter',async({page})=>{
  const {open,rows,button,title,requests,list}=await start(page)
  await button('Filter messages').click()
  await button('Flagged').click()
  await expect(rows).toHaveText(['Note 2'])
  await open(2)
  await page.keyboard.press('a')
  await expect(title).toHaveText('Note 7')
  await expect(rows).toHaveText(['Note 7'])
  await expect(list.locator('.current')).toHaveCount(1)
  expect(await requests()).toEqual(['first','first','2/2','2/4'])
  expect(await page.evaluate(()=>window.paging.reads)).toEqual(['Work/m2','Work/m7'])
})

test('a failed request leaves all rows and shows Retry at the bottom, even after scrolling',async({page})=>{
  const {list,rows,more,button,requests}=await start(page,63,50)
  await page.evaluate(()=>window.paging.failMore=true)
  await more.click()
  const error=list.getByRole('alert')
  await expect(error).toContainText('could not load')
  await expect(error).toBeInViewport()
  await expect(rows).toHaveCount(50)
  await expect(button('Retry')).toBeInViewport()
  await button('Retry').click()
  await expect(rows).toHaveCount(63)
  await expect(error).toHaveCount(0)
  expect(await requests()).toEqual(['first','1/50','1/50'])
})

test('overlapping and wrong-folder results do not stall paging or introduce duplicates',async({page})=>{
  const {rows,more,requests}=await start(page)
  await page.evaluate(()=>window.paging.overlap=true)
  await more.click()
  await expect(rows).toHaveText(['Note 1','Note 2','Note 3','Note 4'])
  expect(await requests()).toEqual(['first','1/2','1/2/again'])
})

test('a repeated continuation is stopped and can be retried',async({page})=>{
  const {rows,list,button,more,requests}=await start(page)
  await page.evaluate(()=>window.paging.repeat=true)
  await more.click()
  await expect(list.getByRole('alert')).toContainText('repeated a page')
  expect(await requests()).toEqual(['first','1/2'])
  await page.evaluate(()=>window.paging.repeat=false)
  await button('Retry').click()
  await expect(rows).toHaveCount(4)
})

test('a queued click uses the new continuation after background refresh',async({page})=>{
  const {rows,more,button,release,requests}=await start(page)
  await page.evaluate(()=>{window.paging.hold='first';window.paging.version++})
  await button('Refresh').click()
  await expect(button('Refresh')).toBeDisabled()
  await more.click()
  await expect(button('Loading…')).toBeDisabled()
  await release()
  await expect(rows).toHaveCount(4)
  expect(await requests()).toEqual(['first','first','2/2'])
})

test('Retry rebuilds expired links through the loaded depth and fetches the following page',async({page})=>{
  const {rows,list,more,button,requests}=await start(page)
  await more.click()
  await expect(rows).toHaveCount(4)
  await page.evaluate(()=>window.paging.version++)
  await more.click()
  await expect(list.getByRole('alert')).toContainText('Stale page link.')
  await expect(rows).toHaveCount(4)
  await button('Retry').click()
  await expect(rows).toHaveCount(6)
  expect(await requests()).toEqual(['first','1/2','1/4','first','2/2','2/4'])
  await expect(list.getByRole('alert')).toHaveCount(0)
})

test('filtered Load more continues beyond empty batches and reports progress',async({page})=>{
  const {rows,list,more,button,requests}=await start(page,18)
  await page.evaluate(()=>{
    for(const m of window.paging.rows)m.flagged=m.id==='m2' || m.id==='m15'
  })
  await button('Filter messages').click()
  await button('Flagged').click()
  await more.click()
  await expect(list.locator('.list-tail')).toContainText('No new matches')
  expect(await requests()).toHaveLength(6)
  await more.click()
  await expect(rows).toHaveText(['Note 2','Note 15'])
  await more.click()
  await expect(list.locator('.list-tail')).toHaveText('End of results')
})

test('Escape cancels a delayed automatic open without cancelling the confirmed move',async({page})=>{
  const {open,pane,rows,release}=await start(page)
  await open(2)
  await page.evaluate(()=>window.paging.hold='first')
  await page.keyboard.press('Delete')
  await expect(pane).toContainText('Opening next message')
  await page.keyboard.press('Escape')
  await release()
  await expect(rows).toHaveText(['Note 1','Note 3'])
  await expect(pane).toContainText('Select a message')
  expect(await page.evaluate(()=>window.paging.reads)).toEqual(['Work/m2'])
})

test('search paging and an in-flight account change cannot leak rows between lists',async({page})=>{
  const {rows,more,button,release}=await start(page)
  await button('Search this folder').click()
  await page.getByRole('textbox',{name:'Search this folder'}).fill('Note')
  await expect.poll(()=>page.evaluate(()=>window.paging.requests.at(-1)?.search)).toBe('Note')
  await more.click()
  await expect(rows).toHaveCount(4)
  expect(await page.evaluate(()=>window.paging.requests.at(-1))).toMatchObject({search:'Note',folder:'in',account:'Work',next:'1/2'})
  await page.evaluate(()=>window.paging.hold='more')
  await more.click()
  await button('Home · Inbox').click()
  await release()
  await expect(rows).toHaveText(['Weekend plans'])
  await expect(more).toHaveCount(0)
})

test('a deliberate selection wins while the page after an archive is still loading',async({page})=>{
  const {open,title,release,pane,rows}=await start(page)
  await open(2)
  await page.evaluate(()=>window.paging.hold='first')
  await page.keyboard.press('a')
  await expect(pane).toContainText('Opening next message')
  await open(1)
  await release()
  await expect(rows).toHaveText(['Note 1','Note 3'])
  await expect(title).toHaveText('Note 1')
  expect(await page.evaluate(()=>window.paging.reads)).toEqual(['Work/m2','Work/m1'])
})

test('a rejected delete leaves the original in the pane and never opens its neighbor',async({page})=>{
  const {open,title,rows}=await start(page)
  await open(1)
  await page.evaluate(()=>window.paging.failMove=true)
  await page.keyboard.press('Delete')
  await expect(page.getByRole('alert')).toContainText('Move rejected')
  await expect(title).toHaveText('Note 1')
  await expect(rows).toHaveText(['Note 1','Note 2'])
  expect(await page.evaluate(()=>window.paging.reads)).toEqual(['Work/m1'])
})
