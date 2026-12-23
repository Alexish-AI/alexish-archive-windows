using System.IO.Compression;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Alexish.Archive;

public sealed class ImportService(ArchiveStore store,Health health,ExportWatch? watch=null)
{
    internal const int Version=4;
    private readonly object gate=new();
    private Guid active;
    private CancellationTokenSource? abort;

    private static bool Forced(JsonElement job)
    {
        if(!job.TryGetProperty("discovery",out var value)||value.ValueKind!=JsonValueKind.String)return false;
        try
        {
            using var ticket=JsonDocument.Parse(value.GetString()!);
            return ticket.RootElement.TryGetProperty("Force",out var force)&&force.ValueKind==JsonValueKind.True;
        }
        catch(JsonException){return false;}
    }

    internal static string ProjectPlaceholder(string source,string id)
    {
        var suffix=id.StartsWith("g-p-",StringComparison.OrdinalIgnoreCase)?id[4..]:id;
        if(suffix.Length>8)suffix=suffix[^8..];
        var name=source+" · Проект без названия"+(suffix.Length>0?" · "+suffix:"");
        return name.Length<=200?name:name[..200];
    }

    internal static string? HandlingNotice(string? handling,string? ticketPath,string? destination,ReadOnlyFolderGuard? guard=null)
    {
        var readOnly=guard??ProtectedDownloads.Current;
        // An unavailable guard reports every path as protected, so the caller
        // records the conservative read-only notice and never plans a move or
        // a write into an unverified folder.
        if(destination is not null&&readOnly.Contains(destination))return "readonly-destination";
        if(handling=="move"&&ticketPath is not null&&readOnly.Contains(ticketPath))return "readonly-source";
        return null;
    }

    private async Task LinkProject(IncomingChat chat,Guid chatId)
    {
        if(string.IsNullOrWhiteSpace(chat.ProjectId)||chat.ProjectId.Length>256||chat.ProjectId.Contains('\0'))return;
        var id=chat.ProjectId.Trim();
        if(id.Length==0)return;
        var name=(chat.ProjectName??"").Trim().Replace("\0","");
        if(name.Length==0)name=ProjectPlaceholder(chat.Source,id);
        var project=Ids.Stable("imported-project",chat.Source,chat.Account,id);
        // A chat only names its project. The chat's own dates (and certainly
        // its messages' dates) are not the project's source dates; the real
        // project metadata arrives from projects/*.json.
        await using var db=await store.Open(ArchiveStore.Human);
        await db.Exec("""
            INSERT INTO archive.projects(id,name,description,created_at,changed_at,archive_added_at)
            VALUES($1,left($2,200),'',now(),now(),now())
            ON CONFLICT DO NOTHING
            """,project,name);
        await db.Exec("""
            INSERT INTO archive.project_links(project_id,chat_id,included)
            SELECT $1,$2,true FROM archive.projects WHERE id=$1 AND archived_at IS NULL
            ON CONFLICT DO NOTHING
            """,project,chatId);
        await db.Commit();
    }

    public async Task Cancel(Guid id)
    {
        await using var db=await store.Open(ArchiveStore.Human);
        if(!await db.Insert("""
            UPDATE archive.import_runs SET cancelled=true,state='cancelled',updated_at=now()
            WHERE id=$1 AND state IN ('queued','running')
            """,id)) throw new InvalidOperationException("Импорт уже завершён.");
        await db.Commit();
        lock(gate)if(active==id)abort?.Cancel();
    }
    public async Task Run(CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                var batchCount=0;var attention=false;var changed=false;
                foreach(var job in await store.Imports(true))
                {
                    if(stop.IsCancellationRequested)return;
                    if(watch?.Paused==true && job.GetProperty("automatic").GetBoolean() &&
                        !await watch.Manual(job.GetProperty("id").GetGuid()))continue;
                    var id=job.GetProperty("id").GetGuid();
                    await Process(id,stop);
                    batchCount++;
                    // Only this job's final row is read. The whole package is
                    // aggregated below into one summary notification.
                    var outcome=await store.ImportOutcome(id);
                    if(outcome is not null)
                    {
                        var summary=Summarize(outcome);
                        attention|=summary.Attention;
                        changed|=summary.Changed;
                    }
                }
                if(batchCount>0&&(attention||changed))watch?.NotifySummary(attention);
                // The queue read and every outcome read just succeeded. This
                // confirms recovery of the queue itself, not of an import job.
                health.Resolve("import:queue");
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
            catch(Exception){health.Set("import:queue","yellow","Очередь импорта временно недоступна. Проверка повторится.");}
            try{await Task.Delay(1500,stop);}catch(OperationCanceledException){return;}
        }
    }

    // One package summary: conflicts and a handling notice are warnings even
    // when the run state is 'done' rather than 'partial'.
    internal static (bool Attention,bool Changed) Summarize(ImportOutcome outcome)
    {
        var attention=outcome.State is "failed" or "partial" || outcome.Conflicts>0 || outcome.Uncertain>0 ||
            !string.IsNullOrEmpty(outcome.Error) || !string.IsNullOrEmpty(outcome.Notice);
        var changed=outcome.Added>0 || outcome.Updated>0 || outcome.Conflicts>0 || !string.IsNullOrEmpty(outcome.Notice);
        return (attention,changed);
    }

    // Only reuse a completed pass of this exact parser, scope and verified ZIP.
    // Missing external files may have arrived in another package since then.
    private async Task Reuse(Guid file,string source,string account,ImportProgress progress)
    {
        await using var db=await store.Open(ArchiveStore.Human);
        var prior=await db.Rows("""
            SELECT progress FROM archive.import_runs WHERE source_file=$1 AND source=$2 AND account=$3
            AND format_version=$4 AND NOT cancelled AND error IS NULL AND progress->>'Phase'='complete'
            AND (state='done' OR (state='partial' AND progress->>'Uncertain'='0' AND progress ? 'MissingRefs'))
            ORDER BY updated_at DESC LIMIT 1
            """,file,source,account,Version);
        if(prior.Length==0)return;
        var p=prior[0].Deserialize<ImportProgress>()!;
        if(p.FilesMissing>0)
        {
            if(p.MissingRefs==null||p.MissingRefs.Length!=p.FilesMissing)return;
            var refs=await db.Rows("""
                SELECT jsonb_build_array(r.id,EXISTS(SELECT FROM archive.attachments a
                    WHERE a.message_id=r.message_id AND a.external_id=r.external_id))
                FROM archive.attachment_refs r WHERE r.id=ANY($1)
                """,p.MissingRefs);
            if(refs.Length!=p.MissingRefs.Distinct().Count())return;
            var absent=refs.Where(r=>!r[1].GetBoolean()).Select(r=>r[0].GetGuid()).ToHashSet();
            progress.MissingRefs=p.MissingRefs.Where(absent.Contains).ToArray();
            progress.FilesMissing=progress.MissingRefs.Length;
        }
        progress.Chats=p.Chats;progress.Profiles=p.Profiles;
        progress.Skipped=p.Added+p.Updated+p.Skipped+p.Conflicts;
        progress.TotalChats=p.TotalChats;progress.Unlinked=p.Unlinked;progress.Extracted=p.Extracted;
        progress.Repeated=true;
    }

    internal async Task<ImportProgress?> Process(Guid id,CancellationToken stop)
    {
        await store.MaintenanceGate.WaitAsync(stop);
        try{await store.ImportGate.WaitAsync(stop);}catch{store.MaintenanceGate.Release();throw;}
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(stop);
        lock(gate){active=id;abort=cancel;}
        var token=cancel.Token;
        var progress=new ImportProgress();
        var issue="import:"+id;
        try
        {
            JsonElement job;
            await using(var db=await store.Open(ArchiveStore.Human))
            {
                var rows=await db.Rows("""
                    UPDATE archive.import_runs SET state='running',updated_at=now()
                    WHERE id=$1 AND state IN ('queued','running') AND NOT cancelled
                    RETURNING to_jsonb(import_runs)
                    """,id);
                if(rows.Length==0)return null;
                job=rows[0];await db.Commit();
            }
            var source=job.GetProperty("source").GetString()!;
            var account=job.GetProperty("account").GetString()!;
            var fileId=job.GetProperty("source_file").GetGuid();
            issue="import:"+fileId;
            var file=await store.SourceFile(fileId)??throw new FileNotFoundException();
            var path=Path.Combine(store.BlobDirectory,file.Sha256);
            await using var input=File.OpenRead(path);
            var clock=Stopwatch.StartNew();
            long previous=-1000;
            async Task Report(long bytes,bool force=false)
            {
                token.ThrowIfCancellationRequested();
                if(!force&&clock.ElapsedMilliseconds-previous<350)return;
                progress.Measure(bytes,clock);
                await store.ImportProgress(id,"running",progress);
                previous=clock.ElapsedMilliseconds;
            }
            if(input.Length!=file.Size)throw new InvalidDataException("integrity");
            progress.Phase="checksum";
            progress.InputBytes=input.Length;
            await Report(0,true);
            using(var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var chunk=new byte[1024*1024];
                int n;
                while((n=await input.ReadAsync(chunk,token))>0)
                {
                    sha.AppendData(chunk,0,n);
                    await Report(input.Position);
                }
                if(Convert.ToHexStringLower(sha.GetHashAndReset())!=file.Sha256)throw new InvalidDataException("integrity");
            }
            input.Position=0;
            using var package=new ExportPackage(input,source);
            clock.Restart();
            progress.InputBytes=package.Bytes;
            progress.Phase="checking";
            await Report(0,true);

            // A manual retry or one-time folder check is explicit intent and
            // must re-read the source instead of reusing a prior completion.
            if(!Forced(job))await Reuse(fileId,source,account,progress);
            if(!progress.Repeated)
            {
                await package.Inspect(source,token,n=>Report(n));
                progress.TotalChats=package.Count;
                var merge=new ImportMerge(id,progress,token,()=>Report(Math.Max(progress.ProcessedBytes,progress.CompletedInput)));
                if(!await store.BindImportAccount(source,account,package.Identity))
                {
                    await using var db=await store.Open(ArchiveStore.Human);
                    await merge.Uncertain(db,Ids.Hash(JsonSerializer.Serialize(new[]{source,account,package.Identity,"account"})),source+" · ID");
                    await db.Commit();
                    progress.Phase="complete";
                    await store.ImportProgress(id,"partial",progress,"account");
                    health.Set(issue,"yellow","Проверь прежнюю привязку аккаунта перед импортом.");
                    return progress;
                }
                progress.Phase="records";
                progress.InputBytes=package.Provider==null
                    ? package.Chats.Sum(e=>e?.Length??input.Length)+package.Profiles.Sum(e=>e.Length)+package.Unlinked.Sum(e=>e.Length)
                    : package.PayloadBytes;
                clock.Restart();await Report(0,true);
                foreach(var key in package.Uncertain)
                {
                    await using var db=await store.Open(ArchiveStore.Human);
                    await merge.Uncertain(db,Ids.Hash(JsonSerializer.Serialize(new[]{source,account,key})),source+" · ID");
                    await db.Commit();
                }
                async Task Payload(long n)
                {
                    progress.CompletedInput+=n;
                    await Report(progress.CompletedInput);
                }
                foreach(var (record,at) in package.Normalized)
                {
                    token.ThrowIfCancellationRequested();
                    await SaveChat(package,record with{Account=account},at,merge,progress,token,Payload);
                }
                foreach(var extra in package.Unlinked)
                {
                    await using var stream=package.Open(extra);
                    stream.Measured=Payload;
                    var name=source=="Grok"?extra.FullName.Split('/')[^2]:package.Aliases.GetValueOrDefault(extra.Name,extra.Name);
                    var prefix=new byte[16];
                    var length=await stream.ReadAsync(prefix,token);
                    await using var rest=new PrefixStream(prefix.AsMemory(0,length),stream);
                    await store.PutSourceFile(source,account,name,Mime(prefix.AsSpan(0,length),ExportPackage.Media(name)),rest,token);
                    stream.Verify();
                    progress.Unlinked++;
                }
                foreach(var entry in package.Chats)
                {
                    await using var stream=package.Open(entry);
                    await foreach(var value in ExportPackage.ReadChats(stream,token))
                    {
                        await ImportChat(package,account,value,merge,progress,token);
                        await Report(progress.CompletedInput+stream.Count);
                    }
                    stream.Verify();
                    progress.CompletedInput+=stream.Count;
                }
                foreach(var project in package.ExportProjects)
                    await ImportProfile(source,account,"projects/export.json",project,merge,progress);
                foreach(var entry in package.Profiles)
                {
                    token.ThrowIfCancellationRequested();
                    await using var stream=package.Open(entry);
                    using var doc=await JsonDocument.ParseAsync(stream,cancellationToken:token);
                    stream.Verify();
                    var fileName=entry.FullName.Split('/').Reverse().Take(2).Reverse().ToArray();
                    var key=fileName.Length==2&&fileName[0] is "projects" or "memories"?string.Join('/',fileName):entry.Name;
                    await ImportProfile(source,account,key,doc.RootElement,merge,progress);
                    progress.CompletedInput+=stream.Count;
                    await Report(progress.CompletedInput);
                }
            }
            // Absent originals are a coverage limitation, not a failed chat.
            // Keep the conservative handling gate for copies and moves.
            var handling=job.GetProperty("handling").GetString();
            var ticket=handling=="leave"?null:WatchTicket.Parse(job.GetProperty("discovery").GetString()!);
            var notice=HandlingNotice(handling,ticket?.Path,ticket?.Destination);
            if(notice is not null)progress.Notice=notice;
            var partial=progress.Uncertain>0 || progress.FilesMissing>0 && handling!="leave";
            progress.Phase="saving";
            await Report(progress.InputBytes,true);
            token.ThrowIfCancellationRequested();
            // The archival commit precedes optional file handling. A separate
            // handling state prevents a cancellation from racing a move.
            if(!partial && handling=="move")
            {
                await using var verify=await store.Open(ArchiveStore.Human);
                partial=await verify.Scalar<bool>("""
                    SELECT EXISTS(SELECT FROM archive.import_conflicts c JOIN archive.import_runs r ON r.id=c.run_id
                        WHERE r.source_file=$1 AND c.resolution IS NULL)
                    """,fileId);
            }
            if(!partial && handling!="leave" && watch!=null)
            {
                await using(var db=await store.Open(ArchiveStore.Human))
                {
                    if(!await db.Insert("UPDATE archive.import_runs SET state='handling' WHERE id=$1 AND state='running' AND NOT cancelled",id))
                        throw new OperationCanceledException();
                    await db.Commit();
                }
                var handled=await watch.Finish(job,file,package.IsZip,token);
                progress.Action=handled.Action;
                progress.Notice=handled.Notice??progress.Notice;
            }
            if(!progress.Repeated && progress.FilesMissing>0 && progress.Missing.Count==progress.FilesMissing && progress.Uncertain==0)
                progress.MissingRefs=progress.Missing.ToArray();
            progress.Phase="complete";
            await store.ImportProgress(id,partial?"partial":"done",progress);
            if(partial)
            {
                health.Resolve("import:"+id);
                health.Set(issue,"yellow","Импорт требует проверки. Открой исходные выгрузки.");
            }
            else
            {
                // The committed final state of this exact import is the proof.
                // Resolve only its own keys, never an unrelated request error.
                health.Resolve(issue);
                if(issue!="import:"+id)health.Resolve("import:"+id);
            }
            return progress;
        }
        catch(OperationCanceledException)when(stop.IsCancellationRequested){throw;}
        catch(OperationCanceledException){await store.ImportProgress(id,"cancelled",progress);return null;}
        catch(Exception ex)
        {
            var code=ex switch {
                InvalidDataException e when e.Message is "unsafe" or "size" or "format" or "account" or "integrity" or "crc"=>e.Message,
                JsonException or InvalidDataException or FormatException or ArgumentException or KeyNotFoundException or OverflowException=>"format",
                Npgsql.NpgsqlException=>"database",
                IOException or UnauthorizedAccessException=>"storage",
                _=>"failed"
            };
            await store.ImportProgress(id,"failed",progress,code);
            health.Set(issue,"yellow","Импорт не завершён. Оригинал сохранён.");
            return null;
        }
        finally
        {
            lock(gate){active=Guid.Empty;abort=null;}
            store.ImportGate.Release();store.MaintenanceGate.Release();
        }
    }

    private async Task ImportChat(ExportPackage package,string account,JsonElement value,ImportMerge merge,ImportProgress progress,CancellationToken stop)
    {
        var source=package.Source;
        var id=ExportNormalizer.String(value,"conversation_id")??ExportNormalizer.String(value,"uuid")??ExportNormalizer.String(value,"id");
        async Task Ambiguous(string label)
        {
            await using var db=await store.Open(ArchiveStore.Human);
            await merge.Uncertain(db,Ids.Hash(JsonSerializer.Serialize(new[]{source,account,ImportIdentity.Canonical(value),label})),label);
            await db.Commit();
        }
        if(string.IsNullOrWhiteSpace(id))
        {
            await Ambiguous(ExportNormalizer.String(value,"title")??ExportNormalizer.String(value,"name")??"ID");
            return;
        }
        var chat=ExportNormalizer.Chat(source,account,value);
        var stamp=ImportIdentity.Updated(value)??ExportNormalizer.Time(value,"create_time")??ExportNormalizer.Time(value,"created_at");
        await SaveChat(package,chat,stamp,merge,progress,stop,null);
    }

    // Older opaque IDs depended on JSON formatting. The complete semantic
    // descriptor is evidence only within one message, never across messages.
    private async Task MatchOpaqueReferences(IncomingChat chat,ImportMerge merge)
    {
        if(!chat.Messages.Any(m=>m.Attachments?.Any(a=>a.Id.StartsWith("opaque:",StringComparison.Ordinal))==true))return;
        var cid=Ids.Stable("chat",chat.Source,chat.Account,chat.Id);
        await using var db=await store.Open(ArchiveStore.Human);
        var known=await db.Rows("""
            SELECT jsonb_build_array(m.external_id,r.external_id,r.raw)
            FROM archive.messages m JOIN archive.attachment_refs r ON r.message_id=m.id
            WHERE m.chat_id=$1 AND r.external_id LIKE 'opaque:%'
            """,cid);
        var byDescriptor=known.ToLookup(row=>(row[0].GetString(),Ids.Hash(ImportIdentity.Canonical(row[2]))),
            row=>row[1].GetString()!);
        foreach(var m in chat.Messages)
        {
            if(m.Attachments is not {} files)continue;
            for(int i=files.Count-1;i>=0;i--)
            {
                var file=files[i];
                if(!file.Id.StartsWith("opaque:",StringComparison.Ordinal)||file.Raw is not {} raw)continue;
                var keys=byDescriptor[(m.Id,Ids.Hash(ImportIdentity.Canonical(raw)))].ToArray();
                if(keys.Length==1)files[i]=file with{Id=keys[0]};
                if(keys.Length>1)
                {
                    await merge.Uncertain(db,Ids.Stable("ambiguous-file",cid.ToString(),m.Id,file.Id).ToString(),chat.Source+" · ID");
                    files.RemoveAt(i);
                }
            }
        }
        await db.Commit();
    }

    private async Task SaveChat(ExportPackage package,IncomingChat chat,DateTimeOffset? stamp,ImportMerge merge,
        ImportProgress progress,CancellationToken stop,Func<long,Task>? payload)
    {
        if(chat.Messages.Count>10000)throw new InvalidDataException("size");
        var bad=chat.Messages.GroupBy(m=>m.Id).Where(g=>string.IsNullOrWhiteSpace(g.Key)||g.Count()>1).Select(g=>g.Key).ToHashSet();
        if(bad.Count!=0)
        {
            await using var db=await store.Open(ArchiveStore.Human);
            await merge.Uncertain(db,Ids.Hash(JsonSerializer.Serialize(new[]{chat.Source,chat.Account,chat.Id,"messages"})),chat.Title);
            await db.Commit();
            chat.Messages.RemoveAll(m=>bad.Contains(m.Id));
        }
        package.IncludeLibrary(chat);
        if(package.Source is "ChatGPT" or "Claude")await MatchOpaqueReferences(chat,merge);
        foreach(var m in chat.Messages)
            if(m.Attachments is {} refs)
                for(var i=0;i<refs.Count;i++)
                    if(package.Aliases.TryGetValue(refs[i].Id+".dat",out var name))refs[i]=refs[i] with{Name=name};
        var cid=await store.IngestCore(ArchiveStore.Human,Ids.Stable("collection",chat.Source),chat,true,merge,stamp);
        await LinkProject(chat,cid);
        progress.Chats++;
        foreach(var message in chat.Messages)
        {
            var mid=Ids.Stable("message",cid.ToString(),message.Id);
            foreach(var attachment in message.Attachments??[])
            {
                stop.ThrowIfCancellationRequested();
                // Attachment dates come only from the attachment's own metadata.
                // The related message date is stored separately by PutFile.
                var rawDates=attachment.Raw is {} descriptor&&descriptor.ValueKind==JsonValueKind.Object
                    ?ExportNormalizer.Dates(descriptor)
                    :(Created:(DateTimeOffset?)null,Updated:(DateTimeOffset?)null,Exported:(DateTimeOffset?)null);
                var ownCreated=(attachment.CreatedAt??rawDates.Created)?.ToUniversalTime();
                var ownUpdated=(attachment.UpdatedAt??rawDates.Updated)?.ToUniversalTime();
                var ownExported=(attachment.ExportedAt??rawDates.Exported??chat.ExportedAt)?.ToUniversalTime();
                var relatedMessage=message.Time?.ToUniversalTime();
                if(attachment.Raw is {} raw&&ExportNormalizer.InlineAsset(raw) is {} inline)
                {
                    await store.PutFile(ArchiveStore.Human,mid,attachment.Id,attachment.Name,inline.Mime,new MemoryStream(inline.Bytes),stop,ownCreated,ownUpdated,ownExported,relatedMessage);
                    progress.FilesSaved++;continue;
                }
                var match=package.Find(attachment);
                if(match==null)
                {
                    if(chat.Source=="Claude" && attachment.Raw is {} rawDescriptor &&
                        ExportNormalizer.String(rawDescriptor,"extracted_content") is {Length:>0} extracted)
                    {
                        // An extracted transcript is not the original file. Never satisfy
                        // the missing-original check or a move request with this copy.
                        await store.PutFile(ArchiveStore.Human,mid,"extracted:"+attachment.Id,
                            attachment.Name+" (извлечённый текст).txt","text/plain",
                            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(extracted)),stop,ownCreated,ownUpdated,ownExported,relatedMessage);
                        progress.Extracted++;
                    }
                    await using var db=await store.Open(ArchiveStore.Human);
                    if(!await db.Scalar<bool>("SELECT EXISTS(SELECT FROM archive.attachments WHERE message_id=$1 AND external_id=$2)",mid,attachment.Id))
                    {
                        progress.FilesMissing++;
                        if(progress.FilesMissing<=32768)
                            progress.Missing.Add(Ids.Stable("attachment-ref",mid.ToString(),attachment.Id));
                    }
                    continue;
                }
                await using var stream=package.Open(match);
                stream.Measured=payload;
                var prefix=new byte[16];var length=await stream.ReadAsync(prefix,stop);
                await using var remainder=new PrefixStream(prefix.AsMemory(0,length),stream);
                await store.PutFile(ArchiveStore.Human,mid,attachment.Id,attachment.Name,Mime(prefix.AsSpan(0,length),attachment.Mime),remainder,stop,ownCreated,ownUpdated,ownExported,relatedMessage);
                stream.Verify();
                progress.FilesSaved++;
            }
        }
    }
    private async Task ImportProfile(string source,string account,string file,JsonElement value,ImportMerge merge,ImportProgress progress)
    {
        var collection=Ids.Stable("collection",source);
        async Task Add(string id,string kind,string text,JsonElement raw,bool derived=false,DateTimeOffset? sourceTime=null)
        {
            var own=raw.ValueKind==JsonValueKind.Object
                ?ExportNormalizer.Dates(raw)
                :(Created:(DateTimeOffset?)null,Updated:(DateTimeOffset?)null,Exported:(DateTimeOffset?)null);
            await store.IngestProfileCore(ArchiveStore.Human,collection,new(source,account,id,kind,text,raw.Clone(),DerivedFromChats:derived,SourceTime:sourceTime,
                CreatedAt:own.Created,UpdatedAt:own.Updated,ExportedAt:own.Exported),merge);
            progress.Profiles++;
        }
        async Task Items(JsonElement list,string prefix,string kind)
        {
            var groups=list.EnumerateArray().GroupBy(item=>ExportNormalizer.String(item,"uuid")??ExportNormalizer.String(item,"id"));
            foreach(var group in groups)
            {
                if(string.IsNullOrWhiteSpace(group.Key)||group.Count()>1)
                {
                    await using var db=await store.Open(ArchiveStore.Human);
                    foreach(var item in group)
                    {
                        var key=Ids.Stable(source,account,prefix,ImportIdentity.Canonical(item));
                        await merge.Uncertain(db,key.ToString(),ExportNormalizer.ProfileText(item));
                    }
                    await db.Commit();continue;
                }
                var entry=group.Single();
                DateTimeOffset? sourceTime=kind is "memory" or "project-document"
                    ?ExportNormalizer.Time(entry,"updated_at")??ExportNormalizer.Time(entry,"created_at"):null;
                await Add(prefix+":"+group.Key,kind,ExportNormalizer.ProfileText(entry),entry,kind=="memory",sourceTime);
            }
        }
        if(file.StartsWith("memories",StringComparison.OrdinalIgnoreCase)||file=="memory.json")
        {
            var memoryDoc=value;
            if(source=="Claude"&&value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()==1&&
                value[0].ValueKind==JsonValueKind.Object)memoryDoc=value[0];
            JsonElement memories=default,summaryRaw=default,projectMemories=default;
            if(memoryDoc.ValueKind==JsonValueKind.Object)
            {
                if(memoryDoc.TryGetProperty("memory_files",out var memoryFiles)&&memoryFiles.ValueKind==JsonValueKind.Array)
                    memories=memoryFiles;
                if(memoryDoc.TryGetProperty("conversations_memory",out var summary)&&summary.ValueKind==JsonValueKind.String)
                    summaryRaw=summary;
                if(memoryDoc.TryGetProperty("project_memories",out var projects)&&projects.ValueKind==JsonValueKind.Object)
                    projectMemories=projects;
            }
            if(source=="Claude"&&memoryDoc.ValueKind==JsonValueKind.Object&&
                (memories.ValueKind==JsonValueKind.Array||summaryRaw.ValueKind==JsonValueKind.String||projectMemories.ValueKind==JsonValueKind.Object)&&
                ExportNormalizer.String(memoryDoc,"account_uuid") is {} owner)
            {
                // Both the per-owner array layout and the newer object layout
                // carry the same source paths. Match existing records by owner
                // and path so a format change does not create duplicates.
                var legacy="memories/"+owner+".json:";
                var oldArray="memories.json:"+Ids.Hash(owner)+":";
                var prefix=file+":"+Ids.Hash(owner);
                await using var probe=await store.Open(ArchiveStore.Human);
                var records=await probe.Rows("""
                    SELECT jsonb_build_array(external_id,raw->>'path')
                    FROM archive.profile_records WHERE source=$1 AND account=$2 AND kind='memory'
                    AND (starts_with(external_id,$3) OR starts_with(external_id,$4) OR starts_with(external_id,$5))
                    """,source,account,legacy,prefix+":",oldArray);
                DateTimeOffset? fileTime=null;
                if(memories.ValueKind==JsonValueKind.Array)
                    foreach(var item in memories.EnumerateArray())
                    {
                        var at=ExportNormalizer.Time(item,"updated_at")??ExportNormalizer.Time(item,"created_at");
                        if(at is { } valueTime && (fileTime is null||valueTime>fileTime.Value))fileTime=valueTime;
                    }
                async Task Memory(string key,string? path,string text,JsonElement raw,DateTimeOffset? sourceTime=null)
                {
                    var existing=records.Where(row=>{
                        var id=row[0].GetString()!;
                        if(id==key)return true;
                        return path==null?id==legacy+"conversations_memory"||id==oldArray+"summary":
                            row[1].GetString()==path;
                    }).ToArray();
                    if(existing.Length>1)
                    {
                        await using var db=await store.Open(ArchiveStore.Human);
                        await merge.Uncertain(db,Ids.Stable(source,account,key).ToString(),"Claude · memory");
                        await db.Commit();return;
                    }
                    await Add(existing.Length==1?existing[0][0].GetString()!:key,"memory",text,raw,true,sourceTime);
                }
                if(summaryRaw.ValueKind==JsonValueKind.String)
                    await Memory(prefix+":summary",null,summaryRaw.GetString()!,summaryRaw,fileTime);
                // Earlier Claude exports carry just the owner's summary.
                if(memories.ValueKind==JsonValueKind.Array)
                {
                    foreach(var group in memories.EnumerateArray().GroupBy(m=>ExportNormalizer.String(m,"path")))
                    {
                        var key=prefix+":"+Ids.Hash(group.Key??"");
                        if(string.IsNullOrWhiteSpace(group.Key)||group.Count()!=1)
                        {
                            await using var db=await store.Open(ArchiveStore.Human);
                            await merge.Uncertain(db,Ids.Hash(source+account+key),"Claude · memory");
                            await db.Commit();continue;
                        }
                        var item=group.Single();
                        var sourceTime=ExportNormalizer.Time(item,"updated_at")??ExportNormalizer.Time(item,"created_at")??fileTime;
                        await Memory(key,group.Key,ExportNormalizer.ProfileText(item),item,sourceTime);
                    }
                }
                if(projectMemories.ValueKind==JsonValueKind.Object)
                    foreach(var field in projectMemories.EnumerateObject())
                    {
                        var id=prefix+":project_memories:"+field.Name;
                        await Add(id,"memory",ExportNormalizer.ProfileText(field.Value),field.Value,true,fileTime);
                        var project=Ids.Stable("imported-project",source,account,field.Name);
                        await using var db=await store.Open(ArchiveStore.Human);
                        await db.Exec("""
                            INSERT INTO archive.project_links(project_id,memory_id,included)
                            SELECT $1,id,true FROM archive.profile_records
                            WHERE source=$2 AND account=$3 AND external_id=$4
                              AND EXISTS(SELECT FROM archive.projects WHERE id=$1 AND archived_at IS NULL)
                            ON CONFLICT DO NOTHING
                            """,project,source,account,id);
                        await db.Commit();
                    }
                return;
            }
            else if(value.ValueKind==JsonValueKind.Array)await Items(value,file,"memory");
            else if(value.ValueKind==JsonValueKind.Object)
            {
                foreach(var field in value.EnumerateObject())
                {
                    if(field.Name is "account_uuid" or "user_id")continue;
                    var prefix=file+":"+field.Name;
                    if(field.Value.ValueKind==JsonValueKind.String)await Add(prefix,"memory",field.Value.GetString()!,field.Value,true);
                    else if(field.Value.ValueKind==JsonValueKind.Object)
                    {
                        foreach(var item in field.Value.EnumerateObject())
                            await Add(prefix+":"+item.Name,"memory",ExportNormalizer.ProfileText(item.Value),item.Value,true);
                    }
                    else if(field.Value.ValueKind==JsonValueKind.Array)await Items(field.Value,prefix,"memory");
                }
            }
            else await Add(file,"memory",ExportNormalizer.ProfileText(value),value,true);
        }
        else if(file.StartsWith("projects/",StringComparison.OrdinalIgnoreCase))
        {
            var id=ExportNormalizer.String(value,"uuid")??Path.GetFileNameWithoutExtension(file);
            var projectTime=ExportNormalizer.Time(value,"updated_at")??ExportNormalizer.Time(value,"created_at");
            await Add("project:"+id,"project-instructions",ExportNormalizer.String(value,"prompt_template")??"",value,false,projectTime);
            if(value.TryGetProperty("docs",out var docs)&&docs.ValueKind==JsonValueKind.Array)
                await Items(docs,"project:"+id+":doc","project-document");
            if(ExportNormalizer.String(value,"name")?.Trim() is {Length:>0} name)
            {
                // A provider project is distinct from a local namesake. Never
                // override a local rename, exclusion, or archive operation.
                var project=Ids.Stable("imported-project",source,account,id);
                var projectDates=ExportNormalizer.Dates(value);
                // Provider project dates go to the source columns only. Archive
                // created_at/changed_at stay the archive's own timestamps.
                await using var db=await store.Open(ArchiveStore.Human);
                await db.Exec("""
                    INSERT INTO archive.projects(id,name,description,created_at,changed_at,archive_added_at,source_created_at,source_updated_at,exported_at)
                    VALUES ($1,left($2,200),left($3,12000),now(),now(),now(),$4,$5,$6) ON CONFLICT DO NOTHING
                    """,project,name,ExportNormalizer.String(value,"description")??"",projectDates.Created?.ToUniversalTime(),projectDates.Updated?.ToUniversalTime(),projectDates.Exported?.ToUniversalTime());
                await db.Exec("""
                    UPDATE archive.projects SET name=left($2,200),description=left($3,12000)
                    WHERE id=$1 AND version=1 AND name=$4
                    """,project,name,ExportNormalizer.String(value,"description")??"",
                    ProjectPlaceholder(source,id));
                await db.Exec("""
                    UPDATE archive.projects SET source_created_at=coalesce(source_created_at,$2::timestamptz),
                        source_updated_at=greatest(source_updated_at,$3::timestamptz),
                        exported_at=coalesce(exported_at,$4::timestamptz)
                    WHERE id=$1
                    """,project,projectDates.Created?.ToUniversalTime(),projectDates.Updated?.ToUniversalTime(),projectDates.Exported?.ToUniversalTime());
                await db.Exec("""
                    INSERT INTO archive.project_links(project_id,memory_id,included)
                    SELECT $1,id,true FROM archive.profile_records
                    WHERE source=$2 AND account=$3 AND (external_id=$4 OR starts_with(external_id,$4||':doc:')
                        OR external_id LIKE '%:project_memories:'||$5)
                      AND EXISTS(SELECT FROM archive.projects WHERE id=$1 AND archived_at IS NULL)
                    ON CONFLICT DO NOTHING
                    """,project,source,account,"project:"+id,id);
                await db.Commit();
            }
        }
        else
        {
            await Add(file,"profile-settings",ExportNormalizer.ProfileText(value),value);
            foreach(var instruction in ExportNormalizer.Instructions(value))
            {
                if(instruction.Stable)await Add(file+":"+instruction.Path,"instructions",instruction.Text,instruction.Raw);
                else
                {
                    await using var db=await store.Open(ArchiveStore.Human);
                    var key=Ids.Stable(source,account,file,instruction.Path);
                    await merge.Uncertain(db,key.ToString(),instruction.Text);
                    await db.Commit();
                }
            }
        }
    }
    private static string Mime(ReadOnlySpan<byte> b,string fallback)
    {
        if(b.Length>=8&&b[0]==137&&b[1]==80&&b[2]==78&&b[3]==71)return "image/png";
        if(b.Length>=3&&b[0]==255&&b[1]==216&&b[2]==255)return "image/jpeg";
        if(b.Length>=6&&b[..3].SequenceEqual("GIF"u8))return "image/gif";
        if(b.Length>=12&&b[..4].SequenceEqual("RIFF"u8)&&b.Slice(8,4).SequenceEqual("WEBP"u8))return "image/webp";
        if(b.Length>=12&&b[..4].SequenceEqual("RIFF"u8)&&b.Slice(8,4).SequenceEqual("WAVE"u8))return "audio/wav";
        if(b.Length>=4&&b[..4].SequenceEqual("OggS"u8))return "audio/ogg";
        if(b.Length>=3&&b[..3].SequenceEqual("ID3"u8))return "audio/mpeg";
        if(b.Length>=12&&b.Slice(4,4).SequenceEqual("ftyp"u8))return b.Slice(8,4).SequenceEqual("M4A "u8)?"audio/mp4":"video/mp4";
        if(b.Length>=4&&b[..4].SequenceEqual("%PDF"u8))return "application/pdf";
        return fallback;
    }
    public sealed class ImportProgress
    {
        public string Phase{get;set;}="queued";
        public string Action{get;set;}="leave";
        public string? Notice{get;set;}
        public int Added{get;set;}
        public int Updated{get;set;}
        public int Skipped{get;set;}
        public int Conflicts{get;set;}
        public int Uncertain{get;set;}
        public int TotalChats{get;set;}
        public bool Repeated{get;set;}
        public int Chats{get;set;}
        public int Profiles{get;set;}
        public int FilesSaved{get;set;}
        public int Unlinked{get;set;}
        public int Extracted{get;set;}
        public int FilesMissing{get;set;}
        internal List<Guid> Missing {get;}=[];
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Guid[]? MissingRefs{get;set;}
        public long InputBytes{get;set;}
        public long ProcessedBytes{get;set;}
        public double? BytesPerSecond{get;private set;}
        public double? SecondsRemaining{get;private set;}
        internal long CompletedInput{get;set;}
        internal void Measure(long bytes,Stopwatch clock)
        {
            ProcessedBytes=Math.Min(bytes,InputBytes);
            var elapsed=clock.Elapsed.TotalSeconds;
            BytesPerSecond=elapsed>0.25 && ProcessedBytes>0 ? ProcessedBytes/elapsed : null;
            SecondsRemaining=BytesPerSecond is >0 && ProcessedBytes<InputBytes ? (InputBytes-ProcessedBytes)/BytesPerSecond : null;
        }
    }
    private sealed class PrefixStream(ReadOnlyMemory<byte> prefix,Stream source):Stream
    {
        private int position;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken stop=default){if(position<prefix.Length){var n=Math.Min(buffer.Length,prefix.Length-position);prefix.Slice(position,n).CopyTo(buffer);position+=n;return n;}return await source.ReadAsync(buffer,stop);}
        public override int Read(byte[] buffer,int offset,int count)=>ReadAsync(buffer.AsMemory(offset,count)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}public override void Flush(){}public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();public override void SetLength(long l)=>throw new NotSupportedException();public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();
    }
}
