using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Win32;

namespace Alexish.Archive;

public static class Program
{
    private static readonly string? BuildVersion=typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ??typeof(Program).Assembly.GetName().Version?.ToString(3);
    private static readonly string? ProductVersion=BuildVersion?.Split('+',2)[0];
    [STAThread]
    public static void Main(string[] args)
    {
        if (IsolatedReview.Enabled)
        {
            // No inherited integration flags, --data, --pg-bin or recovery arguments.
            try { IsolatedReview.ValidateRoot(IsolatedReview.Root); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                if (!args.Contains("--service") && !args.Contains("--headless"))
                    MessageBox.Show("Папка приёмки недоступна или перенаправлена. Запуск отменён.", "Alexish Archive");
                Environment.ExitCode = 1;
                return;
            }
            args = ["--data", IsolatedReview.Root,
                args.Contains("--headless") ? "--headless" : args.Contains("--service") ? "--service" : "--open"];
        }
        if(!IsolatedReview.Enabled&&Deployment.Command(args))return;
        if(args.Contains("--mcp")){McpBridge.Run().GetAwaiter().GetResult();return;}
        if(args.Contains("--recording-gateway")){RecordingGateway.Run(args).GetAwaiter().GetResult();return;}
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Option(args,"--data")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Alexish AI","Archive")));
        var recovery=args.Contains("--storage-rollback");
        var supervisor=!recovery&&!args.Contains("--headless")&&!args.Contains("--service");
        try
        {
            var explicitPath=Option(args,"--data");
            var binaries=Option(args,"--pg-bin")??Path.Combine(AppContext.BaseDirectory,"runtime","postgres","bin");
            if(Deployment.Installed&&!IsolatedReview.Enabled)
            {
                var layout=Deployment.Current;
                if(File.Exists(layout.Journal))throw new InvalidOperationException("Заверши установку повторным запуском установщика.");
                var route=layout.Load()??throw new InvalidDataException("Указатель архива недоступен. Запусти установщик.");
                if(route.Anchor!=null&&(explicitPath==null||route.Aliases.Any(p=>Deployment.Same(p,root))||Deployment.Same(route.Anchor,root)))
                {
                    root=route.Anchor;
                    if(!recovery)Upgrade.Existing(root,true);
                }
                else if(explicitPath==null)
                {
                    if(!supervisor)throw new InvalidOperationException("Требуется первоначальная настройка.");
                    using var setup=new Mutex(true,Deployment.MutexName(layout.State)+"-deploy",out var single);
                    if(!single)return;
                    ApplicationConfiguration.Initialize();
                    var selected=SetupWizard.First(layout,route,binaries);
                    if(selected==null)return;
                    root=selected;
                    args=[..args,"--open","--after-setup"];
                }
                else if(supervisor&&!args.Contains("--restore")&&!args.Contains("--restore-sftp-staging")&&!args.Contains("--demo"))
                    Upgrade.Existing(root);
            }
            ProtectedDownloads.EnsureWritable(root,"хранилище архива");
            var anchor=StorageLocation.AnchorFor(root);
            var storage=new StorageLocation(anchor);
            using var mutex=new Mutex(true,"Local\\AlexishArchive-"+Ids.Hash(anchor.ToLowerInvariant())[..20]+(supervisor?"-tray":"-service"),out var acquired);
            if(!acquired)
            {
                if(recovery)throw new InvalidOperationException("Закрой работающий архив перед откатом.");
                if(supervisor&&args.Contains("--open")&&!args.Contains("--no-browser"))
                {
                    root=StorageLocation.ActiveRoot(anchor);
                    ApplicationConfiguration.Initialize();
                    ViewerBrowser.Open(root,ViewerBrowser.WaitForUrl(root,null).GetAwaiter().GetResult());
                }
                return;
            }
            if(recovery)
            {
                if(!storage.Recover(binaries).GetAwaiter().GetResult())Environment.ExitCode=1;
                return;
            }
            if(supervisor)Supervisor.Run(anchor,args);
            else
            {
                var startupSwitch=storage.StartupSwitch();
                var serving=false;
                try
                {
                    root=StorageLocation.ActiveRoot(anchor);
                    using var physical=Deployment.AcquirePhysical(root);
                    Start(anchor,root,args,binaries,storage,()=>{storage.ConfirmStartup(startupSwitch);serving=true;}).GetAwaiter().GetResult();
                }
                catch(Exception error) when(!serving && startupSwitch is not null &&
                    error is IOException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException or
                        JsonException or Npgsql.NpgsqlException or System.ComponentModel.Win32Exception or TimeoutException)
                {
                    storage.RevertFailedStart(startupSwitch);
                    Environment.ExitCode=StorageLocation.ReopenExitCode;
                }
            }
        }
        catch(Exception ex)
        {
            try
            {
                if(Directory.Exists(root))GuardedFiles.AppendAllText(Path.Combine(root,"startup-error.log"),
                    DateTimeOffset.UtcNow+" "+ex+Environment.NewLine,"журнал запуска");
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            if(supervisor)
            {
                var language=NativeText.Language(root);
                MessageBox.Show(NativeText.Get(language,"Архив не запустился. Существующие данные сохранены.\n","The archive did not start. Existing data was preserved.\n")+
                    NativeText.Error(language,ex.Message,"See startup-error.log in the archive folder."),"Alexish Archive",MessageBoxButtons.OK,MessageBoxIcon.Error);
            }
            Environment.ExitCode=1;
        }
    }
    // Response evidence used by the health middleware. Any final non-error
    // response to the same method+path confirms that the previously failing
    // request no longer fails, regardless of whether it was a read or a write.
    internal static bool RequestSucceeded(string method,int statusCode)=>statusCode<400;
    private static async Task Start(string anchor,string root,string[] args,string binaries,StorageLocation storage,Action ready)
    {
        var demo=args.Contains("--demo");
        if(demo)DemoArchive.RequireMarker(root);
        var requestedRestore=Option(args,"--restore")??Option(args,"--restore-sftp-staging");
        var alreadyExists=File.Exists(Path.Combine(root,"settings.json"));
        if(alreadyExists&&!File.Exists(Path.Combine(root,"database","PG_VERSION"))&&!demo)
            throw new InvalidDataException("Хранилище неполное. Создание пустой базы отменено.");
        var settings=Settings.Load(root);
        if (IsolatedReview.Enabled) IsolatedReview.CheckSettings(settings);
        var secrets=settings.Secrets();
        var downloaded=Option(args,"--restore-sftp-staging");
        var demoBackup=demo && !File.Exists(Path.Combine(root,"database","PG_VERSION")) ? Option(args,"--demo-backup") : null;
        await using var pg=new PostgresRuntime(root,binaries,settings,secrets){RequireCurrent=alreadyExists&&!demo&&requestedRestore==null,ResumeOrphan=!IsolatedReview.Enabled};
        await pg.Start(requestedRestore??demoBackup, requireExisting:IsolatedReview.Enabled||alreadyExists&&!demo&&requestedRestore==null);
        if(alreadyExists&&!IsolatedReview.Enabled)settings.Save(root);
        if(downloaded is not null)await SftpBackups.ClearStaging(root,downloaded);
        await using var store=new ArchiveStore(pg,root);
        if (!IsolatedReview.Enabled) await store.Seed();
        var health=new Health();
        await health.InitializeAsync(store);
        storage.Attach(health);
        if(requestedRestore is not null && !demo)
            health.Record("restore","Восстановление архива из резервной копии завершено.",cause:"База и оригиналы восстановлены из проверенной копии",
 action:"Проверь архив перед продолжением работы",route:"backup",eventKind:"completed");
        var operations=new WorkspaceOperations();
        Backups.SyncHealth(settings,health);
        var watch=IsolatedReview.Enabled||demo?null:new ExportWatch(store);
        var importer=new ImportService(store,health,watch);
        if(!IsolatedReview.Enabled)await store.RecoverImports();
        AgentLan? listener=null;
        try { if(!demo && settings.Lan is not null) listener=AgentLan.Open(settings.Lan); }
        catch(Exception error) when(error is ArgumentException or FormatException or System.Security.Cryptography.CryptographicException)
        { health.Set("agent-lan","yellow","Локальная сеть выключена. Проверь адрес и сертификат в настройках подключений."); }
        using var lan=listener;
        var boundLan=settings.Lan;
        WebApplication CreateWebApp(bool enableLan)
        {
            var builder=WebApplication.CreateBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory,WebRootPath=Path.Combine(AppContext.BaseDirectory,"wwwroot")});
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrel(options=>{
                options.Listen(IPAddress.Loopback,settings.WebPort);
                if(enableLan) lan?.Listen(options);
                options.Limits.MaxRequestBodySize=140L*1024*1024;
            });
            return builder.Build();
        }
        var lanActive=lan is not null;
        var boot=Ids.Token();var cookie=Ids.Token();string baseUrl="";
        using var stop=new CancellationTokenSource();
        using var exitRequest=new EventWaitHandle(false,EventResetMode.ManualReset,Deployment.StopName(anchor));
        using var parent=WatchSupervisor(args,stop);
        var pairing=new PairingService(store,settings,root,health);
        var workspacePreferences=new WorkspacePreferences(root);
        var thumbnails=new WorkspaceThumbnails(store,root);
        var office=new WorkspaceOfficePreview(store);
        var pdf=new WorkspacePdf(store,health);
        var updates=new UpdateService(root,settings,health,ProductVersion??Deployment.ThisVersion);
        var updateMonitor=new UpdateMonitor(updates);
        updates.ScheduleChanged=updateMonitor.Signal;
        var back=new Backups(pg,store,settings,health,workspacePreferences,operations);
        var operationFeed=new OperationFeed(store,operations,watch,storage);
        var models=new ArchiveModels(root);
        using var modelWork=new ModelWork(models,store);
        var modelQueue=new ModelQueue(store,models,modelWork,thumbnails,health);
        // The owner UI can have several tabs. Bound expensive interactive
        // queries even while a cancelled PostgreSQL command is draining.
        using var searchSlots = new SemaphoreSlim(2, 2);
        void Configure(WebApplication app)
        {
        app.Use(async(context,next)=>
        {
            if (IsolatedReview.Enabled && !IsolatedReview.Allows(context.Request.Method,
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new {error=NativeText.Get(NativeText.Language(settings),
                    "Действие отключено на время приёмки.", "This action is disabled during review.")});
                return;
            }
            var expected=baseUrl.Length>0?new Uri(baseUrl):null;
            var onLan=lan is not null && context.Connection.LocalPort==lan.Port && lan.Address.Equals(context.Connection.LocalIpAddress);
            if(onLan)
            {
                var configured=settings.Lan;
                if(!Volatile.Read(ref lanActive) || configured is null || configured!=boundLan || !lan!.Permits(context))
                { context.Response.StatusCode=404; return; }
            }
            else if(expected is not null && (context.Request.Host.Port!=expected.Port || context.Request.Host.Host is not ("127.0.0.1" or "localhost"))) {context.Response.StatusCode=400;return;}
            context.Response.Headers["Cache-Control"]="no-store";
            context.Response.Headers["X-Content-Type-Options"]="nosniff";
            context.Response.Headers["Referrer-Policy"]="no-referrer";
            context.Response.Headers["Content-Security-Policy"]="default-src 'self'; script-src 'self'; style-src 'self'; style-src-attr 'unsafe-inline'; img-src 'self' blob:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
            var origin=context.Request.Headers.Origin.ToString();
            var pair=context.Request.Path.StartsWithSegments("/api/pair");
            if(pair)
            {
                if(!PairingService.ValidOrigin(origin)){context.Response.StatusCode=403;return;}
                context.Response.Headers.AccessControlAllowOrigin=origin;context.Response.Headers.AccessControlAllowHeaders="Authorization, Content-Type";context.Response.Headers.AccessControlAllowMethods="GET, POST, OPTIONS";
                if(context.Request.Method=="OPTIONS"){context.Response.StatusCode=204;return;}
            }
            var external=context.Request.Path.StartsWithSegments("/api/collector")||context.Request.Path.StartsWithSegments("/api/agent");
            if(external && origin.Length>0)
            {
                if(!settings.ExtensionOrigins.Contains(origin)){context.Response.StatusCode=403;return;}
                context.Response.Headers.AccessControlAllowOrigin=origin;context.Response.Headers.AccessControlAllowHeaders="Authorization, Content-Type";context.Response.Headers.AccessControlAllowMethods="GET, POST, OPTIONS";
                if(context.Request.Method=="OPTIONS"){context.Response.StatusCode=204;return;}
            }
            if(context.Request.Path.StartsWithSegments("/api") && context.Request.Path!="/api/session" && !pair)
            {
                Access? access=null;
                if(external)
                {
                    var auth=context.Request.Headers.Authorization.ToString();
                    if(auth.StartsWith("Bearer ",StringComparison.Ordinal))access=await store.Authenticate(auth[7..]);
                    var required=context.Request.Path.StartsWithSegments("/api/collector")?"collector":"agent";
                    if(access?.Kind!=required){context.Response.StatusCode=401;return;}
                }
                else
                {
                    if(!Ids.Equal(context.Request.Cookies["archive-session"]??"",cookie)){context.Response.StatusCode=401;return;}
                    if(context.Request.Method!="GET" && (context.Request.Headers["X-Archive-UI"]!="1" || (origin.Length>0 && origin!=baseUrl))){context.Response.StatusCode=403;return;}
                    access=ArchiveStore.Human;
                }
                context.Items["access"]=access;
                if (settings.CollectionPaused && context.Request.Path.StartsWithSegments("/api/collector") &&
                    HttpMethods.IsPost(context.Request.Method) && !context.Request.Path.StartsWithSegments("/api/collector/heartbeat"))
                {
                    context.Response.StatusCode=503;
                    context.Response.Headers.RetryAfter="30";
                    return;
                }
            }
            // Read-only progress polling uses no database connection and must stay
            // available while a confirmed storage hand-off is closing the old one.
            var readingMoveProgress=context.Request.Method=="GET" && !onLan &&
                (context.Request.Path.StartsWithSegments("/api/workspace/storage/progress") ||
                 context.Request.Path.StartsWithSegments("/api/workspace/operation-feed"));
            using var lease=readingMoveProgress ? null : storage.Enter();
            if(lease is null && !readingMoveProgress)
            {
                context.Response.StatusCode=503;context.Response.Headers.RetryAfter="30";
                return;
            }
            var requestKey=Health.RequestKey(context.Request.Method,context.Request.Path.Value??"/");
            try
            {
                await next(context);
                // A successful request to the same method + path is the
                // evidence that its earlier failure is gone. Read methods
                // (GET/HEAD) recover exactly like writes; failure keys stay
                // separate for each method + path.
                if(RequestSucceeded(context.Request.Method,context.Response.StatusCode))
                    health.Resolve(requestKey);
            }
            catch(OperationCanceledException) when(context.RequestAborted.IsCancellationRequested) { }
            catch(OperationCanceledException){ if(!context.Response.HasStarted)context.Response.StatusCode=499; }
            catch(UnauthorizedAccessException){context.Response.StatusCode=404;}
            catch(Npgsql.PostgresException ex) when(ex.SqlState=="42501"){context.Response.StatusCode=404;}
            catch(KeyNotFoundException){context.Response.StatusCode=404;}
            catch(InvalidOperationException ex){context.Response.StatusCode=409;await context.Response.WriteAsJsonAsync(new {error=NativeText.Error(NativeText.Language(settings),ex.Message,"The archive could not complete this action in its current state.")});}
            catch(ArgumentException ex){context.Response.StatusCode=400;await context.Response.WriteAsJsonAsync(new {error=NativeText.Error(NativeText.Language(settings),ex.Message,"Check the selected values and try again.")});}
 catch(Exception){health.Set(requestKey,"red","Операция не завершена.");context.Response.StatusCode=500;await context.Response.WriteAsJsonAsync(new {error=NativeText.Get(NativeText.Language(settings),"Операция не завершена. Архив не очищен.","The operation failed. Existing archive data was preserved.")});}
        });
        app.MapPost("/api/session",(Func<HttpContext,Task<IResult>>)(async(HttpContext c)=>
        {
            var json=await c.Request.ReadFromJsonAsync<JsonElement>();
            if(!json.TryGetProperty("token",out var token)||!Ids.Equal(token.GetString()??"",boot))return Results.Unauthorized();
            c.Response.Cookies.Append("archive-session",cookie,new CookieOptions{HttpOnly=true,SameSite=SameSiteMode.Strict,IsEssential=true,Path="/"});return Results.Ok(new {ok=true});
        }));
        app.MapGet("/healthz",()=>Results.Json(new {color=health.Color()}));
        if(demo)app.MapPost("/demo/v1/chat/completions",(JsonElement payload,HttpContext context)=>
            context.Request.Headers.Origin.Count==0?DemoArchive.Reply(payload):Results.StatusCode(403));
        app.MapPost("/api/pair/start",async(HttpContext c)=>{var value=await c.Request.ReadFromJsonAsync<System.Text.Json.JsonElement>();return Results.Json(pairing.Start(c.Request.Headers.Origin.ToString(),value.GetProperty("account").GetString()!,value.GetProperty("sources").EnumerateArray().Select(x=>x.GetString()!).ToArray()));});
        app.MapGet("/api/pair/status",(HttpContext c)=>Results.Json(pairing.Poll(c.Request.Headers.Authorization.ToString().Replace("Bearer ","",StringComparison.Ordinal),c.Request.Headers.Origin.ToString())));
        app.MapPost("/api/pair/finish",(HttpContext c)=>{pairing.Finish(c.Request.Headers.Authorization.ToString().Replace("Bearer ","",StringComparison.Ordinal),c.Request.Headers.Origin.ToString());return Results.Ok();});
        app.MapGet("/api/pairing",()=>Results.Json(pairing.Pending()));
        app.MapPost("/api/pairing/{id:guid}/approve",async(Guid id,JsonElement value)=>{await pairing.Approve(id,value.GetProperty("sources").EnumerateArray().Select(x=>x.GetString()!).ToArray(),baseUrl);return Results.Ok();});
        app.MapPost("/api/pairing/{id:guid}/reject",(Guid id)=>{pairing.Reject(id);return Results.Ok();});
        app.MapPost("/api/setup",async ()=>
        {
            if(watch==null)return Results.NotFound();
            var changed=await SetupWizard.Reopen(anchor,root,settings,watch,workspacePreferences,models,stop.Token);
            if(changed){health.Clear("setup");if(settings.BackupDirectory!=null)health.Resolve("backup-config");}
            return Results.Json(new{changed});
        });
        app.MapGet("/api/status",()=>Results.Json(new {state=health.Snapshot(NativeText.Language(settings)),setupComplete=settings.SetupComplete,codexRoot=settings.CodexRoot,suggestedCodexRoot=IsolatedReview.Enabled?null:DiscoverCodex(),backupDirectory=settings.BackupDirectory,backupEnabled=settings.BackupEnabled,settings.BackupIntervalHours,settings.BackupRetentionDays,settings.CollectionPaused,settings.OpenOnStartup,settings.NotifyProblems,settings.NotifyBackups,autostart=settings.Autostart,extensionOrigins=settings.ExtensionOrigins,version=ProductVersion}));
        app.MapGet("/api/language",()=>Results.Json(InterfaceLanguages.Describe(settings.Language)));
        app.MapGet("/api/workspace/diagnostics/history",()=>Results.Json(health.History()));
        app.MapGet("/api/workspace/journal",async (string? filter,int? offset,int? limit) =>
        {
            var snapshot=health.Snapshot(NativeText.Language(settings));
            return Results.Json(new{entries=await store.Journal(filter,offset??0,limit??100),
                active=snapshot.Issues,health=snapshot});
        });
        app.MapGet("/api/workspace/about",async () =>
        {
            var notes=Path.Combine(AppContext.BaseDirectory,"RELEASE-NOTES.md");
            return Results.Json(new {version=ProductVersion,build=BuildVersion,notes=File.Exists(notes)?await File.ReadAllTextAsync(notes):""});
        });
        app.MapPost("/api/workspace/about/check",async (HttpContext context) =>
        {
            var candidate=await context.Request.ReadFromJsonAsync<LocalReleaseCheck>(context.RequestAborted);
            if(candidate?.Directory is { } folder)
            {
                var version=ReleaseOrder.FindInstaller(folder);
                return Results.Json(new {version,newer=version is not null && ReleaseOrder.IsNewer(version,ProductVersion)});
            }
            return Results.Json(new {newer=ReleaseOrder.IsNewer(candidate?.Version,ProductVersion)});
        });
        app.MapGet("/api/workspace/updates",()=>Results.Json(updates.View()));
        app.MapPut("/api/workspace/updates/settings",(UpdateSettingsEdit edit)=>
        {
            updates.SavePreferences(edit);
            return Results.Json(updates.View());
        });
        app.MapPost("/api/workspace/updates/check",async(HttpContext context)=>
        {
            string? directory=null;
            if(context.Request.ContentLength is null or >0)
            {
                JsonElement? body;
                try{body=await context.Request.ReadFromJsonAsync<JsonElement?>(context.RequestAborted);}
                catch(JsonException){throw new ArgumentException("Неверный запрос проверки обновлений.");}
                if(body is {ValueKind:JsonValueKind.Object} value&&value.TryGetProperty("directory",out var requested)&&
                   requested.ValueKind==JsonValueKind.String)
                    directory=requested.GetString();
            }
            return Results.Json(updates.Check(directory));
        });
        app.MapPost("/api/workspace/updates/network/check",async(HttpContext context)=>
            Results.Json(await updates.CheckNetworkAsync(context.RequestAborted)));
        app.MapPut("/api/language",(JsonElement value)=>
        {
            var language=value.TryGetProperty("language",out var field) && field.ValueKind==JsonValueKind.String ? field.GetString():null;
            var canonical=InterfaceLanguages.Canonical(language);
            if(canonical is null)throw new ArgumentException("Unsupported interface language.");
            SettingsPersistence.Gate.Wait();
            try{SettingsPersistence.Update(settings,root,candidate=>candidate.Language=canonical);}finally{SettingsPersistence.Gate.Release();}
            return Results.NoContent();
        });
        app.MapPut("/api/collection-pause",(CollectionPause change) =>
        {
            SettingsPersistence.Gate.Wait();
            try{SettingsPersistence.Update(settings,root,candidate=>candidate.CollectionPaused=change.Paused);}finally{SettingsPersistence.Gate.Release();}
            return Results.NoContent();
        });
        app.MapGet("/api/workspace/storage",async () => Results.Json(await store.WorkspaceStorage()));
        app.MapGet("/api/workspace/operation-feed",async (HttpContext context)=>
        {
            try
            {
                var snapshot=await operationFeed.Snapshot(context.RequestAborted);
                return Results.Text(JsonSerializer.Serialize(snapshot,Settings.Json),"application/json");
            }
            catch(OperationCanceledException){return Results.StatusCode(499);}
            catch(Exception)
            {
                return Results.Json(new{error="Снимок операций временно недоступен."},statusCode:503);
            }
        });
        app.MapGet("/api/workspace/operations/{id:guid}",(Guid id)=>
            operations.Get(id) is { } operation ? Results.Json(operation) : Results.NoContent());
        app.MapPost("/api/workspace/operations/{id:guid}/cancel",(Guid id)=>
        {
            var result=operations.CancelWithState(id);
            return result is null ? Results.NotFound()
                : !result.Accepted ? Results.Json(new{error="Операцию нельзя безопасно отменить."},statusCode:409)
                : Results.Json(new{accepted=true,state=result.State,cancelling=result.State=="cancelling",cancelled=result.State=="cancelled"});
        });
        app.MapGet("/api/workspace/storage/progress/{id:guid}",(Guid id)=>
            storage.Pending is { } move && move.Id==id ? Results.Json(move.Progress.Snapshot()) : Results.NotFound());
        app.MapGet("/api/workspace/storage/location",()=>Results.Json(storage.State(root,NativeText.Language(settings))));
        app.MapPost("/api/workspace/storage/location",(JsonElement value,HttpContext context)=>
        {
            if(!value.TryGetProperty("confirmed",out var confirmed) || confirmed.ValueKind!=JsonValueKind.True)
                throw new ArgumentException("Подтверди переключение рабочего хранилища.");
            if(Option(args,"--restore") is not null || downloaded is not null)
                throw new InvalidOperationException("Сначала открой восстановленный архив без параметра --restore.");
            var rollback=value.TryGetProperty("rollback",out var backToPrevious) && backToPrevious.ValueKind==JsonValueKind.True;
            var destination=value.TryGetProperty("destination",out var folder)&&folder.ValueKind==JsonValueKind.String ? folder.GetString():null;
            var change=storage.Schedule(root,destination,rollback);
            context.Response.OnCompleted(()=>{stop.Cancel();return Task.CompletedTask;});
            return Results.Accepted(value:new {id=change.Id,automaticRestart=args.Contains("--service")});
        });
        app.MapPost("/api/workspace/storage/verify",async (HttpContext context,Guid? operation) =>
        {
            var checkedFiles=await operations.Run(operation,"integrity",progress=>
                store.WorkspaceVerifyFiles(progress?.Token??context.RequestAborted,(done,total)=>progress?.Report("verifying",done,total)),
                parent:context.RequestAborted);
            if (checkedFiles.GetProperty("damaged").GetInt32()+checkedFiles.GetProperty("missing").GetInt32()==0)
                health.Clear("verify-files");
            else health.Set("verify-files","red","Есть отсутствующие или повреждённые сохранённые файлы.");
            return Results.Json(checkedFiles);
        });
        app.MapPost("/api/workspace/search/reindex",async (Guid? operation,CancellationToken cancel)=>
        {
            var indexed=await operations.Run(operation,"indexing",async progress=>
                await store.ReindexSearch(progress?.Token??cancel,(done,total)=>progress?.Report("indexing",done,total,"items")),parent:cancel);
            return Results.Json(new{indexed});
        });
        app.MapGet("/api/viewer-browsers",()=>Results.Json(new
        {
            selectedId=ViewerBrowser.SelectedId(root),
            browsers=ViewerBrowser.Installed().Select(browser=>new {browser.Id,browser.Name})
        }));
        app.MapGet("/api/collections",(Func<HttpContext,Task<IResult>>)(async(HttpContext c)=>Results.Json(await store.Collections(GetAccess(c)))));
 app.MapGet("/api/chats",async(HttpContext c,string? q,string? mode,int? offset,int? limit,bool? hidden,string? source)=>Results.Json(await store.Chats(GetAccess(c),q,mode??"words",offset??0,limit??200,hidden??false,Sources(source))));
        app.MapGet("/api/chats/{id:guid}",async(HttpContext c,Guid id,bool? hidden)=>await store.Chat(GetAccess(c),id,hidden??false) is { } chat?Results.Json(chat):Results.NotFound());
        app.MapGet("/api/search",async(HttpContext c,string q,string? mode,int? offset,int? limit)=>Results.Json(mode?.StartsWith("technical") is true?await store.EventSearch(GetAccess(c),q,mode=="technical_literal",offset??0,limit??100):await store.Search(GetAccess(c),q,mode??"words",offset??0,limit??100)));
        app.MapPost("/api/workspace/items",async (HttpContext context,WorkspaceQuery query) =>
        {
            if (query.Section != "search") return Results.Json(await store.WorkspaceItems(query,context.RequestAborted));
            return Results.Json(await operations.Run(null,"search",async progress=>
            {
                progress?.Report("searching");
                var token=progress?.Token??context.RequestAborted;
                await searchSlots.WaitAsync(token);
                try { return await store.WorkspaceItems(query,token); }
                finally { searchSlots.Release(); }
            },parent:context.RequestAborted));
        });
        app.MapGet("/api/workspace/facets",async () => Results.Json(await store.WorkspaceFacets()));
        app.MapGet("/api/workspace/llm/models",async () => Results.Json((await models.List()).Select(model=>model.Public())));
        app.MapPost("/api/workspace/llm/models",async (ArchiveModelEdit edit) => Results.Json(new {id=await models.Save(null,edit)}));
        app.MapPut("/api/workspace/llm/models/{id:guid}",async (Guid id,ArchiveModelEdit edit) => Results.Json(new {id=await models.Save(id,edit)}));
        app.MapDelete("/api/workspace/llm/models/{id:guid}",async (Guid id) => { await models.Remove(id); return Results.NoContent(); });
        app.MapPost("/api/workspace/llm/models/{id:guid}/test",async (Guid id,ModelConfirmation confirmation,HttpContext context) =>
        {
            await operations.Run(null,"llm-test",async progress=>
            {
                await modelWork.Test(id,confirmation.Confirmed,progress?.Token??context.RequestAborted);
                return true;
            },parent:context.RequestAborted);
            return Results.NoContent();
        });
        app.MapGet("/api/workspace/llm/usage",async () => Results.Json(await store.ModelUsage()));
        app.MapGet("/api/workspace/organization",async ()=>Results.Json(await store.OrganizationWizard()));
        app.MapPost("/api/workspace/organization/inventory",async (HttpContext context,Guid? operation)=>
            Results.Json(await operations.Run(operation,"inventory",progress=>store.InventoryForOrganization(progress?.Token??context.RequestAborted,progress),parent:context.RequestAborted)));
        app.MapGet("/api/workspace/organization/duplicates/{kind}",async (string kind,int? offset,string? group,HttpContext context)=>
            Results.Json(await operations.Run(null,"duplicates",async progress=>
            {
                progress?.Report("running");
                return await store.OrganizationDuplicates(kind,offset??0,group,progress?.Token??context.RequestAborted);
            },parent:context.RequestAborted)));
        app.MapPost("/api/workspace/organization/libraries",async ()=>Results.Json(await store.InstallStandardLibraries()));
        app.MapPost("/api/workspace/organization/jobs",async (WizardJobEdit request)=>Results.Json(new {id=await modelQueue.StartWizard(request)}));
        app.MapPost("/api/workspace/llm/search",async (ModelSearchRequest request,HttpContext context) =>
            Results.Json(await operations.Run(null,"llm-search",progress=>modelWork.Search(request,progress?.Token??context.RequestAborted),parent:context.RequestAborted)));
        app.MapGet("/api/workspace/llm/images/{id:guid}/models",async (Guid id,HttpContext context)=>
            Results.Json(await operations.Run(null,"llm-image",progress=>modelWork.ImageModels(id,progress?.Token??context.RequestAborted),parent:context.RequestAborted)));
        app.MapPost("/api/workspace/llm/images/{id:guid}",async (Guid id,ImageAnalysisRequest request,HttpContext context)=>
            Results.Json(await operations.Run(null,"llm-image",progress=>modelWork.AnalyzeImage(id,request,thumbnails,progress?.Token??context.RequestAborted),parent:context.RequestAborted)));
        app.MapGet("/api/workspace/llm/jobs",async () => Results.Json(await store.ModelJobs()));
        app.MapGet("/api/workspace/llm/schedules",async ()=>Results.Json(await store.ModelSchedules()));
        app.MapPost("/api/workspace/llm/schedules",async (ModelScheduleEdit edit)=>Results.Json(new {id=await modelQueue.SaveSchedule(edit)}));
        app.MapDelete("/api/workspace/llm/schedules/{id:guid}",async (Guid id)=>{await modelQueue.DisableSchedule(id);return Results.NoContent();});
        app.MapPost("/api/workspace/llm/jobs/estimate",async (ModelJobStart request) => Results.Json(await modelQueue.Estimate(request)));
        app.MapPost("/api/workspace/llm/jobs",async (ModelJobStart request) => Results.Json(new {id=await modelQueue.Start(request)}));
        app.MapPut("/api/workspace/llm/jobs/{id:guid}",async (Guid id,ModelJobChange change) =>
        {
            await modelQueue.Control(id,change.Action);
            return Results.NoContent();
        });
        app.MapGet("/api/workspace/llm/findings/{task}",async (string task,int? offset,Guid? job) => Results.Json(await store.ModelFindings(task,offset??0,job)));
        app.MapPut("/api/workspace/llm/findings/{id:guid}",async (Guid id,ModelConfirmation confirmation,HttpContext context) =>
        {
            await store.ResolveModelFinding(id,confirmation.Confirmed,models,context.RequestAborted);
            return Results.NoContent();
        });
        app.MapPut("/api/workspace/archive",async (ObjectArchiveChange change) =>
        {
            await store.WorkspaceSetArchived(change);
            return Results.NoContent();
        });
        app.MapPost("/api/workspace/memberships",async (ObjectReference[] items) =>
            Results.Json(await store.WorkspaceMemberships(items)));
        app.MapPut("/api/workspace/chats/{id:guid}/category",async (Guid id,ChatCategorization change) =>
        {
            await store.WorkspaceCategorizeChat(id,change.Category);
            return Results.NoContent();
        });
        app.MapPut("/api/workspace/memory/{id:guid}/category",async (Guid id,MemoryCategorization change) =>
        {
            await store.WorkspaceCategorizeMemory(id,change.Category);
            return Results.NoContent();
        });
        app.MapGet("/api/workspace/libraries",async () => Results.Json(await store.WorkspaceLibraries()));
        app.MapPost("/api/workspace/libraries",async (LibraryEdit edit) =>
            Results.Json(new { id=await store.WorkspaceSaveLibrary(null,edit) }));
        app.MapPut("/api/workspace/libraries/{id:guid}",async (Guid id,LibraryEdit edit) =>
            Results.Json(new { id=await store.WorkspaceSaveLibrary(id,edit) }));
        app.MapDelete("/api/workspace/libraries/{id:guid}",async (Guid id,int version) =>
        {
            await store.WorkspaceDeleteLibrary(id,version);
            return Results.NoContent();
        });
        app.MapPut("/api/workspace/libraries/{id:guid}/links",async (Guid id,ProjectLinks change) =>
        {
            await store.WorkspaceSetLibraryLinks(id,change);
            return Results.NoContent();
        });
        app.MapPost("/api/workspace/projects/list",async (HttpContext context,ProjectQuery query) =>
            Results.Json(await store.WorkspaceProjects(query,context.RequestAborted)));
        app.MapGet("/api/workspace/projects/options",async () => Results.Json(await store.WorkspaceProjectOptions()));
        app.MapGet("/api/workspace/objects/{entity}/{id:guid}/projects",async (string entity,Guid id) =>
            Results.Json(await store.WorkspaceObjectProjects(new(entity,id))));
        app.MapGet("/api/workspace/projects/{id:guid}",async (Guid id) =>
            await store.WorkspaceProject(id) is { } project ? Results.Json(project) : Results.NotFound());
        app.MapPost("/api/workspace/projects",async (ProjectEdit edit) =>
            Results.Json(new { id=await store.WorkspaceSaveProject(null,edit) }));
        app.MapPut("/api/workspace/projects/{id:guid}",async (Guid id,ProjectEdit edit) =>
            Results.Json(new { id=await store.WorkspaceSaveProject(id,edit) }));
        app.MapPut("/api/workspace/projects/{id:guid}/links",async (Guid id,ProjectLinks change) =>
        {
            await store.WorkspaceSetProjectLinks(id,change);
            return Results.NoContent();
        });
        app.MapGet("/api/workspace/preferences",async () => Results.Json(await workspacePreferences.Read()));
        app.MapPut("/api/workspace/preferences/{key}",async (string key,JsonElement value) =>
        {
            await workspacePreferences.Update(key,value);
            return Results.NoContent();
        });
        app.MapGet("/api/workspace/memory/{id:guid}",async (Guid id) =>
            await store.WorkspaceMemory(id) is { } memory ? Results.Json(memory) : Results.NotFound());
        app.MapGet("/api/workspace/memory/{id:guid}/preservation",async (Guid id) =>
            Results.Json(await store.ExportMemoryPreservation(id)));
        app.MapPost("/api/workspace/memory/preservation",async (JsonElement value) =>
        {
            var primary=value.GetProperty("primary").GetGuid();
            var duplicates=value.TryGetProperty("duplicates",out var list)
                ?list.EnumerateArray().Select(item=>item.GetGuid()).ToArray():[];
            return Results.Json(await store.PreserveMemoryForMerge(primary,duplicates));
        });
        app.MapGet("/api/workspace/event/{id:guid}",async (Guid id,int? offset) =>
            await store.ReadRecord(ArchiveStore.Human,"event",id,offset??0,24000) is { } entry ? Results.Json(entry) : Results.NotFound());
        app.MapGet("/api/workspace/event/{id:guid}/history",async (Guid id) =>
            await store.EventHistory(ArchiveStore.Human,id) is { Length: > 0 } history ? Results.Json(history) : Results.NotFound());
        app.MapPost("/api/workspace/chats/{id:guid}",async (Guid id,WorkspaceChatQuery query,HttpContext context) =>
            await store.WorkspaceChat(id,query.Offset,query.At,query.Branch,context.RequestAborted,query.End) is { } chat ? Results.Json(chat) : Results.NotFound());
        app.MapGet("/api/workspace/chats/{id:guid}/title",async (Guid id) =>
            await store.WorkspaceChatDetails(id) is { } title ? Results.Json(title) : Results.NotFound());
        app.MapGet("/api/workspace/chats/{id:guid}/position",async (Guid id) =>
            await store.ReadChatPosition(id) is { } position ? Results.Json(position) : Results.NoContent());
        app.MapPut("/api/workspace/chats/{id:guid}/position",async (Guid id,ChatReadingPosition position) =>
        {
            await store.SaveChatPosition(id,position);
            return Results.NoContent();
        });
        app.MapGet("/api/workspace/chats/{id:guid}/events",async (Guid id,int? offset) =>
            Results.Json(await store.WorkspaceEvents(id,offset??0)));
        app.MapGet("/api/workspace/chats/{id:guid}/branches",async (Guid id) =>
            await store.WorkspaceBranches(id) is { } branches ? Results.Json(branches) : Results.NotFound());
        app.MapPost("/api/workspace/chats/{id:guid}/find",async (Guid id,ChatLookup query,HttpContext context) =>
            await store.WorkspaceChatLookup(id,query,false,context.RequestAborted) is { } result ? Results.Json(result) : Results.NotFound());
        app.MapPost("/api/workspace/chats/{id:guid}/bookmarks",async (Guid id,ChatLookup query,HttpContext context) =>
            await store.WorkspaceChatLookup(id,query,true,context.RequestAborted) is { } result ? Results.Json(result) : Results.NotFound());
        app.MapPut("/api/workspace/chats/{id:guid}/bookmarks/{message:guid}",async (Guid id,Guid message,BookmarkChange change) =>
            await store.WorkspaceSetBookmark(id,message,change.Bookmarked) ? Results.NoContent() : Results.NotFound());
        app.MapGet("/api/workspace/messages/{id:guid}",async (Guid id) =>
            await store.WorkspaceMessage(id) is { } message ? Results.Json(message) : Results.NotFound());
        app.MapPost("/api/chats/{id:guid}/access",async(Guid id,JsonElement value)=>{await store.Toggle(id,value.GetProperty("allowed").GetBoolean());return Results.Ok();});
        app.MapGet("/api/workspace/chats/{id:guid}/agent-denials",async(Guid id)=>Results.Json(await store.ChatAgentDenials(id)));
        app.MapPut("/api/workspace/chats/{id:guid}/agent-denials/{profile:guid}",async(Guid id,Guid profile,ChatAgentDenial change)=>
        { await store.SetChatAgentDenial(id,profile,change.Denied); return Results.NoContent(); });
        app.MapGet("/api/workspace/materials/{entity}/{id:guid}/agent-denials",async(string entity,Guid id)=>
            Results.Json(await store.MaterialAgentDenials(entity,id)));
        app.MapPut("/api/workspace/materials/{entity}/{id:guid}/agent-denials/{profile:guid}",async(string entity,Guid id,Guid profile,ChatAgentDenial change)=>
        { await store.SetMaterialAgentDenial(entity,id,profile,change.Denied); return Results.NoContent(); });
        app.MapGet("/api/workspace/archive/{entity}/{id:guid}/tickets",async(string entity,Guid id)=>
            Results.Json(await store.AgentArchiveTickets(entity,id)));
        app.MapPost("/api/workspace/archive/{entity}/{id:guid}/tickets",async(string entity,Guid id,AgentArchiveIssue issue)=>
            Results.Json(await store.IssueAgentArchiveTicket(entity,id,issue)));
        app.MapDelete("/api/workspace/archive/{entity}/{id:guid}/tickets/{ticket:guid}",async(string entity,Guid id,Guid ticket)=>
        { await store.RevokeAgentArchiveTicket(entity,id,ticket); return Results.NoContent(); });
        app.MapPost("/api/chats/{id:guid}/hide",async(Guid id)=>{await store.Hide(id);return Results.Ok();});
        app.MapPost("/api/chats/{id:guid}/restore",async(Guid id)=>{await store.Unhide(id);return Results.Ok();});
        app.MapPost("/api/chats/{id:guid}/rename",async(Guid id,EditRequest value)=>{await store.Rename(id,value);return Results.Ok();});
        app.MapGet("/api/workspace/unlinked",async()=>Results.Json(await store.UnlinkedFiles()));
        app.MapGet("/api/source-files",async()=>Results.Json(await store.SourceFiles()));
        app.MapGet("/api/source-files/{id:guid}",async(Guid id)=>await store.SourceFile(id) is { } file?await SendBlob(store,file,health):Results.NotFound());
        app.MapGet("/api/imports",async()=>Results.Json(await store.Imports()));
        app.MapPost("/api/imports/{id:guid}/retry",async(Guid id)=>Results.Json(new{id=await store.RetryImport(id)}));
        app.MapPost("/api/imports/{id:guid}/cancel",async(Guid id)=>{await importer.Cancel(id);return Results.Ok();});
        app.MapGet("/api/import-conflicts",async()=>Results.Json(await store.ImportConflicts()));
        app.MapGet("/api/import-conflicts/{id:guid}",async(Guid id)=>Results.Json(await store.ImportComparison(id)));
        app.MapPost("/api/import-conflicts/{id:guid}",async(Guid id,ImportDecision choice)=>{
            await store.ResolveImport(id,choice);return Results.Ok();
        });
        if(watch!=null)
        {
            app.MapGet("/api/import-watch",()=>Results.Json(watch.State()));
            app.MapPut("/api/import-watch",(ImportSettings request)=>{watch.Save(request);return Results.Ok();});
        app.MapPost("/api/import-watch/scan",()=>{watch.Request();return Results.Accepted();});
        app.MapPost("/api/import-watch/check",async(HttpContext context)=>{
            try{return Results.Json(await watch.CheckAsync(context.RequestAborted));}
            catch(InvalidOperationException error){return Results.Json(new{error=error.Message},statusCode:409);}
        });
        app.MapPost("/api/import-watch/stop",()=>{watch.StopScan();return Results.Ok();});
        }
        app.MapGet("/api/sources",async()=>Results.Json(await store.Sources()));
        app.MapGet("/api/statistics",async()=>Results.Json(await store.Statistics()));
        app.MapGet("/api/client-config",()=>Results.Json(new{executable=Environment.ProcessPath,url=baseUrl}));
        app.MapPost("/api/collector/source-uploads/{collection:guid}/{upload:guid}",async(HttpContext c,Guid collection,Guid upload,string source,string external,long offset)=>Results.Json(new{offset=await store.UploadSourceChunk(GetAccess(c),collection,source,external,upload,offset,c.Request.Body)}));
        app.MapPost("/api/collector/source-uploads/{collection:guid}/{upload:guid}/complete",async(HttpContext c,Guid collection,Guid upload,string source,string account,string external,string name,string? mime,long size)=>{var id=await store.CompleteSourceUpload(GetAccess(c),collection,source,account,external,upload,name,mime??"application/octet-stream",size);health.Saved();return Results.Json(new{id});});
        app.MapPost("/api/import-file/{source}",async(HttpContext c,string source,Guid? operation)=>
        {
            var feature=c.Features.Get<IHttpMaxRequestBodySizeFeature>();if(feature is {IsReadOnly:false})feature.MaxRequestBodySize=4L*1024*1024*1024;
            var account=c.Request.Query["account"].FirstOrDefault()??(source is "Gemini" or "DeepSeek" or "Grok"?"":"Основной");if(string.IsNullOrWhiteSpace(account)||account.Length>256)throw new ArgumentException("Укажи название аккаунта");
            var name=c.Request.Query["name"].FirstOrDefault()??"export.json";
            var total=c.Request.ContentLength??0;
            var staged=await operations.Run(operation,"import-upload",async progress=>
            {
                progress?.Report("uploading",0,total);
                var token=progress?.Token??c.RequestAborted;
                var body=new OperationReadStream(c.Request.Body,done=>progress?.Report("uploading",done,total));
                var (file,id)=await store.StageImport(source,account,name,name.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)?"application/zip":"application/json",body,token,JsonSerializer.Serialize(new ImportMarker(true,true)));
                return new{id,sourceFile=file,state="queued"};
            },parent:c.RequestAborted);
            return Results.Json(staged);
        });
        app.MapPost("/api/messages/{id:guid}/edit",async(Guid id,EditRequest value)=>{await store.Edit(id,value);return Results.Ok();});
        app.MapGet("/api/memories",async()=>Results.Json(await store.Memories(ArchiveStore.Human)));
        app.MapPost("/api/memories/{id:guid}/edit",async(Guid id,EditRequest value)=>{await store.Edit(id,value,true);return Results.Ok();});
        app.MapPost("/api/memories/{id:guid}/access",async(Guid id,JsonElement value)=>{await store.Toggle(id,value.GetProperty("allowed").GetBoolean(),true);return Results.Ok();});
        app.MapPost("/api/memories",async(IncomingProfile value)=>{await store.IngestProfile(ArchiveStore.Human,Ids.Stable("collection",value.Source),value);return Results.Ok();});
        app.MapGet("/api/profiles",async()=>Results.Json(await store.Profiles()));
        app.MapGet("/api/profiles/project-options",async()=>Results.Json(await store.AgentProjectOptions()));
        app.MapPost("/api/profiles",async(ProfileRequest value)=>{var p=await store.CreateProfile(value);return Results.Json(new {id=p.Id,token=p.Token});});
        app.MapPost("/api/profiles/{id:guid}/disable",async(Guid id)=>{await store.DisableProfile(id);return Results.Ok();});
        app.MapGet("/api/profiles/{id:guid}/projects",async(Guid id)=>Results.Json(await store.ReadAgentProjectGrants(id)));
        app.MapPut("/api/profiles/{id:guid}/projects",async(Guid id,AgentProjectGrants change)=>
        { await store.SetAgentProjectGrants(id,change); return Results.NoContent(); });
        app.MapGet("/api/profiles/{id:guid}/libraries",async(Guid id)=>Results.Json(await store.ReadAgentLibraryGrants(id)));
        app.MapPut("/api/profiles/{id:guid}/libraries",async(Guid id,AgentLibraryGrants change)=>
        { await store.SetAgentLibraryGrants(id,change); return Results.NoContent(); });
        app.MapGet("/api/agent-lan",()=>Results.Json(new
        {
            addresses=AgentLan.Addresses(),enabled=settings.Lan is not null,address=settings.Lan?.Address,port=settings.Lan?.Port??14443,
            active=lanActive && lan is not null && settings.Lan==boundLan,
            url=lanActive && settings.Lan==boundLan ? lan?.Url : null,
            fingerprint=lanActive && settings.Lan==boundLan ? lan?.Fingerprint : null,
            certificate=lanActive && settings.Lan==boundLan ? lan?.CertificatePem : null
        }));
        app.MapPut("/api/agent-lan",(AgentLanChange change)=>
        {
            SettingsPersistence.Gate.Wait();
            AgentLanConfig? next;
            try
            {
                next=change.Enabled ? AgentLan.Create(change,settings.Lan) : null;
                SettingsPersistence.Update(settings,root,candidate=>candidate.Lan=next);
            }
            finally { SettingsPersistence.Gate.Release(); }
            if(next!=boundLan) Volatile.Write(ref lanActive,false);
            if(next is null)health.Clear("agent-lan");
            return Results.NoContent();
        });
        app.MapPost("/api/settings",async(JsonElement value)=>
        {
            // The gate covers the complete read -> validate -> write related
            // files -> replace shared state operation. A failed request never
            // mutates the live Settings object and never overwrites a later
            // successful request from another section. viewer-browser.json is
            // written only when the selected browser really changes.
            await SettingsPersistence.Gate.WaitAsync();
            try
            {
                using var settingsLease=SettingsPersistence.CrossProcess(root);
                if(value.ValueKind!=JsonValueKind.Object)throw new ArgumentException("Ожидается объект настроек.");
                string? section=null;
                if(value.TryGetProperty("section",out var sectionValue))
                {
                    if(sectionValue.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(sectionValue.GetString()))
                        throw new ArgumentException("Неверный раздел настроек.");
                    section=sectionValue.GetString()!.Trim().ToLowerInvariant();
                }
                string[]? allowed=section switch
                {
                    "general"=>["viewerBrowser","openOnStartup","notifyProblems","autostart"],
                    "imports"=>["codexRoot"],
                    "backup"=>["backupDirectory","backupIntervalHours","backupRetentionDays","backupEnabled","notifyBackups"],
                    "connections"=>["extensionOrigin"],
                    null=>null,
                    _=>throw new ArgumentException("Неизвестный раздел настроек.")
                };
                if(allowed is not null)
                {
                    var extra=value.EnumerateObject().Select(property=>property.Name)
                        .FirstOrDefault(name=>name!="section"&&!allowed.Contains(name,StringComparer.Ordinal));
                    if(extra is not null)throw new ArgumentException($"Параметр «{extra}» не относится к разделу «{section}».");
                }
                static bool Flag(JsonElement element,string name)=>element.ValueKind switch
                {
                    JsonValueKind.True=>true,JsonValueKind.False=>false,
                    _=>throw new ArgumentException($"Неверное логическое значение параметра «{name}».")
                };
                var candidate=SettingsPersistence.Clone(settings);
                if(value.TryGetProperty("backupIntervalHours",out var interval))
                {
                    if(interval.ValueKind!=JsonValueKind.Number||!interval.TryGetInt32(out var hours)||hours is <0 or >720)
                        throw new ArgumentException("Укажи интервал от 0 до 720 часов (0 — только вручную).");
                    candidate.BackupIntervalHours=hours;
                }
                if(value.TryGetProperty("backupRetentionDays",out var retention))
                {
                    if(retention.ValueKind!=JsonValueKind.Number||!retention.TryGetInt32(out var days)||days is <0 or >3650)
                        throw new ArgumentException("Укажи срок от 0 до 3650 дней (0 — бессрочно).");
                    candidate.BackupRetentionDays=days;
                }
                InstalledBrowser? browser=null;
                if(value.TryGetProperty("viewerBrowser",out var selectedBrowser))
                {
                    if(selectedBrowser.ValueKind!=JsonValueKind.String)
                        throw new ArgumentException("Выбери браузер из списка установленных.");
                    browser=ViewerBrowser.Installed().FirstOrDefault(item=>item.Id==selectedBrowser.GetString())
                        ??throw new ArgumentException("Браузер больше недоступен. Открой настройки снова и выбери другой.");
                }
                if(value.TryGetProperty("codexRoot",out var codex))
                {
                    if(codex.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                        throw new ArgumentException("Неверное значение папки журналов Codex.");
                    var raw=codex.ValueKind==JsonValueKind.Null?null:codex.GetString();
                    candidate.CodexRoot=string.IsNullOrWhiteSpace(raw)?null:Path.GetFullPath(raw.Trim());
                }
                if(value.TryGetProperty("backupDirectory",out var backup))
                {
                    if(backup.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                        throw new ArgumentException("Неверное значение папки резервных копий.");
                    candidate.BackupDirectory=ConfiguredBackupDirectory(backup.ValueKind==JsonValueKind.Null?null:backup.GetString(),root);
                }
                if(value.TryGetProperty("openOnStartup",out var open))candidate.OpenOnStartup=Flag(open,"openOnStartup");
                if(value.TryGetProperty("notifyProblems",out var problems))candidate.NotifyProblems=Flag(problems,"notifyProblems");
                if(value.TryGetProperty("notifyBackups",out var backupNotices))candidate.NotifyBackups=Flag(backupNotices,"notifyBackups");
                if(value.TryGetProperty("backupEnabled",out var backupEnabledValue))candidate.BackupEnabled=Flag(backupEnabledValue,"backupEnabled");
                if(value.TryGetProperty("extensionOrigin",out var ext))
                {
                    if(ext.ValueKind!=JsonValueKind.String)throw new ArgumentException("Неверный адрес расширения.");
                    var origin=ext.GetString()!;
                    if(origin.Length>0)
                    {
                        if(!System.Text.RegularExpressions.Regex.IsMatch(origin,"^chrome-extension://[a-p]{32}$"))
                            throw new ArgumentException("Неверный адрес расширения.");
                        candidate.ExtensionOrigins=candidate.ExtensionOrigins.Append(origin).Distinct().ToArray();
                    }
                }
                var previousSetup=settings.SetupComplete;
                if(value.TryGetProperty("setupComplete",out var done)&&Flag(done,"setupComplete"))candidate.SetupComplete=true;
                if(value.TryGetProperty("autostart",out var auto))candidate.Autostart=Flag(auto,"autostart");
                var backupTouched=value.EnumerateObject().Any(property=>property.Name is
                    "backupDirectory" or "backupIntervalHours" or "backupRetentionDays" or "backupEnabled" or "notifyBackups");
                if(backupTouched)candidate.BackupDecisionRevision=checked(settings.BackupDecisionRevision+1);

                var browserChanged=browser is not null&&
                    !string.Equals(ViewerBrowser.SelectedId(root),browser.Id,StringComparison.Ordinal);
                var browserPath=ViewerBrowser.PreferenceFile(root);
                string? previousBrowser=null;
                if(browserChanged&&File.Exists(browserPath))previousBrowser=File.ReadAllText(browserPath);
                var autostartChanged=candidate.Autostart!=settings.Autostart;
                if(autostartChanged)SetAutostart(candidate.Autostart,anchor);
                var browserWritten=false;
                try
                {
                    if(browserChanged)
                    {
                        ViewerBrowser.Save(root,browser!);
                        browserWritten=true;
                    }
                    SettingsPersistence.Write(root,candidate);
                }
                catch
                {
                    if(browserWritten)
                    {
                        try
                        {
                            if(previousBrowser is null)_=GuardedFiles.TryDelete(browserPath,"восстановление выбора браузера");
                            else GuardedFiles.WriteAllTextAtomic(browserPath,previousBrowser,"восстановление выбора браузера");
                        }
                        catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                    if(autostartChanged){try{SetAutostart(settings.Autostart,anchor);}catch{}}
                    throw;
                }
                settings.ReplaceWith(candidate);
                if(candidate.SetupComplete&&!previousSetup)health.Clear("setup");
                Backups.SyncHealth(settings,health);
                return Results.Ok();
            }
            finally { SettingsPersistence.Gate.Release(); }
        });
        app.MapPost("/api/browse-directory",async(HttpContext context)=>
        {
            var purpose="folder";var requested="";
            try
            {
                using var body=await JsonDocument.ParseAsync(context.Request.Body);
                if(body.RootElement.ValueKind==JsonValueKind.Object)
                {
                    if(body.RootElement.TryGetProperty("purpose",out var p)&&p.ValueKind==JsonValueKind.String)
                        purpose=(p.GetString()??"").Trim();
                    if(body.RootElement.TryGetProperty("initial",out var i)&&i.ValueKind==JsonValueKind.String)
                        requested=(i.GetString()??"").Trim();
                }
            }
            catch(JsonException){}
            if(purpose.Length is 0 or >64||!purpose.All(ch=>char.IsLetterOrDigit(ch)||ch is '-' or '_'))purpose="folder";
            var initial=DialogPathPolicy.Initial(settings,root,purpose,requested,DiscoverCodex,ExportWatch.Downloads);
            var language=NativeText.Language(settings);
            var title=purpose switch
            {
                "codex"=>NativeText.Get(language,"Папка журналов Codex","Codex journals folder"),
                "backup"=>NativeText.Get(language,"Папка резервных копий","Backup folder"),
                "storage"=>NativeText.Get(language,"Новое расположение архива","New archive location"),
                "import"=>NativeText.Get(language,"Папка выгрузок","Export folder"),
                "restore"=>NativeText.Get(language,"Куда восстановить архив","Restore archive to folder"),
                "installers"=>NativeText.Get(language,"Папка с установщиками","Folder with installers"),
                _=>NativeText.Get(language,"Выбери папку","Choose a folder")
            };
            string? selected;
            try{selected=await NativeFolderDialog.PickAsync(purpose,title,initial);}
            catch(InvalidOperationException error){return Results.Json(new{error=error.Message},statusCode:409);}
            if(!string.IsNullOrWhiteSpace(selected))
            {
                await SettingsPersistence.Gate.WaitAsync();
                try{SettingsPersistence.Update(settings,root,candidate=>candidate.DialogPaths[purpose]=selected);}
                finally{SettingsPersistence.Gate.Release();}
            }
            return Results.Json(new{path=string.IsNullOrWhiteSpace(selected)?null:selected});
        });
        app.MapPost("/api/workspace/storage/open",()=>
        {
            var active=StorageLocation.ActiveRoot(root);
            if(!Directory.Exists(active))throw new DirectoryNotFoundException("Рабочая папка архива не найдена.");
            Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=false,ArgumentList={active}});
            return Results.NoContent();
        });
        app.MapPost("/api/workspace/storage/validate",(JsonElement value)=>
        {
            try
            {
                var destination=value.TryGetProperty("destination",out var destinationValue)&&destinationValue.ValueKind==JsonValueKind.String
                    ?destinationValue.GetString():null;
                var checkedTarget=storage.ValidateDestination(root,destination);
                return Results.Json(new{ok=true,destination=checkedTarget.Destination,requiredBytes=checkedTarget.RequiredBytes,availableBytes=checkedTarget.AvailableBytes});
            }
            catch(Exception error) when(error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidDataException)
            {
                return Results.Json(new{ok=false,error=error.Message});
            }
        });
        app.MapGet("/api/backups",async(HttpContext context)=>
        {
            return Results.Json(await operations.Run(null,"backups-list",async progress=>
            {
                progress?.Report("running");
                var entries = new List<object>();
                if (settings.BackupDirectory is string folder && Directory.Exists(folder))
                    foreach (var dir in Directory.EnumerateDirectories(folder,"archive-*"))
                        if (Backups.IsListed(dir))
                        {
                            var token=progress?.Token??context.RequestAborted;
                            token.ThrowIfCancellationRequested();
                            entries.Add(new {path=dir,name=Path.GetFileName(dir),size=await Backups.ListedSize(dir,token)});
                        }
                return entries;
            },parent:context.RequestAborted));
        });
        app.MapGet("/api/backups/sftp/settings",()=>Results.Json(new {connection=settings.BackupSftp?.Public(),keyConfigured=settings.ProtectedBackupRecoveryKey is not null}));
        app.MapPost("/api/backups/sftp/key",(JsonElement value)=>
        {
            var entered=value.TryGetProperty("key",out var supplied) && supplied.ValueKind==JsonValueKind.String ? supplied.GetString():null;
            var key=string.IsNullOrWhiteSpace(entered)?System.Security.Cryptography.RandomNumberGenerator.GetBytes(32):BackupEncryption.ParseKey(entered);
            try
            {
                SettingsPersistence.Gate.Wait();
                try{settings.SetBackupRecoveryKey(root,key);}finally{SettingsPersistence.Gate.Release();}
                return Results.Json(new {key=Convert.ToBase64String(key)});
            }
            finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
        });
        app.MapPut("/api/backups/sftp/settings",(SftpSettingsEdit edit)=>
        {
            if(settings.ProtectedBackupRecoveryKey is null)throw new InvalidOperationException("Создай ключ восстановления перед включением SFTP.");
            SettingsPersistence.Gate.Wait();
            try
            {
                var configured=SftpBackups.Configure(edit,settings.BackupSftp);
                SettingsPersistence.Update(settings,root,candidate=>candidate.BackupSftp=configured);
            }
            finally{SettingsPersistence.Gate.Release();}
            return Results.NoContent();
        });
        app.MapDelete("/api/backups/sftp/settings",()=>
        {
            SettingsPersistence.Gate.Wait();
            try{SettingsPersistence.Update(settings,root,candidate=>candidate.BackupSftp=null);}finally{SettingsPersistence.Gate.Release();}
            return Results.NoContent();
        });
        SftpBackups RemoteBackups()=>new(settings.BackupSftp??throw new InvalidOperationException("Настрой сервер SFTP."),settings.BackupSetId,settings.BackupRecoveryKey);
        app.MapPost("/api/backups/sftp/test",async (HttpContext context)=>
        {
            try
            {
                await operations.Run(null,"sftp-check",async progress=>
                {
                    progress?.Report("running");
                    await RemoteBackups().Check(progress?.Token??context.RequestAborted);
                    return true;
                },parent:context.RequestAborted);
                return Results.NoContent();
            }
            catch(Exception error) when(Backups.SftpFailure(error)) { return SftpUnavailable(NativeText.Language(settings)); }
        });
        app.MapGet("/api/backups/sftp",async (HttpContext context)=>
        {
            try
            {
                return Results.Json(await operations.Run(null,"sftp-list",progress=>
                {
                    progress?.Report("running");
                    return RemoteBackups().List(progress?.Token??context.RequestAborted);
                },parent:context.RequestAborted));
            }
            catch(Exception error) when(Backups.SftpFailure(error)) { return SftpUnavailable(NativeText.Language(settings)); }
        });
        app.MapPost("/api/backup",async(HttpContext context,Guid? operation)=>settings.BackupDirectory is string destination?
            Results.Json(await operations.Run(operation,"backup",progress=>
                back.CreateConfigured(destination,settings.BackupSftp,progress?.Token??context.RequestAborted,progress),
                parent:context.RequestAborted)):
            Results.BadRequest(new {error=NativeText.Get(NativeText.Language(settings),"Выбери папку локальных резервных копий","Choose a local backup folder.")}));
        app.MapPost("/api/restore",async(JsonElement value,HttpContext context,Guid? operation)=>
            await Restore(value,context,operation));
        async Task<IResult> Restore(JsonElement value,HttpContext context,Guid? operationId)
        {
            var operation=operations.Begin(operationId,"restore",context.RequestAborted);
            string destination;
            Process child;
            try
            {
                destination=StorageLocation.NewTarget(anchor,root,value.GetProperty("targetDirectory").GetString());
                var cancel=operation.Token;
                if(value.TryGetProperty("sftpBackup",out _))operation.Report("downloading");
                var backup=await RestoreSource(value,destination,cancel,operation);
                if(backup is null)
                {
                    operations.Error(operation);
                    return SftpUnavailable(NativeText.Language(settings));
                }
                cancel.ThrowIfCancellationRequested();
                operation.Report("restoring");
                var exe=Environment.ProcessPath??throw new InvalidOperationException();var si=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true};
                if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))si.ArgumentList.Add(typeof(Program).Assembly.Location);
                var sourceFlag=value.TryGetProperty("sftpBackup",out _)?"--restore-sftp-staging":"--restore";
                foreach(var v in new[]{"--data",destination,"--pg-bin",binaries,sourceFlag,backup})si.ArgumentList.Add(v);
                if(args.Contains("--headless")){si.ArgumentList.Add("--headless");si.ArgumentList.Add("--no-collector");}
                child=Process.Start(si)??throw new IOException("Не удалось начать восстановление");
            }
            catch(OperationCanceledException)
            {
                operations.Abort(operation);
                throw;
            }
            catch
            {
                operations.Error(operation);
                throw;
            }
            // The child restore process owns the outcome from here. Detach from
            // the HTTP request: its timeout or disconnect must not cancel or
            // complete the operation, and the UI cancel button is disabled.
            operation.MarkNonCancellable();
            _=WorkspaceOperations.TrackCompletion(operations,operation,()=>AwaitRestoreOutcome(child,destination));
            // Fast restores still return their URL. A slow restore returns 202
            // with the operation id; the tracker above updates the real result.
            var deadline=DateTimeOffset.UtcNow.AddSeconds(90);
            while(true)
            {
                if(RestoreInstanceReady(destination))
                {
                    var shortcut=await File.ReadAllTextAsync(Path.Combine(destination,"owner-open.url"),CancellationToken.None);
                    return Results.Json(new{url=shortcut.Split('\n').First(x=>x.StartsWith("URL="))[4..].Trim()});
                }
                if(ProcessExited(child))
                    throw new InvalidOperationException("Восстановление не завершено. Исходная база не изменена; причина записана в новой папке.");
                if(DateTimeOffset.UtcNow>=deadline)
                    return Results.Accepted(value:new{
                        message=NativeText.Get(NativeText.Language(settings),"Восстановление продолжается. Исходная база не изменена.","The restore is still running. The original database was preserved."),
                        operation=operation.Id,state=operation.State});
                // Only the HTTP wait observes request abort. The operation and
                // its child restore process continue to their real outcome.
                await Task.Delay(500,context.RequestAborted);
            }
        }
        async Task<string?> RestoreSource(JsonElement value,string destination,CancellationToken cancel,WorkspaceOperations.Operation? progress)
        {
            if(!value.TryGetProperty("sftpBackup",out var remote))return Path.GetFullPath(value.GetProperty("backupDirectory").GetString()!);
            if(remote.ValueKind!=JsonValueKind.String)throw new ArgumentException("Выбери завершённую резервную копию SFTP.");
            var staging=SftpBackups.StagingDirectory(destination);
            try
            {
                await RemoteBackups().Download(remote.GetString()!,staging,cancel,(done,total)=>progress?.Report("downloading",done,total));
                return staging;
            }
            catch(Exception error) when(Backups.SftpFailure(error)) { return null; }
        }
        app.MapPost("/api/import/{source}",async(HttpContext c,string source)=>
        {using var reader=new StreamReader(c.Request.Body);var text=await reader.ReadToEndAsync();if(text.Length>32*1024*1024)throw new ArgumentException("Экспорт больше 32 МБ: нужен потоковый импорт");var count=await Importers.ImportJson(store,source,text,c.Request.Query["account"].FirstOrDefault()??"unknown-import");health.Saved();return Results.Json(new {count,coverage="unknown"});});
        foreach(var prefix in new[]{"/api/collector","/api/agent"})
        {
            app.MapGet(prefix+"/collections",(Func<HttpContext,Task<IResult>>)(async(HttpContext c)=>Results.Json(await store.Collections(GetAccess(c)))));
            app.MapPost(prefix+"/heartbeat",async(HttpContext c,JsonElement value)=>{await store.Heartbeat(GetAccess(c),value.GetProperty("source").GetString()!,value.GetProperty("account").GetString()!,value.GetProperty("enabled").GetBoolean(),value.GetProperty("progress"));return Results.Ok();});
            if(prefix=="/api/agent")
            {
            app.MapGet(prefix+"/chats",async(HttpContext c,string? q,string? mode,int? offset,int? limit,string? source)=>Results.Json(await store.Chats(GetAccess(c),q,mode??"words",offset??0,limit??200,false,Sources(source))));
            app.MapGet(prefix+"/chats/{id:guid}",async(HttpContext c,Guid id,int? offset,int? limit,int? eventOffset,int? eventLimit)=>await store.ChatPage(GetAccess(c),id,offset??0,limit??50,eventOffset??0,eventLimit??50) is { } chat?Results.Json(chat):Results.NotFound());
            app.MapGet(prefix+"/search",async(HttpContext c,string q,string? mode,int? offset,int? limit,string? source)=>Results.Json(mode?.StartsWith("technical") is true?await store.EventSearch(GetAccess(c),q,mode=="technical_literal",offset??0,limit??100,Sources(source)):await store.Search(GetAccess(c),q,mode??"words",offset??0,limit??100,Sources(source))));
            app.MapGet(prefix+"/records/{kind}/{id:guid}",async(HttpContext c,string kind,Guid id,int? offset,int? length,bool? raw)=>await store.ReadRecord(GetAccess(c),kind,id,offset??0,length??6000,raw??false) is { } record?Results.Json(record):Results.NotFound());
            app.MapGet(prefix+"/records/event/{id:guid}/history",async(HttpContext c,Guid id)=>await store.EventHistory(GetAccess(c),id) is { Length: > 0 } history?Results.Json(history):Results.NotFound());
            app.MapGet(prefix+"/files/{id:guid}",async(HttpContext c,Guid id)=>await SendFile(store,GetAccess(c),id,health));
            app.MapGet(prefix+"/file-info/{id:guid}",async(HttpContext c,Guid id)=>await store.FileInfo(GetAccess(c),id) is { } file?Results.Json(file):Results.NotFound());
            }
            app.MapPost(prefix+"/ingest/{collection:guid}",async(HttpContext c,Guid collection,IncomingChat value)=>{
                var access=GetAccess(c);
                var id=await store.Ingest(access,collection,value);
                var missing=await store.MissingAttachments(access,id,value.Messages);
                health.Saved();
                return Results.Json(new {id,messages=value.Messages.Select(m=>m.Id).Distinct().ToDictionary(m=>m,m=>Ids.Stable("message",id.ToString(),m)),missingAttachments=missing});
            });
            if(prefix=="/api/collector")
            {
                app.MapPost(prefix+"/check/{collection:guid}",async(HttpContext c,Guid collection,SyncCheckRequest value)=>{
                    try
                    {
                        var result=await store.SyncCheck(GetAccess(c),collection,value);
                        return Results.Json(new{chatExists=result.ChatExists,matches=result.Matches,chatId=result.ChatId});
                    }
                    catch(UnauthorizedAccessException){return Results.Json(new{error="collector_write_required"},statusCode:403);}
                });
                app.MapPost(prefix+"/manifest/{collection:guid}",async(HttpContext c,Guid collection,SyncManifestRequest value)=>{
                    try
                    {
                        var result=await store.SyncManifest(GetAccess(c),collection,value);
                        return Results.Json(new{
                            chatExists=result.ChatExists,chatId=result.ChatId,messages=result.Messages,
                            missingMessages=result.MissingMessages,missingHashes=result.MissingHashes,
                            missingEvents=result.MissingEvents,missingAttachments=result.MissingAttachments
                        });
                    }
                    catch(UnauthorizedAccessException){return Results.Json(new{error="collector_write_required"},statusCode:403);}
                });
            }
            app.MapPost(prefix+"/files/{message:guid}",async(HttpContext c,Guid message,string external,string name,string? mime)=>{var id=await store.PutFile(GetAccess(c),message,external,name,mime??"application/octet-stream",c.Request.Body);health.Saved();return Results.Json(new {id});});
            app.MapPost(prefix+"/uploads/{message:guid}/{upload:guid}",async(HttpContext c,Guid message,Guid upload,string external,long offset)=>Results.Json(new{offset=await store.UploadChunk(GetAccess(c),message,external,upload,offset,c.Request.Body)}));
            app.MapPost(prefix+"/uploads/{message:guid}/{upload:guid}/complete",async(HttpContext c,Guid message,Guid upload,string external,string name,string? mime,long size)=>{var id=await store.CompleteUpload(GetAccess(c),message,external,upload,name,mime??"application/octet-stream",size);health.Saved();return Results.Json(new{id});});
        }
        app.MapPost("/api/collector/profile/{collection:guid}",async(HttpContext c,Guid collection,IncomingProfile value)=>{await store.IngestProfile(GetAccess(c),collection,value);return Results.Ok();});
        app.MapGet("/api/agent/memories",async(HttpContext c,string? q,int? offset,int? limit,bool? literal,string? source)=>Results.Json(await store.MemorySearch(GetAccess(c),q,offset??0,limit??50,literal??false,Sources(source))));
        app.MapGet("/api/agent/projects",async(HttpContext c,int? offset,int? limit)=>
            Results.Json(await store.AgentProjects(GetAccess(c),offset??0,limit??50,c.RequestAborted)));
        app.MapGet("/api/agent/projects/{id:guid}",async(HttpContext c,Guid id,int? offset,int? limit)=>
            await store.AgentProject(GetAccess(c),id,offset??0,limit??50,c.RequestAborted) is { } project ? Results.Json(project) : Results.NotFound());
        app.MapGet("/api/agent/libraries",async(HttpContext c,int? offset,int? limit)=>
            Results.Json(await store.AgentLibraries(GetAccess(c),offset??0,limit??50,c.RequestAborted)));
        app.MapGet("/api/agent/libraries/{id:guid}",async(HttpContext c,Guid id,int? offset,int? limit)=>
            await store.AgentLibrary(GetAccess(c),id,offset??0,limit??50,c.RequestAborted) is { } library ? Results.Json(library) : Results.NotFound());
        app.MapPost("/api/agent/archive/{ticket:guid}/read",async(HttpContext context,Guid ticket,int? offset,int? length,bool? textOnly)=>
        {
            var result=await store.RedeemAgentArchiveTicket(GetAccess(context),ticket,offset??0,length??6000,context.RequestAborted,textOnly??false);
            if(result is null) return Results.NotFound();
            if(result.Value.TryGetProperty("unconsumed",out _)) return Results.StatusCode(415);
            if(result.Value.GetProperty("entity").GetString()!="file") return Results.Json(result.Value);
            var file=result.Value.GetProperty("data").Deserialize<AttachmentInfo>(Settings.Json)!;
            context.Response.Headers["X-Archive-Object"]="file";
            return await SendBlob(store,file,health);
        });
        app.MapGet("/api/files/{id:guid}",async(HttpContext c,Guid id)=>await SendFile(store,GetAccess(c),id,health));
        app.MapGet("/api/workspace/thumbnails/{id:guid}",async(HttpContext context,Guid id)=>
            await thumbnails.Read(id,context.RequestAborted) is { } preview ? Results.File(preview,"image/png") : Results.NotFound());
        app.MapGet("/api/workspace/office/{id:guid}",async(HttpContext context,Guid id,int? section,int? rowsPage)=>
            await office.Read(id,section??0,context.RequestAborted,rowsPage??0) is { } preview ? Results.Json(preview) : Results.NotFound());
        app.MapGet("/api/workspace/pdf/{id:guid}",(HttpContext context,Guid id)=>pdf.Open(id,context.RequestAborted));
        app.MapPost("/api/files/{message:guid}",async(HttpContext c,Guid message,string external,string name,string? mime)=>Results.Json(new {id=await store.PutFile(GetAccess(c),message,external,name,mime??"application/octet-stream",c.Request.Body)}));
        app.MapPost("/api/shutdown",()=>{stop.Cancel();return Results.Ok();});
        var vendorTypes=new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
        vendorTypes.Mappings[".bcmap"]="application/octet-stream";
        vendorTypes.Mappings[".icc"]="application/octet-stream";
        vendorTypes.Mappings[".pfb"]="application/octet-stream";
        app.UseDefaultFiles();app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider=vendorTypes });
        }
        var app=CreateWebApp(lanActive);Configure(app);
        try { await app.StartAsync(); }
        catch(IOException) when(lanActive)
        {
            await app.DisposeAsync();lanActive=false;
            health.Set("agent-lan","yellow","HTTPS-порт не открылся. Локальный архив работает.");
            app=CreateWebApp(false);Configure(app);await app.StartAsync();
        }
        baseUrl=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(address=>address.StartsWith("http://",StringComparison.Ordinal)).TrimEnd('/');
        if(demo)await DemoArchive.Prepare(root,baseUrl);
        settings.WebPort=new Uri(baseUrl).Port;settings.Save(root);
        var uiUrl=baseUrl+"/#token="+boot;
        GuardedFiles.WriteAllText(Path.Combine(root,"owner-open.url"),"[InternetShortcut]\nURL="+uiUrl+"\n","публикация адреса интерфейса");
        GuardedFiles.WriteAllText(Path.Combine(root,"instance.json"),
            JsonSerializer.Serialize(new {url=baseUrl,pid=Environment.ProcessId},Settings.Json),"публикация состояния экземпляра");
        ready();
        using var stopping=app.Lifetime.ApplicationStopping.Register(stop.Cancel);
        var exitSignal=ThreadPool.RegisterWaitForSingleObject(exitRequest,(_,_)=>stop.Cancel(),null,-1,true);
        var jobs=new List<Task>();
        if (!IsolatedReview.Enabled)
        {
            if(!demo&&!args.Contains("--no-collector"))
                jobs.Add(ObserveJob(new CodexCollector(store,settings,health).Run(stop.Token),"Codex",health,stop.Token));
            jobs.Add(ObserveJob(back.Run(stop.Token),"Резервные копии",health,stop.Token));
            jobs.Add(ObserveJob(Monitor(store,health,stop.Token),"Проверка состояния",health,stop.Token));
            jobs.Add(ObserveJob(updateMonitor.Run(stop.Token),"Проверка обновлений",health,stop.Token));
            if(watch!=null)jobs.Add(ObserveJob(watch.Run(stop.Token),"Проверка загрузок",health,stop.Token));
        jobs.Add(ObserveJob(importer.Run(stop.Token),"Импорт",health,stop.Token));
            jobs.Add(ObserveJob(modelQueue.Run(stop.Token),"Очередь моделей",health,stop.Token));
            jobs.Add(ObserveJob(modelQueue.Schedule(stop.Token),"Расписание моделей",health,stop.Token));
        }
        if(args.Contains("--headless")||args.Contains("--service"))
        {Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;stop.Cancel();};try{await Task.Delay(Timeout.Infinite,stop.Token);}catch(OperationCanceledException){}}
        else
        {
            // WinForms requires a dedicated STA thread because awaited startup can resume on a pool thread.
            var finished=new TaskCompletionSource();var thread=new Thread(()=>{try{ApplicationConfiguration.Initialize();using var tray=new Tray(root,uiUrl,health,stop);Application.Run(tray);finished.TrySetResult();}catch(Exception e){finished.TrySetException(e);}});thread.SetApartmentState(ApartmentState.STA);thread.Start();await finished.Task;
        }
        exitSignal.Unregister(null);
        var drain=storage.Close();
        stop.Cancel();
        await Task.WhenAll(jobs);
        await drain;
        await health.DrainAsync();
        try
        {
            if(storage.Pending is { } change)
            {
                try
                {
                    change.Progress.Report("stoppingStorage");
                    await pg.StopVerified();
                    await storage.Switch(root,change,binaries);
                }
                catch(Exception error) when(error is IOException or InvalidOperationException or TimeoutException or OperationCanceledException)
                {
                    storage.Failed(change,error);
                }
                Environment.ExitCode=StorageLocation.ReopenExitCode;
            }
        }
        finally
        {
            await app.StopAsync();await app.DisposeAsync();
        }
    }
    private static Access GetAccess(HttpContext c)=>(Access)c.Items["access"]!;
    internal static string? ConfiguredBackupDirectory(string? requested,string root,ReadOnlyFolderGuard? guard=null)
    {
        var readOnly=guard??ProtectedDownloads.Current;
        readOnly.EnsureUsable("папка резервных копий");
        if(string.IsNullOrWhiteSpace(requested))return null;
        var configured=Path.GetFullPath(requested);
        if(StorageLocation.Inside(root,configured))
            throw new ArgumentException("Выбери папку резервных копий вне рабочего хранилища.");
        readOnly.EnsureWritable(configured,"папка резервных копий");
        return configured;
    }
    private static string[]? Sources(string? source)=>string.IsNullOrWhiteSpace(source)?null:source.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
    private static IResult SftpUnavailable(string language)=>Results.Json(new {error=NativeText.Error(language,
        "Операция SFTP не завершена. Проверь доступность сервера, отпечаток ключа, права на папку и целостность копии.","SFTP operation failed.")},statusCode:503);
    private static async Task ObserveJob(Task job,string name,Health health,CancellationToken stop)
    {
        try{await job;if(!stop.IsCancellationRequested)health.Set("worker:"+name,"red","Фоновая служба остановилась: "+name+". Перезапусти архив и проверь её состояние.");}
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
 catch(Exception){health.Set("worker:"+name,"red","Фоновая служба остановилась: "+name+". Перезапусти архив и проверь её состояние.");}
    }
    private static async Task<IResult> SendFile(ArchiveStore store,Access access,Guid id,Health health)
    {
        var f=await store.FileInfo(access,id);return f is null?Results.NotFound():await SendBlob(store,f,health);
    }
    private static async Task<IResult> SendBlob(ArchiveStore store,AttachmentInfo f,Health health)
    {
        var id=f.Id;var path=Path.Combine(store.BlobDirectory,f.Sha256);if(!File.Exists(path)){health.Set("integrity:"+id,"red","Сохранённый файл отсутствует. Нужна проверенная резервная копия.");return Results.NotFound();}
        var stream=File.OpenRead(path);
        try
        {
            if(stream.Length!=f.Size || Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(stream))!=f.Sha256){health.Set("integrity:"+id,"red","Повреждён сохранённый файл. Нужна проверенная резервная копия.");throw new InvalidDataException("Контрольная сумма файла не совпала");}
            stream.Position=0;health.Clear("integrity:"+id);
        }
        catch{await stream.DisposeAsync();throw;}
        var preview=f.Mime is "image/png" or "image/jpeg" or "image/gif" or "image/webp" or "audio/wav" or "audio/mpeg" or "audio/mp4" or "audio/ogg" or "video/mp4" or "video/webm";
        return Results.File(stream,preview?f.Mime:"application/octet-stream",preview?null:f.Name,enableRangeProcessing:false);
    }
    private static async Task Monitor(ArchiveStore store,Health health,CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                await using(var s=await store.Open(ArchiveStore.Human))await s.Scalar<int>("SELECT 1");health.Clear("database");
                foreach(var source in await store.Sources())
                {
                    var key="source:"+source.GetProperty("profile_id").GetString()+":"+source.GetProperty("source").GetString()+":"+source.GetProperty("account").GetString();
                    var label=source.GetProperty("source").GetString();var progress=source.GetProperty("progress");
                    if(!source.GetProperty("enabled").GetBoolean()||!source.GetProperty("connection_enabled").GetBoolean()){health.Clear(key);continue;}
                    if(DateTimeOffset.UtcNow-source.GetProperty("last_seen").GetDateTimeOffset()>TimeSpan.FromMinutes(3)){health.Set(key,"red",label+": нет связи со сборщиком браузера; новые данные не подтверждаются");continue;}
                    if((progress.TryGetProperty("archiveError",out var error)&&error.ValueKind==JsonValueKind.String)||(progress.TryGetProperty("captureError",out error)&&error.ValueKind==JsonValueKind.String)){health.Set(key,"red",label+": сборщик сообщил об ошибке сохранения; проверь раздел источников");continue;}
                    if(progress.TryGetProperty("modelError",out var modelError)&&modelError.ValueKind==JsonValueKind.String){health.Set(key,"red",label+": нет подтверждённой связи с моделью; проверь её подключение");continue;}
                    if((progress.TryGetProperty("manualPause",out var paused)&&paused.ValueKind==JsonValueKind.True)||(progress.TryGetProperty("pausedUntil",out var until)&&until.TryGetInt64(out var millis)&&millis>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())){health.Set(key,"yellow",label+": сбор приостановлен источником; причина в разделе источников");continue;}
                    if((progress.TryGetProperty("filesPending",out var pending)&&pending.TryGetInt64(out var missing)&&missing>0)||(progress.TryGetProperty("missing",out pending)&&pending.TryGetInt64(out missing)&&missing>0)){health.Set(key,"yellow",label+": не все чаты или файлы подтверждены; детали в разделе источников");continue;}
                    if((progress.TryGetProperty("coverageWarning",out var warning)&&warning.ValueKind==JsonValueKind.String)||(progress.TryGetProperty("initialHistoryPending",out var history)&&history.ValueKind==JsonValueKind.True)){health.Set(key,"yellow",label+": сбор всей доступной истории ещё не подтверждён; детали в разделе источников");continue;}
                    health.Clear(key);
                }
            }
            catch{health.Set("database","red","База данных недоступна; запись остановлена");}
            try{await Task.Delay(5000,stop);}catch(OperationCanceledException){return;}
        }
    }
    private static Process? WatchSupervisor(string[] args,CancellationTokenSource stop)
    {
        if(!args.Contains("--service")||!int.TryParse(Option(args,"--supervisor-pid"),out var pid))return null;
        Process? parent=null;
        try
        {
            parent=Process.GetProcessById(pid);
            parent.Exited+=(_,_)=>{try{stop.Cancel();}catch(ObjectDisposedException){}};
            parent.EnableRaisingEvents=true;
            if(parent.HasExited)stop.Cancel();
            return parent;
        }
        catch(Exception e)when(e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            parent?.Dispose();
            stop.Cancel();
            return null;
        }
    }

    internal static bool RestoreInstanceReady(string destination)
    {
        var path=Path.Combine(destination,"instance.json");
        try
        {
            if(!File.Exists(path))return false;
            using var document=JsonDocument.Parse(File.ReadAllBytes(path));
            var root=document.RootElement;
            // In the normal launch the restore child is a supervisor that
            // starts the service as a grandchild, so the pid belongs to that
            // service, not to Process.Start's immediate child. NewTarget has
            // already guaranteed an empty destination, so any valid instance
            // descriptor here can only come from this restore.
            return root.ValueKind==JsonValueKind.Object&&
                root.TryGetProperty("pid",out var pid)&&pid.TryGetInt32(out _)&&
                root.TryGetProperty("url",out var url)&&url.ValueKind==JsonValueKind.String;
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static bool ProcessExited(Process process)
    {
        try { return process.HasExited; }
        catch(Exception error) when(error is ObjectDisposedException or InvalidOperationException) { return true; }
    }

    // Follow the actual restore child until the restored archive is ready or
    // the child exits. This task has no HTTP timeout and ignores the request
    // cancellation token that was detached by MarkNonCancellable.
    internal static async Task<bool> AwaitRestoreOutcome(Process child,string destination,int pollMilliseconds=500)
    {
        try
        {
            while(true)
            {
                if(RestoreInstanceReady(destination))return true;
                if(ProcessExited(child))return RestoreInstanceReady(destination);
                await Task.Delay(pollMilliseconds,CancellationToken.None);
            }
        }
        finally { child.Dispose(); }
    }

    internal static void SetAutostart(bool enabled,string root)
    {
        using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if(Deployment.Portable)throw new InvalidOperationException("Для автозапуска установи программу в обычном режиме.");
        ConfigureRun(key,enabled,root,Environment.ProcessPath!);
    }
    internal sealed record AutostartSnapshot(object? Value);
    internal static AutostartSnapshot CaptureAutostart()
    {
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        return new(key?.GetValue("AlexishArchive",null,RegistryValueOptions.DoNotExpandEnvironmentNames));
    }
    internal static void RestoreAutostart(AutostartSnapshot snapshot)
    {
        using var key=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if(snapshot.Value is null)key.DeleteValue("AlexishArchive",false);
        else key.SetValue("AlexishArchive",snapshot.Value);
    }
    internal static void ConfigureRun(RegistryKey key,bool enabled,string root,string exe)
    {
        if(enabled)
        {
            if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Автозагрузка доступна в собранном EXE");
            var route=Deployment.Installed?Deployment.Current.Load():null;
            // Keep the command valid for both versions. Only the new executable
            // resolves a previous anchor to the verified replacement.
            var path=Deployment.Same(route?.Anchor,root)?route?.PreviousData??root:root;
            key.SetValue("AlexishArchive",$"\"{exe}\" --data \"{path}\"");
        }
        else if(key.GetValue("AlexishArchive") is string old&&old.StartsWith("\""+exe+"\"",StringComparison.OrdinalIgnoreCase))
            key.DeleteValue("AlexishArchive",false);
    }
    public static string? Option(string[] args,string flag){var i=Array.IndexOf(args,flag);return i>=0&&i+1<args.Length?args[i+1]:null;}
  private static string? DiscoverCodex()=>DialogPathPolicy.DiscoverCodex();
}

public sealed class Tray:ApplicationContext
{
    private readonly NotifyIcon icon=new();private readonly System.Windows.Forms.Timer timer=new(){Interval=3000};private string color="";
    private (bool DarkBackground, int Size)? trayAppearance;
    private readonly Health health;private readonly CancellationTokenSource stop;
    private string language;
    public Tray(string root,string url,Health health,CancellationTokenSource stop)
    {
        this.health=health;this.stop=stop;language=NativeText.Language(root);icon.ContextMenuStrip=new ContextMenuStrip();
        icon.ContextMenuStrip.RightToLeft=NativeText.IsRtl(language)?RightToLeft.Yes:RightToLeft.No;
        string Text(string ru,string en)=>NativeText.Get(language,ru,en);
        foreach(var name in new[]{NativeText.OpenArchive(language),Text("Состояние","Status"),Text("Настройки","Settings")})
            icon.ContextMenuStrip.Items.Add(name,null,(_,_)=>ViewerBrowser.Open(root,url));
        var check=icon.ContextMenuStrip.Items.Add(ImportTray.Label(language),null,async(_,_)=>{
            await ImportTray.Scan(icon,url,language,stop.Token);
        });
        check.Enabled=!IsolatedReview.Enabled;
        icon.ContextMenuStrip.Items.Add(Text("Завершить работу (сбор прекратится)","Exit and stop collection"),null,(_,_)=>ExitThread());
        icon.ContextMenuStrip.Opening+=(_,_)=>{
            language=NativeText.Language(root);
            var menu=icon.ContextMenuStrip.Items;
            icon.ContextMenuStrip.RightToLeft=NativeText.IsRtl(language)?RightToLeft.Yes:RightToLeft.No;
            menu[0].Text=NativeText.OpenArchive(language);
            menu[1].Text=Text("Состояние","Status");
            menu[2].Text=Text("Настройки","Settings");
            check.Text=ImportTray.Label(language);
            menu[4].Text=Text("Завершить работу (сбор прекратится)","Exit and stop collection");
            icon.Text=ArchiveIcons.TrayText(health.Color(),language);
        };
        icon.DoubleClick+=(_,_)=>ViewerBrowser.Open(root,url);timer.Tick+=(_,_)=>{
            language=NativeText.Language(root);
            ImportTray.Poll(icon,root,language);
            Update();
        };timer.Start();Update();icon.Visible=true;
        stop.Token.Register(()=>{if(icon.ContextMenuStrip.IsHandleCreated)icon.ContextMenuStrip.BeginInvoke(()=>ExitThread());});
    }
    private void Update()
    {
        ArchiveIcons.RefreshTrayIcon(icon,ref trayAppearance);
        var next=health.Color();if(next==color)return;color=next;
        icon.Text=ArchiveIcons.TrayText(color,language);
    }
    protected override void ExitThreadCore(){stop.Cancel();icon.Visible=false;timer.Stop();base.ExitThreadCore();}
    protected override void Dispose(bool disposing){if(disposing){timer.Dispose();var current=icon.Icon;icon.Dispose();current?.Dispose();}base.Dispose(disposing);}
}
