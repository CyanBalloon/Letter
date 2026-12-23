import type { Account, Body, Contact, DemoData, Folder, Prefs, Role } from './types'
import { newAccountPrefs, preferenceKey } from './types'

export const samples: Account[] = [
  {id:'sample-work',name:'Alex Reed',address:'alex@fieldwork.example'},
  {id:'sample-personal',name:'Alex Reed',address:'alex@personal.example'},
]

export function prepareSamples(prefs: Prefs) {
  for (const [i, account] of samples.entries()) {
    const key = preferenceKey(account.id)
    if (prefs.accounts[key]) continue
    const alias = i ? 'Personal' : 'Work'
    prefs.accounts[key] = {
      ...newAccountPrefs(alias),
      defaultSignature:'main',
      signatures:[
        {id:'main',name:i ? 'Personal' : 'Full name',text:i ? 'Alex' : 'Alex Reed\nFieldwork Design'},
        {id:'short',name:'Short',text:i ? 'A.' : 'Alex'}
      ]
    }
    prefs.pins.push({account:account.id,folder:'inbox'}, {account:account.id,folder:i ? 'junkemail' : 'archive'})
  }
}

export function newSamples(): DemoData {
  const data: DemoData = {}
  function setup(account:Account, extras:string[]) {
    const labels: [Role,string][] = [['inbox','Inbox'],['archive','Archive'],['sentitems','Sent'],['drafts','Drafts'],['junkemail','Junk'],['deleteditems','Deleted']]
    const folders: Folder[] = labels.map(([role,name])=>({id:role,role,name,depth:0,unread:0}))
    for (const [i,name] of extras.entries()) folders.push({id:'f'+i,name,role:'folder',depth:0,unread:0})
    const self: Contact = {name:account.name,address:account.address}
    const mail:Body[] = []
    data[account.id] = {folders,mail}
    return (name:string,subject:string,text:string, days=0, folder='inbox', read=true, file?:string) => {
      const from = {name,address:name.split(' ')[0].toLowerCase()+'@mail.example'}
      const date = new Date()
      date.setDate(date.getDate() - days)
      date.setHours(10-Math.min(3,mail.length),42 - mail.length*3,0,0)
      const sent = folder === 'sentitems'
      mail.push({
        item: {id:'mail-'+mail.length,folder,subject,from:sent ? self : from,to:[sent ? from : self],date:date.toISOString(),
          preview:text.replace(/\n+/g,' '),read,flagged:false,hasFiles:!!file,isDraft:false},
        text,cc:[],replyTo:[],webLink:'',
        files:file ? [{id:'sample-file',name:file,contentType:'text/plain',size:112,canSave:true}] : []
      })
    }
  }
  const work = setup(samples[0],['Projects','Invoices'])
  work('Maya Chen','The first proof','Hi Alex,\n\nThe first proof is ready. Can you stop by the studio on Thursday to have a look before we go to print?\n\nMaya')
  work('Noah Ellis','Paper samples','Hi Alex,\n\nI’ve attached the list of papers we talked about. The uncoated stock looks especially good with the green ink.\n\nBest,\nNoah',0,'inbox',false,'Paper samples.txt')
  work('Ada Park','Client lunch','Can we meet a little early on Friday? I’d like to run through the presentation together.\n\nAda',0,'inbox',false)
  work('Liam Cole','Site visit','Hi Alex,\n\nWe’ll be on site from 8 on Monday. The light is beautiful in the courtyard in the early morning.\n\nLiam',1)
  work('North Press','Print estimate','Hello Alex,\n\nThe estimate is ready for your review. Delivery is included. Let me know how many copies you need.\n\nAna',1)
  work('Sofia Martin','Timber samples','The oak samples arrived this afternoon. I’ve left them in the meeting room.\n\nSofia',2)
  work('Eli West','Last light','Alex,\n\nCaught the last of the light on the way home. This is the one I’d print.\n\nEli',1,'archive')
  work('June Park','Final measurements','The measurements are all confirmed. We’re good to go.\n\nJune',5,'archive')
  work('Maya Chen','Re: The cover','Let’s go with the first one.\n\nAlex',3,'sentitems')
  work('River House','Floor plan','Here’s the latest plan for the first floor.\n\nSimon',3,'f0')
  work('North Press','Payment received','Thank you for your payment. Your order has been confirmed.',2,'f1')
  work('Northline Account','A new app connected','A new app connected to your Northline account.',6,'archive')
  data[samples[0].id].mail.at(-1)!.html = `<!doctype html><html><head><style>
    .mark{font-size:17px;font-weight:600;color:#727272}
    .title{font:300 38px/1.25 "Segoe UI",sans-serif;color:#2672ec;padding:5px 0 22px}
    .body{font:15px/1.5 "Segoe UI",Arial,sans-serif;color:#282828}
    .action{display:inline-block;color:#ffffff;background:#0067b8;font-weight:600;padding:8px 20px;text-decoration:none}
    </style></head><body style="background-color:#fff"><table role="presentation" cellpadding="0" cellspacing="0" width="100%">
    <tr><td class="mark">Northline account</td></tr>
    <tr><td class="title">A new app has access to your data</td></tr>
    <tr><td class="body"><p>Letter connected to your account <a href="mailto:alex@fieldwork.example">alex@fieldwork.example</a>.</p>
    <p>If you didn’t grant access, review the apps connected to your account.</p>
    <p style="margin:24px 0"><a class="action" href="https://example.org/manage?ref=sample">Manage your apps</a></p>
    <p>You can also change where you receive <a href="https://example.org/preferences">account notifications</a>.</p>
    <p>Thanks,<br>The Northline team</p></td></tr></table></body></html>`
  const personal = setup(samples[1],['Trips','Receipts'])
  personal('Sofia Martin','Train tickets','Hi Alex,\n\nHere are our tickets for Saturday. The train leaves at 9:15 from platform six.\n\nSee you there!',0,'inbox',false,'Tickets.txt')
  personal('Luca Grant','Sunday lunch','Are you free for lunch at our place this Sunday? I’ll make the bread.\n\nLuca',0)
  personal('City Library','Your books are ready','The books you reserved are ready to collect at the main desk.',1)
  personal('Ada Park','Lisbon in May','I’ve looked at flights and found a couple of good options. What dates work for you?\n\nAda',2)
  personal('Rowan Ellis','Bike route','Here’s a route for this weekend. It’s about 32 km through the woods.',3,'archive')
  personal('Travel Offers','Summer specials','This week’s travel offers are available until Friday.',2,'junkemail',false)
  personal('Sofia Martin','Your itinerary','We’ve booked the same train back on Sunday evening. See you Saturday!',3,'f0')
  return data
}
