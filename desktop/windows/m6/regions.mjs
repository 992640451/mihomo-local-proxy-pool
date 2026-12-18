import { writeFile } from 'node:fs/promises'
import { regions, regionName, regionEmoji } from '../../../shared/regions.js'

const locales = ['zh-CN', 'zh-Hant', 'en'].map(locale =>
  new Intl.DisplayNames([locale], { type: 'region', fallback: 'none' }))
const aliases = {
  AU:['澳洲'], AE:['迪拜','杜拜','UAE'], HK:['中国香港','中國香港'], MO:['中国澳门','中國澳門','Macau'],
  TW:['臺灣','中国台湾','中國台灣'], CN:['中国大陆','中國大陸','大陆','Mainland China'],
  US:['美国','美國','USA','United States of America'], GB:['英国','英國','Britain','Great Britain'],
  KR:['南韩','南韓','South Korea'], TR:['Turkey'], CZ:['Czech Republic'], VN:['Viet Nam'],
  NZ:['纽西兰'], RU:['Russian Federation'], EU:['欧盟','歐盟'], CD:['刚果民主共和国','DR Congo'], CG:['刚果共和国']
}
const labels = new Map()
for (const code of regions) {
  for (const name of [...locales.map(d=>d.of(code)),regionName(code),...(aliases[code]||[])]) {
    if (name) labels.set(name.normalize('NFKC').toLowerCase(),code)
  }
}
const info = Object.fromEntries([...regions,'ZZ'].map(code=>[code,{code,country:regionName(code),flag:regionEmoji(code)}]))
await writeFile(process.argv[2],JSON.stringify({info,labels:[...labels].sort((a,b)=>b[0].length-a[0].length)}))
