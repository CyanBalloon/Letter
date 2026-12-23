import { useLayoutEffect, useRef, useState } from 'react'
import { ArrowLeft, Check, ChevronDown, CornerUpLeft, Forward, LoaderCircle, Paperclip, PenTool, ReplyAll, Trash2, X } from 'lucide-react'
import { Action, IconButton, Popover } from './components'
import type { WithMail } from './components'
import { MobileMenu } from './Sidebar'
import {hint} from './shortcuts'
import { fileSize, label } from './types'

export function Compose({app}:WithMail) {
  return <div className="page">
    <header className="toolbar">
      <MobileMenu app={app}/>
      <IconButton label="Close compose" shortcut="back" onClick={()=>app.back()} disabled={app.sending}><ArrowLeft/></IconButton>
      <span className="crumb">New message</span>
      <span className="spacer"/>{(app.draft.text||app.draft.to||app.draft.subject) && <span className="quiet saved"><Check/>Saved on this PC</span>}
    </header>
    <div className="content-scroll">
      <div className="page-column compose-view">
        <h1>New message</h1>
        <Writer app={app} key={app.draftId}/>
      </div>
    </div>
  </div>
}

export function Writer({app}:WithMail) {
  const d=app.draft, options=app.options(d.account), signature=app.signature
  const compose=d.mode==='new', forward=d.mode==='forward', reply=!compose && !forward
  const [more,setMore]=useState(!!(d.cc||d.bcc))
  const [discard,setDiscard]=useState(false)
  const [confirmSubject,setConfirmSubject]=useState(false)
  const [adding,setAdding]=useState(false)
  const attachments=useRef<HTMLInputElement>(null)
  const body=useRef<HTMLTextAreaElement>(null)
  const first=useRef<HTMLInputElement>(null)
  useLayoutEffect(()=>{
    const t=body.current
    if(!t) return
    const resize=()=>{ t.style.height='0px'; t.style.height=t.scrollHeight+'px' }
    resize()
    let width=t.clientWidth
    const observer=new ResizeObserver(()=>{
      if(t.clientWidth!==width){width=t.clientWidth;resize()}
    })
    observer.observe(t)
    return ()=>observer.disconnect()
  },[d.text,app.prefs.size,app.prefs.serif])
  useLayoutEffect(()=>{ if(compose||forward) first.current?.focus() },[compose,forward])
  const send=(archive=false)=>{
    if(adding || app.sending) return
    if(compose && !d.subject.trim() && d.to && !confirmSubject) {setConfirmSubject(true);return}
    setConfirmSubject(false);void app.send(archive)
  }
  const canArchive=reply && app.folder?.role!=='archive' && app.special(d.account,'archive')
  const caption=app.name(d.account)
  const address=app.accounts.find(a=>a.id===d.account)?.address
  return <form className={'writer'+(compose?' is-new':'')} autoComplete="off"
    onKeyDown={e=>{
      if(e.key!=='Enter' || e.ctrlKey || e.metaKey || e.nativeEvent.isComposing || !(e.target instanceof HTMLInputElement))return
      e.preventDefault()
      const fields=Array.from(e.currentTarget.querySelectorAll<HTMLElement>('.write-line input,textarea'))
      fields[fields.indexOf(e.target)+1]?.focus()
    }} onSubmit={e=>{e.preventDefault();if(!discard && !confirmSubject)send()}}>
    <fieldset disabled={app.sending}>
      <div className="writer-head">
        <div className="sender-choice">
          <span>From</span>
          <Popover label="Sending account" side="start" button={<><span className="ellip">{app.prefs.addresses ? address : caption}</span><ChevronDown/></>}>
            {app.accounts.filter(a=>compose||a.id===d.account).map(a=>
              <Action key={a.id} active={a.id===d.account} onClick={()=>{if(compose)app.compose(a.id)}}>
                <span className="menu-contact"><b>{app.name(a.id)}</b><small>{a.address}</small></span>
              </Action>)}
            {!compose && <p className="menu-hint">Replies stay with the receiving mailbox.</p>}
            {compose && app.accounts.length>1 && <p className="menu-hint">Each account keeps a separate draft.</p>}
            <Action onClick={()=>app.sheet('accounts',d.account)}>Edit account name</Action>
          </Popover>
        </div>
        <Popover style="signature-choice" label="Choose signature" button={<><PenTool/><span className="ellip"><span className="prefix">Signature · </span>{signature?.name??'None'}</span><ChevronDown/></>}>
          <Action active={!signature} onClick={()=>app.write({signature:''})}>No signature</Action>
          {options?.signatures.map(s=><Action key={s.id} active={d.signature===s.id} onClick={()=>app.write({signature:s.id})}>{s.name}</Action>)}
          <hr/><Action onClick={()=>app.sheet('signatures',d.account)}>Manage signatures</Action>
        </Popover>
      </div>
      {reply && d.mode==='replyAll' && <div className="reply-target"><ReplyAll/>Reply all · {app.letter && [app.letter.item.from,...app.letter.item.to,...app.letter.cc].filter(t=>t.address.toLowerCase()!==address?.toLowerCase()).map(label).join(', ')}</div>}
      {reply && d.mode==='reply' && !!app.letter?.replyTo.length && app.letter.replyTo[0].address!==app.letter.item.from.address &&
        <div className="reply-target"><CornerUpLeft/>Reply to {app.letter.replyTo.map(c=>c.address).join(', ')}</div>}
      {!reply && <>
        {forward && <div className="reply-target"><Forward/>Forward this message</div>}
        <div className="write-line"><label htmlFor="to">To</label>
          <input id="to" ref={first} value={d.to} spellCheck={false} placeholder="Email address" onChange={e=>app.write({to:e.target.value})}/>
          <button type="button" className="inline" aria-expanded={more} onClick={()=>setMore(!more)}>Cc / Bcc</button>
        </div>
        {more && <>{(['cc','bcc'] as const).map(field=><div className="write-line" key={field}>
          <label htmlFor={field}>{field==='cc'?'Cc':'Bcc'}</label>
          <input id={field} value={d[field]} spellCheck={false} onChange={e=>app.write({[field]:e.target.value})}/>
        </div>)}</>}
        {compose && <div className="write-line subject-line"><input aria-label="Subject" value={d.subject} maxLength={255} placeholder="Subject" onChange={e=>{setConfirmSubject(false);app.write({subject:e.target.value})}}/></div>}
      </>}
      <div className="writing">
        <textarea ref={body} aria-label={reply?'Reply text':'Message text'} rows={reply?1:6} placeholder={reply?'Write a reply…':'Write a message…'} maxLength={300000} value={d.text}
          onChange={e=>app.write({text:e.target.value})}/>
        {signature?.text && <div className="signature">{signature.text.split('\n').map((line,i)=><div key={i}>{line||<br/>}</div>)}</div>}
      </div>
      {!!app.attachments.length && <div className="attachments">{app.attachments.map((f,i)=><div className="file" key={i}>
        <Paperclip/>{f.name}<small>{fileSize(f.data.length*0.75)}</small>
        <IconButton label={'Remove '+f.name} onClick={()=>app.detach(i)}><X/></IconButton>
      </div>)}</div>}
      {d.hadFiles && !app.attachments.length && <div className="warn-line">Files aren’t saved with drafts. Reattach them or <button className="inline" type="button" onClick={()=>app.write({hadFiles:false})}>continue without files</button>.</div>}
      {discard ? <div className="inline-check"><span>Discard this draft?</span>
        <button type="button" className="soft" onClick={()=>setDiscard(false)}>Keep writing</button>
        <button type="button" className="soft danger" onClick={()=>{app.dropDraft();setDiscard(false);if(compose)app.back();else app.reply('reply')}}>Discard</button>
      </div> : confirmSubject ? <div className="inline-check"><span>Send without a subject?</span>
        <button type="button" className="soft" onClick={()=>setConfirmSubject(false)}>Cancel</button>
        <button type="button" className="primary" onClick={()=>send()}>Send anyway</button>
      </div> : <div className="send-row">
        <div className="send-group">
          <button type="submit" {...hint('send','Send')} className="primary send-main" disabled={app.busy||adding}>
            {app.sending?<LoaderCircle className="spin"/>:'Send'}
          </button>
          {canArchive && <Popover label="Sending options" side="start" button={<ChevronDown/>} style="send-options">
            <Action shortcut="send" caption="Send" onClick={()=>send()}>Send</Action><Action shortcut="sendArchive" caption="Send &amp; archive" onClick={()=>send(true)}>Send &amp; archive</Action>
          </Popover>}
        </div>
        {canArchive && <button className="flat send-archive" {...hint('sendArchive','Send & archive')} type="button" disabled={app.busy||adding} onClick={()=>send(true)}>Send &amp; archive</button>}
        <input type="file" multiple ref={attachments} hidden onChange={e=>{
          const list=Array.from(e.target.files??[]);e.target.value=''
          if(list.length){setAdding(true);void app.attach(list).finally(()=>setAdding(false))}
        }}/>
        <IconButton label="Attach files" className="attach-files" shortcut="attach" disabled={adding} onClick={()=>attachments.current?.click()}>{adding?<LoaderCircle className="spin"/>:<Paperclip/>}</IconButton>
        <span className="spacer"/>
        <IconButton label="Discard draft" onClick={()=>{if(d.text||d.to||d.subject||d.cc||d.bcc||app.attachments.length)setDiscard(true);else if(compose)app.back();else app.reply('reply')}}><Trash2/></IconButton>
      </div>}
    </fieldset>
  </form>
}
