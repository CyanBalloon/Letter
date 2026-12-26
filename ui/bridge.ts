import type { Account, Body, Boot, DemoData, Folder, MessageState, Moved, Outgoing, Page, PinPage, Prefs, UpdateInfo } from './types'

type Methods = {
  boot: [object, Boot]
  ready: [object, true]
  quit: [object, true]
  checkForUpdates: [{online:boolean}, UpdateInfo]
  downloadUpdate: [{version:string}, UpdateInfo]
  installUpdate: [{version:string}, true]
  save: [{prefs: Prefs}, true]
  saveDemo: [{demo: DemoData}, true]
  theme: [{dark:boolean}, true]
  connect: [{clientId:string;expectedAccount?:string}, Account]
  cancelSignIn: [object, true]
  disconnect: [{account: string}, true]
  setup: [{target: 'portal'|'guide'}, true]
  open: [{url:string}, true]
  pictures: [{urls:string[]}, Record<string,string>]
  cancelPictures: [object,true]
  folders: [{account:string}, Folder[]]
  messages: [{account:string; folder:string; search:string; next?:string}, Page]
  messagePins: [{account:string; folder:string; ids:string[]; discover:boolean}, PinPage]
  read: [{account:string; id:string}, Body]
  update: [{account:string; id:string} & MessageState, true]
  move: [{account:string; id:string; source:string; destination:string}, Moved]
  send: [{account:string; outgoing:Outgoing}, true]
  download: [{account:string; id:string; attachment:string; name:string}, boolean]
}
type Command = 'compose'|'refresh'|'restore'
type Picture = {url:string;src:string}
type Response = { id: number; ok: boolean; data: unknown; error: string; code:string; command?:Command;picture?:Picture }
type Native = {postMessage(req: unknown):void; addEventListener(name: 'message', cb:(e:MessageEvent<Response>)=>void):void}
const view = (window as Window & {chrome?:{ webview?:Native }}).chrome?.webview
export const desktop = !!view
let sequence = 0
let onCommand: (action:Command)=>void = ()=>{}
export function listenTray(callback:(action:Command)=>void) { onCommand=callback }
const pending = new Map<number,{ resolve:(v:unknown)=>void; reject:(err:Error)=>void; onPicture?:(picture:Picture)=>void }>()
export class MailError extends Error {
  constructor(message: string, public code = 'error') { super(message) }
}
view?.addEventListener('message', ({data}) => {
  if (data.command) { onCommand(data.command);return }
  const task = pending.get(data.id)
  if (!task) return
  if(data.picture){task.onPicture?.(data.picture);return}
  pending.delete(data.id)
  if (data.ok) task.resolve(data.data)
  else task.reject(new MailError(data.error,data.code))
})

// Browser development builds have no access to Graph, tokens or the file system.
async function preview(method:string, args:object): Promise<unknown> {
  const storage = localStorage
  if (method === 'boot') return {
    clientId:'', accounts:[],
    prefs:JSON.parse(storage.getItem('letter.prefs') || 'null'),
    demo:JSON.parse(storage.getItem('letter.demo') || 'null')
  }
  if (method === 'save' && 'prefs' in args) storage.setItem('letter.prefs', JSON.stringify(args.prefs))
  if (method === 'saveDemo' && 'demo' in args) storage.setItem('letter.demo', JSON.stringify(args.demo))
  if (method === 'open' && 'url' in args && typeof args.url === 'string' && /^https?:\/\//i.test(args.url))
    window.open(args.url, '_blank', 'noopener,noreferrer')
  if (method === 'setup' && 'target' in args)
    window.open(args.target === 'guide' ? 'https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app' : 'https://entra.microsoft.com/', '_blank', 'noopener,noreferrer')
  if (!['save','saveDemo','theme','setup','open','ready'].includes(method))
    throw new MailError('Open Letter.exe to connect a Microsoft mailbox.')
  return true
}

export function request<K extends keyof Methods>(method: K, args: Methods[K][0], onPicture?:(picture:Picture)=>void): Promise<Methods[K][1]> {
  if (!view) return preview(method,args) as Promise<Methods[K][1]>
  return new Promise((resolve,reject) => {
    const id = ++sequence
    pending.set(id, {resolve:v=>resolve(v as Methods[K][1]),reject,onPicture})
    try { view.postMessage({id,method,args}) }
    catch(error) { pending.delete(id); reject(error) }
  })
}
