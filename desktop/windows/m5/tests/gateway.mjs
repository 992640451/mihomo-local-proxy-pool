// Exercise the packaged Windows gateway through the real C# job and pipe.
// The phone and Mixed listener are loopback fixtures. No Android writes,
// system routes, or external traffic are required.
import assert from 'node:assert/strict'
import {createServer} from 'node:net'
import {createSocket} from 'node:dgram'
import {createHmac,randomBytes} from 'node:crypto'
import {spawn} from 'node:child_process'
import {once} from 'node:events'
import {setTimeout as wait} from 'node:timers/promises'
import {fileURLToPath} from 'node:url'
import path from 'node:path'
const artifacts=fileURLToPath(new URL('../../../../.artifacts/',import.meta.url))
const runner=path.join(artifacts,'windows-m5/checks/Checks.exe')
const payload=process.argv[2]||path.join(artifacts,'windows-m5/check-payload')
const host='127.0.0.1'
const key=randomBytes(32).toString('hex')
const pool=29689
const phone=createServer(),mixed=createServer(),udp=createSocket('udp4')
const join=(...parts)=>Buffer.concat(parts)
const u16=n=>{const b=Buffer.alloc(2);b.writeUInt16BE(n);return b}
const u32=n=>{const b=Buffer.alloc(4);b.writeUInt32BE(n>>>0);return b}
const children=new Set(),sockets=new Set()
const watch=s=>{sockets.add(s);s.on('error',()=>{});s.on('close',()=>sockets.delete(s));return s}
const timeout=setTimeout(()=>{console.error('Gateway test timed out');process.exit(1)},35000)
function reader(socket){
  const stream=socket[Symbol.asyncIterator]()
  let data=Buffer.alloc(0)
  return async n=>{
    while(data.length<n){
      const next=await stream.next()
      if(next.done)throw Error('Unexpected end of stream')
      data=join(data,next.value)
    }
    const value=data.subarray(0,n);data=data.subarray(n);return value
  }
}
async function launch(bad=false){
  const accept=once(phone,'connection')
  const proc=spawn(runner,[path.resolve(payload),'gateway'],{windowsHide:true})
  children.add(proc)
  const done=once(proc,'exit').then(([code])=>{children.delete(proc);return code})
  proc.stderr.pipe(process.stderr)
  const ready=once(proc.stdout,'data')
  proc.stdin.write(phone.address().port+' '+pool+' '+key+'\n')
  const socket=watch(await Promise.race([accept.then(([s])=>s),done.then(code=>{throw Error('Exited before VPN handshake '+code)})]))
  const read=reader(socket)
  const nonce=randomBytes(32),challenge=join(await read(32),nonce)
  const proof=role=>createHmac('sha256',key).update(Buffer.of(role)).update(challenge).digest()
  socket.write(join(nonce,bad?randomBytes(32):proof(1)))
  if(bad){assert.equal(await done,2);return}
  assert.deepEqual(await read(32),proof(2))
  socket.write(Buffer.of(1))
  assert.equal((await Promise.race([ready,done.then(code=>{throw Error('No ready signal, exit '+code)})]))[0].toString().trim(),'ready')
  async function receive(){
    for(;;){
      const size=(await read(2)).readUInt16BE()
      if(size)return read(size)
    }
  }
  return {socket,done,proc,receive,send:p=>socket.write(join(u16(p.length),p))}
}
function checksum(buf){
  let n=0
  for(let i=0;i<buf.length;i+=2)n+=(buf[i]<<8)+(buf[i+1]||0)
  while(n>65535)n=(n&65535)+(n>>>16)
  return (~n)&65535
}
function packet(dest,port,payload,syn=false){
  const v6=dest.length===16,protocol=syn?6:17
  const src=v6?Buffer.from('fdad70706d0000000000000000000001','hex'):Buffer.of(198,18,0,1)
  const segment=join(u16(42000+port%1000),u16(port),syn?
    join(u32(10),u32(0),Buffer.of(80,2),u16(65535),u32(0)):join(u16(8+payload.length),u16(0),payload))
  const pseudo=join(src,dest,v6?u32(segment.length):Buffer.alloc(0),v6?u32(protocol):join(u16(protocol),u16(segment.length)))
  segment.writeUInt16BE(checksum(join(pseudo,segment))||65535,syn?16:6)
  if(v6)return join(u32(0x60000000),u16(segment.length),Buffer.of(protocol,64),src,dest,segment)
  const header=join(Buffer.of(69,0),u16(segment.length+20),u32(0),Buffer.of(64,protocol),u16(0),src,dest)
  header.writeUInt16BE(checksum(header),10)
  return join(header,segment)
}
async function socks(dest,port){
  const socket=watch((await once(mixed,'connection'))[0])
  const read=reader(socket)
  assert.deepEqual(await read(3),Buffer.of(5,1,0))
  socket.write(Buffer.of(5,0))
  assert.deepEqual(await read(6+dest.length),join(Buffer.of(5,1,0,dest.length===4?1:4),dest,u16(port)))
  socket.write(Buffer.of(5,0,0,1,127,0,0,1,0,1))
  return {socket,read}
}
try{
  phone.listen(0,host);await once(phone,'listening')
  mixed.listen(pool,host);await once(mixed,'listening')
  udp.bind(pool,host);await once(udp,'listening')
  await launch(true)
  const vpn=await launch()
  console.log('PASS real desktop job, private pipe and mutual handshake, invalid proof rejected')
  for(const v6 of [false,true]){
    const dest=v6?Buffer.from('20010db8000000000000000000000001','hex'):Buffer.of(192,0,2,11)
    const data=randomBytes(12),offset=v6?40:20
    const incoming=once(udp,'message')
    vpn.send(packet(dest,3478,data))
    const [wire,peer]=await incoming
    assert.deepEqual(wire,join(Buffer.of(0,0,0,v6?4:1),dest,u16(3478),data))
    udp.send(wire,peer.port,host)
    assert.deepEqual((await vpn.receive()).subarray(offset+8),data)
    const dns=v6?Buffer.from('fdad70706d0000000000000000000002','hex'):Buffer.of(198,18,0,2)
    const resolver=socks(Buffer.of(1,1,1,1),53)
    vpn.send(packet(dns,53,data))
    const conn=await resolver
    assert.deepEqual(await conn.read(14),join(u16(12),data))
    conn.socket.end(join(u16(12),data))
    assert.deepEqual((await vpn.receive()).subarray(offset+8),data)
    const dial=socks(dest,443)
    vpn.send(packet(dest,443,null,true))
    await dial
    const ack=await vpn.receive()
    assert.equal(ack[offset+13]&18,18)
    assert.equal(ack.readUInt32BE(offset+8),11)
    console.log('PASS IPv'+(v6?6:4)+' TCP SYN via SOCKS5, UDP echo and virtual DNS via TCP')
  }
  vpn.socket.destroy()
  assert.equal(await vpn.done,0)
  const next=await launch()
  // Terminating a Windows job can reset the connection instead of sending FIN.
  const close=new Promise(resolve=>next.socket.once('close',resolve))
  next.socket.resume()
  next.proc.kill()
  await Promise.all([next.done,close])
  await wait(100)
  console.log('PASS link loss and forced parent exit close the tunnel')
}finally{
  for(const child of children)child.kill()
  for(const socket of sockets)socket.destroy()
  mixed.close();phone.close();udp.close();clearTimeout(timeout)
}
