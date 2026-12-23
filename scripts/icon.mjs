// Build the Windows icon from the same vector mark the web app uses.
import {chromium} from 'playwright'
import {readFile,writeFile} from 'node:fs/promises'
const svg = await readFile('public/letter.svg','utf8')
const browser = await chromium.launch({channel:'chrome'})
try {
  const sizes=[16,20,24,32,40,48,64,128,256]
  const page=await browser.newPage()
  await page.setContent('<style>*{margin:0}svg{display:block;width:100%;height:100%}</style>'+svg)
  const data=Buffer.alloc(6+16*sizes.length),parts=[data]
  data.writeUInt16LE(1,2);data.writeUInt16LE(sizes.length,4)
  let offset=data.length
  for(const [i,size] of sizes.entries()){
    await page.setViewportSize({width:size,height:size})
    const png=await page.screenshot({omitBackground:true,type:'png'})
    const start=6+i*16
    data[start]=data[start+1]=size%256
    data.writeUInt16LE(1,start+4);data.writeUInt16LE(32,start+6)
    data.writeUInt32LE(png.length,start+8);data.writeUInt32LE(offset,start+12)
    offset+=png.length
    parts.push(png)
  }
  await writeFile('desktop/Letter.ico',Buffer.concat(parts))
}finally{await browser.close()}
