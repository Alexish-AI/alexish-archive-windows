export function normalizeChatGPT(value,account){
  if(!value||typeof value!=='object'||!value.mapping||!(value.conversation_id||value.id))throw Error('Формат беседы ChatGPT не распознан');
  const messages=[];
  for(const [nodeId,node] of Object.entries(value.mapping)){
    const m=node?.message;if(!m)continue;
    messages.push({id:m.id||nodeId,role:m.author?.role||'unknown',text:(m.content?.parts||[]).filter(x=>typeof x==='string').join('\n'),raw:m,parentId:node.parent||null,time:typeof m.create_time==='number'?new Date(m.create_time*1000).toISOString():null});
  }
  return {source:'ChatGPT',account,id:value.conversation_id||value.id,title:value.title||'Без названия',url:'https://chatgpt.com/c/'+encodeURIComponent(value.conversation_id||value.id),model:messages.findLast(m=>m.raw.metadata?.model_slug)?.raw.metadata.model_slug||null,messages,events:[]};
}
export function parseList(value){
  if(!value||!Array.isArray(value.items)||!Number.isFinite(value.total))throw Error('Формат списка ChatGPT не распознан');
  return {ids:value.items.map(x=>x.id).filter(x=>typeof x==='string'),total:value.total};
}
export function expectedFiles(chat){let count=0;for(const m of chat.messages){const p=m.raw?.content?.parts||[];count+=p.filter(x=>typeof x==='object'&&x!==null&&(x.asset_pointer||x.image_url)).length;count+=(m.raw?.metadata?.attachments||[]).length;}return count;}
