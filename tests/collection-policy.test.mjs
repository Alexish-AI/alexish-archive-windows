import test from 'node:test';
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {automaticRequestsAllowed,effectiveConnection} from '../extension/collection-policy.mjs';

// Execute the production worker with in-memory browser storage and queues.
// All network calls are recorded; no browser account or archive is used.
async function workerFixture(source,{consent=false,pair=false,legacy=false}={}){
 const connection={url:'http://127.0.0.1:10001',token:'fixture',collection:'fixture',account:'fixture',enabled:true,initialHistory:true,...(consent?{captureConsentVersion:1}:{})};
 const local=legacy?{config:connection}:{connections:{[source]:connection}};
 if(pair)local.pairing={url:connection.url,ticket:'fixture'};
 const queue=[{source,key:'old-history',kind:'list',path:'/list'},{source,key:'old-file',kind:'asset',path:'https://files.example/file',binary:true,priority:true},{source,key:'old-follow-up',kind:'detail',path:'/detail',priority:true}];
 let state={queue,requests:[],leaseUntil:0,lastRequest:0,sources:{}};
 const items=[],controls=new Map(),network=[],listeners=[];
 const queueApi={getState:async()=>state,updateState:async fn=>(state=fn(state)),enqueue:async item=>{const index=items.findIndex(x=>x.key===item.key);if(index<0)items.push(item);else items[index]=item;},oldest:async fn=>items.find(fn),ack:async key=>{items.splice(items.findIndex(x=>x.key===key),1);},confirm:async(key,fn)=>{state=fn(state);items.splice(items.findIndex(x=>x.key===key),1);},count:async()=>items.length,setControl:async(k,v)=>controls.set(k,v),getControl:async k=>controls.get(k),putChunk:async()=>{},getChunk:async()=>{},deleteChunks:async()=>{}};
 const chrome={storage:{local:{get:async keys=>typeof keys==='string'?{[keys]:local[keys]}:Object.fromEntries(keys.map(k=>[k,local[k]])),set:async values=>Object.assign(local,values),remove:async key=>delete local[key]}},runtime:{id:'fixture',onInstalled:{addListener(){}},onStartup:{addListener(){}},onMessage:{addListener(fn){listeners.push(fn);}}},alarms:{create(){},onAlarm:{addListener(){}}},action:{onClicked:{addListener(){}},setBadgeText:async()=>{},setBadgeBackgroundColor:async()=>{}},tabs:{query:async()=>[{id:1,url:source==='Claude'?'https://claude.ai/':'https://chatgpt.com/'}],sendMessage:async(...args)=>{network.push({siteRequest:args});return {status:200,text:'{}'};}}};
 const fetch=async(url,options={})=>{
  network.push({url,options});
  if(url.endsWith('/api/pair/status'))return new Response(JSON.stringify({state:'approved',connections:{[source]:connection}}));
  if(url.includes('/ingest/'))return new Response(JSON.stringify({id:'11111111-1111-4111-8111-111111111111',messages:{m:'22222222-2222-4222-8222-222222222222'}}));
  return new Response('{}');
 };
 const scheduler=await import('../extension/scheduler.mjs'),providers=await import('../extension/providers.mjs'),policy=await import('../extension/collection-policy.mjs');
 const worker=await readFile(new URL('../extension/worker.js',import.meta.url),'utf8');
 const dependencies={...scheduler,...providers,...policy,...queueApi,chrome,fetch};
 const run=new (Object.getPrototypeOf(async function(){}).constructor)(...Object.keys(dependencies),worker.replace(/^import[^\n]+\n/gm,'')+'\nreturn {tick,startQueues};');
 const hooks=await run(...Object.values(dependencies));
 const send=(message,fromTab=false)=>new Promise(resolve=>listeners[0](message,fromTab?{id:'fixture',tab:{id:1,url:source==='Claude'?'https://claude.ai/':'https://chatgpt.com/'}}:{id:'fixture'},resolve));
 return {local,items,controls,network,hooks,send,get state(){return state;}};
}

for(const source of ['Claude','ChatGPT']){
 test(source+': старые настройки и новые флаги не разрешают автоматические запросы',()=>{
  const old={enabled:true,initialHistory:true,automaticRequests:true};
  assert.equal(effectiveConnection(source,old).enabled,false);
  assert.equal(effectiveConnection(source,{...old,captureConsentVersion:1}).enabled,true);
  assert.equal(effectiveConnection(source,{...old,captureConsentVersion:1}).initialHistory,false);
  assert.equal(automaticRequestsAllowed(source,{...old,captureConsentVersion:1}),false);
 });
 test(source+': запуск, старая очередь, файлы, приоритет и возобновление не вызывают сайт',async()=>{
  const f=await workerFixture(source,{consent:true});
  await f.send({type:'start'});await f.send({type:'resume',source});await f.hooks.tick();
  assert.equal(f.state.queue.length,3);assert.ok(f.state.queue.every(t=>!t.done));
  assert.ok(f.network.length>0);assert.ok(f.network.every(n=>n.url?.startsWith('http://127.0.0.1:')));
  const policy=await f.send({type:'capture-policy'},true);assert.deepEqual(policy,{capture:true,requests:false});
 });
 test(source+': пассивный перехват выключен без отдельного согласия',async()=>{
  const f=await workerFixture(source,{legacy:source==='ChatGPT'});
  assert.deepEqual(await f.send({type:'capture-policy'},true),{capture:false,requests:false});
  await f.send({type:'capture',source,kind:'json',url:'https://'+(source==='Claude'?'claude.ai':'chatgpt.com')+'/api/settings',status:200,text:'{"setting":"fixture"}'},true);
  assert.equal(f.items.length,0);assert.equal(f.network.length,0);
 });
 test(source+': подтверждение подключения не включает сбор даже со старым сервером',async()=>{
  const f=await workerFixture(source,{pair:true});await f.hooks.tick();
  assert.equal(f.local.connections[source].enabled,false);assert.equal(f.local.connections[source].initialHistory,false);
  assert.ok(!f.local.pairing);assert.equal(f.state.queue.length,3);
  assert.ok(f.network.every(n=>n.url?.startsWith('http://127.0.0.1:')));
 });
 test(source+': полученные данные отправляются в архив, повторное чтение после потока блокируется',async()=>{
  const f=await workerFixture(source,{consent:true});
  const url=source==='Claude'?'https://claude.ai/api/organizations/o/chat_conversations/c/completion':'https://chatgpt.com/backend-api/conversation';
  await f.send({type:'capture',source,kind:'stream-end',url,request:'fixture',index:0,text:'',body:{conversation_id:'c'}},true);
  await f.hooks.tick();
  assert.ok(f.state.queue.some(t=>t.priority&&t.key.includes(':after:')));
  assert.ok(f.network.some(n=>n.url?.includes('/ingest/')));
  assert.ok(f.network.every(n=>n.url?.startsWith('http://127.0.0.1:')));
 });
 test(source+': уже полученная очередь не теряется при блокировке старых настроек',async()=>{
  const f=await workerFixture(source);f.items.push({key:'saved-bytes',kind:'profile',source,profile:{source,text:'fixture'}});
  await f.hooks.tick();assert.equal(f.items.length,0);
  assert.ok(f.network.some(n=>n.url?.includes('/profile/')));assert.equal(f.state.queue.length,3);
 });
}
test('политика других источников не меняется и не объявляет их разрешёнными',()=>{
 const c={enabled:true,initialHistory:true};assert.equal(effectiveConnection('Grok',c),c);assert.equal(automaticRequestsAllowed('Grok',c),true);assert.equal(automaticRequestsAllowed('Grok',{...c,identityBlocked:true}),false);
});
