using System.Security.Cryptography;
using System.Text.Json;

namespace Alexish.Archive;

public sealed partial class ArchiveStore
{
    public async Task<JsonElement> WorkspaceStorage()
    {
        await using var session = await Open(Human);
        var stats = (await session.Rows("""
            SELECT jsonb_build_object(
                'database',pg_database_size(current_database()),
                'attachments',(SELECT coalesce(sum(size),0) FROM (SELECT max(size) AS size FROM archive.attachments GROUP BY sha256) f),
                'exports',(SELECT coalesce(sum(size),0) FROM (SELECT max(size) AS size FROM archive.source_files GROUP BY sha256) f),
                'shared',(SELECT count(*) FROM (SELECT sha256 FROM archive.attachments GROUP BY sha256 HAVING count(*)>1) f),
                'missingReferences',(SELECT count(*) FROM archive.attachment_refs r WHERE NOT EXISTS(
                    SELECT 1 FROM archive.attachments a WHERE a.message_id=r.message_id AND a.external_id=r.external_id
                ))
            )
            """))[0];
        long? free = null;
        try { free = new DriveInfo(Path.GetPathRoot(RootDirectory)!).AvailableFreeSpace; }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        return JsonSerializer.SerializeToElement(new { root=RootDirectory, free, stats });
    }

    public async Task<JsonElement> WorkspaceVerifyFiles(CancellationToken cancel,Action<long,long>? progress=null)
    {
        await using var session = await Open(Human);
        var files = await session.RowsCancelable("""
            SELECT jsonb_build_object('hash',sha256,'size',min(size),'inconsistent',min(size)<>max(size))
            FROM (SELECT sha256,size FROM archive.attachments UNION ALL SELECT sha256,size FROM archive.source_files) f
            GROUP BY sha256
            """, cancel);
        int missing = 0, damaged = 0;
        long processed=0;
        var total=files.Sum(file=>Math.Max(1L,file.GetProperty("size").GetInt64()));
        progress?.Invoke(0,total);
        foreach (var file in files)
        {
            cancel.ThrowIfCancellationRequested();
            var hash = file.GetProperty("hash").GetString()!;
            var path = Path.Combine(BlobDirectory,hash);
            long read=0;
            try
            {
                await using var stream = File.OpenRead(path);
                if (file.GetProperty("inconsistent").GetBoolean() || stream.Length != file.GetProperty("size").GetInt64())
                    damaged++;
                else
                {
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[128 * 1024];
                    int n;
                    while ((n = await stream.ReadAsync(buffer, cancel)) > 0)
                    {
                        sha.AppendData(buffer, 0, n);
                        read += n;
                        // Report bytes actually read. A missing file contributes
                        // nothing, and a failed read only contributes its prefix.
                        progress?.Invoke(processed + read, total);
                    }
                    if (Convert.ToHexStringLower(sha.GetHashAndReset()) != hash)
                        damaged++;
                }
            }
            catch(FileNotFoundException) { missing++; }
            catch(DirectoryNotFoundException) { missing++; }
            catch(IOException) { damaged++; }
            catch(UnauthorizedAccessException) { damaged++; }
            processed+=read;
            progress?.Invoke(processed,total);
        }
        return JsonSerializer.SerializeToElement(new { total=files.Length, missing, damaged });
    }
    public Task<Guid> PutSourceFile(string source,string account,string name,string mime,Stream input,CancellationToken token=default)
        => StoreSource(source,account,name,mime,input,token,null,null,"leave");

    internal async Task<(Guid File,Guid Job)> StageImport(string source,string account,string name,string mime,
        Stream input,CancellationToken token,string? discovery=null,string handling="leave")
    {
        if(source is not ("ChatGPT" or "Claude" or "DeepSeek" or "Gemini" or "Grok" or "Archive")||string.IsNullOrWhiteSpace(account)||account.Length>256)
            throw new ArgumentException("Проверь источник и аккаунт.");
        var job=Guid.NewGuid();
        // Browser uploads need random access to the ZIP directory. A temporary
        // upload is never a published source, including on failure or cancellation.
        await using var spool=input.CanSeek?null:ExportPackage.Spool(BlobDirectory);
        if(spool!=null)
        {
            var buffer=new byte[128*1024];
            int n;
            while((n=await input.ReadAsync(buffer,token))>0)
            {
                if(spool.Position+n>ExportPackage.MaxFile)throw new InvalidDataException("size");
                await spool.WriteAsync(buffer.AsMemory(0,n),token);
            }
            input=spool;
        }
        await using var scoped=await ExportPackage.SelectPrivateScope(input,source,BlobDirectory,token);
        if(scoped!=null){input=scoped;handling="leave";name=source+".zip";}
        input.Position=0;
        var file=await StoreSource(source,account,name,mime,input,token,job,discovery,handling);
        return (file,job);
    }
    private async Task<Guid> StoreSource(string source,string account,string name,string mime,Stream input,
        CancellationToken token,Guid? job,string? discovery,string handling)
    {
        if(source is not ("ChatGPT" or "Claude" or "Grok" or "Kimi" or "DeepSeek" or "Gemini" or "Archive"))throw new ArgumentException("Неизвестный источник");
        const string operation="сохранение исходной выгрузки";
        var tempName=".source-"+Guid.NewGuid();
        using var blobs=GuardedDirectory.PinOrCreate(BlobDirectory,operation);
        try
        {
            using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);long size=0;var buffer=new byte[1024*1024];
            await using(var output=blobs.OpenNewFile(tempName,FileShare.None,operation))
            {int n;while((n=await input.ReadAsync(buffer,token))>0){size+=n;if(size>4L*1024*1024*1024)throw new InvalidDataException("Выгрузка больше 4 ГБ");sha.AppendData(buffer,0,n);await output.WriteAsync(buffer.AsMemory(0,n),token);}output.Flush(true);}
            var hash=Convert.ToHexStringLower(sha.GetHashAndReset());var target=Path.Combine(BlobDirectory,hash);var id=Ids.Stable("source-file",source,account,hash);
            await WriteGate.WaitAsync(token);
            try
            {
                string? marker=null;
                if(File.Exists(target)){await using var existing=blobs.OpenExistingFile(hash,FileAccess.Read,FileShare.Read,operation);if(existing.Length!=size||Convert.ToHexStringLower(await SHA256.HashDataAsync(existing))!=hash)throw new InvalidDataException("Сохранённая выгрузка повреждена; автоматическая перезапись запрещена");}
                else marker=PublishBlob(blobs,tempName,hash,operation);
                await using var s=await Open(Human);await s.Exec("INSERT INTO archive.source_files(id,source,account,name,mime,sha256,size) VALUES($1,$2,$3,$4,$5,$6,$7) ON CONFLICT DO NOTHING",id,source,account,Path.GetFileName(name.Replace('\\','/')),mime,hash,size);
                token.ThrowIfCancellationRequested();
                if(job.HasValue)
                    await s.Exec("""
                        INSERT INTO archive.import_runs(id,source_file,source,account,state,discovery,handling,format_version)
                        VALUES($1,$2,$3,$4,'queued',$5,$6,$7)
                        """,job.Value,id,source,account,discovery,handling,ImportService.Version);
                await s.Commit();Published(marker);return id;
            }
            finally{WriteGate.Release();}
        }
        finally{try{_=blobs.TryDeleteFile(tempName,operation);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    // Owner-only binaries without a reliable message association. Never turn
    // them into synthetic chats or give a model access through a project.
    internal async Task<JsonElement[]> UnlinkedFiles()
    {
        await using var db=await Open(Human);
        return await db.Rows("""
            SELECT jsonb_build_object('id',s.id,'source',s.source,'name',s.name,'size',s.size,'mime',s.mime)
            FROM archive.source_files s
            WHERE NOT EXISTS(SELECT FROM archive.import_runs i WHERE i.source_file=s.id)
              AND NOT EXISTS(SELECT FROM archive.attachments a JOIN archive.messages m ON m.id=a.message_id
                  JOIN archive.chats c ON c.id=m.chat_id
                  WHERE a.sha256=s.sha256 AND c.source=s.source AND c.account=s.account)
            ORDER BY s.source,s.name,s.id
            """);
    }
    public async Task<JsonElement[]> SourceFiles()
    {await using var s=await Open(Human);return await s.Rows("SELECT to_jsonb(f) FROM archive.source_files f ORDER BY received_at DESC");}
    public async Task<AttachmentInfo?> SourceFile(Guid id)
    {await using var s=await Open(Human);var r=await s.Rows("SELECT to_jsonb(f) FROM archive.source_files f WHERE id=$1",id);if(r.Length==0)return null;var f=r[0];return new(id,Guid.Empty,f.GetProperty("name").GetString()!,f.GetProperty("mime").GetString()!,f.GetProperty("size").GetInt64(),f.GetProperty("sha256").GetString()!);}
    public async Task<Guid> QueueImport(Guid file,string source,string account,string? discovery=null,string handling="leave")
    {
        if(string.IsNullOrWhiteSpace(account)||account.Length>256) throw new ArgumentException("Проверь аккаунт.");
        var id=Guid.NewGuid();
        await using var s=await Open(Human);
        if(!await s.Insert("""
            INSERT INTO archive.import_runs(id,source_file,source,account,state,discovery,handling,format_version)
            SELECT $1,id,source,account,'queued',$5,$6,$7 FROM archive.source_files WHERE id=$2 AND source=$3 AND account=$4
            """,id,file,source,account,discovery,handling,ImportService.Version))
            throw new InvalidOperationException("Проверь исходный файл и аккаунт.");
        await s.Commit();
        return id;
    }
    public async Task<JsonElement[]> Imports(bool pending=false)
    {await using var s=await Open(Human);return await s.Rows("""
        SELECT ((to_jsonb(i)-'discovery') #- '{progress,MissingRefs}')||jsonb_build_object(
            'progress', CASE WHEN i.state='running' AND i.progress->>'Phase' IN ('checksum','checking','records') THEN i.progress - 'MissingRefs'
                             ELSE (i.progress - 'MissingRefs') || '{"ProcessedBytes":0,"InputBytes":0,"BytesPerSecond":null,"SecondsRemaining":null}'::jsonb END,
            'automatic',discovery IS NOT NULL AND NOT coalesce((discovery::jsonb->>'Manual')::boolean,false),'name',f.name)
        FROM archive.import_runs i JOIN archive.source_files f ON f.id=i.source_file
        WHERE ($1=false OR state IN ('queued','running'))
        ORDER BY (discovery IS NOT NULL AND NOT coalesce((discovery::jsonb->>'Manual')::boolean,false)),i.updated_at
        """,pending);}
    internal async Task<JsonElement[]> ActiveImports()
    {await using var s=await Open(Human);return await s.Rows("""
        SELECT ((to_jsonb(i)-'discovery') #- '{progress,MissingRefs}')||jsonb_build_object(
            'progress', CASE WHEN i.state='running' AND i.progress->>'Phase' IN ('checksum','checking','records') THEN i.progress - 'MissingRefs'
                             ELSE (i.progress - 'MissingRefs') || '{"ProcessedBytes":0,"InputBytes":0,"BytesPerSecond":null,"SecondsRemaining":null}'::jsonb END,
            'automatic',discovery IS NOT NULL AND NOT coalesce((discovery::jsonb->>'Manual')::boolean,false),'name',f.name)
        FROM archive.import_runs i JOIN archive.source_files f ON f.id=i.source_file
        WHERE state IN ('queued','running','handling')
        ORDER BY i.updated_at
        """);}
    public async Task ImportProgress(Guid id,string state,object progress,string? error=null)
    {await using var s=await Open(Human);await s.Exec("UPDATE archive.import_runs SET state=$2,progress=$3::jsonb,error=$4,updated_at=now() WHERE id=$1 AND (NOT cancelled OR $2='cancelled')",id,state,JsonSerializer.Serialize(progress),error);await s.Commit();}
    public async Task Heartbeat(Access a,string source,string account,bool enabled,JsonElement progress)
    {
        if(a.Profile is null||source.Length>64||account.Length>256||progress.GetRawText().Length>100000)throw new ArgumentException("Неверное состояние источника");
        await using var s=await Open(a);await s.Exec("INSERT INTO archive.source_status(profile_id,source,account,enabled,progress) VALUES($1,$2,$3,$4,$5::jsonb) ON CONFLICT(profile_id,source,account) DO UPDATE SET enabled=excluded.enabled,progress=excluded.progress,last_seen=now()",a.Profile,source,account,enabled,progress.GetRawText());await s.Commit();
    }
    public async Task<JsonElement[]> Sources()
    {await using var s=await Open(Human);return await s.Rows("SELECT to_jsonb(s)||jsonb_build_object('connection',p.name,'kind',p.kind,'connection_enabled',p.enabled) FROM archive.source_status s JOIN archive.profiles p ON p.id=s.profile_id ORDER BY s.source,s.account");}
    public async Task<JsonElement> Statistics()
    {await using var s=await Open(Human);return (await s.Rows("SELECT jsonb_build_object('chats',(SELECT count(*) FROM archive.chats),'messages',(SELECT count(*) FROM archive.messages),'events',(SELECT count(*) FROM archive.events),'files',(SELECT count(*) FROM archive.attachments),'profiles',(SELECT count(*) FROM archive.profile_records),'originalExports',(SELECT count(*) FROM archive.source_files),'missingFiles',(SELECT count(*) FROM archive.attachment_refs r WHERE NOT EXISTS(SELECT 1 FROM archive.attachments a WHERE a.message_id=r.message_id AND a.external_id=r.external_id)))"))[0];}
    public async Task Rename(Guid id,EditRequest edit)
    {
        if(string.IsNullOrWhiteSpace(edit.Text)||edit.Text.Length>500)throw new ArgumentException("Название должно содержать от 1 до 500 символов");
        await using var s=await Open(Human);if((await s.Rows("SELECT to_jsonb(c) FROM archive.chats c WHERE id=$1 FOR UPDATE",id)).Length==0)throw new KeyNotFoundException();
        var version=await s.Scalar<int>("SELECT coalesce(max(version),0) FROM archive.chat_edits WHERE chat_id=$1",id);if(version!=edit.ExpectedVersion)throw new InvalidOperationException("Название уже изменено; обнови беседу");
        await s.Exec("INSERT INTO archive.chat_edits VALUES($1,$2,$3,now())",id,version+1,edit.Text);await s.Exec("UPDATE archive.chats SET archive_modified_at=clock_timestamp() WHERE id=$1",id);await s.Exec("INSERT INTO archive.audit(action,target,payload) VALUES('rename-chat',$1,$2::jsonb)",id,JsonSerializer.Serialize(new{version=version+1}));await s.Commit();
    }
    public async Task Unhide(Guid id)
    {await using var s=await Open(Human);await s.Exec("DELETE FROM archive.import_removals WHERE entity='chat' AND object_id=$1",id);await s.Exec("UPDATE archive.chats SET hidden=false,model_access=false,archived_at=NULL,archive_modified_at=clock_timestamp() WHERE id=$1",id);await s.Exec("INSERT INTO archive.audit(action,target,payload) VALUES('restore-chat',$1,'{}')",id);await s.Commit();}
}
