import { ChevronRight, Folders } from 'lucide-react'
import type { ReactNode } from 'react'
import type { Mail } from './mail'
import type { Folder } from './types'

// Keep the six primary mailboxes visible. Outlook can interleave its other
// folders with user folders, so preserve their order and nesting in one group.
const grouped=(f:Folder)=>f.role==='system'||f.role==='folder'

export function FolderGroups({app,account,folders,render}:{
  app:Mail;account:string;folders:Folder[];render:(folder:Folder)=>ReactNode
}) {
  const opened=!!app.options(account)?.customOpen
  const custom=folders.filter(grouped)
  return <>
    {folders.filter(f=>!grouped(f)).map(render)}
    {!!custom.length && <>
      <button type="button" className="custom-folders" aria-expanded={opened} onClick={event=>{
        const toggle=event.currentTarget
        const options=app.options(account)
        if(options){options.customOpen=!opened;app.save()}
        if(!opened)requestAnimationFrame(()=>{
          if(toggle.isConnected && toggle.ariaExpanded==='true')
            toggle.nextElementSibling?.firstElementChild?.scrollIntoView({block:'nearest'})
        })
      }}>
        <Folders/><span>Custom Folders</span><ChevronRight className="custom-arrow"/>
      </button>
      {opened && <div className="custom-children" role="group" aria-label={app.name(account)+' custom folders'}>{custom.map(render)}</div>}
    </>}
  </>
}
