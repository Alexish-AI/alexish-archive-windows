using Alexish.Archive;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class ProviderChecks
{
    private static byte[] Json(object obj)=>JsonSerializer.SerializeToUtf8Bytes(obj);
    private static byte[] Zip(params (string Path,byte[] Bytes)[] entries)
    {
        using var buffer=new MemoryStream();
        using(var archive=new ZipArchive(buffer,ZipArchiveMode.Create,true))
            foreach(var item in entries)
            {
                var file=archive.CreateEntry(item.Path);
                using var output=file.Open();
                output.Write(item.Bytes);
            }
        return buffer.ToArray();
    }
    private static byte[] Deep(string text="Seed",int day=1,bool extended=false,string owner="owner",
        int version=3,bool missing=false,bool ambiguous=false,string? inserted=null)
    {
        string Stamp(int i)=>$"2025-01-{i:00}T10:00:00Z";
        var files=new[]{new{id="att",file_name="test.txt",file_size=3,export_path=missing?null:"chat_sessions/test/test.txt"}};
        var messages=new List<object>{
            new{id=1,role="USER",inserted_at=Stamp(1),updated_at=Stamp(day),fragments=new object[]{
                new{type="REQUEST",content=text},new{type="FILE",files}}},
            new{id=2,parent_id=1,role="ASSISTANT",inserted_at=Stamp(2),fragments=new object[]{
                new{type="THINK",content="Sample reasoning"},new{type="TOOL_SEARCH",queries=new[]{"sample"},results=new[]{new{url="https://example.invalid"}}},
                new{type="TOOL_OPEN",url="https://example.invalid"},new{type="RESPONSE",content="**Answer**"},new{type="FUTURE",extra=true}}}
        };
        if(extended)messages.Add(new{id=3,parent_id=1,role="ASSISTANT",inserted_at=Stamp(3),fragments=new[]{new{type="RESPONSE",content="Sibling"}}});
        if(ambiguous)messages.Add(new{role="USER",fragments=Array.Empty<object>()});
        return Zip(("manifest.json",Json(new{export_format_version=version})),("user.json",Json(new{user_id=owner})),
            ("chat_session_index.json",Json(new[]{new{id="test",message_count=messages.Count}})),
            ("chat_sessions/test.json",Json(new{id="test",title="Test",updated_at=Stamp(day),inserted_at=inserted,messages})),
            ("chat_sessions/test/test.txt","abc"u8.ToArray()));
    }
    private const string Google="Takeout/Мои действия/Приложения Gemini/";
    private const string One="1234567890abcdef",Two="1111111111111111";
    private static string Cell(string id=One,string prompt="Demo",int hour=12,string zone="CET")=>$$"""
        <div class="outer-cell"><div class="header-cell">Приложения Gemini</div>
        <div class="content-cell">Отправлен запрос&nbsp;{{prompt}}<br><a href="Test.md">file</a><br>1 сент. 2025 г., {{hour}}:00:00 {{zone}}<br><p><strong>Result</strong> $x$</p><pre><code>let x = 1;</code></pre><table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table><a href="https://example.invalid/">web</a></div>
        <div class="content-cell"><img src="Test.md"></div>
        <div class="content-cell mdl-typography--caption"><a href="https://gemini.google.com/app/{{id}}">chat</a></div></div>
        """;
    private static byte[] TakeoutHtml(string cells)=>Encoding.UTF8.GetBytes("<html><body>"+cells+"</body></html>");
    private static byte[] Takeout(string cells,string other="exclude")=>Zip(
        (Google+"history.html",Encoding.UTF8.GetBytes("<html><body>"+cells+"</body></html>")),
        (Google+"Test","abc"u8.ToArray()),(Google+"separate.png","xyz"u8.ToArray()),
        ("Takeout/Mail/private.mbox",Encoding.UTF8.GetBytes(other)),("Takeout/Photos/other.png",new byte[]{7}));
    private const string Owner="00000000-0000-0000-0000-000000000001";
    private const string Asset="00000000-0000-0000-0000-000000000002";
    private static (string Path,byte[] Bytes)[] GrokEntries()
    {
        var path="ttl/30d/export_data/"+Owner+"/";
        var time=new Dictionary<string,object>{{"$date",new Dictionary<string,string>{{"$numberLong","1700000000000"}}}};
        var backend=new{conversations=new[]{new{conversation=new{id="test",user_id=Owner,title="Sample"},
            responses=new[]{new{response=new{_id="item",conversation_id="test",create_time=time,sender="HUMAN",message="test",file_attachments=new[]{Asset}}}}}}};
        return [(path+"prod-grok-backend.json",Json(backend)),(path+"prod-mc-asset-server//"+Asset+"/content","abc"u8.ToArray()),
            (path+"prod-mc-auth-mgmt-api.json","{}"u8.ToArray()),(path+"prod-mc-billing.json","{}"u8.ToArray())];
    }
    private static byte[] Grok()=>Zip(GrokEntries());
    private static byte[] GrokAndGemini()=>Zip([..new (string Path,byte[] Bytes)[]{
        (Google+"history.html",TakeoutHtml(Cell())),(Google+"Test","abc"u8.ToArray()),(Google+"separate.png","xyz"u8.ToArray()),
        ("Takeout/Mail/private.mbox","exclude"u8.ToArray()),("Takeout/Photos/other.png",new byte[]{7})},..GrokEntries()]);
    private static byte[] ChatGpt(string id,string title,long createTime)=>
        Json(new[]{new{id,title,create_time=createTime,mapping=new{key=new{message=new{id="m",author=new{role="user"},
            content=new{parts=new[]{"hello"}}}}}}});
    internal static async Task Run(ArchiveStore store,string root,Action<bool,string> check)
    {
        var human=ArchiveStore.Human;
        var folder=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(root)!,"sample-"+Guid.NewGuid().ToString("N"))).FullName;
        var watch=new ExportWatch(store,()=>folder,TimeSpan.Zero);
        var service=new ImportService(store,new Health(),watch);
        async Task<(Guid File,Guid Job)> Stage(string source,byte[] bytes,string label="fixture")=>
            await store.StageImport(source,label,"unspecified.bin","application/octet-stream",new MemoryStream(bytes),default);
        async Task<ImportService.ImportProgress> Import(string source,byte[] bytes,string label="fixture")=>
            await service.Process((await Stage(source,bytes,label)).Job,default)??throw new Exception("Import failed for "+source);
        async Task<JsonElement> Chat(string source,string id,string label="fixture")=>
            (await store.Chat(human,Ids.Stable("chat",source,label,id)))!.Value;
        async Task<string[]> Paths(Guid file)
        {
            using var zip=ZipFile.OpenRead(Path.Combine(store.BlobDirectory,(await store.SourceFile(file))!.Sha256));
            return zip.Entries.Select(e=>e.FullName).ToArray();
        }
        const string ds="DeepSeek",gm="Gemini";
        var initial=Deep();
        var mixed=Takeout(Cell(hour:14)+Cell()+Cell(Two));
        await File.WriteAllBytesAsync(Path.Combine(folder,"unrelated.dat"),initial);
        await File.WriteAllBytesAsync(Path.Combine(folder,"random.payload"),mixed);
        await File.WriteAllBytesAsync(Path.Combine(folder,"same-content.zip"),initial);
        watch.Save(new([new(folder,"fixture")],Enabled:true,Paused:true));
        await watch.Scan(true,default);
        var pending=await store.Imports(true);
        check(pending.Length==2&&pending.Select(j=>j.GetProperty("source").GetString()).Order().SequenceEqual(new[]{ds,gm}),
            "ручная проверка в паузе распознала обе выгрузки без расширений");
        foreach(var job in pending)check(await service.Process(job.GetProperty("id").GetGuid(),default)!=null,
            "задание из папки прошло общую очередь");
        await watch.Scan(true,default);
        check((await store.Imports(true)).Length==0,"новое имя и повторное сканирование не дублируют импорт");
        var deep=await Chat(ds,"test");
        var msgs=deep.GetProperty("messages");
        check(msgs.GetArrayLength()==2&&msgs[0].GetProperty("attachments").GetArrayLength()==1&&
            deep.GetProperty("events").GetArrayLength()==4&&msgs[1].GetProperty("text").GetString()=="**Answer**",
            "DeepSeek сохраняет ответы, рассуждения, инструменты, неизвестные поля и файл раздельно");
        check(deep.GetProperty("created_at").GetDateTimeOffset()==new DateTimeOffset(2025,1,1,10,0,0,TimeSpan.Zero),
            "DeepSeek использует дату первого сообщения, когда отдельной даты чата нет");
        await Import(ds,Deep("Dated",inserted:"2025-01-07T10:00:00Z",owner:"dated-owner"),"dated-owner");
        var datedDeep=await Chat(ds,"test","dated-owner");
        check(datedDeep.GetProperty("created_at").GetDateTimeOffset()==new DateTimeOffset(2025,1,7,10,0,0,TimeSpan.Zero),
            "DeepSeek использует отдельную исходную дату создания чата inserted_at");
        var mid=msgs[0].GetProperty("id").GetGuid();
        var updated=await Import(ds,Deep("Updated",3,true));
        check(updated.Updated==1&&updated.Added==1&&(await Chat(ds,"test")).GetProperty("messages").EnumerateArray()
            .Count(m=>m.GetProperty("parent_id").GetString()=="1")==2,"дополнение и боковая ветка DeepSeek");
        var branch=(await store.WorkspaceBranches(deep.GetProperty("id").GetGuid()))!.Value.GetProperty("nodes");
        check(branch.GetProperty("3").GetProperty("parent").GetString()=="1"&&
            branch.EnumerateObject().Count(p=>p.Value.GetProperty("leaf").GetBoolean())==2&&
            !branch.GetProperty("1").GetProperty("leaf").GetBoolean(),"просмотрщик видит две ветки по связям без события mapping");
        await Import(ds,Deep("Outdated",2));
        async Task<string> Effective()=>(await store.ReadRecord(human,"message",mid))!.Value.GetProperty("text").GetString()!;
        check(await Effective()=="Updated","поздняя доставка старого снимка");
        await store.Edit(mid,new("Local",1));
        var conflict=await Import(ds,Deep("Incoming",4));
        check(conflict.Conflicts==1&&await Effective()=="Local","изменение не затирает редакцию владельца");
        check(await service.Process((await Stage(ds,Deep(owner:"someone"))).Job,default)==null&&
            (await Import(ds,Deep(owner:"someone"),"other")).Added==4,"идентификатор владельца исключает подмену аккаунта");
        check((await Import(ds,Deep("Incoming",4,ambiguous:true))).Uncertain==1,"сообщение без ID требует проверки");
        check((await Import(ds,Deep(owner:"missing",missing:true),"missing")).FilesMissing==1,"ссылка без доступных байтов");
        check(await service.Process((await Stage(ds,Deep(version:8))).Job,default)==null,"неизвестная версия отклонена");
        var one=await Chat(gm,"takeout:"+One);
        var two=await Chat(gm,"takeout:"+Two);
        var turns=one.GetProperty("messages");
        check(one.GetProperty("url").GetString()=="https://gemini.google.com/app/"+One&&
            two.GetProperty("id").GetGuid()!=one.GetProperty("id").GetGuid()&&two.GetProperty("messages").GetArrayLength()==2&&
            turns.GetArrayLength()==4&&turns[0].GetProperty("source_time").GetDateTimeOffset()==new DateTimeOffset(2025,9,1,11,0,0,TimeSpan.Zero),
            "две ссылки и одинаковое время не склеивают разные чаты, CET сохранён");
        check(!(await store.WorkspaceBranches(one.GetProperty("id").GetGuid()))!.Value.GetProperty("nodes").EnumerateObject().Any(),
            "независимые пары Gemini не считаются альтернативными ветками");
        var reply=turns[1].GetProperty("text").GetString()!;
        check(new[]{"**Result**","$x$",new string((char)96,3),"|---|---|","https://example.invalid/"}.All(x=>reply.Contains(x))&&
            turns[0].GetProperty("attachments").GetArrayLength()==1,"разметка ответа и одна копия ссылки с миниатюрой");
        var staged=await Stage(gm,mixed);
        var scope=await Paths(staged.File);
        var repeated=await service.Process(staged.Job,default);
        check(scope.Length==3&&scope.All(n=>n.StartsWith(Google,StringComparison.Ordinal))&&
            repeated is {Repeated:true,Unlinked:1,Added:0},"смешанный ZIP не публикует другие сервисы, повтор пропущен");
        bool rejected=false;
        try{await Stage("ChatGPT",mixed);}catch(InvalidDataException){rejected=true;}
        check(rejected,"ошибочный выбор поставщика не сохраняет весь Takeout");
        var next=Takeout(Cell()+Cell(hour:14)+Cell(hour:16));
        var queued=await Stage(gm,next);
        await store.ImportProgress(queued.Job,"running",new{});
        await store.RecoverImports();
        var recovered=await new ImportService(store,new Health()).Process(queued.Job,default);
        check(recovered is {Added:2,Skipped:5}&&(await Chat(gm,"takeout:"+One)).GetProperty("messages").GetArrayLength()==6,
            "восстановление записывает только новую пару, без потери ранних сообщений");
        var prompt=turns[0].GetProperty("id").GetGuid();
        await store.Edit(prompt,new("Owner",0));
        // The derived Gemini title changes with its first prompt, so the same
        // source revision also raises a chat-title conflict beside the edited
        // message. The message itself must still stay under owner control.
        var conflictsBefore=await store.ImportConflicts();
        var revisionImport=await Import(gm,Takeout(Cell(prompt:"Revision")));
        var revisionConflicts=(await store.ImportConflicts())
            .Where(item=>conflictsBefore.All(previous=>previous.GetProperty("id").GetGuid()!=item.GetProperty("id").GetGuid()))
            .ToArray();
        check(revisionImport.Conflicts==2&&
            revisionConflicts.Count(item=>item.GetProperty("entity").GetString()=="chat")==1&&
            revisionConflicts.Count(item=>item.GetProperty("entity").GetString()=="message")==1&&
            (await store.ReadRecord(human,"message",prompt))!.Value.GetProperty("text").GetString()=="Owner",
            "дата действия не считается датой редакции Gemini");
        check((await Import(gm,Takeout(Cell()+Cell(prompt:"Collision")+Cell(hour:15,zone:"UNKNOWN")))).Uncertain==2,
            "совпадающая секунда и неизвестный пояс требуют проверки");
        check((await Import(gm,mixed,"separate")).Added==8,"другая метка Gemini создаёт независимые записи");
        check(await service.Process((await Stage(gm,Takeout(Cell().Replace("<p>","<script>")))).Job,default)==null,
            "испорченный HTML отклонён");
        var grok=await Stage("Grok",Grok());
        var paths=await Paths(grok.File);
        check(paths.Length==2&&paths.All(n=>n.EndsWith("/content")||n.EndsWith("/prod-grok-backend.json"))&&
            await service.Process(grok.Job,default) is {Chats:1,FilesSaved:1}&&
            (await Chat("Grok","test")).GetProperty("messages")[0].GetProperty("role").GetString()=="user",
            "Grok исключает оплату и авторизацию, разбирает вложенный путь, время и роль");
        check((await Chat("Grok","test")).GetProperty("created_at").GetDateTimeOffset()==
            DateTimeOffset.FromUnixTimeMilliseconds(1700000000000),
            "Grok использует дату первого сообщения, когда отдельной даты чата нет");
        check(await Import("Grok",GrokAndGemini()) is {Chats:1},
            "смешанный Google+xAI импортирует выбранный Grok, а не падает как Gemini");
        var beforeMixed=(await store.Imports()).Select(job=>job.GetProperty("id").GetGuid()).ToHashSet();
        await File.WriteAllBytesAsync(Path.Combine(folder,"mixed-multi.zip"),GrokAndGemini());
        watch.Save(new ImportSettings([new(folder,"fixture")],Enabled:true,Paused:false));
        await watch.Scan(false,default);
        var multi=(await store.Imports(true)).Where(job=>!beforeMixed.Contains(job.GetProperty("id").GetGuid())).ToArray();
        check(multi.Length==2&&multi.Select(job=>job.GetProperty("source").GetString()).Order()
                .SequenceEqual(new[]{"Gemini","Grok"}),
            "автоматическая проверка смешанного ZIP ставит оба найденных поставщика");
        foreach(var job in multi)
            check(await service.Process(job.GetProperty("id").GetGuid(),default)!=null,
                "каждое задание смешанного ZIP импортируется отдельно");
        await Chat("Grok","test");
        var zero=Json(new[]{new{id="null-title",title="demo\0suffix",create_time=1700000000,mapping=new{
            key=new{message=new{id="m",author=new{role="user"},content=new{parts=new[]{@"\u0000"}}}}}}});
        await Import("ChatGPT",zero);
        var gpt=await Chat("ChatGPT","null-title");
        check(gpt.GetProperty("title").GetString()=="demo␀suffix"&&
            gpt.GetProperty("messages")[0].GetProperty("text").GetString()==@"\u0000","нулевой символ отличается от печатной последовательности");
        check(gpt.GetProperty("created_at").GetDateTimeOffset()==DateTimeOffset.FromUnixTimeSeconds(1700000000),
            "ChatGPT сохраняет дату создания чата из источника");
        check(await Import("ChatGPT",Zip(
            ("conversations.json",ChatGpt("gpt-takeout","GPT with Takeout",1700000000)),
            (Google+"history.html",TakeoutHtml(Cell()))),"chatgpt-takeout") is {Chats:1},
            "посторонний Takeout не превращает ChatGPT-выгрузку в Gemini");
        await Chat("ChatGPT","gpt-takeout","chatgpt-takeout");
        check(await Import("ChatGPT",Zip(
            ("conversations.json",ChatGpt("gpt-deepseek","GPT with DeepSeek",1700000000)),
            ("chat_session_index.json",Json(new[]{new{id="ignored",message_count=1}})),
            ("chat_sessions/ignored.json",Json(new{id="ignored",title="Ignored",messages=Array.Empty<object>()}))),
            "chatgpt-deepseek") is {Chats:1},
            "посторонний DeepSeek-маркер не превращает ChatGPT-выгрузку в DeepSeek");
        await Chat("ChatGPT","gpt-deepseek","chatgpt-deepseek");
        check((await Import("Claude",Zip(("conversations.json",Json(new[]{
            new{uuid="empty",name="",created_at="2025-01-01T10:00:00Z",account=new{uuid="user"},chat_messages=Array.Empty<object>()}})),
            ("memories.json",Json(new[]{new{account_uuid="user",conversations_memory="Sample",memory_files=new[]{new{path="demo",content="Sample"}}}})))))
            is {Chats:1,Profiles:2,Uncertain:0},"Claude сохраняет датированный пустой чат и память с путями");
        check((await Chat("Claude","empty")).GetProperty("created_at").GetDateTimeOffset()==
            new DateTimeOffset(2025,1,1,10,0,0,TimeSpan.Zero),"Claude сохраняет дату пустого чата из источника");
        byte[] Snapshot(string body)=>Zip(("conversations.json",Json(new[]{
            new{uuid="older",name="A",account=new{uuid="user"},chat_messages=new[]{
                new{uuid="first",text=body,sender="human",updated_at=100,content=Array.Empty<object>()}}}})),
            ("memories.json",Json(new[]{new{account_uuid="user",conversations_memory="Sample"}})));
        check(await Import("Claude",Snapshot("")) is {Uncertain:0,Profiles:1} &&
            await Import("Claude",Snapshot("filled")) is {Conflicts:0} &&
            (await Chat("Claude","older")).GetProperty("messages")[0].GetProperty("text").GetString()=="filled",
            "сводка без memory_files и заполнение пустого сообщения той же редакции");
        // Simulate records created before the import ledger was introduced.
        var claudeCollection=Ids.Stable("collection","Claude");
        var profile=JsonSerializer.SerializeToElement(new[]{new{uuid="previous-user"}});
        await store.IngestProfile(human,claudeCollection,new("Claude","prior","users.json","profile-settings","old",profile));
        check(await store.DiscoverImportAccount("Claude","previous-user")=="prior"&&
            await store.DiscoverImportAccount("ChatGPT","previous-user")!="prior","псевдоним до схемы 26 найден по ID внутри одного сервиса");
        var previous="memories/previous-user.json:";
        var original=JsonSerializer.SerializeToElement(new{path="demo",content="A",updated_at=10});
        await store.IngestProfile(human,claudeCollection,new("Claude","prior",previous+"memory_files:4","memory","A",original));
        await store.IngestProfile(human,claudeCollection,new("Claude","prior",previous+"conversations_memory","memory","unchanged",
            JsonSerializer.SerializeToElement("unchanged")));
        var cid=Ids.Stable("chat","Claude","prior","legacy");
        var description=JsonSerializer.SerializeToElement(new{filename="sample.pdf",size=5});
        await store.Ingest(human,claudeCollection,new("Claude","prior","legacy","Title",null,null,
            [new("entry","user","test",Attachments:[new("opaque:old","sample.pdf","application/pdf",description)])]));
        var delta=Zip(("conversations.json",Json(new[]{new{uuid="legacy",name="Title",account=new{uuid="previous-user"},
            chat_messages=new[]{new{uuid="entry",sender="human",text="test",attachments=new[]{new{size=5,filename="sample.pdf"}}}}}})),
            ("memories.json",Json(new[]{new{account_uuid="previous-user",conversations_memory="unchanged",
                memory_files=new[]{new{path="demo",content="B",updated_at=20}}}})));
        var result=await Import("Claude",delta,"prior");
        var rid=Ids.Stable("profile","Claude","prior",previous+"memory_files:4");
        check(result.Added==0&&result.Updated==1&&
            (await store.ReadRecord(human,"memory",rid)) is {} memory&&
            memory.GetProperty("text").GetString()=="B"&&memory.GetProperty("name").GetString()=="demo",
            "смена формата памяти сохраняет UUID по аккаунту и пути, порядок элементов не важен");
        var refs=(await store.Chat(human,cid))!.Value.GetProperty("messages")[0].GetProperty("expected_attachments");
        check(refs.GetArrayLength()==1&&refs[0].GetProperty("external_id").GetString()=="opaque:old"&&
            (await Import("Claude",delta,"prior")) is {Repeated:true,FilesMissing:1},
            "перепаковка описания вложения сохраняет исходную ссылку и статус при повторе");
        var mismatch=await Stage("Claude",delta,"new-label");
        check(await service.Process(mismatch.Job,default) is {Uncertain:1,Conflicts:1,Added:0}&&
            await store.Chat(human,Ids.Stable("chat","Claude","new-label","legacy"))==null,
            "другой псевдоним для известного аккаунта требует решения без второго набора чатов");
        await store.IngestProfile(human,claudeCollection,new("Claude","unbound","users.json","profile-settings","other",profile));
        check(await store.DiscoverImportAccount("Claude","previous-user")!="prior"&&
            await Import("Claude",delta,"ambiguous-label") is {Conflicts:1,Added:0},
            "неоднозначный владелец не определяется по имени или совпавшему тексту");
        var codexSession="codex-date-"+Guid.NewGuid().ToString("N");
        var codexLog=Path.Combine(root,"codex-date.jsonl");
        var codexLines=new[]{
            new{type="session_meta",payload=(object)new{id=codexSession},timestamp="2025-02-03T04:05:06Z"},
            new{type="response_item",payload=(object)new{type="message",id="codex-date-message",role="user",
                content=new[]{new{type="input_text",text="Codex date"}}},timestamp="2025-02-03T04:05:06Z"}
        }.Select(x=>JsonSerializer.Serialize(x));
        await File.WriteAllTextAsync(codexLog,string.Join("\n",codexLines)+"\n",new UTF8Encoding(false));
        var codex=new CodexCollector(store,new Settings(),new Health());
        await codex.CollectFile(codexLog);
        check((await Chat("Codex",codexSession,"local")).GetProperty("created_at").GetDateTimeOffset()==
            new DateTimeOffset(2025,2,3,4,5,6,TimeSpan.Zero),
            "Codex сохраняет исходную дату чата из событий");
        var claudeChats=await store.Chats(human,sources:["Claude"]);
        check(claudeChats.Length>0&&claudeChats.All(c=>c.GetProperty("source").GetString()=="Claude")&&
            (await store.Chats(human,sources:["NoSuchSource"])).Length==0,
            "фильтр источника в списке чатов не смешивает источники");
        var claudeMemory=await store.MemorySearch(human,"",sources:["Claude"]);
        check(claudeMemory.Length>0&&claudeMemory.All(m=>m.GetProperty("source").GetString()=="Claude")&&
            claudeMemory.All(m=>m.GetProperty("name").GetString() is {Length:>0}),
            "фильтр источника в памяти и понятное имя записи доступны API");
        var claudeSearch=await store.Search(human,"test","words",sources:["Claude"]);
        var searchChats=await Task.WhenAll(claudeSearch.Select(c=>store.Chat(human,c.GetProperty("chat_id").GetGuid())));
        check(claudeSearch.Length>0&&searchChats.All(c=>c is { } chat&&chat.GetProperty("source").GetString()=="Claude"),
            "фильтр источника в поиске сообщений не смешивает источники");
        var model=new ArchiveModel(Guid.NewGuid(),"Fixture","openai-compatible","http://127.0.0.1:9/","Fixture","",
            [Ids.Stable("collection","Claude")],["Claude"],["memory"],["search"],
            14000,500,100000,1000000,null,null,null,null);
        await store.Toggle(rid,true,profile:true);
        var modelMemory=await store.ModelSearch(model,"B","words",null,default);
        check(modelMemory.Any(e=>e.Entity=="memory"&&e.Name=="demo"),
            "модельное представление памяти возвращает понятное имя");
        var portableSource=new Settings{CodexRoot=@"C:\Fixture\codex",BackupDirectory=@"D:\Fixture\backups",
            BackupIntervalHours=12,BackupRetentionDays=7,Language="en",OpenOnStartup=true,NotifyProblems=false,
            NotifyBackups=false,CollectionPaused=true,SetupComplete=true,ExtensionOrigins=["chrome-extension://fixture"],
            BackupSetId=Guid.NewGuid()};
        var portableDirectory=Directory.CreateDirectory(Path.Combine(root,"portable-settings")).FullName;
        var portableBytes=Backups.PortableSettings(portableSource);
        await File.WriteAllBytesAsync(Path.Combine(portableDirectory,"settings-portable.json"),portableBytes);
        var portableManifest=new BackupManifest(1,DateTimeOffset.UtcNow,
            new("archive.dump",new string('a',64),1),[],null,portableSource.BackupSetId,false,
            new("settings-portable.json",Convert.ToHexStringLower(SHA256.HashData(portableBytes)),portableBytes.LongLength));
        var restoredSettings=new Settings();
        var restoredSettingsRoot=Directory.CreateDirectory(Path.Combine(root,"restored-settings")).FullName;
        await Backups.ApplyPortableSettings(restoredSettings,portableDirectory,portableManifest,restoredSettingsRoot);
        var loadedSettings=Settings.Load(restoredSettingsRoot);
        check(loadedSettings.CodexRoot==portableSource.CodexRoot&&loadedSettings.BackupDirectory==portableSource.BackupDirectory&&
            loadedSettings.BackupIntervalHours==12&&loadedSettings.BackupRetentionDays==7&&loadedSettings.Language=="en"&&
            loadedSettings.OpenOnStartup&&!loadedSettings.NotifyProblems&&!loadedSettings.NotifyBackups&&
            loadedSettings.CollectionPaused&&loadedSettings.SetupComplete&&loadedSettings.BackupSetId==portableSource.BackupSetId&&
            loadedSettings.ExtensionOrigins.SequenceEqual(portableSource.ExtensionOrigins),
            "переносимые настройки резервной копии восстанавливаются вместе с архивом");
        var healthEvents=new List<(string Key,string Severity,string Text)>();
        var healthProbe=new Health();
        healthProbe.OnIssue=(key,severity,text)=>healthEvents.Add((key,severity,text));
        healthProbe.Set("backup","yellow","Проверочное событие");
        healthProbe.Set("backup","yellow","Проверочное событие");
        healthProbe.Clear("backup");
        check(healthEvents.Count==2&&healthEvents[0].Severity=="yellow"&&healthEvents[1].Severity=="resolved",
            "изменения состояния доступны постоянному журналу");
        await store.AppendJournal("backup","red","Проверочное событие");
        var healthJournal=await store.Journal("health");
        var importJournal=await store.Journal("imports");
        check(healthJournal.Any(e=>e.GetProperty("severity").GetString()=="red"&&
                e.GetProperty("title").GetString()=="Проверочное событие")&&
            importJournal.Length>0&&importJournal.All(e=>e.GetProperty("kind").GetString()=="import"),
            "единый журнал объединяет импорт, конфликты, аудит и состояние");
        watch.Save(new([],false));
    }
}
