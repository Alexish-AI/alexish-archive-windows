using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alexish.Archive;

namespace Integration;

// Synthetic checks for AA-090-updates. No PostgreSQL, real archive, real
// installer, certificate, private key or live network endpoint is used. The
// HTTP handler and the signature-verifier callback below are test seams for
// control flow only; they do not create or imitate a signature.
internal static class UpdateChecks
{
    private sealed class RecordingBackend : IHealthBackend
    {
        private readonly List<HealthPersist> changes=new();
        public Task<StoredHealthProblem[]> LoadProblemsAsync(CancellationToken cancel)=>Task.FromResult(Array.Empty<StoredHealthProblem>());
        public Task ApplyAsync(HealthPersist change,CancellationToken cancel){lock(changes)changes.Add(change);return Task.CompletedTask;}
        public int EventCount(){lock(changes)return changes.Count(item=>item.Event is not null);}
        public HealthEvent LastEvent(){lock(changes)return changes.Last(item=>item.Event is not null).Event!;}
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; }=new();
        public Func<HttpRequestMessage,HttpResponseMessage> Respond { get; set; }=_=>new HttpResponseMessage(HttpStatusCode.NotFound);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            lock(Requests)Requests.Add(request.RequestUri!.ToString());
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Respond(request));
        }
    }

    private sealed class UnknownLengthContent : HttpContent
    {
        private readonly byte[] data;
        public UnknownLengthContent(byte[] data){this.data=data;}
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>stream.WriteAsync(data,0,data.Length);
        protected override bool TryComputeLength(out long length){length=0;return false;}
    }

    private static async Task<bool> Until(Func<bool> condition,int timeoutMilliseconds=5000)
    {
        var deadline=DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while(DateTime.UtcNow<deadline)
        {
            if(condition())return true;
            await Task.Delay(10);
        }
        return condition();
    }

    private static async Task<Exception?> Error(Func<Task> action)
    {
        try{await action();return null;}
        catch(Exception error){return error;}
    }

    private static string Hash(byte[] data)=>Convert.ToHexStringLower(SHA256.HashData(data));
    private static HttpResponseMessage Json(string text)=>new(HttpStatusCode.OK){Content=new StringContent(text,Encoding.UTF8,"application/json")};
    private static string Manifest(string version,long size,string sha,string extras="")=>
        "{\"version\":\""+version+"\",\"size\":"+size+",\"sha256\":\""+sha+"\""+extras+"}";
    private static UpdateChannelPolicy TestPolicy(string url="https://updates.fixture.invalid/releases/")=>
        new(new Uri(url),Enumerable.Repeat((byte)0x5A,32).ToArray(),new[]{new string('a',64)});

    public static async Task Run(string? scratchRoot,Action<bool,string> check)
    {
        var parent=Path.GetFullPath(scratchRoot??Path.GetTempPath());
        Directory.CreateDirectory(parent);
        var work=Path.Combine(parent,"update-checks-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            // 1. Legacy settings keep every previous value and load the new
            // opt-in fields with safe defaults.
            var legacyRoot=Path.Combine(work,"legacy");
            Directory.CreateDirectory(legacyRoot);
            var setId=Guid.NewGuid();
            File.WriteAllText(Path.Combine(legacyRoot,"settings.json"),$$"""
            {
              "format": 1, "databasePort": 54321, "webPort": 0, "setupComplete": true,
              "autostart": true, "openOnStartup": true, "collectionPaused": true,
              "notifyProblems": false, "notifyBackups": false, "language": "en",
              "backupIntervalHours": 12, "backupRetentionDays": 7, "backupEnabled": true,
              "backupDecisionRevision": 5, "dialogPaths": { "installers": "D:\\LegacyInstallers" },
              "backupSetId": "{{setId}}", "codexRoot": "D:\\LegacyCodex", "backupDirectory": "D:\\LegacyBackups",
              "protectedSecrets": "", "extensionOrigins": ["chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"]
            }
            """);
            var legacy=Settings.Load(legacyRoot);
            check(legacy.Language=="en"&&legacy.BackupDirectory==@"D:\LegacyBackups"&&legacy.BackupIntervalHours==12&&
                  legacy.BackupRetentionDays==7&&legacy.BackupEnabled&&!legacy.NotifyProblems&&!legacy.NotifyBackups&&
                  legacy.DialogPaths["installers"]==@"D:\LegacyInstallers"&&legacy.CodexRoot==@"D:\LegacyCodex"&&
                  legacy.BackupSetId==setId&&legacy.SetupComplete&&legacy.CollectionPaused&&legacy.Autostart&&
                  legacy.ExtensionOrigins.Length==1&&legacy.DatabasePort==54321,
                  "прежние поля старого settings.json сохранены при загрузке");
            check(legacy.UpdateDirectory is null&&!legacy.UpdateCheckEnabled&&legacy.UpdateCheckIntervalHours==24&&
                  !legacy.UpdateNetworkEnabled,"новые поля обновлений по умолчанию выключены, интервал 24 часа");
            legacy.Save(legacyRoot);
            var legacyReloaded=Settings.Load(legacyRoot);
            check(legacyReloaded.Language=="en"&&legacyReloaded.BackupDirectory==@"D:\LegacyBackups"&&
                  legacyReloaded.BackupIntervalHours==12&&legacyReloaded.DialogPaths["installers"]==@"D:\LegacyInstallers"&&
                  legacyReloaded.BackupSetId==setId&&legacyReloaded.UpdateDirectory is null&&
                  !legacyReloaded.UpdateCheckEnabled&&legacyReloaded.UpdateCheckIntervalHours==24,
                  "после сохранения старые настройки и безопасные умолчания обновлений не изменились");

            // 2. Explicit local check, remembered folder, readable journal
            // entries and preservation of unrelated settings.
            var dataRoot=Path.Combine(work,"archive");
            var settings=Settings.Load(dataRoot);
            settings.Language="en";settings.BackupDirectory=@"D:\ExistingBackups";settings.BackupIntervalHours=12;
            settings.BackupRetentionDays=9;settings.NotifyProblems=false;settings.NotifyBackups=false;
            settings.CodexRoot=@"D:\ExistingCodex";settings.DialogPaths["installers"]=@"D:\DialogInstallers";settings.Save(dataRoot);
            var health=new Health();
            var backend=new RecordingBackend();
            await health.InitializeAsync(backend,CancellationToken.None);
            var fixedNow=new DateTimeOffset(2026,12,22,10,30,0,TimeSpan.Zero);
            var service=new UpdateService(dataRoot,settings,health,"0.8.2",()=>fixedNow,UpdateChannelPolicy.Production,null,Path.Combine(work,"downloads"));
            var installers=Path.Combine(work,"Installers");
            Directory.CreateDirectory(installers);
            foreach(var name in new[]{"Alexish-Archive-0.8.2-setup.exe","Alexish-Archive-0.9.0-alpha.2-setup.exe",
                "Alexish-Archive-0.9.0-alpha.12-setup.exe","Alexish-Archive-9.0.0-invalid..label-setup.exe",
                "Alexish-Archive-1.0.0-setup.exe.bak","Notes.txt"})
                File.WriteAllText(Path.Combine(installers,name),"synthetic installer name fixture");
            var fullInstallers=Path.GetFullPath(installers);
            var newer=service.Check(installers);
            check(newer.Status=="newer"&&newer.Version=="0.9.0-alpha.12"&&newer.Newer&&
                  newer.Directory==fullInstallers&&newer.CheckedAt==fixedNow,
                  "явная проверка находит самый новый локальный установщик по версии в имени");
            check(settings.UpdateDirectory==fullInstallers,
                  "выбранная папка установщиков запоминается в настройках");
            check(await Until(()=>backend.EventCount()==1)&&backend.LastEvent().Key=="update-check"&&
                  backend.LastEvent().Severity=="info"&&backend.LastEvent().Event=="completed"&&
                  backend.LastEvent().Text.Contains("0.9.0-alpha.12")&&backend.LastEvent().Route=="about",
                  "результат проверки с версией понятно записан в журнал");
            var disk=Settings.Load(dataRoot);
            check(settings.Language=="en"&&settings.BackupDirectory==@"D:\ExistingBackups"&&settings.BackupIntervalHours==12&&
                  settings.BackupRetentionDays==9&&!settings.NotifyProblems&&!settings.NotifyBackups&&
                  settings.CodexRoot==@"D:\ExistingCodex"&&settings.DialogPaths["installers"]==@"D:\DialogInstallers"&&
                  disk.Language=="en"&&disk.BackupDirectory==@"D:\ExistingBackups"&&disk.BackupIntervalHours==12&&
                  disk.DialogPaths["installers"]==@"D:\DialogInstallers"&&disk.UpdateDirectory==fullInstallers,
                  "запоминание папки не перезаписывает прежние настройки ни в памяти, ни на диске");
            var remembered=service.Check(null);
            check(remembered.Status=="newer"&&remembered.Version=="0.9.0-alpha.12"&&remembered.Directory==fullInstallers&&
                  await Until(()=>backend.EventCount()==2),
                  "повторная явная проверка использует запомненную папку без нового пути");
            var empty=Path.Combine(work,"EmptyInstallers");
            Directory.CreateDirectory(empty);
            var none=service.Check(empty);
            check(none.Status=="none"&&none.Version is null&&!none.Newer&&settings.UpdateDirectory==Path.GetFullPath(empty)&&
                  await Until(()=>backend.EventCount()==3&&backend.LastEvent().Text.Contains("не найдено установщиков")),
                  "пустая папка даёт понятный результат и запись в журнале");
            var currentDir=Path.Combine(work,"CurrentInstallers");
            Directory.CreateDirectory(currentDir);
            File.WriteAllText(Path.Combine(currentDir,"Alexish-Archive-0.8.2-setup.exe"),"synthetic current installer name");
            var current=service.Check(currentDir);
            check(current.Status=="current"&&current.Version=="0.8.2"&&!current.Newer&&
                  await Until(()=>backend.EventCount()==4&&backend.LastEvent().Text.Contains("0.8.2")&&
                      backend.LastEvent().Text.Contains("не старее")),
                  "установщик той же версии не считается обновлением и понятно описан в журнале");
            check(ReleaseOrder.FindInstaller(installers)=="0.9.0-alpha.12"&&ReleaseOrder.FindInstaller(empty) is null,
                  "прежняя функция поиска локального установщика продолжает работать без изменений");
            var rememberedBeforeError=settings.UpdateDirectory;
            var invalidError=await Error(()=>{service.Check(Path.Combine(work,"missing-folder"));return Task.CompletedTask;});
            check(invalidError is ArgumentException&&settings.UpdateDirectory==rememberedBeforeError&&
                  await Until(()=>backend.LastEvent().Severity=="yellow"&&backend.LastEvent().Event=="failed"&&
                      backend.LastEvent().Text.Contains("не выполнена")),
                  "недоступная папка не заменяет запомненную, а ошибка понятно попадает в журнал");
            var relativeError=await Error(()=>{service.Check("relative");return Task.CompletedTask;});
            check(relativeError is ArgumentException&&settings.UpdateDirectory==rememberedBeforeError,
                  "относительный путь отклоняется и не запоминается");

            // 3. Schedule preferences: validation, explicit consent, defaults
            // and refusal of an unavailable network channel.
            var scheduleChanges=0;
            service.ScheduleChanged=()=>scheduleChanges++;
            var snapshotBefore=SettingsPersistence.Serialize(settings);
            var zero=await Error(()=>{service.SavePreferences(new UpdateSettingsEdit(installers,true,0,false));return Task.CompletedTask;});
            var huge=await Error(()=>{service.SavePreferences(new UpdateSettingsEdit(installers,true,721,false));return Task.CompletedTask;});
            var incomplete=await Error(()=>{service.SavePreferences(new UpdateSettingsEdit(installers,null,24,false));return Task.CompletedTask;});
            check(zero is ArgumentException&&huge is ArgumentException&&incomplete is ArgumentException&&
                  SettingsPersistence.Serialize(settings)==snapshotBefore&&scheduleChanges==0,
                  "недопустимый интервал или неполные параметры расписания отклоняются без частичных изменений");
            service.SavePreferences(new UpdateSettingsEdit(null,false,24,false));
            check(settings.UpdateDirectory is null&&!settings.UpdateCheckEnabled,"очистка папки сохраняется при выключенном расписании");
            var needsFolder=await Error(()=>{service.SavePreferences(new UpdateSettingsEdit(null,true,24,false));return Task.CompletedTask;});
            check(needsFolder is ArgumentException&&!settings.UpdateCheckEnabled,
                  "расписание нельзя включить без запомненной папки");
            var changesBeforeValid=scheduleChanges;
            service.SavePreferences(new UpdateSettingsEdit(installers,true,6,false));
            var savedDisk=Settings.Load(dataRoot);
            check(settings.UpdateDirectory==fullInstallers&&settings.UpdateCheckEnabled&&settings.UpdateCheckIntervalHours==6&&
                  !settings.UpdateNetworkEnabled&&scheduleChanges==changesBeforeValid+1&&savedDisk.UpdateCheckEnabled&&
                  savedDisk.UpdateCheckIntervalHours==6&&savedDisk.UpdateDirectory==fullInstallers&&savedDisk.Language=="en"&&
                  savedDisk.BackupIntervalHours==12&&savedDisk.DialogPaths["installers"]==@"D:\DialogInstallers",
                  "добровольное расписание и интервал сохраняются вместе с прежними настройками");
            var view=service.View();
            check(!view.NetworkAvailable&&!view.NetworkEnabled&&view.CurrentVersion=="0.8.2"&&view.IntervalHours==6&&
                  view.CheckEnabled&&view.Directory==fullInstallers,
                  "состояние проверки честно сообщает, что сетевой канал не настроен");
            var unavailable=await Error(()=>{service.SavePreferences(new UpdateSettingsEdit(installers,true,6,true));return Task.CompletedTask;});
            check(unavailable is InvalidOperationException&&!settings.UpdateNetworkEnabled&&settings.UpdateCheckIntervalHours==6,
                  "включить ненастроенный сетевой канал нельзя, его настройка не сохраняется");
            var networkOff=await Error(()=>service.CheckNetworkAsync(CancellationToken.None));
            check(networkOff is InvalidOperationException,"сетевая проверка без явного согласия и настроенного доверия не выполняется");

            // 4. Scheduler: disabled by default, waits one interval after
            // explicit consent, reacts to interval changes, records failures
            // and stops cleanly. A fake delay keeps the test deterministic.
            var scheduleRoot=Path.Combine(work,"schedule-archive");
            var scheduleSettings=Settings.Load(scheduleRoot);
            scheduleSettings.Save(scheduleRoot);
            var scheduleHealth=new Health();
            var scheduleBackend=new RecordingBackend();
            await scheduleHealth.InitializeAsync(scheduleBackend,CancellationToken.None);
            var scheduleService=new UpdateService(scheduleRoot,scheduleSettings,scheduleHealth,"0.8.2",()=>fixedNow,
                UpdateChannelPolicy.Production,null,Path.Combine(work,"schedule-downloads"));
            var scheduleInstallers=Path.Combine(work,"ScheduleInstallers");
            Directory.CreateDirectory(scheduleInstallers);
            File.WriteAllText(Path.Combine(scheduleInstallers,"Alexish-Archive-0.9.0-alpha.12-setup.exe"),"synthetic schedule installer name");
            var waits=new List<(TimeSpan Interval,TaskCompletionSource Signal)>();
            var waitsGate=new object();
            Task FakeDelay(TimeSpan interval,CancellationToken cancel)
            {
                var signal=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                lock(waitsGate)waits.Add((interval,signal));
                cancel.Register(()=>signal.TrySetCanceled(cancel));
                return signal.Task;
            }
            int WaitCount(){lock(waitsGate)return waits.Count;}
            (TimeSpan Interval,TaskCompletionSource Signal) WaitAt(int index){lock(waitsGate)return waits[index];}
            var monitor=new UpdateMonitor(scheduleService,FakeDelay);
            scheduleService.ScheduleChanged=monitor.Signal;
            using var scheduleCancel=new CancellationTokenSource();
            var monitorTask=monitor.Run(scheduleCancel.Token);
            await Task.Delay(50);
            check(WaitCount()==0&&scheduleBackend.EventCount()==0,
                  "выключенное расписание не создаёт ожидание и не выполняет проверки");
            scheduleService.SavePreferences(new UpdateSettingsEdit(scheduleInstallers,true,6,false));
            check(await Until(()=>WaitCount()==1)&&WaitAt(0).Interval==TimeSpan.FromHours(6)&&scheduleBackend.EventCount()==0,
                  "после добровольного включения расписание сначала ждёт интервал, а не проверяет сразу");
            WaitAt(0).Signal.TrySetResult();
            check(await Until(()=>WaitCount()==2)&&scheduleBackend.EventCount()==1&&
                  scheduleBackend.LastEvent().Text.Contains("0.9.0-alpha.12"),
                  "по истечении интервала расписание выполняет проверку и пишет результат в журнал");
            scheduleService.SavePreferences(new UpdateSettingsEdit(scheduleInstallers,true,2,false));
            check(await Until(()=>WaitCount()>=3)&&WaitAt(WaitCount()-1).Interval==TimeSpan.FromHours(2)&&
                  scheduleBackend.EventCount()==1,
                  "изменение интервала прерывает прежнее ожидание и не запускает лишнюю проверку");
            Directory.Delete(scheduleInstallers,true);
            WaitAt(WaitCount()-1).Signal.TrySetResult();
            check(await Until(()=>WaitCount()>=4&&scheduleBackend.EventCount()==2&&
                  scheduleBackend.LastEvent().Severity=="yellow"&&scheduleBackend.LastEvent().Text.Contains("не выполнена")),
                  "ошибка плановой проверки понятно записывается в журнал, а расписание продолжает работать");
            var waitsBeforeDisable=WaitCount();
            scheduleService.SavePreferences(new UpdateSettingsEdit(null,false,24,false));
            await Task.Delay(80);
            check(WaitCount()==waitsBeforeDisable&&scheduleBackend.EventCount()==2,
                  "отключение расписания убирает ожидание и не запускает новых проверок");
            scheduleCancel.Cancel();
            var finished=await Task.WhenAny(monitorTask,Task.Delay(3000));
            check(finished==monitorTask,"расписание корректно завершается при остановке архива");

            // 5. Network channel: unconfigured/disabled by default, strict
            // policy and manifest validation, bounded download, size/hash and
            // signature gate before any offer. All HTTP responses are stubs.
            var policy=TestPolicy();
            check(!UpdateChannelPolicy.Production.Configured&&UpdateChannelPolicy.Production.BaseUri is null&&
                  UpdateChannelPolicy.Production.TlsSpkiSha256 is null&&UpdateChannelPolicy.Production.SignerSpkiSha256.Length==0,
                  "рабочая политика сетевого канала пуста: источник и доверенные ключи не настроены");
            check(policy.Configured&&
                  !new UpdateChannelPolicy(new Uri("http://updates.fixture.invalid/releases/"),policy.TlsSpkiSha256,policy.SignerSpkiSha256).Configured&&
                  !new UpdateChannelPolicy(new Uri("https://updates.fixture.invalid/releases"),policy.TlsSpkiSha256,policy.SignerSpkiSha256).Configured&&
                  !new UpdateChannelPolicy(policy.BaseUri,new byte[31],policy.SignerSpkiSha256).Configured&&
                  !new UpdateChannelPolicy(policy.BaseUri,policy.TlsSpkiSha256,[]).Configured&&
                  !new UpdateChannelPolicy(policy.BaseUri,policy.TlsSpkiSha256,["not-a-key"]).Configured,
                  "политика сетевого канала требует HTTPS-каталог, 32-байтный TLS-пин и SHA-256 публичного ключа подписанта");
            var unusedStub=new StubHandler();
            var refused=false;
            try{_=new UpdateChannel(UpdateChannelPolicy.Production,unusedStub,(_,_)=>true);}catch(InvalidOperationException){refused=true;}
            check(refused&&unusedStub.Requests.Count==0,"ненастроенный сетевой канал отказывает до любого HTTP-запроса");
            var unsigned=Path.Combine(work,"synthetic-unsigned.bin");
            File.WriteAllText(unsigned,"this is not a signed PE file");
            check(!AuthenticodeVerifier.IsTrusted(unsigned,policy)&&
                  !AuthenticodeVerifier.IsTrusted(Path.Combine(work,"missing-installer.exe"),policy),
                  "штатная проверка WinVerifyTrust отклоняет неподписанный и отсутствующий синтетический файл");

            var body=Encoding.UTF8.GetBytes("synthetic installer payload v9.0.0");
            var currentStub=new StubHandler();
            var currentManifest=Encoding.UTF8.GetBytes(Manifest("0.8.2",body.Length,Hash(body)));
            currentStub.Respond=request=>request.RequestUri!.AbsolutePath.EndsWith("/latest.json",StringComparison.Ordinal)
                ?Json(Encoding.UTF8.GetString(currentManifest)):new HttpResponseMessage(HttpStatusCode.NotFound);
            var verifiedCalls=0;
            var currentChannel=new UpdateChannel(policy,currentStub,(_,_)=>{verifiedCalls++;return true;});
            var currentDest=Path.Combine(work,"downloads-current");
            var currentOutcome=await currentChannel.CheckAsync("0.8.2",currentDest,CancellationToken.None);
            check(currentOutcome.Status=="current"&&currentOutcome.Version=="0.8.2"&&currentOutcome.InstallerPath is null&&
                  currentStub.Requests.Count==1&&currentStub.Requests[0]=="https://updates.fixture.invalid/releases/latest.json"&&
                  verifiedCalls==0&&!Directory.Exists(currentDest),
                  "манифест с той же версией не скачивается, установщик не предлагается и подпись не запрашивается");

            var offerBody=Encoding.UTF8.GetBytes("synthetic installer payload v9.0.0 for offer");
            var offerStub=new StubHandler();
            offerStub.Respond=request=>request.RequestUri!.AbsolutePath.EndsWith("/latest.json",StringComparison.Ordinal)
                ?Json(Manifest("9.0.0",offerBody.Length,Hash(offerBody).ToUpperInvariant(),
                    ",\"url\":\"https://evil.invalid/other.exe\",\"publicKey\":\"manifest-key-must-be-ignored\",\"certificate\":\"bogus\""))
                :new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(offerBody)};
            var checkedPath="";UpdateChannelPolicy? checkedPolicy=null;
            var offerChannel=new UpdateChannel(policy,offerStub,(path,seen)=>{checkedPath=path;checkedPolicy=seen;return true;});
            var offerDest=Path.Combine(work,"downloads-offer");
            var offer=await offerChannel.CheckAsync("0.8.2",offerDest,CancellationToken.None);
            check(offer.Status=="newer"&&offer.Version=="9.0.0"&&offer.Size==offerBody.Length&&
                  offer.Sha256==Hash(offerBody)&&offer.InstallerPath is string offeredFile&&File.Exists(offeredFile)&&
                  File.ReadAllBytes(offeredFile).SequenceEqual(offerBody)&&
                  checkedPath.StartsWith(offeredFile+".part-",StringComparison.Ordinal)&&checkedPolicy==policy&&
                  checkedPolicy.SignerSpkiSha256.SequenceEqual(policy.SignerSpkiSha256)&&offerStub.Requests.Count==2&&
                  offerStub.Requests.All(uri=>uri.StartsWith("https://updates.fixture.invalid/releases/",StringComparison.Ordinal))&&
                  Directory.GetFiles(offerDest).Length==1,
                  "новый манифест проверяет размер и SHA-256, игнорирует ключи/URL из манифеста и отдаёт файл только после проверки подписи");

            async Task<bool> Rejected(StubHandler stub,UpdateChannelPolicy testPolicy,string destination,Func<Task> action,
                Type expected,int expectedRequests)
            {
                var error=await Error(action);
                return error is not null&&expected.IsInstanceOfType(error)&&stub.Requests.Count==expectedRequests&&
                    (!Directory.Exists(destination)||Directory.GetFiles(destination).Length==0);
            }

            var badSigBody=Encoding.UTF8.GetBytes("synthetic installer payload with rejected signature");
            var badSigStub=new StubHandler();
            badSigStub.Respond=request=>request.RequestUri!.AbsolutePath.EndsWith("/latest.json",StringComparison.Ordinal)
                ?Json(Manifest("9.0.1",badSigBody.Length,Hash(badSigBody))):new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(badSigBody)};
            var sigDest=Path.Combine(work,"downloads-bad-signature");
            var sigChannel=new UpdateChannel(policy,badSigStub,(_,_)=>false);
            check(await Rejected(badSigStub,policy,sigDest,()=>sigChannel.CheckAsync("0.8.2",sigDest,CancellationToken.None),typeof(InvalidDataException),2),
                  "отказ проверки подписи отклоняет установщик, удаляет временный файл и не возвращает предложение");

            var badHashBody=Encoding.UTF8.GetBytes("synthetic installer payload with wrong hash");
            var badHashStub=new StubHandler();
            badHashStub.Respond=request=>request.RequestUri!.AbsolutePath.EndsWith("/latest.json",StringComparison.Ordinal)
                ?Json(Manifest("9.0.2",badHashBody.Length,new string('0',64))):new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(badHashBody)};
            var hashDest=Path.Combine(work,"downloads-bad-hash");
            var hashVerified=0;
            var hashChannel=new UpdateChannel(policy,badHashStub,(_,_)=>{hashVerified++;return true;});
            check(await Rejected(badHashStub,policy,hashDest,()=>hashChannel.CheckAsync("0.8.2",hashDest,CancellationToken.None),typeof(InvalidDataException),2)&&hashVerified==0,
                  "несовпадение SHA-256 отклоняется до проверки подписи и удаляет временный файл");

            var sizeBody=Encoding.UTF8.GetBytes("synthetic installer payload with wrong size");
            var shortStub=new StubHandler();
            shortStub.Respond=request=>request.RequestUri!.AbsolutePath.EndsWith("/latest.json",StringComparison.Ordinal)
                ?Json(Manifest("9.0.3",sizeBody.Length-1,Hash(sizeBody))):new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(sizeBody)};
            var shortDest=Path.Combine(work,"downloads-bad-size");
            var sizeVerified=0;
            var shortChannel=new UpdateChannel(policy,shortStub,(_,_)=>{sizeVerified++;return true;});
            check(await Rejected(shortStub,policy,shortDest,()=>shortChannel.CheckAsync("0.8.2",shortDest,CancellationToken.None),typeof(InvalidDataException),2)&&sizeVerified==0,
                  "несовпадение заявленного размера с Content-Length отклоняется до подписи");
            var growingStub=new StubHandler();
            growingStub.Respond=request=>request.RequestUri!.AbsolutePath.EndsWith("/latest.json",StringComparison.Ordinal)
                ?Json(Manifest("9.0.4",sizeBody.Length-1,Hash(sizeBody))):
                    new HttpResponseMessage(HttpStatusCode.OK){Content=new UnknownLengthContent(sizeBody)};
            var growingDest=Path.Combine(work,"downloads-growing");
            var growingChannel=new UpdateChannel(policy,growingStub,(_,_)=>true);
            check(await Rejected(growingStub,policy,growingDest,()=>growingChannel.CheckAsync("0.8.2",growingDest,CancellationToken.None),typeof(InvalidDataException),2),
                  "поток больше размера из манифеста обрывается при подсчёте байтов");

            var oversizedStub=new StubHandler();
            oversizedStub.Respond=_=>Json(Manifest("9.0.5",UpdateChannelPolicy.MaxInstallerBytes+1,new string('a',64)));
            var oversizedDest=Path.Combine(work,"downloads-oversized");
            var oversizedChannel=new UpdateChannel(policy,oversizedStub,(_,_)=>true);
            check(await Rejected(oversizedStub,policy,oversizedDest,()=>oversizedChannel.CheckAsync("0.8.2",oversizedDest,CancellationToken.None),typeof(InvalidDataException),1),
                  "манифест с размером выше жёсткого предела отклоняется до скачивания установщика");

            var badVersionStub=new StubHandler();
            badVersionStub.Respond=_=>Json(Manifest("../evil",1,new string('a',64)));
            var badVersionDest=Path.Combine(work,"downloads-bad-version");
            var badVersionChannel=new UpdateChannel(policy,badVersionStub,(_,_)=>true);
            check(await Rejected(badVersionStub,policy,badVersionDest,()=>badVersionChannel.CheckAsync("0.8.2",badVersionDest,CancellationToken.None),typeof(InvalidDataException),1),
                  "недопустимая версия в манифесте отклоняется до скачивания");
            var badHashFieldStub=new StubHandler();
            badHashFieldStub.Respond=_=>Json(Manifest("9.0.6",10,"not-a-sha256"));
            var badHashFieldDest=Path.Combine(work,"downloads-bad-hash-field");
            var badHashFieldChannel=new UpdateChannel(policy,badHashFieldStub,(_,_)=>true);
            check(await Rejected(badHashFieldStub,policy,badHashFieldDest,()=>badHashFieldChannel.CheckAsync("0.8.2",badHashFieldDest,CancellationToken.None),typeof(InvalidDataException),1),
                  "некорректная контрольная сумма в манифесте отклоняется до скачивания");
            var malformedStub=new StubHandler();
            malformedStub.Respond=_=>Json("{not json");
            var malformedDest=Path.Combine(work,"downloads-malformed");
            var malformedChannel=new UpdateChannel(policy,malformedStub,(_,_)=>true);
            check(await Rejected(malformedStub,policy,malformedDest,()=>malformedChannel.CheckAsync("0.8.2",malformedDest,CancellationToken.None),typeof(InvalidDataException),1),
                  "повреждённый JSON манифеста отклоняется");
            var bigManifestStub=new StubHandler();
            bigManifestStub.Respond=_=>Json(new string(' ',UpdateChannelPolicy.MaxManifestBytes+10));
            var bigManifestDest=Path.Combine(work,"downloads-big-manifest");
            var bigManifestChannel=new UpdateChannel(policy,bigManifestStub,(_,_)=>true);
            check(await Rejected(bigManifestStub,policy,bigManifestDest,()=>bigManifestChannel.CheckAsync("0.8.2",bigManifestDest,CancellationToken.None),typeof(InvalidDataException),1),
                  "слишком большой манифест отклоняется по пределу байтов");
            var redirectStub=new StubHandler();
            redirectStub.Respond=_=>new HttpResponseMessage(HttpStatusCode.Redirect){Headers={Location=new Uri("https://evil.invalid/latest.json")}};
            var redirectDest=Path.Combine(work,"downloads-redirect");
            var redirectChannel=new UpdateChannel(policy,redirectStub,(_,_)=>true);
            check(await Rejected(redirectStub,policy,redirectDest,()=>redirectChannel.CheckAsync("0.8.2",redirectDest,CancellationToken.None),typeof(HttpRequestException),1),
                  "перенаправление HTTPS-источника отклоняется и не выполняется");
            var missingInstallerStub=new StubHandler();
            missingInstallerStub.Respond=request=>request.RequestUri!.AbsolutePath.EndsWith("/latest.json",StringComparison.Ordinal)
                ?Json(Manifest("9.0.7",body.Length,Hash(body))):new HttpResponseMessage(HttpStatusCode.NotFound);
            var missingInstallerDest=Path.Combine(work,"downloads-missing-installer");
            var missingInstallerChannel=new UpdateChannel(policy,missingInstallerStub,(_,_)=>true);
            check(await Rejected(missingInstallerStub,policy,missingInstallerDest,()=>missingInstallerChannel.CheckAsync("0.8.2",missingInstallerDest,CancellationToken.None),typeof(HttpRequestException),2),
                  "ошибка скачивания установщика не оставляет файл и не вызывает проверку подписи");

            // 6. Explicit network opt-in through UpdateService with a stub
            // transport and a test-only verifier seam. Production remains off.
            var netRoot=Path.Combine(work,"network-archive");
            var netSettings=Settings.Load(netRoot);netSettings.Save(netRoot);
            var netHealth=new Health();
            var netBackend=new RecordingBackend();
            await netHealth.InitializeAsync(netBackend,CancellationToken.None);
            var netStub=new StubHandler();
            var netBody=Encoding.UTF8.GetBytes("synthetic network channel payload 9.2.0");
            netStub.Respond=request=>request.RequestUri!.AbsolutePath.EndsWith("/latest.json",StringComparison.Ordinal)
                ?Json(Manifest("9.2.0",netBody.Length,Hash(netBody))):new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(netBody)};
            var netService=new UpdateService(netRoot,netSettings,netHealth,"0.8.2",()=>fixedNow,policy,
                configured=>new UpdateChannel(configured,netStub,(_,_)=>true),Path.Combine(work,"network-downloads"));
            var netOff=await Error(()=>netService.CheckNetworkAsync(CancellationToken.None));
            check(netOff is InvalidOperationException&&netStub.Requests.Count==0&&!netSettings.UpdateNetworkEnabled,
                  "сетевой канал не делает запросов без явного включения пользователем");
            netService.SavePreferences(new UpdateSettingsEdit(null,false,24,true));
            check(netSettings.UpdateNetworkEnabled,"при настроенном доверии явное включение сетевого канала сохраняется");
            var netOffer=await netService.CheckNetworkAsync(CancellationToken.None);
            check(netOffer.Status=="newer"&&netOffer.Version=="9.2.0"&&netOffer.InstallerPath is string netFile&&
                  File.Exists(netFile)&&netStub.Requests.Count==2&&
                  await Until(()=>netBackend.EventCount()==1&&netBackend.LastEvent().Text.Contains("9.2.0")),
                  "явная сетевая проверка возвращает только проверенное предложение и пишет результат в журнал");
            var badNetStub=new StubHandler();
            badNetStub.Respond=request=>request.RequestUri!.AbsolutePath.EndsWith("/latest.json",StringComparison.Ordinal)
                ?Json(Manifest("9.2.1",netBody.Length,new string('f',64))):new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(netBody)};
            var badNetService=new UpdateService(netRoot,netSettings,netHealth,"0.8.2",()=>fixedNow,policy,
                configured=>new UpdateChannel(configured,badNetStub,(_,_)=>true),Path.Combine(work,"network-downloads-bad"));
            var badNet=await Error(()=>badNetService.CheckNetworkAsync(CancellationToken.None));
            check(badNet is InvalidDataException&&badNetStub.Requests.Count==2&&
                  await Until(()=>netBackend.EventCount()==2&&netBackend.LastEvent().Severity=="yellow"&&
                      netBackend.LastEvent().Text.Contains("не выполнена")),
                  "ошибка сетевой проверки не даёт предложения и записывается в журнал без обхода");
        }
        finally
        {
            try{DirectoryDelete(work);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    private static void DirectoryDelete(string path)
    {
        if(Directory.Exists(path))Directory.Delete(path,true);
    }
}
