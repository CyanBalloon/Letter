import { MailError, request } from './bridge'
import { fitsPane, showsPane } from './layout'
import type { MailFilter, ReadingLayout } from './types'
import { newSamples, prepareSamples, samples } from './sample'
import { addresses, draftKey, isEmail, maxUpload, newAccountPrefs, newPrefs, pictureSender, preferenceKey, same, unique } from './types'
import type { Account, AccountPrefs, Attachment, Body, DemoData, Draft, Folder, Item, Location, MessageState, Mode, Outgoing, Page, Prefs, Role, Sheet, Toast, UpdateInfo, Upload } from './types'

const why = (e:unknown) => e instanceof Error ? e.message : 'The action could not be completed.'
const clean = (s:string) => s.trim().replace(/\s+/g,' ')
const sameItem = (a:Item | undefined, b:Item) => a?.id === b.id && a.folder === b.folder
const byDate = (a:Item,b:Item) => Date.parse(b.date) - Date.parse(a.date)
export const newId = () => crypto.randomUUID()
type Advance = { rows:Item[]; index:number; more:boolean }

// Account + folder IDs, never display names, determine every read and move.
export class Mail {
  private revision = 0
  private observers = new Set<() => void>()
  subscribe = (fn:()=>void) => { this.observers.add(fn); return () => this.observers.delete(fn) }
  snapshot = () => this.revision
  redraw = () => { this.revision++; for (const fn of this.observers) fn() }

  ready = false
  fatal = ''
  version = ''
  release:UpdateInfo = {}
  checking = false
  downloading = false
  installing = false
  dismissedUpdate = ''
  private lastCheck = 0
  checkedAt?:Date
  private localCheck?: Promise<UpdateInfo>
  prefs: Prefs = newPrefs()
  accounts: Account[] = []
  folders: Record<string,Folder[]> = {}
  problems: Record<string,string> = {}
  private demoData: DemoData = {}
  demo = true
  clientId = ''
  active?: Location
  items: Item[] = []
  letter?: Body
  query = ''
  filter:MailFilter = 'All'
  fullMessage = false
  listScroll = 0
  next?: string | null
  composing = false
  fromId = ''
  mode: Mode = 'reply'
  panel: Sheet = null
  panelAccount = ''
  expanded = new Set<string>()
  sidebar = false
  toast?: Toast
  error = ''
  reading?: string
  loading = false
  moreError?: MailError
  moreNotice = ''
  private listJob?: Promise<boolean>
  private moreJob?: Promise<boolean>
  private seenPages = new Set<string>()
  get more() { return !!this.moreJob }
  get canPage() { return this.filter!=='Pinned' || !!this.query.trim() }
  get atEnd() { return this.pagesLoaded>1 && !this.next }
  busy = false
  sending = false
  signing = false
  connectingError = ''
  lastSync?: Date
  private listSeq = 0
  private pagesLoaded = 0
  private changesWhileLoading = new Map<string,MessageState>()
  private outlookPins = new Set<string>()
  private pinRetryAt = new Map<string,number>()
  private bodySeq = 0
  private pendingAdvance?: Advance
  get advancing() { return !!this.pendingAdvance }
  private epoch = 0
  private folderSeq: Record<string,number> = {}
  private toastTimer?: number
  private files: Record<string,Upload[]> = {}
  private folderRefreshAt = 0
  private initialDemo = false

  get account() { return this.active?.account || this.accounts[0]?.id || '' }
  get folder() { return this.find(this.active) }
  get profile() { return this.accounts.find(a=>a.id === this.account) }
  find(ref?:Location) { return ref && this.folders[ref.account]?.find(f=>f.id===ref.folder) }
  special(account:string, role:Role) { return this.folders[account]?.find(f=>f.role===role) }
  options(id:string):AccountPrefs { return this.prefs.accounts[preferenceKey(id)] }
  pictureSenders(account:string) { return this.options(account)?.pictureSenders ?? [] }
  setPictureSender(account:string,raw:string,allow:boolean) {
    const address=pictureSender(raw), prefs=this.options(account)
    if(!address || !prefs || this.demo)return
    const current=this.pictureSenders(account)
    if(current.includes(address)===allow)return
    prefs.pictureSenders=allow?[...current,address].sort():current.filter(sender=>sender!==address)
    this.save()
  }
  name(id:string) { return this.options(id)?.alias || this.accounts.find(a=>a.id===id)?.name || 'Mailbox' }
  folderName(id:string,folder?:Folder) {
    if (!folder) return 'Folder'
    return this.options(id)?.folderNames[preferenceKey(folder.id)] || folder.name
  }
  get currentName() { return this.folderName(this.account,this.folder) }
  get selectedId() { return this.reading || this.letter?.item.id }
  get sideBySide() { return showsPane(this.prefs.layout) && !this.fullMessage }
  get canExpand() { return this.sideBySide && !!this.selectedId }
  setLayout(layout:ReadingLayout) {
    this.pendingAdvance=undefined
    this.fullMessage=false
    this.preference('layout',layout)
  }
  toggleLayout() {
    if(!fitsPane.matches) {this.notify('Widen the window to show mail side by side.');return}
    if(this.fullMessage) {this.fullMessage=false;this.redraw();return}
    this.setLayout(this.sideBySide?'full':'side')
  }
  expandMessage() {
    if(!this.canExpand)return
    this.fullMessage=true
    this.redraw()
  }
  private matchesFilter(item:Item) {
    switch(this.filter) {
      case 'Unread':return !item.read
      case 'Flagged':return item.flagged
      case 'Pinned':return this.messagePinned(item)
      default:return true
    }
  }
  get visibleItems() {
    // Keep an unread selection anchored while opening it marks it as read.
    if(this.filter==='All')return this.items
    return this.items.filter(m=>this.matchesFilter(m)||(this.filter==='Unread' && m.id===this.selectedId))
  }
  filterBy(filter:MailFilter) {
    if(this.sending||filter===this.filter)return
    this.pendingAdvance=undefined
    this.filter=filter
    this.moreNotice=''
    const selected=this.items.find(m=>m.id===this.selectedId)
    if(this.selectedId && (!selected||!this.matchesFilter(selected)))this.clearReader()
    this.listScroll=0
    this.redraw()
  }
  get pins() { return this.prefs.pins.filter(p=>this.accounts.some(a=>a.id===p.account)) }
  pinned(ref:Location) { return this.prefs.pins.some(p=>same(p,ref)) }
  private savedPins(loc:Location) { return this.options(loc.account)?.messagePins?.[preferenceKey(loc.folder)] }
  messagePinned(item:Item) {
    if (!this.active || this.active.folder!==item.folder) return false
    return this.savedPins(this.active)?.[preferenceKey(item.id)] ?? this.outlookPins.has(item.id)
  }
  private orderMessages(items:Item[]) {
    return items.sort((a,b)=>Number(this.messagePinned(b))-Number(this.messagePinned(a)) || (this.query?0:byDate(a,b)))
  }
  private storePin(loc:Location,id:string,pin:boolean|undefined) {
    const account=this.options(loc.account)
    if (!account) return
    const all=account.messagePins??={}
    const pins=all[preferenceKey(loc.folder)]??={}
    if(pin===undefined) delete pins[preferenceKey(id)]
    else pins[preferenceKey(id)]=pin
    if(!Object.keys(pins).length)delete all[preferenceKey(loc.folder)]
  }
  toggleMessagePin(item:Item) {
    const loc=this.active
    if(!loc || item.folder!==loc.folder || this.busy || this.sending)return
    const pin=!this.messagePinned(item)
    this.storePin(loc,item.id,pin===this.outlookPins.has(item.id)?undefined:pin)
    if(!pin && this.filter==='Pinned' && this.selectedId===item.id)this.clearReader()
    this.orderMessages(this.items)
    this.save()
    this.notify(pin?'Pinned in Letter.':'Unpinned in Letter.')
  }
  get drafts() {
    return Object.values(this.prefs.drafts).filter(d=>d.account===this.account && (d.text || d.to || d.subject || d.hadFiles))
  }
  notify(text:string,options:Omit<Toast,'text'> = {}) {
    this.toast = {text,...options}
    window.clearTimeout(this.toastTimer)
    this.toastTimer = window.setTimeout(()=>this.dismiss(),options.error || options.action ? 9000 : 4200)
    this.redraw()
  }
  fail = (e:unknown) => this.notify(why(e),{error:true})
  dismiss() { this.toast=undefined; this.redraw() }
  save() {
    this.redraw()
    void request('save',{prefs:this.prefs}).catch(this.fail)
  }
  private saveDemo() {
    if (this.demo) void request('saveDemo',{demo:this.demoData}).catch(this.fail)
  }
  get hasDraftFiles() { return Object.values(this.files).some(f=>f.length>0) }
  get updateNotice() {
    if(!this.release.available || this.dismissedUpdate===this.release.available) return ''
    return this.release.ready?'Update ready':'Update available'
  }
  async checkOnOpen() {
    if(!this.version)return
    await this.checkUpdates()
    // Reopening from the system tray shouldn't hammer GitHub.
    if(!this.release.ready && Date.now()-this.lastCheck>=15*60_000) await this.checkUpdates(true,true)
  }
  async checkUpdates(online=false,quiet=false) {
    if(!this.version || this.checking || (!online&&this.localCheck) || this.downloading || this.installing) return
    if(online) { this.lastCheck=Date.now();this.checking=true;this.redraw() }
    try {
      if(online)await this.localCheck?.catch(()=>{})
      const pending=request('checkForUpdates',{online})
      if(!online)this.localCheck=pending
      const release=await pending
      if(online || release.available!==this.release.available || release.notes!==this.release.notes || release.ready!==this.release.ready) {
        this.release=quiet ? {...release,problem:undefined} : release
        if(online && !release.problem) this.checkedAt=new Date()
        this.redraw()
      }
    } catch(e) {
      if(!quiet){this.release={...this.release,problem:why(e)};this.redraw()}
    } finally {
      if(!online)this.localCheck=undefined
      if(online) { this.checking=false;this.redraw() }
    }
  }
  async downloadUpdate() {
    const version=this.release.available
    if(!version || this.release.ready || this.checking || this.downloading || this.installing)return
    this.downloading=true
    this.release={...this.release,problem:undefined}
    this.redraw()
    try {
      await this.localCheck
      this.release=await request('downloadUpdate',{version})
      this.dismissedUpdate=''
    } catch(e) {
      this.release={...this.release,problem:why(e)}
    } finally { this.downloading=false; this.redraw() }
  }
  async installUpdate() {
    const version=this.release.available
    if(!version || !this.release.ready || this.signing || this.busy || this.sending || this.downloading || this.installing || this.checking)return
    this.installing=true
    this.redraw()
    try {
      // Require acknowledgement of the latest text and preferences before quitting.
      await this.localCheck
      await request('save',{prefs:this.prefs})
      if(this.demo)await request('saveDemo',{demo:this.demoData})
      await request('installUpdate',{version})
    } catch(e) {
      this.installing=false
      this.release={...this.release,problem:why(e)}
      this.redraw()
    }
  }
  preference<K extends keyof Prefs>(key:K,value:Prefs[K]) { this.prefs[key]=value; this.save() }
  rename(account:string, alias:string) {
    const name = clean(alias)
    if (!name) return false
    this.options(account).alias = name
    this.save()
    return true
  }
  renameFolder(account:string, folder:Folder, alias:string) {
    const names = this.options(account).folderNames
    if (clean(alias) && clean(alias)!==folder.name) names[preferenceKey(folder.id)] = clean(alias)
    else delete names[preferenceKey(folder.id)]
    this.save()
  }
  pin(ref:Location) {
    if (this.pinned(ref)) this.prefs.pins = this.prefs.pins.filter(p=>!same(p,ref))
    else this.prefs.pins.push({...ref})
    this.save()
  }
  reorder(ref:Location,by:number) {
    const items = this.prefs.pins, index = items.findIndex(p=>same(p,ref))
    const next = index + by
    if (index<0 || next<0 || next>=items.length) return
    ;[items[index],items[next]] = [items[next],items[index]]
    this.save()
  }
  sheet(panel:Sheet, account=this.account) {
    if(this.installing)return
    if(panel==='updates')void this.checkUpdates()
    if(panel)this.pendingAdvance=undefined
    this.panel=panel; this.panelAccount=account; this.sidebar=false; this.connectingError=''; this.redraw()
  }
  expand(account:string) {
    if (this.expanded.has(account)) this.expanded.delete(account)
    else this.expanded.add(account)
    if (this.options(account)) this.options(account).expanded=this.expanded.has(account)
    this.save()
  }

  async init() {
    try {
      const {accounts,clientId,prefs,demo,version,updateResult} = await request('boot',{})
      this.version=version??''
      if(updateResult==='updated')this.notify('Updated to Letter '+version+'.')
      if(updateResult==='failed')this.notify('The update failed. Your previous version reopened.',{error:true})
      if(this.version)void this.checkOnOpen()
      this.clientId = clientId
      this.prefs = {...newPrefs(),...prefs}
      this.demoData = demo ?? newSamples()
      this.demo = accounts.length === 0
      this.accounts = this.demo ? samples : accounts
      for (const a of accounts) {
        if (!this.options(a.id)) this.prefs.accounts[preferenceKey(a.id)]=newAccountPrefs(a.address.split('@')[0]||a.name)
      }
      this.initialDemo = this.demo && !prefs?.last
      if (this.demo) prepareSamples(this.prefs)
      for(const a of this.accounts) if(this.options(a.id)?.expanded)this.expanded.add(a.id)
      this.ready = true
      this.redraw()
      const id = this.accounts.find(a=>a.id===this.prefs.last?.account)?.id ?? this.accounts[0].id
      for (const a of this.accounts) if (a.id!==id) void this.loadFolders(a.id)
      await this.loadFolders(id)
      if (this.active) return
      const last = this.prefs.last
      const inbox = this.special(id,'inbox')
      if (!inbox) { this.expanded.add(id); this.redraw(); return }
      await this.go(last && this.find(last) ? last : {account:id,folder:inbox.id})
      if (this.initialDemo && this.items[0] && this.account===id) await this.open(this.items[0])
    } catch(e) { this.fatal=why(e); this.redraw() }
  }

  private countSample(account:string) {
    const store = this.demoData[account]
    for(const folder of store.folders)
      folder.unread = store.mail.filter(m=>m.item.folder===folder.id && !m.item.read).length
    return store.folders
  }

  async loadFolders(account:string) {
    const version = this.epoch
    const seq = this.folderSeq[account] = (this.folderSeq[account]??0)+1
    try {
      const list = this.demo ? this.countSample(account) : await request('folders',{account})
      if (this.epoch!==version || this.folderSeq[account]!==seq) return
      this.folders[account]=list
      delete this.problems[account]
      if (!this.options(account)) {
        const address = this.accounts.find(a=>a.id===account)?.address ?? ''
        this.prefs.accounts[preferenceKey(account)] = newAccountPrefs(address.split('@')[0] || 'My mail')
        this.seedPins(account)
      }
      this.folderRefreshAt = Date.now()
    } catch(e) {
      if (this.epoch===version && this.folderSeq[account]===seq) this.problems[account]=why(e)
    } finally { this.redraw() }
  }
  private seedPins(account:string) {
    for(const role of ['inbox','archive'] as const) {
      const f=this.special(account,role)
      if(f && !this.pinned({account,folder:f.id})) this.prefs.pins.push({account,folder:f.id})
    }
    this.save()
  }
  async connect(clientId:string, alias:string,expectedAccount?:string) {
    if(this.signing || this.busy) return
    this.signing=true; this.connectingError=''; this.redraw()
    try {
      const a=await request('connect',{clientId:clientId.trim(),expectedAccount})
      const wasDemo = this.demo
      this.clientId=clientId.trim().toLowerCase()
      if(wasDemo) {
        this.resetContext()
        this.accounts=[]
        this.demo=false
        this.folders={}
        this.problems={}
        this.expanded.clear()
        this.prefs.pins=this.prefs.pins.filter(p=>!samples.some(s=>s.id===p.account))
        for(const s of samples) delete this.prefs.accounts[preferenceKey(s.id)]
        for(const [key,draft] of Object.entries(this.prefs.drafts))
          if (samples.some(s=>s.id===draft.account)) delete this.prefs.drafts[key]
      }
      const isNew=!this.options(a.id)
      this.accounts=unique([...this.accounts,a])
      if(isNew) this.prefs.accounts[preferenceKey(a.id)]=newAccountPrefs(clean(alias)||a.address.split('@')[0]||a.name)
      else if(clean(alias)) this.rename(a.id,alias)
      this.save()
      await this.loadFolders(a.id)
      if(isNew || !this.pins.some(p=>p.account===a.id)) this.seedPins(a.id)
      const inbox=this.special(a.id,'inbox')
      this.sheet(null)
      if(inbox) {
        await this.go({account:a.id,folder:inbox.id})
        this.notify(this.name(a.id)+' connected.',{action:'Edit signature',run:()=>this.sheet('signatures',a.id)})
      } else {
        this.expanded.add(a.id)
        this.notify(this.problems[a.id]||'Could not load folders.',{error:true,action:'Retry',run:()=>void this.retry(a.id)})
      }
    } catch(e) { this.connectingError=why(e) }
    finally { this.signing=false; this.redraw() }
  }
  async retry(account:string) {
    await this.loadFolders(account)
    const f=this.special(account,'inbox')
    if(f && !this.problems[account]) {
      if (!this.pins.some(p=>p.account===account)) this.seedPins(account)
      await this.go({account,folder:f.id})
    }
  }
  async disconnect(account:string) {
    if(this.demo||this.busy||this.signing||this.sending) return
    this.busy=true; this.redraw()
    try {
      await request('disconnect',{account})
      this.resetContext()
      this.accounts=this.accounts.filter(a=>a.id!==account)
      delete this.prefs.accounts[preferenceKey(account)]
      delete this.folders[account]
      delete this.problems[account]
      this.expanded.delete(account)
      this.prefs.pins=this.prefs.pins.filter(p=>p.account!==account)
      for(const [key,draft] of Object.entries(this.prefs.drafts)) {
        if(draft.account===account) { delete this.prefs.drafts[key]; delete this.files[key] }
      }
      if(!this.accounts.length) {
        this.demo=true; this.accounts=samples; prepareSamples(this.prefs)
      }
      this.sheet(null)
      this.save()
      await Promise.all(this.accounts.map(a=>this.loadFolders(a.id)))
      const id=this.accounts[0].id
      const inbox=this.special(id,'inbox')
      if(inbox) await this.go({account:id,folder:inbox.id})
      this.notify('Account removed from Letter.')
    } catch(e) { this.fail(e) }
    finally { this.busy=false;this.redraw() }
  }

  private resetContext() {
    this.pendingAdvance=undefined
    this.epoch++; this.listSeq++; this.bodySeq++; this.active=undefined
    this.items=[]; this.letter=undefined; this.query=''; this.next=undefined; this.prefs.last=undefined
    this.filter='All';this.fullMessage=false;this.listScroll=0
    this.composing=false; this.reading=undefined; this.loading=false; this.moreJob=undefined; this.error=''
    this.lastSync=undefined; this.dismiss()
  }
  async go(ref:Location) {
    if (this.sending || !this.find(ref)) return
    this.pendingAdvance=undefined
    this.bodySeq++
    this.active = {...ref}
    this.filter='All';this.fullMessage=false;this.listScroll=0
    this.outlookPins.clear()
    this.prefs.last=this.active
    this.panel=null; this.sidebar=false; this.composing=false
    this.letter=undefined; this.reading=undefined; this.query=''; this.next=undefined; this.error=''
    this.items=[]; this.lastSync=undefined
    this.save()
    await this.load()
  }

  private async page(loc:Location,search:string,next?:string):Promise<Page> {
    if (!this.demo) return request('messages',{...loc,search,next})
    const matches=this.demoData[loc.account].mail
      .filter(b=>b.item.folder===loc.folder)
      .filter(b=>[b.text,b.item.subject,b.item.from.address,b.item.from.name,...b.item.to.map(t=>t.address)]
        .some(s=>s.toLowerCase().includes(search.toLowerCase().trim())))
      .map(b=>({...b.item})).sort(byDate)
    return {items:matches}
  }

  private async withPins(loc:Location,rows:Item[],seq:number) {
    const pins=this.savedPins(loc)
    const loaded=new Set(rows.map(m=>m.id))
    const ids=Object.entries(pins??{}).filter(([,pin])=>pin)
      .map(([key])=>key.slice(preferenceKey('').length)).filter(id=>!loaded.has(id))
    const discover=(this.pinRetryAt.get(loc.account)??0)<=Date.now()
    if(!ids.length && !discover) return rows
    try {
      const extra=await request('messagePins',{...loc,ids,discover})
      if(seq!==this.listSeq) return rows
      if(extra.outlook) {
        this.outlookPins=new Set(extra.outlook.filter(m=>m.folder===loc.folder).map(m=>m.id))
      } else if(discover) this.pinRetryAt.set(loc.account,Date.now()+300000)
      if(pins) {
        const missing=new Set(extra.missing)
        let changed=false
        for(const [key,pin] of Object.entries(pins)) {
          const id=key.slice(preferenceKey('').length)
          if(missing.has(id) || (!pin && extra.outlook && !this.outlookPins.has(id))) {
            delete pins[key];changed=true
          }
        }
        if(changed)this.save()
      }
      if(extra.partial)this.notify('Some pinned messages could not load. Try refreshing.',{error:true})
      const extras=[...extra.saved,...(extra.outlook??[])].filter(m=>m.folder===loc.folder && this.messagePinned(m))
      return unique([...rows,...extras.filter(m=>!loaded.has(m.id))])
    } catch {
      if(seq===this.listSeq && ids.length)this.notify('Could not check older pins. Try refreshing.',{error:true})
      return rows
    }
  }

  private load(kind:'initial'|'refresh' = 'initial') {
    this.moreJob=undefined
    if(kind==='initial') {
      this.pagesLoaded=0
      this.seenPages.clear()
      this.moreError=undefined;this.moreNotice='';this.error=''
    }
    return this.listJob=this.readPages(kind)
  }

  loadMore():Promise<boolean> {
    if(this.moreJob)return this.moreJob
    if(!this.next || !this.active || !this.canPage || this.busy)return Promise.resolve(false)
    // A click during a refresh waits for its new continuation. A change of
    // folder, search or move invalidates both the request and the queued click.
    const renew=this.moreError?.code==='pageExpired'
    if(renew && !this.loading)this.load('refresh')
    const seq=this.listSeq
    const ready=this.loading && this.listJob ? this.listJob : Promise.resolve(true)
    const job:Promise<boolean>=ready.then(ok=>{
      if(seq!==this.listSeq)return false
      if(renew && !ok) {
        this.moreError=new MailError(this.error || 'Could not refresh the folder.','pageExpired')
        return false
      }
      if(!this.next || !this.canPage)return false
      return this.readPages('more')
    }).finally(()=>{
      if(this.moreJob===job){this.moreJob=undefined;this.redraw()}
    })
    this.moreJob=job
    this.moreError=undefined;this.moreNotice=''
    this.redraw()
    return job
  }

  private async readPages(kind:'initial'|'refresh'|'more'):Promise<boolean> {
    const loc=this.active, search=this.query, append=kind==='more'
    if(!loc)return false
    const seq=++this.listSeq
    this.changesWhileLoading.clear()
    this.loading=!append
    this.redraw()
    try {
      // Refresh the same depth, counting Outlook pages independently of pins
      // and filtered rows. Commit the continuation only after the batch succeeds.
      const seen=append?new Set(this.seenPages):new Set<string>()
      const rows=new Map((append?this.items:[]).map(m=>[m.id,m]))
      let next=append ? this.next : undefined
      let pages=append ? this.pagesLoaded : 0
      const target=kind==='refresh' ? Math.max(1,this.pagesLoaded) : pages+1
      // Undo and new arrivals can push the open row just beyond the last
      // visible page. Keep it and its surrounding rows together in the list.
      const anchor=kind==='refresh' && this.items.find(m=>m.id===this.selectedId)
      const keep=anchor && !this.messagePinned(anchor) ? anchor.id : undefined
      let added=false
      do {
        if(next)seen.add(next)
        const page=await this.page(loc,search,next??undefined)
        if(seq!==this.listSeq)return false
        for(const item of page.items) {
          if(item.folder!==loc.folder || !item.id || rows.has(item.id))continue
          rows.set(item.id,item)
          if(this.matchesFilter(item))added=true
        }
        pages++
        next=page.next
        if(next && seen.has(next))throw new MailError('Outlook repeated a page. Retry to get a new page link.','pageExpired')
        // Follow overlapping, empty or filtered pages without an unbounded scan.
      } while(next && (pages<target || (append && !added && pages<target+4)
        || (pages===target && keep && keep===this.selectedId && !rows.has(keep))))
      let result=Array.from(rows.values())
      if(!this.demo && !search.trim() && !append) {
        // Display ordinary mail immediately while checking for older pins.
        if(kind==='initial') {
          this.items=this.orderMessages(result)
          this.pagesLoaded=pages
          this.next=next
          this.redraw()
        }
        result=await this.withPins(loc,result,seq)
        if(seq!==this.listSeq)return false
      }
      // A user can mark a message or flag it while a slower page or a pin
      // lookup is in flight. Keep the more recent confirmed operation.
      for(const item of result) {
        const patch=this.changesWhileLoading.get(item.id)
        if(patch)Object.assign(item,patch)
      }
      this.items=this.orderMessages(result)
      this.pagesLoaded=pages
      this.seenPages=seen
      this.moreError=undefined
      this.moreNotice=append && next && !added?'No new matches in this batch. Load more to keep looking.':''
      this.error=''
      this.next=next
      this.lastSync=new Date()
      if (kind==='refresh' && this.letter) {
        const current=this.letter.item
        const latest=this.items.find(i=>sameItem(i,current))
        if(latest) {
          if(this.filter!=='Unread' && !this.matchesFilter(latest))this.clearReader()
          else this.letter={...this.letter,item:latest}
        }
        else {
          try {
            const check=await this.fetchBody(loc.account,current.id)
            if(seq===this.listSeq && this.letter?.item.id===current.id && check.item.folder!==loc.folder)
              this.externalMove(loc.account,check.item)
          } catch(e) {
            if(seq===this.listSeq && this.letter?.item.id===current.id && e instanceof MailError && e.code==='missing') {
              this.clearReader(); this.notify('This message is no longer available in Outlook.')
            }
          }
        }
      }
      return seq===this.listSeq
    } catch(e) {
      if(seq===this.listSeq) {
        if(append)this.moreError=e instanceof MailError?e:new MailError(why(e))
        else this.error=why(e)
      }
      return false
    } finally { if(seq===this.listSeq){this.loading=false;this.redraw()} }
  }
  async refresh(manual=false) {
    if(this.sending||this.loading||this.busy||this.more||this.signing||this.reading) return
    if(!this.active) return this.retry(this.account)
    if(manual || Date.now()-this.folderRefreshAt>120000)
      for(const a of this.accounts) void this.loadFolders(a.id)
    await this.load('refresh')
  }
  setSearch(query:string) {
    if(this.sending)return
    this.clearReader()
    this.listScroll=0
    this.query=query;this.items=[];this.next=undefined
    void this.load()
  }
  private async fetchBody(account:string,id:string):Promise<Body> {
    if(!this.demo) return request('read',{account,id})
    const row=this.demoData[account]?.mail.find(m=>m.item.id===id)
    if(!row) throw new MailError('This sample message is unavailable.','missing')
    return structuredClone(row)
  }
  private externalMove(account:string,item:Item) {
    const dest={account,folder:item.folder}, f=this.find(dest)
    this.items=this.items.filter(i=>i.id!==item.id)
    this.clearReader()
    if (this.composing) return
    this.notify(f ? 'Moved in Outlook to '+this.folderName(account,f)+'.' : 'This message moved in Outlook.',
      f ? {action:'View folder',run:()=>void this.go(dest)} : {})
  }
  async open(item:Item) {
    if(this.sending || this.busy || !this.active || item.folder!==this.active.folder) return
    this.pendingAdvance=undefined
    if(this.selectedId===item.id && !this.composing)return
    const loc=this.active
    const seq=++this.bodySeq
    this.reading=item.id; this.mode='reply'; this.letter=undefined; this.composing=false; this.redraw()
    try {
      const data=await this.fetchBody(loc.account,item.id)
      if(seq!==this.bodySeq) return
      if(data.item.folder!==loc.folder) { this.externalMove(loc.account,data.item); return }
      this.letter=data
      if(!data.item.read && this.prefs.markRead) void this.update(data.item,{read:true})
    } catch(e) {
      if(seq===this.bodySeq) { this.fullMessage=false;this.fail(e); void this.load('refresh') }
    } finally { if(seq===this.bodySeq) { this.reading=undefined; this.redraw() } }
  }
  back(toFolder=false) {
    if(this.sending) return
    if(this.composing) this.composing=false
    else if(this.fullMessage && !toFolder && showsPane(this.prefs.layout))this.fullMessage=false
    else this.clearReader()
    this.redraw()
  }
  private clearReader() {
    this.pendingAdvance=undefined
    this.bodySeq++; this.reading=undefined; this.letter=undefined; this.fullMessage=false
    if(this.panel==='move') this.panel=null
  }
  neighbor(by:number) {
    const rows=this.visibleItems
    const i=rows.findIndex(item=>item.id===this.selectedId)
    if(i>=0 && rows[i+by]) void this.open(rows[i+by])
  }
  toggleRead(item:Item) {
    const read=item.read
    void this.update(item,{read:!read})
    if((read||this.filter==='Unread') && this.letter?.item.id===item.id)this.back(true)
  }
  async update(item:Item,patch:MessageState) {
    const loc=this.active
    if(!loc || item.folder!==loc.folder) return
    try {
      if(this.demo) {
        const b=this.demoData[loc.account].mail.find(m=>m.item.id===item.id)
        if(b) Object.assign(b.item,patch)
        this.countSample(loc.account)
        this.saveDemo()
      } else await request('update',{account:loc.account,id:item.id,...patch})
      if(!same(loc,this.active)) return
      if(this.loading||this.more)this.changesWhileLoading.set(item.id,{...this.changesWhileLoading.get(item.id),...patch})
      if(!this.demo && this.folder && patch.read!==undefined && item.read!==patch.read)
        this.folder.unread=Math.max(0,this.folder.unread+(patch.read ? -1 : 1))
      this.items=this.items.map(i=>i.id===item.id ? {...i,...patch} : i)
      if(this.filter==='Flagged' && patch.flagged===false && this.selectedId===item.id)this.clearReader()
      else if(this.letter?.item.id===item.id)this.letter={...this.letter,item:{...this.letter.item,...patch}}
      this.redraw()
    } catch(e) { this.fail(e) }
  }
  private async commitMove(loc:Location,id:string,destination:string) {
    if(this.demo) {
      const b=this.demoData[loc.account].mail.find(m=>m.item.id===id)
      if(!b || b.item.folder!==loc.folder) throw new MailError('This message has already moved.')
      b.item.folder=destination
      this.countSample(loc.account)
      this.saveDemo()
      return id
    }
    const result=await request('move',{account:loc.account,id,source:loc.folder,destination})
    if(result.folder!==destination) throw new MailError('Outlook has not confirmed the destination.')
    return result.id
  }
  archive(item:Item) {
    const target=this.special(this.account,this.folder?.role==='archive'?'inbox':'archive')
    if(!target) { this.notify('Outlook did not return an Archive folder for this account.',{error:true}); return }
    void this.move(item,target)
  }
  remove(item:Item) {
    const deleted=this.special(this.account,'deleteditems')
    if(deleted && deleted.id!==item.folder) void this.move(item,deleted)
  }
  private async advanceAfterMove(plan:Advance,refresh:Promise<boolean>) {
    const {rows,index,more}=plan
    let next:Item|undefined=rows[index+1]
    // Removing the last loaded row shifts Outlook's offsets. Refill the
    // visible pages first so the old continuation can't skip the next mail.
    if(!next && more && await refresh && this.pendingAdvance===plan) {
      const known=new Set(rows.map(row=>row.id))
      const older=()=>{
        const current=this.visibleItems
        const previous=current.findIndex(row=>row.id===rows[index-1]?.id)
        return current.find((row,i)=>i>previous && !known.has(row.id))
      }
      next=older()
      if(!next && this.next && await this.loadMore())next=older()
    }
    if(this.pendingAdvance!==plan)return
    this.pendingAdvance=undefined
    if(!next) {
      const remaining=new Set(this.visibleItems.map(m=>m.id))
      next=rows.slice(0,index).reverse().find(m=>remaining.has(m.id))
    }
    if(next && this.sideBySide && !this.composing && !this.panel && !this.selectedId)void this.open(next)
    else this.redraw()
  }
  async move(item:Item,dest:Folder,sent=false) {
    const loc=this.active
    if(this.busy || !loc || item.folder!==loc.folder || item.folder===dest.id) return
    if(!this.find({account:loc.account,folder:dest.id})) {
      this.notify((sent?'Sent. ':'')+'The destination is unavailable. Refresh your folders.',{error:true})
      return
    }
    this.pendingAdvance=undefined
    const body=this.bodySeq, filter=this.filter
    const advance=this.sideBySide && !this.composing && (!this.selectedId || this.selectedId===item.id)
      && (dest.role==='archive' || dest.role==='deleteditems')
    const rows=advance ? this.visibleItems : []
    const index=rows.findIndex(row=>row.id===item.id)
    const more=this.canPage && !!this.next
    let refresh:Promise<boolean>|undefined
    this.busy=true; this.listSeq++; this.loading=false; this.moreJob=undefined; this.panel=null; this.redraw()
    try {
      const id=await this.commitMove(loc,item.id,dest.id)
      const next={account:loc.account,folder:dest.id}
      const pin=this.savedPins(loc)?.[preferenceKey(item.id)]
      if(pin!==undefined) { this.storePin(loc,item.id,undefined);this.save() }
      if(same(loc,this.active)) {
        const select=index>=0 && body===this.bodySeq && loc===this.active && filter===this.filter
          && this.sideBySide && !this.composing && !this.panel
        this.outlookPins.delete(item.id)
        this.items=this.items.filter(i=>i.id!==item.id)
        if(this.letter?.item.id===item.id || this.reading===item.id) {
          this.clearReader()
        }
        if(select)this.pendingAdvance={rows,index,more}
      }
      this.notify((sent ? (this.demo?'Sample sent. ':'Sent. ') : '')+'Moved to '+this.name(loc.account)+' · '+this.folderName(loc.account,dest)+'.',
        {action:'Undo',run:()=>void this.undoMove(next,id,loc.folder,pin)})
      if(!this.demo) void this.loadFolders(loc.account)
      if(this.active?.account===loc.account) refresh=this.load('refresh')
    } catch(e) {
      this.notify((sent ? 'Sent, but the original could not be archived. ' : '')+why(e),{error:true})
      if(this.active?.account===loc.account) void this.load('refresh')
    } finally { this.busy=false; this.redraw() }
    if(this.pendingAdvance && refresh)void this.advanceAfterMove(this.pendingAdvance,refresh)
  }
  private async undoMove(loc:Location,id:string,destination:string,pin?:boolean) {
    if(this.busy||this.sending||!this.find(loc)) return
    this.pendingAdvance=undefined
    this.busy=true; this.redraw()
    try {
      const restored=await this.commitMove(loc,id,destination)
      if(pin!==undefined) { this.storePin({account:loc.account,folder:destination},restored,pin);this.save() }
      if(this.active?.account===loc.account) {
        if(this.letter?.item.id===id) this.clearReader()
        await this.load('refresh')
      }
      if(!this.demo) void this.loadFolders(loc.account)
      this.notify('Move undone.')
    } catch(e) { this.fail(e) }
    finally { this.busy=false; this.redraw() }
  }
  async download(file:Attachment) {
    if(!this.letter) return
    if(this.demo) {
      this.notify('This is an example attachment. Nothing was downloaded.')
      return
    }
    try {
      if(await request('download',{account:this.account,id:this.letter.item.id,attachment:file.id,name:file.name}))
        this.notify('Attachment saved.')
    } catch(e) { this.fail(e) }
  }
  openLink(url:string) { void request('open',{url}).catch(this.fail) }
  follow(url:string) {
    if(!url.startsWith('mailto:')) {this.openLink(url);return}
    let address=''
    try {address=decodeURIComponent(new URL(url).pathname)}catch {return}
    if(!isEmail(address) || /\*/.test(address)) {this.notify('This link does not contain a complete email address.');return}
    const saved=this.prefs.drafts[draftKey(this.account,'new')]
    if(saved && (saved.text || saved.to || saved.subject || saved.hadFiles)) {
      this.notify('Finish the existing draft first.',{action:'Open draft',run:()=>this.compose()})
      return
    }
    this.compose()
    if(this.composing) this.write({to:address})
  }

  compose(id=this.account) {
    if(this.sending || !this.accounts.some(a=>a.id===id)) return
    this.pendingAdvance=undefined
    if(this.reading) this.clearReader()
    this.fromId=id; this.composing=true; this.sidebar=false; this.redraw()
  }
  reply(mode:Exclude<Mode,'new'>) { this.mode=mode; this.redraw() }
  startReply(mode:Exclude<Mode,'new'>) {
    const id=this.letter?.item.id
    this.reply(mode)
    requestAnimationFrame(()=>{
      if(!this.composing && id===this.letter?.item.id)
        document.querySelector<HTMLElement>(mode==='forward'?'.writer #to':'.writer textarea')?.focus()
    })
  }
  get writer() { return this.composing ? this.fromId : this.account }
  get draft():Draft {
    const account=this.writer
    const mode=this.composing ? 'new' : this.mode
    const original=this.composing ? undefined : this.letter?.item.id
    const draft=this.prefs.drafts[draftKey(account,mode,original)]
    return draft ?? {account,mode,original,subject:'',text:'',to:'',cc:'',bcc:'',signature:this.options(account)?.defaultSignature??''}
  }
  get draftId() {
    const d=this.draft
    return draftKey(d.account,d.mode,d.original)
  }
  get signature() { return this.options(this.writer)?.signatures.find(s=>s.id===this.draft.signature) }
  get attachments():Upload[] { return this.files[this.draftId]??[] }
  write(patch:Partial<Draft>) {
    if(this.sending) return
    this.prefs.drafts[this.draftId]={...this.draft,...patch}
    this.save()
  }
  dropDraft(key=this.draftId) {
    delete this.prefs.drafts[key]
    delete this.files[key]
    this.save()
  }
  async resume(d:Draft) {
    if(d.account!==this.account) return
    if(d.mode==='new') { this.compose(d.account);return }
    if(!d.original) return
    try {
      const data=await this.fetchBody(d.account,d.original)
      if(d.account!==this.account) return
      const ref={account:d.account,folder:data.item.folder}
      if(!this.find(ref)) throw new MailError('The original folder is unavailable.')
      await this.go(ref)
      if(!same(ref,this.active)) return
      this.letter=data; this.mode=d.mode; this.redraw()
    } catch(e) { this.fail(e) }
  }
  async attach(input:File[]) {
    const key=this.draftId
    const total=this.attachments.reduce((n,f)=>n+Math.ceil(f.data.length*0.75),0)
    if(total + input.reduce((n,f)=>n+f.size,0) > maxUpload) {this.notify('Keep attachments under 2.5 MB in total.',{error:true});return}
    try {
      const files=await Promise.all(input.map(f=>new Promise<Upload>((resolve,reject)=>{
        const reader=new FileReader()
        reader.onload=()=>resolve({name:f.name,type:f.type,data:String(reader.result).split(',')[1]})
        reader.onerror=()=>reject(new MailError('Could not read this attachment.'))
        reader.readAsDataURL(f)
      })))
      if(this.draftId!==key || this.sending) return
      this.files[key]=[...this.attachments,...files]
      this.write({hadFiles:true})
    } catch(e) {this.fail(e)}
  }
  detach(index:number) {
    this.files[this.draftId]=this.attachments.filter((_,i)=>i!==index)
    this.write({hadFiles:this.attachments.length>0})
  }
  private sampleSend(account:string,outgoing:Outgoing) {
    const profile=this.accounts.find(a=>a.id===account)!
    const original=this.letter
    const reply=outgoing.mode==='reply'||outgoing.mode==='replyAll'
    const targets=reply && original ? [original.item.from] : outgoing.to.map(address=>({name:'',address}))
    const item:Item={id:newId(),subject:outgoing.subject,date:new Date().toISOString(),folder:'sentitems',
      from:{name:profile.name,address:profile.address},to:targets,preview:outgoing.text.slice(0,120),read:true,
      flagged:false,hasFiles:outgoing.files.length>0,isDraft:false}
    const files=outgoing.files.map(f=>({name:f.name,canSave:true,contentType:f.type,size:Math.ceil(f.data.length*0.75),id:newId()}))
    this.demoData[account].mail.unshift({item,text:outgoing.text,cc:outgoing.cc.map(address=>({name:'',address})),replyTo:[],files,webLink:''})
    this.saveDemo()
  }
  async send(archive=false) {
    if(this.sending||this.busy) return
    const d=this.draft, files=this.attachments, key=this.draftId
    const to=addresses(d.to),cc=addresses(d.cc),bcc=addresses(d.bcc)
    const reply=d.mode==='reply'||d.mode==='replyAll'
    const original=this.letter?.item
    const destination=archive ? this.special(d.account,'archive') : undefined
    if(archive && (!destination || !original || !reply || original.folder===destination.id)) {this.notify('Archive is unavailable here.',{error:true});return}
    if((!reply && !to.length)||[...to,...cc,...bcc].some(a=>!isEmail(a))) {
      this.notify('Enter a valid email address for each recipient.',{error:true});return
    }
    if(d.hadFiles && !files.length) {
      this.notify('Reattach your files or dismiss the attachment reminder before sending.',{error:true});return
    }
    if(!d.text.trim() && !files.length && d.mode!=='forward') {this.notify('Write a message or add a file first.',{error:true});return}
    const text=[d.text.trimEnd(),this.signature?.text.trimEnd()].filter(Boolean).join('\n\n')
    const subject=d.mode==='new'?d.subject:(d.mode==='forward'?'Fwd: ':'Re: ')+(original?.subject??'')
    const outgoing:Outgoing={text,subject,mode:d.mode,original:d.original,to,cc,bcc,files}
    this.sending=true; this.redraw()
    try {
      if(this.demo) this.sampleSend(d.account,outgoing)
      else await request('send',{account:d.account,outgoing})
      this.dropDraft(key)
      this.composing=false
      this.mode='reply'
      if(archive && destination && original) {
        this.sending=false
        await this.move(original,destination,true)
      }
      else {
        this.notify(this.demo?'Saved to sample Sent. No email was delivered.':'Message accepted by Outlook.')
        if(this.folder?.role==='sentitems') void this.load('refresh')
      }
    } catch(e) {this.fail(e)}
    finally {this.sending=false; this.redraw()}
  }
}
