import DOMPurify from 'dompurify'
import {observeMailLayout} from './mailLayout'
import type { Body } from './types'

// The frame has no scripts, forms, external resources or navigation. Only
// sanitized nodes are adopted into it. The parent handles approved link clicks.
export const emptyFrame = `<!doctype html><html><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'; object-src 'none'">
<meta name="referrer" content="no-referrer"></head><body></body></html>`

const elements = ('html head style body div main header footer section article p span a blockquote hr br wbr pre code '+
  'strong em b i s strike del ins u q sub sup small big center font address cite abbr h1 h2 h3 h4 h5 h6 '+
  'ul ol li dl dt dd img figure figcaption table caption colgroup col thead tbody tfoot tr td th').split(' ')
const attributes = ('style class id href title lang dir align valign width height colspan rowspan cellspacing cellpadding '+
  'border color bgcolor face size src alt start type scope nowrap').split(' ')
const properties = new Set(('color background-color text-align text-decoration text-decoration-color text-decoration-line '+
  'font-family font-size font-style font-weight font-variant line-height letter-spacing white-space text-transform '+
  'word-spacing text-indent word-break overflow-wrap vertical-align border-collapse border-spacing table-layout '+
  'list-style-type display width min-width max-width height min-height max-height opacity overflow overflow-x overflow-y '+
  'direction box-sizing object-fit object-position aspect-ratio').split(' '))
// CSSStyleDeclaration enumerates shorthands like border-radius as four
// longhands, even when the sender only wrote one property.
const edges=/^(margin|padding)(-(top|bottom|left|right))?$|^border(-(top|bottom|left|right))?(-(width|style|color|radius))?$|^border-(top|bottom)-(left|right)-radius$/
const imageType=/^data:image\/(?:jpeg|png|webp|gif);base64,[a-zA-Z0-9+/=\s]+$/i

function presentation(input:CSSStyleDeclaration) {
  const safe=document.createElement('span').style
  for (const name of Array.from(input)) {
    if (!properties.has(name) && !edges.test(name)) continue
    const value=input.getPropertyValue(name)
    if(value.length>340 || /(?:url|image|var|attr|env|expression|calc|element|paint|src)\s*\(|@|\\|[<>{}]|(?:\d{5,}(?:px|em|%))|\d+(?:vh|vw)/i.test(value))continue
    if((name==='height'||name==='min-height') && /%/.test(value)) continue
    if(name.startsWith('overflow-') && name!=='overflow-wrap' && !/^(visible|hidden|clip|auto)$/.test(value))continue
    if(name==='display' && !/^(none|block|inline|inline-block|table|table-row|table-cell|list-item|table-row-group)$/.test(value))continue
    if(name.startsWith('margin') && value.includes('-')) continue
    safe.setProperty(name,value,input.getPropertyPriority(name))
  }
  return safe.cssText
}
function styleRules(raw:string,dark:boolean):string {
  if(raw.length>220_000) return ''
  const sheet=new CSSStyleSheet()
  try{sheet.replaceSync(raw)}catch{return ''}
  function list(rules:CSSRuleList,level:number):string {
    if(level>2)return ''
    const out:string[]=[]
    for(const rule of Array.from(rules).slice(0,600)) {
      if(rule instanceof CSSStyleRule && rule.selectorText.length<512 && !/[:@{}<>\\]/.test(rule.selectorText)) {
        const css=presentation(rule.style)
        if(css) out.push(rule.selectorText+'{'+css+'}')
      } else if(rule instanceof CSSMediaRule && /^[\w (),:.-]+$/.test(rule.conditionText) && /width|prefers-color-scheme/.test(rule.conditionText)) {
        // Use the chosen Letter theme even when it differs from Windows.
        // Keep any accompanying width conditions responsive to the pane.
        const condition=rule.conditionText.replace(/\(prefers-color-scheme:\s*(dark|light)\)/gi,
          (_,scheme:string)=>scheme.toLowerCase()===(dark?'dark':'light')?'(min-width:0px)':'(max-width:0px)')
        out.push('@media '+condition+'{'+list(rule.cssRules,level+1)+'}')
      }
    }
    return out.join('\n')
  }
  return list(sheet.cssRules,0)
}

type Color=[number,number,number]
type Paint={rgb:Color;alpha:number}
const color=(value:string):Paint|undefined=>{
  const match=value.match(/^rgba?\(\s*(\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)/)
  if(!match)return
  const alpha=match[4]===undefined?1:+match[4]
  if(alpha>0)return {rgb:[+match[1],+match[2],+match[3]],alpha}
}
const css=(c:Color,alpha=1)=>alpha===1?'rgb('+c.join(',')+')':'rgba('+c.join(',')+','+alpha+')'
const mix=(a:Color,b:Color,t:number):Color=>a.map((v,i)=>Math.round(v*(1-t)+b[i]*t)) as Color
const light=(c:Color)=>{
  const v=c.map(x=>{const s=x/255;return s<=.04045 ? s/12.92:((s+.055)/1.055)**2.4})
  return .2126*v[0]+.7152*v[1]+.0722*v[2]
}
function contrast(a:Color,b:Color) {
  const x=light(a),y=light(b)
  return (Math.max(x,y)+.05)/(Math.min(x,y)+.05)
}
const darkPaper:Color=[29,32,29], lightPaper:Color=[252,249,244], ink:Color=[237,237,231]
function invertPaper(rgb:Color,dark:boolean):Color {
  const l=light(rgb)
  if (!dark) return l>.965?lightPaper:rgb
  if(l>.965) return darkPaper
  if(l<.32) return rgb
  // Preserve button fills. Keep pale panels and badges visibly distinct
  // from the dark page, carrying some of the sender's original tint.
  if(Math.max(...rgb)-Math.min(...rgb)>120) return rgb
  const base=mix(darkPaper,rgb,Math.min(.35,.13+(.965-l)*1.25))
  const mean=(rgb[0]+rgb[1]+rgb[2])/3
  return base.map((n,i)=>Math.max(0,Math.round(n+(rgb[i]-mean)*.38))) as Color
}

function textColor(fg:Color,bg:Color,dark:boolean):Color {
  if(contrast(fg,bg)>=4.45) return fg
  const target:Color=light(bg)>.18?[16,20,15]:ink
  const saturated=Math.max(...fg)-Math.min(...fg)>45
  if(dark && !saturated && light(fg)<.07 && target===ink) return mix(ink,bg,Math.min(.12,light(fg)*2.5))
  for(let step=1;step<11;step++) {
    const candidate=mix(fg,target,step/10)
    if(contrast(candidate,bg)>=(saturated?4.6:6))return candidate
  }
  return target
}

function theme(doc:Document,dark:boolean,original:boolean) {
  if(original)return
  const view=doc.defaultView!
  const backgrounds=new Map<Element,Color>()
  const changes:{el:HTMLElement;bg?:string;fg?:string;border?:string}[]=[]
  // Measure all original values before writes so transparent descendants
  // inherit the proper effective color behind them, including button text.
  for(const node of [doc.body,...Array.from(doc.body.querySelectorAll<HTMLElement>('*'))]) {
    const style=view.getComputedStyle(node)
    const back=color(style.backgroundColor)
    const underneath=backgrounds.get(node.parentElement!) ?? (dark?darkPaper:lightPaper)
    // Transparent badges and overlays should blend with their panel. Only
    // replace opaque stationery, otherwise a light tint can become solid ink.
    const bg=back?.alpha===1 ? invertPaper(back.rgb,dark) : undefined
    const effective=bg ?? (back?mix(underneath,back.rgb,back.alpha):underneath)
    backgrounds.set(node,effective)
    const raw=color(style.color)
    const fg=raw && css(textColor(raw.rgb,effective,dark),raw.alpha)
    const border=dark && color(style.borderTopColor)
    changes.push({el:node,bg:bg && css(bg),fg,border:border && light(border.rgb)>.50 ? css(mix(darkPaper,border.rgb,.22),border.alpha):undefined})
  }
  for(const {el,bg,fg,border} of changes) {
    if(bg)el.style.setProperty('background-color',bg,'important')
    if(fg)el.style.setProperty('color',fg,'important')
    if(border)el.style.setProperty('border-color',border,'important')
  }
}

function addStyle(doc:Document,css:string) {
  const node=doc.createElement('style')
  node.textContent=css
  doc.head.append(node)
}
function knownLink(raw:string) {
  try {
    const url=new URL(raw)
    return ['https:','http:','mailto:'].includes(url.protocol) && !url.username && !url.password ? url : null
  } catch {return null}
}

export type Rendered = { text:string; external:string[]; picture:(url:string,src:string)=>boolean; dispose:()=>void }
export function renderMessage(frame:HTMLIFrameElement, body:Body, dark:boolean, original:boolean,
    size:number, serif:boolean, click:(url:string)=>void):Rendered {
  const doc=frame.contentDocument
  if(!doc || !body.html)throw new Error('Could not display the message')
  const root=DOMPurify.sanitize(body.html,{
    WHOLE_DOCUMENT:true,RETURN_DOM:true,ALLOWED_TAGS:elements,ALLOWED_ATTR:attributes,
    ALLOW_ARIA_ATTR:false,ALLOW_DATA_ATTR:false,ALLOW_UNKNOWN_PROTOCOLS:false,
    SANITIZE_DOM:true,FORBID_TAGS:['script','form','input','base','meta','svg','math','iframe','link','object','embed']
  })
  if(!root || !(root instanceof HTMLElement))throw new Error('No readable message body')
  const source=root.querySelector('body')??root
  const elementsInMail=[source,...Array.from(source.querySelectorAll<HTMLElement>('*'))]
  if(elementsInMail.length>22000)throw new Error('Message too complex')
  const rich=!!source.querySelector('table,img,h1,h2,h3,font,[style*="font-size"],[style*="font-family"]')
  const rules=[...root.querySelectorAll('style')].map(style=>{
    const rules=styleRules(style.textContent??'',dark&&!original)
    style.remove()
    return rules
  })
  const links=new Map<Element,string>()
  const waiting=new Map<string,{placeholder:Text;image:HTMLElement}[]>()
  for(const element of elementsInMail) {
    if(element.hasAttribute('style')) {
      const safe=presentation(element.style)
      element.removeAttribute('style')
      if(safe)element.setAttribute('style',safe)
    }
    if(element.hasAttribute('height') && /%/.test(element.getAttribute('height')!))element.removeAttribute('height')
    if(element.tagName==='A') {
      const url=knownLink(element.getAttribute('href')??'')
      element.removeAttribute('href')
      if(url) {
        links.set(element,url.href)
        element.setAttribute('href','#')
        element.setAttribute('title',url.protocol==='mailto:'?url.pathname:url.hostname)
        // Keep real anchor labels. Shorten only literal, very long URLs.
        const text=element.textContent?.trim()||''
        if(/^https?:\/\//i.test(text) && text.length>100 && !element.childElementCount)element.textContent=url.hostname+'…'
      }
    } else if(element.tagName==='IMG') {
      const src=element.getAttribute('src')?.trim()||''
      element.removeAttribute('src')
      let data:string|undefined
      if(/^cid:/i.test(src)){
        let key=src.slice(4)
        try{key=decodeURIComponent(key)}catch{ /* malformed CID */ }
        data=body.inlineImages?.[key.replace(/[<>]/g,'').toLowerCase()]
      } else if (src.startsWith('data:'))data=src
      if(data && data.length<9_000_000 && imageType.test(data)) {
        element.setAttribute('src',data)
      } else {
        const alt=element.getAttribute('alt')?.trim()??''
        const tiny=['width','height'].some(p=>[element.getAttribute(p),element.style.getPropertyValue(p)]
          .some(value=>/^0*[012](?:\.0+)?(?:px)?$/i.test(value?.trim()??'')))
        if(tiny || element.style.display==='none' || element.style.opacity==='0'){
          element.remove()
          continue
        }
        // Adopt only a text placeholder. A remote URL is never given to the frame.
        const placeholder=doc.createTextNode(alt)
        element.replaceWith(placeholder)
        if(/^https:\/\//i.test(src) && src.length<=8192 && (waiting.has(src)||waiting.size<20)){
          const targets=waiting.get(src)??[]
          targets.push({placeholder,image:element})
          waiting.set(src,targets)
        }
      }
    }
  }
  doc.head.querySelectorAll('style').forEach(node=>node.remove())
  const mail=doc.createElement('body')
  for(const attribute of Array.from(source.attributes)) mail.setAttribute(attribute.name,attribute.value)
  mail.replaceChildren(...Array.from(source.childNodes))
  const paper=original?'#fff':dark?css(darkPaper):css(lightPaper)
  const font=rich?'15px/1.48 "Segoe UI",Arial,sans-serif':serif?size+'px/1.43 Georgia,serif':Math.round(size*.85)+'px/1.55 "Segoe UI",sans-serif'
  addStyle(doc,`html{background:${paper};overflow-x:auto;overflow-y:hidden}
    body{font:${font};color:#242323;margin:0;overflow-wrap:anywhere;display:flow-root}
    :where(table,img,div,pre){max-width:100%}:where(img){vertical-align:middle}
    a{color:#145da4;cursor:pointer}a:hover{text-decoration:underline}
    p{margin:0 0 1em}p:last-child{margin-bottom:0}blockquote{padding-left:16px;border-left:2px solid #a7aa9e;margin-inline:6px}
    pre{font-size:.94em;white-space:pre-wrap}h1,h2,h3{line-height:1.22}`)
  for (const css of rules)if(css)addStyle(doc,css)
  addStyle(doc,`html,body{margin:0!important;padding:0!important;height:auto!important;width:auto!important;min-width:0!important;max-width:100%!important}
    html{overflow-x:auto!important}body{display:flow-root!important;overflow:visible!important}
    td,th,span,p,sup{overflow-wrap:anywhere}
    a:focus-visible{outline:2px solid #4d94cb;outline-offset:2px}`)
  doc.body.replaceWith(mail)
  theme(doc,dark&&!original,original)

  const activate=(event:MouseEvent)=>{
    event.preventDefault()
    const anchor=(event.target as Element|null)?.closest?.('a')
    const url=anchor && links.get(anchor)
    if(url && (event.button===0 || event.button===1))click(url)
  }
  doc.addEventListener('click',activate,true)
  doc.addEventListener('auxclick',activate,true)
  const stopLayout=observeMailLayout(frame,mail)
  const picture=(url:string,src:string)=>{
    const targets=waiting.get(url)
    if(!targets || !mail.isConnected || !src || src.length>3_000_000 || !imageType.test(src))return false
    for(const {placeholder,image} of targets){
      placeholder.replaceWith(image)
      image.setAttribute('src',src)
    }
    waiting.delete(url)
    return true
  }
  return {text:mail.innerText.trim(),external:[...waiting.keys()],picture,dispose:()=>{
    waiting.clear()
    stopLayout()
    doc.removeEventListener('click',activate,true)
    doc.removeEventListener('auxclick',activate,true)
  }}
}
