import { useEffect, useRef, useState } from 'react'
import { ArrowDown, ArrowLeft, ArrowUp, Check, ChevronRight, Download, ExternalLink, LoaderCircle, Monitor, Moon, Pencil, Plus, RefreshCw, RotateCw, Star, Sun, Trash2, X } from 'lucide-react'
import { desktop, request } from './bridge'
import { FolderIconFor, IconButton, Notice, Switch } from './components'
import type { WithMail } from './components'
import { newId } from './mail'
import { FolderGroups } from './FolderGroups'
import { shortcutList } from './shortcuts'
import { pictureSender } from './types'
import type { Account, Folder, Location, Sheet, Signature } from './types'

const tabs = {accounts:'Accounts',favorites:'Favorites',signatures:'Signatures',appearance:'Appearance',shortcuts:'Shortcuts',updates:'Updates'} as const
export function Sheets({app}:WithMail) {
  const dialog=useRef<HTMLDialogElement>(null)
  const panel=app.panel
  const close=()=>{ if(!app.signing) app.sheet(null) }
  useEffect(()=>{ const el=dialog.current; el?.showModal();return ()=>el?.close() },[])
  const compact=panel==='move'||panel==='connect'
  const title=panel==='move'?'Move to folder':panel==='connect'?'Connect Microsoft mail':'Settings'
  return <dialog ref={dialog} aria-label={title} className={compact?'compact':''}
    onCancel={e=>{e.preventDefault();close()}}
    onClick={e=>{ if(e.target===dialog.current) close() }}>
    <div className="sheet">
      <div className="sheet-title">
        {panel==='connect' && <IconButton label="Back to accounts" disabled={app.signing} onClick={()=>app.sheet('accounts')}><ArrowLeft/></IconButton>}
        <h2>{title}</h2>
        <IconButton label="Close settings" shortcut="back" disabled={app.signing||app.installing} onClick={close}><X/></IconButton>
      </div>
      {!compact && <nav className="tabs" aria-label="Settings pages">
        {Object.entries(tabs).map(([key,label])=>key==='updates'&&!app.version?null:<button key={key} aria-current={panel===key?'page':undefined} disabled={app.installing}
          onClick={()=>app.sheet(key as Sheet, app.panelAccount)}>{label}</button>)}
      </nav>}
      <div className="sheet-body" key={panel}>
        {panel==='accounts' && <Accounts app={app}/>}
        {panel==='appearance' && <Appearance app={app}/>}
        {panel==='favorites' && <Favorites app={app}/>}
        {panel==='signatures' && <Signatures app={app}/>}
        {panel==='connect' && <Connect app={app}/>}
        {panel==='move' && <MoveSheet app={app}/>}
        {panel==='shortcuts' && <Shortcuts/>}
        {panel==='updates' && <Updates app={app}/>}
      </div>
      <Notice app={app}/>
    </div>
  </dialog>
}

function Updates({app}:WithMail) {
  const {available,notes,problem,ready}=app.release
  const [reattach,setReattach]=useState(false)
  const blocked=app.busy||app.sending||app.signing||app.checking||app.installing
  return <section className="updates" aria-label="Letter updates">
    <div className="update-header">
      <img width="46" height="46" alt="" src="/letter.svg"/>
      <div><h3>Letter for Windows</h3><span className="quiet">Version {app.version}</span></div>
      <button className="soft" disabled={app.checking||app.downloading||app.installing} onClick={()=>void app.checkUpdates(true)}>
        <RefreshCw className={app.checking?'spin':''}/>{app.checking?'Checking…':'Check for updates'}
      </button>
    </div>
    {problem && <p className="update-error" role="alert">{problem}</p>}
    <div aria-live="polite">
      {available ? <>
        <h3>Letter {available} is {ready?'ready to install':'available'}</h3>
        {notes && <p className="release-notes">{notes}</p>}
        {ready ? <>
          <p className="note">Letter will save your settings and draft text, then reopen in your last folder.</p>
          {app.hasDraftFiles && <label className="reattach">
            <input type="checkbox" checked={reattach} onChange={e=>setReattach(e.target.checked)}/>
            I’ll reattach the files in my drafts after restarting.
          </label>}
          <button className="primary" disabled={blocked||(app.hasDraftFiles&&!reattach)} onClick={()=>void app.installUpdate()}>
            {app.installing?<><LoaderCircle className="spin"/>Restarting…</>:<><RotateCw/>Restart and update</>}
          </button>
        </> : <>
          <p className="note">Keep reading while Letter downloads the update. You choose when to restart.</p>
          <button className="primary" disabled={app.downloading||app.checking} onClick={()=>void app.downloadUpdate()}>
            {app.downloading?<><LoaderCircle className="spin"/>Downloading…</>:<><Download/>Download update</>}
          </button>
        </>}
      </> : app.checkedAt && !problem && !app.checking ?
        <p className="current-release"><Check/>You’re up to date</p> : null}
    </div>
    {!available && <p className="note">Letter checks for new versions when you open it. You choose when to download and install them.</p>}
  </section>
}

function PictureSenders({app,account}:WithMail & {account:Account}) {
  const [input,setInput]=useState('')
  const senders=app.pictureSenders(account.id)
  const address=pictureSender(input)
  const duplicate=senders.includes(address)
  return <details className="picture-senders">
    <summary>Automatic picture loading{senders.length>0 && ' ('+senders.length+')'}</summary>
    <p className="note">Always load pictures from these addresses in {app.name(account.id)}. Senders may see when you open their messages.</p>
    <form className="form-row" onSubmit={e=>{
      e.preventDefault()
      if(!address || duplicate)return
      app.setPictureSender(account.id,address,true)
      setInput('')
    }}>
      <input type="email" aria-label={'Sender address for '+account.address} placeholder="Sender email address"
        value={input} onChange={e=>setInput(e.target.value)} autoComplete="off" maxLength={320}/>
      <button className="soft" disabled={!address||duplicate}>{duplicate?'Already added':'Add sender'}</button>
    </form>
    {senders.map(sender=><div className="manage-line" key={sender}>
      <bdi>{sender}</bdi>
      <button className="inline" aria-label={'Stop loading pictures from '+sender}
        onClick={()=>app.setPictureSender(account.id,sender,false)}>Remove</button>
    </div>)}
  </details>
}

function AccountRow({app,account:a}:WithMail & {account:Account}) {
  const [alias,setAlias]=useState(app.name(a.id))
  const [remove,setRemove]=useState(false)
  const [saved,setSaved]=useState(false)
  const update=()=>{
    if(!app.rename(a.id,alias)) {setAlias(app.name(a.id));return}
    setAlias(app.name(a.id)); setSaved(true)
  }
  return <div className="account-setting">
    <div className="name-line"><label htmlFor={'alias-'+a.id}>{a.address}</label>
      {saved && <span className="saved"><Check/>Saved</span>}
    </div>
    <div className="form-row"><input id={'alias-'+a.id} aria-label={'Display name for '+a.address}
      value={alias} maxLength={64} onChange={e=>{setAlias(e.target.value);setSaved(false)}}
      onBlur={update} onKeyDown={e=>{if(e.key==='Enter')e.currentTarget.blur()}}/>
      <button className="soft" onClick={()=>app.sheet('signatures',a.id)}>Signatures<ChevronRight/></button>
    </div>
    {!app.demo && <PictureSenders app={app} account={a}/>}
    {!app.demo && <div className="manage-line">
      {remove ? <>
        <span>Remove this account and its local drafts? Your mailbox stays in Outlook.</span>
        <button className="inline" onClick={()=>setRemove(false)}>Cancel</button>
        <button className="inline danger" disabled={app.busy} onClick={()=>void app.disconnect(a.id)}>Remove</button>
      </> : <>
        <button className="inline" onClick={()=>app.sheet('connect',a.id)}>Sign in again</button>
        <button className="inline danger" onClick={()=>setRemove(true)}>Remove account</button>
      </>}
    </div>}
  </div>
}
function Accounts({app}:WithMail) {
  const accounts=[...app.accounts].sort((a,b)=>Number(b.id===app.panelAccount)-Number(a.id===app.panelAccount))
  return <>
    <div className="section-title"><h3>Account names</h3>
      <button className="primary" disabled={app.sending} onClick={()=>app.sheet('connect','')}><Plus/>Add account</button>
    </div>
    <p className="note">Use any name you like in Letter. Your email address and outgoing sender name stay the same.</p>
    {app.demo && <div className="info">These sample mailboxes are local. Connect your first account to switch to real mail.</div>}
    {accounts.map(a=><AccountRow key={a.id} app={app} account={a}/>)}
    <div className="option"><span>Show addresses in Favorites and From</span>
      <Switch label="Show email addresses" value={app.prefs.addresses} onChange={v=>app.preference('addresses',v)}/>
    </div>
  </>
}

function Connect({app}:WithMail) {
  const [alias,setAlias]=useState(''),[id,setId]=useState(app.clientId)
  const valid=/^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i.test(id.trim())
  const setup=(target:'portal'|'guide')=>{void request('setup',{target}).catch(app.fail)}
  const reconnect=!app.demo && app.accounts.find(a=>a.id===app.panelAccount)
  return <form className="connect" onSubmit={e=>{e.preventDefault();if(valid&&!app.signing)void app.connect(id,reconnect?'':alias,reconnect ? reconnect.id : undefined)}}>
    <p className="note">Choose a Hotmail, Outlook.com or Microsoft 365 mailbox, including Microsoft 365 through GoDaddy. Each account keeps its own folders.</p>
    {reconnect ? <p>Sign in to <b>{reconnect.address}</b> in your browser.</p> :
      <label>Account name <em>Optional</em>
        <input placeholder="Personal, Work, or any name" autoComplete="off" maxLength={64} value={alias} disabled={app.signing} onChange={e=>setAlias(e.target.value)}/>
      </label>}
    {(app.demo || !app.clientId) && <>
      <label>Microsoft application ID
        <input placeholder="Application (client) ID" disabled={app.signing} autoComplete="off" spellCheck={false} value={id} onChange={e=>setId(e.target.value)}/>
      </label>
      <details open={!app.clientId} className="setup">
        <summary>One-time Microsoft setup</summary>
        <ol>
          <li>Open <button type="button" className="inline" onClick={()=>setup('portal')}>App registrations <ExternalLink/></button> in Microsoft Entra. Choose <b>New registration</b> and name it Letter.</li>
          <li>For supported account types, choose <b>Any Entra ID tenant + Personal Microsoft accounts</b>.</li>
          <li>Set the redirect to <b>Public client/native (mobile &amp; desktop)</b> and <code>http://localhost</code>. Register the app.</li>
          <li>Open <b>API permissions → Add a permission → Microsoft Graph → Delegated permissions</b>. Keep <b>User.Read</b> and add <b>Mail.ReadWrite</b> and <b>Mail.Send</b>.</li>
          <li>Copy the <b>Application (client) ID</b> from Overview into Letter. Never paste a password or client secret.</li>
        </ol>
        <p className="note">If registration is restricted, ask your Microsoft 365 administrator. <button type="button" className="inline" onClick={()=>setup('guide')}>Microsoft guide <ExternalLink/></button></p>
      </details>
    </>}
    {!desktop && <div className="info">Browser preview only. Open Letter.exe for Microsoft sign-in.</div>}
    {app.connectingError && <div className="alert" role="alert">{app.connectingError}</div>}
    <div className="connect-actions">
      {app.signing ? <><span className="waiting"><LoaderCircle className="spin"/>Finish in your browser…</span>
        <button className="soft" type="button" onClick={()=>void request('cancelSignIn',{}).catch(app.fail)}>Cancel sign-in</button></> :
        <button className="primary" disabled={!valid||!desktop||app.sending} type="submit">Sign in with Microsoft <ExternalLink/></button>}
    </div>
  </form>
}

function AccountChoice({app,onSelect,selected}:WithMail & {onSelect:(s:string)=>void;selected:string}) {
  return <select aria-label="Account" value={selected} onChange={e=>onSelect(e.target.value)}>
    {app.accounts.map(a=><option key={a.id} value={a.id}>{app.name(a.id)}</option>)}
  </select>
}
function Favorites({app}:WithMail) {
  const [selected,setSelected]=useState(app.panelAccount || app.account)
  const [edit,setEdit]=useState<Location>()
  const [alias,setAlias]=useState('')
  const pins=app.pins
  const row=(account:string,f:Folder,index=-1)=>{
    const ref={account,folder:f.id}, name=app.folderName(account,f), caption=app.name(account)+' · '+name
    const editing=edit?.account===account && edit.folder===f.id
    const update=()=>{app.renameFolder(account,f,alias);setEdit(undefined)}
    return <div className="pin-editor" key={JSON.stringify([account,f.id])} style={{paddingLeft:index>=0?0:Math.min(f.depth,5)*12}}>
      <FolderIconFor folder={f}/>
      {editing ? <>
        <input autoFocus maxLength={60} placeholder={f.name} aria-label="Folder name" value={alias} onChange={e=>setAlias(e.target.value)} onKeyDown={e=>{if(e.key==='Enter')update()}}/>
        <IconButton label="Save folder name" onClick={update}><Check/></IconButton>
        <IconButton label="Cancel rename" onClick={()=>setEdit(undefined)}><X/></IconButton>
      </> : <>
        <span className="ellip" title={caption}>{index>=0?caption:name}</span>
        <IconButton label={'Rename '+caption} onClick={()=>{setAlias(name);setEdit(ref)}}><Pencil/></IconButton>
        {index>=0 && <>
          <IconButton disabled={!index} label={'Move up '+caption} onClick={()=>app.reorder(ref,-1)}><ArrowUp/></IconButton>
          <IconButton disabled={index===pins.length-1} label={'Move down '+caption} onClick={()=>app.reorder(ref,1)}><ArrowDown/></IconButton>
        </>}
        <IconButton className={index>=0?'active-star':''} label={(index>=0?'Unpin ':'Pin ')+caption} onClick={()=>app.pin(ref)}><Star fill={index>=0?'currentColor':'none'}/></IconButton>
      </>}
    </div>
  }
  const more=(app.folders[selected]||[]).filter(f=>!app.pinned({account:selected,folder:f.id}))
  return <>
    <h3>Pinned folders</h3>
    <p className="note">Each shortcut opens one folder in one account. Renaming a folder here only changes its label in Letter.</p>
    <div className="pin-rows">
      {pins.map((p,i)=>{const f=app.find(p);return f ? row(p.account,f,i) : <div className="pin-editor" key={i}>Folder unavailable<button className="inline" onClick={()=>app.pin(p)}>Unpin</button></div>})}
    </div>
    <div className="section-title"><h3>Other folders</h3><AccountChoice app={app} selected={selected} onSelect={setSelected}/></div>
    <div className="pin-rows"><FolderGroups app={app} account={selected} folders={more} render={f=>row(selected,f)}/>{!more.length&&<p className="note">No more folders to pin.</p>}</div>
  </>
}

function Signatures({app}:WithMail) {
  const [selected,setSelected]=useState(app.panelAccount||app.account)
  const prefs=app.options(selected)
  const [current,setCurrent]=useState(prefs?.defaultSignature||prefs?.signatures[0]?.id||'')
  const [remove,setRemove]=useState(false)
  if(!prefs) return <p>Connect an account to edit its signatures.</p>
  const sig=prefs.signatures.find(s=>s.id===current)
  const patch=(values:Partial<Signature>)=>{if(sig){Object.assign(sig,values);app.save()}}
  const add=()=>{
    const id=newId()
    const s={id,name:'Signature '+(prefs.signatures.length+1),text:''}
    prefs.signatures.push(s)
    if(!prefs.defaultSignature) prefs.defaultSignature=id
    setCurrent(id);setRemove(false);app.save()
  }
  const del=()=>{
    prefs.signatures=prefs.signatures.filter(s=>s.id!==current)
    if(prefs.defaultSignature===current) prefs.defaultSignature=prefs.signatures[0]?.id||''
    setCurrent(prefs.signatures[0]?.id||''); setRemove(false);app.save()
  }
  return <>
    <div className="section-title"><h3>Signatures</h3>
      <AccountChoice app={app} selected={selected} onSelect={id=>{
        setSelected(id); const p=app.options(id); setCurrent(p.defaultSignature||p.signatures[0]?.id||'');setRemove(false)
      }}/>
    </div>
    <p className="note">Set a default for each account. You can switch signatures while writing.</p>
    <div className="sig-list">
      {prefs.signatures.map(s=><button key={s.id} className={'soft'+(current===s.id?' chosen':'')} onClick={()=>{setCurrent(s.id);setRemove(false)}}>
        {s.name||'Untitled'}{s.id===prefs.defaultSignature&&<Check/>}
      </button>)}
      <button className="soft" onClick={add}><Plus/>Add signature</button>
    </div>
    {sig && <>
      <label>Signature name<input value={sig.name} placeholder="Signature name" maxLength={40} onChange={e=>patch({name:e.target.value})}
        onBlur={()=>{if(!sig.name.trim())patch({name:'Untitled'})}}/></label>
      <label>Signature text<textarea rows={5} maxLength={8000} value={sig.text} placeholder="Your name and contact details" onChange={e=>patch({text:e.target.value})}/></label>
      <div className="option"><span>Use by default for {app.name(selected)}</span><Switch label="Default signature" value={prefs.defaultSignature===current}
        onChange={yes=>{prefs.defaultSignature=yes?current:'';app.save()}}/></div>
      {remove ? <div className="inline-check"><span>Delete this signature?</span><button className="soft" onClick={()=>setRemove(false)}>Cancel</button><button className="soft danger" onClick={del}>Delete</button></div>
        : <button className="inline danger" onClick={()=>setRemove(true)}><Trash2/>Delete signature</button>}
    </>}
  </>
}

function Appearance({app}:WithMail) {
  return <>
    <h3>Theme</h3>
    <div className="theme-choices">
      {(['light','dark','system'] as const).map((key,i)=>{
        const Icon=[Sun,Moon,Monitor][i]
        return <button key={key} aria-pressed={app.prefs.theme===key} onClick={()=>app.preference('theme',key)}><Icon/>{['Light','Dark','System'][i]}</button>
      })}
    </div>
    <h3>Reading pane</h3>
    <div className="theme-choices pane-choices">
      {(['auto','side','full'] as const).map((key,i)=><button key={key} aria-pressed={app.prefs.layout===key} onClick={()=>app.setLayout(key)}>
        {['Automatic','Side by side','Full page'][i]}
      </button>)}
    </div>
    <p className="note">Automatic shows mail on the right in wide windows. Drag the divider to resize, or double-click it to reset. Narrow windows always use full pages.</p>
    <div className="type-preview">
      <span>Dear Alex,</span>
      <span>A little room for the words.</span>
    </div>
    <div className="option">Reading size <input aria-label="Reading size" type="range" min="16" max="29" value={app.prefs.size}
      onChange={e=>app.preference('size',Number(e.target.value))}/><span>{app.prefs.size} px</span></div>
    <div className="option">Serif text in messages<Switch label="Serif text" value={app.prefs.serif} onChange={v=>app.preference('serif',v)}/></div>
    <div className="option">Show unread counts<Switch label="Unread counts" value={app.prefs.showCounts} onChange={v=>app.preference('showCounts',v)}/></div>
    <div className="option">Mark messages as read when opened<Switch label="Mark as read on open" value={app.prefs.markRead} onChange={v=>app.preference('markRead',v)}/></div>
  </>
}
function Shortcuts() {
  return <>{desktop&&<p className="note">Close or minimize Letter to keep it in the system tray. Click the envelope to reopen it or right-click for more actions.</p>}
  {shortcutList.map(({name,description,keys})=>
    <div className="option" key={name}>{description}<kbd>{keys}</kbd></div>)}</>
}
function MoveSheet({app}:WithMail) {
  return <>
    <p className="note">Choose a folder in {app.name(app.account)}.</p>
    <FolderGroups app={app} account={app.account} folders={(app.folders[app.account]??[]).filter(f=>f.id!==app.folder?.id)} render={f=>
      <button className="menu-row" key={f.id} style={{paddingLeft:12+Math.min(f.depth,6)*14}} onClick={()=>{if(app.letter)void app.move(app.letter.item,f)}}>
        <FolderIconFor folder={f}/>{app.folderName(app.account,f)}
      </button>}/>
  </>
}
