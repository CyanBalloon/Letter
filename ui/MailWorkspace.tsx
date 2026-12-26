import {useLayoutEffect, useRef, useState, type CSSProperties, type PointerEvent} from 'react'
import {LoaderCircle, MailOpen} from 'lucide-react'
import type {WithMail} from './components'
import {columnSizes,dividerWidth} from './layout'
import {MessageList} from './List'
import {Reader} from './Reader'

export function MailWorkspace({app}:WithMail) {
  const box=useRef<HTMLDivElement>(null)
  const [width,setWidth]=useState(0)
  const [preview,setPreview]=useState<number>()
  const drag=useRef<{start:number;offset:number;pointer:number}|null>(null)
  const {size,min,max}=columnSizes(width,preview??app.prefs.listFraction)
  const side=app.sideBySide
  const selected=app.selectedId
  useLayoutEffect(()=>{
    const node=box.current!
    const measure=()=>setWidth(node.clientWidth)
    measure()
    const observer=new ResizeObserver(measure)
    observer.observe(node)
    return ()=>observer.disconnect()
  },[])
  useLayoutEffect(()=>{
    if(!side){drag.current=null;setPreview(undefined)}
  },[side])
  const fraction=(n:number)=>Math.max(min,Math.min(max,n))/Math.max(1,width)
  const reset=()=>app.preference('listFraction',undefined)
  const end=(e:PointerEvent<HTMLDivElement>,commit:boolean)=>{
    const handle=drag.current
    if(!handle||handle.pointer!==e.pointerId)return
    if(commit && e.clientX!==handle.start)
      app.preference('listFraction',fraction(handle.offset+e.clientX-handle.start))
    drag.current=null
    setPreview(undefined)
  }
  return <div ref={box} className={'mail-workspace'+(side?' side-by-side':'')+(preview!==undefined?' resizing':'')}
    style={{'--list-width':size+'px','--divider-width':dividerWidth+'px'} as CSSProperties}>
    {(side||!selected) && <MessageList key={JSON.stringify(app.active)} app={app}/>}
    {side && <div role="separator" aria-label="Resize reading pane" aria-orientation="vertical"
      title="Resize panes (← / →) · Double-click to reset" tabIndex={0}
      aria-valuemin={min} aria-valuemax={max} aria-valuenow={size} aria-valuetext={size+' pixels for the message list'}
      aria-controls="folder-list reading-pane" className="pane-divider"
      onDoubleClick={reset}
      onKeyDown={e=>{
        if(e.key==='Enter'){e.preventDefault();reset();return}
        const value=({ArrowLeft:size-24,ArrowRight:size+24,Home:min,End:max} as Record<string,number>)[e.key]
        if(value==null)return
        e.preventDefault()
        app.preference('listFraction',fraction(value))
      }}
      onPointerDown={e=>{
        if(e.button!==0 || !e.isPrimary || drag.current)return
        e.currentTarget.setPointerCapture(e.pointerId)
        drag.current={start:e.clientX,offset:size,pointer:e.pointerId}
      }}
      onPointerMove={e=>{
        const handle=drag.current
        if(handle?.pointer===e.pointerId)setPreview(fraction(handle.offset+e.clientX-handle.start))
      }}
      onPointerUp={e=>end(e,true)}
      onPointerCancel={e=>end(e,false)}
      onLostPointerCapture={e=>end(e,false)}
    />}
    {app.letter ? <Reader key={app.letter.item.id} app={app}/> :
      (side||app.reading) && <section id="reading-pane" aria-label="Reading pane" className="page reader-page pane-empty">
        {app.reading || app.advancing ? <div className="pane-prompt" role="status"><LoaderCircle className="spin"/>{app.advancing?'Opening next message…':'Opening message…'}</div> :
          <div className="pane-prompt"><MailOpen/><h2>Select a message</h2>
            <span>Use <kbd>↑</kbd> <kbd>↓</kbd> to browse this folder</span>
          </div>}
      </section>}
  </div>
}
