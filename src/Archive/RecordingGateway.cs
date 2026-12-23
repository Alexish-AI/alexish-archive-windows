using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Alexish.Archive;

// The host records requests and responses. No model is started or polled by this gateway.
public static class RecordingGateway
{
    public static async Task Run(string[] args)
    {
        var archive=LocalUrl("ALEXISH_ARCHIVE_URL");var upstreamText=Environment.GetEnvironmentVariable("ALEXISH_UPSTREAM_URL");
        if(!Uri.TryCreate(upstreamText,UriKind.Absolute,out var upstream)||upstream.Scheme is not ("http" or "https")||upstream.UserInfo.Length>0)throw new ArgumentException("Укажи ALEXISH_UPSTREAM_URL без паролей в адресе");
        upstream=new Uri(upstream.AbsoluteUri.TrimEnd('/')+"/");
        var token=Environment.GetEnvironmentVariable("ALEXISH_RECORDING_TOKEN")??throw new ArgumentException("Укажи отдельный ключ сборщика ALEXISH_RECORDING_TOKEN");
        var source=Environment.GetEnvironmentVariable("ALEXISH_RECORDING_SOURCE")??"Локальные";var account=Environment.GetEnvironmentVariable("ALEXISH_RECORDING_ACCOUNT")??"Основной";
        var folder=Path.GetFullPath(Program.Option(args,"--outbox")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Alexish AI","Recording outbox"));GuardedFiles.EnsureDirectory(folder,"подготовка исходящей очереди записи");
        using var archiveClient=new HttpClient{BaseAddress=archive,Timeout=TimeSpan.FromSeconds(30)};archiveClient.DefaultRequestHeaders.Authorization=new("Bearer",token);
        var collections=JsonSerializer.Deserialize<JsonElement[]>(await archiveClient.GetStringAsync("/api/collector/collections"))!;var collection=collections.Single(c=>c.GetProperty("name").GetString()==source).GetProperty("id").GetGuid();
        using var modelClient=new HttpClient{Timeout=TimeSpan.FromMinutes(30)};var apiKey=Environment.GetEnvironmentVariable("ALEXISH_UPSTREAM_KEY");if(!string.IsNullOrWhiteSpace(apiKey))modelClient.DefaultRequestHeaders.Authorization=new("Bearer",apiKey);
        using var stop=new CancellationTokenSource();var builder=WebApplication.CreateBuilder(new WebApplicationOptions{Args=[]});builder.Logging.ClearProviders();
        string? modelError=null;
        var portText=Environment.GetEnvironmentVariable("ALEXISH_GATEWAY_PORT");var port=int.TryParse(portText,out var configured)?configured:0;
        builder.WebHost.UseKestrel(o=>{o.Listen(IPAddress.Loopback,port);o.Limits.MaxRequestBodySize=32*1024*1024;});var app=builder.Build();
        async Task Queue(IncomingChat value)
        {
            var name=Guid.NewGuid()+".json";
            GuardedFiles.WriteAllTextAtomic(Path.Combine(folder,name),JsonSerializer.Serialize(value,Settings.Json),"сохранение записи запроса");
            await Task.CompletedTask;
        }
        async Task Drain()
        {
            foreach(var file in Directory.EnumerateFiles(folder,"*.json").OrderBy(File.GetCreationTimeUtc))
            {
                await using var input=File.OpenRead(file);var chat=(await JsonSerializer.DeserializeAsync<IncomingChat>(input,Settings.Json,stop.Token))!;input.Position=0;using var body=new StreamContent(input);body.Headers.ContentType=new("application/json");using var response=await archiveClient.PostAsync("/api/collector/ingest/"+collection,body,stop.Token);if(!response.IsSuccessStatusCode)throw new IOException("Архив не подтвердил запись");
                var receipt=JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(stop.Token));
                foreach(var m in chat.Messages)foreach(var f in m.Attachments??[])if(f.Raw is { } raw&&ExportNormalizer.InlineAsset(raw) is { } inline)
                {using var bytes=new ByteArrayContent(inline.Bytes);using var uploaded=await archiveClient.PostAsync("/api/collector/files/"+receipt.GetProperty("messages").GetProperty(m.Id).GetGuid()+"?external="+Uri.EscapeDataString(f.Id)+"&name="+Uri.EscapeDataString(f.Name)+"&mime="+Uri.EscapeDataString(inline.Mime),bytes,stop.Token);uploaded.EnsureSuccessStatusCode();}
                input.Close();if(!GuardedFiles.TryDelete(file,"удаление подтверждённой записи"))throw new IOException("Запись исходящей очереди не удалена.");
            }
        }
        app.MapGet("/v1/models",async(HttpContext c)=>{using var response=await modelClient.GetAsync(new Uri(upstream,"models"),HttpCompletionOption.ResponseHeadersRead,c.RequestAborted);c.Response.StatusCode=(int)response.StatusCode;c.Response.ContentType=response.Content.Headers.ContentType?.ToString()??"application/json";await response.Content.CopyToAsync(c.Response.Body,c.RequestAborted);});
        app.MapPost("/v1/chat/completions",async(HttpContext c)=>
        {
            var origin=c.Request.Headers.Origin.ToString();if(origin.Length>0){c.Response.StatusCode=403;return;}
            if(c.Request.ContentType?.StartsWith("application/json",StringComparison.OrdinalIgnoreCase)!=true){c.Response.StatusCode=415;return;}
            JsonElement request;using(var doc=await JsonDocument.ParseAsync(c.Request.Body,cancellationToken:c.RequestAborted))request=doc.RootElement.Clone();
            if(!request.TryGetProperty("messages",out var list)||list.ValueKind!=JsonValueKind.Array){c.Response.StatusCode=400;return;}
            var chatId=Guid.TryParse(c.Request.Headers["X-Archive-Chat"],out var existing)?existing.ToString():Guid.NewGuid().ToString();c.Response.Headers["X-Archive-Chat"]=chatId;
            var requestId=Guid.NewGuid().ToString();var model=ExportNormalizer.String(request,"model");var messages=new List<IncomingMessage>();var position=0;
            foreach(var item in list.EnumerateArray())
            {
                var role=ExportNormalizer.String(item,"role")??"unknown";var content=item.TryGetProperty("content",out var v)?ExportNormalizer.Text(v):"";
                var mid=ExportNormalizer.String(item,"id")??"context:"+(position++)+":"+Ids.Hash(item.GetRawText());messages.Add(new(mid,role,content,item.Clone(),Attachments:ExportNormalizer.References(item)));
            }
            var title=messages.FirstOrDefault(m=>m.Role=="user")?.Text??"Беседа локальной модели";if(title.Length>160)title=title[..160];
            IncomingChat Chat(List<IncomingMessage>? m,List<IncomingEvent> e)=>new(source,account,chatId,title,null,model,m??[],e);
            await Queue(Chat(messages,[new(requestId+":request","model-request",Clean(request),DateTimeOffset.UtcNow)]));
            // Recording survives an upstream error and an archive outage; the durable outbox is retried.
            using var upstreamRequest=new HttpRequestMessage(HttpMethod.Post,new Uri(upstream,"chat/completions")){Content=new StringContent(request.GetRawText(),Encoding.UTF8,"application/json")};
            HttpResponseMessage response;
            try{response=await modelClient.SendAsync(upstreamRequest,HttpCompletionOption.ResponseHeadersRead,stop.Token);}
        catch(Exception){modelError="Нет связи с моделью";await Queue(Chat(null,[new(requestId+":error","model-error",JsonSerializer.SerializeToElement(new{error="request_failed"}),DateTimeOffset.UtcNow)]));c.Response.StatusCode=502;return;}
            using(response)
            {
                c.Response.StatusCode=(int)response.StatusCode;var type=response.Content.Headers.ContentType?.ToString()??"application/json";c.Response.ContentType=type;
                modelError=response.IsSuccessStatusCode?null:"Модель вернула HTTP "+(int)response.StatusCode;
                if(type.Contains("text/event-stream"))
                {
                    using var reader=new StreamReader(await response.Content.ReadAsStreamAsync(stop.Token));string? line;var seq=0;var outputs=new Dictionary<int,StringBuilder>();var finished=new HashSet<int>();
                    while((line=await reader.ReadLineAsync(stop.Token)) is not null)
                    {
                        JsonElement frame=JsonSerializer.SerializeToElement(new{text=line});
                        if(line.StartsWith("data:"))try
                        {
                            using var parsed=JsonDocument.Parse(line[5..]);frame=Clean(parsed.RootElement);
                            if(parsed.RootElement.TryGetProperty("choices",out var choices))foreach(var choice in choices.EnumerateArray())
                            {
                                var index=choice.TryGetProperty("index",out var ci)?ci.GetInt32():0;if(!outputs.TryGetValue(index,out var output))outputs[index]=output=new();
                                if(choice.TryGetProperty("delta",out var delta)&&ExportNormalizer.String(delta,"content") is { } text)output.Append(text);
                                if(choice.TryGetProperty("finish_reason",out var reason)&&reason.ValueKind!=JsonValueKind.Null)finished.Add(index);
                            }
                        }catch(JsonException){}
                        await Queue(Chat(null,[new(requestId+":frame:"+(seq++),"model-stream",frame,DateTimeOffset.UtcNow)]));
                        if(!c.RequestAborted.IsCancellationRequested)try{await c.Response.WriteAsync(line+"\n",c.RequestAborted);await c.Response.Body.FlushAsync(c.RequestAborted);}catch(Exception)when(c.RequestAborted.IsCancellationRequested){}
                    }
                    var complete=outputs.Where(x=>finished.Contains(x.Key)).Select(x=>new IncomingMessage(requestId+":assistant:"+x.Key,"assistant",x.Value.ToString())).ToList();
                    await Queue(Chat(complete,[new(requestId+":end","model-stream-end",JsonSerializer.SerializeToElement(new{finished=finished.ToArray(),frames=seq}),DateTimeOffset.UtcNow)]));
                }
                else
                {
                    var body=await response.Content.ReadAsStringAsync(stop.Token);JsonElement raw;try{using var doc=JsonDocument.Parse(body);raw=Clean(doc.RootElement);}catch(JsonException){raw=JsonSerializer.SerializeToElement(new{text=body});}
                    var complete=new List<IncomingMessage>();if(raw.TryGetProperty("choices",out var choices))foreach(var choice in choices.EnumerateArray())if(choice.TryGetProperty("message",out var message))complete.Add(new(requestId+":assistant:"+complete.Count,ExportNormalizer.String(message,"role")??"assistant",message.TryGetProperty("content",out var v)?ExportNormalizer.Text(v):"",message.Clone(),Attachments:ExportNormalizer.References(message)));
                    await Queue(Chat(complete,[new(requestId+":response","model-response",raw,DateTimeOffset.UtcNow)]));if(!c.RequestAborted.IsCancellationRequested)await c.Response.WriteAsync(body,c.RequestAborted);
                }
            }
        });
        await app.StartAsync();var address=app.Urls.Single();GuardedFiles.WriteAllText(Path.Combine(folder,"gateway-address.txt"),address+"/v1\n","публикация адреса шлюза");
        var drain=Task.Run(async()=>{while(!stop.IsCancellationRequested){try{await Drain();await archiveClient.PostAsJsonAsync("/api/collector/heartbeat",new{source,account,enabled=true,progress=new{queued=Directory.EnumerateFiles(folder,"*.json").Count(),archiveError=(string?)null,modelError}},stop.Token);}catch(Exception)when(!stop.IsCancellationRequested){}try{await Task.Delay(3000,stop.Token);}catch(OperationCanceledException){return;}}});
        Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;stop.Cancel();};try{await app.WaitForShutdownAsync(stop.Token);}catch(OperationCanceledException){}stop.Cancel();await drain;await app.DisposeAsync();
    }
    private static Uri LocalUrl(string name){if(!Uri.TryCreate(Environment.GetEnvironmentVariable(name),UriKind.Absolute,out var url)||url.Scheme!="http"||url.Host!="127.0.0.1")throw new ArgumentException("Настрой локальный "+name);return url;}
    private static JsonElement Clean(JsonElement value)
    {
        var node=JsonNode.Parse(value.GetRawText());void Walk(JsonNode? n){if(n is JsonObject o)foreach(var key in o.Select(x=>x.Key).ToArray()){if(System.Text.RegularExpressions.Regex.IsMatch(key,"^(access_?token|refresh_?token|authorization|cookie|password|api_?key)$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))o.Remove(key);else Walk(o[key]);}else if(n is JsonArray a)foreach(var x in a)Walk(x);}Walk(node);return JsonSerializer.SerializeToElement(node);
    }
}
