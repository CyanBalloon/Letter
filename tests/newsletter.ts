// Shared synthetic email. This runs in the test browser so the images can be
// decoded like ordinary CID attachments without contacting an outside server.
export function newsletter(){
  function raster(width:number,height:number,paint:(c:CanvasRenderingContext2D)=>void) {
    const image=document.createElement('canvas')
    image.width=width
    image.height=height
    paint(image.getContext('2d')!)
    return image.toDataURL('image/png')
  }
  const logo=raster(120,104,c=>{
    c.lineWidth=26;c.lineCap='round'
    for(let i=0;i<3;i++){
      c.strokeStyle=['#3979ef','#10b995','#f69c37'][i]
      c.beginPath();c.moveTo(14+i*29,90-i*12);c.lineTo(48+i*29,38-i*12);c.stroke()
    }
  })
  const avatar=raster(120,120,c=>{
    c.fillStyle='#d7ecfc';c.fillRect(0,0,120,120)
    c.fillStyle='#147cbe';c.beginPath();c.arc(60,44,22,0,Math.PI*2);c.fill()
    c.beginPath();c.arc(60,122,46,0,Math.PI*2);c.fill()
  })
  const ring=raster(144,144,c=>{
    c.lineWidth=16;c.lineCap='round'
    for(const [color,end] of [['#d6e4ed',2.0],['#13856e',1.4]] as const){
      c.strokeStyle=color;c.beginPath();c.arc(72,72,62,-1.6,end*Math.PI-1.6);c.stroke()
    }
  })
  const days=['Mon','Tue','Wed','Thu','Fri','Sat','Sun']
  const html=`<!doctype html><html><head>
    <style>
    body{font:15px/1.45 Arial,sans-serif;color:#25292c;background-color:#fff}
    .title{font:500 22px Arial,sans-serif}
    .avatar{border-radius:50%;vertical-align:middle}
    .days td{font-weight:600;text-align:center;padding:0 11px}
    .days span{display:inline-block;width:72px}.days img{display:block;margin-bottom:10px}
    .stats{font-weight:bold;font-size:13px;letter-spacing:.04em;white-space:nowrap}
    .tag{font:600 13px Arial,sans-serif;padding:7px 14px;border-radius:40px;color:#0e614a;background:#c8efe2}
    </style></head>
    <body><table class="report" width="658" align="center" cellspacing="0" cellpadding="0" border="0">
      <tr><td style="padding:16px 0 38px"><table width="100%" cellspacing="0" cellpadding="0"><tr>
        <td width="205" class="title"><img class="logo" height="24" src="cid:logo" style="max-width:28px;vertical-align:middle;margin-right:10px">Stride Weekly</td>
        <td class="stats" align="right">WEEKLY STATS</td>
      </tr></table></td></tr>
      <tr><td style="padding:8px 0 36px"><table cellspacing="0" cellpadding="0"><tr>
        <td width="88"><img class="avatar" src="cid:avatar" width="60" height="60"></td>
        <td><div style="font-size:28px">Hi, Alex!</div>Your activity this week</td>
      </tr></table></td></tr>
      <tr><td><table class="days" cellspacing="0" cellpadding="0"><tr>${days.map(day=>`<td><span><img width="72" height="72" src="cid:ring">${day}</span></td>`).join('')}</tr></table></td></tr>
      <tr><td style="padding:25px 0 12px"><div class="card" style="border-radius:42px;background:#edf1f6;padding:44px 0 50px;text-align:center">
        <div style="font-size:68px;line-height:1.15;font-weight:bold">8,420</div><div style="font-size:28px;margin-bottom:28px">total steps</div>
        <span class="tag">Best day · Tuesday</span></div></td></tr>
      <tr><td align="center" style="padding:12px"><a href="https://example.invalid/report">View weekly report</a></td></tr>
    </table></body></html>`
  return {html,inlineImages:{logo,avatar,ring}}
}
