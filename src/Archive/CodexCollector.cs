using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Alexish.Archive;

public sealed class CodexCollector(ArchiveStore store,Settings settings,Health health)
{
    private Access? access;
    private readonly Dictionary<string,string> profileHashes=new();
    private DateTimeOffset lastProfiles=DateTimeOffset.MinValue;
    public async Task Run(CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            if(settings.CollectionPaused) { await Task.Delay(TimeSpan.FromSeconds(2),stop); continue; }
            if(settings.CodexRoot is string root && Directory.Exists(root))
            {
                health.Clear("codex-root");
                if(DateTimeOffset.UtcNow-lastProfiles>TimeSpan.FromMinutes(1))
        {try{await CollectProfileFiles(root);health.Clear("codex-profiles");lastProfiles=DateTimeOffset.UtcNow;}catch(Exception){health.Set("codex-profiles","yellow","Инструкции или память Codex не сохранены.");}}
                foreach(var folder in new[]{"sessions","archived_sessions"})
                {
                    var path=Path.Combine(root,folder); if(!Directory.Exists(path))continue;
                    foreach(var file in Directory.EnumerateFiles(path,"*.jsonl",SearchOption.AllDirectories))
                    {
                        if (settings.CollectionPaused) break;
                        try { await CollectFile(file,stop); health.Clear("codex:"+file); }
                        catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
            catch(Exception){health.Set("codex:"+file,"red","Не удалось сохранить журнал Codex: "+Path.GetFileName(file)+".");}
                        if(stop.IsCancellationRequested)return;
                    }
                }
            }
            else if(settings.CodexRoot is not null)health.Set("codex-root","red","Настроенная папка журналов Codex недоступна");
            try{await Task.Delay(TimeSpan.FromSeconds(5),stop);}catch(OperationCanceledException){return;}
        }
    }
    private async Task CollectProfileFiles(string root)
    {
        access??=await store.InternalCollector();var files=new List<string>();
        foreach(var name in new[]{"AGENTS.md","instructions.md","MEMORY.md"})if(File.Exists(Path.Combine(root,name)))files.Add(Path.Combine(root,name));
        foreach(var folder in new[]{"memories","memory","skills"})
        {
            var directory=Path.Combine(root,folder);if(!Directory.Exists(directory))continue;
            files.AddRange(Directory.EnumerateFiles(directory,"*.md",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint}));
        }
        foreach(var file in files)
        {
            await using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(input.Length>8*1024*1024)throw new InvalidDataException("Слишком большой файл инструкций");
            using var reader=new StreamReader(input);var text=await reader.ReadToEndAsync();var hash=Ids.Hash(text);if(profileHashes.GetValueOrDefault(file)==hash)continue;
            await store.IngestProfile(access,Ids.Stable("collection","Codex"),new IncomingProfile("Codex","local","file:"+Path.GetRelativePath(root,file),file.Contains("memor",StringComparison.OrdinalIgnoreCase)?"memory":"instructions",text,JsonSerializer.SerializeToElement(new{path=file,format="markdown",provenance="local-file"})));
            profileHashes[file]=hash;health.Saved();
        }
    }
    public async Task CollectFile(string path,CancellationToken stop=default)
    {
        await using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.Asynchronous);
        var identity=Identity(input.SafeFileHandle);
        var saved=await store.Offset(path); long position=0;
        if(saved is { } o && o.Identity==identity && o.Position<=input.Length && await Anchor(input,o.Position)==o.Anchor)position=o.Position;
        var session=await SessionId(input,path); input.Position=position;
        var pending=new MemoryStream(); var buffer=new byte[65536];var batch=new List<(long End,byte[] Line)>();long cursor=position;
        int n;
        while((n=await input.ReadAsync(buffer,stop))>0)
        {
            for(var i=0;i<n;i++)
            {
                cursor++; if(buffer[i]==10){batch.Add((cursor,pending.ToArray()));pending.SetLength(0);}
                else {pending.WriteByte(buffer[i]);if(pending.Length>16*1024*1024)throw new InvalidDataException("Слишком длинная строка журнала");}
                if(batch.Count>=100){await SaveBatch(batch,session,path);position=batch[^1].End;await store.SaveOffset(path,identity,position,await Anchor(input,position));batch.Clear();}
            }
        }
        if(batch.Count>0){await SaveBatch(batch,session,path);position=batch[^1].End;await store.SaveOffset(path,identity,position,await Anchor(input,position));}
        // An unfinished last line is retried from the last acknowledged byte, never skipped.
    }
    private async Task SaveBatch(List<(long End,byte[] Line)> batch,string session,string path)
    {
        access??=await store.InternalCollector();
        var messages=new List<IncomingMessage>();var events=new List<IncomingEvent>();var profiles=new List<IncomingProfile>();var images=new List<(string Message,string Id,string Mime,byte[] Bytes)>();string? model=null;string? title=null;
        foreach(var (end,line) in batch)
        {
            if(line.Length==0)continue;
            using var document=JsonDocument.Parse(line);var raw=document.RootElement.Clone();var type=Text(raw,"type")??"unknown";
            var payload=raw.TryGetProperty("payload",out var p)?p:raw;
            DateTimeOffset? time=DateTimeOffset.TryParse(Text(raw,"timestamp"),out var t)?t:null;
            var eventId=$"{session}:{end}:{Convert.ToHexStringLower(SHA256.HashData(line))}";
            events.Add(new IncomingEvent(eventId,type,raw,time));
            if(Text(payload,"type") is "function_call_output" or "tool_result" or "mcp_tool_call_end")
            {
                var refs=new List<IncomingAttachment>();var seen=new HashSet<string>();var messageId="tool-images:"+eventId;var index=0;
                foreach(var image in ToolImages(payload))
                {
                    if(image.Bytes is not null&&!seen.Add(Convert.ToHexStringLower(SHA256.HashData(image.Bytes))))continue;
                    var imageId="tool-image:"+(++index);var ext=image.Mime=="image/jpeg"?"jpg":image.Mime.Split('/').Last();
                    refs.Add(new(imageId,"результат-инструмента-"+index+"."+ext,image.Mime));
                    if(image.Bytes is null)health.Set("codex-images","yellow","В результате инструмента есть картинка без читаемого оригинала");else images.Add((messageId,imageId,image.Mime,image.Bytes));
                }
                if(refs.Count>0)messages.Add(new(messageId,"tool","Картинки из результата инструмента",JsonSerializer.SerializeToElement(new{origin_event=eventId,provenance="tool-result"}),Time:time,Attachments:refs));
            }
            if(type=="turn_context")model=Text(payload,"model")+(Text(payload,"effort") is string effort ? " · "+effort:"");
            if(type=="session_meta")
            {
                title=Text(payload,"title");
                if(payload.TryGetProperty("base_instructions",out var instructions))
                    profiles.Add(new IncomingProfile("Codex","local",session+":base-instructions","instructions",instructions.ValueKind==JsonValueKind.String?instructions.GetString()!:instructions.GetRawText(),instructions,Ids.Stable("chat","Codex","local",session)));
            }
            if(type=="response_item" && Text(payload,"type")=="message")
            {
                var role=Text(payload,"role")??"unknown"; var text=new StringBuilder();
                var externalId=Text(payload,"id")??$"line:{end}";var hasImage=false;var partIndex=0;
                if(payload.TryGetProperty("content",out var content)&&content.ValueKind==JsonValueKind.Array)
                    foreach(var part in content.EnumerateArray())
                    {
                        partIndex++;if(Text(part,"text") is string value)text.AppendLine(value);
                        if(Text(part,"type")=="input_image" && Text(part,"image_url") is string image)
                        {
                            hasImage=true;var separator=image.IndexOf(",",StringComparison.Ordinal);
                            if(image.StartsWith("data:image/",StringComparison.Ordinal)&&separator>0&&image[..separator].EndsWith(";base64",StringComparison.Ordinal))
                            {var mime=image[5..(separator-7)];images.Add((externalId,"embedded-image:"+partIndex,mime,Convert.FromBase64String(image[(separator+1)..])));}
                            else health.Set("codex-images","yellow","В журнале Codex есть изображение без полученного оригинала");
                        }
                    }
                if(text.Length>0||hasImage)messages.Add(new IncomingMessage(externalId,role,text.ToString().TrimEnd(),payload,Text(payload,"parent_id"),time));
            }
        }
        var firstUser=messages.FirstOrDefault(m=>m.Role=="user"&&!m.Text.TrimStart().StartsWith('<')&&!m.Text.TrimStart().StartsWith("# AGENTS")&&!m.Text.TrimStart().StartsWith("# Skills"))?.Text.Split('\n').FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x));
        if(firstUser is not null)firstUser=firstUser[..Math.Min(120,firstUser.Length)];
        await store.Ingest(access,Ids.Stable("collection","Codex"),new IncomingChat("Codex","local",session,
            title??firstUser??Path.GetFileNameWithoutExtension(path),null,model,messages,events,
            CreatedAt:messages.Count>0?messages.Min(m=>m.Time):null,
            UpdatedAt:messages.Count>0?messages.Max(m=>m.Time):null));
        foreach(var profile in profiles)await store.IngestProfile(access,Ids.Stable("collection","Codex"),profile);
        var chatId=Ids.Stable("chat","Codex","local",session);
        foreach(var image in images)
        {var ext=image.Mime=="image/jpeg"?"jpg":image.Mime.Split('/').Last();await store.PutFile(access,Ids.Stable("message",chatId.ToString(),image.Message),image.Id,"изображение-"+image.Id.Split(':').Last()+"."+ext,image.Mime,new MemoryStream(image.Bytes));}
        health.Saved();
    }
    private static async Task<string> SessionId(FileStream input,string path)
    {
        input.Position=0;using var bytes=new MemoryStream();var b=new byte[4096];int n;bool ended=false;
        while(!ended && bytes.Length<16*1024*1024 && (n=await input.ReadAsync(b))>0){var index=Array.IndexOf(b,(byte)10,0,n);var length=index<0?n:index;bytes.Write(b,0,length);ended=index>=0;}
        try{using var document=JsonDocument.Parse(bytes.ToArray());var first=document.RootElement;var p=first.GetProperty("payload");return Text(p,"id")??Path.GetFileNameWithoutExtension(path);}
        catch(JsonException){return Path.GetFileNameWithoutExtension(path);}
        finally{input.Position=0;}
    }
    private static string? Text(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
    private static IEnumerable<(string Mime,byte[]? Bytes)> ToolImages(JsonElement value,int depth=0)
    {
        if(depth>20)yield break;
        if(value.ValueKind==JsonValueKind.String)
        {
            var text=value.GetString()!;var separator=text.IndexOf(',');
            if(text.StartsWith("data:image/",StringComparison.Ordinal)&&separator>0&&text[..separator].EndsWith(";base64",StringComparison.Ordinal))
            {yield return(text[5..(separator-7)],ImageBytes(text[(separator+1)..]));yield break;}
            JsonDocument? nested=null;if(text.TrimStart().StartsWith('{')||text.TrimStart().StartsWith('['))try{nested=JsonDocument.Parse(text);}catch(JsonException){}
            if(nested is not null)using(nested)foreach(var image in ToolImages(nested.RootElement,depth+1))yield return image;
        }
        else if(value.ValueKind==JsonValueKind.Array)foreach(var item in value.EnumerateArray())foreach(var image in ToolImages(item,depth+1))yield return image;
        else if(value.ValueKind==JsonValueKind.Object)
        {
            if(Text(value,"type")=="image"&&Text(value,"data") is { } encoded)
            {yield return(Text(value,"mimeType")??Text(value,"mime_type")??"image/png",ImageBytes(encoded));yield break;}
            foreach(var property in value.EnumerateObject())if(property.Name!="encrypted_content")foreach(var image in ToolImages(property.Value,depth+1))yield return image;
        }
    }
    private static byte[]? ImageBytes(string encoded)
    {if(encoded.Length>24*1024*1024)return null;try{var bytes=Convert.FromBase64String(encoded);return bytes.Length>0&&bytes.Length<=16*1024*1024?bytes:null;}catch(FormatException){return null;}}
    private static async Task<string> Anchor(FileStream input,long position)
    {var old=input.Position;input.Position=Math.Max(0,position-128);var buf=new byte[(int)Math.Min(position,128)];await input.ReadExactlyAsync(buf);input.Position=old;return Convert.ToHexStringLower(SHA256.HashData(buf));}
    [StructLayout(LayoutKind.Sequential)]private struct FileInformation{public uint Attributes;public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;}
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetFileInformationByHandle(SafeFileHandle h,out FileInformation info);
    private static string Identity(SafeFileHandle h){if(!GetFileInformationByHandle(h,out var i))throw new IOException("Идентичность файла недоступна");return $"{i.Volume:x8}:{i.IndexHigh:x8}:{i.IndexLow:x8}";}
}
