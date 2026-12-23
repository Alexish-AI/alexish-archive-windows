const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),{spawn}=require('node:child_process');
(async()=>{
 const exe=path.resolve(process.argv[2]),root=path.resolve(process.argv[3]);fs.mkdirSync(root,{recursive:true});let child,base,cookie,previous='',passed=[];
 async function owner(route,body){const r=await fetch(base+'/api'+route,{method:body===undefined?'GET':'POST',headers:{Cookie:cookie,'X-Archive-UI':'1',...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});assert.equal(r.status,200,route);const t=await r.text();return t?JSON.parse(t):null;}
 async function start(){child=spawn(exe,['--data',root,'--headless','--no-browser','--no-collector'],{windowsHide:true,stdio:'ignore'});for(let n=0;n<200;n++){const p=path.join(root,'owner-open.url');if(fs.existsSync(p)){const text=fs.readFileSync(p,'utf8');if(text!==previous){const u=new URL(text.split('\n').find(x=>x.startsWith('URL=')).slice(4).trim());base=u.origin;try{const r=await fetch(base+'/api/session',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({token:u.hash.slice(7)})});if(r.status===200){cookie=r.headers.get('set-cookie').split(';')[0];previous=text;return;}}catch{}}}await new Promise(r=>setTimeout(r,100));}throw Error('Fixture archive did not start');}
 async function stop(){if(!child||child.exitCode!==null)return;await owner('/shutdown',{});await new Promise((resolve,reject)=>{const timer=setTimeout(()=>reject(Error('Fixture archive did not stop')),30000);child.once('exit',()=>{clearTimeout(timer);resolve();});});}
 const check=(v,n)=>{assert.ok(v,n);passed.push(n);console.log('PASS '+n);};
 try{
  await start();const cid=(await owner('/collections')).find(c=>c.name==='ChatGPT').id,p=await owner('/profiles',{name:'Coverage fixture',kind:'collector',readCollections:[],writeCollection:cid});
  const r=await fetch(base+'/api/collector/ingest/'+cid,{method:'POST',headers:{Authorization:'Bearer '+p.token,'Content-Type':'application/json'},body:JSON.stringify({source:'ChatGPT',account:'coverage-fixture',id:'missing',title:'Missing attachment',messages:[{id:'m',role:'user',text:'Fixture',attachments:[{id:'ghost',name:'missing.png',mime:'image/png'}]}]})});assert.equal(r.status,200);
  check((await owner('/statistics')).missingFiles===1,'отсутствующее вложение учитывается без выдуманного файла');
  await stop();await start();let status;for(let n=0;n<50;n++){status=await owner('/status');if(status.state.issues.some(i=>i.key==='attachment-coverage'))break;await new Promise(r=>setTimeout(r,100));}
  check(status.state.color==='yellow'&&status.state.issues.some(i=>i.key==='attachment-coverage'),'перезапуск сохраняет предупреждение о неполноте вложений');
  fs.writeFileSync(path.join(root,'coverage-result.json'),JSON.stringify({passed:passed.length,checks:passed},null,2));
 }finally{await stop();}
})().catch(e=>{console.error(e.message);process.exitCode=1;});
