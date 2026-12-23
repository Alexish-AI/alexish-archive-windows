using Alexish.Archive;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using Npgsql;

internal static class ImportChecks
{
    private static byte[] Json(object obj)=>JsonSerializer.SerializeToUtf8Bytes(obj);
    private static object Message(string id,string text,int time,string? parent=null) =>
        new {parent,message=new{id,author=new{role="user"},content=new{parts=new[]{text}},update_time=time}};
    private static object Sample(string id,string text="Alpha",int at=10) =>
        new {id,title="Fixture "+id,mapping=new{node=Message("m",text,at)}};
    private static byte[] Zip(params (string Name,byte[] Bytes)[] files)
    {
        using var buffer=new MemoryStream();
        using(var archive=new ZipArchive(buffer,ZipArchiveMode.Create,true))
            foreach(var file in files)
            {
                var entry=archive.CreateEntry(file.Name);
                using var output=entry.Open();
                output.Write(file.Bytes);
            }
        return buffer.ToArray();
    }
    private static Guid Chat(string id,string account="import-tests",string source="ChatGPT")=>Ids.Stable("chat",source,account,id);
    private static Guid Mid(string id)=>Ids.Stable("message",Chat(id).ToString(),"m");
    internal static async Task Run(ArchiveStore store,string root,Action<bool,string> check)
    {
        var human=ArchiveStore.Human;
        var home=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(root)!,"folders-"+Guid.NewGuid().ToString("N"))).FullName;
        string Folder(string name)=>Directory.CreateDirectory(Path.Combine(home,name)).FullName;
        var inbox=Folder("moved-downloads");var inbox2=Folder("secondary");var target=Folder("managed");
        var watch=new ExportWatch(store,()=>inbox,TimeSpan.Zero);
        var service=new ImportService(store,new Health(),watch);
        async Task<Guid> Queue(byte[] bytes,string account="import-tests",string source="ChatGPT")
        {
            var file=await store.PutSourceFile(source,account,"renamed.bin","application/octet-stream",new MemoryStream(bytes));
            return await store.QueueImport(file,source,account);
        }
        async Task<JsonElement> Job(Guid id)=>(await store.Imports()).Single(j=>j.GetProperty("id").GetGuid()==id);
        async Task<ImportService.ImportProgress> Import(byte[] bytes,string account="import-tests",string source="ChatGPT")
        {
            var job=await Queue(bytes,account,source);
            return await service.Process(job,default)??throw new Exception("Import failed: "+(await Job(job)).GetProperty("error"));
        }
        async Task<T> Value<T>(string sql,params object[] args)
        {
            await using var db=await store.Open(human);return await db.Scalar<T>(sql,args);
        }
        async Task<string> Effective(Guid id,bool profile=false)
        {
            var record=await store.ReadRecord(human,profile?"memory":"message",id);
            return record!.Value.GetProperty("text").GetString()!;
        }
        async Task<Guid> Find(string reason)=>(await store.ImportConflicts()).First(c=>c.GetProperty("reason").GetString()==reason)
            .GetProperty("id").GetGuid();

        var initial=Json(new[]{Sample("same")});
        var first=await Import(initial);var repeat=await Import(initial);
        check(first.Added==2&&repeat.Repeated&&repeat.Skipped==2,"первый импорт и повтор тех же байтов");
        var rewrapped=await Import(Zip(("conversations-000.json",Encoding.UTF8.GetBytes("""
            [ { "mapping": { "node": { "message":{"update_time":10.0, "content":{"parts":["Alpha"]},"author":{"role":"user"},"id":"m"},"parent":null}}, "title":"Fixture same", "id":"same" } ]
            """))));
        check(rewrapped.Skipped==2&&rewrapped.Added+rewrapped.Updated==0,"перепаковка, другой порядок ключей и запись числа");
        var expanded=Json(new[]{new{id="same",title="Fixture same",mapping=new{
            node=Message("m","ChangedNeedle",30),left=Message("a","Left",30,"node"),right=Message("b","Right",30,"node")}}});
        var delta=await Import(expanded);
        check(delta.Updated==1&&delta.Added==2&&await Value<long>("SELECT count(*) FROM archive.messages WHERE chat_id=$1 AND parent_id='m'",Chat("same"))==2,
            "добавлены обе ветки и обновлена одна версия");
        await Import(Json(new[]{Sample("same","Older",20)}));
        check(await Effective(Mid("same"))=="ChangedNeedle"&&await Value<string>("SELECT text FROM archive.messages WHERE id=$1",Mid("same"))=="Alpha"&&
            await Value<long>("SELECT count(*) FROM archive.message_variants WHERE message_id=$1",Mid("same"))==2,
            "поздняя старая выгрузка не откатывает рабочий текст, оригинал и варианты доступны");
        check((await store.Search(human,"ChangedNeedle","words")).Any(x=>x.GetProperty("id").GetGuid()==Mid("same"))&&
            !(await store.Search(human,"Older","literal")).Any(x=>x.GetProperty("id").GetGuid()==Mid("same")),
            "оба режима поиска учитывают активную редакцию");
        byte[] Snapshot(int at,string text)=>Json(new[]{new{id="dated-chat",update_time=at,mapping=new{
            node=new{message=new{id="m",author=new{role="user"},content=new{parts=new[]{text}}}}}}});
        await Import(Snapshot(10,"A"));
        var confirmed=await Import(Snapshot(30,"A"));
        await Import(Snapshot(20,"B"));
        check(confirmed.Skipped==2&&await Effective(Mid("dated-chat"))=="A"&&
            await Value<long>("SELECT count(*) FROM archive.message_edits WHERE message_id=$1",Mid("dated-chat"))==0,
            "подтверждение той же записи более новым чатом исключает откат без лишней редакции");
        await Import(Snapshot(40,"B"));
        await Import(Snapshot(50,"A"));
        check(await Effective(Mid("dated-chat"))=="A"&&
            await Value<long>("SELECT count(*) FROM archive.message_edits WHERE message_id=$1",Mid("dated-chat"))==2,
            "возврат источника к ранее виденному тексту с новой датой чата");
        byte[] DatedChat(string body,int updateTime)=>Json(new[]{new{id="chat-date-source",title="Chat date source",
            create_time=100,update_time=updateTime,mapping=new{node=new{parent=(string?)null,message=new{
                id="m",author=new{role="user"},content=new{parts=new[]{body}},update_time=100}}}}});
        await Import(DatedChat("first",100),"date-source");
        var dateChat=Chat("chat-date-source","date-source");
        await using(var dateDb=await store.Open(human))
        {
            await dateDb.Exec("UPDATE archive.chats SET created_at=to_timestamp(50),source_updated_at=to_timestamp(500) WHERE id=$1",dateChat);
            await dateDb.Commit();
        }
        await Import(DatedChat("second",200),"date-source");
        var expectedDate=DateTimeOffset.FromUnixTimeSeconds(100).UtcDateTime;
        var expectedUpdated=DateTimeOffset.FromUnixTimeSeconds(200).UtcDateTime;
        check(await Value<DateTime>("SELECT created_at FROM archive.chats WHERE id=$1",dateChat)==expectedDate&&
            await Value<DateTime>("SELECT source_updated_at FROM archive.chats WHERE id=$1",dateChat)==expectedUpdated,
            "повторный импорт исправляет старые даты создания и изменения по датам исходного чата");
        await Import(initial,"other");
        var claude=Json(new[]{new{uuid="same",name="Claude",chat_messages=new object[]{
            new{uuid="m",sender="human",text="Claude text"},new{uuid="c",sender="assistant",parent_message_uuid="m",content=new[]{new{type="text",text="MyAnswer"}}}}}});
        await Import(claude,"import-tests","Claude");
        check(await Value<long>("SELECT count(*) FROM archive.chats WHERE id=ANY($1)",(object)new[]{Chat("same"),Chat("same","other"),Chat("same","import-tests","Claude")})==3&&
            (await store.Search(human,"MyAnswer","literal")).Length==1,"равные ID в двух аккаунтах и у двух поставщиков");
        var claudeZip=await Import(Zip(("conversations.json",claude)),"import-tests","Claude");
        check(claudeZip.Skipped==3&&claudeZip.Added==0&&claudeZip.Updated==0,"переупаковка проверенного JSON Claude в ZIP");
        var account1=Zip(("conversations.json",initial),("user.json",Json(new{id="owner-a"})));
        var account2=Zip(("conversations.json",initial),("user.json",Json(new{id="owner-b"})));
        await Import(account1,"bound");
        var mismatch=await Queue(account2,"bound");
        check(await service.Process(mismatch,default)==null&&(await Job(mismatch)).GetProperty("error").GetString()=="account",
            "другой встроенный идентификатор не попадает в связанный аккаунт");
        await store.Edit(Mid("same"),new("Local",1));
        var conflict=await Import(Json(new[]{Sample("same","Alternative",40),Sample("unblocked")}));
        var key=await Find("edit");
        check(conflict.Conflicts==1&&conflict.Added==2&&await Effective(Mid("same"))=="Local",
            "правка владельца имеет приоритет, импорт других чатов продолжается");
        await store.Edit(Mid("same"),new("Newer local",2));
        bool stale=false;
        try{await store.ResolveImport(key,new("accept",2));}catch(InvalidOperationException){stale=true;}
        check(stale&&await Effective(Mid("same"))=="Newer local","устаревшее сравнение отклоняется");
        await store.ResolveImport(key,new("merge",3,"Chosen merge"));
        check(await Effective(Mid("same"))=="Chosen merge","ручное объединение в истории");
        await Import(Json(new[]{Sample("same","Incoming",50)}));
        await store.ResolveImport(await Find("edit"),new("keep",4));
        check(await Effective(Mid("same"))=="Chosen merge","сохранение пользовательского текста");
        await Import(Json(new[]{Sample("same","Accepted",60)}));
        await store.ResolveImport(await Find("edit"),new("accept",5));
        check(await Effective(Mid("same"))=="Accepted","явное принятие версии источника");
        await Import(Json(new[]{Sample("same","Unordered",60)}));
        check((await Find("order"))!=Guid.Empty&&await Effective(Mid("same"))=="Accepted","нет достоверного порядка изменений");
        await Import(Json(new[]{Sample("combine","first\nsecond")}));
        await store.Edit(Mid("combine"),new("local\nsecond",0));
        await Import(Json(new[]{Sample("combine","first\nexternal",20)}));
        check(await Effective(Mid("combine"))=="local\nexternal","разные строки объединяются по общей базе");
        var mem=Ids.Stable("profile","ChatGPT","import-tests","memories.json:items:one");
        object Memory(string id,string text,int rev)=>new{id,text,updated_at=rev};
        byte[] Memories(params object[] entries)=>Zip(("conversations.json",initial),("memories.json",Json(new{items=entries})));
        await Import(Memories(Memory("one","old",1)));
        await store.Edit(mem,new("Owner memory",0),true);
        await store.WorkspaceCategorizeMemory(mem,"knowledge");
        var added=await Import(Memories(Memory("one","old",1),Memory("two","new",2)));
        check(added.Added==1&&await Effective(mem,true)=="Owner memory","новая память добавлена без потери локальной правки");
        await Import(Memories(Memory("one","external",3),Memory("two","updated",3)));
        var mem2=Ids.Stable("profile","ChatGPT","import-tests","memories.json:items:two");
        check(await Effective(mem,true)=="Owner memory"&&await Effective(mem2,true)=="updated"&&
            await Value<string>("SELECT category FROM archive.memory_categories WHERE record_id=$1",mem)=="knowledge",
            "раздельное обновление и конфликт записей памяти, категория сохранена");
        await store.WorkspaceSetArchived(new([new("memory",mem2)],true,true));
        await Import(Memories(Memory("two","resurrect",4)));
        check(await Value<bool>("SELECT archived_at IS NOT NULL FROM archive.profile_records WHERE id=$1",mem2)&&
            await Effective(mem2,true)=="updated"&&await Effective(mem,true)=="Owner memory","удалённая память не восстановлена, пропавшая сохранена");
        var uncertain=await Import(Memories(new{text="No id"},new{text="No id"}));
        check(uncertain.Uncertain>0&&await Find("identity")!=Guid.Empty,"неоднозначная память не привязывается к позиции в массиве");
        await store.Rename(Chat("same"),new("Owner title",0));
        await store.Hide(Chat("same"));
        await Import(Json(new[]{Sample("same","New hidden",100)}));
        check(await store.Chat(human,Chat("same"))==null && await Value<string>("SELECT title FROM archive.chat_edits WHERE chat_id=$1",Chat("same"))=="Owner title"&&
            !await Value<bool>("SELECT model_access FROM archive.chats WHERE id=$1",Chat("same")),"скрытие, запрет и заголовок сохраняются");
        var agent=(await store.CreateProfile(new("Import fixture agent","agent",[Ids.Stable("collection","ChatGPT")],null)));
        var access=(await store.Authenticate(agent.Token))!;
        var denied=false;
        await using(var db=await store.Open(access))
            try{await db.Exec("SELECT * FROM archive.import_conflicts");}catch(PostgresException e)when(e.SqlState=="42501"){denied=true;}
        check(denied&&!(await store.Search(access,"Accepted","words")).Any(x=>x.GetProperty("chat_id").GetGuid()==Chat("same")),
            "агент не читает конфликты и запрещённый чат");
        var asset=Json(new[]{new{id="asset",mapping=new{n=new{message=new{id="m",author=new{role="user"},content=new{
            parts=new[]{new{asset_pointer="file-service://file-qa"}}}}}}}});
        var missing=await Import(asset);
        var again=await Import(asset);
        check(again is {Repeated:true,FilesMissing:1,Added:0,Updated:0},
            "точный повтор завершённого импорта с отсутствующим файлом проверяет исходную ссылку");
        var filled=await Import(Zip(("conversations.json",asset),("file-qa.dat","asset body"u8.ToArray())));
        await Import(Zip(("conversations.json",asset),("file-qa.dat","asset body"u8.ToArray())),"other");
        check(missing.FilesMissing==1&&filled.FilesSaved==1&&await Value<long>("SELECT count(*) FROM archive.attachments WHERE external_id='file-qa'")==2&&
            await Value<long>("SELECT count(DISTINCT sha256) FROM archive.attachments WHERE external_id='file-qa'")==1,
            "дополнение отсутствующего вложения и общие байты разных логических файлов");
        check(await Import(asset) is {Repeated:true,FilesMissing:0,Added:0,Updated:0},
            "доставленный позже файл снимает пропуск при повторе старого пакета");
        var fileId=await Value<Guid>("SELECT id FROM archive.attachments WHERE message_id=$1",Mid("asset"));
        await store.SetMaterialAgentDenial("file",fileId,agent.Id,true);
        await store.WorkspaceSetArchived(new([new("file",fileId)],true,true));
        await Import(Zip(("conversations.json",asset),("file-qa.dat","new binary"u8.ToArray())));
        check(await Value<long>("SELECT count(*) FROM archive.attachments WHERE message_id=$1 AND archived_at IS NOT NULL",Mid("asset"))==2&&
            await Value<long>("SELECT count(*) FROM archive.agent_material_denials d JOIN archive.attachments f ON f.id=d.file_id WHERE f.message_id=$1 AND d.profile_id=$2",Mid("asset"),agent.Id)==2,
            "новые байты не снимают удаление и запрет вложения");
        var project=await store.WorkspaceSaveProject(null,new("Attached project"));
        await store.WorkspaceSetProjectLinks(project,new([new("chat",Chat("combine"))],true));
        await store.WorkspaceSetBookmark(Chat("combine"),Mid("combine"),true);
        await Import(Json(new[]{Sample("combine","first\nnext",30)}));
        check(await Value<bool>("SELECT EXISTS(SELECT FROM archive.message_bookmarks WHERE message_id=$1)",Mid("combine"))&&
            (await store.WorkspaceObjectProjects(new("chat",Chat("combine")))).Length==1,
            "изменение источника сохраняет закладку и назначение проекта");

        // Stop the actual worker after a committed prefix. Recreate it as on a
        // fresh process launch without resetting the running row.
        var large=Json(Enumerable.Range(0,200).Select(i=>Sample("interruption-"+i)));
        var interrupted=await Queue(large);
        using(var quit=new CancellationTokenSource())
        {
            var task=service.Process(interrupted,quit.Token);
            while(!task.IsCompleted&&!await Value<bool>("SELECT EXISTS(SELECT FROM archive.chats WHERE external_id='interruption-0')"))
                await Task.Delay(10);
            quit.Cancel();
            try{await task;}catch(OperationCanceledException){}
        }
        check((await Job(interrupted)).GetProperty("state").GetString()=="running"&&
            await Value<long>("SELECT count(*) FROM archive.chats WHERE external_id LIKE 'interruption-%'") is >0 and <200,
            "остановка в середине обработки оставляет подтверждённую часть");
        await store.RecoverImports();
        var remaining=await new ImportService(store,new Health()).Process(interrupted,default);
        check(remaining is {Skipped:>0,Added:>0}&&remaining.Skipped+remaining.Added==400&&
            await Value<long>("SELECT count(*) FROM archive.chats WHERE external_id LIKE 'interruption-%'")==200,
            "перезапуск завершает прерванный импорт без дублей");
        // Production SQL and indexes must roll back together when provenance
        // cannot be registered. A deliberately absent run exercises the FK.
        var missingRun=new ImportMerge(Guid.NewGuid(),new ImportService.ImportProgress(),default,()=>Task.CompletedTask);
        bool rolledBack=false;
        try
        {
            await store.IngestCore(human,Ids.Stable("collection","ChatGPT"),
                new("ChatGPT","import-tests","db-fault","Interrupted",null,null,[new("m","user","RollbackProbeXYZ")]),
                true,missingRun,null);
        }
        catch(PostgresException e)when(e.SqlState=="23503"){rolledBack=true;}
        check(rolledBack&&await store.Chat(human,Chat("db-fault"))==null,"ошибка PostgreSQL откатывает импортируемую запись");
        var beforeFiles=(await store.SourceFiles()).Length;
        var beforeJobs=(await store.Imports()).Length;
        var failedWrite=false;
        try
        {
            await store.StageImport("Claude","io-fault","partial.json","application/json",new BrokenInput(),default);
        }
        catch(IOException){failedWrite=true;}
        check(failedWrite&&beforeFiles==(await store.SourceFiles()).Length&&beforeJobs==(await store.Imports()).Length&&
            !Directory.EnumerateFiles(store.BlobDirectory,".source-*").Any(),"обрыв потока не публикует незавершённый источник и задание");
        var badBlob=Ids.Hash("needs verification");
        var damagedPath=Path.Combine(store.BlobDirectory,badBlob);
        await File.WriteAllTextAsync(damagedPath,"different");
        var failBody=Zip(("conversations.json",asset),("file-qa.dat","needs verification"u8.ToArray()));
        var failed=await Queue(failBody,"failsafe");
        check(await service.Process(failed,default)==null&&await Value<long>("SELECT count(*) FROM archive.attachments WHERE sha256=$1",badBlob)==0,
            "сбой проверки копии вложения не публикует битую ссылку");
        await File.WriteAllTextAsync(damagedPath,"needs verification");
        check((await service.Process(await store.RetryImport(failed),default))?.FilesSaved==1,
            "повтор после исправления вложения с прежними ID");

        var broken=Zip(("conversations.json",Json(new[]{Sample("crc")})),("doc.dat","crc-test"u8.ToArray()));
        var central=broken.AsSpan().LastIndexOf("PK\x01\x02"u8);
        broken[central+16]^=1;
        var corrupt=await Queue(broken);
        check(await service.Process(corrupt,default)==null&&await store.Chat(human,Chat("crc"))==null,"повреждение CRC постороннего элемента ZIP");
        var noKey=Json(new[]{new{title="No ID",mapping=new{node=Message("m","Unbound",22)}}});
        var uncertainChat=await Import(noKey);
        check(uncertainChat.Uncertain==1&&uncertainChat.Chats==0,"запись без надёжного ключа оставлена на проверку");
        var fallback=Json(new[]{new{id="fallback",mapping=new{treeId=new{message=new{author=new{role="user"},content=new{parts=new[]{"key"}}}}}}});
        await Import(fallback);
        check(await Value<string>("SELECT external_id FROM archive.messages WHERE chat_id=$1",Chat("fallback"))=="treeId","ключ дерева при отсутствии ID сообщения");
        check(ImportTray.Label("ru")=="Проверить загрузки"&&ImportTray.Label("en")=="Check downloads","команда проверки в трее на двух языках");
        var badZip=Zip(("conversations.json",initial),("../outside.bin","bad"u8.ToArray()));
        var bomb=Zip(("conversations.json",initial),("huge",new byte[9<<20]));
        var lateError=Zip(("conversations-000.json",Json(new[]{Sample("invalid-package")})),("conversations-001.json","[{"u8.ToArray()));
        foreach(var bytes in new[]{badZip,bomb,lateError,Json(new[]{new{title="Not an export"}}),
            Json(new object[]{Sample("invalid-package"),new{uuid="x",chat_messages=new[]{new{sender="human",text="bad"}}}}),
            new byte[]{80,75,3,4,0,9}})
        {
            var id=await Queue(bytes);
            check(await service.Process(id,default)==null&&(await Job(id)).GetProperty("state").GetString()=="failed",
                "отказ до обработки небезопасного, смешанного или повреждённого источника");
        }
        check(await store.Chat(human,Chat("invalid-package"))==null,"ошибка последней части не оставляет чатов");
        var nested=Zip(("conversations.json",initial),("custom_instructions.json",Json(new{custom_instructions="Local demo policy"})),
            ("projects/only.json",Json(new{uuid="q",prompt_template="demo",docs=new[]{new{uuid="doc",content="demo document"}}})),
            ("memories.json",Json(new{conversations_memory="Synthetic memory"})));
        var sidecars=await Import(nested,"synthetic-sidecars");
        check(sidecars.Profiles==5&&await Value<long>("SELECT count(*) FROM archive.profile_records WHERE account='synthetic-sidecars'")==5,
            "известные соседние файлы памяти, инструкций и проекта");
        var projectId="g-p-importcheck";
        var projectChat=Json(new[]{new{id="project-chat",title="Project chat",gizmo_id=projectId,
            mapping=new{node=Message("pm","In project",10)}}});
        var projectPackage=Zip(("conversations.json",projectChat),
            ("projects/"+projectId+".json",Json(new{uuid=projectId,name="Imported project",description="Synthetic project",
                prompt_template="Project instructions"})));
        await Import(projectPackage,"project-import");
        var importedProject=await store.WorkspaceProject(Ids.Stable("imported-project","ChatGPT","project-import",projectId));
        var linkedProjects=await store.WorkspaceObjectProjects(new("chat",Chat("project-chat","project-import")));
        check(importedProject is {} projectElement&&projectElement.GetProperty("name").GetString()=="Imported project"&&
            linkedProjects.Any(name=>name.GetString()=="Imported project"),
            "беседа связывается с импортированным проектом");
        var attachmentChat=Json(new[]{new{id="docs-attachment",title="Docs",
            mapping=new{node=new{
                message=new{id="dm",author=new{role="user"},content=new{parts=new[]{"see files"}},update_time=10,create_time=10,
                    attachments=new object[]{new{file_name="note.json",file_id="note"},
                        new{file_name="page.html",file_id="page"}}},
                parent=(string?)null}}}});
        var docsImport=await Import(Zip(("conversations.json",attachmentChat),
            ("note.json","{\"a\":1}"u8.ToArray()),("page.html","<h1>Hi</h1>"u8.ToArray())),"docs-attach");
        var docsChat=await store.Chat(human,Chat("docs-attachment","docs-attach"));
        check(docsImport.FilesSaved==2&&docsChat is {} savedChat&&
            savedChat.GetProperty("messages")[0].GetProperty("attachments").GetArrayLength()==2,
            "вложения JSON и HTML связываются с сообщением");
        var profileOnly=Zip(
            ("memories.json",Json(new{account_uuid="profile-only-account",conversations_memory="Profile-only memory"})),
            ("projects/profile-project.json",Json(new{uuid="profile-project",name="Profile only project",
                prompt_template="Use only exported data",creator=new{uuid="profile-only-account"}})));
        using(var profileInput=new MemoryStream(profileOnly))
        {
            check(ExportPackage.HasImportData(profileInput),"ZIP только с памятью и проектом распознан");
            using var parsed=new ExportPackage(profileInput);
            await parsed.Inspect(null,default);
            check(parsed.Source=="Claude"&&parsed.Count==0&&parsed.Profiles.Count==2,
                "ZIP только с памятью и проектом определён как Claude");
        }
        var (_,profileJob)=await store.StageImport("Claude","profile-only-account","profiles.zip","application/zip",
            new MemoryStream(profileOnly),default);
        var profileProgress=await service.Process(profileJob,default);
        check(profileProgress?.Profiles>0&&await Value<long>(
            "SELECT count(*) FROM archive.projects WHERE name='Profile only project'")==1,
            "ZIP только с памятью и проектом импортируется");
        var legacyAccount="00000000-0000-0000-0000-000000000003";
        var oldMemoryTime=new DateTimeOffset(2025,3,1,2,3,4,TimeSpan.Zero);
        var newMemoryTime=oldMemoryTime.AddMonths(1);
        var oldMemoryObject=new{
            account_uuid=legacyAccount,conversations_memory="Old summary",
            memory_files=new[]{new{path="legacy/note.md",content="Old memory content",updated_at=oldMemoryTime.ToString("O")}}};
        var oldMemoryZip=Zip(("memories.json",Json(new[]{oldMemoryObject})));
        var (_,oldMemoryJob)=await store.StageImport("Claude",legacyAccount,"legacy-memory.zip","application/zip",
            new MemoryStream(oldMemoryZip),default);
        check(await service.Process(oldMemoryJob,default)!=null,"старая раскладка памяти Claude импортируется");
        var newMemoryObject=new{
            account_uuid=legacyAccount,conversations_memory="New summary",
            memory_files=new[]{new{path="legacy/note.md",content="New memory content",updated_at=newMemoryTime.ToString("O")}}};
        var newMemoryZip=Zip(("memories/"+legacyAccount+".json",Json(newMemoryObject)));
        var (_,newMemoryJob)=await store.StageImport("Claude",legacyAccount,"current-memory.zip","application/zip",
            new MemoryStream(newMemoryZip),default);
        check(await service.Process(newMemoryJob,default)!=null,"новая раскладка памяти Claude импортируется после старой");
        check(await Value<long>("SELECT count(*) FROM archive.profile_records WHERE account=$1 AND kind='memory' AND raw->>'path'='legacy/note.md'",legacyAccount)==1&&
            await Value<string>("SELECT coalesce((SELECT text FROM archive.profile_edits e WHERE e.record_id=r.id ORDER BY version DESC LIMIT 1),r.text) FROM archive.profile_records r WHERE account=$1 AND raw->>'path'='legacy/note.md'",legacyAccount)=="New memory content"&&
            await Value<DateTime>("SELECT source_time FROM archive.profile_records WHERE account=$1 AND raw->>'path'='legacy/note.md'",legacyAccount)==newMemoryTime.UtcDateTime&&
            await Value<long>("SELECT count(*) FROM archive.profile_records WHERE account=$1 AND kind='memory' AND external_id LIKE '%:summary'",legacyAccount)==1&&
            await Value<string>("SELECT coalesce((SELECT text FROM archive.profile_edits e WHERE e.record_id=r.id ORDER BY version DESC LIMIT 1),r.text) FROM archive.profile_records r WHERE account=$1 AND kind='memory' AND external_id LIKE '%:summary'",legacyAccount)=="New summary"&&
            await Value<DateTime>("SELECT source_time FROM archive.profile_records WHERE account=$1 AND kind='memory' AND external_id LIKE '%:summary'",legacyAccount)==newMemoryTime.UtcDateTime&&
            await Value<long>("SELECT count(*) FROM archive.import_conflicts c JOIN archive.import_runs i ON i.id=c.run_id WHERE i.account=$1 AND c.resolution IS NULL AND c.entity='profile'",legacyAccount)==0,
            "смена раскладки памяти сопоставляется по пути, обновляет сводку и не создаёт дубли или конфликт");
        var memoryTime=new DateTimeOffset(2025,4,5,6,7,8,TimeSpan.Zero);
        var projectTime=memoryTime.AddDays(2);
        var layoutAccount="00000000-0000-0000-0000-000000000002";
        var layoutProject="layout-project";
        var currentLayout=Zip(
            ("memories/"+layoutAccount+".json",Json(new{
                account_uuid=layoutAccount,conversations_memory="Layout summary",
                memory_files=new[]{new{path="notes/preferences.md",content="Detailed source memory",updated_at=memoryTime.ToString("O")}},
                project_memories=new Dictionary<string,string>{{layoutProject,"Linked project memory"}}})),
            ("projects/"+layoutProject+".json",Json(new{
                uuid=layoutProject,name="Layout project",description="Source project",prompt_template="Layout instructions",
                created_at=projectTime.ToString("O"),updated_at=projectTime.AddHours(1).ToString("O"),creator=new{uuid=layoutAccount},
                docs=new[]{new{uuid="layout-doc",filename="layout-guide.md",content="Layout document",created_at=projectTime.ToString("O")}}})));
        var (_,layoutJob)=await store.StageImport("Claude",layoutAccount,"layout-memory.zip","application/zip",
            new MemoryStream(currentLayout),default);
        var layoutProgress=await service.Process(layoutJob,default)??throw new Exception("Current Claude profile layout failed: "+(await Job(layoutJob)).GetProperty("error").GetString());
        var layoutProjectId=Ids.Stable("imported-project","Claude",layoutAccount,layoutProject);
        check(layoutProgress.Profiles>=5&&await Value<long>(
                "SELECT count(*) FROM archive.profile_records WHERE account=$1 AND raw->>'path'='notes/preferences.md'",layoutAccount)==1&&
            await Value<DateTime>("SELECT source_time FROM archive.profile_records WHERE account=$1 AND raw->>'path'='notes/preferences.md'",layoutAccount)==memoryTime.UtcDateTime,
            "новая раскладка памяти Claude сохраняет файлы памяти и исходную дату");
        check(await Value<long>("""
                SELECT count(*) FROM archive.project_links l JOIN archive.profile_records r ON r.id=l.memory_id
                WHERE l.project_id=$1 AND r.text='Linked project memory' AND r.source_time=$2
                """,layoutProjectId,memoryTime.UtcDateTime)==1,
            "память проекта связывается с проектом из отдельной выгрузки");
        check(await Value<DateTime>("SELECT source_created_at FROM archive.projects WHERE id=$1",layoutProjectId)==projectTime.UtcDateTime&&
            await Value<DateTime>("SELECT source_updated_at FROM archive.projects WHERE id=$1",layoutProjectId)==projectTime.AddHours(1).UtcDateTime,
            "проект сохраняет исходные даты создания и изменения в отдельных source-полях");
        var layoutItems=await store.WorkspaceItems(new WorkspaceQuery(Section:"memory",Limit:100),CancellationToken.None);
        check(layoutItems.GetProperty("items").EnumerateArray().Any(item=>
                item.GetProperty("name").GetString()=="notes/preferences.md")&&
            layoutItems.GetProperty("items").EnumerateArray().Any(item=>
                item.GetProperty("name").GetString()=="Claude · Память проекта"),
            "память имеет понятные исходные и проектные имена");
        check(await Value<long>("""
                SELECT count(*) FROM archive.attachments a JOIN archive.messages m ON m.id=a.message_id
                WHERE a.external_id IN ('note','page') AND a.source_time IS NULL AND
                    a.linked_message_time IS NOT NULL AND a.linked_message_time=m.source_time
                """)==2,
            "вложения хранят дату связанного сообщения отдельно, собственная исходная дата не подменяется");
        check(await Value<long>("SELECT count(*) FROM archive.chats WHERE source='ChatGPT' AND account='docs-attach' AND source_updated_at IS NULL AND source_created_at IS NULL")==1,
            "беседа не получает собственную дату изменения из даты сообщения");
        byte[] Instructions(params object[] entries)=>Zip(("conversations.json",initial),
            ("custom_instructions.json",Json(new{entries})));
        var keyed=new{id="stable",instruction="One"};
        var unkeyed=new{instruction="Two"};
        var uncertainInstructions=await Import(Instructions(keyed,unkeyed),"instruction-test");
        await Import(Instructions(unkeyed,keyed),"instruction-test");
        check(uncertainInstructions.Uncertain==1&&await Value<long>("SELECT count(*) FROM archive.profile_records WHERE account='instruction-test' AND kind='instructions'")==1,
            "вложенные инструкции без ID не сопоставляются по позиции в списке");
        var namedInstruction=await store.WorkspaceItems(new WorkspaceQuery(Section:"memory",Types:["instruction"],
            Text:"One",Limit:10),CancellationToken.None);
        check(namedInstruction.GetProperty("items").EnumerateArray().Any(item=>
            item.GetProperty("name").GetString()=="ChatGPT · instruction"),
            "скалярная инструкция получает имя из поля, а не из текста");
        var hostile=Zip(("conversations.json",initial),("linked","symlink"u8.ToArray()));
        var last=hostile.AsSpan().LastIndexOf("PK\x01\x02"u8);
        hostile[last+41]=0xa1;
        var link=await Queue(hostile);
        check(await service.Process(link,default)==null,"элемент ZIP с атрибутом символической ссылки отклонён");
        var deep=Encoding.UTF8.GetBytes("["+new string('[',80)+new string(']',80)+"]");
        check(await service.Process(await Queue(deep),default)==null,"ограничение глубины JSON");
        var anonymous=Folder("unknown-account");
        var ambiguousPath=Path.Combine(anonymous,"mixed.json");
        await File.WriteAllBytesAsync(ambiguousPath,initial);
        watch.Save(new([new(anonymous)],true));
        await watch.Scan(false,default);
        check((await store.Imports(true)).Length==0&&File.Exists(ambiguousPath),
            "без привязки аккаунта сканирование не объединяет чаты");
        watch.Save(new([new(anonymous,"locked")],true));
        await using(var busy=File.Open(ambiguousPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            await watch.Scan(false,default);
        check((await store.Imports(true)).Length==0,"заблокированная запись отложена");
        watch.Save(new([],false));
        var paused=await Queue(Json(new[]{Sample("cancel")}));
        await service.Cancel(paused);
        check(await service.Process(paused,default)==null&&await store.Chat(human,Chat("cancel"))==null,"отмена в очереди");
        var retry=await store.RetryImport(paused);
        await store.ImportProgress(retry,"running",new {});
        var restarted=new ImportService(store,new Health(),watch);
        check((await restarted.Process(retry,default))!.Added==2,"повтор и восстановление незакрытой операции");
        var orphan=Ids.Hash("uncommitted");
        await File.WriteAllTextAsync(Path.Combine(store.BlobDirectory,orphan),"uncommitted");
        await File.WriteAllTextAsync(Path.Combine(store.BlobDirectory,".publishing-"+orphan),"1");
        await File.WriteAllTextAsync(Path.Combine(store.BlobDirectory,".publishing-"+Ids.Hash("asset body")),"1");
        await store.RecoverImports();
        check(!File.Exists(Path.Combine(store.BlobDirectory,orphan))&&File.Exists(Path.Combine(store.BlobDirectory,Ids.Hash("asset body"))),
            "после сбоя удалён только незарегистрированный файл с маркером");
        var renamed=Path.Combine(inbox,"renamed.payload");var second=Path.Combine(inbox2,"other.json");
        await File.WriteAllBytesAsync(renamed,initial);await File.WriteAllBytesAsync(second,claude);
        await File.WriteAllBytesAsync(Path.Combine(inbox,"busy.crdownload"),Json(new[]{Sample("unfinished")}));
        await File.WriteAllBytesAsync(Path.Combine(inbox,"foreign.zip"),badZip);
        await File.WriteAllTextAsync(Path.Combine(inbox,"unknown.json"),"[1,2]");
        var config=new ImportSettings([new(inbox,"watch1"),new(inbox2,"watch2")],Enabled:true);
        check(!watch.SettingsSnapshot.Enabled&&JsonSerializer.SerializeToElement(watch.State()).GetProperty("suggested").GetString()==inbox,
            "согласие по умолчанию выключено, подставлена перенесённая системная папка");
        watch.Save(config with{Paused=true});
        await watch.Scan(false,default);
        check((await store.Imports(true)).Length==0,"пауза не начинает сканирование");
        watch.Save(config);
        await Task.WhenAll(watch.Scan(false,default),watch.Scan(false,default));
        async Task Drain(int expected)
        {
            var jobs=await store.Imports(true);
            check(jobs.Length==expected,"ровно "+expected+" ожидаемых файлов");
            foreach(var job in jobs) await restarted.Process(job.GetProperty("id").GetGuid(),default);
        }
        await Drain(2);
        check(File.Exists(renamed)&&File.Exists(second)&&await store.Chat(human,Chat("same","watch1"))!=null&&
            await store.Chat(human,Chat("same","watch2","Claude"))!=null&&await store.Chat(human,Chat("unfinished","watch1"))==null,
            "две папки, распознавание без расширения, временные и чужие пропущены");
        watch.Save(config with {Folders=[new(inbox,"watch1")],Action="copy",Destination=target});
        await watch.Scan(true,default);await Drain(1);
        var saved=Path.Combine(target,Convert.ToHexStringLower(SHA256.HashData(initial))+".json");
        check(File.Exists(renamed)&&File.ReadAllBytes(saved).SequenceEqual(initial),"подтверждена дополнительная копия");
        watch.Save(watch.SettingsSnapshot with{Action="move"});
        await watch.Scan(true,default);await Drain(1);
        check(!File.Exists(renamed)&&File.ReadAllBytes(saved).SequenceEqual(initial)&&File.Exists(Path.Combine(inbox,"foreign.zip")),
            "перемещение после сверки, посторонняя выгрузка осталась");
        await File.WriteAllBytesAsync(renamed,asset);
        await watch.Scan(true,default);await Drain(1);
        check(File.Exists(renamed),"при неполном импорте файл не перемещён");
        var moved=Json(new[]{Sample("replacement")});
        await File.WriteAllBytesAsync(renamed,moved);
        await watch.Scan(true,default);
        await File.WriteAllBytesAsync(renamed,initial);
        await Drain(1);
        check(File.ReadAllBytes(renamed).SequenceEqual(initial),"изменившийся файл не удалён");
        var collision=Json(new[]{Sample("collision")});
        var collisionTarget=Path.Combine(target,Convert.ToHexStringLower(SHA256.HashData(collision))+".json");
        await File.WriteAllTextAsync(collisionTarget,"occupied");
        await File.WriteAllBytesAsync(renamed,collision);
        await watch.Scan(true,default);await Drain(1);
        check(File.Exists(renamed)&&File.ReadAllText(collisionTarget)=="occupied","занятое имя не перезаписывается");
        watch.Save(new([],Enabled:false));
        check(!new ExportWatch(store,()=>inbox,TimeSpan.Zero).SettingsSnapshot.Enabled,"наблюдение отключается и настройка сохраняется");

        var manual=Folder("manual");
        var manualBytes=Json(new[]{Sample("manual-request")});
        await File.WriteAllBytesAsync(Path.Combine(manual,"manual.json"),manualBytes);
        watch.Save(new ImportSettings([new(manual,"watch-manual")],Enabled:true,Paused:true,Action:"copy",Destination:target));
        watch.Request();
        // A later change of the automatic settings must not replace the
        // folder, action and destination captured for this one-time check.
        watch.Save(new ImportSettings([new(manual,"watch-manual")],Enabled:false,Paused:false,Action:"leave"));
        using(var stop=new CancellationTokenSource())
        {
            var watcherTask=watch.Run(stop.Token);
            var importTask=service.Run(stop.Token);
            try
            {
                var deadline=Stopwatch.StartNew();
                while(deadline.Elapsed<TimeSpan.FromSeconds(20))
                {
                    var candidate=(await store.Imports()).LastOrDefault(r=>r.GetProperty("name").GetString()=="manual.json");
                    if(candidate.ValueKind==JsonValueKind.Object&&
                        candidate.GetProperty("state").GetString() is "done" or "partial" or "failed" or "cancelled")break;
                    await Task.Delay(50);
                }
                var manualRun=(await store.Imports()).Last(r=>r.GetProperty("name").GetString()=="manual.json");
                check(!manualRun.GetProperty("automatic").GetBoolean()&&
                    manualRun.GetProperty("state").GetString()=="done"&&
                    await store.Chat(human,Chat("manual-request","watch-manual"))!=null,
                    "ручная проверка не считается автоматической и проходит при паузе: "+
                    manualRun.GetProperty("state").GetString()+" / "+
                    (manualRun.TryGetProperty("error",out var manualError)?manualError.ToString():"без ошибки"));
                var manualCopy=Path.Combine(target,Convert.ToHexStringLower(SHA256.HashData(manualBytes))+".json");
                check(File.Exists(Path.Combine(manual,"manual.json"))&&File.Exists(manualCopy),
                    "ручная проверка использует снимок действия после смены настроек");
            }
            finally
            {
                stop.Cancel();
                await Task.WhenAll(watcherTask,importTask);
            }
        }

        var active=Folder("manual-active");
        var activeBytes=Json(new[]{Sample("manual-active")});
        await File.WriteAllBytesAsync(Path.Combine(active,"manual-active.json"),activeBytes);
        watch.Save(new ImportSettings([new(active,"watch-active")],Enabled:true,Paused:true,Action:"copy",Destination:target));
        await store.MaintenanceGate.WaitAsync();
        using(var scanStop=new CancellationTokenSource())
        {
            var manualScan=watch.Scan(true,scanStop.Token);
            try
            {
                var deadline=Stopwatch.StartNew();
                while(deadline.Elapsed<TimeSpan.FromSeconds(10)&&
                    !JsonSerializer.SerializeToElement(watch.State()).GetProperty("running").GetBoolean())
                    await Task.Delay(25);
                check(JsonSerializer.SerializeToElement(watch.State()).GetProperty("running").GetBoolean(),
                    "ручное сканирование началось до смены настроек");
                watch.Save(new ImportSettings([new(active,"watch-active")],Enabled:false,Paused:false,Action:"leave"));
            }
            finally{store.MaintenanceGate.Release();}
            await manualScan;
        }
        var activeJob=(await store.Imports(true)).Single(j=>j.GetProperty("name").GetString()=="manual-active.json");
        check(!activeJob.GetProperty("automatic").GetBoolean(),"активное ручное сканирование не отменено настройками");
        check(await service.Process(activeJob.GetProperty("id").GetGuid(),default)!=null&&
            File.Exists(Path.Combine(target,Convert.ToHexStringLower(SHA256.HashData(activeBytes))+".json")),
            "прерванная настройками ручная проверка завершает импорт и копирование");

        var (orderAutoFile,orderAuto)=await store.StageImport("ChatGPT","order-auto","order-auto.json","application/json",
            new MemoryStream(Json(new[]{Sample("order-auto")})),default,
            JsonSerializer.Serialize(new ImportMarker(false,false)));
        var (orderManualFile,orderManual)=await store.StageImport("ChatGPT","order-manual","order-manual.json","application/json",
            new MemoryStream(Json(new[]{Sample("order-manual")})),default,
            JsonSerializer.Serialize(new ImportMarker(true,true)));
        var ordered=(await store.Imports(true)).ToList();
        var autoIndex=ordered.FindIndex(j=>j.GetProperty("id").GetGuid()==orderAuto);
        var manualIndex=ordered.FindIndex(j=>j.GetProperty("id").GetGuid()==orderManual);
        check(manualIndex>=0&&(autoIndex<0||manualIndex<autoIndex),
            "ручное задание выбирается раньше автоматического");
        await service.Cancel(orderAuto);await service.Cancel(orderManual);
        await ReadOnlyChecks.Run(store,home,check);
        watch.Save(new([],Enabled:false));
    }

    private sealed class BrokenInput : MemoryStream
    {
        private bool started;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancel=default)
        {
            if(started)throw new IOException("Synthetic I/O failure");
            started=true;
            buffer.Span[0]=91;
            return ValueTask.FromResult(1);
        }
    }

    internal static async Task Load(ArchiveStore store)
    {
        const int count=200, per=100;
        var svc=new ImportService(store,new Health());
        byte[] Package(int stage)=>Json(Enumerable.Range(0,count).Select(i=>new{
            id="load-"+i,title="Batch "+i,
            mapping=Enumerable.Range(0,per+(i==0&&stage==1?1:0)).ToDictionary(j=>"node-"+j,j=>
                Message("message-"+j,(i==0&&j==0&&stage==1?"LatestProbe":"Fixture")+" "+i+" "+j+" "+
                    string.Concat(Enumerable.Repeat("Тест Markdown **alpha** 🦉 0123456789 ",15)),i==0&&j==0&&stage==1?20:10))
        }));
        var first=Package(0);
        foreach(var phase in new[]{"first","repeat","delta","old"})
        {
            var input=phase=="delta"?Package(1):first;
            var timer=Stopwatch.StartNew();
            var file=await store.PutSourceFile("ChatGPT","load","load.json","application/json",new MemoryStream(input));
            var job=await store.QueueImport(file,"ChatGPT","load");
            var run=svc.Process(job,default);
            while(await Task.WhenAny(run,Task.Delay(5000))!=run)
            {
                var state=(await store.Imports()).Single(r=>r.GetProperty("id").GetGuid()==job);
                Console.WriteLine($"{phase} {timer.Elapsed.TotalSeconds:F0}s {state.GetProperty("progress")}");
            }
            var p=await run??throw new Exception("Load failed");
            Console.WriteLine($"{phase} bytes={input.Length}, ms={timer.ElapsedMilliseconds}, added={p.Added}, updated={p.Updated}, skipped={p.Skipped}");
            if(p.Conflicts!=0||phase=="first"&&p.Added!=count*(per+1)||phase=="repeat"&&!p.Repeated||
                phase=="delta"&&(p.Updated!=1||p.Added!=1)||phase=="old"&&p.Added+p.Updated!=0)throw new Exception("Wrong result");
        }
        await using var db=await store.Open(ArchiveStore.Human);
        Console.WriteLine(await db.Scalar<string>("SELECT json_build_array(count(*),sum(octet_length(text)))::text FROM archive.messages"));
        if((await store.Search(ArchiveStore.Human,"LatestProbe","words")).Length!=1)throw new Exception("Index mismatch");
    }
}
