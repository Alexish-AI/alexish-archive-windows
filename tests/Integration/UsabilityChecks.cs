using Alexish.Archive;
using System.Diagnostics;
using System.Windows.Forms;

internal static class UsabilityChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var root=Path.Combine(Path.GetTempPath(),"alexish-usability-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Existing settings files have no backupEnabled field. A configured
            // folder keeps backups on; an untouched default stays voluntary/off.
            var configured=Directory.CreateDirectory(Path.Combine(root,"configured")).FullName;
            File.WriteAllText(Path.Combine(configured,"settings.json"),
                "{\"format\":1,\"backupDirectory\":\"D:\\\\ArchiveBackups\",\"backupIntervalHours\":12,\"backupRetentionDays\":9}");
            var migrated=Settings.Load(configured);
            check(migrated.BackupEnabled&&migrated.BackupDirectory==@"D:\ArchiveBackups"&&
                  migrated.BackupIntervalHours==12&&migrated.BackupRetentionDays==9,
                "старые настройки с выбранной папкой сохраняют включённое резервирование, путь и расписание");
            var untouched=Directory.CreateDirectory(Path.Combine(root,"untouched")).FullName;
            File.WriteAllText(Path.Combine(untouched,"settings.json"),"{\"format\":1,\"backupIntervalHours\":24}");
            check(!Settings.Load(untouched).BackupEnabled,
                "незатронутые старые настройки без папки не включают добровольное резервирование");
            var explicitlyOff=Directory.CreateDirectory(Path.Combine(root,"off")).FullName;
            File.WriteAllText(Path.Combine(explicitlyOff,"settings.json"),
                "{\"format\":1,\"backupDirectory\":\"D:\\\\ArchiveBackups\",\"backupEnabled\":false,\"backupIntervalHours\":24}");
            check(!Settings.Load(explicitlyOff).BackupEnabled&&Settings.Load(explicitlyOff).BackupDirectory==@"D:\ArchiveBackups",
                "явно выключенное резервирование остаётся выключенным и не стирает путь/расписание");
            migrated.DialogPaths["backup"]=@"D:\Backups";
            migrated.DialogPaths["codex"]=@"D:\Codex";
            migrated.Save(configured);
            var paths=Settings.Load(configured);
            check(paths.DialogPaths.TryGetValue("backup",out var backupPath)&&backupPath==@"D:\Backups"&&
                  paths.DialogPaths["codex"]==@"D:\Codex",
                "последние папки для разных назначений сохраняются между перезапусками раздельно");

            var health=new Health();
            var voluntary=new Settings{BackupEnabled=false,BackupIntervalHours=24};
            Backups.SyncHealth(voluntary,health);
            check(health.Snapshot("ru").Issues.All(issue=>issue.Key!="backup-config"),
                "выключенное резервирование не показывает backup-config как проблему");
            voluntary.BackupEnabled=true;
            Backups.SyncHealth(voluntary,health);
            var missing=health.Snapshot("ru").Issues.FirstOrDefault(issue=>issue.Key=="backup-config");
            check(missing is {Severity:"yellow"}&&missing.Text.Contains("не выбрана папка",StringComparison.Ordinal),
                "включённое резервирование без папки показывает конкретную причину");
            voluntary.BackupDirectory=Path.Combine(root,"backups");
            Backups.SyncHealth(voluntary,health);
            check(health.Snapshot("ru").Issues.All(issue=>issue.Key!="backup-config"),
                "включённое настроенное резервирование не держит предупреждение backup-config");
            voluntary.BackupEnabled=false;
            Backups.SyncHealth(voluntary,health);
            check(health.Snapshot("ru").Issues.All(issue=>issue.Key!="backup-config"&&issue.Key!="backup"),
                "отключение добровольного резервирования снимает его активные предупреждения");
            var expectedRoutes=new Dictionary<string,string>{
                ["backup-config"]="backup",["backup-sftp"]="backup",["codex-root"]="imports",
                ["agent-lan"]="connections",["restore"]="backup",["storage-move"]="storage",
                ["import:queue"]="imports",["source:collector"]="imports",["codex:file"]="imports"
            };
            check(expectedRoutes.All(pair=>Health.Describe(pair.Key,"","yellow").Route==pair.Value),
                "новые и ранее сохранённые журнальные события ведут в соответствующие разделы настроек");
            var sftpState=new Health();
            sftpState.Set("backup-sftp","yellow","Копия сохранена локально. Отправка на SFTP не завершена.");
            Backups.SyncHealth(new Settings{BackupEnabled=false},sftpState);
            var previousSftp=sftpState.Snapshot("ru").Issues.FirstOrDefault(issue=>issue.Key=="backup-sftp");
            check(previousSftp is not null&&previousSftp.Text.Contains("Автоматическое резервирование выключено",StringComparison.Ordinal)&&
                  previousSftp.Route=="backup",
                "выключенное резервирование сохраняет фактическую ошибку прошлой отправки SFTP и поясняет отсутствие автоповтора");
            Backups.SyncHealth(new Settings{BackupEnabled=true},sftpState);
            var resumedSftp=sftpState.Snapshot("ru").Issues.FirstOrDefault(issue=>issue.Key=="backup-sftp");
            check(resumedSftp is not null&&resumedSftp.Text=="Копия сохранена локально. Отправка на SFTP не завершена.",
                "при включённом резервировании предупреждение SFTP снова описывает ожидаемую повторную отправку");

            var folders=Path.Combine(root,"dialog-folders");
            var rememberedBackup=Directory.CreateDirectory(Path.Combine(folders,"backup-remembered")).FullName;
            var rememberedCodex=Directory.CreateDirectory(Path.Combine(folders,"codex-remembered")).FullName;
            var codexFromSetting=Directory.CreateDirectory(Path.Combine(folders,"codex-setting")).FullName;
            var codexFromEnvironment=Directory.CreateDirectory(Path.Combine(folders,"codex-env")).FullName;
            var codexStandard=Directory.CreateDirectory(Path.Combine(folders,"codex-standard")).FullName;
            var backupSensible=Directory.CreateDirectory(Path.Combine(folders,"backup-sensible")).FullName;
            var downloadsSensible=Directory.CreateDirectory(Path.Combine(folders,"downloads")).FullName;
            var dialogSettings=new Settings{BackupDirectory=backupSensible};
            dialogSettings.DialogPaths["backup"]=rememberedBackup;
            dialogSettings.DialogPaths["codex"]=rememberedCodex;
            check(DialogPathPolicy.Initial(dialogSettings,root,"backup",null)==rememberedBackup&&
                  DialogPathPolicy.Initial(dialogSettings,root,"codex",null,()=>codexStandard)==rememberedCodex,
                "начальная папка каждого назначения берётся из своего сохранённого расположения");
            dialogSettings.DialogPaths["backup"]=Path.Combine(folders,"missing-backup");
            check(DialogPathPolicy.Initial(dialogSettings,root,"backup",null)==backupSensible,
                "недоступная сохранённая папка резервных копий заменяется разумным резервным расположением");
            dialogSettings.DialogPaths["codex"]=Path.Combine(folders,"missing-codex");
            dialogSettings.CodexRoot=codexFromSetting;
            check(DialogPathPolicy.Initial(dialogSettings,root,"codex",null,()=>codexStandard)==codexFromSetting,
                "выбранная папка Codex имеет приоритет над автоматическим поиском");
            dialogSettings.CodexRoot=null;
            check(DialogPathPolicy.Initial(dialogSettings,root,"codex",null,()=>codexFromEnvironment)==codexFromEnvironment,
                "при отсутствии выбранной папки Codex учитывается CODEX_HOME");
            check(DialogPathPolicy.Initial(dialogSettings,root,"codex",null,()=>codexStandard)==codexStandard,
                "при отсутствии Codex-пути используется штатное расположение");
            var inaccessibleCodexHome=Path.Combine(folders,"missing-codex-home");
            var profileWithStandard=Directory.CreateDirectory(Path.Combine(folders,"profile","")).FullName;
            var standardCodex=Directory.CreateDirectory(Path.Combine(profileWithStandard,".codex")).FullName;
            check(DialogPathPolicy.DiscoverCodex(inaccessibleCodexHome,profileWithStandard)==standardCodex,
                "недоступный CODEX_HOME не мешает резервному поиску штатной папки .codex");
            check(DialogPathPolicy.Initial(dialogSettings,root,"import",null,downloads:()=>downloadsSensible)==downloadsSensible,
                "новая папка выгрузок по умолчанию открывается в системных Загрузках");

            var source=Path.Combine(root,"source");
            var anchor=Path.Combine(root,"anchor");
            var destination=Path.Combine(root,"destination");
            Directory.CreateDirectory(Path.Combine(source,"database"));
            Directory.CreateDirectory(Path.Combine(source,"blobs"));
            Directory.CreateDirectory(anchor);
            File.WriteAllBytes(Path.Combine(source,"database","one"),new byte[128]);
            File.WriteAllBytes(Path.Combine(source,"blobs","two"),new byte[256]);
            File.WriteAllText(Path.Combine(source,"settings.json"),"{}");
            var storage=new StorageLocation(anchor);
            var checkedTarget=storage.ValidateDestination(source,destination);
            check(checkedTarget.RequiredBytes>384&&checkedTarget.AvailableBytes>0&&checkedTarget.Destination==Path.GetFullPath(destination),
                "проверка расположения считает объём архива и доступное место, не начиная перенос");
            var insideRejected=false;
            try{storage.ValidateDestination(source,Path.Combine(anchor,"nested"));}
            catch(ArgumentException){insideRejected=true;}
            check(insideRejected,"проверка расположения отклоняет папку внутри рабочего архива");
            Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(destination,"occupied.txt"),"synthetic");
            var occupiedRejected=false;
            try{storage.ValidateDestination(source,destination);}
            catch(ArgumentException){occupiedRejected=true;}
            check(occupiedRejected,"проверка расположения безопасно отклоняет непустую папку");

            RunWizardBackupCases(root,check);
            RunStaleWizardDraftCases(root,check);
            RunRound4ConsistencyCases(root,check);
        }
        finally
        {
            try{Directory.Delete(root,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    private static void RunWizardBackupCases(string root,Action<bool,string> check)
    {
        var cases=Path.Combine(root,"wizard-backup");
        Directory.CreateDirectory(cases);
        var savedSftp=new SftpSettings("127.0.0.1",1,"synthetic","/fixture","SHA256:synthetic","protected-fixture");
        var plans=new Dictionary<string,SetupPlan>();
        // The real WinForms wizard pages are shown invisibly on an STA thread.
        var uiError=new TaskCompletionSource<Exception?>();
        var thread=new Thread(()=>{
            try
            {
                static Button Button(Form form,string name)=>(Button)form.Controls.Find(name,true).Single();
                static void Click(Form form,string name){Button(form,name).PerformClick();Application.DoEvents();}
                SetupPlan Drive(string name,string action,Action<Form>? before=null)
                {
                    var folder=Path.Combine(cases,name,"settings");
                    var backup=Path.Combine(cases,name,"backup");
                    Directory.CreateDirectory(folder);
                    var initial=new SetupPlan{Page=4,Mode=1,Folder=folder,Language="ru",Destination=backup,
                        Hours=48,Days=67,Notify=true,AutoBackup=false,ChangeBackup=false};
                    using var dialog=new SetupWizard(initial,Path.Combine(cases,name,"draft.json"),true);
                    dialog.ShowInTaskbar=false;dialog.Opacity=0;dialog.Show();Application.DoEvents();
                    var automatic=(CheckBox)dialog.Controls.Find("AutoBackup",true).Single();
                    if(automatic.Checked)throw new Exception("Автоматическое резервирование включено до выбора владельца");
                    before?.Invoke(dialog);
                    Click(dialog,action=="later"?"Later":action=="explicit"?"Next":"Next");
                    // Finish the remaining optional model and confirmation pages.
                    Click(dialog,"Next");Click(dialog,"Next");
                    if(dialog.DialogResult!=DialogResult.OK)throw new Exception("Мастер не завершил резервный сценарий");
                    plans[name]=initial;
                    return initial;
                }
                Drive("next","next");
                Drive("later","later");
                Drive("retention","next",form=>{
                    var days=(NumericUpDown)form.Controls.Find("Days",true).Single();
                    days.Value=73;
                });
                Drive("explicit","explicit",form=>{
                    ((CheckBox)form.Controls.Find("AutoBackup",true).Single()).Checked=true;
                });
                uiError.SetResult(null);
            }
            catch(Exception error){uiError.SetResult(error);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        var failure=uiError.Task.GetAwaiter().GetResult();
        if(failure is not null)throw failure;
        check(plans.TryGetValue("next",out var nextPlan)&&nextPlan.AutoBackup==false&&nextPlan.ChangeBackup&&nextPlan.Days==67,
            "мастер: «Далее» без изменения полей сохраняет выключенное автоматическое резервирование");
        check(plans.TryGetValue("later",out var laterPlan)&&!laterPlan.ChangeBackup,
            "мастер: «Настроить позже» не меняет параметры резервного копирования");
        check(plans.TryGetValue("retention",out var retentionPlan)&&retentionPlan.AutoBackup==false&&retentionPlan.Days==73,
            "мастер: изменение срока хранения не включает автоматическое резервирование");
        check(plans.TryGetValue("explicit",out var explicitPlan)&&explicitPlan.AutoBackup==true&&explicitPlan.ChangeBackup,
            "мастер: явная отметка автоматического резервирования передаётся в план");
        foreach(var (name,plan) in plans)
        {
            var folder=Path.Combine(cases,name,"settings");
            var destination=Path.Combine(cases,name,"backup");
            Directory.CreateDirectory(folder);
            Directory.CreateDirectory(destination);
            var settings=Settings.Load(folder);
            settings.BackupDirectory=destination;settings.BackupEnabled=false;
            settings.BackupIntervalHours=48;settings.BackupRetentionDays=67;settings.BackupSftp=savedSftp;
            settings.Save(folder);
            var rememberedImport=Path.Combine(cases,name,"remembered-import");
            Directory.CreateDirectory(rememberedImport);
            plan.DialogPaths["backup"]=destination;plan.DialogPaths["import"]=rememberedImport;
            SetupWizard.Apply(plan,folder,folder,settings,null!,new WorkspacePreferences(folder),null!,false).GetAwaiter().GetResult();
            var stored=Settings.Load(folder);
            var preserved=stored.BackupDirectory==destination&&stored.BackupIntervalHours==48&&stored.BackupSftp==savedSftp;
            if(name=="next")
                check(stored.DialogPaths.GetValueOrDefault("backup")==destination&&
                      stored.DialogPaths.GetValueOrDefault("import")==rememberedImport&&
                      SetupWizard.FolderInitial(plan,"backup",folder)==destination,
                    "мастер сохраняет выбранные пути по назначению и использует их как начальные при следующем открытии");
            if(name=="later")
                check(preserved&&!stored.BackupEnabled&&stored.BackupRetentionDays==67,
                    "мастер: «Настроить позже» сохраняет отключённое резервирование, путь, расписание и SFTP");
            else if(name=="explicit")
                check(preserved&&stored.BackupEnabled,"мастер: явное включение сохраняется вместе с путём, расписанием и SFTP");
            else
                check(preserved&&!stored.BackupEnabled&&stored.BackupRetentionDays==(name=="retention"?73:67),
                    name=="retention"
                        ?"мастер: изменённый срок хранения сохраняется, но отключённое резервирование и SFTP остаются прежними"
                        :"мастер: «Далее» с отключённым резервированием не включает его, сохраняя путь, расписание и SFTP");
        }
    }

    private static void RunStaleWizardDraftCases(string root,Action<bool,string> check)
    {
        var cases=Path.Combine(root,"wizard-stale-draft");
        Directory.CreateDirectory(cases);
        var savedSftp=new SftpSettings("127.0.0.1",1,"synthetic","/fixture","SHA256:synthetic","protected-fixture");
        var results=new Dictionary<string,string>();
        var uiError=new TaskCompletionSource<Exception?>();
        var thread=new Thread(()=>{
            try
            {
                static Button Button(Form form,string name)=>(Button)form.Controls.Find(name,true).Single();
                static void Click(Form form,string name){Button(form,name).PerformClick();Application.DoEvents();}
                static void Show(Form form){form.ShowInTaskbar=false;form.Opacity=0;form.Show();Application.DoEvents();}
                static SetupPlan Initial(Settings s,string settingsRoot)=>new(){
                    Language=s.Language,Mode=1,Folder=settingsRoot,Start=s.Autostart,Theme="system",Watch=new([]),
                    Destination=s.BackupDirectory??"",Hours=s.BackupIntervalHours,Days=s.BackupRetentionDays,
                    Notify=s.NotifyProblems,AutoBackup=s.BackupEnabled,BackupRevision=s.BackupDecisionRevision,
                    DialogPaths=new(s.DialogPaths,StringComparer.OrdinalIgnoreCase)
                };
                foreach(var legacy in new[]{false,true})
                {
                    var name=legacy?"legacy-draft":"revision-draft";
                    var caseRoot=Path.Combine(cases,name);
                    var settingsRoot=Path.Combine(caseRoot,"data");
                    var backupDir=Path.Combine(caseRoot,"backup");
                    Directory.CreateDirectory(settingsRoot);Directory.CreateDirectory(backupDir);
                    var draftPath=Path.Combine(settingsRoot,"setup-draft.json");
                    var current=Settings.Load(settingsRoot);
                    current.BackupDirectory=backupDir;current.BackupIntervalHours=48;current.BackupRetentionDays=67;
                    current.BackupEnabled=true;current.BackupDecisionRevision=1;current.BackupSftp=savedSftp;current.Save(settingsRoot);
                    // First wizard visit: explicitly keep automatic backups on,
                    // pass the backup page, stop at the next page without Apply.
                    using(var first=new SetupWizard(Initial(current,settingsRoot),draftPath,true))
                    {
                        Show(first);
                        Click(first,"Later");Click(first,"Next");Click(first,"Later");Click(first,"Later");
                        var automatic=(CheckBox)first.Controls.Find("AutoBackup",true).Single();
                        if(!automatic.Checked)throw new Exception("Исходный черновик не согласовал автокопии");
                        Click(first,"Next");
                        first.Close();
                    }
                    var unfinished=StorageLocation.Read<SetupPlan>(draftPath);
                    if(unfinished.Page!=5||unfinished.ChangeBackup!=true||unfinished.AutoBackup!=true)
                        throw new Exception("Незавершённый черновик не сохранил решение о резервных копиях");
                    if(legacy)
                    {
                        // Reproduce a draft written by 99dafc3: no revision marker.
                        unfinished.BackupRevision=null;StorageLocation.Write(draftPath,unfinished);Thread.Sleep(50);
                    }
                    // Reopening before any later settings save must preserve the
                    // explicit consent from the unfinished wizard.
                    using(var same=new SetupWizard(Initial(current,settingsRoot),draftPath,true))
                    {
                        Show(same);Click(same,"Back");
                        if(!((CheckBox)same.Controls.Find("AutoBackup",true).Single()).Checked)
                            throw new Exception("Черновик с явным согласием потерян без более позднего сохранения");
                        Click(same,"Next");same.Close();
                    }
                    // A later explicit save through the settings section disables
                    // backups. This mirrors /api/settings, including its revision.
                    var disabled=Settings.Load(settingsRoot);
                    disabled.BackupEnabled=false;disabled.BackupDecisionRevision=2;disabled.Save(settingsRoot);
                    // Simulate a full restart: startup may save WebPort, but that
                    // does not change BackupDecisionRevision or the user decision.
                    var restarted=Settings.Load(settingsRoot);restarted.Save(settingsRoot);
                    using(var resumed=new SetupWizard(Initial(restarted,settingsRoot),draftPath,true))
                    {
                        Show(resumed); // continues at page 5 (model), as in the report
                        Click(resumed,"Back"); // inspect the backup page
                        var automatic=(CheckBox)resumed.Controls.Find("AutoBackup",true).Single();
                        if(automatic.Checked)throw new Exception("Устаревший черновик вернул отменённое согласие");
                        Click(resumed,"Next");Click(resumed,"Later");Click(resumed,"Next");
                        if(resumed.DialogResult!=DialogResult.OK)throw new Exception("Возобновлённый мастер не завершён");
                    }
                    var completed=StorageLocation.Read<SetupPlan>(draftPath);
                    var target=Settings.Load(settingsRoot);
                    SetupWizard.Apply(completed,settingsRoot,settingsRoot,target,null!,new WorkspacePreferences(settingsRoot),null!,false).GetAwaiter().GetResult();
                    var final=Settings.Load(settingsRoot);
                    results[name]=final.BackupEnabled?"enabled":"disabled";
                    if(final.BackupEnabled||final.BackupDirectory!=backupDir||final.BackupIntervalHours!=48||
                       final.BackupRetentionDays!=67||final.BackupSftp!=savedSftp||final.BackupDecisionRevision<2)
                        throw new Exception("Завершение устаревшего черновика изменило не только устаревшее согласие");
                }
                uiError.SetResult(null);
            }
            catch(Exception error){uiError.SetResult(error);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
        var failure=uiError.Task.GetAwaiter().GetResult();
        if(failure is not null)throw failure;
        check(results.GetValueOrDefault("revision-draft")=="disabled"&&results.GetValueOrDefault("legacy-draft")=="disabled",
            "устаревший черновик мастера (новый и старого формата) не возвращает отменённое согласие на автокопии после перезапуска, SFTP и путь сохранены");
    }

    private static void RunRound4ConsistencyCases(string root,Action<bool,string> check)
    {
        var cases=Path.Combine(root,"round4-consistency");
        Directory.CreateDirectory(cases);
        var savedSftp=new SftpSettings("127.0.0.1",1,"synthetic","/fixture","SHA256:synthetic","protected-fixture");

        // A failed wizard save must not mutate the live Settings object; a later
        // save of a different section must not persist the rejected change.
        foreach(var initialEnabled in new[]{false,true})
        {
            var name=initialEnabled?"enabled-to-disabled":"disabled-to-enabled";
            var folder=Path.Combine(cases,name);
            var data=Path.Combine(folder,"data");
            var backup=Path.Combine(folder,"backup");
            Directory.CreateDirectory(data);Directory.CreateDirectory(backup);
            var settings=Settings.Load(data);
            settings.BackupDirectory=backup;settings.BackupEnabled=initialEnabled;settings.BackupIntervalHours=48;
            settings.BackupRetentionDays=67;settings.BackupDecisionRevision=2;settings.BackupSftp=savedSftp;
            settings.CollectionPaused=false;settings.Save(data);
            var settingsPath=Path.Combine(data,"settings.json");
            var before=File.ReadAllBytes(settingsPath);
            var plan=new SetupPlan{
                Language=settings.Language,Mode=1,Folder=data,BackupRevision=settings.BackupDecisionRevision,
                ChangeBackup=true,AutoBackup=!initialEnabled,Destination=backup,Hours=52,Days=73,Notify=true,
                DialogPaths=new(StringComparer.OrdinalIgnoreCase)
            };
            var failed=false;
            using(var held=new FileStream(settingsPath,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                try{SetupWizard.Apply(plan,data,data,settings,null!,new WorkspacePreferences(data),null!,false).GetAwaiter().GetResult();}
                catch(IOException){failed=true;}
                catch(UnauthorizedAccessException){failed=true;}
            }
            var disk=Settings.Load(data);
            check(failed&&settings.BackupEnabled==initialEnabled&&disk.BackupEnabled==initialEnabled&&
                  settings.BackupIntervalHours==48&&disk.BackupIntervalHours==48&&settings.BackupDecisionRevision==2&&
                  disk.BackupDecisionRevision==2&&disk.BackupRetentionDays==67&&disk.BackupSftp==savedSftp&&
                  File.ReadAllBytes(settingsPath).SequenceEqual(before),
                $"отказ сохранения мастера ({name}): память, файл и ревизия остались прежними");
            // Another section is saved after the failure and after a reload.
            SettingsPersistence.Gate.Wait();
            try{SettingsPersistence.Update(settings,data,candidate=>candidate.CollectionPaused=true);}
            finally{SettingsPersistence.Gate.Release();}
            var afterOther=Settings.Load(data);
            check(settings.CollectionPaused&&afterOther.CollectionPaused&&afterOther.BackupEnabled==initialEnabled&&
                  afterOther.BackupIntervalHours==48&&afterOther.BackupDecisionRevision==2&&afterOther.BackupSftp==savedSftp,
                $"после отказа мастера ({name}) сохранение паузы сбора не закрепляет отклонённый флаг резервирования");
        }

        // Controlled race: the disabling request and wizard completion both wait
        // for the gate. The disabling save enters first; Apply must re-check the
        // decision revision inside the gate and keep false/69 hours.
        for(var round=0;round<2;round++)
        {
            var folder=Path.Combine(cases,"controlled-"+round);
            var data=Path.Combine(folder,"data");var backup=Path.Combine(folder,"backup");
            Directory.CreateDirectory(data);Directory.CreateDirectory(backup);
            var settings=Settings.Load(data);
            settings.BackupDirectory=backup;settings.BackupEnabled=true;settings.BackupIntervalHours=48;
            settings.BackupRetentionDays=67;settings.BackupDecisionRevision=2;settings.BackupSftp=savedSftp;settings.Save(data);
            var plan=new SetupPlan{
                Language=settings.Language,Mode=1,Folder=data,BackupRevision=2,ChangeBackup=true,AutoBackup=true,
                Destination=backup,Hours=48,Days=67,Notify=true,DialogPaths=new(StringComparer.OrdinalIgnoreCase)
            };
            SettingsPersistence.Gate.Wait();
            var disable=Task.Run(()=>{
                SettingsPersistence.Gate.Wait();
                try{SettingsPersistence.Update(settings,data,candidate=>{
                    candidate.BackupEnabled=false;candidate.BackupIntervalHours=69;candidate.BackupDecisionRevision=3;});}
                finally{SettingsPersistence.Gate.Release();}
            });
            Thread.Sleep(60);
            var apply=Task.Run(()=>SetupWizard.Apply(plan,data,data,settings,null!,new WorkspacePreferences(data),null!,false));
            Thread.Sleep(100);
            var bothWaiting=!disable.IsCompleted&&!apply.IsCompleted;
            SettingsPersistence.Gate.Release();
            Task.WaitAll(disable,apply);
            var disk=Settings.Load(data);
            check(bothWaiting&&!settings.BackupEnabled&&settings.BackupIntervalHours==69&&disk.BackupEnabled==false&&
                  disk.BackupIntervalHours==69&&disk.BackupDecisionRevision==4&&disk.BackupRetentionDays==67&&disk.BackupSftp==savedSftp,
                $"управляемая конкуренция мастера и отказа (повтор {round+1}): после обоих запросов и перезагрузки остаются false и 69 ч");
        }

        // A wizard path callback and another section save are serialized by the
        // gate; the path is not written while the gate is held elsewhere.
        {
            var folder=Path.Combine(cases,"path-concurrency");
            var data=Path.Combine(folder,"data");Directory.CreateDirectory(data);
            var settings=Settings.Load(data);
            var remembered=Path.Combine(folder,"chosen-dialog-path");
            var settingsPath=Path.Combine(data,"settings.json");
            SettingsPersistence.Gate.Wait();
            var path=Task.Run(()=>SetupWizard.RememberPath(settings,data,"backup",remembered));
            Thread.Sleep(150);
            var pathNotYet=!path.IsCompleted&&!File.ReadAllText(settingsPath).Contains("chosen-dialog-path",StringComparison.Ordinal);
            var other=Task.Run(()=>{
                SettingsPersistence.Gate.Wait();
                try{SettingsPersistence.Update(settings,data,candidate=>candidate.BackupIntervalHours=88);}
                finally{SettingsPersistence.Gate.Release();}
            });
            Thread.Sleep(100);
            SettingsPersistence.Gate.Release();
            Task.WaitAll(path,other);
            var disk=Settings.Load(data);
            check(pathNotYet&&disk.DialogPaths.GetValueOrDefault("backup")==remembered&&disk.BackupIntervalHours==88&&
                  settings.DialogPaths.GetValueOrDefault("backup")==remembered&&settings.BackupIntervalHours==88,
                "запоминание пути из мастера ждёт общую очередь и не теряет одновременное сохранение другого раздела");

            // The named mutex must also serialize the tray process, not just
            // another thread in this process. Hold it in a real child process.
            var browser=new InstalledBrowser("fixture-browser", "Fixture browser", @"C:\fixture\not-used.exe");
            var viewerPath=ViewerBrowser.PreferenceFile(data);
            var ready=Path.Combine(folder,"lock-ready");
            var release=Path.Combine(folder,"lock-release");
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
            if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(UsabilityChecks).Assembly.Location);
            start.ArgumentList.Add("--hold-settings-lock");start.ArgumentList.Add(data);
            start.ArgumentList.Add(ready);start.ArgumentList.Add(release);
            using var holder=Process.Start(start)??throw new InvalidOperationException("Не удалось запустить отдельный процесс-владелец блокировки");
            try
            {
                var deadline=DateTime.UtcNow.AddSeconds(15);
                while(!File.Exists(ready)&&DateTime.UtcNow<deadline&&!holder.HasExited)Thread.Sleep(25);
                if(!File.Exists(ready))throw new InvalidOperationException("Дочерний процесс не занял межпроцессный мьютекс настроек");
                var traySave=Task.Run(()=>ViewerBrowser.Save(data,browser));
                Thread.Sleep(250);
                var trayWaiting=!traySave.IsCompleted&&!File.Exists(viewerPath);
                File.WriteAllText(release,"release");
                if(!holder.WaitForExit(15000))throw new TimeoutException("Дочерний процесс не освободил мьютекс настроек");
                traySave.Wait(TimeSpan.FromSeconds(10));
                check(trayWaiting&&holder.ExitCode==0&&ViewerBrowser.SelectedId(data)=="fixture-browser",
                    "межпроцессный мьютекс удерживает сохранение выбранного в трее браузера до завершения операции в другом процессе");
            }
            finally
            {
                try{File.WriteAllText(release,"release");}catch{}
                try{if(!holder.HasExited)holder.Kill(true);}catch{}
            }
        }
    }
}
