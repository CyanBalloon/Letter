import {desktop,request} from './bridge'
import type { Mail } from './mail'

// One binding table for the keyboard, hover titles, screen readers and Settings.
// The first binding is the short label shown in a tooltip.
const commands={
  compose:['Compose','Control+N'],
  search:['Search this folder','Control+F','/'],
  layout:['Toggle the reading pane','V'],
  open:['Open or expand the selected message','Enter'],
  previous:['Previous message','K','ArrowUp'],
  next:['Next message','J','ArrowDown'],
  archive:['Archive or return to inbox','A','E'],
  pin:['Pin or unpin in Letter','P'],
  read:['Mark read or unread','U'],
  unreadOnly:['Toggle unread filter','Shift+U'],
  flag:['Flag or unflag','F'],
  move:['Move to folder','M'],
  remove:['Move to Deleted Items','Delete'],
  reply:['Reply','R'],
  replyAll:['Reply all','Shift+R'],
  forward:['Forward','Shift+F'],
  send:['Send while writing','Control+Enter'],
  sendArchive:['Send and archive while replying','Control+Shift+Enter'],
  attach:['Attach files while writing','Control+O'],
  back:['Back or close','Escape'],
  refresh:['Refresh','F5'],
  settings:['Settings','Control+,'],
  quit:['Quit Letter','Control+Q']
} as const
export type Shortcut=keyof typeof commands
const labels=(combination:string)=>combination.replace('Control+','Ctrl+').replace('Escape','Esc').replace('ArrowUp','↑').replace('ArrowDown','↓')
export function keyHint(name:Shortcut){return labels(commands[name][1])}
export function hint(name:Shortcut,label:string=commands[name][0]) {
  return {title:label+' ('+keyHint(name)+')','aria-keyshortcuts':commands[name].slice(1).join(' ')}
}
const bindings=new Map<string,Shortcut>()
export const shortcutList=(Object.keys(commands) as Shortcut[]).map(name=>{
  const [description,...keys]=commands[name]
  for(const key of keys)bindings.set(key,name)
  return {name,description,keys:keys.map(labels).join(' / ')}
}).filter(row=>row.name!=='quit'||desktop)

function command(e:KeyboardEvent) {
  if(e.defaultPrevented||e.isComposing||e.altKey||e.metaKey)return
  const key=e.key.length===1?e.key.toUpperCase():e.key
  return bindings.get((e.ctrlKey?'Control+':'')+(e.shiftKey?'Shift+':'')+key)
}

// The script-free document containing formatted mail has its own keyboard
// events. Only forward trusted shortcuts, leaving link activation and normal
// scrolling, selection and copying to the frame.
export function frameShortcut(event:KeyboardEvent) {
  const action=command(event)
  if(!event.isTrusted||!action||event.key.startsWith('Arrow')||action==='open')return
  const forwarded=new KeyboardEvent('keydown',{key:event.key,ctrlKey:event.ctrlKey,
    shiftKey:event.shiftKey,repeat:event.repeat,cancelable:true})
  if(!document.dispatchEvent(forwarded))event.preventDefault()
}

function focusRow(index:number) {
  const button=document.querySelectorAll<HTMLButtonElement>('.message-list .row-open')[index]
  button?.focus({preventScroll:true})
  button?.scrollIntoView({block:'nearest',behavior:'instant'})
}

export function handleShortcut(app:Mail,e:KeyboardEvent) {
  const action=command(e)
  if(!action||!app.ready||app.signing||app.sending||app.installing)return
  const target=e.target instanceof HTMLElement?e.target:null
  const editing=!!target?.closest('input,textarea,select,[contenteditable=true]')
  const writer=target?.closest<HTMLFormElement>('.writer')
  if(action==='quit'&&desktop&&!app.busy){e.preventDefault();void request('quit',{});return}
  if(app.panel||document.querySelector('.popover-menu'))return
  if(action==='back'){
    if(app.sidebar){e.preventDefault();app.sidebar=false;app.redraw()}
    else if(target?.closest('.search')){e.preventDefault();document.querySelector<HTMLButtonElement>('.search .icon')?.click()}
    else if(app.composing||app.selectedId||app.advancing){e.preventDefault();app.back()}
    return
  }
  if(action==='settings'){e.preventDefault();app.sheet('accounts');return}
  if(action==='compose'){e.preventDefault();app.compose();return}
  if(action==='refresh'){e.preventDefault();void app.refresh(true);return}
  if(app.sidebar||app.busy)return
  if(action==='send'||action==='sendArchive'||action==='attach'){
    if(!writer)return
    e.preventDefault()
    if(e.repeat)return
    if(action==='send')writer.querySelector<HTMLButtonElement>('.send-main')?.click()
    if(action==='sendArchive')writer.querySelector<HTMLButtonElement>('.send-archive')?.click()
    if(action==='attach')writer.querySelector<HTMLButtonElement>('.attach-files')?.click()
    return
  }
  if(editing||app.composing||!app.active)return
  if(action==='layout'){e.preventDefault();if(!e.repeat)app.toggleLayout();return}
  if(action==='unreadOnly' && document.querySelector('.message-list')){
    e.preventDefault()
    if(!e.repeat)app.filterBy(app.filter==='Unread'?'All':'Unread')
    return
  }
  if(action==='search'){
    e.preventDefault()
    if(!app.sideBySide&&app.selectedId)app.back(true)
    requestAnimationFrame(()=>{
      const field=document.querySelector<HTMLInputElement>('.list-tools input')
      if(field){field.focus();field.select()}
      else document.querySelector<HTMLButtonElement>('.search-toggle')?.click()
    })
    return
  }

  const rows=app.visibleItems
  const row=target?.closest<HTMLButtonElement>('.row-open')
  const focused=target?.closest('.mail-row')?.querySelector<HTMLButtonElement>('.row-open')?.dataset.message
  const selected=app.selectedId
  const id=focused||selected
  const index=rows.findIndex(item=>item.id===id)
  if(action==='previous'||action==='next'){
    // Arrow keys scroll an open message. J and K also work inside the reader.
    if(e.key.startsWith('Arrow') && (target?.closest('.reader-page,[role=separator]')||(!app.sideBySide&&selected)))return
    if(!rows.length)return
    e.preventDefault()
    const next=index<0?0:index+(action==='next'?1:-1)
    if(!rows[next])return
    if(app.sideBySide||!selected)focusRow(next)
    if(app.sideBySide||selected)void app.open(rows[next])
    return
  }
  if(action==='open') {
    // Enter on an ordinary button must retain its native action.
    if(app.canExpand && (!target?.closest('a,button,[role=separator]') || (row && focused===selected))) {
      e.preventDefault();if(!e.repeat)app.expandMessage()
    }
    return
  }
  if(app.reading||(!focused&&!app.letter))return
  const item=focused && focused!==selected?rows[index]:app.letter?.item
  if(!item)return
  if(e.repeat) {e.preventDefault();return}
  if(action==='archive')app.archive(item)
  else if(action==='pin')app.toggleMessagePin(item)
  else if(action==='remove')app.remove(item)
  else if(action==='flag')void app.update(item,{flagged:!item.flagged})
  else if(action==='read')app.toggleRead(item)
  else if(action==='move'||action==='reply'||action==='replyAll'||action==='forward'){
    if(action!=='move'&&item.isDraft)return
    const run=()=>{
      if(app.letter?.item.id!==item.id||app.composing||app.panel)return
      if(action==='move')app.sheet('move')
      else app.startReply(action)
    }
    if(app.letter?.item.id===item.id)run()
    else void app.open(item).then(run)
  } else return
  e.preventDefault()
}
