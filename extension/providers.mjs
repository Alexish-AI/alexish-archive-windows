export const sites={ChatGPT:'chatgpt.com',Claude:'claude.ai',Grok:'grok.com',Kimi:'www.kimi.com',DeepSeek:'chat.deepseek.com',Gemini:'gemini.google.com'};
export function sourceFor(url){try{const host=new URL(url).hostname;return Object.keys(sites).find(s=>sites[s]===host||(s==='Kimi'&&['kimi.com','kimi.moonshot.cn'].includes(host)));}catch{return null;}}
export function scrub(value){if(Array.isArray(value))return value.map(scrub);if(value&&typeof value==='object'){const result={};for(const [key,item] of Object.entries(value)){if(/^(access_?token|refresh_?token|id_?token|user_?token|session_?(?:token|key)|token|client_?secret|secret_?key|authorization|cookie|set-cookie|password|csrf_?token|xsrf_?token|api_?key)$/i.test(key)&&!(key.toLowerCase()==='token'&&typeof item==='number'))continue;result[key]=scrub(item);}return result;}return value;}
function text(v){if(typeof v==='string')return v;if(Array.isArray(v))return v.map(text).filter(Boolean).join('\n');if(!v||typeof v!=='object')return '';if(v.type==='text'||v.type==='thinking')return text(v.text||v.thinking);return text(v.text?.content??v.text??v.content??v.parts??v.response??'');}
export function references(value){const result=new Map();function walk(v,depth=0){if(depth>45||!v||typeof v!=='object')return;if(Array.isArray(v)){for(const x of v)walk(x,depth+1);return;}const pointer=v.asset_pointer||v.file_id||v.fileId||v.attachment_id;let id=typeof pointer==='string'?pointer.replace(/^(file-service|sediment):\/\//,''):null;const file=v.file_name||v.fileName||v.filename||v.name;const url=v.download_url||v.downloadUrl||v.file_uri||v.fileUri||v.imageUrl||v.image_url?.url||v.url;
 if(!id&&file&&(v.uuid||v.id)&&(/file|attachment|image/.test(v.type||'')||v.mime_type||v.content_type||v.file_size))id=v.uuid||v.id;
 if(!id&&typeof url==='string'&&(/image|audio|video|file|attachment/.test(v.type||'')||v.fileUri||v.imageUrl))try{id=new URL(url,'https://assets.grok.com/').pathname;}catch{}
 if(id&&typeof id==='string')result.set(id,{id,name:typeof file==='string'?file:id,mime:v.mime_type||v.content_type||v.contentType||v.mimeType||'application/octet-stream',raw:scrub(v),url:typeof url==='string'?url:null});
 for(const x of Object.values(v))walk(x,depth+1);
 }walk(value);return [...result.values()];}
const time=v=>typeof v==='number'?new Date(v<1e12?v*1000:v).toISOString():typeof v==='string'&&Number.isFinite(Date.parse(v))?new Date(v).toISOString():null;
export function normalize(source,value,account,task={}){
 value=value?.conversation??value?.chat??value;let id,title,messages=[],model=null;
 if(source==='ChatGPT'){
  if(!value?.mapping||!(value.conversation_id||value.id))throw Error('Нераспознанная беседа ChatGPT');id=value.conversation_id||value.id;title=value.title;
  for(const [node,n] of Object.entries(value.mapping)){const m=n?.message;if(!m)continue;messages.push({id:m.id||node,role:m.author?.role||'unknown',text:text(m.content),raw:scrub(m),parentId:n.parent||null,time:time(m.create_time),attachments:references(m)});if(m.metadata?.model_slug)model=m.metadata.model_slug;}
 }else if(source==='Claude'){
  if(!Array.isArray(value?.chat_messages))throw Error('Нераспознанная беседа Claude');id=value.uuid||value.id||task.id;title=value.name||value.title;model=value.model;
  messages=value.chat_messages.map(m=>({id:m.uuid||m.id,role:m.sender==='human'?'user':m.sender||m.role||'unknown',text:text(m.content)||m.text||'',raw:scrub(m),parentId:m.parent_message_uuid||null,time:time(m.created_at),attachments:references(m)}));
 }else if(source==='Kimi'){
  const list=value?.messages??value?.data?.messages;if(!Array.isArray(list))throw Error('Нераспознанная беседа Kimi');id=task.id||value.chat_id||value.chatId;title=task.title||value.title;
  messages=[...list].reverse().map(m=>({id:m.id||m.message_id||m.messageId,role:m.role||m.sender||'unknown',text:text(m.blocks||m.content||m.text),raw:scrub(m),parentId:m.parent_id||m.parentId||null,time:time(m.created_at||m.createdAt),attachments:references(m)}));
 }else if(source==='Grok'){
  const list=value?.responses??value?.data?.responses;if(!Array.isArray(list))throw Error('Нераспознанная беседа Grok');id=task.id||value.conversationId;title=task.title||value.title;
  messages=list.map(m=>({id:m.responseId||m.id,role:m.sender==='human'?'user':m.sender||m.role||'assistant',text:text(m.message??m.text??m.response),raw:scrub(m),parentId:m.parentResponseId||null,time:time(m.createTime||m.createdAt),attachments:references(m)}));
 }else if(source==='DeepSeek'){
  const data=value?.data?.biz_data??value;const list=data.messages??data.chat_messages;if(!Array.isArray(list)||value.code&&value.code!==0||value.data?.biz_code&&value.data.biz_code!==0)throw Error('Формат истории DeepSeek изменился');id=task.id||data.chat_session?.id||data.chat_session_id;title=task.title||data.chat_session?.title;
  messages=list.map(m=>({id:String(m.message_id??m.id??''),role:String(m.role||'unknown').toLowerCase(),text:Array.isArray(m.fragments)?m.fragments.map(f=>text(f.content??f.text)).filter(Boolean).join('\n'):text(m.content??m.text),raw:scrub(m),parentId:m.parent_id!=null?String(m.parent_id):null,time:time(m.inserted_at??m.created_at),attachments:references(m)}));
 }else throw Error('Для этого формата требуется проверенный адаптер');
 if(!id||messages.some(m=>!m.id))throw Error('У источника отсутствуют стабильные идентификаторы');
 return {source,account,id:String(id),title:title||'Беседа '+id,url:source==='ChatGPT'?'https://chatgpt.com/c/'+id:source==='Claude'?'https://claude.ai/chat/'+id:null,model,messages,events:[]};
}
export function firstTasks(source){
 if(source==='ChatGPT')return [
  {source,key:source+':list:0',kind:'list',section:'history',offset:0,path:'/backend-api/conversations?offset=0&limit=50&order=updated'},
  {source,key:source+':archived:0',kind:'list',section:'archived',offset:0,path:'/backend-api/conversations?offset=0&limit=50&order=updated&is_archived=true'},
  {source,key:source+':projects:0',kind:'projects',section:'projects',path:'/backend-api/gizmos/snorlax/sidebar?owned_only=true&conversations_per_gizmo=0'},
  {source,key:source+':memory',kind:'profile',profileKind:'memory',path:'/backend-api/memories'},
  {source,key:source+':instructions',kind:'profile',profileKind:'custom-instructions',path:'/backend-api/user_system_messages'}
 ];
 if(source==='Claude')return [{source,key:source+':organizations',kind:'organizations',path:'/api/organizations'}];
 if(source==='Grok')return [{source,key:source+':list:0',kind:'list',path:'/rest/app-chat/conversations?pageSize=60'}];
 if(source==='Kimi')return [{source,key:source+':list:0',kind:'list',path:'/apiv2/kimi.chat.v1.ChatService/ListChats',method:'POST',body:{page_size:50}}];
 if(source==='DeepSeek')return [{source,key:source+':list:0',kind:'list',path:'/api/v0/chat_session/fetch_page?count=100'}];
 if(source==='Gemini')return [{source,key:source+':list:0',kind:'list',rpc:'MaZiqc',rpcData:[100,null,[0,null,1]],method:'POST',path:'/_/BardChatUi/data/batchexecute?rpcids=MaZiqc&source-path=%2Fapp'}];
 return [];
}
export function detailTask(source,id,extra={}){
 const key=source+':detail:'+id;
 if(source==='ChatGPT')return {source,key,kind:'detail',id,path:'/backend-api/conversation/'+encodeURIComponent(id),...extra};
 if(source==='Claude'&&extra.org)return {source,key,kind:'detail',id,path:'/api/organizations/'+encodeURIComponent(extra.org)+'/chat_conversations/'+encodeURIComponent(id)+'?tree=True&rendering_mode=messages',...extra};
 if(source==='Grok')return {source,key:source+':nodes:'+id,kind:'nodes',id,path:'/rest/app-chat/conversations/'+encodeURIComponent(id)+'/response-node?includeThreads=true',...extra};
 if(source==='Kimi')return {source,key,kind:'detail',id,path:'/apiv2/kimi.gateway.chat.v1.ChatService/ListMessages',method:'POST',body:{chat_id:id,page_size:100},...extra};
 if(source==='DeepSeek')return {source,key,kind:'detail',id,path:'/api/v0/chat/history_messages?chat_session_id='+encodeURIComponent(id)+'&cache_version=0',...extra};
 if(source==='Gemini')return {source,key,kind:'detail',id,rpc:'hNvQHb',rpcData:[id,10000],method:'POST',path:'/_/BardChatUi/data/batchexecute?rpcids=hNvQHb&source-path=%2Fapp',...extra};
 return null;
}
export function expand(task,value){
 const {source}=task;let tasks=[],total=null,enumerated=false;
 if(task.kind==='organizations'){
  const orgs=Array.isArray(value)?value:value?.organizations;if(!Array.isArray(orgs))throw Error('Формат организаций Claude изменился');for(const o of orgs){const org=o.uuid||o.id;if(!org)throw Error('Организация без UUID');tasks.push({source,key:source+':list:'+org,kind:'list',section:'organization:'+org,org,path:'/api/organizations/'+org+'/chat_conversations'});}return {tasks,total:null,sections:tasks.map(x=>x.section),completedSection:'organizations',enumerated:false};
 }
 if(task.kind==='projects'&&source==='ChatGPT'){
  if(!Array.isArray(value?.items)||!('cursor' in value))throw Error('Формат проектов ChatGPT изменился');const projects=[];
  for(const item of value.items){const g=item?.gizmo?.gizmo??item?.gizmo,project=g?.id;if(typeof project!=='string')throw Error('Проект без идентификатора');projects.push({id:project,title:g.display?.name||project,raw:scrub(item)});tasks.push({source,key:source+':project-list:'+project+':0',kind:'project-list',section:'project:'+project,project,path:'/backend-api/gizmos/'+encodeURIComponent(project)+'/conversations?cursor=0'});}
  if(value.cursor)tasks.push({...task,key:source+':projects:'+value.cursor,path:'/backend-api/gizmos/snorlax/sidebar?owned_only=true&conversations_per_gizmo=0&cursor='+encodeURIComponent(value.cursor)});
  return {tasks,projects,sections:projects.map(p=>'project:'+p.id),completedSection:value.cursor?null:'projects'};
 }
 if(task.kind==='project-list'&&source==='ChatGPT'){
  if(!Array.isArray(value?.items)||!('cursor' in value))throw Error('Формат бесед проекта ChatGPT изменился');const ids=value.items.map(x=>x.id);if(ids.some(x=>typeof x!=='string'))throw Error('Беседа проекта без ID');for(const x of value.items)tasks.push(detailTask(source,x.id,{title:x.title}));if(value.cursor)tasks.push({...task,key:source+':project-list:'+task.project+':'+value.cursor,path:'/backend-api/gizmos/'+encodeURIComponent(task.project)+'/conversations?cursor='+encodeURIComponent(value.cursor)});return {tasks,chatIDs:ids,completedSection:value.cursor?null:task.section};
 }
 if(task.kind==='nodes'){
  const list=value?.responseNodes??value?.response_nodes??value?.nodes;if(!Array.isArray(list))throw Error('Формат веток Grok изменился');const ids=list.map(x=>x.responseId||x.response_id||x.id).filter(Boolean);if(list.length&&!ids.length)throw Error('Нет идентификаторов веток Grok');return {tasks:[{...task,key:source+':responses:'+task.id,kind:'detail',path:'/rest/app-chat/conversations/'+task.id+'/load-responses',method:'POST',body:{responseIds:ids}}]};
 }
 if(task.kind==='list'){
  let list,next,warning=null;
  if(source==='ChatGPT'){list=value?.items;total=value?.total;if(!Array.isArray(list)||!Number.isFinite(total))throw Error('Формат списка ChatGPT изменился');const offset=task.offset+list.length;if(offset<total){if(!list.length)throw Error('Список ChatGPT оборвался до заявленного конца');next={...task,key:source+':'+(task.section||'history')+':list:'+offset,offset,path:'/backend-api/conversations?offset='+offset+'&limit=50&order=updated'+(task.section==='archived'?'&is_archived=true':'')};}}
  if(source==='Claude'){list=Array.isArray(value)?value:value?.chat_conversations;total=Array.isArray(list)?list.length:null;}
  if(source==='Grok'){list=value?.conversations;const token=value?.nextPageToken;if(token)next={source,key:source+':list:'+token,kind:'list',path:'/rest/app-chat/conversations?pageSize=60&pageToken='+encodeURIComponent(token)};total=value?.total??null;}
  if(source==='Kimi'){list=value?.chats??value?.data?.chats;const token=value?.nextPageToken??value?.next_page_token;if(token)next={...task,key:source+':list:'+token,body:{page_size:50,page_token:token}};total=value?.total??null;}
  if(source==='DeepSeek'){const d=value?.data?.biz_data??value;if(value.code&&value.code!==0||value.data?.biz_code&&value.data.biz_code!==0)throw Error('DeepSeek отклонил запрос');list=d.chat_sessions;const token=d.next_cursor??d.nextCursor;if(token)next={...task,key:source+':list:'+token,path:'/api/v0/chat_session/fetch_page?count=100&cursor='+encodeURIComponent(token)};else if(d.has_more===true||list?.length===100)warning='DeepSeek не подтвердил конец списка. Сохранены доступные беседы; полнота истории неизвестна.';}
  if(source==='Gemini'){const d=value?.data;list=Array.isArray(d?.[2])?d[2]:d?.[0];if(Array.isArray(list)){if(list.some(x=>!Array.isArray(x)||typeof x[0]!=='string'||!x[0].startsWith('c_')))throw Error('Идентификаторы Gemini изменились');list=list.map(x=>({id:x[0],title:x[1]}));}const token=typeof d?.[1]==='string'?d[1]:null;if(token)next={...task,key:source+':list:'+token,rpcData:[100,token,[0,null,1]]};}
  if(!Array.isArray(list))throw Error('Формат списка '+source+' изменился');
  for(const x of list){const id=x.id||x.uuid||x.conversationId||x.chatId;if(!id)throw Error('Беседа без идентификатора');tasks.push(detailTask(source,id,{org:task.org,title:x.title||x.name}));}
  if(next)tasks.push(next);else enumerated=!warning;
  return {tasks:tasks.filter(Boolean),total,enumerated,discovered:list.length,chatIDs:list.map(x=>String(x.id||x.uuid||x.conversationId||x.chatId)),completedSection:enumerated?(task.section||'history'):null,warning};
 }
 if(task.kind==='detail'&&source==='Kimi'){
  const token=value?.nextPageToken??value?.next_page_token;if(token)tasks.push({...task,key:source+':detail:'+task.id+':'+token,body:{...task.body,page_token:token}});
 }
 if(task.kind==='detail'&&source==='DeepSeek'){const d=value?.data?.biz_data??value,token=d.next_cursor??d.nextCursor;if(token)tasks.push({...task,key:source+':detail:'+task.id+':'+token,path:'/api/v0/chat/history_messages?chat_session_id='+encodeURIComponent(task.id)+'&cache_version=0&cursor='+encodeURIComponent(token)});else if(d.has_more===true)throw Error('DeepSeek сообщил о продолжении, но не вернул курсор');}
 return {tasks,total,enumerated};
}
// Gemini's positional protocol is intentionally isolated. Unknown shapes preserve raw data and stop traversal.
export async function normalizeArchive(source,value,account,task={}){
 if(source!=='Gemini')return normalize(source,value,account,task);
 const data=value?.data,id=task.id||value?.conversationId;if(value?.rpc!=='hNvQHb'||!Array.isArray(data)||!id)throw Error('Формат беседы Gemini изменился');
 const turns=Array.isArray(data[0])?data[0]:data,messages=[];let model=null;
 const hash=async t=>Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(t))),b=>b.toString(16).padStart(2,'0')).join('');
 function files(v){const found=new Map();function walk(a,depth=0){if(depth>40||!Array.isArray(a))return;const mime=[a[10],a[11]].find(x=>typeof x==='string'&&x.startsWith('image/'));if(mime&&typeof a[3]==='string'){try{const u=new URL(a[3]);if(u.protocol==='https:'&&(u.hostname==='googleusercontent.com'||u.hostname.endsWith('.googleusercontent.com'))){const key=typeof a[2]==='string'?a[2]:u.pathname;found.set(key,{id:key,name:key,mime,url:u.href,raw:scrub(a)});}}catch{}}for(const x of a)walk(x,depth+1);}walk(v);return [...found.values()];}
 for(const turn of [...turns].reverse()){
  if(!Array.isArray(turn))throw Error('Формат шага Gemini изменился');const stamp=[turn[1],turn[4]].find(x=>Array.isArray(x)&&typeof x[0]==='number'&&x[0]>1e9),at=stamp?time(stamp[0]):null;
  const ids=Array.isArray(turn[0])?turn[0]:[turn[0]],stable=ids.find(x=>typeof x==='string'&&x.startsWith('r_'))||await hash(JSON.stringify(turn));
  const u=turn[2]?.[0]?.[0],a=turn[3]?.[0]?.[0]?.[1]?.[0];if(typeof u!=='string'&&typeof a!=='string')throw Error('Не удалось прочитать шаг Gemini');
  if(typeof u==='string')messages.push({id:stable+':user',role:'user',text:u,raw:scrub(turn[2]),time:at,parentId:null,attachments:files(turn[2])});
  if(typeof a==='string'||files(turn[3]).length)messages.push({id:stable+':assistant',role:'assistant',text:typeof a==='string'?a:'',raw:scrub(turn[3]),time:at,parentId:stable+':user',attachments:files(turn[3])});
  if(typeof turn[3]?.[21]==='string')model=turn[3][21];
 }
 return {source,account,id,title:task.title||'Беседа '+id,url:'https://gemini.google.com/app/'+id.replace(/^c_/,''),model,messages,events:[]};
}
