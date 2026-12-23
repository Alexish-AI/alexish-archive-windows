const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {chromium}=require('playwright');
const crypto=require('node:crypto');
const http=require('node:http');
function demoPdf() {
 const sections=['<< /Type /Catalog /Pages 2 0 R >>','<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] >>',
     ...[6,7].map(id=>'<< /Type /Page /Parent 2 0 R /MediaBox [0 0 360 460] /Resources << /Font << /F1 5 0 R >> >> /Contents '+id+' 0 R >>'),
     '<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>', ...['Archive first page','Archive search marker'].map(word=>{
         const content='BT /F1 24 Tf 30 380 Td ('+word+') Tj ET\n'; return '<< /Length '+content.length+' >>\nstream\n'+content+'endstream';
     })];
 let output='%PDF-1.4\n'; const offsets=[0];
 for(const [index, section] of sections.entries()){offsets.push(output.length);output+=(index+1)+' 0 obj\n'+section+'\nendobj\n';}
 const start=output.length;
 output+='xref\n0 '+offsets.length+'\n0000000000 65535 f \n'+offsets.slice(1).map(offset=>String(offset).padStart(10,'0')+' 00000 n \n').join('')+
     'trailer\n<< /Size '+offsets.length+' /Root 1 0 R >>\nstartxref\n'+start+'\n%%EOF\n';
 return Buffer.from(output);
}
(async()=>{
 const root=path.resolve(process.argv[2]),artifacts=path.resolve(process.argv[3]||root);fs.mkdirSync(artifacts,{recursive:true});
 const url=new URL(fs.readFileSync(path.join(root,'owner-open.url'),'utf8').split('\n').find(x=>x.startsWith('URL=')).slice(4).trim());const base=url.origin,passed=[];let cookie;
 function check(value,name){assert.ok(value,name);passed.push(name);console.log('PASS '+name);}
 async function req(route,body,token,extra={}){const r=await fetch(base+route,{method:body===undefined?'GET':'POST',headers:{...(cookie&&!token?{Cookie:cookie}:{}),'X-Archive-UI':'1',...(body===undefined?{}:{'Content-Type':'application/json'}),...(token?{Authorization:'Bearer '+token}:{}),...extra},body:body===undefined?undefined:JSON.stringify(body)});return r;}
 let r=await req('/api/chats');check(r.status===401,'HTTP без ключа не выдаёт архив');
 r=await req('/api/session',{token:url.hash.slice(7)});assert.equal(r.status,200);cookie=r.headers.get('set-cookie').split(';')[0];
 const settingsBefore=await(await req('/api/status')).json();
 const crossSection=await req('/api/settings',{section:'general',backupEnabled:!settingsBefore.backupEnabled});
 check(crossSection.status===400&&(await(await req('/api/status')).json()).backupEnabled===settingsBefore.backupEnabled,
   'раздел «Общие» отклоняет параметр резервного копирования и ничего не применяет');
 const invalidBackup=await req('/api/settings',{section:'backup',backupDirectory:path.join(artifacts,'must-not-be-applied'),
   backupIntervalHours:settingsBefore.backupIntervalHours===721?1:721});
 const settingsAfterRejected=await(await req('/api/status')).json();
 check(invalidBackup.status===400&&settingsAfterRejected.backupDirectory===settingsBefore.backupDirectory&&
   settingsAfterRejected.backupIntervalHours===settingsBefore.backupIntervalHours,
   'ошибка периода резервных копий отклоняет весь запрос раздела без частично применённого пути');
 const cols=await(await req('/api/collections')).json(),chatgpt=cols.find(c=>c.name==='ChatGPT').id;
 const collector=await(await req('/api/profiles',{name:'HTTP collector',kind:'collector',readCollections:[chatgpt],writeCollection:chatgpt})).json();
 const agent=await(await req('/api/profiles',{name:'HTTP agent',kind:'agent',readCollections:[chatgpt],writeCollection:null})).json();
 const payload={source:'ChatGPT',account:'fixture',id:'ui-chat',title:'Проверка интерфейса',model:'Искусственная модель',messages:[{id:'m1',role:'user',text:'На сервере хранятся документы. <img src=x onerror="window.stolen=1">'},{id:'m2',role:'assistant',text:'Файлы сохранены.\n```txt\nC:\\Data\\Archive --Flag\n```'}],events:[{id:'e1',kind:'tool',payload:{command:'dir',output:'1 file',error:null}}]};
 r=await req('/api/collector/ingest/'+chatgpt,payload,collector.token);assert.equal(r.status,200);const id=(await r.json()).id;
check((await req('/api/collector/chats',undefined,collector.token)).status===404,'HTTP-сборщик не читает архивные чаты');
 const original=await(await req('/api/chats/'+id)).json(),messageId=original.messages.find(m=>m.external_id==='m1').id,fileBytes=Buffer.from('HTTP attachment fixture'),hash=crypto.createHash('sha256').update(fileBytes).digest('hex');
 r=await fetch(base+'/api/collector/files/'+messageId+'?external=http-file&name=fixture.txt&mime=text%2Fplain',{method:'POST',headers:{Authorization:'Bearer '+collector.token},body:fileBytes});assert.equal(r.status,200);const fileId=(await r.json()).id;
 const pdfBytes=demoPdf();
 const uploadPdf=async(name,bytes)=>{
   const url=new URLSearchParams({external:name,name,mime:'application/pdf'});
   const response=await fetch(base+'/api/collector/files/'+messageId+'?'+url,{method:'POST',headers:{Authorization:'Bearer '+collector.token},body:bytes});
   assert.ok(response.ok);return (await response.json()).id;
 };
 const pdfId=await uploadPdf('demo.pdf',pdfBytes);
 const imagePost=await fetch(base+'/api/collector/files/'+messageId+'?external=fixture-image&name=vision.png&mime=image%2Fpng',{
   method:'POST',headers:{Authorization:'Bearer '+collector.token},body:Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j7v0AAAAASUVORK5CYII=','base64')});
 assert.ok(imagePost.ok);const imageId=(await imagePost.json()).id;
 const mockCalls=[], categoryCalls=[];
 const fakeImageServer=http.createServer(async(req,res)=>{
   const buffers=[];for await(const segment of req)buffers.push(segment);
   const body=JSON.parse(Buffer.concat(buffers));
   if(body.model==='category-fixture'){
     categoryCalls.push(body.messages.find(message=>message.role==='user').content);
     res.setHeader('content-type','application/json');
     res.end(JSON.stringify({choices:[{message:{content:JSON.stringify({name:'development',
       category:'development',description:'Проверка локального сервера.',items:[1],confidence:0.95})}}],
       usage:{prompt_tokens:110,completion_tokens:45}}));
     return;
   }
   mockCalls.push({url:req.url,body});
   res.setHeader('content-type','application/json');
   res.end(JSON.stringify(req.url.endsWith('/messages')?
     {content:[{type:'text',text:'Искусственное изображение Anthropic'}],usage:{input_tokens:22,output_tokens:8}}:
     {choices:[{message:{content:'Искусственное изображение OpenAI'}}],usage:{prompt_tokens:18,completion_tokens:6}}));
 });
 fakeImageServer.listen(0,'127.0.0.1');await new Promise(resolve=>fakeImageServer.once('listening',resolve));fakeImageServer.unref();
 const visionRoute='/api/workspace/llm/images/'+imageId;
 const visionConfig={name:'Модель изображений',endpoint:'http://127.0.0.1:'+fakeImageServer.address().port+'/v1',model:'fixture',collections:[chatgpt],sources:['ChatGPT'],types:['file'],tasks:['vision']};
 const visionOpen=(await(await req('/api/workspace/llm/models',{...visionConfig,provider:'openai-compatible'})).json()).id;
 const visionAnth=(await(await req('/api/workspace/llm/models',{...visionConfig,name:'Модель Anthropic',provider:'anthropic'})).json()).id;
 const modelsForImage=await(await req(visionRoute+'/models')).json();
 const visionStamp=id=>modelsForImage.find(model=>model.id===id).reviewStamp;
 check(modelsForImage.length===2 && (await req(visionRoute,{modelId:visionOpen,confirmed:false,reviewStamp:visionStamp(visionOpen)})).status===400 && mockCalls.length===0,
   'изображение отправляется только после явного подтверждения');
 const impossibleBudget=(await(await req('/api/workspace/llm/models',{...visionConfig,provider:'openai-compatible',dayTokens:100,monthTokens:100})).json()).id;
 const low=(await(await req(visionRoute+'/models')).json()).find(model=>model.id===impossibleBudget);
 check((await req(visionRoute,{modelId:impossibleBudget,confirmed:true,reviewStamp:low.reviewStamp})).status===409 && mockCalls.length===0,
   'анализ изображения останавливается на лимите до отправки');
 const anthResponse=await req(visionRoute,{modelId:visionAnth,confirmed:true,reviewStamp:visionStamp(visionAnth)});
 check(anthResponse.ok && (await anthResponse.json()).inputTokens===22 && mockCalls[0].body.messages[0].content[0].source.media_type==='image/png',
   'Anthropic-адаптер отправляет уменьшенный PNG и учитывает расход из ответа');
 await req('/api/chats/'+id+'/access',{allowed:false});
 check((await req(visionRoute,{modelId:visionAnth,confirmed:true,reviewStamp:visionStamp(visionAnth)})).status===404 && mockCalls.length===1,
   'изображение закрытого чата не передаётся по прямому UUID');
 await req('/api/chats/'+id+'/access',{allowed:true});
 await uploadPdf('damaged.pdf',Buffer.from('%PDF-1.4\nmissing fixture data'));
 const range=await req('/api/workspace/pdf/'+pdfId,undefined,undefined,{Range:'bytes=0-31'});
 check(range.status===206&&Buffer.from(await range.arrayBuffer()).equals(pdfBytes.subarray(0,32))&&
     (await req('/api/workspace/pdf/'+pdfId,undefined,agent.token)).status===401,'PDF отдаёт диапазон оригинальных байтов только владельцу');
 check((await req('/api/agent/files/'+fileId,undefined,agent.token)).status===200,'разрешённое вложение доступно агенту по HTTP');
 check((await req('/api/chats/'+id+'/access',{allowed:false},agent.token)).status===401,'ключ модели не открывает ручные операции');
 check((await req('/api/chats/'+id+'/access',{allowed:false},null,{Origin:'https://malicious.example'})).status===403,'чужой сайт не меняет архив через cookie');
 check((await req('/api/collector/collections',undefined,collector.token,{Origin:'chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'})).status===403,'неподключённое расширение не получает CORS-доступ');
 const duplicateRoute='/api/workspace/organization/duplicates/';
 check((await fetch(base+duplicateRoute+'files')).status===401 &&
   (await req(duplicateRoute+'files',undefined,agent.token)).status===401 &&
   (await req(duplicateRoute+'files',undefined,collector.token)).status===401,
   'список дубликатов доступен только в сессии владельца');
 const duplicateTitle='Копия чата для инвентаризации';
 const copyChat=await req('/api/collector/ingest/'+chatgpt,
   {...payload,account:'fixture-duplicates',id:'ui-chat-copy',title:duplicateTitle,events:[]},collector.token);
 assert.ok(copyChat.ok);
 const copyChatId=(await copyChat.json()).id;
 assert.equal((await fetch(base+'/api/workspace/archive',{method:'PUT',headers:{Cookie:cookie,'X-Archive-UI':'1','Content-Type':'application/json'},
   body:JSON.stringify({items:[{entity:'chat',id:copyChatId}],archived:true})})).status,204);
 const copyFile=await fetch(base+'/api/collector/files/'+messageId+'?external=fixture-copy&name=fixture-duplicate.txt&mime=text%2Fplain',
   {method:'POST',headers:{Authorization:'Bearer '+collector.token},body:fileBytes});
 assert.ok(copyFile.ok);
 const exportUpload='/api/collector/source-uploads/'+chatgpt+'/'+crypto.randomUUID();
 const exportQuery='source=ChatGPT&external=archive-duplicate-export';
 const exportChunk=await fetch(base+exportUpload+'?'+exportQuery+'&offset=0',
   {method:'POST',headers:{Authorization:'Bearer '+collector.token},body:fileBytes});
 assert.ok(exportChunk.ok);
 const exportName='fixture-source.txt';
 const completeExport=await req(exportUpload+'/complete?'+exportQuery+'&account=fixture-duplicates&name='+exportName+'&size='+fileBytes.length,{},collector.token);
 assert.ok(completeExport.ok);
 const {id:exportId}=await completeExport.json();
 const browser=await chromium.launch({headless:true,channel:'msedge'});const page=await browser.newPage({viewport:{width:1440,height:1000},colorScheme:'light'});const errors=[];page.on('pageerror',e=>errors.push(e.message));
 await page.goto(url.href);const nav=label=>page.getByRole('navigation',{name:'Разделы архива'}).getByRole('button',{name:label,exact:true});
 await nav('Настройки').click();
 await page.getByRole('combobox',{name:'Язык интерфейса',exact:true}).selectOption('en');
 await page.getByRole('navigation',{name:'Archive sections'}).getByRole('button',{name:'Settings',exact:true}).waitFor();
 await page.getByRole('combobox',{name:'Interface language',exact:true}).waitFor();
 await page.getByRole('combobox',{name:'Archive browser',exact:true}).waitFor();
 check(await page.locator('html').getAttribute('lang')==='en' &&
   (await (await req('/api/language')).json()).language==='en','английский язык сохраняется и переводит навигацию и настройки');
 await page.getByRole('combobox',{name:'Interface language',exact:true}).selectOption('ru');
 await nav('Настройки').waitFor();
 await page.getByRole('button',{name:'О программе',exact:true}).click();
 await page.getByRole('heading',{name:'О программе',exact:true}).waitFor();
 const about=await(await req('/api/workspace/about')).json();
 const releases=fs.mkdtempSync(path.join(artifacts,'installers-'));
 for(const version of ['8.0.0','9.0.0-alpha.2','9.0.0-alpha.12','9.0.0-invalid..label']){
   fs.writeFileSync(path.join(releases,'Alexish-Archive-'+version+'-setup.exe'),'synthetic installer name test');
 }
 const latest=await(await req('/api/workspace/about/check',{directory:releases})).json();
 const empty=fs.mkdtempSync(path.join(artifacts,'empty-installers-'));
 await page.route('**/api/browse-directory',route=>route.fulfill({json:{path:releases}}));
 await page.getByRole('button',{name:'Проверить обновления в папке',exact:true}).click();
 await page.getByText('Найден установщик новой версии 9.0.0-alpha.12.',{exact:true}).waitFor();
 check(about.notes.includes('Alexish Archive') && about.build.startsWith(about.version) &&
   latest.newer && latest.version==='9.0.0-alpha.12' &&
   (await(await req('/api/workspace/about/check',{directory:empty})).json()).version===null &&
   (await req('/api/workspace/about/check',{directory:'relative'})).status===400,
   'информация о сборке, история изменений и проверка папки на новые установщики');
 const fixtureModel={name:'UI scheduler fixture',provider:'openai-compatible',endpoint:'http://127.0.0.1:9/',model:'fixture',collections:[chatgpt],sources:['ChatGPT'],types:['chat'],tasks:['projects']};
 assert.ok((await req('/api/workspace/llm/models',fixtureModel)).ok);
 const categoryTask='classify-chats', categorySource='Category UI fixture';
 const categoryModel=await (await req('/api/workspace/llm/models',{...fixtureModel,name:'Тестовая модель категорий',
   endpoint:visionConfig.endpoint,model:'category-fixture',sources:[categorySource],tasks:[categoryTask]})).json();
 await nav('Настройки').click();
  await page.locator('.settings-categories').getByRole('button',{name:'Текущие задачи',exact:true}).click();
 await page.getByRole('button',{name:'Расписание LLM',exact:true}).click();
 const scheduleDialog=page.getByRole('dialog',{name:'Расписание LLM'});
 await scheduleDialog.locator('select').first().selectOption(visionOpen);
 await scheduleDialog.getByRole('combobox',{name:'Задача'}).selectOption('vision');
 check(await scheduleDialog.getByText('Минимум новых изображений для запуска',{exact:true}).isVisible() &&
   await scheduleDialog.getByText(/уменьшенные копии разрешённых изображений/).isVisible(),
   'расписание изображений показывает область отправки и порог в файлах');
 await scheduleDialog.locator('select').first().selectOption({label:'UI scheduler fixture'});
 await scheduleDialog.getByRole('checkbox').check();
 await scheduleDialog.getByRole('button',{name:'Включить расписание'}).click();
 await page.getByRole('button',{name:'Выключить расписание'}).click();
 await page.getByText('Выключено',{exact:true}).last().waitFor();
 check((await (await req('/api/workspace/llm/schedules')).json()).every(item=>!item.enabled),'владелец включает и выключает отдельное расписание LLM через интерфейс');
 await page.getByRole('button',{name:'Хранилище',exact:true}).click();
 await page.getByRole('button',{name:'Организация архива',exact:true}).click();
 const wizard=page.getByRole('dialog',{name:'Организация архива'});
 await wizard.getByRole('button',{name:'Проверить архив',exact:true}).click();
 const nextWizard=wizard.getByRole('button',{name:'Создать библиотеки',exact:true});
 await nextWizard.waitFor({timeout:8000}).catch(async () => {
   throw Error('Wizard content: '+await wizard.innerText()+'. Browser errors: '+errors.join('; '));
 });
 await nextWizard.click();
 await wizard.getByText('Стандартные библиотеки готовы.',{exact:true}).waitFor();
 await wizard.getByRole('button',{name:'Закрыть',exact:true}).click();
 await page.getByRole('button',{name:'Организация архива',exact:true}).click();
 await wizard.getByText('Стандартные библиотеки готовы.',{exact:true}).waitFor();
 check(await wizard.getByRole('button',{name:'Выбрать модель и оценить объём',exact:true}).count()===4,
   'мастер возвращается к сохранённой проверке и четырём независимым этапам после закрытия');
 const openDuplicates=()=>wizard.getByRole('button',{name:'Показать дубликаты',exact:true}).click();
 await openDuplicates();
 const duplicates=page.getByRole('dialog',{name:'Точные дубликаты',exact:true});
 const fileGroup=duplicates.locator('section').filter({hasText:'fixture-duplicate.txt'});
 await fileGroup.getByRole('button',{name:'fixture-duplicate.txt',exact:true}).waitFor();
 check(await fileGroup.getByRole('button',{name:'fixture.txt',exact:true}).isVisible() &&
   await fileGroup.getByRole('link',{name:exportName,exact:true}).getAttribute('href')==='/api/source-files/'+exportId,
   'мастер показывает оба вложения и ссылку на исходную выгрузку в одной группе');
 await duplicates.getByRole('button',{name:'Чаты',exact:true}).click();
 const duplicateChatRow=duplicates.getByRole('listitem').filter({hasText:duplicateTitle});
 await duplicateChatRow.getByText('В архиве',{exact:false}).waitFor();
 await duplicates.getByRole('button',{name:'Память',exact:true}).click();
 await duplicates.getByText('В этой категории точных дубликатов нет.',{exact:true}).waitFor();
 await duplicates.getByRole('button',{name:'Чаты',exact:true}).click();
 await duplicateChatRow.getByRole('button',{name:duplicateTitle,exact:true}).click();
 await page.locator('.view-archive .chat-preview').getByRole('heading',{name:duplicateTitle,exact:true}).waitFor();
 check(!await wizard.isVisible() && !await duplicates.isVisible(),'дубликат открывается в предпросмотре архивного чата');
 await nav('Настройки').click();
 await page.getByRole('button',{name:'Хранилище',exact:true}).click();
 await page.getByRole('button',{name:'Организация архива',exact:true}).click();
 await openDuplicates();
 await fileGroup.getByRole('button',{name:'fixture-duplicate.txt',exact:true}).click();
 await page.locator('.view-search .workspace-preview').getByRole('heading',{name:'fixture-duplicate.txt',exact:true}).waitFor();
 check(await page.locator('.view-search .workspace-preview a[download="fixture-duplicate.txt"]').isVisible(),
   'дубликат вложения открывает предпросмотр со скачиванием оригинала');
 for (const [id,title] of [['memory-a','Запись для сверки'],['memory-b','Копия записи для сверки']]) {
   const memory=await req('/api/memories',{source:'ChatGPT',account:'fixture-duplicates',id,kind:'memory',
     text:'Искусственная запись для проверки точных дубликатов.',raw:{title}});
   assert.ok(memory.ok);
 }
 await nav('Настройки').click();
 await page.getByRole('button',{name:'Хранилище',exact:true}).click();
 await page.getByRole('button',{name:'Организация архива',exact:true}).click();
 await openDuplicates();
 await duplicates.getByRole('button',{name:'Память',exact:true}).click();
 await duplicates.getByText('Искусственная запись для проверки точных дубликатов.',{exact:true}).waitFor();
 await duplicates.getByRole('button',{name:'Копия записи для сверки',exact:true}).click();
 await page.locator('.view-memory .workspace-preview').getByRole('heading',{name:'Копия записи для сверки',exact:true}).waitFor();
 check(!await wizard.isVisible(),'список памяти обновляется без повторной сверки файлов и открывает выбранную запись');
 const classifyTitle='Код для проверки категории';
 async function newCategoryChat(key,title,content){
   const response=await req('/api/collector/ingest/'+chatgpt,{
     source:categorySource,account:'fixture-classification',id:key,title,
     messages:[{id:'one',role:'user',text:content},{id:'tool',role:'tool',text:'PRIVATE-TECHNICAL-FIXTURE'},
       {id:'two',role:'assistant',text:'Фрагмент ответа про код.'}]},collector.token);
   assert.ok(response.ok);
   return (await response.json()).id;
 }
 const categorizedId=await newCategoryChat('permitted',classifyTitle,'Тестируем запрос к локальному серверу.');
 const deniedId=await newCategoryChat('denied','Чат без разрешения','PRIVATE-CHAT-FIXTURE');
 assert.ok((await req('/api/chats/'+deniedId+'/access',{allowed:false})).ok);
 const classification='/api/workspace/llm/findings/'+categoryTask;
 const categoryRead='/api/workspace/chats/'+categorizedId;
 const setCategoryAsAgent=await fetch(base+categoryRead+'/category',{method:'PUT',headers:{Authorization:'Bearer '+agent.token,
   'Content-Type':'application/json'},body:JSON.stringify({category:'other'})});
 check(setCategoryAsAgent.status===401 && (await req(classification,undefined,agent.token)).status===401,
   'ключ агента не открывает предложения и изменение категории чата');
 await nav('Настройки').click();
 await page.getByRole('button',{name:'Хранилище',exact:true}).click();
 const openWizard=()=>page.getByRole('button',{name:'Организация архива',exact:true}).click();
 await openWizard();
 const classifyCard=wizard.locator('section').filter({has:page.getByRole('heading',{name:'Классификация чатов',exact:true})});
 await classifyCard.getByRole('button',{name:'Выбрать модель и оценить объём',exact:true}).click();
 const classifyDialog=page.getByRole('dialog',{name:'Классификация чатов',exact:true});
 await classifyDialog.getByText(/^Чатов · 1 · до /).waitFor();
 const deniedStart=await req('/api/workspace/organization/jobs',{modelId:categoryModel.id,task:categoryTask,confirmed:false});
 check(deniedStart.status===400 && categoryCalls.length===0 &&
   !await classifyDialog.getByRole('checkbox').isChecked(),'оценка доступна локально, запуск требует явного согласия');
 await classifyDialog.getByRole('checkbox').check();
 await classifyDialog.getByRole('button',{name:'Начать этап',exact:true}).click();
 const completed=async()=>{
   for(let attempt=0;attempt<80;attempt++){
     const current=await(await req('/api/workspace/organization')).json();
     const job=current.jobs.find(item=>item.task===categoryTask);
     if(job?.state==='complete')return;
     if(job?.state==='failed')throw Error('Chat classification failed: '+job.error);
     await new Promise(resolve=>setTimeout(resolve,150));
   }
   throw Error('Chat classification did not complete');
 };
 await completed();
 await wizard.getByRole('button',{name:'Закрыть',exact:true}).click();
 await openWizard();
 await classifyCard.getByText('Готово · 1 / 1 чатов',{exact:true}).waitFor();
 const [proposal]=await (await req(classification)).json();
 const pendingCategory=(await (await req(categoryRead,{})).json()).chat.category;
 check(categoryCalls.length===1 && categoryCalls[0].includes('Тестируем запрос к локальному серверу.') &&
   categoryCalls[0].includes('Фрагмент ответа про код.') &&
   !categoryCalls[0].includes('PRIVATE-') && proposal.category==='development' && pendingCategory===null,
   'имитатор получает фрагменты разрешённого чата, категория остаётся предложением');
 await wizard.getByRole('button',{name:'Закрыть',exact:true}).click();
 const categoryPage=page.locator('.settings-content').getByRole('heading',{name:'Категории чатов',exact:true});
 await page.getByRole('button',{name:'Категории чатов',exact:true}).click();
 await categoryPage.waitFor();
 const categoryEditor=page.getByRole('form',{name:'Категории чатов',exact:true});
 const renamedDevelopment=categoryEditor.getByRole('textbox',{name:'Разработка',exact:true});
 const namesRoute='/api/workspace/preferences/chat.categoryNames';
 const updateNames=(names,token)=>fetch(base+namesRoute,{method:'PUT',headers:{'X-Archive-UI':'1','Content-Type':'application/json',
   ...(token ? {Authorization:'Bearer '+token} : {Cookie:cookie})},body:JSON.stringify(names)});
 const savedNames=()=>page.waitForResponse(response=>response.url().endsWith(namesRoute) && response.request().method()==='PUT');
 const developmentName='Инженерия <и код>';
 check(await renamedDevelopment.getAttribute('placeholder')==='Разработка' &&
   (await updateNames({development:developmentName},agent.token)).status===401 &&
   (await updateNames({uncategorized:'New category'})).status===400 &&
   (await updateNames({development:'x'.repeat(81)})).status===400,
   'настройки ограничены именами существующих категорий и сессией владельца');
 await renamedDevelopment.fill('  '+developmentName+'  ');
 const nameSaved=savedNames();
 await categoryEditor.getByRole('button',{name:'Сохранить',exact:true}).click();
 assert.equal((await nameSaved).status(),204);
 check((await(await req('/api/workspace/preferences')).json())['chat.categoryNames'].development===developmentName,
   'название категории сохраняется без пробелов по краям');
 await page.getByRole('button',{name:'Хранилище',exact:true}).click();
 await openWizard();
 await classifyCard.getByRole('button',{name:'Посмотреть предложения',exact:true}).click();
 await classifyDialog.getByRole('heading',{name:developmentName,exact:true}).waitFor();
 await classifyDialog.getByRole('button',{name:classifyTitle,exact:true}).click();
 const classChat=page.locator('.view-chats .chat-preview');
 await classChat.getByRole('heading',{name:classifyTitle,exact:true}).waitFor();
 await nav('Настройки').click();
 await page.getByRole('button',{name:'Хранилище',exact:true}).click();
 await openWizard();
 await classifyCard.getByRole('button',{name:'Посмотреть предложения',exact:true}).click();
 let confirmationText;
 page.once('dialog',dialog=>{confirmationText=dialog.message();return dialog.accept();});
 const accepted=page.waitForResponse(response=>response.url().endsWith('/api/workspace/llm/findings/'+proposal.id) && response.request().method()==='PUT');
 await classifyDialog.getByRole('button',{name:'Применить',exact:true}).click();
 assert.equal((await accepted).status(),204);
 await classifyDialog.getByRole('button',{name:'Закрыть',exact:true}).click();
 await wizard.getByRole('button',{name:'Закрыть',exact:true}).click();
 await nav('Чаты').click();
 const chatList=page.locator('.view-chats .object-list');
 const categoryFilter=page.locator('.view-chats .workspace-source-filters').getByRole('combobox',{name:'Категория чата'});
 await categoryFilter.selectOption('development');
 await chatList.getByRole('button',{name:new RegExp(classifyTitle)}).click();
 await classChat.locator('.chat-header-meta').getByText(developmentName,{exact:true}).waitFor();
 check(await chatList.getByRole('button',{name:/Проверка интерфейса/}).count()===0 &&
   (await categoryFilter.locator('option[value="development"]').textContent())===developmentName &&
   confirmationText.includes(developmentName),
   'новое название используется в прежнем предложении, в чате и в фильтре');
 await nav('Настройки').click();
 await page.getByRole('button',{name:'Категории чатов',exact:true}).click();
 await renamedDevelopment.fill('Инженерия и системы');
 const updatedName=savedNames();
 await categoryEditor.getByRole('button',{name:'Сохранить',exact:true}).click();
 assert.equal((await updatedName).status(),204);
 await nav('Чаты').click();
 await classChat.locator('.chat-header-meta').getByText('Инженерия и системы',{exact:true}).waitFor();
 check((await categoryFilter.inputValue())==='development' && (await (await req(categoryRead,{})).json()).chat.category==='development',
   'переименование обновляет открытый чат и сохраняет назначение и выбранный фильтр');
 await page.reload();
 await nav('Чаты').click();
 await categoryFilter.selectOption({label:'Инженерия и системы'});
 await chatList.getByRole('button',{name:new RegExp(classifyTitle)}).click();
 await classChat.locator('.chat-header-meta').getByText('Инженерия и системы',{exact:true}).waitFor();
 await nav('Настройки').click();
 await page.getByRole('button',{name:'Категории чатов',exact:true}).click();
 await renamedDevelopment.fill('');
 const resetName=savedNames();
 await categoryEditor.getByRole('button',{name:'Сохранить',exact:true}).click();
 assert.equal((await resetName).status(),204);
 await nav('Чаты').click();
 await classChat.locator('.chat-header-meta').getByText('Разработка',{exact:true}).waitFor();
 check((await categoryFilter.inputValue())==='development' &&
   (await (await req(categoryRead,{})).json()).chat.category==='development',
   'название сохраняется после перезагрузки, а пустое поле возвращает стандартное');
 await classChat.locator('.chat-actions > summary').click();
 await classChat.getByRole('combobox',{name:'Категория чата'}).selectOption('creative');
 await chatList.getByRole('button',{name:new RegExp(classifyTitle)}).waitFor({state:'hidden'});
 await categoryFilter.selectOption('creative');
 await chatList.getByRole('button',{name:new RegExp(classifyTitle)}).waitFor();
 check((await (await req(categoryRead,{})).json()).chat.category==='creative','ручная смена категории сразу обновляет список чатов');
 await categoryFilter.selectOption('');
 await nav('Чаты').click();await page.locator('.view-chats .object-list').getByRole('button',{name:/Проверка интерфейса/}).click();
 const chatPreview=page.locator('.view-chats .chat-preview');await chatPreview.getByRole('heading',{name:'Проверка интерфейса'}).waitFor();
 check(await page.evaluate(()=>!window.stolen&&!document.querySelector('.chat-message img[src="x"]')),'HTML в сообщении отображается как текст');
 await chatPreview.getByRole('button',{name:/^vision\.png/}).click();
 await page.getByRole('button',{name:'Анализ изображения',exact:true}).click();
 const visionDialog=page.getByRole('dialog',{name:'Анализ изображения'});
 await visionDialog.getByRole('combobox').selectOption(visionOpen);
 await visionDialog.getByRole('checkbox').check();
 await visionDialog.getByRole('button',{name:'Отправить изображение'}).click();
 await visionDialog.getByText('Искусственное изображение OpenAI',{exact:true}).waitFor();
 check(mockCalls[1].body.messages[1].content[0].image_url.url.startsWith('data:image/png;base64,'),'просмотрщик отправляет подтверждённый PNG через OpenAI-compatible адаптер');
 await visionDialog.getByRole('button',{name:'Закрыть'}).click();
 await page.getByRole('button',{name:'Вернуться к чату'}).click();
 fakeImageServer.close();
 await page.screenshot({path:path.join(artifacts,'viewer-desktop.png'),fullPage:true});
 await chatPreview.getByRole('button',{name:/^demo\.pdf/}).click();
 const filePreview=page.locator('.view-chats .workspace-preview');
 await filePreview.getByText('Предпросмотр PDF',{exact:true}).click();
 const canvas=filePreview.locator('.pdf-stage canvas');
 await page.waitForFunction(()=>{
     const node=document.querySelector('.pdf-stage canvas'); if(!node||node.width<=300)return false;
     const bytes=node.getContext('2d').getImageData(0,0,node.width,Math.min(180,node.height)).data;
     for(let i=0;i<bytes.length;i+=4) if(bytes[i]<60&&bytes[i+3]===255)return true;
     return false;
 });
 const initialWidth=await canvas.evaluate(node=>node.width);
 await filePreview.getByRole('combobox',{name:'Масштаб PDF'}).selectOption('200');
 await page.waitForFunction(width=>document.querySelector('.pdf-stage canvas').width>width,initialWidth);
 await filePreview.getByRole('searchbox',{name:'Поиск по тексту PDF'}).fill('search marker');
 await filePreview.getByRole('button',{name:'Найти в PDF'}).click();
 await filePreview.getByRole('button',{name:/Страница 2 · Archive search marker/}).click();
 await filePreview.getByRole('img',{name:'Страница 2',exact:true}).waitFor();
 await page.screenshot({path:path.join(artifacts,'pdf-preview.png'),fullPage:true});
 check(await filePreview.getByRole('spinbutton',{name:'Страница',exact:true}).inputValue()==='2','PDF отрисовывает страницы, увеличивается и открывает совпадение поиска');
 await filePreview.getByRole('button',{name:'Вернуться к чату'}).click();
 await chatPreview.getByRole('button',{name:/^damaged\.pdf/}).click();
 await filePreview.getByText('Предпросмотр PDF',{exact:true}).click();
 await filePreview.getByText(/Предпросмотр PDF недоступен/).waitFor();
 await filePreview.getByRole('button',{name:'Вернуться к чату'}).click();
 check(await chatPreview.getByRole('heading',{name:'Проверка интерфейса'}).isVisible(),'повреждённый PDF оставляет рабочим просмотр архива');
 const firstMessage=chatPreview.locator('[data-message-id="'+messageId+'"]');
 await firstMessage.hover();
 await firstMessage.getByRole('button',{name:'Править',exact:true}).click();
 const editor=page.getByRole('dialog');
 await editor.getByRole('textbox').fill('Рабочая версия: серверу нужны документы.');
 await editor.getByRole('button',{name:'Сохранить',exact:true}).click();
 await chatPreview.getByText('Рабочая версия: серверу нужны документы.',{exact:true}).waitFor();
 const edited=await(await req('/api/chats/'+id)).json(),first=edited.messages.find(m=>m.external_id==='m1');check(first.original_text.includes('<img')&&first.version===1,'правка через интерфейс сохраняет оригинал');
 await nav('Поиск').click();const search=page.locator('.view-search');
 await search.getByRole('searchbox',{name:'Поиск',exact:true}).fill('сервер');
 await search.getByRole('button',{name:'Найти',exact:true}).click();
 await search.locator('.object-list').getByRole('button',{name:'Проверка интерфейса',exact:true}).click();
 await search.locator('.chat-preview').getByRole('heading',{name:'Проверка интерфейса'}).waitFor();
 check((await(await req('/api/search?q=сервер')).json()).some(item=>item.chat_id===id),'HTTP-поиск учитывает русские окончания');
 await search.locator('.chat-actions > summary').click();
 await search.getByText('Запретить чат отдельным агентам',{exact:true}).click();
 const denyBox=search.getByRole('checkbox',{name:'HTTP agent',exact:true});
 const denyUrl='/api/workspace/chats/'+id+'/agent-denials/'+agent.id;
 const waitDenial=()=>page.waitForResponse(response=>response.url().endsWith(denyUrl)&&response.request().method()==='PUT');
 const deny=waitDenial(); await denyBox.check(); assert.equal((await deny).status(),204);
 check((await req('/api/agent/files/'+fileId,undefined,agent.token)).status===404,'запрет чата для одного агента закрывает вложение по прямому HTTP');
 const allow=waitDenial(); await denyBox.uncheck(); assert.equal((await allow).status(),204);
 check((await req('/api/agent/files/'+fileId,undefined,agent.token)).status===200,'снятие запрета возвращает доступ в разрешённой коллекции');
 const attachment=search.locator('.chat-preview').getByRole('button',{name:/^fixture\.txt/});
 await attachment.click();
 await search.getByText('Запретить объект отдельным агентам',{exact:true}).click();
 const denyFile=search.getByRole('checkbox',{name:'HTTP agent',exact:true});
 const fileDenialPath='/api/workspace/materials/file/'+fileId+'/agent-denials/'+agent.id;
 const waitFileDenial=()=>page.waitForResponse(response=>response.url().endsWith(fileDenialPath)&&response.request().method()==='PUT');
 const denyResult=waitFileDenial(); await denyFile.check(); assert.equal((await denyResult).status(),204);
 const deniedMessage=await(await req('/api/agent/records/message/'+messageId+'?raw=true',undefined,agent.token)).json();
 check((await req('/api/agent/file-info/'+fileId,undefined,agent.token)).status===404 && deniedMessage.raw_text===null &&
     (await req('/api/workspace/thumbnails/'+fileId,undefined,agent.token)).status===401 &&
     (await req('/api/workspace/office/'+fileId,undefined,agent.token)).status===401,'запрет вложения закрывает данные и обход через производные представления');
 const allowResult=waitFileDenial(); await denyFile.uncheck(); assert.equal((await allowResult).status(),204);
 await search.getByRole('button',{name:'Вернуться к чату'}).click();
 await search.getByRole('checkbox',{name:'Доступ моделям'}).uncheck();
 await page.waitForFunction(()=>{const box=document.querySelector('.view-search .chat-preview .preview-actions input[type=checkbox]');return box&&!box.disabled;});
 check((await req('/api/agent/chats/'+id,undefined,agent.token)).status===404,'переключатель интерфейса закрывает чат модели');
 const blob=path.join(root,'blobs',hash);fs.renameSync(blob,blob+'.fixture-missing');
 try{check((await req('/api/agent/files/'+fileId,undefined,agent.token)).status===404&&(await(await req('/api/status')).json()).state.color!=='red','закрытый файл не выдаётся и не раскрывает состояние хранения');check((await req('/api/files/'+fileId)).status===404&&(await(await req('/api/status')).json()).state.color==='red','потерянное доступное вложение вызывает красное состояние');}finally{fs.renameSync(blob+'.fixture-missing',blob);}
 check((await req('/api/files/'+fileId)).status===200&&(await(await req('/api/status')).json()).state.color!=='red','проверенное восстановление файла снимает ошибку');
 const archiveFile=await fetch(base+'/api/workspace/archive',{method:'PUT',headers:{Cookie:cookie,'X-Archive-UI':'1','Content-Type':'application/json'},
     body:JSON.stringify({items:[{entity:'file',id:fileId}],archived:true})});
 assert.equal(archiveFile.status,204);
 await nav('Архив').click();
 const archivedFiles=page.locator('.view-archive');
 await archivedFiles.locator('.object-list').getByRole('button',{name:'fixture.txt',exact:true}).click();
 await archivedFiles.getByRole('button',{name:'Разовый архивный доступ',exact:true}).click();
 const ticketDialog=page.getByRole('dialog',{name:'Разовый архивный доступ'});
 await ticketDialog.getByRole('combobox',{name:'Подключение'}).selectOption(agent.id);
 const issued=page.waitForResponse(response=>response.url().endsWith('/tickets')&&response.request().method()==='POST');
 await ticketDialog.getByRole('button',{name:'Выдать допуск'}).click();
 const grantResult=await issued; assert.ok(grantResult.ok()); const ticketId=(await grantResult.json()).id;
 await ticketDialog.getByRole('button',{name:'Отозвать',exact:true}).waitFor();
 const revoked=page.waitForResponse(response=>response.url().endsWith('/tickets/'+ticketId)&&response.request().method()==='DELETE');
 await ticketDialog.getByRole('button',{name:'Отозвать',exact:true}).click(); assert.equal((await revoked).status(),204);
 check((await req('/api/agent/archive/'+ticketId+'/read',{},agent.token)).status===404,'диалог выдаёт архивный допуск и отзывает его до использования');
 await page.keyboard.press('Escape');
 const projectResponse=await req('/api/workspace/projects',{name:'Проект проверки доступа',description:'Данные владельца'});
 assert.ok(projectResponse.ok); const project=(await projectResponse.json()).id;
 const libraryResponse=await req('/api/workspace/libraries',{name:'Библиотека проверки доступа',kind:'manual'});
 assert.ok(libraryResponse.ok); const library=(await libraryResponse.json()).id;
 await nav('Настройки').click();
 await page.getByRole('button',{name:'Подключения и доступ',exact:true}).click();
 await page.getByRole('button',{name:'Доступ агентов по локальной сети',exact:true}).click();
 const lanDialog=page.getByRole('dialog',{name:'Доступ агентов по локальной сети'});
 await lanDialog.getByText('Сетевой доступ выключен.',{exact:true}).waitFor();
 const lan=await(await req('/api/agent-lan')).json();
 check(!lan.enabled&&!lan.active&&!lan.certificate&&(await req('/api/agent-lan',undefined,agent.token)).status===401,
     'HTTPS по умолчанию выключен, сетевые настройки принадлежат владельцу');
 await page.keyboard.press('Escape');
 await page.getByRole('button',{name:'Подключения',exact:true}).click();
 const connections=page.locator('#connections-dialog');
 const profile=connections.locator('.admin-entry').filter({hasText:'HTTP agent'});
 await profile.getByText('Доступ к проектам',{exact:true}).click();
 const choice=profile.getByRole('checkbox',{name:'Проект проверки доступа'});
 await choice.check();
 const waitGrant=()=>page.waitForResponse(response=>response.url().endsWith('/api/profiles/'+agent.id+'/projects')&&response.request().method()==='PUT');
 const grant=waitGrant(); await profile.getByRole('button',{name:'Сохранить доступ'}).click(); assert.equal((await grant).status(),204);
 check((await req('/api/agent/projects/'+project,undefined,agent.token)).status===200,'владелец назначает проект профилю через настройки');
 await choice.uncheck();
 const revoke=waitGrant(); await profile.getByRole('button',{name:'Сохранить доступ'}).click(); assert.equal((await revoke).status(),204);
 check((await req('/api/agent/projects/'+project,undefined,agent.token)).status===404,'отзыв в настройках действует для выданного ключа сразу');
 await profile.getByText('Доступ к библиотекам',{exact:true}).click();
 const libraryFields=profile.getByRole('group',{name:'Разрешённые библиотеки'});
 await libraryFields.getByRole('checkbox',{name:'Библиотека проверки доступа'}).check();
 const libraryChange=page.waitForResponse(response=>response.url().endsWith('/api/profiles/'+agent.id+'/libraries')&&response.request().method()==='PUT');
 await libraryFields.getByRole('button',{name:'Сохранить доступ'}).click();
 check((await libraryChange).status()===204&&(await req('/api/agent/libraries/'+library,undefined,agent.token)).status===200,'владелец назначает библиотеку профилю через настройки');
 await page.keyboard.press('Escape');
 await page.setViewportSize({width:390,height:844});check(await page.evaluate(()=>document.documentElement.scrollWidth<=390),'узкий экран без горизонтального переполнения');await page.screenshot({path:path.join(artifacts,'viewer-mobile.png'),fullPage:true});check(errors.length===0,'интерфейс без ошибок JavaScript');await browser.close();
 fs.writeFileSync(path.join(artifacts,'http-ui-result.json'),JSON.stringify({passed:passed.length,checks:passed},null,2));console.log('ALL '+passed.length+' HTTP/UI CHECKS PASSED');
})().catch(e=>{console.error(e);process.exitCode=1;});
