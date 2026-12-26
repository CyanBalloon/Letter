import {useEffect, useLayoutEffect, useRef, useState} from 'react'
import DOMPurify from 'dompurify'
import {emptyFrame, renderMessage} from './mailDocument'
import {desktop,request} from './bridge'
import {frameShortcut} from './shortcuts'
import type {WithMail} from './components'
import type {Body} from './types'
import type {Rendered} from './mailDocument'

export type DisplayMode='formatted'|'original'|'simple'
export function HtmlBody({app,data,mode}:WithMail&{data:Body;mode:DisplayMode}) {
  const frame=useRef<HTMLIFrameElement>(null)
  const [loaded,setLoaded]=useState(false)
  const [fallback,setFallback]=useState('')
  const [failed,setFailed]=useState(false)
  const rendered=useRef<Rendered|null>(null)
  const enabled=desktop && !app.demo && app.prefs.privatePictures
  const key=JSON.stringify([app.account,data.item.id])
  const dark=app.prefs.theme==='dark'||(app.prefs.theme==='system'&&matchMedia('(prefers-color-scheme:dark)').matches)
  const size=app.prefs.size,serif=app.prefs.serif
  useLayoutEffect(()=>{
    if(!frame.current||!loaded||!data.html||mode==='simple') return
    try {
      const result=renderMessage(frame.current,data,dark,mode==='original',size,serif,url=>app.follow(url))
      rendered.current=result
      if(enabled)for(const url of result.external){
        const cached=app.pictures.get(key+url)
        if(cached)result.picture(url,cached)
      }
      setFallback(result.text || data.item.preview)
      setFailed(false)
      const doc=frame.current.contentDocument
      doc?.addEventListener('keydown',frameShortcut)
      return ()=>{rendered.current=null;result.dispose();doc?.removeEventListener('keydown',frameShortcut)}
    } catch {
      const node=DOMPurify.sanitize(data.html,{RETURN_DOM:true,ALLOWED_TAGS:['div','p','br']})
      setFallback(node?.textContent?.trim() || data.item.preview)
      setFailed(true)
    }
  },[app,loaded,data.html,data.inlineImages,dark,mode,size,serif,enabled,key])
  const plain=failed || mode==='simple'

  // Message text and inline images are already in the frame. Keep one download
  // batch across appearance changes and insert each result into the live frame.
  useEffect(()=>{
    if(!enabled || !loaded || plain || !rendered.current)return
    const urls=rendered.current.external.filter(url=>!app.pictures.get(key+url))
    if(!urls.length)return
    let active=true,finished=false
    const accept=({url,src}:{url:string;src:string})=>{
      if(active && urls.includes(url) && rendered.current?.picture(url,src))app.pictures.put(key+url,src)
    }
    void request('pictures',{urls},accept).then(result=>{
      for(const [url,src] of Object.entries(result))accept({url,src})
    }).catch(()=>{
      // Leave alternate text in place. Never give WebView a remote URL.
    }).finally(()=>{finished=true})
    return ()=>{
      active=false
      if(!finished)void request('cancelPictures',{}).catch(()=>{})
    }
  },[app,enabled,loaded,plain,key,data.html])
  return <>
    {failed && <div className="image-note">Showing simplified text.</div>}
    <div className={'html-body'+(mode==='original'?' original':'')} hidden={plain}>
      <iframe ref={frame} title="Formatted email" sandbox="allow-same-origin" referrerPolicy="no-referrer"
        srcDoc={emptyFrame} onLoad={()=>setLoaded(true)}/>
    </div>
    {plain && <div className="letter-body">{fallback}</div>}
  </>
}
