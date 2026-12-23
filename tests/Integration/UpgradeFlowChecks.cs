using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Alexish.Archive;
using Npgsql;

namespace Integration;

// End-to-end upgrade through the same production entry points as the real
// installer: Deployment.Command -> Install -> Stage -> VerifyProgram ->
// Upgrade.Prepare (copy, open, migrate, verify, backup) -> Deployment.Switch,
// then the staged 0.7.0 executable starts on the prepared archive and serves
// the preserved data. A damaged original verifies that the installer refuses
// and leaves both the old 0.6.0 archive and the installed state untouched.
internal static class UpgradeFlowChecks
{
    internal sealed record Fixture(string Root,Guid CollectionId,Guid ChatProxyId,Guid ChatProviderId,
        Guid MessageProxyId,Guid MessageProviderId,Guid AttachmentId,Guid EventId,Guid ProfileId,
        Guid ProjectId,DateTimeOffset MessageTime,DateTimeOffset ProviderUpdated,DateTimeOffset ReceivedAt,
        string MemorySha,string TreeDigest);
    private sealed record Schema33MemoryFixture(string Root,Guid ProfileId,long SnapshotId,
        string StoredSha,string PayloadText,string PostgresSha,string SerializerSha,string TreeDigest,bool ReadVerified);
    private sealed record ProcessResult(int Code,string Output);

    private static readonly string[] OldProgramFiles=["Alexish.Archive.exe","Alexish.Archive.dll"];
    private static readonly HashSet<string> ManifestExtras=new(StringComparer.OrdinalIgnoreCase)
        { ".alexish-installation", ".alexish-mode", "build-manifest.json", "Uninstall.exe" };

    private static string HashBytes(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static NpgsqlConnection AdminConnection(Settings settings,string adminSecret)
        =>new(new NpgsqlConnectionStringBuilder{Host="127.0.0.1",Port=settings.DatabasePort,
            Database="alexish_archive",Username="postgres",Password=adminSecret}.ConnectionString);
    internal static string TreeDigest(string root)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[512*1024];
        foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)
            .OrderBy(path=>Path.GetRelativePath(root,path),StringComparer.OrdinalIgnoreCase))
        {
            var relative=Path.GetRelativePath(root,file).Replace('\\','/');
            hash.AppendData(Encoding.UTF8.GetBytes(relative+"\0"));
            using var input=File.OpenRead(file);
            int read;
            while((read=input.Read(buffer))>0)hash.AppendData(buffer,0,read);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    private static string FileDigest(string path)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var input=File.OpenRead(path);
        var buffer=new byte[512*1024];
        int read;
        while((read=input.Read(buffer))>0)hash.AppendData(buffer,0,read);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    private static void CopyDirectory(string source,string destination)
    {
        Directory.CreateDirectory(destination);
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {
            var relative=Path.GetRelativePath(source,file);
            var target=Path.Combine(destination,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file,target,true);
        }
    }
    private static BackupFile[] BuildManifest(string folder)
    {
        var list=new List<BackupFile>();
        foreach(var file in Directory.EnumerateFiles(folder,"*",SearchOption.AllDirectories))
        {
            var relative=Path.GetRelativePath(folder,file);
            if(ManifestExtras.Contains(relative))continue;
            list.Add(new BackupFile(relative,FileDigest(file),new FileInfo(file).Length));
        }
        return list.OrderBy(item=>item.File,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static void WriteOldInstallation(string target,string archiveRoot)
    {
        Directory.CreateDirectory(target);
        foreach(var name in OldProgramFiles)File.Copy(Path.Combine(ExpectNewApp(),name),Path.Combine(target,name),true);
        File.WriteAllText(Path.Combine(target,Deployment.Marker),"AlexishArchive-v1");
        File.WriteAllText(Path.Combine(target,Deployment.ModeFile),"portable");
        var onlyProgram=OldProgramFiles.Select(name=>new BackupFile(name,FileDigest(Path.Combine(target,name)),
            new FileInfo(Path.Combine(target,name)).Length)).ToArray();
        File.WriteAllText(Path.Combine(target,"build-manifest.json"),JsonSerializer.Serialize(onlyProgram,Settings.Json));
        var previous=new Installation(archiveRoot,"ru",[]);
        File.WriteAllText(target+".alexish.json",JsonSerializer.Serialize(previous,Settings.Json));
    }
    private static string? newApp;
    private static string ExpectNewApp()=>newApp??throw new InvalidOperationException("New app folder is not prepared.");
    private static void PrepareNewApp(string pgBin,string destination)
    {
        var source=AppContext.BaseDirectory;
        Directory.CreateDirectory(destination);
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories))
        {
            var relative=Path.GetRelativePath(source,file);
            var top=relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)[0];
            if(top.StartsWith("Integration.",StringComparison.OrdinalIgnoreCase))continue;
            if(relative is ".alexish-installation" or ".alexish-mode" or "build-manifest.json" or "Uninstall.exe")continue;
            var target=Path.Combine(destination,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file,target,true);
        }
        var pgRoot=Directory.GetParent(Path.TrimEndingDirectorySeparator(pgBin))?.FullName
            ??throw new InvalidOperationException("PostgreSQL bin directory has no parent.");
        CopyDirectory(pgRoot,Path.Combine(destination,"runtime","postgres"));
        var manifest=BuildManifest(destination);
        File.WriteAllText(Path.Combine(destination,"build-manifest.json"),JsonSerializer.Serialize(manifest,Settings.Json));
        newApp=destination;
    }
    internal static async Task<Fixture> CreateFixture(string root,string pgBin,bool healthy,string auditMode="success")
    {
        Directory.CreateDirectory(root);
        var settings=Settings.Load(root);
        settings.SetupComplete=true;settings.BackupIntervalHours=0;settings.Save(root);
        var secrets=settings.Secrets();
        var blob=Encoding.UTF8.GetBytes("abc");
        var blobSha=HashBytes(blob);
        Directory.CreateDirectory(Path.Combine(root,"blobs"));
        File.WriteAllBytes(Path.Combine(root,"blobs",blobSha),healthy?blob:Encoding.UTF8.GetBytes("xyz"));
        var messageTime=new DateTimeOffset(2024,2,3,4,5,6,TimeSpan.Zero);
        var providerUpdated=messageTime.AddHours(3);
        var receivedAt=new DateTimeOffset(2024,2,4,0,0,0,TimeSpan.Zero);
        var collectionId=Guid.NewGuid();var chatProxyId=Guid.NewGuid();var chatProviderId=Guid.NewGuid();
        var messageProxyId=Guid.NewGuid();var messageProviderId=Guid.NewGuid();var attachmentId=Guid.NewGuid();
        var eventId=Guid.NewGuid();var profileId=Guid.NewGuid();var projectId=Guid.NewGuid();
        var memoryDataJson="{\"text\":\"upgrade-preserved-snapshot-marker\"}";
        string memorySha="";
        var pg28=new PostgresRuntime(root,pgBin,settings,secrets){SchemaCeiling=28};
        await pg28.Start();
        if(File.ReadAllText(Path.Combine(root,"schema.version")).Trim()!="28")
            throw new InvalidOperationException("Synthetic source is not schema 28.");
        await using(var db=new NpgsqlConnection(new NpgsqlConnectionStringBuilder{Host="127.0.0.1",
            Port=settings.DatabasePort,Database="alexish_archive",Username="postgres",Password=secrets.Admin}.ConnectionString))
        {
            await db.OpenAsync();
            await using var tx=await db.BeginTransactionAsync();
            async Task Exec(string sql,params object?[] values)
            {
                await using var cmd=new NpgsqlCommand(sql,db,tx);
                for(var i=0;i<values.Length;i++)cmd.Parameters.AddWithValue(values[i]??DBNull.Value);
                await cmd.ExecuteNonQueryAsync();
            }
            async Task<string> ScalarText(string sql,params object?[] values)
            {
                await using var cmd=new NpgsqlCommand(sql,db,tx);
                for(var i=0;i<values.Length;i++)cmd.Parameters.AddWithValue(values[i]??DBNull.Value);
                return (string)(await cmd.ExecuteScalarAsync()??throw new InvalidDataException());
            }
            // The historical declaration is SHA-256 of PostgreSQL's canonical
            // JSONB text for the memory bundle, exactly as PreservationHash
            // computes it from the exported JsonElement.
            memorySha=await ScalarText(
                "SELECT encode(sha256(convert_to(($1::jsonb)::text,'UTF8')),'hex')",memoryDataJson);
            await Exec("INSERT INTO archive.collections(id,name) VALUES($1,'Upgrade synthetic')",collectionId);
            await Exec("""
                INSERT INTO archive.chats(id,collection_id,source,account,external_id,title,model_access,hidden,created_at,source_updated_at)
                VALUES($1,$2,'DeepSeek Harness','upgrade-account','upgrade-proxy-chat','Upgrade proxy chat',true,false,$3,$4)
                """,chatProxyId,collectionId,receivedAt.UtcDateTime,messageTime.UtcDateTime);
            await Exec("""
                INSERT INTO archive.chats(id,collection_id,source,account,external_id,title,model_access,hidden,created_at,source_updated_at)
                VALUES($1,$2,'ChatGPT','upgrade-account','upgrade-provider-chat','Upgrade provider chat',true,false,$3,$4)
                """,chatProviderId,collectionId,receivedAt.UtcDateTime,providerUpdated.UtcDateTime);
            await Exec("""
                INSERT INTO archive.messages(id,chat_id,external_id,role,text,raw,parent_id,position,source_time,received_at,hash)
                VALUES($1,$2,'upgrade-m1','user','upgrade-message-marker','{}'::jsonb,NULL,1,$3,$4,'upgrade-message-hash')
                """,messageProxyId,chatProxyId,messageTime.UtcDateTime,receivedAt.UtcDateTime);
            await Exec("""
                INSERT INTO archive.messages(id,chat_id,external_id,role,text,raw,parent_id,position,source_time,received_at,hash)
                VALUES($1,$2,'upgrade-m2','user','upgrade-provider-message-marker',
                    '{"updated_at":"2024-02-03T04:06:07Z","exported_at":"2024-02-04T01:02:03Z"}'::jsonb,NULL,1,$3,$4,'upgrade-provider-message-hash')
                """,messageProviderId,chatProviderId,messageTime.UtcDateTime,receivedAt.UtcDateTime);
            await Exec("""
                INSERT INTO archive.attachments(id,message_id,external_id,name,mime,sha256,size,received_at,source_time)
                VALUES($1,$2,'upgrade-file','upgrade-original.txt','text/plain',$3,3,$4,$5)
                """,attachmentId,messageProxyId,blobSha,receivedAt.UtcDateTime,messageTime.UtcDateTime);
            await Exec("""
                INSERT INTO archive.events(id,chat_id,kind,payload,position,source_time,received_at)
                VALUES($1,$2,'dsh:tool/call',$3::jsonb,1,$4,$5)
                """,eventId,chatProxyId,"{\"seq\":1,\"type\":\"tool/call\",\"arguments\":\"upgrade-event-marker\"}",
                messageTime.UtcDateTime,receivedAt.UtcDateTime);
            await Exec("""
                INSERT INTO archive.profile_records(id,collection_id,source,account,external_id,kind,text,raw,model_access,received_at,source_time)
                VALUES($1,$2,'Claude','upgrade-account','upgrade-memory','memory','upgrade-memory-marker','{}'::jsonb,false,$3,$4)
                """,profileId,collectionId,receivedAt.UtcDateTime,messageTime.UtcDateTime);
            await Exec("""
                INSERT INTO archive.profile_variants(id,record_id,text,raw,hash)
                VALUES($1,$2,'upgrade-memory-variant','{}'::jsonb,'upgrade-variant-hash')
                """,Guid.NewGuid(),profileId);
            await Exec("""
                INSERT INTO archive.profile_edits(record_id,version,text,created_at)
                VALUES($1,1,'upgrade-memory-edit',$2)
                """,profileId,receivedAt.UtcDateTime);
            await Exec("INSERT INTO archive.projects(id,name,description) VALUES($1,'Upgrade project','upgrade-project-marker')",projectId);
            await Exec("INSERT INTO archive.audit(action,target,payload) VALUES('existing-action',$1,$2::jsonb)",
                chatProxyId,"{\"marker\":\"upgrade-audit-marker\"}");
            var validBundle=JsonSerializer.Serialize(new{recordId=profileId.ToString(),sha256=memorySha,version="v1",
                data=new{text="upgrade-preserved-snapshot-marker"}});
            if(auditMode=="bad-hash")
            {
                // One otherwise correct bundle whose declaration does not
                // match its actual canonical content hash.
                var badBundle=JsonSerializer.Serialize(new{recordId=profileId.ToString(),sha256=new string('0',64),version="v1",
                    data=new{text="upgrade-preserved-snapshot-marker"}});
                await Exec("""
                    INSERT INTO archive.audit(action,target,payload,created_at) VALUES('memory-merge-preserve',$1,$2::jsonb,$3)
                    """,profileId,badBundle,receivedAt.UtcDateTime);
            }
            else if(auditMode=="conflict")
            {
                await Exec("""
                    INSERT INTO archive.audit(action,target,payload,created_at) VALUES('memory-merge-preserve',$1,$2::jsonb,$3)
                    """,profileId,validBundle,receivedAt.UtcDateTime);
                var conflictingBundle=JsonSerializer.Serialize(new{recordId=profileId.ToString(),sha256=memorySha,version="v1",
                    data=new{text="different-content-same-declared-hash"}});
                await Exec("""
                    INSERT INTO archive.audit(action,target,payload,created_at) VALUES('memory-merge-preserve',$1,$2::jsonb,$3)
                    """,profileId,conflictingBundle,receivedAt.AddSeconds(2).UtcDateTime);
            }
            else if(auditMode=="success")
            {
                // Identical content and the same correct declared hash may be
                // deduplicated into one snapshot while both audit rows point
                // to it. The malformed data-without-sha row is scrubbed only.
                await Exec("""
                    INSERT INTO archive.audit(action,target,payload,created_at) VALUES('memory-merge-preserve',$1,$2::jsonb,$3)
                    """,profileId,validBundle,receivedAt.UtcDateTime);
                await Exec("""
                    INSERT INTO archive.audit(action,target,payload,created_at) VALUES('memory-merge-preserve',$1,$2::jsonb,$3)
                    """,profileId,validBundle,receivedAt.AddSeconds(1).UtcDateTime);
                await Exec("""
                    INSERT INTO archive.audit(action,target,payload,created_at) VALUES('memory-merge-preserve',$1,$2::jsonb,$3)
                    """,profileId,"{\"note\":\"no-bundle-marker\",\"data\":{\"text\":\"without-hash\"}}",receivedAt.UtcDateTime);
            }
            else throw new ArgumentException("Unknown audit fixture mode.");
            await tx.CommitAsync();
        }
        await pg28.StopVerified();
        NpgsqlConnection.ClearAllPools();
        return new Fixture(root,collectionId,chatProxyId,chatProviderId,messageProxyId,messageProviderId,attachmentId,
            eventId,profileId,projectId,messageTime,providerUpdated,receivedAt,memorySha,TreeDigest(root));
    }
    private static async Task<Schema33MemoryFixture> CreateSchema33Preserved(string root,string pgBin)
    {
        // Build a compact schema-28 archive, remove the synthetic memory audit
        // fixtures while still on 28, migrate to schema 33, then let the real
        // application API create the preservation snapshot. Nothing in the
        // snapshot or its hash is edited by the test.
        var fixture=await CreateFixture(root,pgBin,true);
        var settings=Settings.Load(root);var secrets=settings.Secrets();
        await using(var pg28=new PostgresRuntime(root,pgBin,settings,secrets){SchemaCeiling=28})
        {
            await pg28.Start(requireExisting:true);
            await using(var db=AdminConnection(settings,secrets.Admin))
            {
                await db.OpenAsync();
                await using var command=new NpgsqlCommand(
                    "DELETE FROM archive.audit WHERE action='memory-merge-preserve'",db);
                await command.ExecuteNonQueryAsync();
            }
            await pg28.StopVerified();NpgsqlConnection.ClearAllPools();
        }
        long snapshotId;string storedSha;string payloadText;bool readVerified;
        await using(var pg33=new PostgresRuntime(root,pgBin,settings,secrets){SchemaCeiling=33})
        {
            await pg33.Start(requireExisting:true);
            await using(var db=AdminConnection(settings,secrets.Admin))
            {
                await db.OpenAsync();
                await using var command=new NpgsqlCommand(
                    "UPDATE archive.profile_records SET text=$1 WHERE id=$2",db);
                command.Parameters.AddWithValue("synthetic schema-33 memory — Память 記憶 · !@#");
                command.Parameters.AddWithValue(fixture.ProfileId);
                if(await command.ExecuteNonQueryAsync()!=1)throw new InvalidDataException("Synthetic schema-33 memory was not found.");
            }
            await using(var store=new ArchiveStore(pg33,root))
            {
                var preserved=await store.PreserveMemoryForMerge(fixture.ProfileId,[]);
                var snapshot=preserved.GetProperty("snapshots")[0];
                snapshotId=snapshot.GetProperty("snapshotId").GetInt64();
                storedSha=snapshot.GetProperty("sha256").GetString()!;
                var read=await store.ReadMemoryPreservationSnapshot(snapshotId);
                readVerified=read is { } readSnapshot&&readSnapshot.GetProperty("verified").GetBoolean();
            }
            await using(var db=AdminConnection(settings,secrets.Admin))
            {
                await db.OpenAsync();
                await using var command=new NpgsqlCommand(
                    "SELECT payload::text FROM archive.memory_preservation_snapshots WHERE id=$1",db);
                command.Parameters.AddWithValue(snapshotId);
                payloadText=(string)(await command.ExecuteScalarAsync()??throw new InvalidDataException("Schema-33 snapshot is missing."));
            }
            await pg33.StopVerified();NpgsqlConnection.ClearAllPools();
        }
        if(File.ReadAllText(Path.Combine(root,"schema.version")).Trim()!="33")
            throw new InvalidOperationException("Synthetic archive did not stop on schema 33.");
        using var document=JsonDocument.Parse(payloadText);
        var payload=document.RootElement.Clone();
        var postgresSha=HashBytes(Encoding.UTF8.GetBytes(payloadText));
        var serializerData=JsonSerializer.SerializeToElement(new{data=payload}).GetProperty("data");
        var serializerSha=HashBytes(Encoding.UTF8.GetBytes(serializerData.GetRawText()));
        return new(root,fixture.ProfileId,snapshotId,storedSha,payloadText,postgresSha,serializerSha,TreeDigest(root),readVerified);
    }
    private static async Task<Schema33MemoryFixture> CreateSchema33Migrated(string root,string pgBin)
    {
        // A schema-33 snapshot copied from the historical schema-31 audit
        // bundle by migration 33 uses the PostgreSQL-text hash, not the
        // System.Text.Json normalization used by PreserveMemoryForMerge.
        var fixture=await CreateFixture(root,pgBin,true);
        var settings=Settings.Load(root);var secrets=settings.Secrets();
        long snapshotId;string storedSha;string payloadText;bool verified;
        await using(var pg33=new PostgresRuntime(root,pgBin,settings,secrets){SchemaCeiling=33})
        {
            await pg33.Start(requireExisting:true);
            await using(var db=AdminConnection(settings,secrets.Admin))
            {
                await db.OpenAsync();
                await using var command=new NpgsqlCommand(
                    "SELECT id,sha256,payload::text FROM archive.memory_preservation_snapshots WHERE record_id=$1 ORDER BY id LIMIT 1",db);
                command.Parameters.AddWithValue(fixture.ProfileId);
                await using var reader=await command.ExecuteReaderAsync();
                if(!await reader.ReadAsync())throw new InvalidDataException("Migration 33 snapshot is missing.");
                snapshotId=reader.GetInt64(0);storedSha=reader.GetString(1);payloadText=reader.GetString(2);
            }
            await using(var store=new ArchiveStore(pg33,root))
            {
                var read=await store.ReadMemoryPreservationSnapshot(snapshotId);
                verified=read is { } snapshot&&snapshot.GetProperty("verified").GetBoolean();
            }
            await pg33.StopVerified();NpgsqlConnection.ClearAllPools();
        }
        if(File.ReadAllText(Path.Combine(root,"schema.version")).Trim()!="33")
            throw new InvalidOperationException("Migrated archive did not stop on schema 33.");
        using var document=JsonDocument.Parse(payloadText);
        var payload=document.RootElement.Clone();
        var postgresSha=HashBytes(Encoding.UTF8.GetBytes(payloadText));
        var serializerData=JsonSerializer.SerializeToElement(new{data=payload}).GetProperty("data");
        var serializerSha=HashBytes(Encoding.UTF8.GetBytes(serializerData.GetRawText()));
        return new(root,fixture.ProfileId,snapshotId,storedSha,payloadText,postgresSha,serializerSha,TreeDigest(root),verified);
    }
    private static ProcessStartInfo AppStartInfo(string folder,string host,IEnumerable<string> arguments)
    {
        var isDotnet=Path.GetFileNameWithoutExtension(host).Equals("dotnet",StringComparison.OrdinalIgnoreCase);
        var info=new ProcessStartInfo(isDotnet?host:Path.Combine(folder,"Alexish.Archive.exe"))
        {
            WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
        };
        if(isDotnet)info.ArgumentList.Add(Path.Combine(folder,"Alexish.Archive.dll"));
        foreach(var argument in arguments)info.ArgumentList.Add(argument);
        return info;
    }
    private static async Task<ProcessResult> RunInstaller(string appFolder,string host,string target,string archiveRoot,int timeoutSeconds)
    {
        var info=AppStartInfo(appFolder,host,["--deploy",target,"--portable","--quiet","--data",archiveRoot]);
        using var process=Process.Start(info)??throw new IOException("Could not start installer process.");
        var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch(OperationCanceledException)
        {
            try{process.Kill(entireProcessTree:true);}catch{}
            throw new TimeoutException("Installer process timed out: "+await stderr);
        }
        return new ProcessResult(process.ExitCode,(await stdout)+(await stderr));
    }
    public static async Task Run(string freshRoot,string pgBin,Action<bool,string> check)
    {
        var host=Environment.ProcessPath??throw new InvalidOperationException("Current executable path is unavailable.");
        var appFolder=Path.Combine(freshRoot,"newapp");
        var archiveRoot=Path.Combine(freshRoot,"old-archive");
        var target=Path.Combine(freshRoot,"installed-app");
        check(!target.StartsWith(archiveRoot,StringComparison.OrdinalIgnoreCase)&&!appFolder.StartsWith(target,StringComparison.OrdinalIgnoreCase),
            "upgrade fixture uses separate compact folders for program, package and archive");
        PrepareNewApp(pgBin,appFolder);
        check(File.Exists(Path.Combine(appFolder,"build-manifest.json"))&&
              File.Exists(Path.Combine(appFolder,"runtime","postgres","bin","pg_ctl.exe")),
            "upgrade fixture: synthetic new application package contains verified app files and PostgreSQL runtime");
        var fixture=await CreateFixture(archiveRoot,pgBin,true);
        WriteOldInstallation(target,archiveRoot);
        var statePath=target+".alexish.json";
        var oldState=File.ReadAllText(statePath);
        var oldProgramDigest=TreeDigest(target);
        var install=await RunInstaller(appFolder,host,target,archiveRoot,240);
        check(install.Code==0, "full installer command succeeds: "+install.Output);
        var state=StorageLocation.Read<Installation>(statePath);
        var prepared=state.Anchor??throw new InvalidOperationException("Installed state has no prepared archive anchor.");
        var preparedFolder=Directory.GetParent(prepared)?.FullName??throw new InvalidDataException();
        check(prepared!=archiveRoot&&prepared.StartsWith(freshRoot,StringComparison.OrdinalIgnoreCase)&&
              File.Exists(Path.Combine(prepared,"settings.json"))&&
              File.Exists(Path.Combine(prepared,"database","PG_VERSION"))&&
              File.ReadAllText(Path.Combine(prepared,"schema.version")).Trim()==PostgresRuntime.CurrentSchema.ToString()&&
              File.Exists(Path.Combine(preparedFolder,"verified.json"))&&
              state.Recovery is not null&&File.Exists(Path.Combine(state.Recovery,"manifest.json")),
            "installer switched the archive pointer to the verified migrated copy with its recovery backup");
        // verified.json is the installer's own handoff between Upgrade.Prepare
        // and the switched program. Its original version must be the old schema.
        using(var verified=JsonDocument.Parse(File.ReadAllText(Path.Combine(preparedFolder,"verified.json"))))
            check(verified.RootElement.GetProperty("originalVersion").GetInt32()==28&&
                  verified.RootElement.GetProperty("schema").GetInt32()==PostgresRuntime.CurrentSchema&&
                  verified.RootElement.GetProperty("tables").GetInt32()>0&&verified.RootElement.GetProperty("rows").GetInt64()>0,
                "verified handoff records original schema 28, complete comparison and final schema");
        check(state.PreviousApp is not null&&Directory.Exists(state.PreviousApp)&&
              File.ReadAllText(Path.Combine(state.PreviousApp,Deployment.Marker))=="AlexishArchive-v1",
            "installer kept the parked previous application folder for rollback");
        check(state.PreviousData==archiveRoot&&state.PreviousApp is not null&&
              Directory.Exists(state.PreviousApp)&&state.Recovery is not null&&Directory.Exists(state.Recovery)&&
              TreeDigest(target)!=oldProgramDigest&&File.Exists(Path.Combine(target,"runtime","postgres","bin","pg_ctl.exe")),
            "installer replaced the program folder, retained the parked old program and wrote recovery metadata");
        check(TreeDigest(fixture.Root)==fixture.TreeDigest&&
              File.ReadAllText(Path.Combine(fixture.Root,"schema.version")).Trim()=="28",
            "successful upgrade preparation leaves the source 0.6.0 archive byte-for-byte unchanged on schema 28");

        // Start the application from the switched program folder with the
        // prepared anchor resolved through the portable installation pointer.
        var appInfo=AppStartInfo(target,host,["--headless","--no-collector","--data",prepared]);
        using var app=Process.Start(appInfo)??throw new IOException("Could not start the upgraded application.");
        var appOut=app.StandardOutput.ReadToEndAsync();var appErr=app.StandardError.ReadToEndAsync();
        string? baseUrl=null;
        var deadline=DateTime.UtcNow.AddSeconds(75);
        while(DateTime.UtcNow<deadline)
        {
            if(app.HasExited)throw new Exception("Updated application exited before startup. "+(await appOut)+(await appErr));
            var instancePath=Path.Combine(prepared,"instance.json");
            if(File.Exists(instancePath))
            {
                try
                {
                    using var doc=JsonDocument.Parse(await File.ReadAllTextAsync(instancePath));
                    var candidate=doc.RootElement.GetProperty("url").GetString();
                    if(!string.IsNullOrWhiteSpace(candidate)){baseUrl=candidate;break;}
                }
                catch(IOException){}
                catch(JsonException){}
            }
            await Task.Delay(250);
        }
        if(baseUrl is null)
        {
            try{app.Kill(entireProcessTree:true);}catch{}
            var startup=Path.Combine(prepared,"startup-error.log");
            throw new Exception("Updated application did not publish instance.json. "+
                (File.Exists(startup)?await File.ReadAllTextAsync(startup):(await appOut)+(await appErr)));
        }
        var openUrl=File.ReadAllLines(Path.Combine(prepared,"owner-open.url")).Single(line=>line.StartsWith("URL=",StringComparison.Ordinal))[4..];
        var token=openUrl[(openUrl.IndexOf("#token=",StringComparison.Ordinal)+7)..];
        using(var handler=new HttpClientHandler{UseProxy=false,UseCookies=true,CookieContainer=new CookieContainer()})
        using(var http=new HttpClient(handler){BaseAddress=new Uri(baseUrl+"/")})
        {
            var sessionResponse=await http.PostAsync("api/session",new StringContent(JsonSerializer.Serialize(new{token}),Encoding.UTF8,"application/json"));
            check(sessionResponse.IsSuccessStatusCode,"updated application accepts owner session from instance discovery");
            var health=await http.GetStringAsync("healthz");
            using(var healthDoc=JsonDocument.Parse(health))
            {
                var color=healthDoc.RootElement.GetProperty("color").GetString();
                check(color is "green" or "yellow","updated application reports healthy local service: "+health);
            }
            var status=JsonDocument.Parse(await http.GetStringAsync("api/status"));
            var expectedVersion=typeof(ArchiveStore).Assembly.GetName().Version!.ToString(3);
            check(status.RootElement.GetProperty("version").GetString()==expectedVersion&&
                  status.RootElement.TryGetProperty("state",out _),
                $"updated application reports version {expectedVersion} and serves the authenticated status API");
            var chatResponse=await http.GetAsync($"api/chats/{fixture.ChatProxyId}");
            var chatText=await chatResponse.Content.ReadAsStringAsync();
            check(chatResponse.IsSuccessStatusCode&&chatText.Contains("upgrade-message-marker",StringComparison.Ordinal)&&
                  chatText.Contains("upgrade-event-marker",StringComparison.Ordinal)&&
                  chatText.Contains("upgrade-original.txt",StringComparison.Ordinal),
                "updated application serves the preserved chat, message, event and attachment metadata through HTTP");

            // Date-only revisions through the real running application and
            // the stdio MCP bridge. v0 old date, v1 new date, v2 NULL.
            var liveSettings=Settings.Load(prepared);var liveSecrets=liveSettings.Secrets();
            await using var liveRuntime=new PostgresRuntime(prepared,Path.Combine(target,"runtime","postgres","bin"),liveSettings,liveSecrets);
            await using var liveStore=new ArchiveStore(liveRuntime,prepared);
            var dateCollectorProfile=await liveStore.CreateProfile(
                new ProfileRequest("Upgrade date collector","collector",[],fixture.CollectionId));
            var dateCollector=await liveStore.Authenticate(dateCollectorProfile.Token)
                ??throw new InvalidOperationException("Upgrade date collector did not authenticate.");
            var dateAgentProfile=await liveStore.CreateProfile(
                new ProfileRequest("Upgrade date agent","agent",[fixture.CollectionId],null));
            var oldDate=new DateTimeOffset(2019,12,1,0,0,0,TimeSpan.Zero);
            var newDate=new DateTimeOffset(2025,11,2,0,0,0,TimeSpan.Zero);
            var datePayload=JsonSerializer.SerializeToElement(new{seq=77,type="tool/call",arguments="flow-date-only-marker"});
            var dateChatId=Ids.Stable("chat","DeepSeek Harness","upgrade-account","flow-date-chat");
            IncomingChat DateChat(DateTimeOffset? time)=>new("DeepSeek Harness","upgrade-account","flow-date-chat",
                "Flow date chat",null,null,[],[new IncomingEvent("flow-date-event","dsh:tool/call",datePayload,time)]);
            await liveStore.Ingest(dateCollector,fixture.CollectionId,DateChat(oldDate));
            var dateEventId=Ids.Stable("event",dateChatId.ToString(),"flow-date-event");
            await liveStore.Ingest(dateCollector,fixture.CollectionId,DateChat(newDate));
            using var agentHttpHandler=new HttpClientHandler{UseProxy=false};
            using var agentHttp=new HttpClient(agentHttpHandler){BaseAddress=new Uri(baseUrl+"/")};
            agentHttp.DefaultRequestHeaders.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",dateAgentProfile.Token);
            async Task<JsonElement> AgentJson(string route)
            {
                using var response=await agentHttp.GetAsync(route);
                var body=await response.Content.ReadAsStringAsync();
                if(!response.IsSuccessStatusCode)throw new Exception("Agent HTTP "+route+" failed: "+(int)response.StatusCode+" "+body);
                return JsonDocument.Parse(body).RootElement.Clone();
            }
            var mcpInfo=AppStartInfo(target,host,["--mcp"]);
            mcpInfo.RedirectStandardInput=true;
            mcpInfo.Environment["ALEXISH_ARCHIVE_URL"]=baseUrl;
            mcpInfo.Environment["ALEXISH_ARCHIVE_TOKEN"]=dateAgentProfile.Token;
            using var mcp=Process.Start(mcpInfo)??throw new IOException("Could not start MCP bridge.");
            var mcpErr=mcp.StandardError.ReadToEndAsync();
            var mcpId=0;
            async Task<JsonElement> McpRequest(string method,object parameters)
            {
                var id=++mcpId;
                await mcp.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new{jsonrpc="2.0",id,method,@params=parameters}));
                await mcp.StandardInput.FlushAsync();
                while(true)
                {
                    var line=await mcp.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(25));
                    if(line is null)throw new Exception("MCP bridge closed stdout: "+await mcpErr);
                    using var doc=JsonDocument.Parse(line);
                    if(!doc.RootElement.TryGetProperty("id",out var rid)||!rid.TryGetInt32(out var returned)||returned!=id)continue;
                    if(doc.RootElement.TryGetProperty("error",out var error))
                        throw new Exception("MCP error: "+error.GetRawText());
                    return doc.RootElement.GetProperty("result").Clone();
                }
            }
            await McpRequest("initialize",new{});
            async Task<JsonElement> McpTool(string name,object arguments)
            {
                var result=await McpRequest("tools/call",new{name,arguments});
                if(result.TryGetProperty("isError",out var flag)&&flag.GetBoolean())
                    throw new Exception("MCP tool "+name+" returned error: "+result.GetRawText());
                var text=result.GetProperty("content")[0].GetProperty("text").GetString()!;
                return JsonDocument.Parse(text).RootElement.Clone();
            }
            async Task VerifyDatePaths(DateTimeOffset? expected,int version)
            {
                bool Match(JsonElement value,string name)
                {
                    if(!value.TryGetProperty(name,out var field))return false;
                    if(expected is null)return field.ValueKind==JsonValueKind.Null;
                    return field.ValueKind==JsonValueKind.String&&
                        DateTimeOffset.Parse(field.GetString()!,CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal)==expected.Value.ToUniversalTime();
                }
                bool DateFields(JsonElement value) =>
                    Match(value,"source_time")&&Match(value,"source_created_at")&&
                    value.TryGetProperty("source_updated_at",out var su)&&su.ValueKind==JsonValueKind.Null&&
                    value.TryGetProperty("exported_at",out var ex)&&ex.ValueKind==JsonValueKind.Null;
                var httpPage=await AgentJson($"api/agent/chats/{dateChatId}?offset=0&limit=50&eventOffset=0&eventLimit=100");
                var httpPageEvent=httpPage.GetProperty("events").EnumerateArray()
                    .Single(item=>item.GetProperty("id").GetGuid()==dateEventId);
                var httpRead=await AgentJson($"api/agent/records/event/{dateEventId}?offset=0&length=6000&raw=false");
                var httpHistory=await AgentJson($"api/agent/records/event/{dateEventId}/history");
                var mcpPage=await McpTool("archive_chat",new Dictionary<string,object>{{"id",dateChatId.ToString()},
                    {"offset",0},{"limit",50},{"eventOffset",0},{"eventLimit",100}});
                var mcpPageEvent=mcpPage.GetProperty("events").EnumerateArray()
                    .Single(item=>item.GetProperty("id").GetGuid()==dateEventId);
                var mcpRead=await McpTool("archive_record",new Dictionary<string,object>{{"id",dateEventId.ToString()},
                    {"kind","event"},{"offset",0},{"length",6000},{"raw",false}});
                check(DateFields(httpPageEvent)&&Match(httpPageEvent,"time")&&DateFields(httpRead)&&
                      httpHistory.GetArrayLength()==1&&httpHistory[0].GetProperty("version").GetInt32()==version&&
                      Match(httpHistory[0],"source_time")&&
                      DateFields(mcpPageEvent)&&DateFields(mcpRead)&&mcpPage.GetProperty("events").GetArrayLength()>0,
                    expected is null
                        ?"HTTP and MCP agent reads preserve the current revision NULL date instead of v0"
                        :"HTTP and MCP agent reads expose the new revision date, not v0");
            }
            await VerifyDatePaths(newDate,1);
            await liveStore.Ingest(dateCollector,fixture.CollectionId,DateChat(null));
            await VerifyDatePaths(null,2);
            mcp.StandardInput.Close();
            using(var mcpExit=new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                try { await mcp.WaitForExitAsync(mcpExit.Token); }
                catch(OperationCanceledException){try{mcp.Kill(entireProcessTree:true);}catch{}throw new TimeoutException("MCP bridge did not exit after stdin close.");}
            }
            check(mcp.ExitCode==0,"MCP bridge exits cleanly after HTTP and record checks: "+await mcpErr);
            await liveStore.DisposeAsync();
            await liveRuntime.DisposeAsync();
            NpgsqlConnection.ClearAllPools();
            using var shutdown=new HttpRequestMessage(HttpMethod.Post,"api/shutdown");
            shutdown.Headers.Add("X-Archive-UI","1");
            shutdown.Content=new StringContent("");
            var shutdownResponse=await http.SendAsync(shutdown);
            check(shutdownResponse.IsSuccessStatusCode,"updated application accepts authenticated shutdown");
            using var exitTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(75));
            try { await app.WaitForExitAsync(exitTimeout.Token); }
            catch(OperationCanceledException){try{app.Kill(entireProcessTree:true);}catch{}throw new TimeoutException("Updated application did not exit after shutdown.");}
            check(app.ExitCode==0,"updated application exits cleanly after serving: "+(await appOut)+(await appErr));
        }
        NpgsqlConnection.ClearAllPools();

        var candidateSettings=Settings.Load(prepared);var candidateSecrets=candidateSettings.Secrets();
        await using(var upgraded=new PostgresRuntime(prepared,Path.Combine(target,"runtime","postgres","bin"),candidateSettings,candidateSecrets))
        {
            await upgraded.Start(requireExisting:true);
            await using var store=new ArchiveStore(upgraded,prepared);
            await using(var admin=new NpgsqlConnection(new NpgsqlConnectionStringBuilder{Host="127.0.0.1",
                Port=candidateSettings.DatabasePort,Database="alexish_archive",Username="postgres",
                Password=candidateSecrets.Admin}.ConnectionString))
            {
                await admin.OpenAsync();
                await using var ledger=new NpgsqlCommand("SELECT count(*)::int,max(version)::int FROM public.archive_migrations",admin);
                await using var reader=await ledger.ExecuteReaderAsync();
                await reader.ReadAsync();
                check(reader.GetInt32(0)==PostgresRuntime.CurrentSchema&&reader.GetInt32(1)==PostgresRuntime.CurrentSchema,
                    $"prepared archive ledger contains every migration through schema {PostgresRuntime.CurrentSchema} exactly once");
                await reader.CloseAsync();
            }
            await using(var s=await store.Open(ArchiveStore.Human))
            {
                check(await s.Scalar<string>("SELECT title FROM archive.chats WHERE id=$1",fixture.ChatProxyId)=="Upgrade proxy chat"&&
                      await s.Scalar<string>("SELECT text FROM archive.messages WHERE id=$1",fixture.MessageProxyId)=="upgrade-message-marker"&&
                      await s.Scalar<string>("SELECT text FROM archive.messages WHERE id=$1",fixture.MessageProviderId)=="upgrade-provider-message-marker"&&
                      await s.Scalar<string>("SELECT payload#>>'{arguments}' FROM archive.event_originals WHERE id=$1",fixture.EventId)=="upgrade-event-marker"&&
                      await s.Scalar<string>("SELECT name FROM archive.projects WHERE id=$1",fixture.ProjectId)=="Upgrade project"&&
                      await s.Scalar<string>("SELECT name FROM archive.attachments WHERE id=$1",fixture.AttachmentId)=="upgrade-original.txt",
                    "messages, event original, attachment metadata, project and chats survive the full installer path");
                check(await s.Scalar<bool>("SELECT source_updated_at IS NULL FROM archive.chats WHERE id=$1",fixture.ChatProxyId)&&
                      await s.Scalar<bool>("SELECT source_updated_at=$2 FROM archive.chats WHERE id=$1",fixture.ChatProviderId,fixture.ProviderUpdated.UtcDateTime)&&
                      await s.Scalar<bool>("SELECT source_time IS NULL AND linked_message_time=$2 AND archive_added_at=$3 FROM archive.attachments WHERE id=$1",fixture.AttachmentId,fixture.MessageTime.UtcDateTime,fixture.ReceivedAt.UtcDateTime)&&
                      await s.Scalar<bool>("SELECT source_created_at=$2 AND archive_added_at=$3 FROM archive.messages WHERE id=$1",fixture.MessageProxyId,fixture.MessageTime.UtcDateTime,fixture.ReceivedAt.UtcDateTime)&&
                      await s.Scalar<bool>("SELECT source_created_at=$2 AND source_updated_at=timestamptz '2024-02-03 04:06:07+00' AND exported_at=timestamptz '2024-02-04 01:02:03+00' AND archive_added_at=$3 FROM archive.messages WHERE id=$1",fixture.MessageProviderId,fixture.MessageTime.UtcDateTime,fixture.ReceivedAt.UtcDateTime)&&
                      await s.Scalar<bool>("SELECT source_created_at=$2 AND archive_added_at=$3 AND source_time=$2 FROM archive.event_originals WHERE id=$1",fixture.EventId,fixture.MessageTime.UtcDateTime,fixture.ReceivedAt.UtcDateTime),
                    "approved date migration is verified: legacy proxy cleared, moved date present, provider and archive dates preserved");
                check(await s.Scalar<string>("SELECT payload->>'marker' FROM archive.audit WHERE action='existing-action' AND target=$1",fixture.ChatProxyId)=="upgrade-audit-marker"&&
                      await s.Scalar<long>("SELECT count(*) FROM archive.profile_variants WHERE record_id=$1",fixture.ProfileId)==1&&
                      await s.Scalar<string>("SELECT text FROM archive.profile_edits WHERE record_id=$1 AND version=1",fixture.ProfileId)=="upgrade-memory-edit"&&
                      await s.Scalar<string>("SELECT text FROM archive.profile_records WHERE id=$1",fixture.ProfileId)=="upgrade-memory-marker",
                    "existing audit and memory variants/edits remain intact through migration 31/33 verification");
                check(await s.Scalar<bool>("SELECT bool_and(payload->>'metadataOnly'='true' AND NOT(payload ? 'data')) FROM archive.audit WHERE action='memory-merge-preserve' AND target=$1 AND payload ? 'version'",fixture.ProfileId)&&
                      await s.Scalar<long>("SELECT count(*) FROM archive.audit WHERE action='memory-merge-preserve' AND target=$1 AND payload ? 'version'",fixture.ProfileId)==2&&
                      await s.Scalar<long>("SELECT count(DISTINCT payload->>'snapshotId') FROM archive.audit WHERE action='memory-merge-preserve' AND target=$1 AND payload ? 'version'",fixture.ProfileId)==1&&
                      await s.Scalar<long>("SELECT count(*) FROM archive.audit WHERE action='memory-merge-preserve' AND target=$1 AND payload='{\"note\":\"no-bundle-marker\"}'::jsonb",fixture.ProfileId)==1&&
                      await s.Scalar<long>("SELECT count(*) FROM archive.memory_preservation_snapshots WHERE record_id=$1 AND sha256=$2 AND encode(sha256(convert_to((payload)::text,'UTF8')),'hex')=$2 AND payload->>'text'='upgrade-preserved-snapshot-marker'",fixture.ProfileId,fixture.MemorySha)==1,
                    "two identical audit bundles share one content-verified snapshot; malformed row is scrubbed and full payload stays in the owner snapshot table");
                check(!await s.Scalar<bool>("SELECT has_table_privilege('archive_agent','archive.memory_preservation_snapshots','SELECT')")&&
                      !await s.Scalar<bool>("SELECT has_table_privilege('archive_collector','archive.memory_preservation_snapshots','SELECT')")&&
                      await s.Scalar<string>("SELECT relkind::text FROM pg_class WHERE oid='archive.events'::regclass")=="v"&&
                      await s.Scalar<string>("SELECT relkind::text FROM pg_class WHERE oid='archive.event_originals'::regclass")=="r"&&
                      !await s.Scalar<bool>("SELECT has_table_privilege('archive_agent','archive.event_originals','SELECT')")&&
                      await s.Scalar<bool>("SELECT has_table_privilege('archive_agent','archive.events','SELECT')"),
                    $"schema {PostgresRuntime.CurrentSchema} keeps snapshots owner-only and exposes current events without agent SELECT on physical originals");
            }
            var verify=await store.WorkspaceVerifyFiles(default);
            check(verify.GetProperty("missing").GetInt32()==0&&verify.GetProperty("damaged").GetInt32()==0,
                "shared file verification passes after upgrade: original three-byte attachment is present and matches SHA-256");
            check((await store.Search(ArchiveStore.Human,"upgrade-message-marker","literal")).Length>=1,
                "search index remains usable immediately after the installed upgrade");
            check(await store.ReindexSearch(default)>0&&(await store.Search(ArchiveStore.Human,"upgrade-message-marker","literal")).Length>=1,
                $"owner search rebuild on schema {PostgresRuntime.CurrentSchema} succeeds through the updated event_originals lock and triggers");
            var agentProfile=await store.CreateProfile(new ProfileRequest("Upgrade flow agent","agent",[fixture.CollectionId],null));
            var agent=await store.Authenticate(agentProfile.Token)??throw new InvalidOperationException("Upgrade flow agent did not authenticate.");
            var page=await store.ChatPage(agent,fixture.ChatProxyId,eventLimit:100)??throw new InvalidOperationException("Upgraded agent chat page is missing.");
            var eventRow=page.GetProperty("events").EnumerateArray().Single(row=>row.GetProperty("id").GetGuid()==fixture.EventId);
            check(eventRow.GetProperty("payload_text").GetString()!.Contains("upgrade-event-marker",StringComparison.Ordinal)&&
                  (await store.ReadRecord(agent,"event",fixture.EventId))?.GetProperty("text").GetString()?.Contains("upgrade-event-marker",StringComparison.Ordinal)==true,
                "upgraded store serves the preserved event to an agent through the new role-aware view");
        }
        NpgsqlConnection.ClearAllPools();
        check(TreeDigest(fixture.Root)==fixture.TreeDigest,"the old 0.6.0 archive stays byte-for-byte unchanged after the updated app ran on the prepared copy");

        // Failure path: the source archive has an attachment whose bytes no
        // longer match its recorded hash. Preparation must fail after opening
        // and migrating only the private copy, and the installer must not
        // switch the program or rewrite its pointer.
        var failedRoot=Path.Combine(freshRoot,"damaged-archive");
        var failedTarget=Path.Combine(freshRoot,"damaged-app");
        var failedFixture=await CreateFixture(failedRoot,pgBin,false);
        WriteOldInstallation(failedTarget,failedRoot);
        var failedStatePath=failedTarget+".alexish.json";
        var failedStateBefore=File.ReadAllText(failedStatePath);
        var failedTargetBefore=TreeDigest(failedTarget);
        var failure=await RunInstaller(appFolder,host,failedTarget,failedRoot,240);
        check(failure.Code!=0,"installer exits with an error when original file verification fails: "+failure.Output);
        var statusPath=failedTarget+".alexish.json.status";
        using(var status=JsonDocument.Parse(File.ReadAllText(statusPath)))
        {
            var message=status.RootElement.GetProperty("message").GetString()!;
            check(status.RootElement.GetProperty("failed").GetBoolean()&&
                  (message.Contains("Контрольная сумма",StringComparison.Ordinal)||
                   message.Contains("Повреждены оригиналы",StringComparison.Ordinal)||
                   message.Contains("Не найден файл вложения",StringComparison.Ordinal)),
                "failed installer reports the damaged original checksum as the reason: "+message);
        }
        check(File.ReadAllText(failedStatePath)==failedStateBefore&&
              File.ReadAllText(Path.Combine(failedTarget,Deployment.ModeFile))=="portable"&&
              TreeDigest(failedTarget)==failedTargetBefore,
            "failed upgrade keeps the installed program and pointer unchanged");
        var parked=failedTarget+".previous-";
        check(!Directory.EnumerateDirectories(freshRoot,Path.GetFileName(parked)+"*",SearchOption.TopDirectoryOnly).Any(),
            "failed upgrade never switches the program folder to the staged version");
        check(TreeDigest(failedFixture.Root)==failedFixture.TreeDigest&&
              File.ReadAllText(Path.Combine(failedFixture.Root,"schema.version")).Trim()=="28"&&
              !File.Exists(Path.Combine(failedFixture.Root,"instance.json")),
            "failed upgrade leaves the damaged source archive byte-for-byte unchanged on schema 28");

        // Memory-preservation preflight: the installer must refuse BEFORE the
        // program/pointer switch when one declared hash covers different JSON
        // content or when the single declared hash is not the actual content
        // hash. The old archive, installed program and pointer stay untouched.
        async Task CheckMemoryRefusal(string label,string mode,string expectedDetail)
        {
            var sourceRoot=Path.Combine(freshRoot,label+"-archive");
            var installTarget=Path.Combine(freshRoot,label+"-app");
            var memoryFixture=await CreateFixture(sourceRoot,pgBin,true,mode);
            WriteOldInstallation(installTarget,sourceRoot);
            var stateFile=installTarget+".alexish.json";
            var stateBefore=File.ReadAllText(stateFile);
            var programBefore=TreeDigest(installTarget);
            var attempt=await RunInstaller(appFolder,host,installTarget,sourceRoot,240);
            check(attempt.Code!=0,$"installer exits with an error for {label} memory audit: "+attempt.Output);
            using(var refusal=JsonDocument.Parse(File.ReadAllText(installTarget+".alexish.json.status")))
            {
                var message=refusal.RootElement.GetProperty("message").GetString()!;
                check(refusal.RootElement.GetProperty("failed").GetBoolean()&&
                      message.Contains("Сохранение памяти остановлено",StringComparison.Ordinal)&&
                      message.Contains(expectedDetail,StringComparison.Ordinal),
                    $"failed installer gives a clear memory-preservation diagnosis for {label}: "+message);
            }
            check(File.ReadAllText(stateFile)==stateBefore&&
                  File.ReadAllText(Path.Combine(installTarget,Deployment.ModeFile))=="portable"&&
                  TreeDigest(installTarget)==programBefore,
                $"refused {label} upgrade keeps the installed program and pointer unchanged");
            check(!Directory.EnumerateDirectories(freshRoot,Path.GetFileName(installTarget)+".previous-*",
                      SearchOption.TopDirectoryOnly).Any(),
                $"refused {label} upgrade never switches to the staged program");
            check(TreeDigest(memoryFixture.Root)==memoryFixture.TreeDigest&&
                  File.ReadAllText(Path.Combine(memoryFixture.Root,"schema.version")).Trim()=="28"&&
                  !File.Exists(Path.Combine(memoryFixture.Root,"instance.json")),
                $"refused {label} upgrade leaves the source archive byte-for-byte unchanged on schema 28");
        }
        await CheckMemoryRefusal("memory-conflict","conflict","различаются");
        await CheckMemoryRefusal("memory-bad-hash","bad-hash","фактический SHA-256");

        // Schema 33 with a real application-created snapshot: the historical
        // writer hashes System.Text.Json's normalized data text, which differs
        // from PostgreSQL payload::text. The installer must accept this
        // authentic snapshot and migrate 33 → 36 without editing it.
        var schema33Root=Path.Combine(freshRoot,"schema33-standard-archive");
        var schema33=await CreateSchema33Preserved(schema33Root,pgBin);
        check(schema33.StoredSha==schema33.SerializerSha&&schema33.StoredSha!=schema33.PostgresSha&&schema33.ReadVerified,
            "schema-33 fixture uses a real PreserveMemoryForMerge snapshot: its stored System.Text.Json hash differs from PostgreSQL payload::text and the owner round-trip verifies it");
        var target33=Path.Combine(freshRoot,"schema33-standard-app");
        WriteOldInstallation(target33,schema33.Root);
        var install33=await RunInstaller(appFolder,host,target33,schema33.Root,240);
        check(install33.Code==0,
            "installer upgrades schema 33 with an authentic application-created memory snapshot: "+install33.Output);
        var state33=StorageLocation.Read<Installation>(target33+".alexish.json");
        var prepared33=state33.Anchor??throw new InvalidDataException("Schema-33 upgrade has no prepared anchor.");
        var prepared33Folder=Directory.GetParent(prepared33)?.FullName??throw new InvalidDataException();
        check(prepared33!=schema33.Root&&
              File.ReadAllText(Path.Combine(prepared33,"schema.version")).Trim()==PostgresRuntime.CurrentSchema.ToString()&&
              File.Exists(Path.Combine(prepared33Folder,"verified.json"))&&
              JsonDocument.Parse(File.ReadAllText(Path.Combine(prepared33Folder,"verified.json")))
                  .RootElement.GetProperty("originalVersion").GetInt32()==33,
            $"installer switches schema-33 snapshot archive to the verified schema {PostgresRuntime.CurrentSchema} copy");
        var settings36=Settings.Load(prepared33);var secrets36=settings36.Secrets();
        await using(var pg36=new PostgresRuntime(prepared33,pgBin,settings36,secrets36))
        {
            await pg36.Start(requireExisting:true);
            await using(var db=AdminConnection(settings36,secrets36.Admin))
            {
                await db.OpenAsync();
                await using var command=new NpgsqlCommand(
                    "SELECT sha256,payload::text FROM archive.memory_preservation_snapshots WHERE id=$1",db);
                command.Parameters.AddWithValue(schema33.SnapshotId);
                await using var reader=await command.ExecuteReaderAsync();
                check(await reader.ReadAsync()&&reader.GetString(0)==schema33.StoredSha&&reader.GetString(1)==schema33.PayloadText,
                    "schema 33 → 36 preserves the application-created snapshot content and stored hash unchanged");
            }
            await pg36.StopVerified();NpgsqlConnection.ClearAllPools();
        }
        check(TreeDigest(schema33.Root)==schema33.TreeDigest&&
              File.ReadAllText(Path.Combine(schema33.Root,"schema.version")).Trim()=="33"&&
              !File.Exists(Path.Combine(schema33.Root,"instance.json")),
            "successful schema 33 upgrade leaves the original archive byte-for-byte unchanged on schema 33");

        // The other authentic origin: migration 33 copied a historical
        // PostgreSQL-text-hashed audit bundle into the schema-33 snapshot
        // table. It must also pass 33 → 36, and the owner round-trip must
        // verify it through the compatible check.
        var migrated33Root=Path.Combine(freshRoot,"schema33-migrated-archive");
        var migrated33=await CreateSchema33Migrated(migrated33Root,pgBin);
        check(migrated33.StoredSha==migrated33.PostgresSha&&migrated33.StoredSha!=migrated33.SerializerSha&&migrated33.ReadVerified,
            "schema-33 migration snapshot uses the historical PostgreSQL-text hash and the owner round-trip verifies it");
        var migrated33Target=Path.Combine(freshRoot,"schema33-migrated-app");
        WriteOldInstallation(migrated33Target,migrated33.Root);
        var installMigrated33=await RunInstaller(appFolder,host,migrated33Target,migrated33.Root,240);
        check(installMigrated33.Code==0,
            "installer upgrades schema 33 with a migration-33 historical PostgreSQL-text snapshot: "+installMigrated33.Output);
        var migrated33State=StorageLocation.Read<Installation>(migrated33Target+".alexish.json");
        var migrated33Prepared=migrated33State.Anchor??throw new InvalidDataException("Migrated schema-33 upgrade has no prepared anchor.");
        var migrated33Folder=Directory.GetParent(migrated33Prepared)?.FullName??throw new InvalidDataException();
        check(migrated33Prepared!=migrated33.Root&&
              File.ReadAllText(Path.Combine(migrated33Prepared,"schema.version")).Trim()==PostgresRuntime.CurrentSchema.ToString()&&
              File.Exists(Path.Combine(migrated33Folder,"verified.json"))&&
              JsonDocument.Parse(File.ReadAllText(Path.Combine(migrated33Folder,"verified.json")))
                  .RootElement.GetProperty("originalVersion").GetInt32()==33,
            $"installer switches the schema-33 historical snapshot archive to the verified schema {PostgresRuntime.CurrentSchema} copy");
        check(TreeDigest(migrated33.Root)==migrated33.TreeDigest&&
              File.ReadAllText(Path.Combine(migrated33.Root,"schema.version")).Trim()=="33"&&
              !File.Exists(Path.Combine(migrated33.Root,"instance.json")),
            "successful historical-snapshot schema 33 upgrade leaves the original archive byte-for-byte unchanged on schema 33");

        // Negative control on the same authentic schema-33 origin: alter the
        // snapshot payload without touching its stored SHA-256. Both supported
        // historical hash algorithms must reject it before any switch.
        var tampered33Root=Path.Combine(freshRoot,"schema33-tampered-archive");
        var tampered33=await CreateSchema33Preserved(tampered33Root,pgBin);
        var tamperSettings=Settings.Load(tampered33Root);var tamperSecrets=tamperSettings.Secrets();
        await using(var pgTamper=new PostgresRuntime(tampered33Root,pgBin,tamperSettings,tamperSecrets){SchemaCeiling=33})
        {
            await pgTamper.Start(requireExisting:true);
            await using(var db=AdminConnection(tamperSettings,tamperSecrets.Admin))
            {
                await db.OpenAsync();
                await using var command=new NpgsqlCommand("""
                    UPDATE archive.memory_preservation_snapshots
                    SET payload=jsonb_set(payload,'{record,text}',to_jsonb($1::text))
                    WHERE id=$2
                    """,db);
                command.Parameters.AddWithValue("tampered schema-33 memory content");
                command.Parameters.AddWithValue(tampered33.SnapshotId);
                if(await command.ExecuteNonQueryAsync()!=1)throw new InvalidDataException("Tampered schema-33 snapshot was not found.");
            }
            await pgTamper.StopVerified();NpgsqlConnection.ClearAllPools();
        }
        var tampered33Tree=TreeDigest(tampered33Root);
        var tampered33Target=Path.Combine(freshRoot,"schema33-tampered-app");
        WriteOldInstallation(tampered33Target,tampered33Root);
        var tampered33State=tampered33Target+".alexish.json";
        var tampered33StateBefore=File.ReadAllText(tampered33State);
        var tampered33ProgramBefore=TreeDigest(tampered33Target);
        var tampered33Attempt=await RunInstaller(appFolder,host,tampered33Target,tampered33Root,240);
        check(tampered33Attempt.Code!=0,
            "installer rejects a schema-33 snapshot whose content was altered: "+tampered33Attempt.Output);
        using(var refusal=JsonDocument.Parse(File.ReadAllText(tampered33Target+".alexish.json.status")))
        {
            var message=refusal.RootElement.GetProperty("message").GetString()!;
            check(refusal.RootElement.GetProperty("failed").GetBoolean()&&
                  message.Contains("Сохранение памяти остановлено",StringComparison.Ordinal)&&
                  message.Contains("не совпадают со своими SHA-256",StringComparison.Ordinal),
                "tampered schema-33 snapshot is rejected with a clear memory-preservation hash diagnosis: "+message);
        }
        check(File.ReadAllText(tampered33State)==tampered33StateBefore&&
              TreeDigest(tampered33Target)==tampered33ProgramBefore&&
              !Directory.EnumerateDirectories(freshRoot,Path.GetFileName(tampered33Target)+".previous-*",
                  SearchOption.TopDirectoryOnly).Any(),
            "rejected schema-33 upgrade keeps the installed program and pointer unchanged");
        check(TreeDigest(tampered33Root)==tampered33Tree&&
              File.ReadAllText(Path.Combine(tampered33Root,"schema.version")).Trim()=="33"&&
              !File.Exists(Path.Combine(tampered33Root,"instance.json")),
            "rejected schema-33 upgrade leaves the source archive byte-for-byte unchanged on schema 33");
    }
}
