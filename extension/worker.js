import{initialState,reserve,outcome,addTask,resume}from'./scheduler.mjs';
import{getState,updateState,enqueue,oldest,ack,confirm,count,setControl,getControl,putChunk,getChunk,deleteChunks}from'./queue.mjs';
import{sites,sourceFor,scrub,normalizeArchive,firstTasks,detailTask,expand,references}from'./providers.mjs';
import{effectiveConnection,automaticRequestsAllowed,collectionNotice,restrictedSources}from'./collection-policy.mjs';
let running=false,flushing=false;
async function storedConfigs(){const all=await chrome.storage.local.get(['config','connections']);return all.connections|| (all.config?{ChatGPT:all.config}:{});}
async function configs(){return Object.fromEntries(Object.entries(await storedConfigs()).map(([source,c])=>[source,effectiveConnection(source,c)]));}
async function pairingTick(){const p=(await chrome.storage.local.get('pairing')).pairing;if(!p)return;try{const r=await fetch(p.url+'/api/pair/status',{headers:{Authorization:'Bearer '+p.ticket},signal:AbortSignal.timeout(10000)});if(r.status===404){await chrome.storage.local.remove('pairing');await chrome.storage.local.set({pairingResult:'Срок подключения истёк. Запроси подключение ещё раз.'});return;}if(!r.ok)return;const result=await r.json();if(result.state==='rejected'){await chrome.storage.local.remove('pairing');await chrome.storage.local.set({pairingResult:'Подключение отклонено в архиве.'});}if(result.state==='approved'){const old=await storedConfigs();for(const [source,c] of Object.entries(result.connections)){if(old[source]&&old[source].account!==c.account)throw Error('Другой аккаунт требует отдельного профиля браузера');}for(const [source,c] of Object.entries(result.connections)){if(restrictedSources.has(source)){c.enabled=false;c.initialHistory=false;}if(old[source]){c.boundIdentity=old[source].boundIdentity;c.identityBlocked=old[source].identityBlocked;}}await chrome.storage.local.set({connections:{...old,...result.connections},pairingResult:'Подключение готово. Для Claude и ChatGPT используй официальный экспорт. Пассивный перехват включается отдельно в настройках расширения.'});await fetch(p.url+'/api/pair/finish',{method:'POST',headers:{Authorization:'Bearer '+p.ticket},signal:AbortSignal.timeout(10000)});await chrome.storage.local.remove('pairing');await startQueues();}}catch(e){await chrome.storage.local.set({pairingResult:e.message});}}
async function startQueues(){const all=await configs();await updateState(s=>{s??=initialState();for(const [source,c] of Object.entries(all))if(automaticRequestsAllowed(source,c)&&c.initialHistory){if(source==='ChatGPT')addTask(s,{source,key:source+':auth',kind:'auth',path:'/api/auth/session'});const tasks=firstTasks(source),v=stateSource(s,source);v.requiredSections??=[];for(const task of tasks){addTask(s,task);const section=task.section||(task.kind==='organizations'?'organizations':task.kind==='list'?'history':null);if(section&&!v.requiredSections.includes(section))v.requiredSections.push(section);}v.enumerated=v.requiredSections.length>0&&v.requiredSections.every(x=>v.completedSections?.includes(x));if(!firstTasks(source).length)stateSource(s,source).reason='Первичный обход пока не проверен. Доступные новые ответы сохраняются как исходные наблюдения.';}return s;});}
function stateSource(s,source){s.sources??={};return s.sources[source]??={saved:0,discovered:0,enumerated:false,manualPause:false,pausedUntil:0,reason:'',restrictions:0};}
const digest=async text=>Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(text))),b=>b.toString(16).padStart(2,'0')).join('');
const validID=value=>typeof value==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value);
async function bindIdentity(source,identity){if(typeof identity!=='string'||identity.length>1000)return;const all=await storedConfigs(),c=all[source];if(!c)return;const hash=await digest(identity);if(c.boundIdentity&&c.boundIdentity!==hash){c.identityBlocked=true;await updateState(s=>{s??=initialState();const v=stateSource(s,source);v.manualPause=true;v.reason='Аккаунт сайта изменился. Используй отдельный профиль браузера для другого аккаунта.';return s;});await chrome.storage.local.set({captureError:source+': аккаунт изменился; сбор новых данных остановлен'});}else c.boundIdentity=hash;await chrome.storage.local.set({connections:all});}
const challenge=text=>/<html|captcha|verify you are human|just a moment|провер.*браузер/i.test((text||'').slice(0,2000));
async function local(c,path,body,bytes){const r=await fetch(c.url+'/api/collector'+path,{method:body===undefined&&!bytes?'GET':'POST',headers:{Authorization:'Bearer '+c.token,...(!bytes&&body!==undefined?{'Content-Type':'application/json'}:{})},body:bytes|| (body===undefined?undefined:JSON.stringify(body)),signal:AbortSignal.timeout(30000)});if(!r.ok)throw Error('Архив: HTTP '+r.status);const text=await r.text();return text?JSON.parse(text):{};}
function receiptKey(source,account,id){return 'receipt:'+source+':'+account+':'+id;}
async function saveChat(chat,priority=0){const hash=await digest(JSON.stringify(chat));await enqueue({key:'chat:'+chat.source+':'+chat.account+':'+chat.id+':'+hash,kind:'chat',source:chat.source,chat,priority});await assets(chat);}
async function assets(chat){
 for(const m of chat.messages)for(const a of m.attachments||[]){
  const key='asset:'+chat.source+':'+chat.account+':'+chat.id+':'+m.id+':'+a.id;if(await getControl(key+':saved'))continue;
  const meta=await getControl(key)||{key,source:chat.source,account:chat.account,chat:chat.id,message:m.id,external:a.id,name:a.name,mime:a.mime,upload:crypto.randomUUID()};
  await setControl(key,meta);await updateState(s=>{s??=initialState();const v=stateSource(s,chat.source);v.expectedAssets??=[];if(!v.expectedAssets.includes(key))v.expectedAssets.push(key);v.filesPending=v.expectedAssets.length-(v.savedAssets?.length||0);return s;});let task;
  if(chat.source==='ChatGPT')task={source:chat.source,key,kind:'resolve-asset',assetKey:key,path:'/backend-api/files/download/'+encodeURIComponent(a.id)+'?conversation_id='+encodeURIComponent(chat.id)};
  else if(a.url){let url=a.url;if(chat.source==='Grok'&&!url.startsWith('http'))url='https://assets.grok.com/'+url.replace(/^\//,'');task={source:chat.source,key,kind:'asset',assetKey:key,path:url,binary:true};}
  if(task)await updateState(s=>{s??=initialState();addTask(s,task,true);return s;});
 }
}
async function saveProfile(source,c,id,kind,value,derived=false){const raw=scrub(value),text=typeof raw==='string'?raw:JSON.stringify(raw,null,2),hash=await digest(text);await enqueue({key:'profile:'+source+':'+id+':'+hash,kind:'profile',source,profile:{source,account:c.account,id,kind,text,raw,derivedFromChats:derived||kind==='profile-settings'},priority:0});}
async function captured(m,sender){
 const source=sourceFor(sender.tab?.url);if(!source||source!==m.source)throw Error('Неизвестный источник');const c=(await configs())[source];if(!c?.enabled)return;if(m.kind==='identity'){await bindIdentity(source,m.identity);return;}if(c.identityBlocked)throw Error('Сбор другого аккаунта требует отдельного профиля браузера');
 if(m.kind==='capture-error'){await chrome.storage.local.set({captureError:m.text});return;}
 if(m.kind==='binary-chunk'){
  const meta=await getControl(m.assetKey);if(!meta||meta.source!==source||typeof m.data!=='string'||m.data.length>100000||!Number.isInteger(m.index)||m.index<0)throw Error('Неверный пакет файла');await putChunk(m.assetKey,m.index,m.data);return;
 }
 if(m.kind==='binary-end'){
  const meta=await getControl(m.assetKey);if(!meta||meta.source!==source||!Number.isInteger(m.count)||m.count<0||m.count>100000||m.size>4*1024*1024*1024)throw Error('Неверный файл');await enqueue({...meta,kind:'asset',count:m.count,size:m.size,mime:m.mime,priority:0,offset:0,index:0});return;
 }
 if(m.kind==='stream'||m.kind==='stream-end'){
  if(typeof m.request!=='string'||typeof m.text==='string'&&m.text.length>4*1024*1024)throw Error('Неверный поток');
  // Partial responses are raw observations, never an immutable completed assistant message.
  const payload=scrub({url:m.url,request:m.request,index:m.index,text:m.text||'',body:m.body||null,complete:m.kind==='stream-end'});
  const key='stream:'+m.request;let info=await getControl(key)||{};let v;try{v=JSON.parse((m.text||'').replace(/^data:\s*/,''));}catch{}
  const path=new URL(m.url).pathname,match=path.match(/chat_conversations\/([^/]+)/);info.id=v?.conversation_id||v?.conversationId||v?.chat_id||v?.chatId||v?.response?.conversationId||v?.data?.biz_data?.chat_session_id||v?.result?.conversation?.conversationId||v?.result?.response?.conversationId||m.body?.conversation_id||m.body?.conversationId||m.body?.chat_id||m.body?.chat_session_id||match?.[1]||info.id;info.org=path.match(/organizations\/([^/]+)/)?.[1]||info.org;
  info.title=info.title||m.body?.messages?.map(x=>x.content?.parts?.filter(x=>typeof x==='string').join('\n')||x.content||'').find(x=>typeof x==='string'&&x.trim())?.slice(0,160);info.model=typeof m.body?.model==='string'?m.body.model:info.model;
  const event={id:'stream:'+m.request+':'+m.index,kind:m.kind==='stream-end'?'api-stream-end':'api-stream',payload,time:new Date().toISOString()};
  if(info.id){await saveChat({source,account:c.account,id:info.id,title:info.title||'Беседа '+info.id,url:null,model:info.model||null,messages:[],events:[...(info.pending||[]),event]});info.pending=[];}
  else{await saveProfile(source,c,'trace:'+m.request+':'+m.index,'trace',payload,true);info.pending??=[];if(info.pending.length<16&&m.text?.length<65536)info.pending.push(event);}
  await setControl(key,info);
  if(m.kind==='stream-end'&&info.id){const task=detailTask(source,info.id,info);if(task){task.key+=':after:'+m.request;task.priority=true;await updateState(s=>{s??=initialState();addTask(s,task,true);return s;});}}
  return;
 }
 if(typeof m.text!=='string'||m.text.length>64*1024*1024||m.status<200||m.status>=300)return;let value;try{value=JSON.parse(m.text);}catch{return;}
 const path=new URL(m.url).pathname;let task={id:m.body?.chat_id||m.body?.conversation_id||m.body?.conversationId||m.body?.chat_session_id||new URL(m.url).searchParams.get('chat_session_id'),org:path.match(/organizations\/([^/]+)/)?.[1]};
 if(source==='Gemini'&&value.rpc==='hNvQHb'){const args=m.body?.rpcArguments?.[0]?.[0];try{task.id=JSON.parse(args?.[1])?.[0]||task.id;}catch{}}task.id=task.id||path.match(/(?:chat_conversations|conversation|conversations)\/([^/]+)/)?.[1];
 try{const chat=await normalizeArchive(source,value,c.account,task);chat.events=[{id:'snapshot:'+await digest(m.text),kind:'api-snapshot',payload:scrub(value)}];await saveChat(chat);}
 catch{
  if(/memor|instruction|settings|profile|projects|user_system|accounts?|preferences|\/users?(\/|$)/i.test(path))await saveProfile(source,c,'endpoint:'+path,/memor/i.test(path)?'memory':'profile-settings',value,/memor/i.test(path));
  else if(m.body||/chat|conversation|BardChat/.test(path))await saveProfile(source,c,'observation:'+await digest(m.text),'source-observation',{url:m.url,body:m.body||null,response:value},true);
 }
}
async function flush(){
 if(flushing)return;flushing=true;try{
  const all=await storedConfigs();for(let n=0;n<20;n++){
   const item=await oldest(x=>all[x.source||x.chat?.source||'ChatGPT']?.enabled);if(!item)break;const source=item.source||item.chat?.source||'ChatGPT',c=all[source];
   if(item.kind==='profile'){await local(c,'/profile/'+c.collection,item.profile);await ack(item.key);}
   else if(item.kind==='asset'){
    const receipt=item.sourceOnly?null:await getControl(receiptKey(source,item.account,item.chat)),message=item.sourceOnly?c.collection:receipt?.messages?.[item.message];if(!message){await enqueue({...item,priority:2});continue;}
    const route=item.sourceOnly?'/source-uploads/':'/uploads/';const base=route+message+'/'+item.upload+'?external='+encodeURIComponent(item.external)+(item.sourceOnly?'&source='+encodeURIComponent(source):'');let index=item.index||0,offset=item.offset||0;
    for(let step=0;index<item.count&&step<20;step++,index++){
     const chunk=await getChunk(item.key,index);if(typeof chunk!=='string')throw Error('Очередь потеряла пакет файла');const bytes=Uint8Array.from(atob(chunk),x=>x.charCodeAt(0));const r=await local(c,base+'&offset='+offset,undefined,bytes);if(r.offset!==offset+bytes.length)throw Error('Архив не подтвердил точное смещение пакета');offset=r.offset;await enqueue({...item,index:index+1,offset});
    }
    if(index<item.count)continue;
    const saved=await local(c,route+message+'/'+item.upload+'/complete?external='+encodeURIComponent(item.external)+'&name='+encodeURIComponent(item.name)+'&mime='+encodeURIComponent(item.mime)+'&size='+item.size+(item.sourceOnly?'&source='+encodeURIComponent(source)+'&account='+encodeURIComponent(item.account):''),{});if(!validID(saved.id))throw Error('Архив не подтвердил сохранение файла');if(item.sourceOnly)await saveProfile(source,c,'file-receipt:'+item.external,'project-file',{sourceFileId:saved.id,name:item.name,project:item.project,external:item.external},true);
    await setControl(item.key+':saved',true);await updateState(s=>{s??=initialState();const v=stateSource(s,source);v.savedAssets??=[];if(!v.savedAssets.includes(item.key))v.savedAssets.push(item.key);v.filesPending=(v.expectedAssets?.length||0)-v.savedAssets.length;return s;});await ack(item.key);await deleteChunks(item.key,item.count);
   }else{
    const receipt=await local(c,'/ingest/'+c.collection,item.chat);if(!validID(receipt.id)||item.chat.messages.some(m=>!validID(receipt.messages?.[m.id])))throw Error('Архив не подтвердил сохранение сообщений');const key=receiptKey(source,item.chat.account,item.chat.id),old=await getControl(key);await setControl(key,{...receipt,messages:{...old?.messages,...receipt.messages}});
    await confirm(item.key,s=>{s??=initialState();const v=stateSource(s,source);v.completed??=[];if(!v.completed.includes(item.chat.id)){v.completed.push(item.chat.id);v.saved=v.completed.length;}return s;});
   }
  }
  await chrome.storage.local.set({lastSave:Date.now(),archiveError:null});await chrome.action.setBadgeText({text:(await count())?'…':''});
 }catch(e){await chrome.storage.local.set({archiveError:e.message});await chrome.action.setBadgeBackgroundColor({color:'#b32b40'});await chrome.action.setBadgeText({text:'!'});}finally{flushing=false;}
}
async function heartbeat(all){const state=await getState(),errors=await chrome.storage.local.get(['archiveError','captureError']),queued=await count();for(const [source,c] of Object.entries(all)){const v=state?.sources?.[source]||{},done=new Set(v.completed||[]),chatsPending=(v.discoveredIDs||[]).filter(id=>!done.has(id)).length;const progress={saved:v.saved||0,discovered:v.discovered||0,total:v.total??null,enumerated:!!v.enumerated,chatsPending,initialHistoryPending:automaticRequestsAllowed(source,c)&&!!c.initialHistory&&(!v.enumerated||chatsPending>0),coverageWarning:v.coverageWarning||null,manualPause:!!v.manualPause,pausedUntil:v.pausedUntil||0,reason:collectionNotice(source)||v.reason||v.coverageWarning||'',automaticRequestsBlocked:restrictedSources.has(source),missing:v.missing||0,filesPending:Math.max(0,v.filesPending||0),queued,archiveError:errors.archiveError||null,captureError:errors.captureError||null};try{await local(c,'/heartbeat',{source,account:c.account,enabled:c.enabled,progress});}catch{}}}
async function downloadAsset(task){
 const url=new URL(task.path);const h=url.hostname,source=task.source;
 const allowed=url.protocol==='https:'&&(source==='ChatGPT'&&(h.endsWith('.oaiusercontent.com')||h.endsWith('.oaistatic.com')||h==='oaidalleapiprodscus.blob.core.windows.net')||source==='Claude'&&(h.endsWith('.claudeusercontent.com')||h.endsWith('.anthropic.com'))||source==='Grok'&&h==='assets.grok.com'||source==='Kimi'&&(h.endsWith('.kimi.com')||h.endsWith('.moonshot.cn')||h.endsWith('.kimi.link'))||source==='Gemini'&&(h==='googleusercontent.com'||h.endsWith('.googleusercontent.com')));
 if(!allowed)return null;const meta=await getControl(task.assetKey);if(!meta)throw Error('Метаданные файла отсутствуют');
 const response=await fetch(url.href,{credentials:source==='Grok'||source==='Claude'?'include':'omit',redirect:'error',signal:AbortSignal.timeout(30*60*1000)});
 if(!response.ok)return {status:response.status,text:'',retryAfter:response.headers.get('retry-after')};const mime=response.headers.get('content-type')?.split(';')[0]||meta.mime;if(mime==='text/html')return {status:403,challenge:true,text:''};
 const expected=Number(response.headers.get('content-length'))||null,reader=response.body.getReader();let index=0,size=0;
 while(true){const chunk=await reader.read();if(chunk.done)break;for(let at=0;at<chunk.value.length;at+=65536){const bytes=chunk.value.subarray(at,at+65536);size+=bytes.length;if(size>4*1024*1024*1024)throw Error('Файл больше 4 ГиБ');let text='';for(const b of bytes)text+=String.fromCharCode(b);await putChunk(task.assetKey,index++,btoa(text));}}
 if(expected&&expected!==size)throw Error('Сайт передал неполный файл');await enqueue({...meta,kind:'asset',count:index,size,mime,priority:0,offset:0,index:0});return {status:200,text:'{}'};
}
async function tick(){if(running)return;running=true;try{
 await pairingTick();await flush();const all=await configs();await heartbeat(all);const tabs=await chrome.tabs.query({});let task,tab;
 await updateState(s=>{s??=initialState();const now=Date.now();const index=s.queue.findIndex(t=>{const source=t.source||'ChatGPT',v=stateSource(s,source);return !t.done&&automaticRequestsAllowed(source,all[source])&&(all[source].initialHistory||t.kind==='asset'||t.kind==='resolve-asset'||t.priority)&&!v.manualPause&&now>=v.pausedUntil&&tabs.some(x=>sourceFor(x.url)===source);});if(index<0)return s;
  const chosen=s.queue.splice(index,1)[0];s.queue.unshift(chosen);task=reserve(s,now);if(task?.binary)s.leaseUntil=now+30*60*1000;return s;});
 if(!task)return;task.source??='ChatGPT';tab=tabs.find(x=>sourceFor(x.url)===task.source);let response;
 try{response=task.binary?await downloadAsset(task):null;response??=await chrome.tabs.sendMessage(tab.id,{type:'request',...task});}catch{response={status:0,text:''};}
 let value,extra={tasks:[]};const blocked=response.challenge||challenge(response.text);
 if(response.status>=200&&response.status<300&&!blocked){try{
  value=JSON.parse(response.text);
  if(task.kind==='auth'){if(value.user?.id)await bindIdentity(task.source,String(value.user.id));await saveProfile(task.source,all[task.source],'account','profile-settings',value);}
  else if(task.kind==='profile')await saveProfile(task.source,all[task.source],'endpoint:'+task.path,task.profileKind,value,task.profileKind==='memory');
  else if(task.kind==='detail'){const chat=await normalizeArchive(task.source,value,all[task.source].account,task);chat.events=[{id:'snapshot:'+await digest(response.text),kind:'api-snapshot',payload:scrub(value)}];await saveChat(chat,1);extra=expand(task,value);}
  else if(task.kind==='resolve-asset'){const url=value.download_url||value.downloadUrl||value.url;if(typeof url!=='string')throw Error('Нет адреса файла');extra={tasks:[{...task,key:task.key+':download',kind:'asset',path:url,binary:true}]};}
  else if(task.kind!=='asset'){extra=expand(task,value);for(const project of extra.projects||[]){await saveProfile(task.source,all[task.source],'project:'+project.id,'project-context',project.raw,true);await contextAssets(task.source,all[task.source],project);}}
 }catch{response.formatError=true;}}
 await updateState(s=>{const current=s.queue.find(t=>t.key===task.key);if(!current)return s;s.leaseUntil=0;const v=stateSource(s,task.source);if(!outcome(v,current,{...response,challenge:blocked},Date.now()))return s;if(extra.warning)v.coverageWarning=extra.warning;for(const child of extra.tasks||[])addTask(s,child,child.kind==='asset');v.discoveredIDs??=[];for(const id of extra.chatIDs||[])if(!v.discoveredIDs.includes(id))v.discoveredIDs.push(id);v.discovered=v.discoveredIDs.length;v.requiredSections??=[];for(const section of extra.sections||[])if(!v.requiredSections.includes(section))v.requiredSections.push(section);v.completedSections??=[];if(extra.completedSection&&!v.completedSections.includes(extra.completedSection))v.completedSections.push(extra.completedSection);v.enumerated=v.requiredSections.length>0&&v.requiredSections.every(x=>v.completedSections.includes(x));v.total=v.requiredSections.length===1?(extra.total??v.total??null):null;return s;});
 await flush();
 }catch(e){await chrome.storage.local.set({archiveError:e.message});}finally{running=false;}}
chrome.runtime.onInstalled.addListener(()=>chrome.alarms.create('archive-tick',{periodInMinutes:.5}));chrome.runtime.onStartup.addListener(()=>chrome.alarms.create('archive-tick',{periodInMinutes:.5}));chrome.alarms.onAlarm.addListener(a=>{if(a.name==='archive-tick')tick();});chrome.action.onClicked.addListener(()=>chrome.runtime.openOptionsPage());
chrome.runtime.onMessage.addListener((m,sender,respond)=>{
 if(m.type==='capture-policy'&&sender.tab&&sourceFor(sender.tab.url)){const source=sourceFor(sender.tab.url);configs().then(all=>{const c=all[source];respond({capture:!!c?.enabled&&!c.identityBlocked,requests:automaticRequestsAllowed(source,c)});},()=>respond({capture:false,requests:false}));return true;}
 if(m.type==='capture'&&sender.tab&&sourceFor(sender.tab.url)){captured(m,sender).then(()=>{respond({ok:true});flush();},e=>{chrome.storage.local.set({captureError:e.message});respond({ok:false,error:e.message});});return true;}
 if(sender.id!==chrome.runtime.id||sender.tab)return;
 if(m.type==='start'){startQueues().then(()=>tick()).then(()=>respond({ok:true}),e=>respond({error:e.message}));return true;}
 if(m.type==='pair-poll'){pairingTick().then(()=>respond({ok:true}),e=>respond({error:e.message}));return true;}
 if(m.type==='resume'){updateState(s=>{if(m.source)resume(stateSource(s,m.source),Date.now());else for(const v of Object.values(s.sources||{}))resume(v,Date.now());return s;}).then(()=>chrome.storage.local.set({captureError:null})).then(()=>respond({ok:true}),e=>respond({error:e.message}));return true;}
 if(m.type==='status'){Promise.all([getState(),count(),chrome.storage.local.get(['archiveError','captureError','lastSave'])]).then(([state,queued,local])=>respond({state,queued,...local}));return true;}
});

async function contextAssets(source,c,project){
 for(const a of references(project.raw)){
  const key='context-asset:'+source+':'+c.account+':'+project.id+':'+a.id;if(await getControl(key+':saved'))continue;
  const meta=await getControl(key)||{key,source,account:c.account,project:project.id,external:project.id+':'+a.id,name:a.name,mime:a.mime,sourceOnly:true,upload:crypto.randomUUID()};await setControl(key,meta);
  await updateState(s=>{s??=initialState();const v=stateSource(s,source);v.expectedAssets??=[];if(!v.expectedAssets.includes(key))v.expectedAssets.push(key);v.filesPending=v.expectedAssets.length-(v.savedAssets?.length||0);addTask(s,{source,key,kind:'resolve-asset',assetKey:key,path:'/backend-api/files/download/'+encodeURIComponent(a.id)},true);return s;});
 }
}
