const fs=require('node:fs'),path=require('node:path'),http=require('node:http'),assert=require('node:assert/strict'),{spawn}=require('node:child_process');
(async()=>{
 const exe=path.resolve(process.argv[2]),folder=path.resolve(process.argv[3]);fs.mkdirSync(folder,{recursive:true});let available=true,models=0;const recorded=[],passed=[];
 const check=(v,n)=>{assert.ok(v,n);passed.push(n);console.log('PASS '+n);};
 const collection='aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
 const archive=http.createServer(async(req,res)=>{res.setHeader('Content-Type','application/json');if(req.url==='/api/collector/collections')return res.end(JSON.stringify([{name:'Локальные',id:collection}]));if(!available){res.statusCode=503;return res.end('{}');}if(req.url.startsWith('/api/collector/ingest/')){let text='';for await(const part of req)text+=part;const chat=JSON.parse(text);recorded.push(chat);return res.end(JSON.stringify({id:collection,messages:Object.fromEntries(chat.messages.map(m=>[m.id,collection]))}));}res.end('{}');});
 const upstream=http.createServer(async(req,res)=>{models++;if(req.url==='/v1/models')return res.end('{"data":[]}');let text='';for await(const part of req)text+=part;const body=JSON.parse(text);if(body.model==='fail'){res.statusCode=500;res.setHeader('Content-Type','application/json');return res.end('{"error":{"message":"fixture error"}}');}if(body.stream){res.setHeader('Content-Type','text/event-stream');res.write('data: {"choices":[{"index":0,"delta":{"content":"Первый "},"finish_reason":null}]}\n\n');res.write('data: {"choices":[{"index":0,"delta":{"content":"ответ"},"finish_reason":"stop"}],"usage":{"total_tokens":17}}\n\n');return res.end('data: [DONE]\n\n');}res.setHeader('Content-Type','application/json');res.end('{"choices":[{"message":{"role":"assistant","content":"Ответ модели"}}],"usage":{"total_tokens":12}}');});
 await new Promise(r=>archive.listen(0,'127.0.0.1',r));await new Promise(r=>upstream.listen(0,'127.0.0.1',r));
 const child=spawn(exe,['--recording-gateway','--outbox',folder],{windowsHide:true,stdio:'ignore',env:{...process.env,ALEXISH_ARCHIVE_URL:'http://127.0.0.1:'+archive.address().port,ALEXISH_RECORDING_TOKEN:'fixture-only',ALEXISH_UPSTREAM_URL:'http://127.0.0.1:'+upstream.address().port+'/v1',ALEXISH_GATEWAY_PORT:'0'}});
 try{
  const file=path.join(folder,'gateway-address.txt');for(let i=0;i<100&&!fs.existsSync(file);i++)await new Promise(r=>setTimeout(r,100));const base=fs.readFileSync(file,'utf8').trim();
  check(models===0,'шлюз не запускает и не опрашивает модель в фоне');
  let response=await fetch(base+'/chat/completions',{method:'POST',headers:{'Content-Type':'application/json',Origin:'https://attacker.example'},body:'{}'});check(response.status===403&&models===0,'чужая веб-страница не вызывает модель через шлюз');
  const req={model:'fixture-model',messages:[{role:'system',content:'Служебные инструкции'},{role:'user',content:'Вопрос'}]};
  response=await fetch(base+'/chat/completions',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(req)});check(response.status===200&&(await response.json()).choices[0].message.content==='Ответ модели','запрос и ответ совместимы с OpenAI chat completions');const chat=response.headers.get('x-archive-chat');check(!!chat,'хост получает постоянный идентификатор для продолжения беседы');
  response=await fetch(base+'/chat/completions',{method:'POST',headers:{'Content-Type':'application/json','X-Archive-Chat':chat},body:JSON.stringify({...req,stream:true})});const stream=await response.text();check(stream.includes('[DONE]')&&stream.includes('Первый'),'поток ответа доходит до клиента без потери кадров');
  available=false;response=await fetch(base+'/chat/completions',{method:'POST',headers:{'Content-Type':'application/json','X-Archive-Chat':chat},body:JSON.stringify({...req,model:'fail'})});await response.text();check(response.status===500,'ошибка модели возвращается клиенту');check(fs.readdirSync(folder).some(x=>x.endsWith('.json')),'при недоступном архиве запись остаётся в долговечной очереди');
  available=true;for(let i=0;i<100&&fs.readdirSync(folder).some(x=>x.endsWith('.json'));i++)await new Promise(r=>setTimeout(r,100));
  check(!fs.readdirSync(folder).some(x=>x.endsWith('.json')),'очередь удаляется только после подтверждения архива');
  check(recorded.some(c=>c.messages.some(m=>m.role==='system'&&m.text==='Служебные инструкции')),'служебные промпты сохраняет программа');
  check(recorded.some(c=>c.messages.some(m=>m.text==='Первый ответ')),'завершённый поток сохранён сообщением, промежуточные кадры отдельно');
  check(recorded.flatMap(c=>c.events).some(e=>e.payload?.usage?.total_tokens===17),'доступный расход токенов сохраняется вместе с кадром');
  check(recorded.flatMap(c=>c.events).some(e=>e.payload?.error?.message==='fixture error'),'ошибка и исходный запрос остаются в истории');
  check(models===3,'модель вызывается только для трёх запросов теста');
  fs.writeFileSync(path.join(folder,'gateway-result.json'),JSON.stringify({passed:passed.length,checks:passed},null,2));
 }finally{child.kill();archive.closeAllConnections();upstream.closeAllConnections();await new Promise(r=>archive.close(r));await new Promise(r=>upstream.close(r));}
})().catch(e=>{console.error(e);process.exitCode=1;});
