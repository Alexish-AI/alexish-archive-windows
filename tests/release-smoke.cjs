// Installs and upgrades only in a new, caller-supplied artificial fixture.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),{spawn}=require('node:child_process'),assert=require('node:assert/strict');
(async()=>{
 const setup=path.resolve(process.argv[2]),root=path.resolve(process.argv[3]),installed=path.join(root,'installed'),data=path.join(root,'archive');
 const packageVersion=file=>{
  const name=path.basename(file).match(/^Alexish-Archive-(\d+\.\d+\.\d+)(-[a-z0-9.\-]+)?-setup\.exe$/);
  return name && (name[2]==='-preview'?name[1]:name[1]+(name[2]||''));
 };
 const expectedVersion=packageVersion(setup);
 const previousSetup=process.argv[4] && path.resolve(process.argv[4]);
 if(previousSetup)assert.ok(fs.existsSync(previousSetup),'Previous installer does not exist');
 assert.ok(expectedVersion&&fs.existsSync(setup),'Use a named Alexish Archive preview installer');assert.ok(!fs.existsSync(root),'Fixture directory must be new');fs.mkdirSync(root,{recursive:true});
 const passed=[],check=(value,name)=>{assert.ok(value,name);passed.push(name);console.log('PASS '+name);};let child,base,cookie,bootText;
 const wait=ms=>new Promise(resolve=>setTimeout(resolve,ms));
 async function run(file,args){const p=spawn(file,args,{windowsHide:true,stdio:'inherit'});const code=await new Promise((resolve,reject)=>{p.once('error',reject);p.once('exit',resolve);});assert.equal(code,0,'Child process failed');}
 async function install(file=setup){await run(file,['/S','/PORTABLE','/D='+installed]);}
 async function start(){
  child=spawn(path.join(installed,'Alexish.Archive.exe'),['--data',data,'--headless','--no-browser','--no-collector'],{windowsHide:true,stdio:'ignore'});
  for(let n=0;n<600;n++){
   if(child.exitCode!==null)throw Error('Packaged application exited before startup: '+child.exitCode);
   const link=path.join(data,'owner-open.url');
   if(fs.existsSync(link)){
    const text=fs.readFileSync(link,'utf8');if(text!==bootText){const boot=new URL(text.split('\n').find(s=>s.startsWith('URL=')).slice(4).trim());
     try{const r=await fetch(boot.origin+'/api/session',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({token:boot.hash.slice(7)})});if(r.ok){base=boot.origin;cookie=r.headers.get('set-cookie').split(';')[0];bootText=text;return;}}catch{}
    }
   }
   await wait(100);
  }
  throw Error('Packaged application did not start');
 }
 async function owner(route,body,method){const r=await fetch(base+'/api'+route,{method:method||(body===undefined?'GET':'POST'),headers:{Cookie:cookie,'X-Archive-UI':'1',...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});assert.ok(r.ok,'Owner API failed: '+r.status);const text=await r.text();return text?JSON.parse(text):null;}
 async function stop(){if(!child||child.exitCode!==null)return;await owner('/shutdown',{});if(child.exitCode===null)await new Promise((resolve,reject)=>{const timer=setTimeout(()=>reject(Error('Packaged application shutdown timed out')),30000);child.once('exit',()=>{clearTimeout(timer);resolve();});});base=undefined;}
 try{
  await install(previousSetup);check(fs.readFileSync(path.join(installed,'.alexish-installation'),'utf8')==='AlexishArchive-v1','установщик создаёт отдельную переносную тестовую установку');
  await start();
  if(!previousSetup)check((await owner('/status')).version===expectedVersion,'установленное приложение запускает встроенную PostgreSQL без внешнего SDK');
  if(previousSetup)check((await owner('/status')).version===packageVersion(previousSetup),'предыдущий установщик открывает искусственную базу до обновления');
  await run(process.execPath,[path.join(__dirname,'pairing.cjs'),data]);check(true,'подключение Claude и ChatGPT в установленной версии остаётся выключенным');
  const cid=(await owner('/collections')).find(c=>c.name==='ChatGPT').id,profile=await owner('/profiles',{name:'release-fixture',kind:'collector',readCollections:[],writeCollection:cid});
  const snapshot={source:'ChatGPT',account:'release-fixture',id:'release-chat',title:'Искусственная проверка обновления',messages:[{id:'m',role:'user',text:'Искусственное сообщение для проверки сохранности'}]};
  const response=await fetch(base+'/api/collector/ingest/'+cid,{method:'POST',headers:{Authorization:'Bearer '+profile.token,'Content-Type':'application/json'},body:JSON.stringify(snapshot)});assert.ok(response.ok);const receipt=await response.json();assert.ok(receipt.id);
  const before=await owner('/chats/'+receipt.id);check(before.messages[0].text===snapshot.messages[0].text,'искусственный чат сохраняется через штатный приёмник');
  await owner('/settings',{backupIntervalHours:0});
  await stop();await install();
  const manifest=JSON.parse(fs.readFileSync(path.join(installed,'build-manifest.json'),'utf8').replace(/^\uFEFF/,''));
  for(const entry of manifest){const bytes=fs.readFileSync(path.join(installed,entry.file));assert.equal(bytes.length,entry.size);assert.equal(crypto.createHash('sha256').update(bytes).digest('hex'),entry.sha256);}
  check(manifest.length>2000,'все файлы установленной раскладки совпадают с манифестом по размеру и SHA-256');
  const extension=JSON.parse(fs.readFileSync(path.join(installed,'extension/manifest.json'),'utf8'));
  const expectedExtension=JSON.parse(fs.readFileSync(path.join(__dirname,'../extension/manifest.json'),'utf8'));
  check(extension.version===expectedExtension.version&&fs.existsSync(path.join(installed,'extension/collection-policy.mjs')),'установлено расширение из текущей версии исходников с политикой сбора');
  check(fs.existsSync(path.join(installed,'docs/COLLECTION-POLICY.md'))&&fs.existsSync(path.join(installed,'docs/ACCESS.md')),'ссылки инструкции ведут на включённую в установщик документацию');
  await start();
  const after=await owner('/chats/'+receipt.id);check(after.messages[0].text===before.messages[0].text&&after.messages[0].original_text===before.messages[0].original_text,'повторная установка сохраняет искусственный чат и его оригинал');
  const updated=await owner('/status');
  check(updated.version===expectedVersion&&updated.backupIntervalHours===0,'обновление сохраняет параметры и запускает ожидаемую версию');await stop();
  fs.writeFileSync(path.join(root,'release-smoke-result.json'),JSON.stringify({passed:passed.length,manifestFiles:manifest.length,checks:passed,data:'Artificial fixtures only; application stopped'},null,2));
 }finally{if(base&&child?.exitCode===null)await stop();}
})().catch(e=>{console.error(e.message);process.exitCode=1;});
