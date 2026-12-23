// Give the sender's responsive rules the true viewport width. Only scale a
// document that still overflows, and never let one huge table shrink all text
// to a few pixels. The frame keeps horizontal scrolling for extreme widths.
const minimumScale=.55
const maxHeight=40000

function pixels(value:string|null) {
  return value && /^\d+(?:\.\d+)?(?:px)?$/.test(value) ? parseFloat(value) : 0
}

export function observeMailLayout(frame:HTMLIFrameElement,mail:HTMLElement) {
  const doc=mail.ownerDocument
  const root=doc.documentElement
  const images=Array.from(mail.querySelectorAll('img'))
  const adjusted=new Map<HTMLImageElement,()=>void>()
  let width=0, scale=1, scheduled=0, imagesChanged=false

  // A large fixed-size banner constrained by max-width needs its height
  // reduced proportionally. A small, height-only logo needs its height kept.
  function fitImages() {
    for(const restore of adjusted.values())restore()
    adjusted.clear()
    const changes:[HTMLImageElement,number][]=[]
    for(const image of images) {
      if(!image.complete || !image.naturalWidth || !image.naturalHeight)continue
      const w=image.offsetWidth,h=image.offsetHeight
      if(!w || !h)continue
      const givenWidth=pixels(image.style.width || image.getAttribute('width'))
      const givenHeight=pixels(image.style.height || image.getAttribute('height'))
      if(givenWidth && w>=givenWidth-1)continue
      const ratio=givenWidth && givenHeight ? givenWidth/givenHeight : image.naturalWidth/image.naturalHeight
      if(h>w/ratio+1 && doc.defaultView!.getComputedStyle(image).objectFit==='fill')
        changes.push([image,ratio])
    }
    for(const [image,ratio] of changes) {
      const previous=image.style.cssText
      adjusted.set(image,()=>{image.style.cssText=previous})
      image.style.setProperty('aspect-ratio',String(ratio),'important')
      image.style.setProperty('height','auto','important')
    }
  }

  function resize(refit=false) {
    if(!frame.isConnected || !mail.isConnected || !root.clientWidth)return
    if(refit || width!==root.clientWidth) {
      width=root.clientWidth
      scale=1
      mail.style.removeProperty('zoom')
      fitImages()
      const natural=root.scrollWidth
      if(natural>width+1) {
        scale=Math.max(minimumScale,(width-1)/natural)
        mail.style.setProperty('zoom',String(scale),'important')
      }
    }
    const height=Math.max(mail.scrollHeight*scale,mail.getBoundingClientRect().height)
    const total=Math.ceil(height)+3+(root.scrollWidth>width?18:0)
    const next=Math.min(maxHeight,total)+'px'
    if(frame.style.height!==next)frame.style.height=next
    const overflow=total>maxHeight?'auto':'hidden'
    if(root.style.overflowY!==overflow)root.style.setProperty('overflow-y',overflow,'important')
  }
  // Writing frame height inside ResizeObserver can trigger a feedback loop.
  // Batch pane resizes and image decodes into one layout per animation frame.
  const schedule=()=>{
    if(!scheduled)scheduled=requestAnimationFrame(()=>{
      scheduled=0
      resize(imagesChanged)
      imagesChanged=false
    })
  }
  const onImage=()=>{imagesChanged=true;schedule()}
  mail.addEventListener('load',onImage,true)
  mail.addEventListener('error',onImage,true)
  const observer=new ResizeObserver(schedule)
  observer.observe(mail)
  observer.observe(frame)
  resize(true)
  return ()=>{
    if(scheduled)cancelAnimationFrame(scheduled)
    observer.disconnect()
    mail.removeEventListener('load',onImage,true)
    mail.removeEventListener('error',onImage,true)
  }
}
