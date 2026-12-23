using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Integration;

// End-to-end regression for the persistent journal: real application process,
// real HTTP verify endpoint, damaged and restored synthetic blob, two runs of
// the application (restart) and no duplicate raised/resolved entries.
internal static class JournalChecks
{
    private static Process StartApp(string data,string pgBin)
    {
        var host=Environment.ProcessPath??throw new InvalidOperationException("No host executable.");
        var isDotnet=Path.GetFileNameWithoutExtension(host).Equals("dotnet",StringComparison.OrdinalIgnoreCase);
        var archive=Path.Combine(AppContext.BaseDirectory,isDotnet?"Alexish.Archive.dll":"Alexish.Archive.exe");
        var info=new ProcessStartInfo(isDotnet?host:archive)
        {
            WorkingDirectory=AppContext.BaseDirectory,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        };
        if(isDotnet)info.ArgumentList.Add(archive);
        foreach(var argument in new[]{"--headless","--no-browser","--no-collector","--pg-bin",pgBin,"--data",data})
            info.ArgumentList.Add(argument);
        info.Environment["NO_PROXY"]="localhost,127.0.0.1";
        return Process.Start(info)??throw new IOException("Could not start installed application process.");
    }
    private static async Task<(string Url,string Token)> WaitInstance(Process process,string data)
    {
        var path=Path.Combine(data,"instance.json");
        var deadline=DateTime.UtcNow.AddSeconds(75);
        while(DateTime.UtcNow<deadline)
        {
            if(process.HasExited)throw new Exception("Application exited before startup: "+process.ExitCode);
            if(File.Exists(path))
            {
                try
                {
                    using var document=JsonDocument.Parse(await File.ReadAllTextAsync(path));
                    var root=document.RootElement;
                    if(root.GetProperty("pid").GetInt32()==process.Id&&
                       root.GetProperty("url").GetString() is { } url&&url.StartsWith("http://127.0.0.1:",StringComparison.Ordinal))
                    {
                        var boot=File.ReadLines(Path.Combine(data,"owner-open.url"))
                            .Single(line=>line.StartsWith("URL=",StringComparison.Ordinal))[4..];
                        var uri=new Uri(boot);
                        return (url,uri.Fragment[7..]);
                    }
                }
                catch(IOException){}
                catch(JsonException){}
            }
            await Task.Delay(200);
        }
        throw new TimeoutException("Application did not publish instance.json.");
    }
    private static async Task<(HttpClient Client,string Url)> Connect(string url,string token)
    {
        var handler=new HttpClientHandler{UseProxy=false,UseCookies=true,CookieContainer=new CookieContainer()};
        var client=new HttpClient(handler){BaseAddress=new Uri(url+"/")};
        client.DefaultRequestHeaders.Add("X-Archive-UI","1");
        using var response=await client.PostAsync("api/session",
            new StringContent(JsonSerializer.Serialize(new{token}),Encoding.UTF8,"application/json"));
        response.EnsureSuccessStatusCode();
        return (client,url);
    }
    private static async Task<JsonElement> Request(HttpClient client,HttpMethod method,string route,string? body=null)
    {
        using var request=new HttpRequestMessage(method,route);
        if(body is not null)request.Content=new StringContent(body,Encoding.UTF8,"application/json");
        using var response=await client.SendAsync(request);
        var text=await response.Content.ReadAsStringAsync();
        if(!response.IsSuccessStatusCode)throw new Exception($"{route} failed: {(int)response.StatusCode} {text}");
        using var document=JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
    private static async Task<JsonElement[]> Entries(HttpClient client,string filter="all")
        =>(await Request(client,HttpMethod.Get,"api/workspace/journal?filter="+filter+"&limit=500"))
            .GetProperty("entries").EnumerateArray().Select(item=>item.Clone()).ToArray();
    private static int Count(JsonElement[] entries,string key,string? eventKind=null)
        =>entries.Count(entry=>entry.GetProperty("kind").GetString()=="health"&&
            entry.GetProperty("data").TryGetProperty("key",out var itemKey)&&itemKey.GetString()==key&&
            (eventKind is null||entry.GetProperty("eventKind").GetString()==eventKind));
    private static async Task<bool> ActiveIssue(HttpClient client,string key,string? severity=null)
    {
        var status=await Request(client,HttpMethod.Get,"api/status");
        return status.GetProperty("state").GetProperty("issues").EnumerateArray().Any(issue=>
            issue.GetProperty("key").GetString()==key&&(severity is null||issue.GetProperty("severity").GetString()==severity));
    }
    private static async Task<JsonElement[]> WaitFor(Func<Task<bool>> condition,string description,TimeSpan? timeout=null)
    {
        var deadline=DateTime.UtcNow+(timeout??TimeSpan.FromSeconds(20));
        while(DateTime.UtcNow<deadline)
        {
            if(await condition())return Array.Empty<JsonElement>();
            await Task.Delay(150);
        }
        throw new TimeoutException("Timed out waiting for: "+description);
    }
    private static async Task<JsonElement[]> WaitForEntries(HttpClient client,Func<JsonElement[],bool> condition,string description)
    {
        JsonElement[] entries=[];
        await WaitFor(async()=>{entries=await Entries(client);return condition(entries);},description);
        return entries;
    }
    private static async Task StopApp(Process app,HttpClient client,string data)
    {
        using var response=await client.PostAsync("api/shutdown",new StringContent("{}",Encoding.UTF8,"application/json"));
        if(!response.IsSuccessStatusCode)throw new Exception("Shutdown failed: "+(int)response.StatusCode);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try{await app.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){try{app.Kill(entireProcessTree:true);}catch{}throw new TimeoutException("Application did not stop.");}
        if(app.ExitCode!=0)throw new Exception("Application exit code: "+app.ExitCode);
        if(File.Exists(Path.Combine(data,"database","postmaster.pid")))throw new Exception("PostgreSQL still active.");
    }
    internal static async Task Run(string freshRoot,string pgBin,Action<bool,string> check)
    {
        Directory.CreateDirectory(freshRoot);
        var data=Path.Combine(freshRoot,"data");
        Directory.CreateDirectory(data);
        var first=StartApp(data,pgBin);
        _=first.StandardOutput.ReadToEndAsync();_=first.StandardError.ReadToEndAsync();
        try
        {
            var (url,token)=await WaitInstance(first,data);
            var connection=await Connect(url,token);
            using(var client=connection.Client)
            {
                const string marker="JournalReleaseMarker071";
                const string source="[{\"id\":\"journal-check\",\"title\":\"Journal synthetic chat\",\"mapping\":{\"key\":{\"message\":{\"id\":\"m1\",\"author\":{\"role\":\"user\"},\"content\":{\"parts\":[\""+marker+"\"]}}},\"key2\":{\"message\":{\"id\":\"m2\",\"author\":{\"role\":\"assistant\"},\"content\":{\"parts\":[\"Synthetic reply\"]}}}}}]";
                var imported=await Request(client,HttpMethod.Post,"api/import/ChatGPT?account=synthetic",source);
                check(imported.GetProperty("count").GetInt32()==1,"journal HTTP: synthetic export imported into the running application");
                var blobs=Directory.GetFiles(Path.Combine(data,"blobs"));
                check(blobs.Length>=1,"journal HTTP: archive has a referenced synthetic blob to damage");
                var original=await File.ReadAllBytesAsync(blobs[0]);
                var damaged=(byte[])original.Clone();damaged[^1]^=1;
                await File.WriteAllBytesAsync(blobs[0],damaged);
                var bad=await Request(client,HttpMethod.Post,"api/workspace/storage/verify","{}");
                check(bad.GetProperty("damaged").GetInt32()==1&&bad.GetProperty("missing").GetInt32()==0,
                    "journal HTTP: verify detects exactly one damaged file");
                var afterBad=await WaitForEntries(client,entries=>
                    Count(entries,"verify-files","raised")==1,"persistent verify-files raised event");
                check(await ActiveIssue(client,"verify-files","red"),
                    "journal HTTP: verify-files is visible as active red problem");
                var raised=afterBad.Where(entry=>entry.GetProperty("data").TryGetProperty("key",out var key)&&
                    key.GetString()=="verify-files"&&entry.GetProperty("eventKind").GetString()=="raised").ToArray();
                check(raised.Length==1&&raised[0].GetProperty("severity").GetString()=="red"&&
                      raised[0].GetProperty("route").GetString()=="storage"&&
                      raised[0].GetProperty("title").GetString()!.Contains("повреждённые",StringComparison.Ordinal),
                    "journal HTTP: raised damage event is stored with severity, route and clear title");
                var secondBad=await Request(client,HttpMethod.Post,"api/workspace/storage/verify","{}");
                check(secondBad.GetProperty("damaged").GetInt32()==1,"journal HTTP: repeated damaged check still reports damage");
                await Task.Delay(500);
                check(Count(await Entries(client),"verify-files","raised")==1,
                    "journal HTTP: repeated damaged check does not duplicate raised event");
                await File.WriteAllBytesAsync(blobs[0],original);
                var good=await Request(client,HttpMethod.Post,"api/workspace/storage/verify","{}");
                check(good.GetProperty("damaged").GetInt32()==0&&good.GetProperty("missing").GetInt32()==0,
                    "journal HTTP: restored bytes pass verification");
                await WaitFor(async()=>!await ActiveIssue(client,"verify-files")&&
                    Count(await Entries(client),"verify-files","resolved")==1,"verify-files resolved event and active clear");
                var healthyAgain=await Request(client,HttpMethod.Post,"api/workspace/storage/verify","{}");
                check(healthyAgain.GetProperty("damaged").GetInt32()==0,"journal HTTP: repeated healthy check still passes");
                await Task.Delay(500);
                var entries=await Entries(client);
                check(Count(entries,"verify-files","raised")==1&&Count(entries,"verify-files","resolved")==1&&
                      !await ActiveIssue(client,"verify-files"),
                    "journal HTTP: history has exactly one raised and one resolved event without duplicate checks");
                var healthEntries=await Entries(client,"health");
                check(Count(healthEntries,"verify-files","raised")==1&&Count(healthEntries,"verify-files","resolved")==1,
                    "journal HTTP: both events are returned by the health journal filter");
                var resolved=healthEntries.Where(entry=>entry.GetProperty("data").TryGetProperty("key",out var key)&&
                    key.GetString()=="verify-files"&&entry.GetProperty("eventKind").GetString()=="resolved").ToArray();
                check(resolved.Length==1&&resolved[0].GetProperty("severity").GetString()=="resolved"&&
                      resolved[0].GetProperty("count").GetInt32()==2&&resolved[0].GetProperty("route").GetString()=="storage",
                    "journal HTTP: resolved event keeps count and storage route");
                await StopApp(first,client,data);
            }
        }
        finally
        {
            if(!first.HasExited){try{first.Kill(entireProcessTree:true);}catch{}}
        }

        // A real restart: load persisted active problems from PostgreSQL,
        // exercise the update path again, and require both journal events to
        // survive without the journal-unavailable warning returning.
        var second=StartApp(data,pgBin);
        _=second.StandardOutput.ReadToEndAsync();_=second.StandardError.ReadToEndAsync();
        try
        {
            var (restartUrl,restartToken)=await WaitInstance(second,data);
            var restartConnection=await Connect(restartUrl,restartToken);
            var restartClient=restartConnection.Client;
            using(restartClient)
            {
                var afterRestart=await Entries(restartClient);
                check(Count(afterRestart,"verify-files","raised")==1&&Count(afterRestart,"verify-files","resolved")==1&&
                      !await ActiveIssue(restartClient,"verify-files")&&!await ActiveIssue(restartClient,"journal"),
                    "journal HTTP: both damage and recovery events survive restart; no duplicate and no journal-unavailable warning");
                var healthy=await Request(restartClient,HttpMethod.Post,"api/workspace/storage/verify","{}");
                check(healthy.GetProperty("damaged").GetInt32()==0&&healthy.GetProperty("missing").GetInt32()==0,
                    "journal HTTP: verification and stored files remain healthy after restart");
                await Task.Delay(500);
                var stable=await Entries(restartClient);
                check(Count(stable,"verify-files","raised")==1&&Count(stable,"verify-files","resolved")==1,
                    "journal HTTP: post-restart repeated verification does not duplicate journal events");
                await StopApp(second,restartClient,data);
            }
        }
        finally
        {
            if(!second.HasExited){try{second.Kill(entireProcessTree:true);}catch{}}
        }
    }
}
