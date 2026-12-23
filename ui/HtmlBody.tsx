import {useCallback, useEffect, useLayoutEffect, useRef, useState} from 'react'
import DOMPurify from 'dompurify'
import { ExternalLink, ImageOff } from 'lucide-react'
import {emptyFrame, renderMessage} from './mailDocument'
import {desktop,request} from './bridge'
import {frameShortcut} from './shortcuts'
import type {WithMail} from './components'
import type {Body} from './types'
import {pictureSender} from './types'

export type DisplayMode='formatted'|'original'|'simple'
export function HtmlBody({app,data,mode}:WithMail&{data:Body;mode:DisplayMode}) {
  const frame=useRef<HTMLIFrameElement>(null)
  const [loaded,setLoaded]=useState(false)
  const [fallback,setFallback]=useState('')
  const [external,setExternal]=useState<string[]>([])
  const [pictures,setPictures]=useState<Record<string,string>|null>(null)
  const [loading,setLoading]=useState(false)
  const [failed,setFailed]=useState(false)
  const attempted=useRef(false)
  const account=app.account, sender=pictureSender(data.item.from.address)
  const automatic=desktop && !app.demo && !!sender && app.pictureSenders(account).includes(sender)
  const dark=app.prefs.theme==='dark'||(app.prefs.theme==='system'&&matchMedia('(prefers-color-scheme:dark)').matches)
  const size=app.prefs.size,serif=app.prefs.serif
  useLayoutEffect(()=>{
    if(!frame.current||!loaded||!data.html||mode==='simple') return
    try {
      const result=renderMessage(frame.current,data,dark,mode==='original',size,serif,url=>app.follow(url),pictures??{})
      setExternal(result.external)
      setFallback(result.text || data.item.preview)
      setFailed(false)
      const doc=frame.current.contentDocument
      doc?.addEventListener('keydown',frameShortcut)
      return ()=>{result.dispose();doc?.removeEventListener('keydown',frameShortcut)}
    } catch {
      const node=DOMPurify.sanitize(data.html,{RETURN_DOM:true,ALLOWED_TAGS:['div','p','br']})
      setFallback(node?.textContent?.trim() || data.item.preview)
      setFailed(true)
    }
  },[app,loaded,data.html,data.inlineImages,dark,mode,size,serif,pictures])
  const plain=failed || mode==='simple'
  const loadPictures=useCallback(async()=>{
    if(loading||pictures||plain||!external.length||!desktop||app.demo)return
    if(app.account!==account || app.letter?.item.id!==data.item.id)return
    setLoading(true)
    try {
      setPictures(await request('pictures',{urls:external.slice(0,20)}))
    }catch(e){app.fail(e)}finally{setLoading(false)}
  },[app,account,data.item.id,external,loading,pictures,plain])
  useEffect(()=>{
    if(!automatic){attempted.current=false;return}
    if(attempted.current || plain || loading || pictures || !external.length)return
    // Try once per open message, including when the preference is enabled
    // here. A failed request must not retry on every render.
    attempted.current=true
    void loadPictures()
  },[automatic,plain,loading,pictures,external,loadPictures])
  const alwaysLoad=()=>{
    app.setPictureSender(account,sender,true)
    app.notify('Always loading pictures from '+sender+' in '+app.name(account)+'.',
      {action:'Undo',run:()=>app.setPictureSender(account,sender,false)})
  }
  return <>
    {(failed||(!plain && external.length>0)) && <div className="image-note"><ImageOff/>
      {failed?'Showing simplified text.':pictures?'Some pictures couldn’t load.':'External images are hidden.'}
      {!plain && desktop && !app.demo && !pictures && <>
        <button className="inline" disabled={loading} title="Load pictures for this message. The sender may see that you opened it."
          onClick={()=>void loadPictures()}>{loading?'Loading…':'Load pictures'}</button>
        {sender && !automatic && <button className="inline" disabled={loading} onClick={alwaysLoad}
          title={'Always load pictures from '+sender+' in '+app.name(account)+'. The sender may see when you open their messages.'}>
          Always load from this sender</button>}
      </>}
      {data.webLink && <button className="inline" onClick={()=>app.openLink(data.webLink)}>Open in Outlook<ExternalLink/></button>}
    </div>}
    <div className={'html-body'+(mode==='original'?' original':'')} hidden={plain}>
      <iframe ref={frame} title="Formatted email" sandbox="allow-same-origin" referrerPolicy="no-referrer"
        srcDoc={emptyFrame} onLoad={()=>setLoaded(true)}/>
    </div>
    {plain && <div className="letter-body">{fallback}</div>}
  </>
}
