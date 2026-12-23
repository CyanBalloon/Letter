import type { ReadingLayout } from './types'

// The sidebar takes at least 236px. Leave enough room for a useful message
// column, the divider and the reader, even at the smallest allowed setting.
export const fitsPane=matchMedia('(min-width: 1080px)')
export const wideWindow=matchMedia('(min-width: 1360px)')
export const showsPane=(layout:ReadingLayout) =>
  fitsPane.matches && (layout==='side'||(layout==='auto' && wideWindow.matches))

export function columnSizes(width:number,fraction?:number) {
  const min=Math.max(332,Math.round(width*.22))
  const max=Math.max(min,Math.min(width-448,Math.round(width*.66)))
  const preferred=fraction && Number.isFinite(fraction)?width*fraction:width*.55-155
  const size=Math.min(max,Math.max(min,Math.round(preferred)))
  return {min,max,size}
}
