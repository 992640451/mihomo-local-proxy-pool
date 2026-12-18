// Build-time rasterization only. The Windows client uses WPF ImageSource.
import {createRequire} from 'node:module'
import {join,resolve} from 'node:path'
import {readFileSync,writeFileSync,readdirSync} from 'node:fs'
import {createElement} from 'react'
import {renderToStaticMarkup} from 'react-dom/server'
const require=createRequire(import.meta.url)
const symbols={}
const [tools,out,root]=process.argv.slice(2)
const {Resvg}=require(resolve(tools,'node_modules/@resvg/resvg-js'))
const flags=join(root,'src/assets/round-flags')
const images={}
function save(key,svg,width){
  const image=new Resvg(svg,{font:{loadSystemFonts:false},fitTo:{mode:'width',value:width}}).render()
  images[key]=image.asPng().toString('base64')
}
for(const f of readdirSync(flags).filter(f=>f.endsWith('.svg')))save(f.slice(0,-4).toUpperCase(),readFileSync(join(flags,f),'utf8'),112)
const icons='House Stack LinkSimple Devices GearSix ChartLine ClockCounterClockwise SlidersHorizontal Desktop Moon Sun SignOut ArrowClockwise ArrowRight Plus PencilSimple Pulse Copy DotsThree CaretDown CaretUp MagnifyingGlass DeviceMobile Browser Info GlobeHemisphereEast PlugsConnected Check X Trash ArrowUp ArrowDown FileText ClipboardText FloppyDisk Monitor CloudArrowDown'.split(' ')
for(const name of icons){
  symbols[name]=(await import('../../../node_modules/@phosphor-icons/react/dist/ssr/'+name+'.es.js'))[name]
  if(!symbols[name])throw new Error(name)
  for(const [theme,color,weight] of [['light','#49556b','regular'],['dark','#c5cede','regular'],['active','#ac4706','fill'],['night','#ffae6c','fill'],['brand','#371d08','bold'],['accent','#ac4706','duotone']]){
    const svg=renderToStaticMarkup(createElement(symbols[name],{size:32,color,weight})).replaceAll('currentColor',color)
    save(name+theme,svg,96)
  }
}
writeFileSync(out,JSON.stringify(images))
console.log(Object.keys(images).length+' WPF resources')
