const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
 const root=path.resolve(process.argv[2]),boot=new URL(fs.readFileSync(path.join(root,'owner-open.url'),'utf8').split('\n').find(x=>x.startsWith('URL=')).slice(4).trim());const base=boot.origin,origin='chrome-extension://'+'a'.repeat(32),other='chrome-extension://'+'b'.repeat(32),passed=[];
 const check=(v,n)=>{assert.ok(v,n);passed.push(n);console.log('PASS '+n);};let r=await fetch(base+'/api/session',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({token:boot.hash.slice(7)})});const cookie=r.headers.get('set-cookie').split(';')[0];
 async function owner(route,value){const r=await fetch(base+'/api'+route,{method:value===undefined?'GET':'POST',headers:{Cookie:cookie,'X-Archive-UI':'1','Content-Type':'application/json'},body:value===undefined?undefined:JSON.stringify(value)});assert.equal(r.status,200);const t=await r.text();return t?JSON.parse(t):null;}
 r=await fetch(base+'/api/pair/start',{method:'POST',headers:{Origin:'https://attacker.example','Content-Type':'application/json'},body:'{}'});check(r.status===403,'сайт не создаёт запрос подключения расширения');
 r=await fetch(base+'/api/pair/start',{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify({account:'pair-fixture',sources:['Kimi','ChatGPT']})});assert.equal(r.status,200);const pair=await r.json();
 const pending=await owner('/pairing');check(pending.some(x=>x.id===pair.id)&&!JSON.stringify(pending).includes(pair.ticket),'пользователь видит запрос и права без секретного билета');
 r=await fetch(base+'/api/pair/status',{headers:{Origin:origin,Authorization:'Bearer '+pair.ticket}});check((await r.json()).connections===null,'до разрешения пользователя ключи не выдаются');
 r=await fetch(base+'/api/pairing/'+pair.id+'/approve',{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify({sources:['Kimi']})});check(r.status===401,'расширение не подтверждает своё подключение');
 await owner('/pairing/'+pair.id+'/approve',{sources:['Kimi']});
 r=await fetch(base+'/api/pair/status',{headers:{Origin:other,Authorization:'Bearer '+pair.ticket}});check(r.status===404,'другой адрес расширения не получает ключ даже с билетом');
 r=await fetch(base+'/api/pair/status',{headers:{Origin:origin,Authorization:'Bearer '+pair.ticket}});const ready=await r.json();check(Object.keys(ready.connections).join()==='Kimi','выдаются права только на выбранный пользователем сервис');const c=ready.connections.Kimi;
 r=await fetch(base+'/api/collector/collections',{headers:{Origin:origin,Authorization:'Bearer '+c.token}});check(r.status===200&&(await r.json()).map(x=>x.name).join()==='Kimi','выданный сборщик изолирован выбранной коллекцией');
 r=await fetch(base+'/api/chats',{headers:{Origin:origin,Authorization:'Bearer '+c.token}});check(r.status===401,'ключ расширения не открывает окно владельца');
 r=await fetch(base+'/api/pair/finish',{method:'POST',headers:{Origin:origin,Authorization:'Bearer '+pair.ticket}});assert.equal(r.status,200);
 r=await fetch(base+'/api/pair/status',{headers:{Origin:origin,Authorization:'Bearer '+pair.ticket}});check(r.status===404,'после получения настроек временный билет удаляется');
 r=await fetch(base+'/api/pair/start',{method:'POST',headers:{Origin:origin,'Content-Type':'application/json'},body:JSON.stringify({account:'restricted-pair-fixture',sources:['Claude','ChatGPT']})});assert.equal(r.status,200);const restrictedPair=await r.json();
 await owner('/pairing/'+restrictedPair.id+'/approve',{sources:['Claude','ChatGPT']});
 r=await fetch(base+'/api/pair/status',{headers:{Origin:origin,Authorization:'Bearer '+restrictedPair.ticket}});assert.equal(r.status,200);const restrictedReady=await r.json();
 for(const source of ['Claude','ChatGPT'])check(restrictedReady.connections[source].enabled===false&&restrictedReady.connections[source].initialHistory===false,source+': подтверждение владельца выдаёт подключение без включения сбора и обхода');
 r=await fetch(base+'/api/pair/finish',{method:'POST',headers:{Origin:origin,Authorization:'Bearer '+restrictedPair.ticket}});assert.equal(r.status,200);
 fs.writeFileSync(path.join(root,'pairing-result.json'),JSON.stringify({passed:passed.length,checks:passed},null,2));
})().catch(e=>{console.error(e.message);process.exitCode=1;});
