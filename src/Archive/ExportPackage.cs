using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Alexish.Archive;

// The provider must match every chat in the package. An extension, a profile
// filename or an account hint alone is never sufficient for auto-discovery.
internal sealed partial class ExportPackage : IDisposable
{
    internal const long MaxFile=4L*1024*1024*1024;
    private readonly ZipArchive? zip;
    private readonly Stream input;
    internal readonly List<ZipArchiveEntry?> Chats=[];
    internal readonly List<ZipArchiveEntry> Profiles=[];
    internal readonly Dictionary<string,string> Aliases=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Chat,string Message),List<IncomingAttachment>> library=[];
    internal void IncludeLibrary(IncomingChat chat)
    {
        if(chat.Source!="ChatGPT")return;
        foreach(var m in chat.Messages)
            if(m.Attachments is {} refs && library.TryGetValue((chat.Id,m.Id),out var found))
                foreach(var file in found)
                    if(refs.All(f=>f.Id!=file.Id))refs.Add(file);
    }
    private readonly Dictionary<string,ZipArchiveEntry[]> files=new(StringComparer.OrdinalIgnoreCase);
    internal string Source {get;private set;}="";
    internal string? Identity {get;private set;}
    internal long Bytes {get;private set;}
    internal int Count {get;private set;}
    internal bool IsZip=>zip!=null;
    internal static bool Potential(Stream stream)=>ExportDetection.Potential(stream);

    internal static bool HasImportData(Stream input)
    {
        input.Position=0;
        if(input.ReadByte()=='P')
        {
            try
            {
                CheckDirectory(input);
                using var archive=new ZipArchive(input,ZipArchiveMode.Read,true);
                return archive.Entries.Any(e=>Gemini(e)||GrokBackend(e)||e.FullName=="chat_session_index.json"||
                    Regex.IsMatch(e.Name,@"^(conversations(-[0-9]+)?|chats|archive|memories|memory)\.json$",RegexOptions.IgnoreCase)||
                    Regex.IsMatch(e.FullName,@"(^|/)(projects|memories)/[^/]+\.json$",RegexOptions.IgnoreCase));
            }
            finally{input.Position=0;}
        }
        // Structural streaming prefilter for root-level chat arrays accepted by
        // ReadChats. Errors and unrelated JSON are ignored; Inspect validates fully.
        return ExportDetection.JsonHasImportData(input);
    }

    internal static string[] AvailableProviders(Stream input)
    {
        input.Position=0;
        try
        {
            using var archive=new ZipArchive(input,ZipArchiveMode.Read,true);
            var providers=new List<string>(3);
            if(archive.Entries.Any(Gemini))providers.Add("Gemini");
            if(archive.Entries.Any(GrokBackend))providers.Add("Grok");
            if(archive.Entries.Any(DeepSeekEntry))providers.Add("DeepSeek");
            return providers.ToArray();
        }
        finally{input.Position=0;}
    }

    private static void CheckDirectory(Stream input)
    {
        // Bound central directory allocation before ZipArchive enumerates entries.
        var tail=new byte[Math.Min(input.Length,65557)];
        input.Seek(-tail.Length,SeekOrigin.End);input.ReadExactly(tail);
        int end=tail.AsSpan().LastIndexOf("PK\x05\x06"u8);
        if(end<0||end+22>tail.Length)throw new InvalidDataException();
        long size=BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end+12));
        if(size==uint.MaxValue)throw new InvalidDataException();
        if(size>32L*1024*1024)throw new InvalidDataException();
        input.Position=0;
    }
    internal ExportPackage(Stream input,string? requested=null)
    {
        this.input=input;
        if(input.Length is <=0 or >MaxFile || !Potential(input)) throw new InvalidDataException("format");
        if(input.ReadByte()!='P'){input.Position=0;Chats.Add(null);Bytes=input.Length;return;}
        CheckDirectory(input);
        zip=new ZipArchive(input,ZipArchiveMode.Read,true);
        try
        {
            if(zip.Entries.Count>100000)throw new InvalidDataException();
            var entries=Scope(zip,requested).ToArray();
            var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in entries)
            {
                // The xAI asset prefix uses a literal double slash before the UUID.
                // SelectGrok has already checked the complete path, including the UUID.
                var path=Provider=="Grok"?entry.FullName.Replace("//","/"):entry.FullName;
                var parts=path.TrimEnd('/').Split('/');
                if(!unique.Add(path)||path.Length>1024||parts.Length>24||path.IndexOfAny(['\\',':','\0'])>=0||
                    parts.Any(p=>p is "" or "." or ".." || p.EndsWith(' ')||p.EndsWith('.'))||
                    ((entry.ExternalAttributes>>16)&0xf000)==0xa000 || (entry.ExternalAttributes&0x400)!=0 ||
                    entry.IsEncrypted || entry.Length<0 || entry.Length>MaxFile ||
                    entry.CompressedLength<0||entry.CompressedLength>MaxFile||entry.Length>Math.Max(8L<<20,entry.CompressedLength*250))
                    throw new InvalidDataException("unsafe");
                Bytes+=entry.Length;
                if(Bytes>16L*1024*1024*1024)throw new InvalidDataException("size");
                var name=entry.Name;
                if(Regex.IsMatch(name,@"^(conversations(-[0-9]+)?|chats|archive)\.json$",RegexOptions.IgnoreCase))
                    Chats.Add(entry);
                else if(Regex.IsMatch(path,@"(^|/)(memories/[^/]+|projects/[^/]+|memories|memory|users?|user_settings|custom_instructions)\.json$",RegexOptions.IgnoreCase))
                    Profiles.Add(entry);
            }
            if(Provider!=null){Chats.Clear();Profiles.Clear();return;}
            if(Chats.Count==0&&Profiles.Count==0)throw new InvalidDataException("format");
            var documents=Chats.Concat(Profiles).ToHashSet();
            // Sidecar JSON and HTML may be real message attachments. Metadata
            // documents were excluded above; Find still matches only an
            // explicit attachment ID or file name from a saved message.
            files=entries.Where(e=>e.Name.Length>0&&!documents.Contains(e))
                .GroupBy(e=>e.Name,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.OrdinalIgnoreCase);
        }
        catch{zip.Dispose();throw;}
    }

    private static string Identify(JsonElement chat,string? requested)
    {
        if(chat.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("format");
        var chatGpt=chat.TryGetProperty("mapping",out var map)&&map.ValueKind==JsonValueKind.Object;
        var claude=chat.TryGetProperty("chat_messages",out var list)&&list.ValueKind==JsonValueKind.Array;
        var archive=chat.TryGetProperty("messages",out var messages)&&messages.ValueKind==JsonValueKind.Array &&
            ExportNormalizer.String(chat,"source")!=null && ExportNormalizer.String(chat,"account")!=null;
        if((chatGpt?1:0)+(claude?1:0)+(archive?1:0)!=1)throw new InvalidDataException("format");
        if(chatGpt)
        {
            if(map.EnumerateObject().Any(n=>n.Value.ValueKind!=JsonValueKind.Object))
                throw new InvalidDataException("format");
            if(!map.EnumerateObject().Any(n=>n.Value.ValueKind==JsonValueKind.Object &&
                n.Value.TryGetProperty("message",out var m)&&m.ValueKind==JsonValueKind.Object&&
                m.TryGetProperty("author",out var a)&&ExportNormalizer.String(a,"role")!=null&&m.TryGetProperty("content",out _)))
                throw new InvalidDataException("format");
            return "ChatGPT";
        }
        if(claude)
        {
            if(list.EnumerateArray().Any(m=>m.ValueKind!=JsonValueKind.Object))
                throw new InvalidDataException("format");
            if(list.GetArrayLength()==0 && !string.IsNullOrWhiteSpace(ExportNormalizer.String(chat,"uuid")) &&
                ExportNormalizer.String(chat,"name")!=null && ExportNormalizer.Time(chat,"created_at")!=null)return "Claude";
            if(!list.EnumerateArray().Any(m=>ExportNormalizer.String(m,"sender")!=null&&
                (m.TryGetProperty("text",out _)||m.TryGetProperty("content",out _))))throw new InvalidDataException("format");
            return "Claude";
        }
        if(requested!="Archive")throw new InvalidDataException("format");
        return "Archive";
    }
    private void Account(string? id)
    {
        if(string.IsNullOrWhiteSpace(id))return;
        if(id.Length>256 || (Identity!=null&&Identity!=id))throw new InvalidDataException("account");
        Identity=id;
    }
    private static void ValidateJson(JsonElement value)
    {
        if(value.ValueKind==JsonValueKind.String && value.GetString()!.Contains((char)0))
            throw new InvalidDataException("format");
        if(value.ValueKind==JsonValueKind.Array)
            foreach(var item in value.EnumerateArray())ValidateJson(item);
        if(value.ValueKind!=JsonValueKind.Object)return;
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var field in value.EnumerateObject())
        {
            if(field.Name.Contains((char)0)||!seen.Add(field.Name))throw new InvalidDataException("duplicate-key");
            ValidateJson(field.Value);
        }
    }

    // One preflight pass including CRC for unselected files. No logical records
    // are written until even the last conversation has been validated.
    internal async Task Inspect(string? requested,CancellationToken cancel,Func<long,Task>? report=null)
    {
        if(Provider!=null)
        {
            if(requested!=null&&requested!=Provider)throw new InvalidDataException("format");
            await InspectProvider(cancel,report);
            Source=Provider;
            Count=Normalized.Count;
            if(Count==0&&Uncertain.Count==0)throw new InvalidDataException("format");
            return;
        }
        long done=0;
        var profileClaude=false;
        var used=new HashSet<ZipArchiveEntry>();
        var selected=Chats.ToHashSet();
        var profiles=Profiles.ToHashSet();
        foreach(var entry in zip?.Entries.Cast<ZipArchiveEntry?>()??Chats)
        {
            cancel.ThrowIfCancellationRequested();
            await using var stream=Open(entry);
            if(selected.Contains(entry))
            {
                await foreach(var value in ReadChats(stream,cancel))
                {
                    ValidateJson(value);
                    var actual=Identify(value,requested);
                    if((requested!=null && actual!=requested)||(Source!=""&&Source!=actual))throw new InvalidDataException("format");
                    Source=actual;
                    if(actual!="Archive" && (ExportNormalizer.String(value,"id")??ExportNormalizer.String(value,"uuid")??
                        ExportNormalizer.String(value,"conversation_id"))!=null)
                    {
                        var parsed=ExportNormalizer.Chat(actual,"preflight",value);
                        if(parsed.Messages.Count>10000)throw new InvalidDataException("size");
                        if(actual=="ChatGPT")
                            foreach(var reference in parsed.Messages.SelectMany(m=>m.Attachments??[]))
                                if(Find(reference) is {} match)used.Add(match);
                    }
                    if(actual=="Claude")
                    {
                        Account(ExportNormalizer.String(value,"account_uuid"));
                        if(value.TryGetProperty("account",out var account))Account(ExportNormalizer.String(account,"uuid"));
                    }
                    if(actual=="Archive")
                    {
                        var chat=ExportNormalizer.Chat(actual,"",value);
                        if(string.IsNullOrWhiteSpace(chat.Id)||string.IsNullOrWhiteSpace(chat.Account)||chat.Account.Length>256||
                            chat.Source is not ("Kimi" or "Claude" or "ChatGPT" or "DeepSeek" or "Gemini" or "Grok" or "Codex" or "Локальные")||
                            chat.Messages==null||chat.Messages.Any(m=>m.Text==null||string.IsNullOrWhiteSpace(m.Id)||m.Role==null))
                            throw new InvalidDataException("format");
                    }
                    Count++;
                    if(report!=null)await report(done+stream.Count);
                }
            }
            else if(entry!=null && (profiles.Contains(entry)||entry.Name=="conversation_asset_file_names.json"))
            {
                if(entry.Length>16L*1024*1024)throw new InvalidDataException("size");
                using var doc=await JsonDocument.ParseAsync(stream,cancellationToken:cancel);
                var value=doc.RootElement;
                ValidateJson(value);
                if(entry.Name=="conversation_asset_file_names.json")
                {
                    foreach(var field in value.EnumerateObject())
                        if(field.Value.ValueKind==JsonValueKind.String)
                            Aliases.Add(field.Name,Path.GetFileName(field.Value.GetString()!.Replace('\\','/')));
                }
                else
                {
                    var isProject=Regex.IsMatch(entry.FullName,@"(^|/)projects/[^/]+\.json$",RegexOptions.IgnoreCase);
                    var isMemory=entry.Name is "memories.json" or "memory.json" ||
                        Regex.IsMatch(entry.FullName,@"(^|/)memories/[^/]+\.json$",RegexOptions.IgnoreCase);
                    if(Chats.Count==0&&(isProject||isMemory))profileClaude=true;
                    if(isProject&&value.ValueKind==JsonValueKind.Object)
                    {
                        Account(ExportNormalizer.String(value,"account_uuid")??ExportNormalizer.String(value,"user_id"));
                        if(value.TryGetProperty("creator",out var creator))
                            Account(creator.ValueKind==JsonValueKind.String?creator.GetString():
                                creator.ValueKind==JsonValueKind.Object?
                                    ExportNormalizer.String(creator,"uuid")??ExportNormalizer.String(creator,"id"):null);
                    }
                    if(isMemory&&value.ValueKind==JsonValueKind.Object)
                    {
                        Account(ExportNormalizer.String(value,"account_uuid")??ExportNormalizer.String(value,"user_id"));
                        var memory=Regex.Match(entry.FullName,@"(^|/)memories/([^/]+)\.json$",RegexOptions.IgnoreCase);
                        if(memory.Success&&Guid.TryParseExact(memory.Groups[2].Value,"D",out _))
                            Account(memory.Groups[2].Value);
                    }
                    if(entry.Name=="user.json")Account(ExportNormalizer.String(value,"id"));
                    if(entry.Name=="users.json"&&value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()==1)
                        Account(ExportNormalizer.String(value[0],"uuid"));
                    if(entry.Name is "memories.json" or "memory.json")
                    {
                        Account(ExportNormalizer.String(value,"account_uuid")??ExportNormalizer.String(value,"user_id"));
                        if(value.ValueKind==JsonValueKind.Array)
                            foreach(var record in value.EnumerateArray())Account(ExportNormalizer.String(record,"account_uuid"));
                    }
                }
            }
            else
            {
                var buffer=new byte[65536];
                while(await stream.ReadAsync(buffer,cancel)!=0)
                    if(report!=null)await report(done+stream.Count);
            }
            stream.Verify();
            done+=stream.Count;
            if(report!=null)await report(done);
        }
        if(Source==""&&Chats.Count==0&&profileClaude)Source="Claude";
        if(Count==0&&Source=="")throw new InvalidDataException("format");
        if(Source=="ChatGPT" && zip!=null)
        {
            // The library manifest may be the only reference to the exported
            // binary. Accept an exact ID, never match names across conversations.
            if(zip.GetEntry("library_files.json") is {Length:>0 and <=16777216} index)
            {
                await using var data=Open(index);
                using var doc=await JsonDocument.ParseAsync(data,cancellationToken:cancel);
                data.Verify();
                if(doc.RootElement.ValueKind==JsonValueKind.Array)
                    foreach(var item in doc.RootElement.EnumerateArray())
                    {
                        if(Field(item,"file_id") is not {} id || !Regex.IsMatch(id,@"^file[-_][a-zA-Z0-9_-]+$") ||
                            !files.TryGetValue(id+".dat",out var found) || found.Length!=1)continue;
                        var name=Path.GetFileName((Field(item,"file_name")??id).Replace('\\','/'));
                        if(string.IsNullOrWhiteSpace(name)||name.Contains('\0'))name=id;
                        Aliases.TryAdd(id+".dat",name);
                        if(Field(item,"origination_thread_id") is not {} thread || Field(item,"origination_message_id") is not {} message)continue;
                        if(!library.TryGetValue((thread,message),out var entries))library[(thread,message)]=entries=[];
                        entries.Add(new(id,name,Media(name),JsonSerializer.SerializeToElement(new{file_id=id,file_name=name})));
                    }
            }
            foreach(var entry in zip.Entries)
                if(Regex.IsMatch(entry.FullName,@"^file[-_][a-zA-Z0-9_-]+\.dat$")&&!used.Contains(entry))
                    Unlinked.Add(entry);
        }
    }
    internal CheckedStream Open(ZipArchiveEntry? e) => new(e?.Open()??input,e);
    internal static async IAsyncEnumerable<JsonElement> ReadChats(CheckedStream stream,[EnumeratorCancellation]CancellationToken cancel)
    {
        stream.PositionAtStart();
        await foreach(var item in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(stream,Settings.Json,cancellationToken:cancel))
        {
            cancel.ThrowIfCancellationRequested();
            stream.Checkpoint();
            yield return item.ValueKind==JsonValueKind.Object&&item.TryGetProperty("mapping",out _) ? VisibleControls(item) : item;
        }
    }
    // PostgreSQL text and jsonb cannot store U+0000. Only transform display
    // values, never IDs, keys, or the original ZIP. Literal "\u0000" stays literal.
    private static JsonElement VisibleControls(JsonElement item)
    {
        if(System.Runtime.InteropServices.JsonMarshal.GetRawUtf8Value(item).IndexOf("\\u0000"u8)<0)return item;
        using var buffer=new MemoryStream();
        using(var writer=new Utf8JsonWriter(buffer))
        {
            void Write(JsonElement part,string key)
            {
                if(part.ValueKind==JsonValueKind.Object)
                {
                    writer.WriteStartObject();
                    foreach(var field in part.EnumerateObject())
                    {
                        writer.WritePropertyName(field.Name);
                        Write(field.Value,field.Name);
                    }
                    writer.WriteEndObject();
                }
                else if(part.ValueKind==JsonValueKind.Array)
                {
                    writer.WriteStartArray();
                    foreach(var child in part.EnumerateArray())Write(child,key);
                    writer.WriteEndArray();
                }
                else if(part.ValueKind==JsonValueKind.String && key is "title" or "text" or "parts" or "content")
                    writer.WriteStringValue(part.GetString()!.Replace('\0','␀'));
                else part.WriteTo(writer);
            }
            Write(item,"");
        }
        using var doc=JsonDocument.Parse(buffer.ToArray());
        return doc.RootElement.Clone();
    }
    internal ZipArchiveEntry? Find(IncomingAttachment f)
    {
        if(Provider!=null)return Linked.GetValueOrDefault(f);
        foreach(var key in new[]{f.Id,f.Id+".dat",f.Name})
            if(files.TryGetValue(Path.GetFileName(key),out var entries))return entries.Length==1?entries[0]:null;
        var candidates=files.Where(k=>k.Key.StartsWith(f.Id+".",StringComparison.OrdinalIgnoreCase)||
            k.Key.StartsWith(f.Id+"-",StringComparison.OrdinalIgnoreCase)).SelectMany(k=>k.Value).Take(2).ToArray();
        return candidates.Length==1?candidates[0]:null;
    }
    public void Dispose()=>zip?.Dispose();

    internal sealed class CheckedStream(Stream source,ZipArchiveEntry? entry):Stream
    {
        private static readonly uint[] Table=Enumerable.Range(0,256).Select(n=>{
            uint x=(uint)n;
            for(var i=0;i<8;i++)x=(x&1)==0?x>>1:(x>>1)^0xedb88320u;
            return x;
        }).ToArray();
        private uint crc=uint.MaxValue;
        private long checkpoint=-1;
        internal Func<long,Task>? Measured {get;set;}
        public long Count{get;private set;}
        internal void Checkpoint()=>checkpoint=Count;
        internal void PositionAtStart(){if(entry==null)source.Position=0;checkpoint=0;}
        internal void Verify()
        {
            if(entry!=null && (Count!=entry.Length||~crc!=entry.Crc32))throw new InvalidDataException("crc");
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken stop=default)
        {
            var n=await source.ReadAsync(buffer,stop);
            Count+=n;
            if(Measured!=null&&n>0)await Measured(n);
            if(Count>(entry?.Length??MaxFile)||checkpoint>=0&&Count-checkpoint>(64L<<20))throw new InvalidDataException("size");
            if(entry!=null)
                for(var i=0;i<n;i++)crc=Table[(crc^buffer.Span[i])&255]^(crc>>8);
            return n;
        }
        public override int Read(byte[] b,int offset,int count)=>ReadAsync(b.AsMemory(offset,count)).AsTask().GetAwaiter().GetResult();
        protected override void Dispose(bool disposing){if(disposing&&entry!=null)source.Dispose();base.Dispose(disposing);}
        public override bool CanRead=>true;
        public override bool CanSeek=>false;
        public override bool CanWrite=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>Count;set=>throw new NotSupportedException();}
        public override void Flush(){}
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
}
