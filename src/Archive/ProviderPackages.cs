using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Alexish.Archive;

internal sealed partial class ExportPackage
{
    internal string? Provider {get;private set;}
    internal bool Mixed {get;private set;}
    internal List<(IncomingChat Chat,DateTimeOffset? At)> Normalized {get;}=[];
    internal List<string> Uncertain {get;}=[];
    internal List<ZipArchiveEntry> Unlinked {get;}=[];
    private readonly Dictionary<IncomingAttachment,ZipArchiveEntry> Linked=new();
    private readonly List<ZipArchiveEntry> selected=[];
    internal long PayloadBytes=>Linked.Values.Concat(Unlinked).Concat(Profiles).Sum(e=>e.Length);
    private string? scopeHash;
    internal string ScopeFingerprint()=>scopeHash??throw Invalid();

    private const string GeminiFolder="Takeout/Мои действия/Приложения Gemini/";
    private static bool Google(ZipArchiveEntry e)=>e.FullName.StartsWith("Takeout/",StringComparison.OrdinalIgnoreCase);
    private static bool Gemini(ZipArchiveEntry e)=>e.FullName.StartsWith(GeminiFolder,StringComparison.Ordinal)
        && e.Name.Length>0 && e.FullName.Length==GeminiFolder.Length+e.Name.Length;
    private static bool Html(ZipArchiveEntry e)=>e.Name.EndsWith(".html",StringComparison.OrdinalIgnoreCase);
    private static bool DeepSeekEntry(ZipArchiveEntry e)=>e.FullName=="chat_session_index.json"||
        e.FullName.StartsWith("chat_sessions/",StringComparison.Ordinal);
    private static InvalidDataException Invalid()=>new("format");

    private IEnumerable<ZipArchiveEntry> Scope(ZipArchive archive,string? requested=null)
    {
        var google=archive.Entries.Any(Google);
        var grokBackend=archive.Entries.FirstOrDefault(GrokBackend);
        var grok=grokBackend is not null;
        var deep=archive.Entries.Any(DeepSeekEntry);
        if(requested is not null&&requested is not ("Gemini" or "Grok" or "DeepSeek"))
        {
            // A generic source must not inherit a foreign provider's scope. Keep
            // the original chat files and ordinary documents for its importer,
            // but never publish a Takeout, xAI or DeepSeek scope under it.
            var grokFolder=grokBackend is null?null:grokBackend.FullName[..^grokBackend.Name.Length];
            selected.AddRange(archive.Entries.Where(e=>!Google(e)&&!DeepSeekEntry(e)&&
                (grokFolder is null||!e.FullName.StartsWith(grokFolder,StringComparison.Ordinal))));
            Provider=null;
            Mixed=selected.Count!=archive.Entries.Count;
            return selected;
        }
        var provider=requested switch
        {
            "Gemini" when google=>"Gemini",
            "Grok" when grok=>"Grok",
            "DeepSeek" when deep=>"DeepSeek",
            _=>google?"Gemini":grok?"Grok":deep?"DeepSeek":null
        };
        if(provider=="Gemini")
        {
            Provider="Gemini";
            selected.AddRange(archive.Entries.Where(Gemini));
            if(selected.Count(Html)!=1)throw Invalid();
        }
        else if(provider=="Grok")
        {
            Provider="Grok";
            SelectGrok(archive);
        }
        else if(provider=="DeepSeek")
        {
            Provider="DeepSeek";
            if(google||grok)
                selected.AddRange(archive.Entries.Where(e=>e.FullName is "manifest.json" or "user.json"||DeepSeekEntry(e)));
            else selected.AddRange(archive.Entries);
        }
        else return archive.Entries;
        Mixed=selected.Count!=archive.Entries.Count;
        return selected;
    }

    internal static FileStream Spool(string folder)
    {
        using var directory=GuardedDirectory.PinOrCreate(folder,"временный файл загрузки");
        return directory.CreateSpool(".upload-","временный файл загрузки");
    }

    // Check the central directory even when the owner chose the wrong provider.
    // Unrelated Google products are never read from the ZIP or published as blobs.
    internal static async Task<FileStream?> SelectPrivateScope(Stream input,string source,string folder,CancellationToken cancel)
    {
        input.Position=0;
        if(input.Length>MaxFile)throw new InvalidDataException("size");
        if(input.ReadByte()!='P')
        {
            if(source is "Gemini" or "Grok")throw Invalid();
            return null;
        }
        CheckDirectory(input);
        using var archive=new ZipArchive(input,ZipArchiveMode.Read,true);
        if(archive.Entries.Count>100000)throw Invalid();
        if(!archive.Entries.Any(Google)&&!archive.Entries.Any(GrokBackend))
        {
            if(source is "Gemini" or "Grok")throw Invalid();
            return null;
        }
        using var package=new ExportPackage(input,source);
        if(package.Provider is not null&&package.Provider!=source)throw Invalid();
        if(!package.Mixed)return null;
        var scoped=Spool(folder);
        try
        {
            using(var output=new ZipArchive(scoped,ZipArchiveMode.Create,true))
            {
                foreach(var e in package.selected.OrderBy(e=>e.FullName,StringComparer.Ordinal))
                {
                    cancel.ThrowIfCancellationRequested();
                    var name=source=="Grok"?e.FullName.Replace("//","/"):e.FullName;
                    var copy=output.CreateEntry(name,CompressionLevel.NoCompression);
                    copy.LastWriteTime=e.LastWriteTime;
                    await using var target=copy.Open();
                    await using var from=package.Open(e);
                    await from.CopyToAsync(target,cancel);
                    from.Verify();
                    if(scoped.Length>MaxFile)throw new InvalidDataException("size");
                }
            }
            scoped.Position=0;
            return scoped;
        }
        catch{await scoped.DisposeAsync();throw;}
    }

    internal static string Media(string name)=>Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png"=>"image/png",".jpg" or ".jpeg"=>"image/jpeg",".webp"=>"image/webp",
        ".mp3"=>"audio/mpeg",".wav"=>"audio/wav",".mp4"=>"video/mp4",".pdf"=>"application/pdf",
        ".txt"=>"text/plain",".md"=>"text/markdown",
        ".docx"=>"application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        _=>"application/octet-stream"
    };

    private async Task InspectProvider(CancellationToken cancel,Func<long,Task>? report)
    {
        var documents=new Dictionary<string,JsonElement>(StringComparer.Ordinal);
        var buffer=new byte[128*1024];
        using var digest=Mixed?IncrementalHash.CreateHash(HashAlgorithmName.SHA256):null;
        long done=0,metadata=0;
        foreach(var entry in selected)
        {
            cancel.ThrowIfCancellationRequested();
            await using var stream=Open(entry);
            if(report!=null)stream.Measured=_=>report(done+stream.Count);
            if(Provider=="Grok"&&GrokBackend(entry))
            {
                if(entry.Length>64L<<20)throw new InvalidDataException("size");
                using var bufferDoc=new MemoryStream();
                await stream.CopyToAsync(bufferDoc,cancel);
                var bytes=bufferDoc.GetBuffer().AsMemory(0,(int)bufferDoc.Length);
                digest?.AppendData(bytes.Span);
                using var doc=JsonDocument.Parse(bytes);
                ValidateJson(doc.RootElement);
                ReadGrok(doc.RootElement.Clone(),entry,cancel);
            }
            else if(Provider=="DeepSeek"&&entry.Name.EndsWith(".json",StringComparison.Ordinal)&&
                (!entry.FullName.Contains('/')||entry.FullName.StartsWith("chat_sessions/",StringComparison.Ordinal)&&entry.FullName.Count(c=>c=='/')==1))
            {
                if(entry.Length>64L<<20 || (metadata+=entry.Length)>256L<<20)throw new InvalidDataException("size");
                using var doc=await JsonDocument.ParseAsync(stream,cancellationToken:cancel);
                ValidateJson(doc.RootElement);
                documents.Add(entry.FullName,doc.RootElement.Clone());
            }
            else
            {
                digest?.AppendData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{entry.FullName,entry.Length})));
                using var markup=Provider=="Gemini"&&Html(entry)?new MemoryStream():null;
                if(markup!=null&&entry.Length>64L<<20)throw new InvalidDataException("size");
                int n;
                while((n=await stream.ReadAsync(buffer,cancel))!=0)
                {
                    digest?.AppendData(buffer,0,n);
                    markup?.Write(buffer,0,n);
                }
                if(markup!=null)ReadGemini(new System.Text.UTF8Encoding(false,true).GetString(markup.GetBuffer(),0,(int)markup.Length),cancel);
            }
            stream.Verify();
            done+=stream.Count;
        }
        if(digest!=null)scopeHash=Convert.ToHexStringLower(digest.GetHashAndReset());
        if(Provider=="DeepSeek")ReadDeepSeek(documents,cancel);
        else
        {
            var used=Linked.Values.ToHashSet();
            // The export may list generated images without links. Preserve the
            // binaries as owner-only sources. Never assign them by ZIP order.
            Unlinked.AddRange(selected.Where(e=>!Html(e)&&!GrokBackend(e)&&!used.Contains(e)));
        }
    }

    private static string? Field(JsonElement v,string key)=>ExportNormalizer.String(v,key);
    private static string? NumberId(JsonElement m,string key)=>m.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Number&&
        v.TryGetInt64(out _)?v.GetRawText():null;
    private void ReadDeepSeek(Dictionary<string,JsonElement> docs,CancellationToken cancel)
    {
        if(!docs.TryGetValue("manifest.json",out var manifest)||!manifest.TryGetProperty("export_format_version",out var version)||
            !version.TryGetInt32(out var v)||v!=3||!docs.TryGetValue("chat_session_index.json",out var index)||
            index.ValueKind!=JsonValueKind.Array)throw Invalid();
        if(docs.TryGetValue("user.json",out var user))
        {
            Account(Field(user,"user_id"));
            Profiles.Add(zip!.GetEntry("user.json")!);
        }
        var unique=new HashSet<string>();
        foreach(var info in index.EnumerateArray())
        {
            cancel.ThrowIfCancellationRequested();
            var id=Field(info,"id");
            if(string.IsNullOrWhiteSpace(id)||id.IndexOfAny(['/', '\\'])>=0||!unique.Add(id)||
               !docs.TryGetValue("chat_sessions/"+id+".json",out var raw)||Field(raw,"id")!=id||
               !raw.TryGetProperty("messages",out var list)||list.ValueKind!=JsonValueKind.Array||
               !info.TryGetProperty("message_count",out var count)||count.GetInt32()!=list.GetArrayLength())throw Invalid();
            var chat=new IncomingChat("DeepSeek","",id,Field(raw,"title")??Field(info,"title")??"Без названия",null,Field(raw,"model"),[],[],
                CreatedAt:ExportNormalizer.Time(raw,"created_at")??ExportNormalizer.Time(info,"created_at")??ExportNormalizer.Time(raw,"create_time")??ExportNormalizer.Time(raw,"inserted_at")??ExportNormalizer.Time(info,"inserted_at"),
                UpdatedAt:ExportNormalizer.Time(raw,"updated_at")??ExportNormalizer.Time(info,"updated_at"));
            foreach(var m in list.EnumerateArray())
            {
                cancel.ThrowIfCancellationRequested();
                var mid=NumberId(m,"id");
                if(mid==null || m.TryGetProperty("parent_id",out var parent)&&parent.ValueKind!=JsonValueKind.Null&&NumberId(m,"parent_id")==null)
                {
                    Uncertain.Add(id+":"+Ids.Hash(ImportIdentity.Canonical(m)));
                    continue;
                }
                var at=ExportNormalizer.Time(m,"inserted_at");
                var role=Field(m,"role")?.ToLowerInvariant()??throw Invalid();
                var parts=new List<string>();
                var refs=new List<IncomingAttachment>();
                int pos=0;
                foreach(var b in m.GetProperty("fragments").EnumerateArray())
                {
                    var kind=Field(b,"type")??throw Invalid();
                    switch(kind)
                    {
                        case "REQUEST":case "RESPONSE":case "CONTENT_RISK":
                            parts.Add(Field(b,"content")??throw Invalid());break;
                        case "FILE":
                            foreach(var f in b.GetProperty("files").EnumerateArray())
                            {
                                var name=Field(f,"file_name")??throw Invalid();
                                var attachment=new IncomingAttachment(Field(f,"id")??throw Invalid(),name,Media(name),f);
                                refs.Add(attachment);
                                if(Field(f,"export_path") is {} path)
                                {
                                    if(!path.StartsWith("chat_sessions/",StringComparison.Ordinal)||path.Count(c=>c=='/')!=2)throw Invalid();
                                    if(zip!.GetEntry(path) is {} match)
                                    {
                                        if(match.Length!=f.GetProperty("file_size").GetInt64())throw Invalid();
                                        Linked[attachment]=match;
                                    }
                                }
                            }
                            break;
                        default:
                            // Preserve reasoning, tools and unknown typed fragments
                            // as searchable observations, separate from the answer.
                            var key=mid+":"+pos+":"+Ids.Hash(ImportIdentity.Canonical(b));
                            chat.Events!.Add(new(key,kind=="THINK"?"reasoning":kind,b,at));
                            break;
                    }
                    pos++;
                }
                chat.Messages.Add(new(mid,role,string.Join("\n",parts),m,NumberId(m,"parent_id"),at,refs));
            }
            if(chat.Messages.Count>10000||chat.Events!.Count>10000)throw Invalid();
            Normalized.Add((chat,ImportIdentity.Updated(raw)));
        }
        if(unique.Count!=docs.Keys.Count(k=>k.StartsWith("chat_sessions/",StringComparison.Ordinal)))throw Invalid();
    }
}
