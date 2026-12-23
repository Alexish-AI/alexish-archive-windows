const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
 const root=path.resolve(process.argv[2]),out=path.resolve(process.argv[3]);fs.mkdirSync(out,{recursive:true});
 const u=new URL(fs.readFileSync(path.join(root,'owner-open.url'),'utf8').split('\n').find(x=>x.startsWith('URL=')).slice(4).trim()),base=u.origin;
 const login=await fetch(base+'/api/session',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({token:u.hash.slice(7)})}),cookie=login.headers.get('set-cookie').split(';')[0];
 const headers={Cookie:cookie,'X-Archive-UI':'1','Content-Type':'application/json'},passed=[];
 async function owner(route,body){const r=await fetch(base+'/api'+route,{method:body===undefined?'GET':'POST',headers,body:body===undefined?undefined:JSON.stringify(body)});assert.equal(r.status,200,route);const t=await r.text();return t?JSON.parse(t):null;}
 const check=(v,n)=>{assert.ok(v,n);passed.push(n);console.log('PASS '+n);},collection=(await owner('/collections')).find(c=>c.name==='ChatGPT').id;
 const collector=await owner('/profiles',{name:'Pagination fixture',kind:'collector',readCollections:[],writeCollection:collection}),account='pagination-'+Date.now(),term='PaginationFixtureUniqueWord';
 try{
  const r=await fetch(base+'/api/collector/ingest/'+collection,{method:'POST',headers:{Authorization:'Bearer '+collector.token,'Content-Type':'application/json'},body:JSON.stringify({source:'ChatGPT',account,id:'many',title:'Many results',messages:Array.from({length:136},(_,n)=>({id:'m'+n,role:'user',text:term})),events:Array.from({length:105},(_,n)=>({id:'e'+n,kind:'tool',payload:{command:term}}))})});assert.equal(r.status,200);
  const a=await owner('/search?q='+term+'&mode=literal&offset=0&limit=100'),b=await owner('/search?q='+term+'&mode=literal&offset=100&limit=100');
  check(a.length===100&&b.length===36&&new Set([...a,...b].map(v=>v.id)).size===136,'поиск выдаёт все результаты после первой сотни без пропусков и дублей');
  const ea=await owner('/search?q='+term+'&mode=technical_literal&offset=0&limit=100'),eb=await owner('/search?q='+term+'&mode=technical_literal&offset=100&limit=100');
  check(ea.length===100&&eb.length===5&&new Set([...ea,...eb].map(v=>v.id)).size===105,'поиск действий выдаёт вторую страницу независимо от сообщений');
  const chats=await owner('/chats?q='+term+'&mode=literal');check(chats.some(c=>c.account===account),'фильтр списка чатов учитывает полные результаты поиска');
  const normalized=JSON.stringify([{source:'Kimi',account,id:'normalized',title:'Normalized fixture',messages:[{id:'m',role:'user',text:'Normalized source preserved'}]}]);
  const ir=await fetch(base+'/api/import-file/Archive?account='+account+'&name=archive.json',{method:'POST',headers,body:normalized});assert.equal(ir.status,200);const job=await ir.json();let state;
  for(let n=0;n<100;n++){state=(await owner('/imports')).find(i=>i.id===job.id)?.state;if(state==='done'||state==='failed')break;await new Promise(r=>setTimeout(r,100));}
  check(state==='done'&&(await owner('/chats')).some(c=>c.source==='Kimi'&&c.external_id==='normalized'&&c.account===account),'нормализованный импорт распределяется по коллекции исходного сервиса');
  const config=await owner('/client-config');check(typeof config.executable==='string'&&config.url===base,'конфигурация подключения содержит адрес работающего архива');
 }finally{await owner('/profiles/'+collector.id+'/disable',{});}
 fs.writeFileSync(path.join(out,'regressions-result.json'),JSON.stringify({passed:passed.length,checks:passed},null,2));
})().catch(e=>{console.error(e.message);process.exitCode=1;});
