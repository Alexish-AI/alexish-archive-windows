const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),{chromium}=require('playwright');
(async()=>{
 const extension=path.resolve(process.argv[3]||path.join(__dirname,'../extension'));const folder=path.resolve(process.argv[2]);fs.mkdirSync(folder,{recursive:true});const browser=await chromium.launch({headless:true,channel:'msedge'}),passed=[];const check=(v,n)=>{assert.ok(v,n);passed.push(n);console.log('PASS '+n);};
 try{
  const page=await browser.newPage();let backendAuthorization=false,binaryRequests=0;const bytes=Buffer.from(Array.from({length:150000},(_,i)=>i%256));
  await page.route('**/*',async route=>{const u=new URL(route.request().url());
   if(u.href==='https://chatgpt.com/'||u.href==='https://grok.com/')return route.fulfill({contentType:'text/html',body:'<!doctype html><title>Archive fixture</title>'});
   if(u.pathname==='/api/auth/session')return route.fulfill({contentType:'application/json',body:'{"accessToken":"fixture-credential","refresh_token":"fixture-refresh","userToken":"fixture-user-secret","session_key":"fixture-session-secret","token":"fixture-generic-secret","user":{"id":"fixture-account"}}'});
   if(u.pathname==='/backend-api/conversation/c'){backendAuthorization=route.request().headers().authorization==='Bearer fixture-credential';return route.fulfill({contentType:'application/json',body:'{"conversation_id":"c","mapping":{}}'});}
   if(u.pathname==='/backend-api/conversation')return route.fulfill({contentType:'text/event-stream',body:'data: {"conversation_id":"c","text":"Первый шаг","access_token":"excluded"}\n\ndata: {"text":"Результат"}\n\ndata: [DONE]\n\n'});
   if(u.hostname==='files.oaiusercontent.com'||u.hostname==='assets.grok.com'){binaryRequests++;return route.fulfill({contentType:'application/octet-stream',headers:{'Access-Control-Allow-Origin':u.hostname==='assets.grok.com'?'https://grok.com':'https://chatgpt.com'},body:bytes});}
   await route.abort();
  });
  await page.addInitScript(()=>{window.fixtureCaptured=[];window.addEventListener('message',e=>{if(e.data?.alexishArchive==='captured'){window.fixtureCaptured.push(e.data);if(e.data.ack)window.postMessage({alexishArchive:'ack',id:e.data.ack,ok:true},location.origin);}});window.fixtureRequest=m=>new Promise(resolve=>{const id=crypto.randomUUID();function listener(e){if(e.data?.alexishArchive==='result'&&e.data.id===id){window.removeEventListener('message',listener);resolve(e.data);}}window.addEventListener('message',listener);window.postMessage({alexishArchive:'request',id,...m},location.origin);});});
  await page.addInitScript({path:path.join(extension,'bridge.js')});await page.goto('https://chatgpt.com/');
  await page.evaluate(()=>fetch('/api/auth/session').then(r=>r.text()));await page.waitForTimeout(100);check((await page.evaluate(()=>window.fixtureCaptured.length))===0,'пассивный перехват ChatGPT выключен при загрузке страницы');
  await page.evaluate(()=>new Promise(resolve=>{window.postMessage({alexishArchive:'collection-policy',capture:true,requests:true},location.origin);setTimeout(resolve,0);}));
  const auth=await page.evaluate(()=>window.fixtureRequest({path:'/api/auth/session'}));check(auth.policyBlocked&&!JSON.stringify(auth).includes('fixture-credential')&&!JSON.stringify(auth).includes('fixture-refresh')&&!JSON.stringify(auth).includes('fixture-user-secret')&&!JSON.stringify(auth).includes('fixture-session-secret')&&!JSON.stringify(auth).includes('fixture-generic-secret'),'авторизация остаётся внутри страницы и не попадает в архив');
  await page.evaluate(async()=>{await fetch('/api/auth/session');await fetch('/backend-api/conversation/c',{headers:{Authorization:'Bearer fixture-credential'}});});check(backendAuthorization,'пассивный режим получает обычный ответ сайта без дополнительного запроса расширения');
  await page.evaluate(async()=>{await fetch('/backend-api/conversation',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({conversation_id:'c',messages:[{text:'Вопрос'}],authorization:'excluded'})}).then(r=>r.text());});
  await page.waitForFunction(()=>window.fixtureCaptured.some(x=>x.kind==='stream-end'));
  const frames=await page.evaluate(()=>window.fixtureCaptured.filter(x=>x.kind==='stream'));
  check(frames.some(x=>x.text.includes('Первый шаг'))&&frames.some(x=>x.text.includes('Результат')),'поток сохраняется последовательными доступными кадрами');check(frames.map(x=>x.index).every((n,i)=>n===i),'у кадров устойчивый порядок для возобновления');
  check(!JSON.stringify(frames).includes('excluded'),'секреты транспорта исключаются из кадров и исходного запроса');
  const blocked=await page.evaluate(()=>window.fixtureRequest({path:'https://files.oaiusercontent.com/fixture',binary:true,assetKey:'fixture-blocked'}));check(blocked.policyBlocked&&binaryRequests===0,'даже при включённом пассивном режиме ChatGPT запросы файлов заблокированы');
  await page.goto('https://grok.com/');
  const binary=await page.evaluate(()=>window.fixtureRequest({path:'https://assets.grok.com/fixture',binary:true,assetKey:'fixture-asset'}));check(binary.status===200,'оригинал файла скачивается без преобразования в изображение');
  const packets=await page.evaluate(()=>window.fixtureCaptured.filter(x=>x.kind==='binary-chunk').map(x=>x.data)),end=await page.evaluate(()=>window.fixtureCaptured.find(x=>x.kind==='binary-end'));
  check(Buffer.concat(packets.map(x=>Buffer.from(x,'base64'))).equals(bytes)&&end.size===bytes.length,'пакеты собираются в точную копию исходного файла');
  check(packets.length>1&&packets.every(x=>Buffer.from(x,'base64').length<=65536),'большие файлы передаются ограниченными пакетами');
  const bad=await page.evaluate(()=>window.fixtureRequest({path:'http://127.0.0.1/private',binary:true,assetKey:'fixture-asset'}));check(bad.status===0&&binaryRequests===1,'ссылка из чата не открывает локальные или чужие адреса');
  fs.writeFileSync(path.join(folder,'bridge-result.json'),JSON.stringify({passed:passed.length,checks:passed},null,2));
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
