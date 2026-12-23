using System.Diagnostics;
using System.Text.Json;

namespace Alexish.Archive;

internal static class Maintenance
{
    internal static string Title(string stage,bool en)=>Title(stage,en?"en":"ru");

    internal static string Title(string stage,string language)
    {
        if(stage.StartsWith("index"))return NativeText.Format(language,"Перестроение индексов поиска · {0}","Rebuilding search indexes · {0}",stage[5..]);
        if(stage.StartsWith("migration"))return NativeText.Format(language,"Обновление базы · {0}","Updating database · {0}",stage[9..]);
        var pair=stage switch {
            "preparing" => ("Подготовка","Preparing"),
            "storageInventory" => ("Проверка хранилища и свободного места","Checking storage and free space"),
            "copying" => ("Копирование и сверка файлов","Copying and verifying files"),
            "checkDatabase" => ("Проверка версии базы","Checking the database version"),
            "snapshot" => ("Сверка исходного содержимого","Checking the original data"),
            "database" => ("Создание полной резервной копии","Creating a full backup"),
            "finalizing" => ("Сохранение резервной копии","Saving the backup"),
            "verifyBackup" => ("Проверка резервной копии","Verifying the backup"),
            "restore" => ("Восстановление резервной копии","Restoring a backup"),
            "programCheck" => ("Проверка установленной программы","Checking the installed program"),
            "install" => ("Установка и проверка программы","Installing and checking the application"),
            "compare" => ("Сравнение данных после обновления","Comparing the migrated data"),
            "verifying" => ("Проверка оригиналов","Checking original files"),
            "switchingStorage" => ("Подготовка к переключению","Preparing to switch"),
            "switch" => ("Переключение версии","Switching versions"),
            "done" => ("Готово","Complete"),
            _ => ("Обновление архива","Updating the archive")
        };
        return NativeText.Get(language,pair.Item1,pair.Item2);
    }

    internal static T Run<T>(bool en,bool quiet,Func<WorkspaceOperations.Operation,Task<T>> work,string? status=null)
        =>Run(en?"en":"ru",quiet,work,status);

    internal static T Run<T>(string language,bool quiet,Func<WorkspaceOperations.Operation,Task<T>> work,string? status=null)
    {
        var clock=Stopwatch.StartNew();
        var operation=new WorkspaceOperations.Operation("setup");
        var rtl=NativeText.IsRtl(language);
        using var form=new Form{Text="Alexish Archive",ClientSize=new Size(520,176),StartPosition=FormStartPosition.CenterScreen,
            BackColor=Color.White,Font=new Font("Segoe UI",10),FormBorderStyle=FormBorderStyle.FixedDialog,ControlBox=false,
            AutoScaleMode=AutoScaleMode.Dpi,ShowInTaskbar=!quiet,
            RightToLeft=rtl?System.Windows.Forms.RightToLeft.Yes:System.Windows.Forms.RightToLeft.No,RightToLeftLayout=rtl};
        var title=new Label{Left=24,Top=22,Width=480,Height=36,Font=new Font("Segoe UI Semibold",13)};
        var meter=new ProgressBar{Left=26,Top=72,Width=464,Height=12,Maximum=1000};
        var time=new Label{Left=24,Top=105,Width=470,Height=40,ForeColor=Color.DimGray};
        form.Controls.AddRange([title,meter,time]);
        void Paint()
        {
            var state=JsonSerializer.SerializeToElement(operation.Snapshot());
            var stage=state.GetProperty("stage").GetString()!;
            var n=state.GetProperty("done").GetInt64();
            var total=state.GetProperty("total").GetInt64();
            title.Text=Title(stage,language);
            meter.Style=total>0?ProgressBarStyle.Continuous:ProgressBarStyle.Marquee;
            var detail="";
            if(total>0){
                meter.Value=(int)Math.Clamp(1000d*n/total,0,1000);
                detail=$"   ·   {meter.Value/10d:0.#}%";
                detail+=total>1024?$"   ·   {n/1048576d:N1} / {total/1048576d:N1} MiB":$"   ·   {n} / {total}";
                if(total>1024 && state.GetProperty("perSecond").ValueKind==JsonValueKind.Number &&
                   state.GetProperty("secondsRemaining").ValueKind==JsonValueKind.Number && clock.Elapsed.TotalSeconds>2 &&
                   state.GetProperty("secondsRemaining").GetDouble() is >0 and <86400)
                    detail+=$"   ·   {state.GetProperty("perSecond").GetDouble()/1048576:N1} MiB/s   ·   ≈ {TimeSpan.FromSeconds(state.GetProperty("secondsRemaining").GetDouble()):hh\\:mm\\:ss}";
            }
            time.Text=NativeText.Get(language,"Прошло  ","Elapsed  ")+clock.Elapsed.ToString(@"hh\:mm\:ss")+detail;
            if(status!=null)try{StorageLocation.Write(status,new{stage,n,total,seconds=clock.Elapsed.TotalSeconds});}
            catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
        var task=Task.Run(()=>work(operation));
        if(quiet){
            while(!task.IsCompleted){Paint();Thread.Sleep(800);}
        }else{
            using var timer=new System.Windows.Forms.Timer{Interval=500};
            timer.Tick+=(_,_)=>{Paint();if(task.IsCompleted)form.Close();};
            form.FormClosing+=(_,e)=>{if(!task.IsCompleted&&e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
        Paint();timer.Start();NativeWindowHost.Show(form,"maintenance-progress");
        }
        var result=task.GetAwaiter().GetResult();
        operation.Report("done");Paint();
        return result;
    }
}
