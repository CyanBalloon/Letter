export type Account = { id: string; name: string; address: string }
export type Role = 'inbox' | 'archive' | 'sentitems' | 'drafts' | 'junkemail' | 'deleteditems' | 'system' | 'folder'
export type Folder = { id: string; name: string; role: Role; unread: number; depth: number }
export type Location = { account: string; folder: string }
export type Contact = { name: string; address: string }
export type Item = {
  id: string; folder: string; subject: string; from: Contact; to: Contact[]; date: string
  preview: string; read: boolean; flagged: boolean; hasFiles: boolean; isDraft: boolean
}
export type Attachment = { id: string; name: string; contentType: string; size: number; canSave: boolean }
export type Body = {
  item: Item; text: string; cc: Contact[]; replyTo: Contact[]; files: Attachment[]; webLink: string
  html?: string | null; inlineImages?: Record<string,string>; missingFiles?: boolean
}
export type Upload = { name: string; type: string; data: string }
export type Mode = 'new' | 'reply' | 'replyAll' | 'forward'
export type Outgoing = {
  mode: Mode; original?: string; subject: string; text: string; to: string[]; cc: string[]; bcc: string[]; files: Upload[]
}
export type Draft = {
  account: string; mode: Mode; original?: string; subject: string; text: string
  to: string; cc: string; bcc: string; signature: string; hadFiles?: boolean
}
export type Theme = 'light' | 'dark' | 'system'
export type ReadingLayout = 'auto' | 'side' | 'full'
export type MailFilter = 'All' | 'Unread' | 'Flagged' | 'Pinned'
export type Signature = { id: string; name: string; text: string }
export type AccountPrefs = {
  alias: string; folderNames: Record<string,string>; signatures: Signature[]; defaultSignature: string
  customOpen?: boolean; expanded?: boolean
  messagePins?: Record<string,Record<string,boolean>>
  pictureSenders?: string[]
}
export type Prefs = {
  theme: Theme; size: number; addresses: boolean; showCounts: boolean; markRead: boolean; serif: boolean
  layout: ReadingLayout; listFraction?: number
  accounts: Record<string,AccountPrefs>; pins: Location[]; drafts: Record<string,Draft>; last?: Location
}
export type Page = { items: Item[]; next?: string | null }
export type PinPage = { saved:Item[]; outlook:Item[]|null; missing:string[]; partial:boolean }
export type Moved = { id: string; folder: string }
export type MessageState = Partial<Pick<Item,'read'|'flagged'>>
export type DemoData = { [id:string]: { folders: Folder[]; mail: Body[] } }
export type Boot = { clientId: string; accounts: Account[]; prefs?: Prefs; demo?: DemoData; version?:string; updateResult?:'updated'|'failed' }
export type UpdateInfo = { available?:string; notes?:string; ready?:boolean; problem?:string }
export type Toast = { text: string; action?: string; run?: () => void; error?: boolean }
export type Sheet = 'accounts' | 'appearance' | 'signatures' | 'favorites' | 'connect' | 'shortcuts' | 'updates' | 'move' | null

export const same = (a: Location | undefined, b: Location | undefined) =>
  !!a && !!b && a.account === b.account && a.folder === b.folder
export const unique = <T extends {id: string}>(items: T[]) => Array.from(new Map(items.map(m => [m.id, m])).values())
export const label = (c?: Contact) => c?.name || c?.address || 'Unknown sender'
export const subject = (m: Item) => m.subject || '(No subject)'
export const short = (v: string) => (v.trim().split(/\s+/).filter(Boolean).slice(0,2).map(s => s[0]).join('') || '?').toUpperCase()
export const fileSize = (n: number) => n >= 1048576 ? (n/1048576).toFixed(1) + ' MB' : Math.max(1,Math.round(n/1024)) + ' KB'
export const addresses = (s: string) => s.split(/[,;\n]/).map(s => s.trim()).filter(Boolean)
export const isEmail = (s: string) => /^[^\s<>@,;]+@[^\s<>@,;]+\.[^\s<>@,;]+$/.test(s)
export function pictureSender(raw:string) {
  const address=raw.trim().toLowerCase()
  return address.length<=320 && isEmail(address) && !address.includes('*') ? address : ''
}
export const fullDate = (v: string) => v ? new Date(v).toLocaleString(undefined,{dateStyle:'long',timeStyle:'short'}) : ''
export function itemDate(v: string) {
  if (!v) return ''
  const d = new Date(v)
  if (d.toDateString() === new Date().toDateString())
    return d.toLocaleTimeString(undefined, { hour:'2-digit', minute:'2-digit',hourCycle:'h23' })
  return d.toLocaleDateString(undefined,{day:'numeric',month:'short',year: d.getFullYear() === new Date().getFullYear() ? undefined : 'numeric'})
}
export const newPrefs = (): Prefs => ({
  theme: 'light', size: 24, addresses: false, showCounts: false, markRead: true, serif: true, layout:'auto',
  accounts: {}, pins: [], drafts: {}
})
export const newAccountPrefs = (alias: string): AccountPrefs => ({
  alias, folderNames: {}, signatures: [], defaultSignature:''
})
export const draftKey = (account: string, mode: Mode, original?: string) => JSON.stringify([account,mode,original ?? ''])
export const preferenceKey = (id: string) => 'id:' + id
export const maxUpload = 2.5 * 1024 * 1024
