using System.Text.Json;
using Microsoft.Win32;

namespace Alexish.Archive;

internal sealed class SetupPlan
{
    public int Page {get;set;}
    public string Language {get;set;}="ru";
    public string Theme {get;set;}="system";
    public int Mode {get;set;}
    public string Folder {get;set;}=Deployment.DefaultData;
    public string Backup {get;set;}="";
    public ImportSettings Watch {get;set;}=new([]);
    public bool ChangeWatch {get;set;}
    public bool Start {get;set;}
    public bool ChangeStart {get;set;}
    public bool ChangeBackup {get;set;}
    public bool? AutoBackup {get;set;}
    public long? BackupRevision {get;set;}
    public Dictionary<string,string> DialogPaths {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public bool ChangeAppearance {get;set;}
    public bool Notify {get;set;}=true;
    public int Hours {get;set;}=24;
    public int Days {get;set;}
    public string Destination {get;set;}="";
    public int ModelType {get;set;}
    public string Endpoint {get;set;}="";
    public string Model {get;set;}="";
    // Never persist entered API keys, even in a draft.
    [System.Text.Json.Serialization.JsonIgnore]public string? Secret {get;set;}
}

internal sealed class SetupWizard:Form
{
    private readonly SetupPlan plan;
    private readonly string draft;
    private readonly bool live;
    private readonly Action<string,string>? rememberPath;
    private readonly Panel content=new(){Dock=DockStyle.Fill,AutoScroll=true};
    private readonly Label heading=new(){Dock=DockStyle.Top,Height=48,Font=new Font("Segoe UI Semibold",18)};
    private readonly Label step=new(){Dock=DockStyle.Top,Height=34,Font=new Font("Segoe UI Semibold",10)};
    private readonly Label error=new(){Dock=DockStyle.Bottom,Height=44};
    private readonly FlowLayoutPanel buttons=new(){Dock=DockStyle.Bottom,Height=52,FlowDirection=FlowDirection.RightToLeft};
    private readonly Button next=new(){Name="Next"},skip=new(){Name="Later"},back=new(){Name="Back"};
    private Action read=()=>{};
    private static readonly string[] LanguageNames=["Русский","English","Español","Deutsch","Français","Português (Brasil)","简体中文","日本語","한국어","العربية"];
    private string Language=>NativeText.Normalize(plan.Language);
    private bool Rtl=>NativeText.IsRtl(Language);
    private string T(string ru,string en)=>NativeText.Get(Language,ru,en);
    private static int active;
    internal static string FolderInitial(SetupPlan p,string purpose,string? current)
        =>DialogPathPolicy.Initial(p.DialogPaths,null,p.Destination,p.Folder,purpose,current,
            ()=>DialogPathPolicy.DiscoverCodex(),ExportWatch.Downloads);

    internal SetupWizard(SetupPlan initial,string path,bool live,Action<string,string>? rememberPath=null)
    {
        plan=initial;draft=path;this.live=live;this.rememberPath=rememberPath;
        if(File.Exists(path))
        {
            var draftTime=File.GetLastWriteTimeUtc(path);
            plan=StorageLocation.Read<SetupPlan>(path);
            if(plan.ModelType!=0&&plan.Page==6)plan.Page=5;
            plan.DialogPaths=new(plan.DialogPaths??new(),StringComparer.OrdinalIgnoreCase);
            foreach(var (purpose,saved) in initial.DialogPaths)
                if(!plan.DialogPaths.ContainsKey(purpose))plan.DialogPaths[purpose]=saved;
            var settingsPath=Path.Combine(Path.GetDirectoryName(path)??"","settings.json");
            var settingsNewer=File.Exists(settingsPath)&&File.GetLastWriteTimeUtc(settingsPath)>draftTime;
            var revisionMismatch=plan.BackupRevision is long draftRevision&&initial.BackupRevision is long currentRevision&&draftRevision!=currentRevision;
            var staleBackup=revisionMismatch||(plan.BackupRevision is null&&settingsNewer);
            if(staleBackup)
            {
                // A later explicit save of the backup section wins over an
                // unfinished wizard. This includes the legacy draft format
                // that predates BackupRevision: its file timestamp is used.
                plan.AutoBackup=initial.AutoBackup;
                plan.Destination=initial.Destination;
                plan.Hours=initial.Hours;
                plan.Days=initial.Days;
                plan.Notify=initial.Notify;
                plan.BackupRevision=initial.BackupRevision;
            }
            else
            {
                plan.AutoBackup??=initial.AutoBackup;
                plan.BackupRevision??=initial.BackupRevision;
            }
        }
        plan.DialogPaths=new(plan.DialogPaths??new(),StringComparer.OrdinalIgnoreCase);
        plan.AutoBackup??=initial.AutoBackup;
        plan.BackupRevision??=initial.BackupRevision;
        originalLanguage=initial.Language;originalTheme=initial.Theme;
        if(live){plan.Folder=initial.Folder;plan.Mode=1;}
        plan.Page=Math.Clamp(plan.Page,0,6);
        Text="Alexish Archive";ClientSize=new Size(714,588);MinimumSize=new Size(640,540);
        StartPosition=FormStartPosition.CenterScreen;AutoScaleMode=AutoScaleMode.Dpi;Padding=new Padding(30,24,30,18);
        Font=new Font("Segoe UI",10);Icon=Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        Controls.AddRange([content,error,buttons,heading,step]);
        foreach(var b in new[]{next,skip,back})
        {
            b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderSize=0;b.AutoSize=true;
            b.MinimumSize=new Size(98,38);b.Padding=new Padding(10,3,10,3);
            buttons.Controls.Add(b);
        }
        next.Click+=(_,_)=>Advance(false);
        skip.Click+=(_,_)=>Advance(true);
        back.Click+=(_,_)=>{read();plan.Page--;SaveDraft();Render();};
        FormClosing+=(_,_)=>{if(DialogResult!=DialogResult.OK){read();SaveDraft();}};
        Render();
    }
    private void SaveDraft()
    {
        try{StorageLocation.Write(draft,plan);}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException)
        { error.Text=T("Не удалось сохранить черновик.","Could not save your progress."); }
    }
    private async void Advance(bool later)
    {
        try
        {
            read();
            switch(plan.Page)
            {
                case 0:
                    if(later){plan.Language=originalLanguage;plan.Theme=originalTheme;}
                    plan.ChangeAppearance=!later;break;
                case 1:
                    if(!live&&plan.Mode==2)
                    {
                        buttons.Enabled=content.Enabled=false;
                        error.Text=T("Проверка резервной копии…","Checking the backup…");
                        try{await Task.Run(()=>ValidateTarget(plan));}
                        finally{buttons.Enabled=content.Enabled=true;}
                        if(IsDisposed||!Visible)return;
                    }
                    else if(!live)ValidateTarget(plan);
                    break;
                case 2:
                    plan.ChangeWatch=!later&&(live||plan.Mode!=1||plan.Watch.Enabled);
                    if(!later&&plan.Watch.Enabled)ValidateWatch(plan);
                    break;
                case 3:plan.ChangeStart=!later&&(live||plan.Mode!=1||plan.Start);break;
                case 4:
                    plan.ChangeBackup=!later&&(live||plan.Mode!=1||plan.Destination.Length>0);
                    if(plan.ChangeBackup)ValidateBackup(plan);
                    break;
                case 5:
                    if(later)plan.ModelType=0;
                    if(plan.ModelType!=0)
                    {
                        var uri=ArchiveModels.Endpoint(plan.Endpoint);
                        if((plan.ModelType==1&&!uri.IsLoopback)||string.IsNullOrWhiteSpace(plan.Model)||plan.Model.Length>100||
                            plan.Secret?.Length>4096||plan.Secret?.IndexOfAny(['\r','\n','\0'])>=0)
                            throw new ArgumentException(T("Проверь адрес и имя модели.","Check the endpoint and model name."));
                    }
                    break;
                case 6:DialogResult=DialogResult.OK;Close();return;
            }
            plan.Page++;SaveDraft();Render();
        }
        catch(Exception e)
        {
            error.Text=Language=="ru"&&e is (ArgumentException or InvalidOperationException or InvalidDataException)?e.Message:
                T("Проверь доступ к выбранной папке и свободное место.","Check the folder, available space or entered values. Existing data are preserved.");
        }
    }

    private string originalLanguage="",originalTheme="";
    private void Render()
    {
        if(originalLanguage.Length==0){originalLanguage=plan.Language;originalTheme=plan.Theme;}
        SuspendLayout();error.Text="";
        RightToLeft=Rtl?System.Windows.Forms.RightToLeft.Yes:System.Windows.Forms.RightToLeft.No;RightToLeftLayout=Rtl;
        buttons.FlowDirection=Rtl?FlowDirection.LeftToRight:FlowDirection.RightToLeft;
        while(content.Controls.Count>0)content.Controls[0].Dispose();
        read=()=>{};
        string[] titles=[T("Язык и оформление","Language and appearance"),T("Где хранить архив","Archive location"),
            T("Автоматический импорт","Automatic import"),T("Запуск вместе с Windows","Start with Windows"),
            T("Резервные копии","Backups"),T("Модель для работы с архивом","Connect a model"),T("Всё готово","Ready to start")];
        heading.Text=titles[plan.Page];step.Text=$"Alexish Archive     /     {plan.Page+1}   ·   7";
        next.Text=plan.Page==6?T("Открыть поиск","Open search"):T("Далее","Next");
        skip.Text=T("Настроить позже","Set up later");back.Text=T("Назад","Back");
        back.Visible=plan.Page!=0;skip.Visible=plan.Page is not (1 or 6);
        int y=3;
        void Note(string text,int height=48)
        {
            var label=new Label{Left=0,Top=y,Width=610,Height=height,Text=text,UseMnemonic=false,AutoEllipsis=true};
            content.Controls.Add(label);y+=height+5;
        }
        TInput Add<TInput>(TInput input,int h=36) where TInput:Control
        {
            input.SetBounds(0,y,595,h);content.Controls.Add(input);y+=h+9;return input;
        }
        ComboBox Pick(string name,int current,params string[] values)
        {
            var box=Add(new ComboBox{Name=name,DropDownStyle=ComboBoxStyle.DropDownList});
            box.Items.AddRange(values);box.SelectedIndex=Math.Max(0,current);return box;
        }
        CheckBox Check(string name,string label,bool value)=>Add(new CheckBox{Name=name,Text=label,Checked=value},30);
        TextBox Folder(string name,string label,string path,string purpose)
        {
            Note(label,24);
            var box=new TextBox{Name=name,Text=path,Left=0,Top=y,Width=482};
            var browse=new Button{Text=T("Обзор…","Browse…"),Left=490,Top=y-2,Width=106,Height=30,FlatStyle=FlatStyle.Flat};
            browse.Click+=(_,_)=>{
                var initial=FolderInitial(plan,purpose,box.Text);
                var selected=NativeFolderDialog.Pick(purpose,label,initial,this);
                if(selected is not null){
                    box.Text=selected;plan.DialogPaths[purpose]=selected;SaveDraft();rememberPath?.Invoke(purpose,selected);
                }
            };
            content.Controls.AddRange([box,browse]);y+=43;return box;
        }
        NumericUpDown Count(string name,string label,int value,int max,int min=0)
        {
            var field=new NumericUpDown{Name=name,Minimum=min,Maximum=max,Value=Math.Clamp(value,min,max),Left=0,Top=y,Width=110};
            content.Controls.Add(field);content.Controls.Add(new Label{Left=124,Top=y+2,Width=475,Height=32,Text=label});y+=40;return field;
        }
        switch(plan.Page)
        {
            case 0:
                Note(T("Выбери удобный вид. Всё можно изменить позже в настройках.","Choose how Archive looks. You can change these settings later."));
                Note("Язык  /  Language",24);
                var initialLanguageIndex=Math.Max(0,Array.IndexOf(NativeText.Supported,Language));
                var language=Pick("Language",initialLanguageIndex,LanguageNames);
                Note(T("Оформление","Theme"),24);
                var themes=new[]{"system","light","dark"};
                var theme=Pick("Theme",Array.IndexOf(themes,plan.Theme),T("Как в Windows","Use Windows setting"),T("Светлое","Light"),T("Тёмное","Dark"));
                Note(T("Данные остаются на этом компьютере. Архив работает без подключения к модели.","Your data stay on this PC. Archive works without a model."));
                // An unsupported stored selection is shown as the English
                // fallback; it is preserved verbatim while the picker still
                // displays that fallback. Any real picker change (including a
                // programmatic SelectedIndex change followed by read()) wins.
                read=()=>{
                    var selected=Math.Max(0,language.SelectedIndex);
                    var current=Array.IndexOf(NativeText.Supported,NativeText.Normalize(plan.Language));
                    if(selected!=current)plan.Language=NativeText.Supported[selected];
                    plan.Theme=themes[theme.SelectedIndex];
                };
                language.SelectionChangeCommitted+=(_,_)=>{read();Render();};
                theme.SelectionChangeCommitted+=(_,_)=>{read();Render();};break;
            case 1:
                if(live)
                {
                    Note(plan.Folder,76);Note(T("Для переноса открой «Настройки» → «Хранилище». Здесь папка не меняется.",
                        "To move your archive, use Settings → Storage. This step keeps the active folder."));
                    break;
                }
                var mode=Pick("Mode",plan.Mode,T("Создать новый архив","Create a new archive"),T("Подключить существующий","Use an existing archive"),
                    T("Восстановить из копии","Restore from a backup"));
                var folder=Folder("Folder",T("Папка архива","Archive folder"),plan.Folder,"storage");
                TextBox? restore=null;
                if(plan.Mode==2)restore=Folder("Restore",T("Папка с резервной копией","Backup folder"),plan.Backup,"restore");
                var space=Add(new Label(),42);
                void UpdateSpace()
                {
                    try{
                        var available=new DriveInfo(Path.GetPathRoot(ExportWatch.Local(folder.Text,false))!).AvailableFreeSpace;
                        space.Text=(available<1L<<30?T("Мало места · ","Low space · "):"")+T("Свободно ","Available ")+(available/1073741824d).ToString("N1")+" GiB";
                    }catch{space.Text=T("Выбери локальную папку на доступном диске.","Choose a folder on an available local drive.");}
                }
                UpdateSpace();folder.TextChanged+=(_,_)=>UpdateSpace();
                Note(plan.Mode==1?T("Выбирай только своё доверенное хранилище. Для старой версии сначала выполни обновление установщиком.",
                    "Only connect trusted storage from your Windows account. Use Setup to upgrade an older archive."):
                    T("Нужна новая или пустая папка, отдельная от программы. Восстанавливай только собственные проверенные копии.",
                    "Use a new or empty folder outside the application. Restore only trusted backups."),68);
                read=()=>{plan.Folder=folder.Text.Trim();plan.Mode=mode.SelectedIndex;plan.Backup=restore?.Text.Trim()??plan.Backup;};
                mode.SelectionChangeCommitted+=(_,_)=>{read();Render();};break;
            case 2:
                var opts=plan.Watch;
                var enabled=Check("AutoImport",T("Проверять папки при запуске и при появлении файлов","Scan at startup and when files appear"),opts.Enabled);
                Note(T("Выгрузки ChatGPT, Claude, Grok, DeepSeek и Gemini обрабатываются локально. Если аккаунт не определится, укажи его в разделе «Автоимпорт».",
                    "Known ChatGPT, Claude, Grok, DeepSeek and Gemini exports are processed locally. If needed, specify an account in Auto-import."),52);
                var paths=Add(new ListBox{Name="Folders",HorizontalScrollbar=true},72);
                paths.Items.AddRange(opts.Folders.Select(f=>f.Path).ToArray());
                if(paths.Items.Count==0&&ExportWatch.Downloads() is string suggested)paths.Items.Add(suggested);
                var row=Add(new FlowLayoutPanel(),40);
                var plus=new Button{Text=T("Добавить папку","Add folder"),AutoSize=true,FlatStyle=FlatStyle.Flat};
                var minus=new Button{Text=T("Убрать","Remove"),AutoSize=true,FlatStyle=FlatStyle.Flat};
                row.Controls.AddRange([plus,minus]);
                plus.Click+=(_,_)=>{
                    var initial=FolderInitial(plan,"import",null);
                    var selected=NativeFolderDialog.Pick("import",T("Папка выгрузок","Export folder"),initial,this);
                    if(selected is not null){
                        plan.DialogPaths["import"]=selected;if(!paths.Items.Contains(selected))paths.Items.Add(selected);
                        SaveDraft();rememberPath?.Invoke("import",selected);
                    }
                };
                minus.Click+=(_,_)=>{if(paths.SelectedIndex>=0)paths.Items.RemoveAt(paths.SelectedIndex);};
                var minutes=Count("Minutes",T("Минут между проверками","Minutes between scans"),opts.Minutes,1440,1);
                var notify=Check("ImportNotify",T("Сообщать о новых данных и проблемах","Notify about new data and issues"),opts.Notify);
                var actions=new[]{"leave","copy","move"};
                var action=Pick("Action",Array.IndexOf(actions,opts.Action),T("Оставить выгрузку на месте","Leave exports in place"),
                    T("Скопировать после импорта","Copy after import"),T("Переместить после проверки копии","Move after verification"));
                TextBox? destination=null;
                if(action.SelectedIndex!=0)destination=Folder("Target",T("Отдельная папка для выгрузок","Separate folder for exports"),opts.Destination??"","import-destination");
                read=()=>{plan.Watch=new(paths.Items.Cast<string>().Select(p=>opts.Folders.FirstOrDefault(f=>Deployment.Same(f.Path,p))??new ImportFolder(p)).ToArray(),
                    enabled.Checked,opts.Paused&&opts.Enabled,(int)minutes.Value,notify.Checked,actions[action.SelectedIndex],destination?.Text.Trim());};
                action.SelectionChangeCommitted+=(_,_)=>{read();Render();};break;
            case 3:
                var start=Check("Start",T("Запускать Alexish Archive при входе в Windows","Start Alexish Archive when I sign in"),plan.Start);
                start.Enabled=!Deployment.Portable;
                Note(T("Пока приложение работает в трее, оно проверяет папки и создаёт копии по расписанию. Закрытие вкладки браузера не мешает этим задачам.",
                    "While the app is in the tray, it monitors folders and runs scheduled backups. You can close the browser tab."),84);
                if(!start.Enabled)Note(T("Для автозапуска нужна обычная установка.","Autostart requires a standard installation."));
                read=()=>plan.Start=start.Checked;break;
            case 4:
                var automatic=Check("AutoBackup",T("Автоматически создавать резервные копии","Create backups automatically"),plan.AutoBackup==true);
                Note(T("Без этой отметки копии по расписанию не создаются. Папку и расписание можно сохранить для ручного запуска или включить позже.",
                    "Without this option no scheduled backups are created. You can keep the folder and schedule for manual backups or enable them later."),52);
                var path=Folder("Backups",T("Папка резервных копий","Backup folder"),plan.Destination,"backup");
                Note(T("По возможности выбери другой физический накопитель. Каждая копия проверяется по SHA-256. SFTP можно подключить отдельно.",
                    "Prefer another physical drive. Each backup is checked with SHA-256. SFTP is optional and available in Settings."),74);
                var hours=Count("Hours",T("Период в часах · 0 для ручного запуска","Interval in hours · 0 for manual backups"),plan.Hours,720);
                var days=Count("Days",T("Хранить дней · 0 без ограничения","Days to keep · 0 keeps all backups"),plan.Days,3650);
                var issues=Check("Notify",T("Уведомлять о проблемах","Notify about issues"),plan.Notify);
                read=()=>{plan.AutoBackup=automatic.Checked;plan.Hours=(int)hours.Value;plan.Days=(int)days.Value;plan.Destination=path.Text.Trim();plan.Notify=issues.Checked;};break;
            case 5:
                Note(T("Подключение необязательно. Доступ к данным и задания включаются отдельно. Сейчас запросов не будет.",
                    "Optional. Set up access and tasks separately. No requests will be made during setup."),64);
                var type=Pick("ModelType",plan.ModelType,T("Без новой модели","No new model"),T("Локальная","Local"),T("Облачная","Cloud"));
                if(plan.ModelType!=0)
                {
                    Note(T("Базовый адрес API · совместимый с OpenAI","OpenAI-compatible API base URL"),24);
                    var endpoint=Add(new TextBox{Name="Endpoint",Text=plan.Endpoint});
                    Note(T("Имя модели","Model name"),24);
                    var model=Add(new TextBox{Name="Model",Text=plan.Model});
                    Note(T("Ключ, если нужен · в черновике не сохраняется","Key if required · never saved in drafts"),24);
                    var secret=Add(new TextBox{Name="Key",UseSystemPasswordChar=true,Text=plan.Secret??""});
                    read=()=>{plan.ModelType=type.SelectedIndex;plan.Model=model.Text.Trim();plan.Endpoint=endpoint.Text.Trim();plan.Secret=secret.Text;};
                }
                else read=()=>plan.ModelType=type.SelectedIndex;
                type.SelectionChangeCommitted+=(_,_)=>{read();Render();};break;
            case 6:
                string Change(bool apply,string text)=>apply?text:T("без изменений","unchanged");
                string Yes(bool on)=>on?T("включено","on"):T("выключено","off");
                Note(T("Хранилище","Storage")+"   ·   "+plan.Folder,59);
                Note(T("Импорт","Import")+"   ·   "+Change(plan.ChangeWatch,Yes(plan.Watch.Enabled)+(plan.Watch.Enabled?$"   ·   {plan.Watch.Folders.Length}   ·   {T(plan.Watch.Action switch{"move"=>"переместить","copy"=>"копировать",_=>"оставить"},plan.Watch.Action switch{"move"=>"Move","copy"=>"Copy",_=>"Leave in place"})}":"")));
                Note(T("Автозапуск","Autostart")+"   ·   "+Change(plan.ChangeStart,Yes(plan.Start)));
                var copies=plan.AutoBackup==true
                    ?T("автоматически","automatic")+"   ·   "+plan.Destination+"   ·   "+plan.Hours+T(" ч"," h")
                    :T("автоматически выключены","automatic backups off")+(plan.Destination.Length>0?"   ·   "+plan.Destination:"");
                Note(T("Копии","Backups")+"   ·   "+Change(plan.ChangeBackup,copies),62);
                Note(T("Новая модель","New model")+"   ·   "+(plan.ModelType!=0?plan.Model:T("нет","none")));
                Note(T("Все параметры доступны в настройках.","You can revisit these options in Settings."));
                break;
        }
        var dark=plan.Theme=="dark"||plan.Theme=="system"&&Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;
        var accent=dark?Color.FromArgb(153,195,255):Color.FromArgb(34,84,169);
        BackColor=dark?Color.FromArgb(26,29,34):Color.White;ForeColor=dark?Color.WhiteSmoke:Color.FromArgb(34,40,52);
        step.ForeColor=accent;error.ForeColor=dark?Color.LightSalmon:Color.Firebrick;
        foreach(Control item in content.Controls)
        {
            if(item is TextBoxBase or ListBox or ComboBox or NumericUpDown)
            {item.BackColor=dark?Color.FromArgb(47,52,60):Color.WhiteSmoke;item.ForeColor=ForeColor;}
        }
        next.BackColor=accent;next.ForeColor=BackColor;
        ResumeLayout(true);
    }

    internal static void ValidateTarget(SetupPlan p,ReadOnlyFolderGuard? guard=null)
    {
        var readOnly=guard??ProtectedDownloads.Current;
        readOnly.EnsureUsable("папка архива");
        p.Folder=ExportWatch.Local(p.Folder,p.Mode==1);
        readOnly.EnsureWritable(p.Folder,"папка архива");
        Deployment.SelfContained(p.Folder,Deployment.AppPath);
        StorageLocation.CheckLocalPath(new DirectoryInfo(p.Folder));
        if(p.Mode==1)
        {
            var anchor=Upgrade.Existing(p.Folder);
            readOnly.EnsureWritable(anchor,"папка архива");
            readOnly.EnsureWritable(StorageLocation.ActiveRoot(anchor),"рабочая папка архива");
            Deployment.SelfContained(anchor,Deployment.AppPath);
            Deployment.SelfContained(StorageLocation.ActiveRoot(anchor),Deployment.AppPath);
            return;
        }
        if(p.Mode is not (0 or 2)||File.Exists(p.Folder)||Directory.Exists(p.Folder)&&Directory.EnumerateFileSystemEntries(p.Folder).Any())
            throw new ArgumentException("Выбери пустую папку или подключение существующего архива.");
        var available=new DriveInfo(Path.GetPathRoot(p.Folder)!).AvailableFreeSpace;
        if(available<(1L<<30))throw new InvalidOperationException("Нужно не менее 1 ГиБ свободного места.");
        if(p.Mode==2)
        {
            p.Backup=ExportWatch.Local(p.Backup);
            if(Deployment.Overlap(p.Backup,p.Folder))throw new ArgumentException("Для восстановления нужна отдельная папка.");
            // Provision can be called from the STA after ShowDialog returns.
            var backup=Task.Run(()=>BackupManifest.Read(p.Backup)).GetAwaiter().GetResult();
            Upgrade.Capacity(available,backup.Contents().Sum(f=>f.Size));
        }
    }
    private static void ValidateWatch(SetupPlan p)
    {
        if(p.Watch.Folders.Length>32||!p.Watch.Folders.Any(f=>f.Enabled))throw new ArgumentException("Добавь папку для проверки.");
        if(p.Watch.Action=="move"&&p.Watch.Folders.Any(f=>f.Enabled&&ProtectedDownloads.IsInside(f.Path)))
            throw new ArgumentException("Папка «Загрузки» доступна только для чтения: перемещение исходников запрещено.");
        var list=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in p.Watch.Folders.Where(f=>f.Enabled).Select(f=>f.Path)
            .Concat(p.Watch.Action=="leave"?[]:[p.Watch.Destination??""]))
        {
            var path=ExportWatch.Local(f);
            if(Deployment.Overlap(p.Folder,path)||!list.Add(path))
                throw new ArgumentException("Выбери разные папки вне хранилища.");
        }
    }
    internal static void ValidateBackup(SetupPlan p,ReadOnlyFolderGuard? guard=null)
    {
        var readOnly=guard??ProtectedDownloads.Current;
        readOnly.EnsureUsable("папка резервных копий");
        if(string.IsNullOrEmpty(p.Destination))
        {
            if(p.AutoBackup==true&&p.Hours>0)
                throw new ArgumentException("Выбери папку резервных копий или отключи автоматическое резервирование.");
            return;
        }
        p.Destination=ExportWatch.Local(p.Destination,false);
        readOnly.EnsureWritable(p.Destination,"папка резервных копий");
        StorageLocation.CheckLocalPath(new DirectoryInfo(p.Destination));
        if(File.Exists(p.Destination)||Deployment.Overlap(p.Folder,p.Destination)||Deployment.Overlap(Deployment.AppPath,p.Destination))
            throw new ArgumentException("Выбери отдельную папку для копий.");
    }
    internal static void EnsureBackupFolder(string path,ReadOnlyFolderGuard? guard=null)
    {
        using var folder=GuardedDirectory.PinOrCreate(path,"подготовка папки резервных копий",guard??ProtectedDownloads.Current);
    }
    private sealed class PendingFile(string path,string text)
    {
        internal string Path {get;}=path;
        internal string Text {get;}=text;
        internal byte[]? Original {get;}=File.Exists(path)?File.ReadAllBytes(path):null;
        internal bool Applied {get;set;}
    }

    private static void RestorePendingFile(PendingFile file)
    {
        if(file.Original is null)_=GuardedFiles.TryDelete(file.Path,"откат записи настроек мастера");
        else GuardedFiles.WriteAllBytesAtomic(file.Path,file.Original,"откат записи настроек мастера");
    }

    internal static async Task Apply(SetupPlan p,string anchor,string root,Settings settings,ExportWatch watcher,
        WorkspacePreferences preferences,ArchiveModels models,bool fresh,ReadOnlyFolderGuard? guard=null)
    {
        await SettingsPersistence.Gate.WaitAsync();
        try
        {
            // B1: the consent revision is checked under the same gate that
            // protects applying the wizard plan.
            if(p.BackupRevision is long draftRevision&&draftRevision!=settings.BackupDecisionRevision)
            {
                p.AutoBackup=settings.BackupEnabled;
                p.Destination=settings.BackupDirectory??"";
                p.Hours=settings.BackupIntervalHours;
                p.Days=settings.BackupRetentionDays;
                p.Notify=settings.NotifyProblems;
                p.BackupRevision=settings.BackupDecisionRevision;
            }
            if(p.ChangeBackup)ValidateBackup(p,guard);
            if(p.ChangeWatch&&p.Watch.Enabled)ValidateWatch(p);
            var candidate=SettingsPersistence.Clone(settings);
            var watchChange=p.ChangeWatch&&(p.Watch.Enabled||!fresh);
            var changePreferences=p.ChangeAppearance||fresh;
            var modelEdit=p.ModelType is 1 or 2
                ?new ArchiveModelEdit(p.Model,"openai-compatible",p.Endpoint,p.Model,p.Secret,[],[],[],[])
                :null;
            if(modelEdit is not null&&p.ModelType==1&&!ArchiveModels.Endpoint(p.Endpoint).IsLoopback)
                throw new ArgumentException();

            WorkspacePreferences.PreferencesTransaction? prefTx=null;
            ArchiveModels.ModelsTransaction? modelsTx=null;
            IDisposable? watchTx=null;
            var watchCommitted=false;
            try
            {
                if(changePreferences)prefTx=await preferences.BeginTransactionAsync();
                if(modelEdit is not null)modelsTx=await models.BeginTransactionAsync();
                if(watchChange)watchTx=watcher.LockForTransaction();

                // Everything below runs while the settings gate, the affected
                // component locks and the cross-process mutex are held. No
                // later await can release the gate between prepare and commit.
                using var lease=SettingsPersistence.CrossProcess(root);
                if(changePreferences)
                {
                    var general=prefTx!.Values.TryGetValue("general",out var item)
                        ?item.Deserialize<Dictionary<string,JsonElement>>()!
                        :new Dictionary<string,JsonElement>();
                    general["theme"]=JsonSerializer.SerializeToElement(p.Theme);
                    prefTx.Set("general",JsonSerializer.SerializeToElement(general));
                    candidate.Language=InterfaceLanguages.NormalizeStored(p.Language);
                }
                if(p.ChangeBackup)
                {
                    if(p.Destination.Length>0)EnsureBackupFolder(p.Destination,guard);
                    candidate.BackupDirectory=p.Destination.Length>0?p.Destination:null;
                    candidate.BackupIntervalHours=p.Hours;candidate.BackupRetentionDays=p.Days;candidate.NotifyProblems=p.Notify;
                    candidate.BackupEnabled=p.AutoBackup==true;
                    candidate.BackupDecisionRevision=checked(candidate.BackupDecisionRevision+1);
                }
                ImportSettings? preparedWatch=watchChange?watcher.Prepare(p.Watch):null;
                if(modelEdit is not null)modelsTx!.Add(modelEdit);
                foreach(var (purpose,saved) in p.DialogPaths)
                    if(!candidate.DialogPaths.ContainsKey(purpose))candidate.DialogPaths[purpose]=saved;
                candidate.SetupComplete=true;
                var startChanged=!Deployment.Portable&&p.ChangeStart&&candidate.Autostart!=p.Start;
                if(startChanged)candidate.Autostart=p.Start;

                // All new contents are fully prepared and validated before the
                // first live file or registry value is touched.
                var files=new List<PendingFile>{
                    new(Path.Combine(root,"settings.json"),SettingsPersistence.Serialize(candidate))
                };
                if(changePreferences)files.Add(new(preferences.FilePath,prefTx!.Serialize()));
                if(modelEdit is not null)files.Add(new(models.FilePath,modelsTx!.Serialize()));
                if(watchChange)files.Add(new(watcher.FilePath,watcher.SerializePrepared(preparedWatch!)));

                Program.AutostartSnapshot? autostart=null;
                if(startChanged)
                {
                    autostart=Program.CaptureAutostart();
                    try{Program.SetAutostart(p.Start,anchor);}
                    catch
                    {
                        try{Program.RestoreAutostart(autostart);}catch{}
                        throw;
                    }
                }
                try
                {
                    foreach(var file in files)
                    {
                        GuardedFiles.WriteAllTextAtomic(file.Path,file.Text,"запись настроек мастера");
                        file.Applied=true;
                    }
                }
                catch(Exception original)
                {
                    var rollbackErrors=new List<Exception>();
                    for(var i=files.Count-1;i>=0;i--)
                    {
                        if(!files[i].Applied)continue;
                        try{RestorePendingFile(files[i]);}
                        catch(Exception error){rollbackErrors.Add(error);}
                    }
                    if(startChanged)
                    {
                        try{Program.RestoreAutostart(autostart!);}
                        catch(Exception error){rollbackErrors.Add(error);}
                    }
                    if(rollbackErrors.Count>0)
                        throw new AggregateException("Не удалось восстановить прежние настройки мастера.",[original,..rollbackErrors]);
                    throw;
                }

                // Only after every file and the registry agreed: switch the
                // live watcher, settings and release independent requests.
                if(watchChange)
                {
                    watcher.CommitPrepared(preparedWatch!);
                    watchCommitted=true;
                }
                settings.ReplaceWith(candidate);
            }
            finally
            {
                watchTx?.Dispose();
                modelsTx?.Dispose();
                prefTx?.Dispose();
                if(watchCommitted)watcher.WakeAfterCommit();
            }
        }
        finally{SettingsPersistence.Gate.Release();}
    }

    internal static string Provision(SetupPlan p,Deployment layout,Installation route,string binaries,bool quiet)
    {
        ValidateTarget(p);
        var anchor=p.Mode==1?Upgrade.Existing(p.Folder):p.Folder;
        var root=p.Mode==1?StorageLocation.ActiveRoot(anchor):anchor;
        using var service=Deployment.Acquire(anchor);
        using var physical=Deployment.AcquirePhysical(root);
        Maintenance.Run(p.Language,quiet,async progress=>{
            var attach=p.Mode==1;
            if(!attach)
            {
                if(!Directory.Exists(root))Upgrade.CreatePrivate(root);
                if(Directory.EnumerateFileSystemEntries(root).Any())throw new InvalidDataException();
            }
            var settings=Settings.Load(root);
            await using var pg=new PostgresRuntime(root,binaries,settings,settings.Secrets())
            {
                RequireCurrent=attach,
                Applying=v=>progress.Report((v>=24&&v<=25?"index":"migration")+v)
            };
            progress.Report(p.Mode==2?"restore":"checkDatabase");
            await pg.Start(p.Mode==2?p.Backup:null,attach);
            await using(var store=new ArchiveStore(pg,root))
            {
                if(!attach)await store.Seed();
                var check=await store.WorkspaceVerifyFiles(default,(done,total)=>progress.Report("verifying",done,total));
                if(check.GetProperty("damaged").GetInt32()!=0||check.GetProperty("missing").GetInt32()!=0)throw new InvalidDataException();
                await Apply(p,anchor,root,settings,new ExportWatch(store),new WorkspacePreferences(root),new ArchiveModels(root),p.Mode==0);
            }
            await pg.StopVerified();
            StorageLocation.Write(layout.State,route with{Anchor=anchor,Language=settings.Language});
            return true;
        });
        return anchor;
    }

    internal static string? First(Deployment layout,Installation route,string binaries)
    {
        var initial=new SetupPlan{Language=route.Language,Folder=Deployment.Portable?Deployment.AppPath+".data":Deployment.DefaultData};
        while(true)
        {
            using var wizard=new SetupWizard(initial,layout.Draft,false);
            if(NativeWindowHost.Show(wizard,"setup-wizard")!=DialogResult.OK)return null;
            var p=wizard.plan;
            try
            {
                var anchor=Provision(p,layout,route,binaries,false);
                _=GuardedFiles.TryDelete(layout.Draft,"удаление черновика настройки");
                return anchor;
            }
            catch(Exception)
            {
                var message=NativeText.Get(p.Language,
                    "Настройка остановлена. Проверь папку, место и целостность копии. Старый архив обнови установщиком. Неполная папка не перезаписывается.",
                    "Setup stopped. Check storage, free space and backup integrity. Use the installer for older versions. A partial folder is never overwritten.");
 MessageBox.Show(message,"Alexish Archive",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                p.Page=1;StorageLocation.Write(layout.Draft,p);
            }
        }
    }

    internal static async Task<bool> Reopen(string anchor,string root,Settings current,ExportWatch watch,WorkspacePreferences prefs,ArchiveModels models,CancellationToken cancel)
    {
        if(Interlocked.Exchange(ref active,1)!=0)throw new InvalidOperationException("Мастер уже открыт.");
        try
        {
            var theme=(await prefs.Read()).GetValueOrDefault("general");
            var initial=new SetupPlan{Language=current.Language,Mode=1,Folder=root,Start=current.Autostart,
                Theme=theme.ValueKind==JsonValueKind.Object&&theme.TryGetProperty("theme",out var t)?t.GetString()??"system":"system",
                Watch=watch.SettingsSnapshot,Destination=current.BackupDirectory??"",Hours=current.BackupIntervalHours,
                Days=current.BackupRetentionDays,Notify=current.NotifyProblems,AutoBackup=current.BackupEnabled,
                BackupRevision=current.BackupDecisionRevision,
                DialogPaths=new(current.DialogPaths,StringComparer.OrdinalIgnoreCase)};
            var file=Path.Combine(root,"setup-draft.json");
            var selection=new TaskCompletionSource<SetupPlan?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread=new Thread(()=>{
                try
                {
                    using var dialog=new SetupWizard(initial,file,true,(purpose,selected)=>{
                        RememberPath(current,root,purpose,selected);
                    });
                    using var timer=new System.Windows.Forms.Timer{Interval=500};
                    timer.Tick+=(_,_)=>{if(cancel.IsCancellationRequested)dialog.Close();};
                    timer.Start();
                    selection.TrySetResult(NativeWindowHost.Show(dialog,"setup-reopen")==DialogResult.OK?dialog.plan:null);
                }
                catch(Exception e){selection.TrySetException(e);}
            }){IsBackground=true};
            thread.SetApartmentState(ApartmentState.STA);thread.Start();
            if(await selection.Task is not {} p)return false;
            await Apply(p,anchor,root,current,watch,prefs,models,false);
            _=GuardedFiles.TryDelete(file,"удаление черновика настройки");return true;
        }
        finally{Volatile.Write(ref active,0);}
    }
    internal static void RememberPath(Settings current,string root,string purpose,string selected)
    {
        SettingsPersistence.Gate.Wait();
        try{SettingsPersistence.Update(current,root,candidate=>candidate.DialogPaths[purpose]=selected);}
        catch(IOException){}catch(UnauthorizedAccessException){}
        finally{SettingsPersistence.Gate.Release();}
    }
}
