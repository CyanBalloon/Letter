// Keep decoded message sources out of the settings vault and browser storage.
// Limit both payload size and the number of retained private URLs.
export class PictureCache {
  private entries=new Map<string,{data:string;expires:number}>()
  private size=0

  clear(){this.entries.clear();this.size=0}
  private remove(key:string) {
    const entry=this.entries.get(key)
    if(entry){this.size-=entry.data.length;this.entries.delete(key)}
  }
  get(key:string){
    const entry=this.entries.get(key)
    if(!entry)return
    if(entry.expires>Date.now())return entry.data
    this.remove(key)
  }
  put(key:string,data:string){
    this.remove(key)
    this.entries.set(key,{data,expires:Date.now()+15*60_000})
    this.size+=data.length
    while(this.size>16_000_000 || this.entries.size>256)this.remove(this.entries.keys().next().value!)
  }
}
