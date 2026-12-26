import { ChevronRight, CircleArrowUp, CirclePlus, Ellipsis, PanelLeft, Pencil, Plus, Settings, Star, X } from 'lucide-react'
import type { Folder } from './types'
import { same } from './types'
import { FolderGroups } from './FolderGroups'
import {hint} from './shortcuts'
import { FolderIconFor, IconButton, ThemeToggle } from './components'
import type { WithMail } from './components'

export function Sidebar({app}:WithMail) {
  const showAddresses=app.prefs.addresses
  const counts=(f:Folder)=>app.prefs.showCounts && f.unread>0 && f.role!=='deleteditems' && <span className="count">{f.unread}</span>
  return <>
    {app.sidebar && <button className="veil" tabIndex={-1} aria-label="Hide folders" onClick={()=>{app.sidebar=false;app.redraw()}}/>}
    <aside id="mailboxes" className={'sidebar'+(app.sidebar?' exposed':'')} aria-label="Mailboxes">
      <div className="compose-head">
        <button className="primary compose-button" disabled={app.sending} onClick={()=>app.compose()} {...hint('compose')}>
          <Pencil/>Compose
        </button>
        {app.sidebar && <IconButton autoFocus label="Close folders" shortcut="back" className="mobile" onClick={()=>{app.sidebar=false;app.redraw()}}><X/></IconButton>}
      </div>
      <div className="sidebar-scroll">
        <div className="favorites-heading"><h2>Favorites</h2>
          <IconButton label="Manage favorites" onClick={()=>app.sheet('favorites')}><Plus/></IconButton>
        </div>
        <nav aria-label="Favorites" className="pins">
          {app.pins.map(p=>{
            const f=app.find(p), account=app.accounts.find(a=>a.id===p.account)
            if(!f||!account) return null
            const active=same(p,app.active) && !app.composing
            const accountName=app.name(p.account), folderName=app.folderName(p.account,f)
            const caption=accountName+' · '+folderName
            return <button key={JSON.stringify([p.account,p.folder])} aria-current={active?'page':undefined} title={caption}
              aria-label={caption} className="favorite" onClick={()=>void app.go(p)}>
              <FolderIconFor folder={f}/>
              <span className="favorite-label">
                <span className="ellip pin-name">{accountName}</span>
                <span className="ellip">{folderName}</span>
                {showAddresses && <span className="address ellip">{account.address}</span>}
              </span>{counts(f)}
            </button>
          })}
          {!app.pins.length && <button className="add-pin" onClick={()=>app.sheet('favorites')}>Pin a folder</button>}
        </nav>
        <nav aria-label="Accounts" className="accounts">
          {app.accounts.map(a=>{
            const name=app.name(a.id)
            const expanded=app.expanded.has(a.id)
            return <section key={a.id} className="account">
              <div className="account-line">
                <button className="account-name" aria-expanded={expanded} aria-label={name+' folders'} title={name} onClick={()=>app.expand(a.id)}>
                  <span className="ellip">{name}</span><ChevronRight/>
                </button>
                <IconButton className="account-edit" label={'Edit '+name} onClick={()=>app.sheet('accounts',a.id)}><Ellipsis/></IconButton>
              </div>
              {expanded && <div className="folder-group">
                {app.problems[a.id] && <button className="small-error" onClick={()=>void app.retry(a.id)}>Couldn’t refresh · Retry</button>}
                <FolderGroups app={app} account={a.id} folders={app.folders[a.id]??[]} render={f=>{
                  const ref={account:a.id,folder:f.id}, pinned=app.pinned(ref)
                  const title=app.folderName(a.id,f)
                  return <div className="folder-line" key={f.id} style={{paddingLeft:Math.min(f.depth,5)*10}}>
                    <button className="subfolder" aria-current={same(ref,app.active)?'page':undefined} title={title}
                      onClick={()=>void app.go(ref)}>
                      <FolderIconFor folder={f}/><span className="ellip">{title}</span>{counts(f)}
                    </button>
                    <IconButton label={(pinned?'Unpin ':'Pin ')+name+' · '+title} className={'inline-star'+(pinned?' pinned':'')} onClick={()=>app.pin(ref)}>
                      <Star fill={pinned?'currentColor':'none'}/>
                    </IconButton>
                  </div>
                }}/>
              </div>}
            </section>
          })}
        </nav>
      </div>
      <div className="sidebar-bottom">
        {app.updateNotice && <div className="update-notice">
          <button className="update-link" onClick={()=>app.sheet('updates')}
            title={'Review Letter '+app.release.available}><CircleArrowUp/><span aria-live="polite">{app.updateNotice}</span></button>
          <IconButton label="Dismiss update notice" title="Dismiss until the next launch" onClick={()=>{
            app.dismissedUpdate=app.release.available??'';app.redraw()
          }}><X/></IconButton>
        </div>}
        {app.demo && <div className="sample-status"><span>Sample mail</span>
          <button className="inline" onClick={()=>app.sheet('connect')}><CirclePlus/>Connect</button>
        </div>}
        <div className="utilities">
          <button aria-label="Settings" {...hint('settings')} className="settings" onClick={()=>app.sheet('accounts')}><Settings/>Settings</button>
          <ThemeToggle app={app}/>
        </div>
      </div>
    </aside>
  </>
}
export function MobileMenu({app}:WithMail) {
  return <IconButton label="Show folders" className={'mobile'+(app.updateNotice?' with-update':'')}
    aria-expanded={app.sidebar} aria-controls="mailboxes"
    title={app.updateNotice?'Show folders · '+app.updateNotice:'Show folders'} onClick={()=>{app.sidebar=true;app.redraw()}}><PanelLeft/></IconButton>
}
