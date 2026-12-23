import { useEffect, useState, type ReactNode } from 'react'
import { Archive, ArrowLeft, ChevronLeft, ChevronRight, CloudOff, Download, Ellipsis, ExternalLink, FileText, Flag, FolderInput, Forward, Inbox, Mail, Maximize2, Minimize2, Reply, ReplyAll, Trash2, X } from 'lucide-react'
import { Action, IconButton, LayoutButton, MessagePin, Popover } from './components'
import type { WithMail } from './components'
import {hint} from './shortcuts'
import {showsPane} from './layout'
import { MobileMenu } from './Sidebar'
import { fileSize, fullDate, itemDate, label, short, subject } from './types'
import { Writer } from './Writer'
import { HtmlBody } from './HtmlBody'
import type { DisplayMode } from './HtmlBody'

// Outlook sometimes flattens links to "label<destination>" in text-only mail.
// Preserve the target intact, including Safe Links, without printing it twice.
function linkedText(text:string,follow:(url:string)=>void) {
  const result:ReactNode[]=[]
  let offset=0
  for (const match of text.matchAll(/<((?:https?:\/\/|mailto:)[^\s<>"']+)>|(https?:\/\/[^\s<>"']+)/gi)) {
    const raw:string=match[1]||match[2].replace(/[.,;!?]+$/,'')
    let url:URL
    try {url=new URL(raw)}catch {continue}
    if(url.username||url.password)continue
    let before=text.slice(offset,match.index)
    const address=url.protocol==='mailto:'
    let caption=address?url.pathname:raw.length>90?url.hostname+'…':raw
    if(match[1]) {
      const label=address ? before.match(/[^\s<>]+@[^\s<>]+$/)?.[0] : before.match(/(?:^|[\n.!?])([^\n<>]{1,75}\S)$/)?.[1]
      if (label && (!address||url.pathname.toLowerCase()===label.toLowerCase())) {
        caption=label.trimStart()
        before=before.slice(0,-caption.length)
      }
    }
    result.push(before,<a key={match.index} href="#" title={address?url.pathname:url.hostname}
      onClick={event=>{event.preventDefault();follow(url.href)}}>{caption}</a>)
    offset=match.index+(match[1]?match[0].length:raw.length)
  }
  result.push(text.slice(offset))
  return result
}

function Content({app,text}:WithMail & {text:string}) {
  const [quotes,setQuotes]=useState(false)
  const lines=text.replace(/\r/g,'').trim()
  const start=lines.search(/\n(?=_{8,}\n(?:From|De|Von):|On [^\n]{1,300} wrote:\n|-----Original Message-----)/i)
  const visible=start===-1||quotes ? lines : lines.slice(0,start).trimEnd()
  return <>
    <div className="letter-body">{linkedText(visible,url=>app.follow(url))}</div>
    {start!==-1 && <button className="inline quotes" onClick={()=>setQuotes(!quotes)}>{quotes?'Hide earlier messages':'Show earlier messages'}</button>}
  </>
}

export function Reader({app}:WithMail) {
  const [details,setDetails]=useState(false)
  const [display,setDisplay]=useState<DisplayMode>('formatted')
  const data=app.letter!, m=data.item, archived=app.folder?.role==='archive'
  const items=app.visibleItems
  const i=items.findIndex(row=>row.id===m.id)
  const side=app.sideBySide
  const expanded=app.fullMessage && showsPane(app.prefs.layout)
  const archiveTitle=archived?'Move to inbox':'Archive'
  const sender=label(m.from)
  const blocked=app.busy||app.sending
  useEffect(()=>{
    if(app.mode!=='reply') document.querySelector<HTMLTextAreaElement>('.writer textarea')?.focus()
  },[app.mode])
  return <section id="reading-pane" className="page reader-page" aria-label={side?'Reading pane':'Message'}>
    <header className="toolbar reader-tools">
      {!side && <>
        <MobileMenu app={app}/>
        <IconButton label={expanded?'Return to side view':'Back to folder'} shortcut="back" onClick={()=>app.back()} disabled={app.sending}>
          {expanded?<Minimize2/>:<ArrowLeft/>}
        </IconButton>
        <button className="crumb ellip" onClick={()=>app.back(true)} title={app.name(app.account)+' / '+app.currentName}>{app.name(app.account)} <span>/</span> {app.currentName}</button>
        <span className="spacer"/>
      </>}
      {side && !m.isDraft && <IconButton label="Reply" shortcut="reply" className="reply-button" onClick={()=>app.startReply('reply')} disabled={blocked}><Reply/></IconButton>}
      <MessagePin app={app} item={m}/>
      <button className="archive-button flat" onClick={()=>app.archive(m)} disabled={blocked} aria-label={archiveTitle} {...hint('archive',archiveTitle)}>
        {archived?<Inbox/>:<Archive/>}<span>{archiveTitle}</span>
      </button>
      {app.folder?.role!=='deleteditems' && <IconButton label="Move to Deleted Items" shortcut="remove" onClick={()=>app.remove(m)} disabled={blocked}><Trash2/></IconButton>}
      <Popover label="More actions" style="tool-more" side={side?'start':'end'} button={<Ellipsis/>} disabled={blocked}>
        {!m.isDraft && <>
          <Action shortcut="reply" onClick={()=>app.startReply('reply')}><Reply/>Reply</Action>
          <Action shortcut="replyAll" onClick={()=>app.startReply('replyAll')}><ReplyAll/>Reply all</Action>
          <Action shortcut="forward" onClick={()=>app.startReply('forward')}><Forward/>Forward</Action>
          <hr/>
        </>}
        <Action shortcut="flag" caption={m.flagged?'Remove flag':'Flag'} onClick={()=>void app.update(m,{flagged:!m.flagged})}><Flag/>{m.flagged?'Remove flag':'Flag'}</Action>
        <Action shortcut="read" caption={m.read?'Mark as unread':'Mark as read'} onClick={()=>app.toggleRead(m)}><Mail/>Mark as {m.read?'unread':'read'}</Action>
        <Action shortcut="move" onClick={()=>app.sheet('move')}><FolderInput/>Move to folder</Action>
        {data.html && <>
          <hr/>
          <Action onClick={()=>setDisplay(display==='simple'?'formatted':'simple')}>{display==='simple'?'Show formatted message':'Show simplified text'}</Action>
          {display!=='simple' && <Action onClick={()=>setDisplay(display==='original'?'formatted':'original')}>{display==='original'?'Match Letter theme':'Use original colors'}</Action>}
        </>}
        {!app.demo && <Action shortcut="refresh" caption="Refresh folder" onClick={()=>void app.refresh(true)}>Refresh folder</Action>}
        {data.webLink && <Action onClick={()=>app.openLink(data.webLink)}><ExternalLink/>Open in Outlook</Action>}
      </Popover>
      {side && <span className="spacer"/>}
      <div className="nav-pair">
        <IconButton label="Previous message" shortcut="previous" disabled={i<1||blocked} onClick={()=>app.neighbor(-1)}><ChevronLeft/></IconButton>
        {side&&i>=0&&<span className="message-position">{i+1} <span>/</span> {items.length}{app.next?'+':''}</span>}
        <IconButton label="Next message" shortcut="next" disabled={i<0||i>=items.length-1||blocked} onClick={()=>app.neighbor(1)}><ChevronRight/></IconButton>
      </div>
      {side ? <div className="reader-window">
        <IconButton label="Expand message" shortcut="open" onClick={()=>app.expandMessage()}><Maximize2/></IconButton>
        <IconButton label="Close message" shortcut="back" onClick={()=>app.back()} disabled={app.sending}><X/></IconButton>
      </div> : !expanded && <LayoutButton app={app}/>}
    </header>
    <div className="content-scroll">
      <article className="page-column letter-view">
        {!side && app.error && <div className="alert"><CloudOff/><span>{app.error}</span><button className="inline" onClick={()=>void app.refresh(true)}>Retry</button></div>}
        <h1>{subject(m)} {m.flagged && <Flag size={22} fill="currentColor" className="flag"/>}</h1>
        <div className="byline">
          <div className="avatar" aria-hidden>{short(sender)}</div>
          <button className="contact" title="Message details" aria-expanded={details} onClick={()=>setDetails(!details)}>
            <span className="sender ellip">{sender}</span>
            <span className="address ellip">to {app.folder?.role==='sentitems' ? label(m.to[0]) : 'me'} <span className="dot">·</span> {app.name(app.account)}</span>
          </button>
          <span className="spacer"/>
          <time title={fullDate(m.date)} dateTime={m.date}>{itemDate(m.date)}</time>
        </div>
        {details && <dl className="details">
          <dt>From</dt><dd>{m.from.address}</dd>
          <dt>To</dt><dd>{m.to.map(t=>t.address).join(', ')}</dd>
          {!!data.cc.length && <><dt>Cc</dt><dd>{data.cc.map(t=>t.address).join(', ')}</dd></>}
          <dt>Date</dt><dd>{fullDate(m.date)}</dd>
        </dl>}
        {data.html ? <HtmlBody key={JSON.stringify([app.account,m.id,m.from.address])} app={app} data={data} mode={display}/> : <Content app={app} text={data.text}/>}
        {data.missingFiles && <div className="alert">Some attachments could not load.
          {data.webLink && <button className="inline" onClick={()=>app.openLink(data.webLink)}>Open in Outlook</button>}
        </div>}
        {data.files.length>0 && <div className="attachments received">{data.files.map(f=><button key={f.id} className="file"
          onClick={()=>f.canSave?void app.download(f):app.openLink(data.webLink)} title={f.canSave?'Save attachment':'Open in Outlook'}>
          <FileText/>{f.name}<small>{fileSize(f.size)}</small>{f.canSave?<Download/>:<ExternalLink/>}</button>)}
        </div>}
        {m.isDraft ? <button className="soft" onClick={()=>app.openLink(data.webLink)}>Edit draft in Outlook <ExternalLink/></button> :
          <Writer key={app.draftId} app={app}/>}
      </article>
    </div>
  </section>
}
