'use strict';
// Exercise the shipped page's state/send functions without a browser or network.
const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const crypto = require('node:crypto').webcrypto;
const path = require('node:path');
const html = fs.readFileSync(path.join(__dirname, '../src/app/MobilePage.html'), 'utf8');
const code = html.slice(html.indexOf("'use strict';"), html.lastIndexOf('</script>'));
new vm.Script(code, {filename:'MobilePage.html inline script'});
let checks = 0;
function check(value, label) { assert.ok(value, label); checks++; console.log('PASS ' + label); }
function make() {
  const elements = Object.fromEntries(['app', 'room', 'status', 'send', 'composer', 'hint', 'restore', 'pairError', 'pairKey', 'pair'].map(id => [id, {textContent:'',value:'',classList:{toggle(){}},disabled:false,hidden:false}]));
  const saved = [];
  const ctx = vm.createContext({
    $: id => elements[id], pending:null, recovery:'', notice:'', composing:false,
    state:{utc:new Date().toISOString(),connected:true,canSend:true,busy:false,room:'123',session:'fixture',name:'Room',count:4,limit:50},
    lastPoll:Date.now(), serverOffset:0, key:'',stateTag:'',polling:false,pollTimer:null, Date, crypto, URL, URLSearchParams, Uint8Array,
    t:key => key, save:(k,v) => saved.push([k,v]), poll(){},render(){}, setInterval(){return 1},clearInterval(){},
    api:async()=>({ok:true,status:202,json:async()=>({status:'pending'})})
  });
  for (const name of ['fresh','refresh','send','connect','poll']) {
    const line = code.split('\n').find(l => l.startsWith('function '+name+'(') || l.startsWith('async function '+name+'('));
    if (!line) throw new Error('Missing production function: ' + name);
    vm.runInContext(line, ctx);
  }
  ctx.realPoll=ctx.poll;ctx.poll=()=>{};
  return {ctx,e:elements,saved};
}
(async()=>{
  let {ctx,e,saved}=make(); e.composer.value='한글'; ctx.refresh();
  check(!e.send.disabled && e.composer.maxLength===50,'ready phone uses game length limit and enables send');
  ctx.composing=true;ctx.refresh();check(e.send.disabled,'IME composition prevents premature phone send');
  ctx.composing=false;ctx.state.busy=true;ctx.refresh();check(e.send.disabled,'PC send in progress disables phone submit');
  ctx.state.busy=false;ctx.lastPoll=Date.now()-10000;ctx.refresh();check(e.send.disabled&&e.status.textContent==='offline','lost polling disables send and shows offline');
  ({ctx,e,saved}=make());e.composer.value='다음 초안';ctx.pending={text:'결과가 유실된 전송문',since:Date.now()-31000};
  ctx.refresh();check(ctx.pending===null&&ctx.recovery==='결과가 유실된 전송문'&&e.composer.value==='다음 초안','lost response expires without polling success and preserves next draft');
  check(saved.some(([k,v])=>k==='bongo-pending'&&v===null),'expired pending marker is removed from tab storage');
  ({ctx,e,saved}=make());e.composer.value='휴대폰 메시지';let sent=null,calls=0;
  ctx.api=async(p,o)=>{calls++;sent=JSON.parse(o.body);throw Error('connection lost')};
  await ctx.send();check(calls===1&&e.composer.value===''&&ctx.pending!==null,'ambiguous send is retained and is not automatically replayed');
  check(sent.room==='123'&&sent.session==='fixture'&&/^[a-f0-9]{32}$/.test(sent.id),'phone sends room/session and cryptographic request identity');
  e.composer.value='다음 메시지';ctx.pending.since=Date.now()-31000;ctx.lastPoll=Date.now()-10000;ctx.refresh();
  check(calls===1&&ctx.recovery==='휴대폰 메시지'&&e.composer.value==='다음 메시지'&&!e.restore.hidden,'network failure exposes manual draft recovery without retry');
  ({ctx,e}=make());ctx.connect('bad');check(ctx.key===''&&e.pairError.textContent==='badKey','invalid pairing input stays on connection screen');
  const token='A'.repeat(43);ctx.connect('https://home.example.ts.net/#key='+token);
  check(ctx.key===token&&e.pair.hidden&&!e.app.hidden,'pairing URL extracts key without redirecting elsewhere');
  ({ctx,e}=make());ctx.key=token;ctx.stateTag='"7"';ctx.lastPoll=Date.now()-20000;ctx.state.utc=new Date(Date.now()-20000).toISOString();let rendered=0,conditional='';
  ctx.render=()=>rendered++;ctx.api=async(p,o)=>{conditional=o.headers['If-None-Match'];return {status:304,headers:{get:()=>new Date().toUTCString()}}};
  await ctx.realPoll();check(conditional==='"7"'&&ctx.fresh()&&rendered===0,'unchanged polling refreshes heartbeat without downloading or rebuilding messages');
  ctx.state=null;await ctx.realPoll();check(ctx.stateTag==='','empty client state forces a full snapshot after conditional response');
  check(!html.includes('<script src=')&&!html.includes('<link rel="stylesheet"'),'mobile page has no external script or stylesheet dependency');
  console.log('All '+checks+' mobile page checks passed.');
})().catch(e=>{console.error(e);process.exitCode=1});
