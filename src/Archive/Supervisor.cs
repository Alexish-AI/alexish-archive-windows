using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace Alexish.Archive;

public static class Supervisor
{
    public static void Run(string anchor,string[] args)
    {
        if(!args.Contains("--after-setup"))ApplicationConfiguration.Initialize();
        var reopen=false;
        do
        {
            var root=new StorageLocation(anchor).StartupSwitch()?.Current??StorageLocation.ActiveRoot(anchor);
            GuardedFiles.EnsureDirectory(root,"подготовка папки архива");
            var health=new Health();health.Set("starting","yellow","Архив запускается");
            using var stop=new CancellationTokenSource();
            var exe=Environment.ProcessPath??throw new InvalidOperationException();
            var si=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true};
            if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))si.ArgumentList.Add(typeof(Program).Assembly.Location);
            for(var i=0;i<args.Length;i++)
            {
                if(args[i]=="--data" && i+1<args.Length){i++;continue;}
                si.ArgumentList.Add(args[i]);
            }
            si.ArgumentList.Add("--data");si.ArgumentList.Add(anchor);si.ArgumentList.Add("--service");
            si.ArgumentList.Add("--supervisor-pid");si.ArgumentList.Add(Environment.ProcessId.ToString());
            si.Environment["DOTNET_NOLOGO"]="1";
            using var child=Process.Start(si)??throw new IOException("Не удалось запустить запись");
            var saved=File.Exists(Path.Combine(root,"settings.json")) && Settings.Load(root).OpenOnStartup;
            using var tray=new SupervisorTray(root,health,stop,child.Id,
                (reopen||args.Contains("--open")||saved)&&!args.Contains("--no-browser"),
                () => child.HasExited && child.ExitCode==StorageLocation.ReopenExitCode,args.Contains("--after-setup"));
            using var exit=new EventWaitHandle(false,EventResetMode.ManualReset,Deployment.StopName(anchor));
            using var observer=new System.Windows.Forms.Timer{Interval=400};
            observer.Tick+=(_,_)=>{if(exit.WaitOne(0)||child.HasExited && child.ExitCode==0)tray.ExitThread();};
            observer.Start();
            // Both tasks are joined after the tray message loop exits. A pending
            // continuation must never need the WinForms thread at that point.
            var monitor=Task.Run(()=>Watch(root,child,health,stop.Token));
            void EndSession(object? sender,Microsoft.Win32.SessionEndingEventArgs e)
            {
                exit.Set();
                if(!child.HasExited)child.WaitForExit(15000);
            }
            Microsoft.Win32.SystemEvents.SessionEnding+=EndSession;
            try{Application.Run(tray);}
            finally{Microsoft.Win32.SystemEvents.SessionEnding-=EndSession;}
            stop.Cancel();monitor.GetAwaiter().GetResult();
            Task.Run(()=>Shutdown(root,child)).GetAwaiter().GetResult();
            reopen=tray.ReloadRequested;
        } while(reopen);
    }
    private static async Task Watch(string root,Process child,Health health,CancellationToken stop)
    {
        using var http=new HttpClient(){Timeout=TimeSpan.FromSeconds(3)};var start=DateTimeOffset.UtcNow;
        while(!stop.IsCancellationRequested)
        {
            try
            {
                if(child.HasExited){health.Set("recorder","red","Процесс записи остановился. Открой состояние архива.");health.Clear("starting");}
                else if(File.Exists(Path.Combine(root,"instance.json")))
                {
                    using var state=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root,"instance.json"),stop));
                    if(state.RootElement.GetProperty("pid").GetInt32()!=child.Id)throw new IOException("Старое состояние процесса");
                    var color=(await http.GetFromJsonAsync<JsonElement>(state.RootElement.GetProperty("url").GetString()+"/healthz",stop)).GetProperty("color").GetString();
                    health.Clear("starting");health.Clear("recorder");if(color=="green")health.Clear("service");else health.Set("service",color!,"Есть вопросы в состоянии архива");
                }
                else if(DateTimeOffset.UtcNow-start>TimeSpan.FromSeconds(60)){health.Set("recorder","red","Запись не запустилась. Данные не очищены.");health.Clear("starting");}
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
            catch{if(DateTimeOffset.UtcNow-start>TimeSpan.FromSeconds(30)){health.Set("recorder","red","Процесс записи не отвечает");health.Clear("starting");}}
            try{await Task.Delay(3000,stop);}catch(OperationCanceledException){return;}
        }
    }
    private static async Task Shutdown(string root,Process child)
    {
        if(child.HasExited)return;
        try
        {
            if(EventWaitHandle.TryOpenExisting(Deployment.StopName(StorageLocation.AnchorFor(root)),out var exit))
            {
                using(exit)exit.Set();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(35));
                return;
            }
            var tokenUrl=await ViewerBrowser.WaitForUrl(root,child.Id)??throw new IOException();
            var uri=new Uri(tokenUrl);var token=uri.Fragment[7..];var baseUrl=uri.GetLeftPart(UriPartial.Authority);
            using var handler=new HttpClientHandler{CookieContainer=new CookieContainer()};using var client=new HttpClient(handler){Timeout=TimeSpan.FromSeconds(5)};
            await client.PostAsJsonAsync(baseUrl+"/api/session",new{token});using var request=new HttpRequestMessage(HttpMethod.Post,baseUrl+"/api/shutdown");request.Headers.Add("X-Archive-UI","1");await client.SendAsync(request);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));await child.WaitForExitAsync(timeout.Token);
        }
        catch{ /* Leave a busy service intact. The storage lease blocks a second writer. */ }
    }
    public static string ReadUrl(string root)=>File.ReadAllLines(Path.Combine(root,"owner-open.url")).First(x=>x.StartsWith("URL="))[4..].Trim();
}
public sealed class SupervisorTray:ApplicationContext
{
    private readonly NotifyIcon icon=new();private readonly System.Windows.Forms.Timer timer=new(){Interval=3000};private readonly Health health;private readonly CancellationTokenSource stop;
    private readonly string root;
    private string color="";
    private string language="";
    private (bool DarkBackground, int Size)? trayAppearance;
    public bool ReloadRequested {get;private set;}
    public SupervisorTray(string root,Health health,CancellationTokenSource stop,int serviceId,bool openOnStartup,Func<bool> reload,bool showSearch=false)
    {
        this.root=root;this.health=health;this.stop=stop;icon.ContextMenuStrip=new ContextMenuStrip();
        language=NativeText.Language(root);
        icon.ContextMenuStrip.RightToLeft=NativeText.IsRtl(language)?RightToLeft.Yes:RightToLeft.No;
        string Text(string ru,string en)=>NativeText.Get(language,ru,en);
        var opening=false;
        async Task Open(string? section=null)
        {
            if(opening)return;
            opening=true;
            try
            {
                var url=await ViewerBrowser.WaitForUrl(root,serviceId,stop.Token);
                if(!stop.IsCancellationRequested && url is not null)
                {
                    if (section is not null) url=new UriBuilder(url){Query="section="+Uri.EscapeDataString(section)}.Uri.AbsoluteUri;
                    ViewerBrowser.Open(root,url);
                }
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
            catch(Exception)
            {
                if(!stop.IsCancellationRequested)
                    MessageBox.Show(Text("Не удалось открыть окно архива.","The archive window could not open."), "Alexish Archive", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { opening=false; }
        }
        async Task<JsonElement?> Send(string route,HttpMethod method,object? value)
        {
            var url=await ViewerBrowser.WaitForUrl(root,serviceId,stop.Token) ?? throw new IOException();
            var uri=new Uri(url);
            using var handler=new HttpClientHandler{CookieContainer=new System.Net.CookieContainer()};
            using var client=new HttpClient(handler){BaseAddress=new Uri(uri.GetLeftPart(UriPartial.Authority)),Timeout=TimeSpan.FromMinutes(30)};
            using var login=await client.PostAsJsonAsync("/api/session",new {token=uri.Fragment[7..]},stop.Token);
            login.EnsureSuccessStatusCode();
            using var request=new HttpRequestMessage(method,route);
            request.Headers.Add("X-Archive-UI","1");
            if(value is not null)request.Content=JsonContent.Create(value);
            using var result=await client.SendAsync(request,stop.Token);
            var text=await result.Content.ReadAsStringAsync(stop.Token);
            if(!result.IsSuccessStatusCode)throw new IOException(text);
            if(text.Length==0)return null;
            using var document=JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        async Task Command(string route,HttpMethod method,object? value,string success)
        {
            try
            {
                var response=await Send(route,method,value);
                if(success.Length>0)
                {
                    var partial=response is {} payload && payload.TryGetProperty("sftpUploaded",out var remote) && remote.ValueKind==JsonValueKind.False;
                    var notifications=Settings.Load(root);
                    if(partial?notifications.NotifyProblems:notifications.NotifyBackups)
                        icon.ShowBalloonTip(4500,"Alexish Archive",partial?Text("Копия сохранена локально. Отправка на SFTP не завершена.","The local backup succeeded. SFTP upload failed."):success,
                            partial?ToolTipIcon.Warning:ToolTipIcon.Info);
                }
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
            catch{if(Settings.Load(root).NotifyProblems)icon.ShowBalloonTip(7000,"Alexish Archive",Text("Действие не завершено. Проверь настройки архива.","The action failed. Check the archive settings."),ToolTipIcon.Warning);}
        }
        async Task CheckDownloads()
        {
            try
            {
                var state=await Send("/api/import-watch",HttpMethod.Get,null)??throw new IOException();
                var current=JsonSerializer.Deserialize<ImportSettings>(state.GetProperty("settings").GetRawText(),Settings.Json)!;
                if(!current.Folders.Any(folder=>folder.Enabled))
                {
                    var suggested=state.TryGetProperty("suggested",out var suggestion)&&suggestion.ValueKind==JsonValueKind.String?suggestion.GetString():null;
                    icon.ShowBalloonTip(4500,"Alexish Archive",Text("Выбери папку выгрузок для проверки. По умолчанию предложена системная папка «Загрузки».","Choose the export folder to check. The system Downloads folder is suggested by default."),ToolTipIcon.Info);
                    var selection=await Send("/api/browse-directory",HttpMethod.Post,new{purpose="import",initial=suggested??""});
                    var path=selection is {} chosen && chosen.TryGetProperty("path",out var selected)&&selected.ValueKind==JsonValueKind.String?selected.GetString():null;
                    if(string.IsNullOrWhiteSpace(path))
                    {
                        icon.ShowBalloonTip(5500,"Alexish Archive",Text("Папка не выбрана. Проверка загрузок не началась.","No folder selected. Checking downloads was not started."),ToolTipIcon.Info);
                        return;
                    }
                    var existingFolder=current.Folders.FirstOrDefault(folder=>string.Equals(folder.Path,path,StringComparison.OrdinalIgnoreCase));
                    current=current with{Folders=existingFolder is not null
                        ?current.Folders.Select(folder=>folder==existingFolder?folder with{Enabled=true}:folder).ToArray()
                        :current.Folders.Append(new ImportFolder(path,"",true)).ToArray()};
                    await Send("/api/import-watch",HttpMethod.Put,current);
                }
                icon.ShowBalloonTip(3500,"Alexish Archive",Text("Проверка загрузок началась…","Checking downloads…"),ToolTipIcon.Info);
                var result=await Send("/api/import-watch/check",HttpMethod.Post,null)??throw new IOException();
                var outcome=result.GetProperty("state").GetString()??"empty";
                var added=result.TryGetProperty("newImports",out var created)?created.GetInt32():0;
                var reason=result.TryGetProperty("reason",out var why)&&why.ValueKind==JsonValueKind.String?why.GetString():null;
                string Explain(string? code)=>code switch
                {
                    "folder"=>Text("папка выгрузок недоступна. Проверь путь в разделе «Импорт и сбор данных».","the export folder is unavailable. Check its path in Import and collection."),
                    "account"=>Text("не удалось определить аккаунт. Укажи его для папки в разделе «Импорт и сбор данных».","the account could not be determined. Set it for the folder in Import and collection."),
                    "storage"=>Text("не удалось прочитать файл или сохранить данные. Проверь доступ к файлу, свободное место и хранилище.","the file could not be read or stored. Check access, free space and archive storage."),
                    _=>Text("проверь папки импорта в разделе «Импорт и сбор данных» и повтори попытку.","check the import folders in Import and collection and try again.")
                };
                var message=outcome switch
                {
                    "new"=>NativeText.Format(language,"Найдены новые выгрузки: {0}. Они поставлены на импорт.","Found new exports: {0}. They were queued for import.",added),
                    "already"=>Text("Все найденные выгрузки уже импортированы.","All found exports are already imported."),
                    "empty"=>Text("Выгрузки не найдены.","No exports found."),
                    "no-folder"=>Text("Папка выгрузок не выбрана. Проверка не выполнена.","No export folder is selected. The check was not started."),
                    _=>NativeText.Format(language,"Ошибка проверки: {0}","Check failed: {0}",Explain(reason))
                };
                icon.ShowBalloonTip(7500,"Alexish Archive",message,outcome=="error"?ToolTipIcon.Warning:ToolTipIcon.Info);
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
            catch
            {
                icon.ShowBalloonTip(7500,"Alexish Archive",Text("Не удалось проверить загрузки: архив недоступен или не принят выбранный путь. Проверь доступ к архиву и повтори попытку.","Could not check downloads: the archive is unavailable or the selected path was rejected. Check archive access and try again."),ToolTipIcon.Warning);
            }
        }
        var open=icon.ContextMenuStrip.Items.Add(NativeText.OpenArchive(language),null,async(_,_)=>await Open());
        var check=icon.ContextMenuStrip.Items.Add(ImportTray.Label(language),null,
            async(_,_)=>await CheckDownloads());
        var pause=icon.ContextMenuStrip.Items.Add(Text("Приостановить сбор","Pause collection"));
        pause.Click+=async(_,_)=>await Command("/api/collection-pause",HttpMethod.Put,new{paused=!Settings.Load(root).CollectionPaused},"");
        var tasks=icon.ContextMenuStrip.Items.Add(Text("Текущие задачи","Current tasks"),null,async(_,_)=>await Open("tasks"));
        var backup=icon.ContextMenuStrip.Items.Add(Text("Создать резервную копию","Create backup"),null,
            async(_,_)=>await Command("/api/backup",HttpMethod.Post,null,Text("Резервная копия сохранена.","Backup saved.")));
        var settings=icon.ContextMenuStrip.Items.Add(Text("Настройки","Settings"),null,async(_,_)=>await Open("settings"));
        var exit=icon.ContextMenuStrip.Items.Add(Text("Выход","Exit"),null,(_,_)=>ExitThread());
        if (IsolatedReview.Enabled) check.Enabled = pause.Enabled = backup.Enabled = false;
        icon.ContextMenuStrip.Opening+=(_,_)=>{
            language=NativeText.Language(root);
            icon.ContextMenuStrip.RightToLeft=NativeText.IsRtl(language)?RightToLeft.Yes:RightToLeft.No;
            open.Text=NativeText.OpenArchive(language);
            check.Text=ImportTray.Label(language);
            pause.Text=Settings.Load(root).CollectionPaused?Text("Возобновить сбор","Resume collection"):Text("Приостановить сбор","Pause collection");
            tasks.Text=Text("Текущие задачи","Current tasks");backup.Text=Text("Создать резервную копию","Create backup");
            settings.Text=Text("Настройки","Settings");exit.Text=Text("Выход","Exit");
        };
        icon.BalloonTipClicked+=async(_,_)=>await Open("settings");
        icon.DoubleClick+=async(_,_)=>await Open();
        timer.Tick+=(_,_)=>{
            if(reload()){ReloadRequested=true;ExitThread();}
            else
            {
                var nextLanguage=NativeText.Language(root);
                if(nextLanguage!=language){language=nextLanguage;color="";}
                ImportTray.Poll(icon,root,language);
                Refresh();
            }
        };
        timer.Start();Refresh();icon.Visible=true;
        if(openOnStartup)
        {
            // Schedule after the WinForms message loop starts so the dialog runs on the tray thread.
            EventHandler? onIdle=null;
            onIdle=async(_,_)=>{Application.Idle-=onIdle;await Open(showSearch?"search":null);};
            Application.Idle+=onIdle;
        }
    }
    private void Refresh()
    {
        ArchiveIcons.RefreshTrayIcon(icon,ref trayAppearance);
        var value=health.Color();if(value==color)return;var previous=color;color=value;
        icon.Text=IsolatedReview.Enabled ? NativeText.Get(language,"Alexish Archive · Приёмка","Alexish Archive · Review") : ArchiveIcons.TrayText(color,language);
        if(color=="red"&&previous.Length>0&&Settings.Load(root).NotifyProblems)icon.ShowBalloonTip(7000,"Alexish Archive",NativeText.Get(language,
            "Запись требует проверки. Открой состояние через значок в трее.","Recording needs attention. Open the archive status from the tray."),ToolTipIcon.None);
    }
    protected override void ExitThreadCore(){stop.Cancel();icon.Visible=false;timer.Stop();base.ExitThreadCore();}
    protected override void Dispose(bool disposing){if(disposing){timer.Dispose();var current=icon.Icon;icon.Dispose();current?.Dispose();}base.Dispose(disposing);}
}
