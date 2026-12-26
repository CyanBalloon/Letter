import { memo, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { Archive, ChevronDown, CircleCheck, CloudOff, Flag, Inbox, List, LoaderCircle, Paperclip, Pencil, Pin, RotateCw, Search, Star, Trash2, X } from 'lucide-react'
import { Action, IconButton, LayoutButton, MessagePin, Popover } from './components'
import type { WithMail } from './components'
import { MobileMenu } from './Sidebar'
import type { Item } from './types'
import { draftKey, fullDate, itemDate, label, subject } from './types'

function dateGroup(m:Item) {
  if(!m.date) return 'Earlier'
  const date=new Date(m.date), yesterday=new Date()
  yesterday.setDate(yesterday.getDate()-1)
  if(date.toDateString()===new Date().toDateString()) return 'Today'
  if(date.toDateString()===yesterday.toDateString()) return 'Yesterday'
  return 'Earlier'
}
export function MessageList({app}:WithMail) {
  const loc=app.active!
  const archived=app.folder?.role==='archive'
  const [query,setQuery]=useState(app.query)
  const filter=app.filter
  const [showSearch,setShowSearch]=useState(!!query)
  const input=useRef<HTMLInputElement>(null)
  const heading=useRef<HTMLDivElement>(null)
  const [pastHeading,setPastHeading]=useState(false)
  const list=useRef<HTMLDivElement>(null)
  const view=useRef<HTMLDivElement>(null)
  const items=app.visibleItems
  const selected=app.selectedId
  const account=app.name(loc.account)
  const folder=app.currentName
  useEffect(()=>{
    const observer=new IntersectionObserver(([entry])=>setPastHeading(!entry.isIntersecting),{root:view.current})
    observer.observe(heading.current!)
    return ()=>observer.disconnect()
  },[])
  const loadMore=async()=>{
    const scroller=view.current
    if(!scroller)return
    const previous=new Set(items.map(m=>m.id))
    const top=scroller.scrollTop
    if(!await app.loadMore() || filter!==app.filter || selected!==app.selectedId)return
    const updated=app.visibleItems
    const first=updated[updated.findLastIndex(m=>previous.has(m.id))+1]
    if(!first)return
    requestAnimationFrame(()=>{
      // Keep the reading position, revealing the first added row if the
      // button occupied less space than a message. Respect manual scrolling.
      if(scroller!==view.current || Math.abs(scroller.scrollTop-top)>8)return
      const rows=list.current?.querySelectorAll<HTMLElement>('.row-open')
      Array.from(rows??[]).find(row=>row.dataset.message===first.id)
        ?.scrollIntoView({block:'nearest',behavior:'instant'})
    })
  }
  useLayoutEffect(()=>{
    view.current?.scrollTo({top:app.listScroll,behavior:'instant'})
  },[app,filter,app.query])
  useLayoutEffect(()=>{
    if(selected)list.current?.querySelector<HTMLElement>('[aria-current=true]')?.scrollIntoView({block:'nearest',behavior:'instant'})
  },[selected,app.sideBySide,app.prefs.singleLine])
  const search=()=>{setShowSearch(true); setTimeout(()=>input.current?.focus(),0)}
  const clear=()=>{setQuery(''); setShowSearch(false); if(app.query) app.setSearch('')}
  useEffect(()=>{
    if(query===app.query) return
    if(app.sending)return
    const timer=window.setTimeout(()=>app.setSearch(query),300)
    return ()=>window.clearTimeout(timer)
  },[query,app,app.query,app.sending])
  const drafts=app.folder?.role==='drafts' ? app.drafts : []
  const pinned=app.pinned(loc)
  return <section aria-label="Message list" id="folder-list" className="page list-page">
    <header className="toolbar list-tools">
      <MobileMenu app={app}/>
      {showSearch ? <div className="search"><Search/><input ref={input} placeholder={'Search '+folder} aria-label="Search this folder" disabled={app.sending} value={query} maxLength={200} onChange={e=>setQuery(e.target.value)}/>
        <IconButton label="Close search" shortcut="back" onClick={clear}><X/></IconButton></div> : <>
        <span className="crumb ellip" title={account+' / '+folder}>{account}{pastHeading && <><span> / </span>{folder}</>}</span>
        <IconButton label="Search this folder" className="search-toggle" shortcut="search" onClick={search}><Search/></IconButton>
      </>}
      <IconButton label="Refresh" shortcut="refresh" disabled={app.loading||app.more} onClick={()=>void app.refresh(true)}><RotateCw className={app.loading?'spin':''}/></IconButton>
      <IconButton label="Single-line view" className="single-line-toggle" aria-pressed={app.prefs.singleLine}
        onClick={()=>app.preference('singleLine',!app.prefs.singleLine)}><List/></IconButton>
      <LayoutButton app={app}/>
      <IconButton label="Compose" shortcut="compose" className="mobile" onClick={()=>app.compose()}><Pencil/></IconButton>
    </header>
    <div className="content-scroll" ref={view} onScroll={e=>{app.listScroll=e.currentTarget.scrollTop}}>
      <div className="page-column list-view">
        <div className="list-heading" ref={heading}>
          <h1 className="ellip" title={account+' / '+folder}>{folder}</h1>
          <IconButton label={pinned?'Unpin folder':'Pin folder'} className={'pin-button'+(pinned?' selected':'')} onClick={()=>app.pin(loc)}><Star fill={pinned?'currentColor':'none'}/></IconButton>
          {showSearch && <span className="search-account ellip" title={account}>{account}</span>}
          <Popover label="Filter messages" style={filter==='All'?'filter':'filter filtered'} button={<>{filter}<ChevronDown/></>}>
            {(['All','Unread','Flagged','Pinned'] as const).map(name=>
              <Action key={name} active={filter===name} shortcut={name==='Unread'?'unreadOnly':undefined} onClick={()=>app.filterBy(name)}>{name}</Action>)}
          </Popover>
        </div>
        {app.error && <div className="alert"><CloudOff/><span>{app.error}</span><button className="inline" onClick={()=>void app.refresh(true)}>Retry</button></div>}
        {drafts.length>0 && !query && <>
          <h3 className="day">Drafts on this PC</h3>
          {drafts.map(d=><div key={draftKey(d.account,d.mode,d.original)} className="local-draft">
            <button className="flat" onClick={()=>void app.resume(d)}><Pencil/><span className="ellip">{d.subject||d.to||d.text||'Reply'}</span></button>
            <IconButton label="Discard local draft" onClick={()=>{if(confirm('Discard this draft?'))app.dropDraft(draftKey(d.account,d.mode,d.original))}}><Trash2/></IconButton>
          </div>)}
        </>}
        <div className={'message-list'+(app.prefs.singleLine?' single-line':'')} ref={list}>
          {items.map((m,i)=>{
            const fixed=app.messagePinned(m)
            const group=fixed?'Pinned':dateGroup(m)
            const showDate=i===0||(app.messagePinned(items[i-1])?'Pinned':dateGroup(items[i-1]))!==group
            const sender=['sentitems','drafts'].includes(app.folder?.role??'')?'To '+label(m.to[0]):label(m.from)
            const current=selected===m.id
            return <MessageRow key={m.id} app={app} m={m} current={current} sender={sender} fixed={fixed}
              group={showDate?group:''} archived={archived} busy={app.busy} sending={app.sending}/>
          })}
        </div>
        {app.canPage && (app.next || app.atEnd) && <div className="list-tail" aria-live="polite">
          {app.moreError && <div className="alert" role="alert"><CloudOff/><span>{app.moreError.message}</span></div>}
          {app.moreNotice && <div>{app.moreNotice}</div>}
          {app.next ? <button className="soft more" disabled={app.more||app.busy} onClick={()=>void loadMore()}>
            {app.more?<><LoaderCircle className="spin"/>Loading…</>:app.moreError?'Retry':'Load more'}
          </button> : !!items.length && (query || filter!=='All'?'End of results':'End of folder')}
        </div>}
        {!items.length && !drafts.length && !app.error && <div className="empty">
          {app.loading ? <><LoaderCircle className="spin"/>Getting mail…</> : <>
            <CircleCheck/>{app.next?'No matches in loaded mail':query || filter!=='All'?'No matching messages':'This folder is empty'}
            {filter!=='All' && <button className="inline" onClick={()=>app.filterBy('All')}>Clear filter</button>}
          </>}
        </div>}
        {!app.demo && app.lastSync && !app.error && <div className="synced">Updated {app.lastSync.toLocaleTimeString(undefined,{hour:'numeric',minute:'2-digit'})}</div>}
      </div>
    </div>
  </section>
}

// A reply edit should not rebuild every row and all of its buttons. Pass the
// changing display inputs explicitly because the shared Mail instance is stable.
const MessageRow=memo(function MessageRow({app,m,current,sender,fixed,group,archived,busy,sending}:WithMail & {
  m:Item;current:boolean;sender:string;fixed:boolean;group:string;archived:boolean;busy:boolean;sending:boolean
}) {
  return <div>
    {group && <h3 className="day">{group}</h3>}
    <div className={'mail-row'+(!m.read?' unread':'')+(current?' current':'')}>
      <button className="row-open" aria-label={sender+', '+subject(m)+(m.read?'':', unread')+(fixed?', pinned':'')} data-message={m.id} aria-current={current?'true':undefined}
        onClick={()=>void app.open(m)} onDoubleClick={()=>{if(current)app.expandMessage()}} disabled={sending}>
        <span className="row-author" title={sender}>
          <span className="ellip">{sender}</span>
        </span>
        <span className="row-title ellip" title={subject(m)}>{subject(m)}</span>
        <span className="row-preview ellip">{m.preview}</span>
        <span className="row-meta">
          {fixed && <Pin className="pinned-mark" fill="currentColor"/>}
          {m.flagged && <Flag className="flag" fill="currentColor"/>}
          {m.hasFiles && <Paperclip/>}
          <time dateTime={m.date} title={fullDate(m.date)}>{itemDate(m.date)}</time>
        </span>
      </button>
      <IconButton className="read-toggle" label={m.read?'Mark unread':'Mark read'} shortcut="read" disabled={sending} onClick={()=>app.toggleRead(m)}>
        <span className="unread-mark" aria-hidden/>
      </IconButton>
      <div className="row-actions">
        <MessagePin app={app} item={m}/>
        <IconButton label={m.flagged?'Unflag':'Flag'} shortcut="flag" disabled={sending} onClick={()=>void app.update(m,{flagged:!m.flagged})}><Flag fill={m.flagged?'currentColor':'none'}/></IconButton>
        <IconButton label={archived?'Move to inbox':'Archive'} shortcut="archive" disabled={busy||sending} onClick={()=>app.archive(m)}>{archived?<Inbox/>:<Archive/>}</IconButton>
      </div>
    </div>
  </div>
})
