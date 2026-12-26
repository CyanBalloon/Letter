import { useEffect, useSyncExternalStore } from 'react'
import type { CSSProperties } from 'react'
import { createRoot } from 'react-dom/client'
import { CloudOff, LoaderCircle, Mail as Envelope } from 'lucide-react'
import '@fontsource-variable/inter'
import '@fontsource-variable/newsreader/standard.css'
import './style.css'
import './mail.css'
import './settings.css'
import './pane.css'
import { Mail } from './mail'
import { listenTray, request } from './bridge'
import { Sidebar, MobileMenu } from './Sidebar'
import { MailWorkspace } from './MailWorkspace'
import { fitsPane,wideWindow } from './layout'
import { handleShortcut } from './shortcuts'
import { Compose } from './Writer'
import { Notice } from './components'
import { Sheets } from './Sheets'

const app = new Mail()
const system=matchMedia('(prefers-color-scheme:dark)')
for(const media of [system,fitsPane,wideWindow])media.addEventListener('change',app.redraw)
// Once the sidebar is permanent the drawer must stop intercepting shortcuts.
matchMedia('(max-width:850px)').addEventListener('change',()=>{
  if(app.sidebar){app.sidebar=false;app.redraw()}
})
function App() {
  useSyncExternalStore(app.subscribe,app.snapshot)
  const dark=app.prefs.theme==='dark'||(app.prefs.theme==='system' && system.matches)
  useEffect(()=>{
    document.documentElement.dataset.theme=dark?'dark':'light'
    void request('theme',{dark}).catch(app.fail)
  },[dark])
  useEffect(()=>{
    const onFocus=()=>{if (!app.demo && !document.hidden && app.ready && (!app.lastSync || Date.now()-app.lastSync.getTime()>3000)) void app.refresh()}
    const timer=window.setInterval(onFocus,25000)
    const updateTimer=window.setInterval(()=>void app.checkUpdates(),60000)
    document.addEventListener('visibilitychange',onFocus)
    window.addEventListener('focus',onFocus)
    const shortcut=(e:KeyboardEvent)=>handleShortcut(app,e)
    document.addEventListener('keydown',shortcut)
    return ()=>{window.clearInterval(timer);window.clearInterval(updateTimer);window.removeEventListener('focus',onFocus);document.removeEventListener('visibilitychange',onFocus);document.removeEventListener('keydown',shortcut)}
  },[])
  if(app.fatal) return <div className="empty"><CloudOff/>{app.fatal}</div>
  if(!app.ready) return <div className="empty"><Envelope/>Opening Letter…</div>
  const error=app.problems[app.account]
  return <div className={'app'+(!app.prefs.serif?' sans-mail':'')} style={{'--reading':app.prefs.size+'px'} as CSSProperties}>
    <Sidebar app={app}/>
    <main inert={app.sidebar}>
      {app.composing ? <Compose app={app}/> : app.active ? <MailWorkspace app={app}/> :
        <><MobileMenu app={app}/><div className="empty">{error ? <>
          <CloudOff/><p>{error}</p><button className="soft" onClick={()=>void app.retry(app.account)}>Retry</button>
          <button className="inline" onClick={()=>app.sheet('accounts')}>Manage accounts</button></> :
          <><LoaderCircle className="spin"/>Opening {app.name(app.account)}…</>}</div></>}
      {!app.panel && <Notice app={app}/>}
    </main>
    {app.panel && <Sheets app={app}/>}
  </div>
}

createRoot(document.getElementById('root')!).render(<App/>)
listenTray(command=>{
  if(app.installing)return
  if(command==='restore')void app.checkOnOpen()
  if(command==='compose') {
    if(app.signing || app.busy || app.sending || app.composing) return
    app.sheet(null)
    app.compose()
  } else if(!app.demo && app.ready && (command==='refresh' || !app.lastSync || Date.now()-app.lastSync.getTime()>3000)) {
    void app.refresh()
  }
})
void app.init().then(()=>request('ready',{})).catch(app.fail)
