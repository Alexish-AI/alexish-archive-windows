using Alexish.Archive;
using System.Text.Json;
using System.Text;
using Npgsql;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Integration;

if(args.Contains("--hold-settings-lock"))
{
    var at=Array.IndexOf(args,"--hold-settings-lock");
    if(at+3>=args.Length)throw new ArgumentException("Usage: --hold-settings-lock <root> <readyFile> <releaseFile>");
    using var lease=SettingsPersistence.CrossProcess(args[at+1]);
    File.WriteAllText(args[at+2],"locked");
    while(!File.Exists(args[at+3]))Thread.Sleep(20);
    return;
}
if(args.Contains("--operations-checks"))
{
    await OperationChecks.Run();
    return;
}
if(args.Contains("--native-localization-checks"))
{
    NativeLocalizationChecks.Run((value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL NATIVE LOCALIZATION CHECKS PASSED");
    return;
}
if(args.Contains("--update-checks"))
{
    var updateAt=Array.IndexOf(args,"--update-checks");
    var scratch=updateAt+1<args.Length&&!args[updateAt+1].StartsWith("--",StringComparison.Ordinal)?args[updateAt+1]:null;
    await UpdateChecks.Run(scratch,(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL UPDATE CHECKS PASSED");
    return;
}
if(args.Contains("--locale-checks"))
{
    var localeAt=Array.IndexOf(args,"--locale-checks");
    var scratch=localeAt+1<args.Length&&!args[localeAt+1].StartsWith("--",StringComparison.Ordinal)?args[localeAt+1]:null;
    await LocaleIntegrationChecks.Run(scratch,(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL LOCALE INTEGRATION CHECKS PASSED");
    return;
}
if(args.Contains("--settings-usability-checks"))
{
    UsabilityChecks.Run((value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL SETTINGS USABILITY CHECKS PASSED");
    return;
}
if(args.Contains("--wizard-transaction-checks"))
{
    var transactionAt=Array.IndexOf(args,"--wizard-transaction-checks");
    if(transactionAt+2>=args.Length)throw new ArgumentException("Usage: --wizard-transaction-checks <freshRoot> <pgBin>");
    await WizardTransactionChecks.Run(args[transactionAt+1],args[transactionAt+2],(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL WIZARD TRANSACTION CHECKS PASSED");
    return;
}
if(args.Contains("--deployment-update-checks"))
{
    var deploymentAt=Array.IndexOf(args,"--deployment-update-checks");
    if(deploymentAt+2>=args.Length)throw new ArgumentException("Usage: --deployment-update-checks <freshRoot> <pgBin>");
    await DeploymentUpdateChecks.Run(args[deploymentAt+1],args[deploymentAt+2],(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL DEPLOYMENT UPDATE CHECKS PASSED");
    return;
}
if(args.Contains("--migration-upgrade-checks"))
{
    var migrationAt=Array.IndexOf(args,"--migration-upgrade-checks");
    if(migrationAt+2>=args.Length)throw new ArgumentException("Usage: --migration-upgrade-checks <freshRoot> <pgBin>");
    await MigrationUpgradeChecks.Run(args[migrationAt+1],args[migrationAt+2],(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL MIGRATION UPGRADE CHECKS PASSED");
    return;
}
if(args.Contains("--upgrade-flow-checks"))
{
    var flowAt=Array.IndexOf(args,"--upgrade-flow-checks");
    if(flowAt+2>=args.Length)throw new ArgumentException("Usage: --upgrade-flow-checks <freshRoot> <pgBin>");
    await UpgradeFlowChecks.Run(args[flowAt+1],args[flowAt+2],(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL FULL UPGRADE FLOW CHECKS PASSED");
    return;
}
if(args.Contains("--journal-checks"))
{
    var journalAt=Array.IndexOf(args,"--journal-checks");
    if(journalAt+2>=args.Length)throw new ArgumentException("Usage: --journal-checks <freshRoot> <pgBin>");
    await JournalChecks.Run(args[journalAt+1],args[journalAt+2],(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL JOURNAL PERSISTENCE CHECKS PASSED");
    return;
}
if(args.Contains("--upgrade-checkpoint-checks"))
{
    var checkpointAt=Array.IndexOf(args,"--upgrade-checkpoint-checks");
    if(checkpointAt+2>=args.Length)throw new ArgumentException("Usage: --upgrade-checkpoint-checks <freshRoot> <pgBin>");
    await UpgradeCheckpointChecks.Run(args[checkpointAt+1],args[checkpointAt+2],(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL UPGRADE CHECKPOINT CHECKS PASSED");
    return;
}
if(args.Contains("--storage-move-checks"))
{
    var moveAt=Array.IndexOf(args,"--storage-move-checks");
    if(moveAt+2>=args.Length)throw new ArgumentException("Usage: --storage-move-checks <freshRoot> <pgBin>");
    await StorageMoveChecks.Run(args[moveAt+1],args[moveAt+2],(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL STORAGE MOVE CHECKS PASSED");
    return;
}
if(args.Contains("--availability-audit-copy"))
{
    var auditAt=Array.IndexOf(args,"--availability-audit-copy");
    if(auditAt+2>=args.Length)throw new ArgumentException("Usage: --availability-audit-copy <copiedArchiveRoot> <pgBin>");
    await AvailabilityAudit.Run(args[auditAt+1],args[auditAt+2]);
    return;
}
if(args.Contains("--export-detection-checks"))
{
    ExportDetectionChecks.Run((value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL EXPORT DETECTION CHECKS PASSED");
    return;
}
if(args.Contains("--export-watch-checks"))
{
    var watchAt=Array.IndexOf(args,"--export-watch-checks");
    if(watchAt+2>=args.Length)throw new ArgumentException("Usage: --export-watch-checks <freshRoot> <pgBin>");
    var watchRoot=Path.GetFullPath(args[watchAt+1]);Directory.CreateDirectory(watchRoot);
    var watchSettings=Settings.Load(watchRoot);
    await using var watchPg=new PostgresRuntime(watchRoot,Path.GetFullPath(args[watchAt+2]),watchSettings,watchSettings.Secrets());
    await watchPg.Start();
    await using var watchStore=new ArchiveStore(watchPg,watchRoot);
    await watchStore.Seed();
    await ExportDetectionChecks.Run(watchStore,watchRoot,(value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL EXPORT WATCH CACHE CHECKS PASSED");
    return;
}
if(args.Contains("--downloads-guard-checks"))
{
    await DownloadsGuardChecks.Run((value,name)=>{if(!value)throw new Exception("FAILED: "+name);Console.WriteLine("PASS "+name);});
    Console.WriteLine("ALL DOWNLOADS GUARD CHECKS PASSED");
    return;
}
if(args.Contains("--event-version-db"))
{
    var eventAt=Array.IndexOf(args,"--event-version-db");
    if(eventAt+3>=args.Length)throw new ArgumentException("Usage: --event-version-db <dataRoot> <pgBin> <tempRoot>");
    await EventVersionChecks.RunDatabase(args[eventAt+1],args[eventAt+2],args[eventAt+3]);
    return;
}
if(args.Contains("--dsh-digest-check"))
{
    var raw=JsonSerializer.SerializeToElement(new{
        type="user/message",seq=0,time=1700000000000L,
        data=new{id="1",role="user",content=new[]{new{type="text",text="Привет"}},
            meta=new{b=2,a=new object?[]{true,null,3.5}}},
    });
    var rawReordered=JsonSerializer.SerializeToElement(new{
        data=new{
            meta=new{a=new object?[]{true,null,3.5},b=2},
            content=new[]{new{text="Привет",type="text"}},role="user",id="1"},
        time=1700000000000L,seq=0,type="user/message",
    });
    var messageOne=SyncDigest.MessageHash("Привет",raw);
    if(messageOne!="e0ee9894d6dd0cb4590421871384a1ca25408e67b9eb9a0dd36609442ac15a69")
        throw new Exception("FAILED: DSH message content hash matches the plugin vector");
    if(SyncDigest.MessageHash("Привет",rawReordered)!=messageOne)
        throw new Exception("FAILED: DSH message content hash ignores key order");
    if(SyncDigest.MessageHash("Другой текст",raw)==messageOne)
        throw new Exception("FAILED: DSH message content hash covers the text");
    var rawChanged=JsonSerializer.SerializeToElement(new{
        type="user/message",seq=0,time=1700000000000L,
        data=new{id="1",role="user",content=new[]{new{type="text",text="Привет"}},
            meta=new{b=2,a=new object?[]{true,null,3.5},extra="changed"}},
    });
    if(SyncDigest.MessageHash("Привет",rawChanged)==messageOne)
        throw new Exception("FAILED: DSH message content hash covers the full source payload");
    var messageTwo=SyncDigest.MessageHash("Second",JsonSerializer.SerializeToElement(new{type="assistant/message",seq=1}));
    var header=SyncDigest.EventHash("dsh:session-header",JsonSerializer.SerializeToElement(new{id="chat-one",createdAt=1700000000000L}));
    var tool=SyncDigest.EventHash("dsh:tool/call",JsonSerializer.SerializeToElement(new{seq=2,type="tool/call",data=new{arguments="{}"}}));
    var toolChanged=SyncDigest.EventHash("dsh:tool/call",JsonSerializer.SerializeToElement(new{seq=2,type="tool/call",data=new{arguments="{\"a\":2}"}}));
    if(toolChanged==tool)
        throw new Exception("FAILED: DSH event content hash covers changed payloads under the same id");
    var digest=SyncDigest.Compute(
        [("dsh-message:1",messageOne),("dsh-message:2",messageTwo)],
        [("dsh-session-header",header),("dsh-event:2",tool)],
        [("dsh-message:2","att-1")]);
    if(digest!="58788f6a1ad4bace7bbd0462753382c0396d1522d9cdbfca9266d686893f9fe7")
        throw new Exception("FAILED: DSH checkpoint digest");
    Console.WriteLine("PASS DSH checkpoint digest matches the plugin vector");
    return;
}
if(args.Contains("--readonly-probe"))
{
    var probeAt=Array.IndexOf(args,"--readonly-probe");
    if(probeAt+1>=args.Length)throw new ArgumentException("Usage: --readonly-probe <path>");
    var guard=ProtectedDownloads.Current??throw new InvalidOperationException("System Downloads is unavailable");
    Console.WriteLine("CONTAINS "+guard.Contains(args[probeAt+1]));
    try
    {
        guard.EnsureWritable(args[probeAt+1],"readonly probe");
        Console.WriteLine("WRITE_ALLOWED");
    }
    catch(UnauthorizedAccessException)
    {
        Console.WriteLine("WRITE_BLOCKED");
    }
    return;
}
if(args.Contains("--dsh-review-db"))
{
    var reviewAt=Array.IndexOf(args,"--dsh-review-db");
    if(reviewAt+3>=args.Length)throw new ArgumentException("Usage: --dsh-review-db <dataRoot> <pgBin> <tempRoot>");
    await DshReviewChecks.RunDatabase(args[reviewAt+1],args[reviewAt+2],args[reviewAt+3]);
    return;
}
if(args.Contains("--dsh-db-auth"))
{
    var authAt=Array.IndexOf(args,"--dsh-db-auth");
    if(authAt+1>=args.Length)throw new ArgumentException("Usage: --dsh-db-auth <dataRoot>");
    var authSettings=Settings.Load(args[authAt+1]);var authSecrets=authSettings.Secrets();
    var authPort=authAt+2<args.Length&&int.TryParse(args[authAt+2],out var requestedPort)?requestedPort:authSettings.DatabasePort;
    foreach(var probe in new[]{
        (User:"postgres",Password:authSecrets.Admin,Database:"alexish_archive"),
        (User:"archive_human",Password:authSecrets.Human,Database:"alexish_archive"),
        (User:"archive_collector",Password:authSecrets.Collector,Database:"alexish_archive"),
        (User:"archive_agent",Password:authSecrets.Agent,Database:"alexish_archive"),
    })
    {
        try
        {
            var builder=new NpgsqlConnectionStringBuilder{Host="127.0.0.1",Port=authPort,Database=probe.Database,Username=probe.User,Password=probe.Password,Timeout=5};
            await using var connection=new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            Console.WriteLine($"PASS auth {probe.User}@{probe.Database}");
        }
        catch(Exception error)
        {
            Console.WriteLine($"FAIL auth {probe.User}@{probe.Database}: {error.GetType().Name}");
        }
    }
    return;
}
if(args.Contains("--dsh-db-stats"))
{
    var statsAt=Array.IndexOf(args,"--dsh-db-stats");
    if(statsAt+2>=args.Length)throw new ArgumentException("Usage: --dsh-db-stats <dataRoot> <pgBin>");
    var statsSettings=Settings.Load(args[statsAt+1]);
    await using var statsPg=new PostgresRuntime(args[statsAt+1],args[statsAt+2],statsSettings,statsSettings.Secrets());
    await using var statsStore=new ArchiveStore(statsPg,args[statsAt+1]);
    var stats=await statsStore.Statistics();
    Console.WriteLine("archive_stats="+stats.GetRawText());
    return;
}
if(args.Contains("--provider-checks-existing"))
{
    var providerAt=Array.IndexOf(args,"--provider-checks-existing");
    if(providerAt+3>=args.Length)throw new ArgumentException("Usage: --provider-checks-existing <dataRoot> <pgBin> <tempRoot>");
    await DshReviewChecks.RunProviderChecks(args[providerAt+1],args[providerAt+2],args[providerAt+3]);
    return;
}
if(args.Contains("--import-checks-existing"))
{
    var importAt=Array.IndexOf(args,"--import-checks-existing");
    if(importAt+3>=args.Length)throw new ArgumentException("Usage: --import-checks-existing <dataRoot> <pgBin> <tempRoot>");
    await DshReviewChecks.RunImportChecks(args[importAt+1],args[importAt+2],args[importAt+3]);
    return;
}
var root=Path.Combine(Path.GetFullPath(args[0]),Guid.NewGuid().ToString("N"));var bin=Path.GetFullPath(args[1]);Directory.CreateDirectory(root);
var settings=Settings.Load(root);await using var pg=new PostgresRuntime(root,bin,settings,settings.Secrets());await pg.Start();await using var store=new ArchiveStore(pg,root);await store.Seed();
var passed=new List<string>();void Assert(bool value,string name){if(!value)throw new Exception("FAILED: "+name);passed.Add(name);Console.WriteLine("PASS "+name);}
if(args.Contains("--operations-db-checks"))
{
    await OperationChecks.RunDatabase(store,root,Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(args.Contains("--date-metadata-checks"))
{
    await DateMetadataChecks.Run(store,root,Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(args.Contains("--memory-preservation-checks"))
{
    await MemoryPreservationChecks.Run(store,root,Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(args.Contains("--health-checks"))
{
    await HealthPersistenceChecks.RunMemory(Assert);
    await HealthPersistenceChecks.RunDatabase(store,root,Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(args.Contains("--index-concurrency-checks"))
{
    await IndexConcurrencyChecks.Run(store,Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(args.Contains("--workspace-preferences-checks"))
{
    await WorkspacePreferencesChecks.Run(Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(args.Contains("--chat-dates-checks"))
{
    await ChatDatesChecks.Run(store,root,Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(args.Contains("--setup-checks"))
{
    await SetupChecks.Run(root,bin,store,Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(args.Contains("--import-load"))
{
    await ImportChecks.Load(store);
    return;
}
if(args.Contains("--provider-checks"))
{
    await ProviderChecks.Run(store,root,Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(args.Contains("--import-checks"))
{
    await ImportChecks.Run(store,root,Assert);
    Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
    return;
}
if(Array.IndexOf(args,"--search-load") is var searchIndex && searchIndex>=0)
{
    await SearchLoad.Run(store, searchIndex+1 < args.Length ? int.Parse(args[searchIndex+1]) : 160000);
    return;
}
if(args.Contains("--access-load"))
{
    await AccessLoad.Run(store,root);
    return;
}
ReviewChecks.Run(root, Assert);
var kimi=Ids.Stable("collection","Kimi");var claude=Ids.Stable("collection","Claude");
var profile=await store.CreateProfile(new ProfileRequest("Тест Kimi","agent",[kimi],kimi));var agent=(await store.Authenticate(profile.Token))!;
var collectorProfile=await store.CreateProfile(new ProfileRequest("Тест сборщика","collector",[kimi,claude],kimi));var collector=(await store.Authenticate(collectorProfile.Token))!;
var writeOnlyProfile=await store.CreateProfile(new ProfileRequest("Только приём","collector",[],kimi));var writeOnly=(await store.Authenticate(writeOnlyProfile.Token))!;
var appendOnlyId=await store.Ingest(writeOnly,kimi,new("Kimi","write-only","chat","Только приём",null,null,[new("m","user","Запись работает")]));Assert(await store.Chat(ArchiveStore.Human,appendOnlyId) is not null,"сборщик без прав чтения HTTP принимает и подтверждает новую беседу");
await store.IngestProfile(writeOnly,kimi,new("Kimi","write-only","p","instructions","Исходная инструкция"));Assert((await store.Memories(ArchiveStore.Human)).Any(x=>x.GetProperty("external_id").GetString()=="p"),"профиль только записи сохраняет служебные инструкции");
var sourceUpload=Guid.NewGuid();var sourceBytes=Encoding.UTF8.GetBytes("Project original preserved");await store.UploadSourceChunk(writeOnly,kimi,"Kimi","project-file",sourceUpload,0,new MemoryStream(sourceBytes));var sourceOriginal=await store.CompleteSourceUpload(writeOnly,kimi,"Kimi","write-only","project-file",sourceUpload,"context.txt","text/plain",sourceBytes.Length);Assert(File.ReadAllBytes(Path.Combine(store.BlobDirectory,(await store.SourceFile(sourceOriginal))!.Sha256)).SequenceEqual(sourceBytes),"файл проекта сохраняется отдельным закрытым оригиналом");
bool sourceDenied=false;try{await store.UploadSourceChunk(agent,kimi,"Kimi","project-file",Guid.NewGuid(),0,new MemoryStream(sourceBytes));}catch(UnauthorizedAccessException){sourceDenied=true;}Assert(sourceDenied,"модель не использует закрытый приёмник исходных файлов");
var chat=new IncomingChat("Kimi","test","chat-a","Проверка сохранности",null,"fixture-model",[new("m1","user","На сервере лежат документы. Запуск: C:\\Data\\Project --Flag\n<script>window.stolen=1</script>")],[new("e1","tool",JsonSerializer.SerializeToElement(new {command="dir",result="ok"}))]);
var id=await store.Ingest(collector,kimi,chat);var mid=Ids.Stable("message",id.ToString(),"m1");
await store.Ingest(collector,kimi,chat);var c=(await store.Chat(ArchiveStore.Human,id))!.Value;
Assert(c.GetProperty("messages").GetArrayLength()==1 && c.GetProperty("events").GetArrayLength()==1,"повторная передача без дублей");
await store.Ingest(collector,kimi,chat with {Title="Чужая правка",Messages=[new("m1","user","Новое содержимое")],Events=[]});
c=(await store.Chat(ArchiveStore.Human,id))!.Value;
Assert(c.GetProperty("title").GetString()==chat.Title && c.GetProperty("messages")[0].GetProperty("text").GetString()==chat.Messages[0].Text,"внешняя правка не меняет оригинал и заголовок");
Assert(c.GetProperty("messages")[0].GetProperty("variants").GetArrayLength()==1,"входящая правка сохраняется отдельным вариантом");
Assert((await store.EventSearch(agent,"dir",true)).Length==1,"команда находится в подробных событиях, даже если её нет в тексте сообщения");
Assert((await store.ChatPage(agent,id,0,1,0,1))!.Value.GetProperty("events").GetArrayLength()==1,"страницы сообщений и событий имеют независимые границы");
await store.Edit(mid,new EditRequest("Рабочая версия: серверу нужны документы. C:\\Data\\Project --Flag",0));
Assert((await store.Search(agent,"сервер","words")).Length==1,"русские окончания в рабочей версии");
Assert((await store.Search(agent,"\"нужны документы\"","words")).Length==1,"поиск фразы");
Assert((await store.Search(agent,"C:\\Data\\Project --Flag","literal")).Length==1 && (await store.Search(agent,"--flag","literal")).Length==0,"буквальный поиск пути и регистра команды");
bool conflict=false;try{await store.Edit(mid,new("Старая вкладка",0));}catch(InvalidOperationException){conflict=true;}Assert(conflict,"защита от конфликта ручных правок");
var bytes=Encoding.UTF8.GetBytes("File preserved");var attachment=await store.PutFile(collector,mid,"file-1","../test.txt","text/plain",new MemoryStream(bytes));
Assert((await store.FileInfo(agent,attachment))!.Name=="test.txt","безопасное имя и выдача файла разрешённому агенту");
var blobPath=Path.Combine(store.BlobDirectory,Ids.Hash("File preserved"));await File.WriteAllTextAsync(blobPath,"corrupted");bool corrupt=false;try{await store.PutFile(collector,mid,"file-1","test.txt","text/plain",new MemoryStream(bytes));}catch(InvalidDataException){corrupt=true;}Assert(corrupt&&await File.ReadAllTextAsync(blobPath)=="corrupted","повреждённый файл не подтверждается и не перезаписывается внешним сбором");await File.WriteAllBytesAsync(blobPath,bytes);
await store.IngestProfile(collector,kimi,new("Kimi","test","memory-1","memory","Пользователь любит точность",null,id));
Assert((await store.Memories(agent)).Length==0,"память по умолчанию только человеку");
await store.Toggle(Ids.Stable("profile","Kimi","test","memory-1"),true,true);Assert((await store.Memories(agent)).Length==1,"явное разрешение отдельной памяти");
var foreign=await store.Ingest(ArchiveStore.Human,claude,new("Claude","test","foreign","Чужая коллекция",null,null,[new("m2","assistant","секретная история")]));
Assert(await store.Chat(agent,foreign) is null && (await store.Collections(agent)).Length==1,"изоляция коллекций без фильтра приложения");
await store.Toggle(id,false);
Assert(await store.Chat(agent,id) is null && (await store.Search(agent,"сервер","words")).Length==0 && await store.FileInfo(agent,attachment) is null && (await store.Memories(agent)).Length==0,"выключенный чат скрывает текст, поиск, файл и связанную память");
Assert(await store.ReadRecord(agent,"message",mid) is null&&(await store.EventSearch(agent,"dir",true)).Length==0,"закрытая беседа недоступна через фрагменты и поиск технических событий");
Assert(await store.Chat(ArchiveStore.Human,id) is not null,"выключенный чат остаётся доступен человеку");
await store.Ingest(collector,kimi,chat with {Messages=[new("m3","assistant","Новое сообщение после запрета")],Events=[]});
Assert((await store.Chat(ArchiveStore.Human,id))!.Value.GetProperty("messages").GetArrayLength()==2,"сбор продолжается после запрета моделям");
bool denied=false;await using(var session=await store.Open(agent)){try{await session.Exec("UPDATE archive.chats SET model_access=true WHERE id=$1",id);}catch(PostgresException e)when(e.SqlState=="42501"){denied=true;}}Assert(denied,"PostgreSQL запрещает агенту UPDATE");
denied=false;await using(var session=await store.Open(collector)){try{await session.Exec("DELETE FROM archive.messages WHERE id=$1",mid);}catch(PostgresException e)when(e.SqlState=="42501"){denied=true;}}Assert(denied,"PostgreSQL запрещает сборщику DELETE");
await store.Hide(id);await store.Ingest(collector,kimi,chat);Assert(await store.Chat(ArchiveStore.Human,id) is null,"повторный импорт не отменяет ручное скрытие");
await store.Ingest(collector,kimi,chat with{Messages=[new("hidden-new","assistant","Новое в скрытой беседе")],Events=[]});Assert((await store.Chat(ArchiveStore.Human,id,true))!.Value.GetProperty("messages").GetArrayLength()==3&&await store.Chat(agent,id) is null,"новые сообщения скрытого чата сохраняются, не возвращая его в список и не открывая модели");
await store.IngestProfile(collector,kimi,new("Kimi","test","memory-1","memory","Пользователь любит точность",JsonSerializer.SerializeToElement(new{revision=2}),id));Assert((await store.Memories(ArchiveStore.Human)).Single(x=>x.GetProperty("external_id").GetString()=="memory-1").GetProperty("variants").GetArrayLength()==1,"изменение метаданных памяти сохраняется вариантом даже при неизменном тексте");
var log=Path.Combine(root,"fixture.jsonl");var sessionId=Guid.NewGuid().ToString();
var lines=new[]{new {type="session_meta",payload=(object)new{id=sessionId,base_instructions="Служебная инструкция"}},new {type="response_item",payload=(object)new{type="message",role="user",content=new[]{new{type="input_text",text="Первое сообщение"}}}},new {type="compacted",payload=(object)new{message="Сокращённая история",encrypted_content="opaque"}}}.Select(x=>JsonSerializer.Serialize(x));
await File.WriteAllTextAsync(log,string.Join("\n",lines)+"\n",new UTF8Encoding(false));var health=new Health();var codex=new CodexCollector(store,settings,health);await codex.CollectFile(log);
var originalTime=File.GetLastWriteTimeUtc(log);var incomplete=JsonSerializer.Serialize(new{type="response_item",payload=new{type="message",role="assistant",content=new[]{new{type="output_text",text="Второе сообщение"}}}});
await File.AppendAllTextAsync(log,incomplete,new UTF8Encoding(false));File.SetLastWriteTimeUtc(log,originalTime);await codex.CollectFile(log);
var codexId=Ids.Stable("chat","Codex","local",sessionId);Assert((await store.Chat(ArchiveStore.Human,codexId))!.Value.GetProperty("messages").GetArrayLength()==1,"незавершённая строка не считается записанной");
await File.AppendAllTextAsync(log,"\n",new UTF8Encoding(false));File.SetLastWriteTimeUtc(log,originalTime);await codex.CollectFile(log);
var codexRecord=(await store.Chat(ArchiveStore.Human,codexId))!.Value;Assert(codexRecord.GetProperty("messages").GetArrayLength()==2 && codexRecord.GetProperty("events").GetArrayLength()==4,"рост файла дочитывается при старом времени изменения, сжатие сохранено");
Assert(codexRecord.GetProperty("messages")[0].GetProperty("text").GetString()=="Первое сообщение" && codexRecord.GetProperty("events")[0].GetProperty("kind").GetString()=="session_meta" && codexRecord.GetProperty("events")[2].GetProperty("kind").GetString()=="compacted","порядок сообщений и событий сохранён без зависимости от UUID");
await codex.CollectFile(log);Assert((await store.Chat(ArchiveStore.Human,codexId))!.Value.GetProperty("events").GetArrayLength()==4,"контрольная позиция предотвращает дубли");
var imageBase64="iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/5cEAAAAASUVORK5CYII=";
await File.AppendAllTextAsync(log,JsonSerializer.Serialize(new{type="response_item",payload=new{type="message",id="image-msg",role="user",content=new[]{new{type="input_image",image_url="data:image/png;base64,"+imageBase64}}}})+"\n",new UTF8Encoding(false));await codex.CollectFile(log);
codexRecord=(await store.Chat(ArchiveStore.Human,codexId))!.Value;var imageMessage=codexRecord.GetProperty("messages").EnumerateArray().Single(m=>m.GetProperty("external_id").GetString()=="image-msg");
Assert(imageMessage.GetProperty("attachments").GetArrayLength()==1 && File.ReadAllBytes(Path.Combine(store.BlobDirectory,imageMessage.GetProperty("attachments")[0].GetProperty("sha256").GetString()!)).SequenceEqual(Convert.FromBase64String(imageBase64)),"изображение из журнала Codex сохранено настоящим файлом");
var toolLog=Path.Combine(root,"tool-image.jsonl");var toolSession=Guid.NewGuid().ToString();var toolOutput=JsonSerializer.Serialize(new{content=new[]{new{type="image",mimeType="image/png",data=imageBase64}}});
await File.WriteAllTextAsync(toolLog,JsonSerializer.Serialize(new{type="session_meta",payload=new{id=toolSession}})+"\n"+JsonSerializer.Serialize(new{type="response_item",payload=new{type="function_call_output",call_id="fixture-call",output=toolOutput}})+"\n",new UTF8Encoding(false));await codex.CollectFile(toolLog);
var toolChat=(await store.Chat(ArchiveStore.Human,Ids.Stable("chat","Codex","local",toolSession)))!.Value;var toolFile=toolChat.GetProperty("messages")[0].GetProperty("attachments")[0];
Assert(File.ReadAllBytes(Path.Combine(store.BlobDirectory,toolFile.GetProperty("sha256").GetString()!)).SequenceEqual(Convert.FromBase64String(imageBase64))&&toolChat.GetProperty("events")[1].GetProperty("payload").GetProperty("payload").GetProperty("output").GetString()==toolOutput,"картинка из вложенного результата инструмента сохранена файлом и полным исходным событием");
await using(var oldOffset=await store.Open(ArchiveStore.Human)){await oldOffset.Exec("UPDATE archive.collector_offsets SET parser_version=1 WHERE path=$1",toolLog);await oldOffset.Commit();}await codex.CollectFile(toolLog);
toolChat=(await store.Chat(ArchiveStore.Human,Ids.Stable("chat","Codex","local",toolSession)))!.Value;Assert(toolChat.GetProperty("messages").GetArrayLength()==1&&toolChat.GetProperty("events").GetArrayLength()==2&&toolChat.GetProperty("messages")[0].GetProperty("attachments").GetArrayLength()==1,"обновление сборщика дочитывает старые форматы без дублей и потери оригиналов");
var upload=Guid.NewGuid();var chunk=Encoding.UTF8.GetBytes("durable packet");
Assert(await store.UploadChunk(collector,mid,"chunks",upload,0,new MemoryStream(chunk))==chunk.Length,"пакет вложения сохраняется до подтверждения");
Assert(await store.UploadChunk(collector,mid,"chunks",upload,0,new MemoryStream(chunk))==chunk.Length,"повтор после потерянного подтверждения не дублирует файл");
bool wrongPacket=false;try{await store.UploadChunk(collector,mid,"chunks",upload,0,new MemoryStream(Encoding.UTF8.GetBytes("WRONG")));}catch(InvalidOperationException){wrongPacket=true;}Assert(wrongPacket,"другие байты на том же смещении не подтверждаются");
var uploaded=await store.CompleteUpload(collector,mid,"chunks",upload,"packet.txt","text/plain",chunk.Length);
Assert(await store.CompleteUpload(collector,mid,"chunks",upload,"packet.txt","text/plain",chunk.Length)==uploaded,"повтор завершения после обрыва связи получает прежнюю квитанцию");
denied=false;try{await store.UploadChunk(agent,mid,"intrusion",Guid.NewGuid(),0,new MemoryStream(chunk));}catch(UnauthorizedAccessException){denied=true;}Assert(denied,"закрытый чат не разрешает модели передачу пакетов");
var aggAccount="aggregate-fixture";var a1=await store.Ingest(ArchiveStore.Human,kimi,new("Kimi",aggAccount,"a1","Открытый",null,null,[new("m","user","Данные A")]));var a2=await store.Ingest(ArchiveStore.Human,kimi,new("Kimi",aggAccount,"a2","Закрываемый",null,null,[new("m","user","Данные B")]));
await store.IngestProfile(ArchiveStore.Human,kimi,new("Kimi",aggAccount,"aggregate-memory","memory","Сводка обоих чатов"));var aggId=Ids.Stable("profile","Kimi",aggAccount,"aggregate-memory");await store.Toggle(aggId,true,true);
Assert((await store.Memories(agent)).Any(x=>x.GetProperty("id").GetGuid()==aggId),"разрешённая общая память читается при открытых исходных чатах");
await store.SetChatAgentDenial(a2,profile.Id,true);
Assert(await store.ReadRecord(agent,"memory",aggId) is null && !(await store.MemorySearch(agent,"Сводка")).Any(entry=>entry.GetProperty("id").GetGuid()==aggId),
    "индивидуальный запрет закрывает общую память через поиск и прямое чтение");
await store.SetChatAgentDenial(a2,profile.Id,false);
await store.Toggle(a2,false);
Assert(!(await store.Memories(agent)).Any(x=>x.GetProperty("id").GetGuid()==aggId),"общая память закрывается при запрете хотя бы одного исходного чата");
var zipBytes=new MemoryStream();using(var zip=new System.IO.Compression.ZipArchive(zipBytes,System.IO.Compression.ZipArchiveMode.Create,true))
{
    async Task Entry(string name,string body){await using var writer=new StreamWriter(zip.CreateEntry(name).Open());await writer.WriteAsync(body);}
    await Entry("conversations-000.json",JsonSerializer.Serialize(new[]{new{id="zip-1",title="ZIP one",mapping=new{a=new{parent=(string?)null,message=new{id="zm1",author=new{role="user"},content=new{parts=new object[]{"ZIP text",new{asset_pointer="file-service://file-fixture"}}}}}}}}));
    await Entry("conversations-001.json",JsonSerializer.Serialize(new[]{new{id="zip-2",title="ZIP two",mapping=new{a=new{parent=(string?)null,message=new{id="zm2",author=new{role="assistant"},content=new{parts=new object[]{"answer"}}}}}}}));
    await Entry("conversation_asset_file_names.json","{\"file-fixture.dat\":\"test.png\"}");await Entry("memories.json","{\"conversations_memory\":\"Russian memory\"}");
    await using var imageEntry=zip.CreateEntry("file-fixture.dat").Open();await imageEntry.WriteAsync(Convert.FromBase64String(imageBase64));
}
zipBytes.Position=0;var sf=await store.PutSourceFile("ChatGPT","zip-fixture","fixture.zip","application/zip",zipBytes);var jobId=await store.QueueImport(sf,"ChatGPT","zip-fixture");
using(var cancelImport=new CancellationTokenSource())
{
    var service=new ImportService(store,health).Run(cancelImport.Token);JsonElement job=default;
    for(var wait=0;wait<100;wait++){job=(await store.Imports()).Single(x=>x.GetProperty("id").GetGuid()==jobId);if(job.GetProperty("state").GetString()=="done")break;await Task.Delay(100);}
    cancelImport.Cancel();await service;Assert(job.GetProperty("state").GetString()=="done"&&job.GetProperty("progress").GetProperty("Chats").GetInt32()==2,"потоковый ZIP-импорт читает все части истории");
}
var zipped=(await store.Chat(ArchiveStore.Human,Ids.Stable("chat","ChatGPT","zip-fixture","zip-1")))!.Value;
Assert(zipped.GetProperty("messages")[0].GetProperty("attachments")[0].GetProperty("name").GetString()=="test.png"&&zipped.GetProperty("messages")[0].GetProperty("expected_attachments")[0].GetProperty("saved").GetBoolean(),"ZIP-вложение связано с сообщением, имя и полнота сохранены");
Assert(await store.SourceFile(sf) is not null && File.ReadAllBytes(Path.Combine(store.BlobDirectory,(await store.SourceFile(sf))!.Sha256)).SequenceEqual(zipBytes.ToArray()),"исходная выгрузка сохранена байт в байт");
denied=false;await using(var s=await store.Open(agent)){try{await s.Rows("SELECT to_jsonb(f) FROM archive.source_files f");}catch(PostgresException e)when(e.SqlState=="42501"){denied=true;}}Assert(denied,"модель не читает целые выгрузки, содержащие закрытые чаты");
await store.Heartbeat(collector,"Kimi","test",true,JsonSerializer.SerializeToElement(new{saved=2}));
denied=false;await using(var s=await store.Open(agent)){try{await s.Exec("UPDATE archive.source_status SET enabled=false WHERE profile_id=$1",collector.Profile);}catch(PostgresException e)when(e.SqlState=="42501"){denied=true;}}Assert(denied || (await store.Sources())[0].GetProperty("enabled").GetBoolean(),"подключение не меняет состояние чужого сборщика");
await store.Unhide(id);await store.Rename(id,new("Ручное название",0));await store.Ingest(collector,kimi,chat);c=(await store.Chat(ArchiveStore.Human,id))!.Value;
Assert(c.GetProperty("title").GetString()=="Ручное название"&&c.GetProperty("original_title").GetString()==chat.Title&&!c.GetProperty("model_access").GetBoolean(),"восстановление и переименование не открывают чат моделям и сохраняют оригинал");
var huge=string.Join(' ',Enumerable.Range(0,150000).Select(i=>"term"+i))+"\nАрхивариусам нужны хвостовые результаты. DOCUMENTS C:\\Tail\\Project --Exact";
var hugeId=await store.Ingest(collector,kimi,new("Kimi","large-fixture","large","Большой документ",null,null,[new("large-message","assistant",huge)],[new("large-event","tool",JsonSerializer.SerializeToElement(new{encoded_null="{\"control\":\"\\u0000\"}",arguments=JsonSerializer.Serialize(new{command=huge})}))]));
Assert((await store.Search(agent,"АРХИВАРИУС","words")).Any(x=>x.GetProperty("chat_id").GetGuid()==hugeId),"полнотекстовый поиск находит конец документа, превышающего лимит одного tsvector");
Assert((await store.Search(agent,"архивариус","words")).Single(x=>x.GetProperty("chat_id").GetGuid()==hugeId).GetProperty("snippet").GetString()!.Contains("⟦Архивариусам⟧"),"подсветка сохраняет исходный регистр русского текста");
Assert((await store.Search(agent,"document","words")).Any(x=>x.GetProperty("chat_id").GetGuid()==hugeId),"английские окончания находятся вместе с русскими");
Assert((await store.EventSearch(agent,"control",true)).Any(x=>x.GetProperty("chat_id").GetGuid()==hugeId),"вложенная JSON-строка с нулевым символом сохраняется и не срывает индексирование");
Assert((await store.EventSearch(agent,"C:\\Tail\\Project --Exact",true)).Any(x=>x.GetProperty("chat_id").GetGuid()==hugeId),"точный поиск читает команды из вложенного JSON без лишнего экранирования");
await store.Edit(Ids.Stable("message",hugeId.ToString(),"large-message"),new("Рабочая версия очищена",0));Assert(!(await store.Search(agent,"архивариус","words")).Any(x=>x.GetProperty("chat_id").GetGuid()==hugeId),"ручная очистка исключает исходный текст из обычного поиска, сохраняя технический оригинал отдельно");
var projectId=await store.WorkspaceSaveProject(null,new("Проект для RLS", "Текст только для владельца"));
await store.WorkspaceSetProjectLinks(projectId,new([new("chat",id),new("chat",hugeId),new("file",attachment),new("chat",foreign)],true));
Assert((await store.AgentProjects(agent,0,50)).Length==0&&await store.AgentProject(agent,projectId,0,50) is null,"проект закрыт по умолчанию");
await store.SetAgentProjectGrants(profile.Id,new([projectId]));
var shared=(await store.AgentProject(agent,projectId,0,50))!.Value;
Assert(shared.GetProperty("items").GetArrayLength()==1&&shared.GetProperty("items")[0].GetProperty("id").GetGuid()==hugeId&&!shared.TryGetProperty("description",out _),"разрешение проекта не открывает выключенные чаты, их файлы и чужие коллекции");
await using(var direct=await store.Open(agent))
{
    Assert(await direct.Scalar<int>("SELECT count(*)::int FROM archive.project_links WHERE project_id=$1",projectId)==1,"RLS фильтрует ссылки проекта при чтении таблицы");
}
await store.WorkspaceSetArchived(new([new("project",projectId)],true));
Assert(await store.AgentProject(agent,projectId,0,50) is null,"архивирование проекта закрывает его для агента");
await store.WorkspaceSetArchived(new([new("project",projectId)],false));
await store.SetAgentProjectGrants(profile.Id,new([]));
Assert(await store.AgentProject(agent,projectId,0,50) is null,"отзыв разрешения закрывает проект для того же подключения");
var manual=await store.WorkspaceSaveLibrary(null,new("Ручная библиотека","manual"));
var dynamic=await store.WorkspaceSaveLibrary(null,new("Текстовая библиотека","dynamic",new(Types:["document"],Name:"test.txt")));
var permittedMessage=Ids.Stable("message",hugeId.ToString(),"large-message");
var fileForLibrary=await store.PutFile(collector,permittedMessage,"library-file","test.txt","text/plain",new MemoryStream(bytes));
await store.WorkspaceSetLibraryLinks(manual,new([new("file",fileForLibrary),new("file",attachment)],true));
Assert((await store.AgentLibraries(agent,0,50)).Length==0&&await store.AgentLibrary(agent,manual,0,50) is null,"библиотеки закрыты до назначения");
await store.SetAgentLibraryGrants(profile.Id,new([manual,dynamic]));
async Task<bool> LibraryContainsOnly(Guid library,Guid file)
{
    var objects=(await store.AgentLibrary(agent,library,0,50))!.Value.GetProperty("items");
    return objects.GetArrayLength()==1&&objects[0].GetProperty("id").GetGuid()==file;
}
Assert(await LibraryContainsOnly(manual,fileForLibrary)&&await LibraryContainsOnly(dynamic,fileForLibrary),"ручная и динамическая библиотеки фильтруют запрещённые файлы");
await store.WorkspaceSetLibraryLinks(dynamic,new([new("file",fileForLibrary)],false));
Assert((await store.AgentLibrary(agent,dynamic,0,50))!.Value.GetProperty("items").GetArrayLength()==0,"исключение из динамической библиотеки действует для модели");
await store.WorkspaceSetArchived(new([new("file",fileForLibrary)],true));
Assert((await store.AgentLibrary(agent,manual,0,50))!.Value.GetProperty("items").GetArrayLength()==0,"архивирование объекта скрывает его через библиотеку");
await store.WorkspaceSetArchived(new([new("file",fileForLibrary)],false));
var projectLibrary=await store.WorkspaceSaveLibrary(null,new("Библиотека проекта","dynamic",new(ProjectId:projectId)));
await store.WorkspaceSetProjectLinks(projectId,new([new("file",fileForLibrary)],true));
await store.SetAgentLibraryGrants(profile.Id,new([manual,projectLibrary]));
Assert((await store.AgentLibrary(agent,projectLibrary,0,50))!.Value.GetProperty("items").GetArrayLength()==0,"библиотека по проекту не раскрывает связи закрытого проекта");
await store.SetAgentProjectGrants(profile.Id,new([projectId]));
Assert(await LibraryContainsOnly(projectLibrary,fileForLibrary),"фильтр проекта работает после отдельного назначения проекта");
var secondProfile=await store.CreateProfile(new ProfileRequest("Другой агент","agent",[kimi],null));
var otherAgent=(await store.Authenticate(secondProfile.Token))!;
await store.SetChatAgentDenial(hugeId,profile.Id,true);
Assert(await store.ChatPage(agent,hugeId) is null && await store.ReadRecord(agent,"message",permittedMessage) is null &&
    await store.FileInfo(agent,fileForLibrary) is null && !(await store.EventSearch(agent,"control",true)).Any(hit=>hit.GetProperty("chat_id").GetGuid()==hugeId),
    "индивидуальный запрет закрывает чат, сообщения, вложения и поиск событий");
Assert((await store.AgentProject(agent,projectId,0,50))!.Value.GetProperty("items").GetArrayLength()==0 &&
    (await store.AgentLibrary(agent,projectLibrary,0,50))!.Value.GetProperty("items").GetArrayLength()==0 &&
    await store.ChatPage(otherAgent,hugeId) is not null,"запрет действует в проекте и библиотеке только для одного профиля");
await store.SetChatAgentDenial(hugeId,profile.Id,false);
Assert(await LibraryContainsOnly(projectLibrary,fileForLibrary),"снятие индивидуального запрета возвращает ранее подтверждённые права");
await store.IngestProfile(ArchiveStore.Human,kimi,new("Kimi","large-fixture","acl-instruction","instructions","Искусственная инструкция для ACL",OriginChat:hugeId));
var sourceMemory=Ids.Stable("profile","Kimi","large-fixture","acl-instruction");
await store.Toggle(sourceMemory,true,true);
var sourceEvent=(await store.EventSearch(agent,"control",true)).Single(hit=>hit.GetProperty("chat_id").GetGuid()==hugeId).GetProperty("id").GetGuid();
await store.WorkspaceSetProjectLinks(projectId,new([new("event",sourceEvent),new("memory",sourceMemory)],true));
await store.SetMaterialAgentDenial("file",fileForLibrary,profile.Id,true);
Assert(await store.FileInfo(agent,fileForLibrary) is null && await store.FileInfo(otherAgent,fileForLibrary) is not null &&
    (await store.ReadRecord(agent,"message",permittedMessage,raw:true))!.Value.GetProperty("raw_text").ValueKind==JsonValueKind.Null &&
    (await store.ChatPage(agent,hugeId))!.Value.GetProperty("messages")[0].GetProperty("attachments").GetArrayLength()==0 &&
    !(await store.AgentLibrary(agent,projectLibrary,0,50))!.Value.GetProperty("items").EnumerateArray().Any(hit=>hit.GetProperty("id").GetGuid()==fileForLibrary),
    "запрет вложения закрывает оригинал, метаданные чата и динамическую библиотеку для одного профиля");
await store.SetMaterialAgentDenial("file",fileForLibrary,profile.Id,false);
await store.SetMaterialAgentDenial("event",sourceEvent,profile.Id,true);
Assert(await store.ReadRecord(agent,"event",sourceEvent) is null && await store.ReadRecord(otherAgent,"event",sourceEvent) is not null &&
    !(await store.EventSearch(agent,"control",true)).Any(hit=>hit.GetProperty("id").GetGuid()==sourceEvent) &&
    !(await store.AgentProject(agent,projectId,0,50))!.Value.GetProperty("items").EnumerateArray().Any(hit=>hit.GetProperty("id").GetGuid()==sourceEvent),
    "запрет события закрывает UUID, технический поиск и ссылку проекта");
await store.SetMaterialAgentDenial("event",sourceEvent,profile.Id,false);
await store.SetMaterialAgentDenial("memory",sourceMemory,profile.Id,true);
Assert(await store.ReadRecord(agent,"memory",sourceMemory) is null && await store.ReadRecord(otherAgent,"memory",sourceMemory) is not null &&
    (await store.MemorySearch(agent,"Искусственная инструкция для ACL")).Length==0 &&
    !(await store.AgentProject(agent,projectId,0,50))!.Value.GetProperty("items").EnumerateArray().Any(hit=>hit.GetProperty("id").GetGuid()==sourceMemory),
    "запрет инструкции закрывает её напрямую, через поиск памяти и проект");
await store.SetMaterialAgentDenial("memory",sourceMemory,profile.Id,false);
await store.WorkspaceSetArchived(new([new("file",fileForLibrary),new("event",sourceEvent),new("memory",sourceMemory)],true));
async Task<Guid> IssueTicket(string entity,Guid target,Guid? assigned=null) =>
    (await store.IssueAgentArchiveTicket(entity,target,new(assigned??profile.Id,5))).GetProperty("id").GetGuid();
var fileTicket=await IssueTicket("file",fileForLibrary);
Assert(await store.FileInfo(agent,fileForLibrary) is null && await store.RedeemAgentArchiveTicket(otherAgent,fileTicket,0,100) is null &&
    (await store.RedeemAgentArchiveTicket(agent,fileTicket,0,100,textOnly:true))!.Value.GetProperty("unconsumed").GetBoolean(),
    "архивный допуск привязан к ключу, а проверка типа не расходует допуск файла");
var redemptions=await Task.WhenAll(store.RedeemAgentArchiveTicket(agent,fileTicket,0,100),store.RedeemAgentArchiveTicket(agent,fileTicket,0,100));
Assert(redemptions.Count(read=>read.HasValue)==1&&redemptions.Single(read=>read.HasValue)!.Value.GetProperty("data").GetProperty("id").GetGuid()==fileForLibrary,
    "одновременные запросы используют архивный допуск ровно один раз");
var memoryTicket=await IssueTicket("memory",sourceMemory);
await store.SetMaterialAgentDenial("memory",sourceMemory,profile.Id,true);
Assert(await store.RedeemAgentArchiveTicket(agent,memoryTicket,0,100) is null,"архивный допуск не отменяет индивидуального запрета");
await store.SetMaterialAgentDenial("memory",sourceMemory,profile.Id,false);
await store.RevokeAgentArchiveTicket("memory",sourceMemory,memoryTicket);
Assert(await store.RedeemAgentArchiveTicket(agent,memoryTicket,0,100) is null,"досрочный отзыв закрывает допуск до использования");
var eventTicket=await IssueTicket("event",sourceEvent);
await using(var shorten=await store.Open(ArchiveStore.Human))
{
    await shorten.Exec("UPDATE archive.agent_archive_tickets SET expires_at=clock_timestamp()-interval '1 second' WHERE id=$1",eventTicket);
    await shorten.Commit();
}
Assert(await store.RedeemAgentArchiveTicket(agent,eventTicket,0,100) is null,"истёкший архивный допуск закрыт");
await store.WorkspaceSetArchived(new([new("file",fileForLibrary),new("event",sourceEvent),new("memory",sourceMemory)],false));
await store.WorkspaceSetArchived(new([new("chat",hugeId)],true));
await store.Toggle(hugeId,true);
var chatTicket=await IssueTicket("chat",hugeId);
Assert(await store.ChatPage(agent,hugeId) is null && (await store.RedeemAgentArchiveTicket(agent,chatTicket,0,1000))!.Value
    .GetProperty("data").GetProperty("messages").GetArrayLength()==1,"явный архивный запрос читает только фрагмент конкретного чата");
await store.WorkspaceSetArchived(new([new("chat",hugeId)],false));
await store.SetAgentProjectGrants(profile.Id,new([]));
await store.SetAgentLibraryGrants(profile.Id,new([]));
Assert(await store.AgentLibrary(agent,manual,0,50) is null,"отзыв библиотеки действует сразу");
var llm=new ArchiveModels(root);
var modelEdit=new ArchiveModelEdit("Scheduler fixture","openai-compatible","http://127.0.0.1:9/","fixture",null,[kimi],
    ["Kimi"],["chat"],["projects"]);
var modelId=await llm.Save(null,modelEdit);var scheduleModel=await llm.Get(modelId);
Assert((await store.DueModelSchedules()).Length==0,"расчёт расписания выключен по умолчанию");
using(var modelWork=new ModelWork(llm,store))
{
    var queue=new ModelQueue(store,llm,modelWork,new WorkspaceThumbnails(store,root));
    var noConsent=false;
    try { await queue.SaveSchedule(new(modelId,"projects",15,1,false,scheduleModel.ReviewStamp)); }
    catch(ArgumentException) { noConsent=true; }
    Assert(noConsent,"фоновая отправка требует подтверждения владельца");
    var schedule=await queue.SaveSchedule(new(modelId,"projects",15,1,true,scheduleModel.ReviewStamp));
    Assert((await store.DueModelSchedules()).Length==0,"согласованное расписание ждёт следующего интервала");
    async Task ForceDue()
    {
        await using var force=await store.Open(ArchiveStore.Human);
        await force.Exec("UPDATE archive.model_schedules SET next_at=clock_timestamp()-interval '1 second' WHERE id=$1",schedule);
        await force.Commit();
    }
    await ForceDue();var due=(await store.DueModelSchedules()).Single();
    await Task.WhenAll(store.RunModelSchedule(due,scheduleModel),store.RunModelSchedule(due,scheduleModel));
    var jobs=await store.ModelJobs();
    Assert(jobs.Length==1 && jobs[0].GetProperty("state").GetString()=="queued" && jobs[0].GetProperty("scheduled").GetBoolean(),
        "две конкурирующие проверки добавляют только одну плановую задачу");
    var readyJob=(await store.TakeModelJob())!;
    var parts=await store.ModelJobBatch(scheduleModel,readyJob);
    Assert(parts.Length>0,"плановая задача выбирает фрагменты по текущим правам");
    await store.FinishModelBatch(readyJob,[parts[0]],parts[0].Position,null,2);
    var progress=(await store.ModelJobs()).Single();
    Assert(progress.GetProperty("processed").GetInt32()==1&&progress.GetProperty("partsPerMinute").GetDouble()==30,
        "скорость рассчитывается из обработанных фрагментов и реального активного времени");
    await queue.DisableSchedule(schedule);
    var paused=(await store.ModelJobs()).Single();
    var blockedResume=false;
    try { await queue.Control(readyJob.Id,"resume"); } catch(InvalidOperationException) { blockedResume=true; }
    Assert(paused.GetProperty("state").GetString()=="paused"&&blockedResume,"отзыв расписания ставит работу на паузу и сохраняет прогресс");
    await queue.Control(readyJob.Id,"stop");
    await queue.SaveSchedule(new(modelId,"projects",15,1,true,scheduleModel.ReviewStamp));
    await ForceDue();due=(await store.DueModelSchedules()).Single();
    await llm.Save(modelId,modelEdit with {OutputTokens=700});
    await store.RunModelSchedule(due,await llm.Get(modelId));
    var invalid=(await store.ModelSchedules()).Single();
    Assert(!invalid.GetProperty("enabled").GetBoolean()&&invalid.GetProperty("status").GetString()=="review",
        "изменённые лимиты отменяют предыдущее подтверждение расписания");
}
var visionChat=await store.Ingest(ArchiveStore.Human,kimi,new("Vision fixture","schedule","image","Artificial scheduled image",null,null,
    [new("m","user","Artificial image fixture")]));
var visionMessage=Ids.Stable("message",visionChat.ToString(),"m");
var visionFile=await store.PutFile(ArchiveStore.Human,visionMessage,"f","test.png","image/png",new MemoryStream(Convert.FromBase64String(imageBase64)));
var visionModelId=await llm.Save(null,modelEdit with {Sources=["Vision fixture"],Types=["file"],Tasks=["vision"]});
var visionModel=await llm.Get(visionModelId);
using(var modelWork=new ModelWork(llm,store))
{
    var queue=new ModelQueue(store,llm,modelWork,new WorkspaceThumbnails(store,root));
    var consent=false;
    try { await queue.SaveSchedule(new(visionModelId,"vision",15,1,false,visionModel.ReviewStamp)); }
    catch(ArgumentException) { consent=true; }
    Assert(consent && await store.ModelJobCount(visionModel,"vision")==1,"анализ изображений по расписанию требует согласия и считает подходящие файлы");
    var visionSchedule=await queue.SaveSchedule(new(visionModelId,"vision",15,1,true,visionModel.ReviewStamp));
    await using(var db=await store.Open(ArchiveStore.Human))
    {
        await db.Exec("UPDATE archive.model_schedules SET next_at=now()-interval '1 second' WHERE id=$1",visionSchedule);
        await db.Commit();
    }
    var due=(await store.DueModelSchedules()).Single(schedule=>schedule.Id==visionSchedule);
    await store.RunModelSchedule(due,visionModel);
    var visionJob=await store.TakeModelJob()??throw new InvalidOperationException("Expected image job");
    Assert(visionJob.Task=="vision" && (await store.ModelJobBatch(visionModel,visionJob)).Single().Id==visionFile,
        "расписание ставит в очередь одно разрешённое изображение");
    await store.Toggle(visionChat,false);
    Assert(await store.ModelImage(visionModel,visionFile,CancellationToken.None) is null && await store.ModelJobCount(visionModel,"vision")==0,
        "отзыв доступа исключает уже поставленное в очередь изображение");
    await queue.DisableSchedule(visionSchedule);
    Assert((await store.ModelJobs()).Single(job=>job.GetProperty("id").GetGuid()==visionJob.Id).GetProperty("state").GetString()=="paused",
        "выключение расписания приостанавливает задачу изображений");
    await queue.Control(visionJob.Id,"stop");
}
var wizardBefore=await store.OrganizationWizard();
Assert(!wizardBefore.TryGetProperty("inventory",out _),"мастер ждёт запуска владельцем");
var organization=await store.InventoryForOrganization(CancellationToken.None);
Assert(organization.GetProperty("inventory").GetProperty("counts").GetProperty("chats").GetInt64()>1 &&
    organization.GetProperty("inventory").GetProperty("duplicates").TryGetProperty("fileHashes",out _),"мастер проверяет существующий архив без импорта");
await store.WorkspaceSaveLibrary(null,new("Документы","manual"));
var presetLibraries=await store.InstallStandardLibraries();
await store.InstallStandardLibraries();
var libraryRows=await store.WorkspaceLibraries();
Assert(presetLibraries.GetProperty("librariesDone").GetBoolean() &&
    libraryRows.Single(l=>l.GetProperty("name").GetString()=="Документы").GetProperty("kind").GetString()=="manual" &&
    libraryRows.Count(l=>l.GetProperty("name").GetString()=="Изображения")==1,"мастер повторно использует ручные и не дублирует стандартные библиотеки");
var wizardMemory=Ids.Stable("profile","Kimi","organization-fixture","manual-priority");
await store.IngestProfile(collector,kimi,new("Kimi","organization-fixture","manual-priority","memory","Синтетическое содержимое для классификации",null));
await store.Toggle(wizardMemory,true,true);
var classificationId=await llm.Save(null,modelEdit with {Types=["memory","chat"],Tasks=["classify"]});
var classification=(await llm.Get(classificationId)).MemoryOnly();
var wizardJob=await store.StartWizardJob(classification,"classify");
Assert(await store.StartWizardJob(classification,"classify")==wizardJob &&
    (await store.OrganizationWizard()).GetProperty("jobs")[0].GetProperty("id").GetGuid()==wizardJob,"мастер сохраняет этап в базе и продолжает ту же задачу");
var classifyJob=await store.TakeModelJob()??throw new InvalidOperationException("Expected one synthetic memory to classify");
var classifyParts=await store.ModelJobBatch(classification,classifyJob);
var suggestionPart=classifyParts.Single(item=>item.Name is not null);
var suggested=new ModelEvidence(suggestionPart.Id,"memory",suggestionPart.Name!,suggestionPart.Source!,"",suggestionPart.ChatId);
await store.FinishModelBatch(classifyJob,classifyParts,suggestionPart.Position,new("Знания","Искусственное предложение",[suggested],"knowledge"),1);
var finding=(await store.ModelFindings("classify",0,wizardJob)).Single();
await store.WorkspaceCategorizeMemory(suggested.Id,"preferences");
var preserved=false;
try { await store.ResolveModelFinding(finding.GetProperty("id").GetGuid(),true,llm,CancellationToken.None); }
catch(InvalidOperationException) { preserved=true; }
Assert(preserved && (await store.ModelFindings("classify",0,wizardJob)).Length==1,
    "ручная категория имеет приоритет над сохранённым предложением мастера");
await store.ModelJobControl(wizardJob,"stop");
var duplicateChat=new IncomingChat("Kimi","organization-fixture","same-a","Первый дубликат",null,null,
    [new("m1","user","Уникальный вопрос для сверки"),new("m2","assistant","Уникальный ответ для сверки")]);
var duplicateChatA=await store.Ingest(collector,kimi,duplicateChat);
var duplicateChatB=await store.Ingest(collector,kimi,duplicateChat with {Id="same-b",Title="Второй дубликат"});
await store.Ingest(collector,kimi,duplicateChat with {Id="changed-order",Messages=[duplicateChat.Messages[1],duplicateChat.Messages[0]]});
await store.Edit(Ids.Stable("message",duplicateChatA.ToString(),"m1"),new("Рабочая правка вопроса",0));
await store.WorkspaceSetArchived(new([new("chat",duplicateChatB)],true));

var duplicateMemory=new IncomingProfile("Kimi","organization-fixture","memory-a","memory","Оригинал записи для сверки",
    JsonSerializer.SerializeToElement(new {title="Заголовок записи"}));
await store.IngestProfile(collector,kimi,duplicateMemory);
await store.IngestProfile(collector,kimi,duplicateMemory with {Id="memory-b",Kind="instructions",Raw=null});
await store.IngestProfile(collector,kimi,duplicateMemory with {Id="memory-c",Text="Другой оригинал с тем же заголовком"});
var duplicateMemoryA=Ids.Stable("profile","Kimi","organization-fixture","memory-a");
var duplicateMemoryB=Ids.Stable("profile","Kimi","organization-fixture","memory-b");
await store.Edit(duplicateMemoryA,new("Рабочая правка записи",0),true);

var matchingAttachments=new List<Guid>();
for(var copy=0;copy<25;copy++)
    matchingAttachments.Add(await store.PutFile(collector,mid,"inventory-"+copy,"inventory-"+copy+".txt","text/plain",new MemoryStream(sourceBytes)));
var differentAttachment=await store.PutFile(collector,mid,"same-name","inventory-0.txt","text/plain",new MemoryStream(bytes));
var scanAgain=await store.InventoryForOrganization(CancellationToken.None);
var duplicateTotals=scanAgain.GetProperty("inventory").GetProperty("duplicates");
Task<JsonElement> DuplicatePage(string kind,int offset=0,string? signature=null)
    =>store.OrganizationDuplicates(kind,offset,signature,CancellationToken.None);
var duplicateFiles=await DuplicatePage("files");
var duplicateChats=await DuplicatePage("chats");
var duplicateMemories=await DuplicatePage("memory");
Assert(duplicateFiles.GetProperty("total").GetInt64()==duplicateTotals.GetProperty("fileHashes").GetInt64() &&
    duplicateChats.GetProperty("total").GetInt64()==duplicateTotals.GetProperty("chatGroups").GetInt64() &&
    duplicateMemories.GetProperty("total").GetInt64()==duplicateTotals.GetProperty("memoryGroups").GetInt64(),
    "поштучный обзор мастера и счётчики используют одинаковые правила");
var fileGroup=duplicateFiles.GetProperty("groups").EnumerateArray().Single(row=>row.GetProperty("signature").GetString()==Ids.Hash("Project original preserved"));
var fileSignature=fileGroup.GetProperty("signature").GetString();
var firstMembers=await DuplicatePage("files",0,fileSignature);
var lastMembers=await DuplicatePage("files",firstMembers.GetProperty("limit").GetInt32(),fileSignature);
var listedFiles=firstMembers.GetProperty("groups")[0].GetProperty("items").EnumerateArray()
    .Concat(lastMembers.GetProperty("groups")[0].GetProperty("items").EnumerateArray()).ToArray();
Assert(fileGroup.GetProperty("items").GetArrayLength()==4 && listedFiles.Length==26 &&
    listedFiles.Select(item=>item.GetProperty("id").GetGuid()).ToHashSet().SetEquals(matchingAttachments.Append(sourceOriginal)) &&
    listedFiles.Single(item=>item.GetProperty("entity").GetString()=="source").GetProperty("name").GetString()=="context.txt" &&
    !listedFiles.Any(item=>item.GetProperty("id").GetGuid()==differentAttachment),
    "группа файлов показывает все вложения и исходную выгрузку по страницам, совпадение имён недостаточно");
var chatMembers=duplicateChats.GetProperty("groups").EnumerateArray().Select(row=>row.GetProperty("items").EnumerateArray().ToArray())
    .Single(items=>items.Any(item=>item.GetProperty("id").GetGuid()==duplicateChatA));
Assert(chatMembers.Select(item=>item.GetProperty("id").GetGuid()).ToHashSet().SetEquals([duplicateChatA,duplicateChatB]) &&
    chatMembers.Single(item=>item.GetProperty("id").GetGuid()==duplicateChatB).GetProperty("archived").GetBoolean(),
    "группа чатов использует последовательность оригиналов и показывает архивный экземпляр");
var memoryMembers=duplicateMemories.GetProperty("groups").EnumerateArray().Select(row=>row.GetProperty("items").EnumerateArray().ToArray())
    .Single(items=>items.Any(item=>item.GetProperty("id").GetGuid()==duplicateMemoryA));
Assert(memoryMembers.Select(item=>item.GetProperty("id").GetGuid()).ToHashSet().SetEquals([duplicateMemoryA,duplicateMemoryB]) &&
    memoryMembers.All(item=>item.GetProperty("excerpt").GetString()==duplicateMemory.Text),
    "группа памяти включает инструкции и показывает исходный текст при наличии рабочих правок");
const string chatTask=ArchiveStore.ChatClassificationTask;
const string classSource="Chat classification fixtures";
Task<Guid> CategoryChat(string key,Guid collection, params IncomingMessage[] messages) => store.Ingest(ArchiveStore.Human,collection,
    new(classSource,"organization-fixture",key,key,null,null,[..messages]));
var firstChat=await CategoryChat("Short excerpts",kimi,
    new("start","user","Начало разрешённого разговора"), new("assistant","assistant","Фрагмент ответа"),
    new("middle","user","Тема в середине переписки"), new("tool","tool","Технический текст"),
    new("penultimate","assistant","Предпоследняя реплика"), new("last","user","Последняя реплика"));
var manualChat=await CategoryChat("Manual precedence",kimi,new IncomingMessage("m","user","Ручной выбор"));
var revokedChat=await CategoryChat("Revoked access",kimi,new IncomingMessage("m","user","Отозванный доступ"));
var blockedChat=await CategoryChat("Blocked",kimi,new IncomingMessage("m","user","Недоступный чат"));
await store.Toggle(blockedChat,false);
var archivedChat=await CategoryChat("Archived",kimi,new IncomingMessage("m","user","Архивный чат"));
await store.WorkspaceSetArchived(new([new("chat",archivedChat)],true));
await CategoryChat("Another collection",claude,new IncomingMessage("m","user","Другой набор"));
await CategoryChat("Technical only",kimi,new IncomingMessage("m","tool","Только техническое сообщение"));
var clearedChat=await CategoryChat("Intentionally uncategorized",kimi,new IncomingMessage("m","user","Категория убрана владельцем"));
await store.WorkspaceCategorizeChat(clearedChat,"personal");
await store.WorkspaceCategorizeChat(clearedChat,null);
var chatModelId=await llm.Save(null,modelEdit with {Sources=[classSource],Types=["chat","file","memory"],Tasks=[chatTask]});
var chatModel=await llm.Get(chatModelId);
var chatScope=chatModel.Only("chat");
Assert(await store.ModelJobCount(chatScope,chatTask)==3,
    "мастер считает по одному элементу на чат и исключает закрытые, архивные, технические и размеченные чаты");
var chatJobId=await store.StartWizardJob(chatScope,chatTask);
Assert(await store.StartWizardJob(chatScope,chatTask)==chatJobId &&
    (await store.OrganizationWizard()).GetProperty("jobs").EnumerateArray().Any(job=>job.GetProperty("id").GetGuid()==chatJobId),
    "мастер сохраняет отдельную задачу классификации чатов");
var chatJob=await store.TakeModelJob()??throw new InvalidOperationException("Expected a chat classification job");
var seenChats=new HashSet<Guid>();
for (var index=0;index<chatJob.Total;index++)
{
    var batch=await store.ModelJobBatch(chatScope,chatJob);
    var item=batch.Single();
    seenChats.Add(item.Id);
    if(item.Id==firstChat)
        Assert(item.Text!.Contains("Начало разрешённого разговора") && item.Text.Contains("Последняя реплика") &&
            item.Text.Contains("Тема в середине переписки") && !item.Text.Contains("Технический текст"),
            "задача берёт ограниченную выборку одного чата и исключает технические сообщения");
    var evidence=new ModelEvidence(item.Id,item.Entity,item.Name!,item.Source!,"",item.ChatId);
    await store.FinishModelBatch(chatJob,batch,item.Position,new("development","Искусственное предложение",[evidence],"development"),1);
    if(index!=0)continue;
    await store.PauseInterruptedModelJobs();
    await store.ModelJobControl(chatJob.Id,"resume");
    chatJob=await store.TakeModelJob()??throw new InvalidOperationException("Expected a resumed chat classification job");
    Assert(chatJob.Progress==1,"классификация чатов продолжает работу с сохранённой позиции");
}
Assert(seenChats.SetEquals([firstChat,manualChat,revokedChat]) && await store.ModelJobCount(chatScope,chatTask)==0,
    "обработанные чаты пропускаются при следующей оценке");
var proposals=await store.ModelFindings(chatTask,0,chatJobId);
Guid Proposal(Guid chat) => proposals.Single(row=>row.GetProperty("items")[0].GetProperty("id").GetGuid()==chat).GetProperty("id").GetGuid();
async Task<string?> ChatCategory(ArchiveStore db,Guid chat) => (await db.WorkspaceChat(chat,0,null,null,CancellationToken.None))?
    .GetProperty("chat").GetProperty("category").GetString();
Assert(await ChatCategory(store,firstChat) is null && proposals.Length==3,"предложения чатов ждут действий владельца");
await store.WorkspaceCategorizeChat(manualChat,"creative");
var manualChoicePreserved=false;
try { await store.ResolveModelFinding(Proposal(manualChat),true,llm,CancellationToken.None); }
catch(InvalidOperationException) { manualChoicePreserved=true; }
Assert(manualChoicePreserved && await ChatCategory(store,manualChat)=="creative","предложение не изменяет категорию, выбранную владельцем");
await store.Toggle(revokedChat,false);
var revokedChoiceRejected=false;
try { await store.ResolveModelFinding(Proposal(revokedChat),true,llm,CancellationToken.None); }
catch(InvalidOperationException) { revokedChoiceRejected=true; }
Assert(revokedChoiceRejected && await ChatCategory(store,revokedChat) is null,"отзыв доступа останавливает применение ожидающего предложения");
await store.ResolveModelFinding(Proposal(firstChat),true,llm,CancellationToken.None);
var chatFiltered=await store.WorkspaceItems(new(Section:"chats",ChatCategory:"development",Sort:"name"),CancellationToken.None);
Assert(await ChatCategory(store,firstChat)=="development" &&
    chatFiltered.GetProperty("items")[0].GetProperty("id").GetGuid()==firstChat && chatFiltered.GetProperty("total").GetInt64()==1,
    "принятый результат сохраняется в чате и участвует в фильтре");
var agentCannotReadChatCategories=false;
await using(var agentSession=await store.Open(agent))
{
    try { await agentSession.Scalar<long>("SELECT count(*) FROM archive.chat_categories"); }
    catch(PostgresException exception) when(exception.SqlState=="42501") { agentCannotReadChatCategories=true; }
}
Assert(agentCannotReadChatCategories,"PostgreSQL не выдаёт категории внешнему агенту");
var loop=System.Net.IPAddress.Loopback;
var imageBuilder=Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder([]);
imageBuilder.WebHost.UseUrls("http://127.0.0.1:0");
await using(var imageService=imageBuilder.Build())
{
    var sent=0;
    imageService.MapPost("/v1/chat/completions",(JsonElement payload)=>
    {
        var image=payload.GetProperty("messages")[1].GetProperty("content")[0].GetProperty("image_url").GetProperty("url").GetString();
        if(image?.StartsWith("data:image/png;base64,")!=true)return Microsoft.AspNetCore.Http.Results.BadRequest();
        Interlocked.Increment(ref sent);
        return Microsoft.AspNetCore.Http.Results.Json(new {choices=new[]{new {message=new {content="Описание искусственного изображения"}}},
            usage=new {prompt_tokens=22,completion_tokens=8}});
    });
    await imageService.StartAsync();
    await store.Toggle(visionChat,true);
    await llm.Save(visionModelId,modelEdit with {Endpoint=imageService.Urls.Single()+"/v1/",Sources=["Vision fixture"],Types=["file"],Tasks=["vision"]});
    visionModel=await llm.Get(visionModelId);
    using var modelWork=new ModelWork(llm,store);
    var queue=new ModelQueue(store,llm,modelWork,new WorkspaceThumbnails(store,root));
    var schedule=await queue.SaveSchedule(new(visionModelId,"vision",15,1,true,visionModel.ReviewStamp));
    await using(var db=await store.Open(ArchiveStore.Human))
    {
        await db.Exec("UPDATE archive.model_schedules SET next_at=now()-interval '1 second' WHERE id=$1",schedule);
        await db.Commit();
    }
    using var run=new CancellationTokenSource();
    var worker=queue.Run(run.Token);
    try
    {
        await store.RunModelSchedule((await store.DueModelSchedules()).Single(item=>item.Id==schedule),visionModel);
        for(var attempt=0;attempt<80 && (await store.ModelFindings("vision",0)).Length==0;attempt++)await Task.Delay(100);
        var description=(await store.ModelFindings("vision",0)).Single();
        Assert(sent==1 && description.GetProperty("description").GetString()=="Описание искусственного изображения" &&
            await store.ModelJobCount(visionModel,"vision")==0,"фоновый анализ сохраняет результат и повторно не отправляет обработанное изображение");
    }
    finally { run.Cancel();try { await worker; } catch(OperationCanceledException) { } }
    await imageService.StopAsync();
}
const string categoryPreference="chat.categoryNames";
await store.SaveChatPosition(firstChat,new(Ids.Stable("message",firstChat.ToString(),"start"),12));
var workspacePreferences=new WorkspacePreferences(root);
await workspacePreferences.Update(categoryPreference,JsonSerializer.SerializeToElement(new {development="Инженерия"}));
var backups=new Backups(pg,store,settings,health,workspacePreferences);File.Move(blobPath,blobPath+".fixture-missing");bool missingBackup=false;try{await backups.Create(Path.Combine(root,"backups"));}catch(FileNotFoundException){missingBackup=true;}finally{File.Move(blobPath+".fixture-missing",blobPath);}Assert(missingBackup&&health.Color()=="red","копия с потерянным вложением не объявляется полной");var backup=await backups.Create(Path.Combine(root,"backups"));
Assert(File.Exists(Path.Combine(backup,"archive.dump")) && File.Exists(Path.Combine(backup,"blobs",Ids.Hash("File preserved"))),"резервная копия включает базу и настоящий файл");
var backupDirectory=Path.GetDirectoryName(backup)!;
    var manifest=await BackupManifest.Read(backup);
    Assert(manifest.PortableSettings is not null && manifest.Contents().Any(entry=>entry.File=="settings-portable.json"),
        "манифест резервной копии включает переносимые настройки");
var expiredAt=DateTimeOffset.UtcNow.AddDays(-40);
async Task<string> OldBackup(string suffix,Guid? owner,bool extra=false,bool incomplete=false)
{
    var directory=Path.Combine(backupDirectory,$"archive-{expiredAt:yyyyMMdd-HHmmss}-{suffix}"+(incomplete?".incomplete":""));
    Directory.CreateDirectory(Path.Combine(directory,"blobs"));
    foreach(var item in manifest.Contents()) File.Copy(Path.Combine(backup,item.File),Path.Combine(directory,item.File));
    if(manifest.PortableSettings is null)
        File.Copy(Path.Combine(backup,"settings-portable.json"),Path.Combine(directory,"settings-portable.json"));
    await File.WriteAllTextAsync(Path.Combine(directory,"manifest.json"),JsonSerializer.Serialize(manifest with {Created=expiredAt,BackupSetId=owner},Settings.Json));
    if(extra)await File.WriteAllTextAsync(Path.Combine(directory,"other.txt"),"fixture");
    return directory;
}
var expired=await OldBackup("a00001",settings.BackupSetId);
var foreignBackup=await OldBackup("a00002",Guid.NewGuid());
var previousFormat=await OldBackup("a00003",null);
var foreignContent=await OldBackup("a00004",settings.BackupSetId,true);
var interrupted=await OldBackup("a00005",settings.BackupSetId,incomplete:true);
await backups.Create(backupDirectory);
Assert(Directory.Exists(expired)&&settings.BackupRetentionDays==0,"нулевой срок хранит копии бессрочно");
settings.BackupRetentionDays=30;
var retained=await backups.Create(backupDirectory);
Assert(!Directory.Exists(expired)&&Directory.Exists(retained)&&Directory.Exists(backup),"истечение применяется к копиям этого архива после сохранения новой");
Assert(new[]{foreignBackup,previousFormat,foreignContent,interrupted}.All(Directory.Exists)&&!Backups.IsListed(interrupted),
    "чужие, неразмеченные, неполные копии и каталоги с дополнительными файлами сохраняются");
var lowSpace=false;
try { StorageLocation.CheckCapacity(10*1024*1024,30*1024*1024); } catch(InvalidOperationException) { lowSpace=true; }
StorageLocation.CheckCapacity(100*1024*1024,30*1024*1024);
Assert(lowSpace,"нехватка свободного места останавливает перенос до копирования");
var poisoned=await OldBackup("a00006",Guid.NewGuid());
await File.AppendAllTextAsync(Path.Combine(poisoned,"archive.dump"),"fixture damage");
var rejected=Path.Combine(root,"rejected");var rejectedSettings=Settings.Load(rejected);
await using(var rejectedPg=new PostgresRuntime(rejected,bin,rejectedSettings,rejectedSettings.Secrets()))
{
    var badBackup=false;try { await rejectedPg.Start(poisoned); } catch(InvalidDataException) { badBackup=true; }
    Assert(badBackup&&!Directory.Exists(Path.Combine(rejected,"database")),"повреждённая копия отклоняется до инициализации PostgreSQL");
}
await File.WriteAllTextAsync(Path.Combine(backup,"blobs","ignore-me"),"unlisted fixture file");
var restoredRoot=Path.Combine(root,"restored");var restoredSettings=Settings.Load(restoredRoot);
await using(var restoredPg=new PostgresRuntime(restoredRoot,bin,restoredSettings,restoredSettings.Secrets()))
{
    await restoredPg.Start(backup);await using var restoredStore=new ArchiveStore(restoredPg,restoredRoot);
    Assert(restoredSettings.CodexRoot==settings.CodexRoot && restoredSettings.BackupDirectory==settings.BackupDirectory,
        "восстановление применяет переносимые настройки вместе с архивом");
    Assert((await restoredStore.Chat(ArchiveStore.Human,codexId))!.Value.GetProperty("messages").GetArrayLength()==3,"восстановление возвращает полную историю Codex");
    Assert(await ChatCategory(restoredStore,firstChat)=="development" && await ChatCategory(restoredStore,manualChat)=="creative",
        "резервная копия восстанавливает принятые и ручные категории чатов");
    Assert((await restoredStore.ReadChatPosition(firstChat))?.Offset==12,"копия восстанавливает сохранённую в PostgreSQL позицию чтения");
    var restoredPreferences=await new WorkspacePreferences(restoredRoot).Read();
    Assert(restoredPreferences[categoryPreference].GetProperty("development").GetString()=="Инженерия",
        "восстановление переносит пользовательское название категории");
    Assert(await restoredStore.Authenticate(profile.Token) is null && (await restoredStore.Profiles()).All(p=>!p.GetProperty("enabled").GetBoolean()),"после восстановления старые модельные ключи отключены");
    Assert((await restoredStore.ModelSchedules()).All(item=>!item.GetProperty("enabled").GetBoolean()),"переносимые копии не активируют расписания автоматически");
    Assert(File.ReadAllBytes(Path.Combine(restoredStore.BlobDirectory,Ids.Hash("File preserved"))).SequenceEqual(bytes)&&
        !File.Exists(Path.Combine(restoredStore.BlobDirectory,"ignore-me")),"восстанавливаются и проверяются только оригиналы из манифеста");
    var resumedCollector=await restoredStore.InternalCollector();await restoredStore.Ingest(resumedCollector,Ids.Stable("collection","Codex"),new("Codex","restored","new-session","После восстановления",null,null,[new("m","user","Запись продолжается")]));
    Assert(await restoredStore.Chat(ArchiveStore.Human,Ids.Stable("chat","Codex","restored","new-session")) is not null&&await restoredStore.Authenticate(profile.Token) is null,"после восстановления локальный сбор продолжается, старые внешние ключи остаются отключены");
}
var identity=AgentLan.CreateIdentity(loop,PostgresRuntime.FreePort());
using(var transport=AgentLan.LoadIdentity(identity,loop,8))
{
    var builder=Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder([]);
    Microsoft.AspNetCore.Hosting.WebHostBuilderKestrelExtensions.UseKestrel(builder.WebHost,transport.Listen);
    await using var tls=builder.Build();
    await tls.StartAsync();
    var pem=System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(transport.CertificatePem);
    using(pem)
    using(var handler=new HttpClientHandler { UseProxy=false, ServerCertificateCustomValidationCallback=(_,cert,_,errors)=>
        cert is not null && transport.Fingerprint==Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(cert.RawData)) &&
        (errors & ~System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors)==0 })
    using(var http=new HttpClient(handler))
    {
        using var response=await http.GetAsync(new Uri(transport.Url));
        Assert(response.StatusCode==System.Net.HttpStatusCode.NotFound && !pem.HasPrivateKey,"Schannel устанавливает HTTPS с сертификатом, выгрузка содержит публичную часть");
    }
    await tls.StopAsync();
}
using(var accessGate=AgentLan.LoadIdentity(identity,System.Net.IPAddress.Parse("192.168.10.8"),24))
{
    var context=new Microsoft.AspNetCore.Http.DefaultHttpContext();
    context.Connection.RemoteIpAddress=System.Net.IPAddress.Parse("192.168.10.2");
    context.Request.Scheme="https";
    context.Request.Host=new("192.168.10.8",identity.Port);
    context.Request.Method="GET";
    context.Request.Path="/api/agent/chats";
    Assert(accessGate.Permits(context),"агентское чтение разрешено по HTTPS из той же подсети");
    context.Connection.RemoteIpAddress=System.Net.IPAddress.Parse("192.168.11.2");
    Assert(!accessGate.Permits(context),"другая подсеть закрыта");
    context.Connection.RemoteIpAddress=System.Net.IPAddress.Parse("192.168.10.2");
    context.Request.Path="/api/session";
    Assert(!accessGate.Permits(context),"вход владельца недоступен через HTTPS агентов");
    context.Request.Method="POST";
    context.Request.Path="/api/agent/ingest/collection";
    Assert(!accessGate.Permits(context),"сетевая запись закрыта");
    context.Request.Path="/api/agent/archive/ticket/read";
    Assert(accessGate.Permits(context),"разовый архивный запрос разрешён через HTTPS");
    context.Request.Headers.Origin="https://example.invalid";
    Assert(!accessGate.Permits(context),"сетевой вход не разрешает межсайтовые запросы");
}
await SearchChecks.Run(store,Assert);
await File.WriteAllTextAsync(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{passed=passed.Count,checks=passed},Settings.Json));Console.WriteLine($"ALL {passed.Count} CHECKS PASSED");
