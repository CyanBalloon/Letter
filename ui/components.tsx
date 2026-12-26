import { useLayoutEffect, useRef, useState } from 'react'
import type { ButtonHTMLAttributes, ReactNode } from 'react'
import { Archive, Check, FileText, Folder as FolderIcon, Inbox, Moon, OctagonAlert, PanelRight, Pin, Send, Sun, Trash2, X } from 'lucide-react'
import {fitsPane} from './layout'
import type { Mail } from './mail'
import type { Folder, Item } from './types'
import {hint,keyHint,type Shortcut} from './shortcuts'

export type WithMail = {app:Mail}

export function LayoutButton({app}:WithMail) {
  if(!fitsPane.matches)return null
  return <IconButton className="layout-toggle" shortcut="layout"
    label={app.sideBySide?'Hide reading pane':'Show reading pane'}
    aria-pressed={app.sideBySide} onClick={()=>app.toggleLayout()}><PanelRight/></IconButton>
}

export function IconButton({label,children,className='',shortcut,...props}:ButtonHTMLAttributes<HTMLButtonElement> & {label:string;shortcut?:Shortcut}) {
  return <button type="button" aria-label={label} {...(shortcut?hint(shortcut,label):{title:label})} className={'icon '+className} {...props}>{children}</button>
}
export function MessagePin({app,item}:WithMail & {item:Item}) {
  const pinned=app.messagePinned(item)
  return <IconButton className="message-pin" label={pinned?'Unpin message':'Pin message'}
    shortcut="pin" aria-pressed={pinned} onClick={()=>app.toggleMessagePin(item)} disabled={app.sending||app.busy}>
    <Pin fill={pinned?'currentColor':'none'}/>
  </IconButton>
}
export function FolderIconFor({folder}:{folder:Folder}) {
  const Icon={inbox:Inbox,archive:Archive,junkemail:OctagonAlert,deleteditems:Trash2,sentitems:Send,drafts:FileText,system:FolderIcon,folder:FolderIcon}[folder.role]
  return <Icon aria-hidden />
}
export function Notice({app}:WithMail) {
  const toast=app.toast
  if(!toast) return null
  return <div className={'toast'+(toast.error?' error':'')} role={toast.error?'alert':'status'}>
    {!toast.error && <Check size={18} />}<span>{toast.text}</span>
    {toast.action && <button className="inline" onClick={()=>{app.dismiss();toast.run?.()}}>{toast.action}</button>}
    <IconButton label="Dismiss" onClick={()=>app.dismiss()}><X/></IconButton>
  </div>
}
export function Popover({label,button,children,side='end',style='',disabled=false}:{
  label:string; button:ReactNode; children:ReactNode; side?:'end'|'start'; style?:string; disabled?:boolean
}) {
  const [open,setOpen]=useState(false)
  const anchor=useRef<HTMLDivElement>(null)
  const menu=useRef<HTMLDivElement>(null)
  useLayoutEffect(()=>{
    if(!open) return
    const host=anchor.current!, popup=menu.current!
    const page=host.closest<HTMLElement>('.page')!
    const scroller=host.closest<HTMLElement>('.content-scroll')
    // Follow the trigger during a pane resize. A menu may need to flip
    // vertically or slide sideways to stay inside its own pane.
    const position=()=>{
      const trigger=host.getBoundingClientRect()
      const bounds=(scroller??page).getBoundingClientRect()
      if(trigger.bottom<=bounds.top || trigger.top>=bounds.bottom){setOpen(false);return}
      const gap=6, edge=12
      const roomBelow=bounds.bottom-trigger.bottom-edge-gap
      const roomAbove=trigger.top-bounds.top-edge-gap
      popup.style.maxWidth=Math.min(328,bounds.width-2*edge)+'px'
      const above=roomAbove>roomBelow && popup.scrollHeight+2>roomBelow
      popup.style.maxHeight=Math.min(352,above?roomAbove:roomBelow)+'px'
      const left=side==='start'?trigger.left:trigger.right-popup.offsetWidth
      popup.style.left=Math.max(bounds.left+edge,Math.min(left,bounds.right-edge-popup.offsetWidth))+'px'
      popup.style.top=(above?trigger.top-gap-popup.offsetHeight:trigger.bottom+gap)+'px'
    }
    const observer=new ResizeObserver(position)
    observer.observe(page)
    observer.observe(host)
    observer.observe(popup)
    scroller?.addEventListener('scroll',position)
    position()
    const close=(e:Event)=>{ if(!host.contains(e.target as Node)) setOpen(false) }
    const escape=(e:KeyboardEvent)=>{
      if(e.key==='Escape') { e.stopPropagation(); setOpen(false); anchor.current?.querySelector('button')?.focus() }
    }
    document.addEventListener('pointerdown',close)
    document.addEventListener('focusin',close)
    document.addEventListener('keydown',escape,true)
    return ()=>{
      observer.disconnect()
      scroller?.removeEventListener('scroll',position)
      document.removeEventListener('pointerdown',close)
      document.removeEventListener('focusin',close)
      document.removeEventListener('keydown',escape,true)
    }
  },[open,side])
  return <div className={'popover '+style} ref={anchor}>
    <button type="button" className="trigger" aria-label={label} aria-expanded={open} title={label} disabled={disabled}
      onClick={()=>setOpen(!open)}>
      {button}
    </button>
    {open && <div className="popover-menu" ref={menu}
      onClick={e=>{if((e.target as Element).closest('button')) setOpen(false)}}>{children}</div>}
  </div>
}
export function Action({children,onClick,active=false,disabled=false,shortcut,caption}:{children:ReactNode;onClick:()=>void;active?:boolean;disabled?:boolean;shortcut?:Shortcut;caption?:string}) {
  return <button type="button" disabled={disabled} className={'menu-row'+(active?' active':'')} onClick={onClick}
    {...(shortcut?hint(shortcut,caption):{})}>
    {children}{active && <Check className="tick" size={15}/>}{shortcut&&<kbd aria-hidden>{keyHint(shortcut)}</kbd>}
  </button>
}
export function Switch({label,value,onChange}:{label:string;value:boolean;onChange:(b:boolean)=>void}) {
  return <button role="switch" type="button" className="switch" aria-checked={value} aria-label={label} onClick={()=>onChange(!value)}><span/></button>
}
export function ThemeToggle({app}:WithMail) {
  const dark=app.prefs.theme==='dark' || (app.prefs.theme==='system' && matchMedia('(prefers-color-scheme: dark)').matches)
  return <IconButton className="theme-toggle" label={dark?'Switch to light theme':'Switch to dark theme'}
    onClick={()=>app.preference('theme',dark?'light':'dark')}>{dark?<Sun/>:<Moon/>}</IconButton>
}
