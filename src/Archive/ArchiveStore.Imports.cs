using System.Security.Cryptography;
using System.Text.Json;

namespace Alexish.Archive;

public sealed partial class ArchiveStore
{
    internal SemaphoreSlim ImportGate {get;}=new(1,1);
    internal SemaphoreSlim MaintenanceGate {get;}=new(1,1);
    internal string ImportRoot=>RootDirectory;
    // Earlier schemas kept the provider's account ID in the original profile,
    // before import_accounts existed. Never infer it from names or chat text.
    private static async Task<HashSet<(string Account,string Hash)>> AccountEvidence(Session db,string source)
    {
        var result=new HashSet<(string,string)>();
        foreach(var row in await db.Rows("""
            SELECT jsonb_build_array(account,identity_hash) FROM archive.import_accounts WHERE source=$1
            """,source))
            result.Add((row[0].GetString()!,row[1].GetString()!));
        foreach(var row in await db.Rows("""
            SELECT jsonb_build_array(account,CASE
                WHEN source='ChatGPT' AND external_id='user.json' THEN raw->>'id'
                WHEN source='DeepSeek' AND external_id='user.json' THEN raw->>'user_id'
                WHEN source='Claude' AND external_id='users.json' THEN single->>'uuid'
                WHEN source='Claude' AND external_id='memories.json' THEN single->>'account_uuid'
            END)
            FROM archive.profile_records p
            CROSS JOIN LATERAL (SELECT CASE WHEN jsonb_typeof(raw)='array'
                THEN CASE WHEN jsonb_array_length(raw)=1 THEN raw->0 END
                ELSE raw END AS single) AS evidence
            WHERE source=$1 AND external_id IN ('user.json','users.json','memories.json')
            """,source))
            if(row[1].GetString() is { Length: >0 and <=256 } id)
                result.Add((row[0].GetString()!,Ids.Hash(id)));
        return result;
    }

    internal async Task<string> DiscoverImportAccount(string source,string identity)
    {
        var hash=Ids.Hash(identity);
        await using var db=await Open(Human);
        var matches=(await AccountEvidence(db,source)).Where(p=>p.Hash==hash).ToArray();
        // The worker rechecks ambiguity under the import gate before binding.
        return matches.Length==1?matches[0].Account:"export-"+hash[..16];
    }

    internal async Task<bool> BindImportAccount(string source,string account,string? identity)
    {
        if(identity==null)return true;
        var hash=Ids.Hash(identity);
        await using var db=await Open(Human);
        var known=await AccountEvidence(db,source);
        if(known.Any(p=>p.Account==account && p.Hash!=hash))
            throw new InvalidDataException("account");
        if(known.Any(p=>p.Hash==hash && p.Account!=account))return false;
        await db.Exec("INSERT INTO archive.import_accounts VALUES($1,$2,$3) ON CONFLICT DO NOTHING",source,account,hash);
        if(!await db.Scalar<bool>("SELECT EXISTS(SELECT FROM archive.import_accounts WHERE source=$1 AND account=$2 AND identity_hash=$3)",source,account,hash))
            throw new InvalidDataException("account");
        await db.Commit();
        return true;
    }

    internal async Task RecoverImports()
    {
        await WriteGate.WaitAsync();
        try
        {
            await using var db=await Open(Human);
            // After a crash during post-processing the verified source is still
            // in blobs. Never repeat a potentially destructive action on startup.
            await db.Exec("""
                UPDATE archive.import_runs SET state='partial',error='interrupted',handling='leave'
                    WHERE state='handling';
                UPDATE archive.import_runs SET state='cancelled' WHERE cancelled AND state IN ('queued','running')
                """);
            await db.Commit();
            foreach(var path in Directory.EnumerateFiles(BlobDirectory,".publishing-*"))
            {
                var hash=Path.GetFileName(path)[".publishing-".Length..];
                if(hash.Length!=64||hash.Any(c=>!char.IsAsciiHexDigit(c)))continue;
                await using var check=await Open(Human);
                if(!await check.Scalar<bool>("""
                    SELECT EXISTS(SELECT FROM archive.source_files WHERE sha256=$1 UNION ALL
                        SELECT FROM archive.attachments WHERE sha256=$1)
                    """,hash))
                {
                    var target=Path.Combine(BlobDirectory,hash);
                    if(File.Exists(target))
                    {
                        await using(var stream=File.OpenRead(target))
                            if(Convert.ToHexStringLower(await SHA256.HashDataAsync(stream))!=hash)
                                throw new InvalidDataException("Не совпала контрольная сумма незавершённого файла.");
                        _=GuardedFiles.TryDelete(target,"восстановление импорта");
                    }
                }
                _=GuardedFiles.TryDelete(path,"восстановление импорта");
            }
            foreach(var prefix in new[]{".source-",".incoming-"})
                foreach(var path in Directory.EnumerateFiles(BlobDirectory,prefix+"*"))
                    if(Guid.TryParseExact(Path.GetFileName(path)[prefix.Length..],"D",out _)) _=GuardedFiles.TryDelete(path,"восстановление импорта");
        }
        finally{WriteGate.Release();}
    }

    // Write-ahead intent inside the same filesystem as the content-addressed file.
    // Called only under WriteGate. A failed COMMIT may be ambiguous: do not
    // remove the blob until a new connection can check both reference tables.
    private string PublishBlob(GuardedDirectory directory,string tempName,string hash,string operation)
    {
        var marker=".publishing-"+hash;
        using(var file=directory.OpenFile(marker,FileMode.Create,FileAccess.Write,FileShare.None,operation))
        {file.WriteByte(1);file.Flush(true);}
        directory.RenameFile(tempName,hash,false,operation);
        return marker;
    }
    private void Published(string? marker)
    {
        if(marker==null)return;
        try{using var blobs=GuardedDirectory.Pin(BlobDirectory,"публикация файла архива");_=blobs.TryDeleteFile(marker,"публикация файла архива");}
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    public async Task<Guid> RetryImport(Guid id)
    {
        await using var db=await Open(Human);
        var rows=await db.Rows("""
            SELECT to_jsonb(i) FROM archive.import_runs i WHERE id=$1 AND state NOT IN ('running','handling','queued')
            """,id);
        if(rows.Length==0) throw new InvalidOperationException("Импорт уже выполняется.");
        var row=rows[0];
        return await QueueImport(row.GetProperty("source_file").GetGuid(),row.GetProperty("source").GetString()!,
            row.GetProperty("account").GetString()!,JsonSerializer.Serialize(new ImportMarker(true,true)),"leave");
    }
}
