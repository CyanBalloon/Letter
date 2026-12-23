import {test,expect} from '@playwright/test'

test('updates require a manual restart and preserve drafts if a save fails',async({page})=>{
  await page.addInitScript(()=>{
    let reply:(event:unknown)=>void
    let available=false, firstSave=true
    const host=window as Window & {chrome?:object}
    Object.defineProperty(host.chrome??(host.chrome={}), 'webview',{value:{
      addEventListener(_event:string,listener:(event:unknown)=>void){reply=listener},
      postMessage({id,method,args}:{id:number;method:string;args:Record<string,unknown>}) {
        const ok=(data:unknown)=>reply({data:{id,ok:true,data}})
        const fail=(error:string)=>reply({data:{id,ok:false,error,code:'update'}})
        if(method==='boot')return ok({version:'0.5.0',accounts:[],clientId:''})
        if(method==='checkForUpdates') {
          if(args.online)available=true
          return ok(available?{available:'0.5.1',notes:'Improved reading pane.'}:{})
        }
        if(method==='save'&&available&&firstSave) {
          firstSave=false
          return fail('Could not save draft.')
        }
        if(method==='installUpdate') {
          sessionStorage.setItem('install',JSON.stringify(args))
          return fail('Update rejected.')
        }
        return ok(true)
      }
    }})
  })
  await page.goto('/')
  const button=(name:string)=>page.getByRole('button',{name,exact:true})
  await button('Compose').click()
  await page.getByLabel('Message text').fill('Keep this text')
  await page.locator('input[type=file]').setInputFiles({name:'draft.txt',mimeType:'text/plain',buffer:Buffer.from('file')})
  await expect(page.locator('.attachments')).toContainText('draft.txt')
  await button('Settings').click()
  await button('Updates').click()
  await expect(button('Restart and update')).toHaveCount(0)
  await button('Check for updates').click()
  const restart=button('Restart and update')
  await expect(page.getByText('Improved reading pane.')).toBeVisible()
  await expect(restart).toBeDisabled()
  await page.getByRole('checkbox').check()
  await restart.click()
  await expect(page.getByRole('alert')).toContainText('Could not save draft.')
  expect(await page.evaluate(()=>sessionStorage.getItem('install'))).toBeNull()
  await restart.click()
  await expect(page.getByRole('alert')).toContainText('Update rejected.')
  expect(await page.evaluate(()=>sessionStorage.getItem('install'))).toBe(JSON.stringify({version:'0.5.1'}))
  await button('Close settings').click()
  await expect(page.getByLabel('Message text')).toHaveValue('Keep this text')
  await expect(page.locator('.attachments')).toContainText('draft.txt')
})
