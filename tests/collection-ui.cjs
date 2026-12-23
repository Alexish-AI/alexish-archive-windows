const fs=require('node:fs'),path=require('node:path'),http=require('node:http'),assert=require('node:assert/strict'),{chromium}=require('playwright');
(async()=>{
 const out=path.resolve(process.argv[2]);fs.mkdirSync(out,{recursive:true});
 const extension=path.resolve(process.argv[3]||path.join(__dirname,'../extension')),passed=[];
 const check=(value,name)=>{assert.ok(value,name);passed.push(name);console.log('PASS '+name);};
 const server=http.createServer((req,res)=>{
  if(req.url==='/api/collector/collections'){res.setHeader('Content-Type','application/json');return res.end(JSON.stringify(['Claude','ChatGPT','Grok'].map(name=>({id:name,name}))));}
  const file=path.resolve(extension,'.'+req.url);if(!file.startsWith(extension+path.sep)||!fs.existsSync(file)){res.statusCode=404;return res.end();}
  res.setHeader('Content-Type',file.endsWith('.html')?'text/html':file.endsWith('.css')?'text/css':'text/javascript');res.end(fs.readFileSync(file));
 });
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
 const browser=await chromium.launch({headless:true,channel:'msedge'});
 try{
  const origin='http://127.0.0.1:'+server.address().port;
  function setup(origin){
   const c={url:origin,token:'fixture',account:'fixture',enabled:true,initialHistory:true},local={connections:{ChatGPT:{...c},Claude:{...c},Grok:{...c}}};window.fixtureLocal=local;
   window.chrome={storage:{local:{get:async keys=>typeof keys==='string'?{[keys]:local[keys]}:Object.fromEntries(keys.map(k=>[k,local[k]])),set:async values=>Object.assign(local,values)}},runtime:{sendMessage:async m=>m.type==='status'?{state:{sources:{}},queued:0}:{ok:true}}};
  }
  const page=await browser.newPage({viewport:{width:1050,height:1000},locale:'ru-RU'});
  await page.addInitScript(setup,origin);
  await page.goto(origin+'/options.html');
  await page.getByRole('heading',{name:'Подключение архива'}).waitFor();
  for(const source of ['ChatGPT','Claude']){
   await page.selectOption('[name=source]',source);
   check(!await page.isChecked('[name=enabled]')&&await page.isDisabled('[name=initialHistory]')&&!await page.isChecked('[name=initialHistory]'),source+': старые настройки показывают выключенный перехват и недоступный обход');
   check(await page.isVisible('#capture-consent')&&(await page.textContent('#collection-notice')).includes('возможна блокировка'),source+': видны отдельное подтверждение и предупреждение');
  }
  await page.check('[name=enabled]');await page.click('button[type=submit]');
  await page.waitForFunction(()=>document.querySelector('#status').textContent.includes('отдельно подтверди'));
  check(!(await page.evaluate(()=>window.fixtureLocal.connections.Claude.captureConsentVersion)),'без подтверждения пассивный режим не сохраняется');
  await page.check('[name=captureConsent]');await page.click('button[type=submit]');
  await page.waitForFunction(()=>window.fixtureLocal.connections.Claude.captureConsentVersion===1);
  check(await page.evaluate(()=>window.fixtureLocal.connections.Claude.enabled&&!window.fixtureLocal.connections.Claude.initialHistory),'отдельное подтверждение включает только пассивный режим');
  await page.screenshot({path:path.join(out,'extension-claude.png'),fullPage:true});
  await page.selectOption('[name=source]','Grok');check(!await page.isDisabled('[name=initialHistory]')&&!await page.isVisible('#capture-consent'),'другие источники сохраняют прежние настройки');
  const english=await browser.newPage({locale:'en-US'});
  await english.addInitScript(setup,origin);
  await english.goto(origin+'/options.html');
  await english.getByRole('heading',{name:'Connect to the archive'}).waitFor();
  await english.getByRole('combobox',{name:'Service'}).selectOption('Claude');
  check(await english.isDisabled('[name=initialHistory]') &&
   (await english.textContent('#collection-notice')).includes('Automatic requests to Claude are disabled') &&
   (await english.getByLabel(/I understand/).count())===1,'английский интерфейс сохраняет отдельное согласие и блокировку обхода');
  await english.getByLabel(/Save data received/).check();
  await english.getByRole('button',{name:'Save connection'}).click();
  await english.getByRole('status').getByText(/Confirm the account suspension warning/).waitFor();
  await english.close();

  for(const source of ['Claude','ChatGPT']){
   const tab=await browser.newPage();let requests=0;
   const host=source==='Claude'?'claude.ai':'chatgpt.com',api=source==='Claude'?'/api/settings':'/backend-api/settings';
   await tab.route('**/*',route=>{
    const u=new URL(route.request().url());if(u.href==='https://'+host+'/')return route.fulfill({contentType:'text/html',body:'<!doctype html><title>Artificial collection fixture</title>'});
    if(u.hostname===host&&u.pathname===api){requests++;return route.fulfill({contentType:'application/json',body:'{"setting":"fixture"}'});}return route.abort();
   });
   await tab.addInitScript(()=>{
    let policy={capture:false,requests:false};const changed=[],listeners=[];window.fixtureCaptured=[];
    window.chrome={storage:{onChanged:{addListener:fn=>changed.push(fn)}},runtime:{sendMessage:async m=>{if(m.type==='capture-policy')return policy;if(m.type==='capture'){window.fixtureCaptured.push(m);return {ok:true};}},onMessage:{addListener:fn=>listeners.push(fn)}}};
    window.fixturePolicy=capture=>{policy={capture,requests:false};for(const fn of changed)fn({connections:{}},'local');};
    window.fixtureRequest=()=>new Promise(resolve=>listeners[0]({type:'request',path:'/api/settings'},{},resolve));
   });
   await tab.addInitScript({path:path.join(extension,'bridge.js')});await tab.addInitScript({path:path.join(extension,'content.js')});await tab.goto('https://'+host+'/');
   await tab.evaluate(api=>fetch(api).then(r=>r.text()),api);await tab.waitForTimeout(100);
   check(await tab.evaluate(()=>window.fixtureCaptured.length===0),source+': мост страницы и content script не собирают данные до включения');
   const blocked=await tab.evaluate(()=>window.fixtureRequest());check(blocked.policyBlocked&&requests===1,source+': content script блокирует дополнительный запрос');
   await tab.evaluate(()=>window.fixturePolicy(true));await tab.waitForTimeout(50);await tab.evaluate(api=>fetch(api).then(r=>r.text()),api);
   await tab.waitForFunction(()=>window.fixtureCaptured.some(x=>x.kind==='json'));check(requests===2,source+': изменение настроек включает только обычный ответ сайта');
   await tab.evaluate(()=>window.fixturePolicy(false));await tab.waitForTimeout(50);const before=await tab.evaluate(()=>window.fixtureCaptured.length);await tab.evaluate(api=>fetch(api).then(r=>r.text()),api);await tab.waitForTimeout(100);
   check(await tab.evaluate(before=>window.fixtureCaptured.length===before,before),source+': выключение применяется в уже открытой вкладке');await tab.close();
  }
  fs.writeFileSync(path.join(out,'collection-ui-result.json'),JSON.stringify({passed:passed.length,checks:passed},null,2));
 }finally{await browser.close();await new Promise(resolve=>server.close(resolve));}
})().catch(e=>{console.error(e.message);process.exitCode=1;});
