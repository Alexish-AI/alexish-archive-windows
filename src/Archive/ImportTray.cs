namespace Alexish.Archive;

internal static class ImportTray
{
    internal static string Label(string language)=>NativeText.Get(language,"Проверить загрузки","Check downloads");
    internal static void Poll(NotifyIcon icon,string root,string language)
    {
        if(IsolatedReview.Enabled)return;
        var path=Path.Combine(root,"import-notice.txt");
        try
        {
            // Claim the signal with an atomic rename first. A writer can then
            // create a new notice without racing our delete, and a failed
            // balloon attempt leaves the acknowledged signal for the next poll.
            var pending=Directory.EnumerateFiles(root,"import-notice-*.ack").FirstOrDefault();
            if(pending is null)
            {
                if(!File.Exists(path))return;
                pending=Path.Combine(root,"import-notice-"+Guid.NewGuid().ToString("N")+".ack");
                using var notices=GuardedDirectory.Pin(root,"перенос уведомления импорта");
                notices.RenameFile(Path.GetFileName(path),Path.GetFileName(pending),false,"перенос уведомления импорта");
            }
            var attention=File.ReadAllText(pending).Trim()=="attention";
            var shown=false;
            try
            {
                icon.ShowBalloonTip(5000,"Alexish Archive",attention?
                    NativeText.Get(language,"Проверь импорт в разделе «Исходные выгрузки».","Review the import in Original exports."):
                    NativeText.Get(language,"В архиве есть новые или обновлённые записи.","New or updated records in the archive."),
                    attention?ToolTipIcon.Warning:ToolTipIcon.Info);
                shown=true;
            }
            catch(InvalidOperationException){}
            if(shown)_=GuardedFiles.TryDelete(pending,"очистка уведомления импорта");
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    internal static async Task Scan(NotifyIcon icon,string url,string language,CancellationToken cancel)
    {
        try
        {
            var uri=new Uri(url);
            if(!uri.IsLoopback||!uri.Fragment.StartsWith("#token="))throw new IOException();
            using var client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false})
                {BaseAddress=new Uri(uri.GetLeftPart(UriPartial.Authority))};
            using var login=await client.PostAsJsonAsync("/api/session",new{token=uri.Fragment[7..]},cancel);
            login.EnsureSuccessStatusCode();
            client.DefaultRequestHeaders.Add("X-Archive-UI","1");
            using var reply=await client.PostAsync("/api/import-watch/scan",null,cancel);
            reply.EnsureSuccessStatusCode();
        }
        catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
        catch(Exception)
        {
            icon.ShowBalloonTip(5000,"Alexish Archive",NativeText.Get(language,
                "Проверь папки импорта в настройках.","Check import folders in Settings."),ToolTipIcon.Warning);
        }
    }
}
