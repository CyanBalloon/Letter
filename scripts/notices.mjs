import { readFile, writeFile, mkdir } from 'node:fs/promises'
import { join } from 'node:path'

const out=process.argv[2]||'build'
const lock=JSON.parse(await readFile('desktop/packages.lock.json','utf8'))
const graph=Object.values(lock.dependencies)[0]
const root=process.env.NUGET_PACKAGES||join(process.env.USERPROFILE,'.nuget','packages')
const pkg=(name,file)=>join(root,name.toLowerCase(),graph[name].resolved,file)
const sections=[]
async function add(name,path) {
  const license=await readFile(path,'utf8')
  sections.push(name+'\n\n'+license.trim())
}
for (const name of ['react','react-dom','scheduler','lucide-react','dompurify','@fontsource-variable/newsreader','@fontsource-variable/inter']) {
  await add(name,join('node_modules',name,'LICENSE'))
}
await add('DOMPurify MPL 2.0', 'node_modules/dompurify/LICENSE-MPL')
await add('Microsoft Edge WebView2 SDK',pkg('Microsoft.Web.WebView2','LICENSE.txt'))
await add('Microsoft Edge WebView2 notices',pkg('Microsoft.Web.WebView2','NOTICE.txt'))
const runtimeVersion=process.argv[3]||'10.0.16'
const core=join(root,'microsoft.netcore.app.runtime.win-x64',runtimeVersion)
await add('.NET Runtime',join(core,'LICENSE.TXT'))
await add('.NET Desktop Runtime',join(root,'microsoft.windowsdesktop.app.runtime.win-x64',runtimeVersion,'LICENSE'))
const mit=(await readFile(join(core,'LICENSE.TXT'),'utf8')).trim().replace(/Copyright \(c\) .+/, 'Copyright (c) Microsoft Corporation')
sections.push('Microsoft.Identity.Client, Microsoft.IdentityModel.Abstractions, Microsoft.Bcl.Cryptography\n\n'+mit)
await add('.NET third-party notices',join(core,'THIRD-PARTY-NOTICES.TXT'))
await mkdir(out,{recursive:true})
await writeFile(join(out,'Third-party notices.txt'),sections.join('\n\n'+'='.repeat(68)+'\n\n')+'\n')
