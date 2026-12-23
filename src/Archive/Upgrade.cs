using Npgsql;
using NpgsqlTypes;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Alexish.Archive;

// A prepared archive is independent of the old one. No app, HTTP listener,
// model worker, watcher or retention policy runs on either database here.
internal sealed class Upgrade(string binaries,WorkspaceOperations.Operation progress)
{
    internal string? Backup {get;private set;}
    internal int OriginalVersion {get;private set;}
    internal int Tables {get;private set;}
    internal long Rows {get;private set;}
    private sealed record Table(string Name,string Columns,long Count,string Digest);
    private sealed record AuditGroup(long Count,string Digest);
    private sealed record AuditBaseline(AuditGroup Identity,long[] OrdinaryIds,AuditGroup Ordinary,
        long[] OtherIds,AuditGroup Other,long[] ValidIds,AuditGroup Valid,AuditGroup ValidContents,AuditGroup Snapshots);
    private sealed record DerivedDates(string Table,string Columns,long Count,string Digest);
    private readonly List<Table> baseline=[];
    private readonly List<DerivedDates> derivedDates=[];
    private AuditBaseline? auditBaseline;
    private string? sequence;
    internal static void Capacity(long available,long bytes)
    {
        // Space for an offline copy, a complete dump and assets, temporary
        // indexes, rewritten relations and WAL. The old archive stays in place.
        if(available<checked(4*bytes+(2L<<30)))
            throw new InvalidOperationException("Недостаточно места для копии, индексов и журнала PostgreSQL. / Not enough disk space for a safe upgrade.");
    }
    internal static string PrivateDirectory(string parent)
    {
        var path=Path.Combine(parent,"Archive-"+Guid.NewGuid().ToString("N")[..12]);
        if(Path.Exists(path))throw new IOException();
        CreatePrivate(path);
        return path;
    }
    internal static void CreatePrivate(string path)
    {
        var acl=new DirectorySecurity();
        acl.SetAccessRuleProtection(true,false);
        using var owner=WindowsIdentity.GetCurrent();
        foreach(var sid in new[]{owner.User!,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null)})
            acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        new DirectoryInfo(path).Create(acl);
    }
    internal static string Existing(string requested,bool starting=false)
    {
        var path=ExportWatch.Local(requested);
        var anchor=ExportWatch.Local(StorageLocation.AnchorFor(path));
        var active=ExportWatch.Local(StorageLocation.ActiveRoot(anchor));
        StorageLocation.EnsureExistingArchive(anchor,active);
        if(!path.Equals(anchor,StringComparison.OrdinalIgnoreCase)&&!path.Equals(active,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Выбрана прежняя копия хранилища. / This is an inactive storage folder.");
        var storage=new StorageLocation(anchor);
        if(!starting&&storage.StartupSwitch()!=null || !Directory.Exists(Path.Combine(active,"blobs")) ||
            File.ReadAllText(Path.Combine(active,"database","PG_VERSION")).Trim()!="18")
            throw new InvalidDataException("Требуется завершённое хранилище PostgreSQL 18. / A complete PostgreSQL 18 archive is required.");
        return anchor;
    }

    // The parked database must have remained offline. In particular a newer
    // cluster must never be handed to the previous executable on rollback.
    internal static string Stamp(string anchor)
    {
        var root=StorageLocation.ActiveRoot(anchor);
        if(File.Exists(Path.Combine(root,"database","postmaster.pid")))throw new IOException();
        using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        hash.AppendData(System.Text.Encoding.UTF8.GetBytes(root));
        foreach(var file in new[]{"settings.json",Path.Combine("database","global","pg_control")})
            hash.AppendData(File.ReadAllBytes(Path.Combine(root,file)));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static long Inventory(string root)
    {
        var folders=new Stack<DirectoryInfo>();
        folders.Push(new DirectoryInfo(root));
        long bytes=0;
        while(folders.TryPop(out var dir))
            foreach(var entry in dir.EnumerateFileSystemInfos())
            {
                if((entry.Attributes & FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Ссылки в хранилище не поддерживаются. / Storage cannot contain links.");
                if(entry is DirectoryInfo child)folders.Push(child);
                else bytes=checked(bytes+((FileInfo)entry).Length);
            }
        return bytes;
    }

    internal async Task<string> Prepare(string requested)
    {
        progress.Report("preparing");
        var anchor=Existing(requested);
        var active=StorageLocation.ActiveRoot(anchor);
        var database=Path.Combine(active,"database");
        if(File.Exists(Path.Combine(database,"postmaster.pid")))
            throw new InvalidOperationException("Заверши работу архива через трей. / Exit the archive from its tray icon.");
        var parent=Path.GetDirectoryName(active)!;
        var drive=new DriveInfo(Path.GetPathRoot(active)!);
        var size=Inventory(active);
        Capacity(drive.AvailableFreeSpace,size);
        var settings=Settings.Load(active);
        _=settings.Secrets();
        var folder=PrivateDirectory(parent);
        var candidate=Path.Combine(folder,"data");
        var backupRoot=Path.Combine(folder,"recovery");
        var stamp=File.GetLastWriteTimeUtc(Path.Combine(database,"global","pg_control"));
        var options=File.GetLastWriteTimeUtc(Path.Combine(active,"settings.json"));
        void Unchanged()
        {
            if(File.Exists(Path.Combine(database,"postmaster.pid")) ||
                StorageLocation.ActiveRoot(anchor)!=active || stamp!=File.GetLastWriteTimeUtc(Path.Combine(database,"global","pg_control")) ||
                options!=File.GetLastWriteTimeUtc(Path.Combine(active,"settings.json")))
                throw new IOException("Во время копирования архив изменён. / Archive changed while preparing the copy.");
        }
        await new StorageLocation(anchor).CopyArchive(active,candidate,binaries,progress,async temp=>{
            Unchanged();
            var isolated=Settings.Load(temp);
            PostgresRuntime? runtime=null;
            runtime=new PostgresRuntime(temp,binaries,isolated,isolated.Secrets()){
                BeforeMigration=async (db,version)=>{
                    if(version is <6 or >PostgresRuntime.CurrentSchema)throw new InvalidDataException("Unsupported archive version");
                    await ValidateMemoryPreservation(db,version);
                    OriginalVersion=version;
                    progress.Report("snapshot");
                    await Capture(db);
                    await using var store=new ArchiveStore(runtime!,temp);
                    var backups=new Backups(runtime!,store,isolated,new Health(),new WorkspacePreferences(temp));
                    // Use the existing complete backup, with no pruning and no SFTP.
                    Backup=await backups.Copy(backupRoot,progress);
                    progress.Report("verifyBackup");
                    var manifest=await BackupManifest.Read(Backup);
                    long total=manifest.Contents().Sum(f=>f.Size),done=0;
                    foreach(var f in manifest.Contents()){
                        await f.Verify(Backup);
                        progress.Report("verifyBackup",done+=f.Size,total);
                    }
                    Unchanged();
                    if(drive.AvailableFreeSpace<checked(2*size+(1L<<30)))
                        throw new IOException("Недостаточно места для индексов. / Insufficient space for indexes.");
                },
                Applying=v=>progress.Report((v==24 || v==25?"index":"migration")+v),
                AfterMigration=Verify
            };
            await using var pg=runtime;
            progress.Report("checkDatabase");
            await pg.Start(requireExisting:true);
            await using(var store=new ArchiveStore(pg,temp))
            {
                var files=await store.WorkspaceVerifyFiles(default,(done,total)=>progress.Report("verifying",done,total));
                if(files.GetProperty("damaged").GetInt32()!=0||files.GetProperty("missing").GetInt32()!=0)
                    throw new InvalidDataException("Повреждены оригиналы. / Original file verification failed.");
            }
            await pg.StopVerified();
            Unchanged();
        });
        Unchanged();
        StorageLocation.Write(Path.Combine(folder,"verified.json"),new {OriginalVersion,Tables,Rows,Backup,Schema=PostgresRuntime.CurrentSchema});
        return candidate;
    }

    private static async Task<string> Scalar(NpgsqlConnection db,string sql)
        =>(string)(await new NpgsqlCommand(sql,db){CommandTimeout=1800}.ExecuteScalarAsync()??throw new InvalidDataException());
    private static async Task<(long Count,string Digest)> DigestRows(NpgsqlConnection db,string sql)
    {
        var query=$"""
            SELECT count(*)::text,coalesce(encode(sha256(string_agg(h,''::bytea ORDER BY h)),'hex'),'')
            FROM (SELECT sha256(convert_to(to_jsonb(original)::text,'UTF8')) h FROM ({sql}) original) hashes
            """;
        await using var reader=await new NpgsqlCommand(query,db){CommandTimeout=1800}.ExecuteReaderAsync();
        if(!await reader.ReadAsync())throw new InvalidDataException();
        return (long.Parse(reader.GetString(0)),reader.GetString(1));
    }
    private static async Task<(long Count,string Digest)> DigestRowsWithIds(NpgsqlConnection db,string sql,long[] ids)
    {
        var query=$"""
            SELECT count(*)::text,coalesce(encode(sha256(string_agg(h,''::bytea ORDER BY h)),'hex'),'')
            FROM (SELECT sha256(convert_to(to_jsonb(original)::text,'UTF8')) h FROM ({sql}) original) hashes
            """;
        await using var command=new NpgsqlCommand(query,db){CommandTimeout=1800};
        command.Parameters.Add(new NpgsqlParameter("ids",NpgsqlDbType.Array|NpgsqlDbType.Bigint){Value=ids});
        await using var reader=await command.ExecuteReaderAsync();
        if(!await reader.ReadAsync())throw new InvalidDataException();
        return (long.Parse(reader.GetString(0)),reader.GetString(1));
    }
    private static async Task<long> ScalarWithIds(NpgsqlConnection db,string sql,long[] ids)
    {
        await using var command=new NpgsqlCommand(sql,db){CommandTimeout=1800};
        command.Parameters.Add(new NpgsqlParameter("ids",NpgsqlDbType.Array|NpgsqlDbType.Bigint){Value=ids});
        return long.Parse((string)(await command.ExecuteScalarAsync()??throw new InvalidDataException()));
    }
    private static Task<(long Count,string Digest)> DigestRows(NpgsqlConnection db,string name,string columns)
        =>DigestRows(db,$"SELECT {columns} FROM archive.{name}");
    private static async Task<Table> ReadTable(NpgsqlConnection db,string name,string columns)
    {
        // Identifiers come from quote_ident(pg_catalog). Generated search
        // vectors and other derived values are never part of a projection.
        var (count,digest)=await DigestRows(db,name,columns);
        return new Table(name,columns,count,digest);
    }
    private static string ReplaceColumns(string columns,params (string Column,string Expression)[] replacements)
    {
        var parts=columns.Split(',');
        foreach(var (column,expression) in replacements)
        {
            var found=false;
            for(var i=0;i<parts.Length;i++)
                if(parts[i]==column){parts[i]=expression;found=true;}
            if(!found)throw new InvalidDataException("Версия архива не соответствует ожидаемой схеме контрольной сверки.");
        }
        return string.Join(",",parts);
    }
    private static string ReplaceColumn(string columns,string column,string expression)
        =>ReplaceColumns(columns,(column,expression));
    private const string Sequence="SELECT last_value::text||':'||is_called::text FROM archive.audit_id_seq";
    private async Task Capture(NpgsqlConnection db)
    {
        var plan=new List<(string Name,string Columns)>();
        await using(var r=await new NpgsqlCommand("""
            SELECT quote_ident(c.relname),string_agg(quote_ident(a.attname),',' ORDER BY a.attnum)
            FROM pg_catalog.pg_class c JOIN pg_catalog.pg_attribute a ON c.oid=a.attrelid
            WHERE c.relnamespace='archive'::regnamespace AND c.relkind='r' AND a.attnum>0 AND NOT a.attisdropped
                AND a.attgenerated='' GROUP BY c.relname ORDER BY c.relname
            """,db).ExecuteReaderAsync())
            while(await r.ReadAsync())plan.Add((r.GetString(0),r.GetString(1)));
        foreach(var (name,fields) in plan)
        {
            var columns=fields;
            if(OriginalVersion<13 && name=="model_jobs")
                columns=string.Join(",",fields.Split(',').Where(f=>f is not ("state" or "error")));
            if(name=="audit"&&OriginalVersion<33)
            {
                auditBaseline=await CaptureAudit(db);
                continue;
            }
            var capture=columns;
            var verify=columns;
            if(OriginalVersion<31&&name=="chats"&&columns.Split(',').Contains("source_updated_at"))
            {
                // Migration 31 clears only the legacy chat value that was
                // exactly the proxy computed from message/event activity.
                // Hash what that row must look like after the sanctioned
                // conversion, then compare it with the real post-migration
                // value (without applying the same projection twice).
                capture=ReplaceColumn(columns,"source_updated_at","""
                    CASE WHEN chats.source_updated_at IS NOT NULL AND chats.source_updated_at=GREATEST(
                        (SELECT max(m.source_time) FROM archive.messages m WHERE m.chat_id=chats.id),
                        (SELECT max(e.source_time) FROM archive.events e WHERE e.chat_id=chats.id))
                    THEN NULL ELSE chats.source_updated_at END AS source_updated_at
                    """);
            }
            if(OriginalVersion<31&&name=="attachments"&&columns.Split(',').Contains("source_time"))
            {
                // Migration 31 moves the known related-message date out of
                // the mislabelled source_time into linked_message_time and
                // clears the old column. The expected baseline projection
                // contains that exact move; verification hashes the real new
                // columns, so loss or a different target value still fails.
                capture=ReplaceColumn(columns,"source_time",
                    "NULL::timestamptz AS source_time,attachments.source_time AS linked_message_time");
                verify=ReplaceColumn(columns,"source_time","source_time,linked_message_time");
            }
            if(OriginalVersion<35&&name=="events"&&columns.Split(',').Contains("source_created_at")
                &&columns.Split(',').Contains("archive_added_at"))
            {
                // Migration 35 fills the explicit date columns of technical
                // events created through record_event_version while those
                // columns were not yet populated. A known legacy date may be
                // copied once; an already explicit value is not replaced.
                capture=ReplaceColumns(columns,
                    ("source_created_at","coalesce(events.source_created_at,events.source_time) AS source_created_at"),
                    ("archive_added_at","coalesce(events.archive_added_at,events.received_at) AS archive_added_at"));
            }
            var row=await ReadTable(db,name,capture);
            if(capture!=columns)
                row=row with {Columns=verify};
            baseline.Add(row);
            Rows+=row.Count;
            progress.Report("snapshot",baseline.Count,plan.Count);
        }
        if(OriginalVersion<31)await CaptureDerivedDates(db);
        Tables=plan.Count;
        sequence=await Scalar(db,Sequence);
    }

    private sealed record MemoryBundleRow(long Id,string? RecordId,string? ShaType,string? Declared,string DataText);
    private static InvalidDataException MemoryPreservationError(string detail)
        =>new("Сохранение памяти остановлено: "+detail+" / Memory preservation validation failed.");
    private static bool IsLowerSha256(string? value)
        =>value is {Length:64}&&value.All(ch=>ch is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static async Task ValidateMemoryPreservation(NpgsqlConnection db,int version)
    {
        if(version<33)await ValidateAuditMemoryBundles(db);
        else await ValidateExistingMemorySnapshots(db);
    }
    private static async Task ValidateAuditMemoryBundles(NpgsqlConnection db)
    {
        // Migration 33 silently keeps the first snapshot for equal
        // (record_id,sha256) and rewrites ALL matching audit rows to its id.
        // A stale/wrong declared hash must not turn different memory bundles
        // into one. Validate actual JSONB content and its real SHA-256 before
        // any migration, so refusal happens before the program/archive switch.
        var rows=new List<MemoryBundleRow>();
        await using(var command=new NpgsqlCommand("""
            SELECT a.id,
                (CASE WHEN coalesce(a.payload->>'recordId','')<>'' AND pg_input_is_valid(a.payload->>'recordId','uuid')
                      THEN (a.payload->>'recordId')::uuid ELSE a.target END)::text,
                jsonb_typeof(a.payload->'sha256'),
                a.payload->>'sha256',
                (a.payload->'data')::text
            FROM archive.audit a
            WHERE (a.action='memory-merge-preserve') IS TRUE
              AND (jsonb_typeof(a.payload)='object') IS TRUE
              AND (a.payload ? 'data') IS TRUE
              AND (jsonb_typeof(a.payload->'data')='object') IS TRUE
            ORDER BY a.id
            """,db){CommandTimeout=1800})
        await using(var reader=await command.ExecuteReaderAsync())
        {
            while(await reader.ReadAsync())
                rows.Add(new(reader.GetInt64(0),reader.IsDBNull(1)?null:reader.GetString(1),
                    reader.IsDBNull(2)?null:reader.GetString(2),reader.IsDBNull(3)?null:reader.GetString(3),
                    reader.GetString(4)));
        }
        // Detect a content conflict inside every declared (record_id,sha256)
        // group first: it is the most useful diagnostic for a stale hash.
        var firstByClaim=new Dictionary<(string? RecordId,string Declared),MemoryBundleRow>();
        foreach(var row in rows.Where(row=>row.ShaType=="string"))
        {
            var key=(row.RecordId,row.Declared??"");
            if(firstByClaim.TryGetValue(key,out var first))
            {
                if(!string.Equals(first.DataText,row.DataText,StringComparison.Ordinal))
                    throw MemoryPreservationError(
                        $"записи аудита {first.Id} и {row.Id} для memory record '{row.RecordId??"<missing>"}' "+
                        $"заявляют один sha256 '{row.Declared}', но их фактические JSONB-данные различаются. "+
                        $"/ audit rows {first.Id} and {row.Id} claim the same sha256 '{row.Declared}' but contain different memory bundle JSON.");
            }
            else firstByClaim.Add(key,row);
        }
        foreach(var row in rows)
        {
            // Missing or JSON null sha256 is the previously accepted malformed
            // shape: not a preservation bundle, its data key is scrubbed only.
            if(row.ShaType is null or "null")continue;
            if(row.ShaType!="string"||!IsLowerSha256(row.Declared))
                throw MemoryPreservationError(
                    $"запись аудита {row.Id} содержит memory bundle с некорректным заявленным sha256. "+
                    $"/ audit row {row.Id} has an invalid declared sha256 for its memory bundle.");
            if(row.RecordId is null)
                throw MemoryPreservationError(
                    $"запись аудита {row.Id} содержит memory bundle без recordId и target. "+
                    $"/ audit row {row.Id} has a memory bundle without recordId or target.");
            var actual=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(row.DataText)));
            if(!string.Equals(actual,row.Declared,StringComparison.Ordinal))
                throw MemoryPreservationError(
                    $"запись аудита {row.Id} заявляет sha256 '{row.Declared}', но фактический SHA-256 её содержимого '{actual}'. "+
                    $"/ audit row {row.Id} declares sha256 '{row.Declared}' but actual content SHA-256 is '{actual}'.");
        }
    }
    private static async Task ValidateExistingMemorySnapshots(NpgsqlConnection db)
    {
        var broken=new List<string>();
        await using(var command=new NpgsqlCommand("""
            SELECT id,sha256,payload::text
            FROM archive.memory_preservation_snapshots ORDER BY id
            """,db){CommandTimeout=1800})
        await using(var reader=await command.ExecuteReaderAsync())
        {
            while(await reader.ReadAsync())
            {
                var id=reader.GetInt64(0);
                var declared=reader.IsDBNull(1)?null:reader.GetString(1);
                using var document=JsonDocument.Parse(reader.GetString(2));
                var payload=document.RootElement.Clone();
                if(!ArchiveStore.PreservationStoredHashMatches(payload,declared))
                {
                    var actual=ArchiveStore.PreservationActualHashes(payload);
                    broken.Add($"{id} (declared '{declared}', PostgreSQL '{actual.PostgresText}', "+
                        $"System.Text.Json '{actual.SerializerText}')");
                }
            }
        }
        if(broken.Count>0)
            throw MemoryPreservationError(
                "сохранённые снимки памяти не совпадают со своими SHA-256: "+string.Join(", ",broken)+". "+
                "/ stored memory preservation snapshots do not match their SHA-256.");
    }

    private async Task CaptureDerivedDates(NpgsqlConnection db)
    {
        // Schema 28 messages/events do not have the explicit date columns yet.
        // Record the digest those columns must have after migration 31/35,
        // keyed by the preserved row id, and compare actual new columns later.
        // The temporary helper mirrors the exception-safe parser of migration
        // 31 without changing the permanent schema or connection state.
        await new NpgsqlCommand("""
            CREATE OR REPLACE FUNCTION pg_temp._upgrade_verify_time(value jsonb) RETURNS timestamptz
            LANGUAGE plpgsql IMMUTABLE SET search_path=pg_catalog AS $$
            DECLARE parsed timestamptz;
            BEGIN
                IF value IS NULL THEN RETURN NULL; END IF;
                IF jsonb_typeof(value)='number' THEN
                    BEGIN
                        RETURN to_timestamp((value #>> '{}')::double precision);
                    EXCEPTION WHEN others THEN RETURN NULL; END;
                END IF;
                IF jsonb_typeof(value)='string' THEN
                    BEGIN
                        RETURN (value #>> '{}')::timestamptz;
                    EXCEPTION WHEN others THEN RETURN NULL; END;
                END IF;
                RETURN NULL;
            END $$;
            """,db).ExecuteNonQueryAsync();
        try
        {
            var messages=await DigestRows(db,"""
                SELECT m.id,
                    m.source_time AS source_created_at,
                    CASE WHEN jsonb_typeof(m.raw)='object' THEN coalesce(
                        pg_temp._upgrade_verify_time(m.raw->'updated_at'),
                        pg_temp._upgrade_verify_time(m.raw->'update_time'),
                        pg_temp._upgrade_verify_time(m.raw->'updatedAt')) ELSE NULL::timestamptz END AS source_updated_at,
                    CASE WHEN jsonb_typeof(m.raw)='object' THEN coalesce(
                        pg_temp._upgrade_verify_time(m.raw->'exported_at'),
                        pg_temp._upgrade_verify_time(m.raw->'export_date'),
                        pg_temp._upgrade_verify_time(m.raw->'export_time')) ELSE NULL::timestamptz END AS exported_at,
                    m.received_at AS archive_added_at,
                    (SELECT max(e.created_at) FROM archive.message_edits e WHERE e.message_id=m.id) AS archive_modified_at
                FROM archive.messages m
                """);
            derivedDates.Add(new("messages",
                "id,source_created_at,source_updated_at,exported_at,archive_added_at,archive_modified_at",
                messages.Count,messages.Digest));
            var eventModified=OriginalVersion>=30
                ?"(SELECT max(v.created_at) FROM archive.event_versions v WHERE v.event_id=e.id)"
                :"NULL::timestamptz";
            var events=await DigestRows(db,$"""
                SELECT e.id,
                    e.source_time AS source_created_at,
                    NULL::timestamptz AS source_updated_at,
                    NULL::timestamptz AS exported_at,
                    e.received_at AS archive_added_at,
                    {eventModified} AS archive_modified_at
                FROM archive.events e
                """);
            derivedDates.Add(new("events",
                "id,source_created_at,source_updated_at,exported_at,archive_added_at,archive_modified_at",
                events.Count,events.Digest));
        }
        finally
        {
            await new NpgsqlCommand("DROP FUNCTION IF EXISTS pg_temp._upgrade_verify_time(jsonb)",db).ExecuteNonQueryAsync();
        }
    }

    private async Task<AuditBaseline> CaptureAudit(NpgsqlConnection db)
    {
        // Migration 33 is an approved metadata conversion for audit rows that
        // carried a complete memory preservation bundle. Classify every row
        // exactly once with explicit boolean IS TRUE / IS NOT TRUE and keep
        // that membership in a connection-local temporary table. SQL NULL from
        // a missing payload field can then never drop a row from both groups,
        // and a pre-existing metadata-shaped row remains in its original class.
        // The independent identity digest covers count and the complete id set.
        var identity=await DigestRows(db,"SELECT id FROM archive.audit");
        await new NpgsqlCommand("""
            CREATE TEMP TABLE IF NOT EXISTS pg_temp._upgrade_audit_baseline(
                id bigint PRIMARY KEY,class smallint NOT NULL) ON COMMIT PRESERVE ROWS;
            TRUNCATE pg_temp._upgrade_audit_baseline;
            INSERT INTO pg_temp._upgrade_audit_baseline(id,class)
            SELECT a.id,
                CASE
                    WHEN (a.action='memory-merge-preserve') IS NOT TRUE THEN 0
                    WHEN (jsonb_typeof(a.payload)='object' AND a.payload ? 'data'
                          AND jsonb_typeof(a.payload->'data')='object'
                          AND coalesce(a.payload->>'sha256','') ~ '^[a-f0-9]{64}$'
                          AND (CASE WHEN coalesce(a.payload->>'recordId','')<>''
                                         AND pg_input_is_valid(a.payload->>'recordId','uuid')
                                    THEN (a.payload->>'recordId')::uuid ELSE a.target END) IS NOT NULL) IS TRUE THEN 1
                    ELSE 2
                END
            FROM archive.audit a
            """,db).ExecuteNonQueryAsync();
        var ordinary=await DigestRows(db,"""
            SELECT a.id,a.action,a.target,a.payload,a.created_at
            FROM archive.audit a JOIN pg_temp._upgrade_audit_baseline b ON b.id=a.id
            WHERE b.class=0
            """);
        var valid=await DigestRows(db,"""
            WITH candidates AS (
                SELECT a.id,a.action,a.target,a.created_at,a.payload,
                    CASE WHEN coalesce(a.payload->>'recordId','')<>'' AND pg_input_is_valid(a.payload->>'recordId','uuid')
                         THEN (a.payload->>'recordId')::uuid ELSE a.target END AS record_id
                FROM archive.audit a JOIN pg_temp._upgrade_audit_baseline b ON b.id=a.id
                WHERE b.class=1
            )
            SELECT id,action,target,created_at,
                jsonb_build_object(
                    'version',coalesce(nullif(payload->>'version',''),'memory-preservation-v1'),
                    'recordId',record_id,'sha256',payload->>'sha256','metadataOnly',true) AS payload
            FROM candidates
            """);
        var other=await DigestRows(db,"""
            SELECT a.id,a.action,a.target,a.created_at,
                CASE WHEN a.payload ? 'data' THEN a.payload - 'data' ELSE a.payload END AS payload
            FROM archive.audit a JOIN pg_temp._upgrade_audit_baseline b ON b.id=a.id
            WHERE b.class=2
            """);
        var validContents=await DigestRows(db,"""
            SELECT a.id,encode(sha256(convert_to((a.payload->'data')::text,'UTF8')),'hex') AS content_sha256
            FROM archive.audit a JOIN pg_temp._upgrade_audit_baseline b ON b.id=a.id
            WHERE b.class=1
            """);
        var snapshots=await DigestRows(db,"""
            WITH candidates AS (
                SELECT CASE WHEN coalesce(a.payload->>'recordId','')<>'' AND pg_input_is_valid(a.payload->>'recordId','uuid')
                            THEN (a.payload->>'recordId')::uuid ELSE a.target END AS record_id,
                    a.payload->>'sha256' AS sha256,a.payload->'data' AS payload,a.created_at,a.id
                FROM archive.audit a JOIN pg_temp._upgrade_audit_baseline b ON b.id=a.id
                WHERE b.class=1
            ), valid AS (SELECT * FROM candidates WHERE record_id IS NOT NULL),
            firsts AS (
                SELECT DISTINCT ON (record_id,sha256) record_id,sha256,payload,created_at
                FROM valid ORDER BY record_id,sha256,created_at,id
            )
            SELECT record_id,sha256,payload,created_at FROM firsts
            """);
        var ordinaryIds=new List<long>();var otherIds=new List<long>();var validIds=new List<long>();
        await using(var membership=await new NpgsqlCommand(
            "SELECT id,class FROM pg_temp._upgrade_audit_baseline ORDER BY id",db).ExecuteReaderAsync())
        {
            while(await membership.ReadAsync())
            {
                var rowId=membership.GetInt64(0);
                switch(membership.GetInt16(1))
                {
                    case 0: ordinaryIds.Add(rowId);break;
                    case 1: validIds.Add(rowId);break;
                    default: otherIds.Add(rowId);break;
                }
            }
        }
        if(ordinary.Count+valid.Count+other.Count!=identity.Count||
           ordinaryIds.Count!=ordinary.Count||validIds.Count!=valid.Count||otherIds.Count!=other.Count)
            throw new InvalidDataException("Не удалось однозначно классифицировать строки аудита до миграции.");
        Rows+=identity.Count;
        return new(new(identity.Count,identity.Digest),ordinaryIds.ToArray(),new(ordinary.Count,ordinary.Digest),
            otherIds.ToArray(),new(other.Count,other.Digest),validIds.ToArray(),new(valid.Count,valid.Digest),
            new(validContents.Count,validContents.Digest),new(snapshots.Count,snapshots.Digest));
    }

    private async Task VerifyAudit(NpgsqlConnection db)
    {
        var expected=auditBaseline??throw new InvalidDataException();
        async Task Same((long Count,string Digest) actual,AuditGroup wanted,string part)
        {
            if(actual.Count!=wanted.Count||actual.Digest!=wanted.Digest)
                throw new InvalidDataException("Данные после миграции отличаются. / Migrated content does not match: audit "+part+".");
        }
        // First compare the complete row set independently of every group
        // predicate. A row can never disappear from both classification
        // queries, and an added row cannot be hidden by a NULL boolean.
        await Same(await DigestRows(db,"SELECT id FROM archive.audit"),expected.Identity,"identity set");
        var ordinary=await DigestRowsWithIds(db,"""
            SELECT a.id,a.action,a.target,a.payload,a.created_at
            FROM archive.audit a JOIN unnest(@ids::bigint[]) b(id) ON b.id=a.id
            """,expected.OrdinaryIds);
        var valid=await DigestRowsWithIds(db,"""
            SELECT a.id,a.action,a.target,a.created_at,a.payload - 'snapshotId' AS payload
            FROM archive.audit a JOIN unnest(@ids::bigint[]) b(id) ON b.id=a.id
            """,expected.ValidIds);
        var other=await DigestRowsWithIds(db,"""
            SELECT a.id,a.action,a.target,a.created_at,a.payload
            FROM archive.audit a JOIN unnest(@ids::bigint[]) b(id) ON b.id=a.id
            """,expected.OtherIds);
        await Same(ordinary,expected.Ordinary,"ordinary rows");
        await Same(valid,expected.Valid,"preserved bundle metadata");
        await Same(other,expected.Other,"other memory audit rows");
        var snapshotContents=await DigestRowsWithIds(db,"""
            WITH links AS (
                SELECT a.id,
                    CASE WHEN jsonb_typeof(a.payload->'snapshotId')='number'
                               AND pg_input_is_valid(a.payload->>'snapshotId','bigint')
                         THEN (a.payload->>'snapshotId')::bigint ELSE NULL END AS snapshot_id
                FROM archive.audit a JOIN unnest(@ids::bigint[]) b(id) ON b.id=a.id
            )
            SELECT l.id,encode(sha256(convert_to((s.payload)::text,'UTF8')),'hex') AS content_sha256
            FROM links l JOIN archive.memory_preservation_snapshots s ON s.id=l.snapshot_id
            """,expected.ValidIds);
        await Same(snapshotContents,expected.ValidContents,"preserved bundle contents");
        if(ordinary.Item1+valid.Item1+other.Item1!=expected.Identity.Count)
            throw new InvalidDataException("Данные после миграции отличаются. / Migrated content does not match: audit classification.");
        await Same(await DigestRows(db,"""
            SELECT record_id,sha256,payload,created_at FROM archive.memory_preservation_snapshots
            """),expected.Snapshots,"preservation snapshots");
        var badSnapshotHashes=await Scalar(db,"""
            SELECT count(*)::text FROM archive.memory_preservation_snapshots
            WHERE sha256 IS NULL OR sha256 !~ '^[a-f0-9]{64}$'
               OR encode(sha256(convert_to((payload)::text,'UTF8')),'hex')<>sha256
            """);
        if(badSnapshotHashes!="0")
            throw new InvalidDataException("Данные после миграции отличаются. / Migrated content does not match: memory snapshot content hashes.");
        var broken=await ScalarWithIds(db,"""
            SELECT count(*)::text FROM archive.audit a JOIN unnest(@ids::bigint[]) b(id) ON b.id=a.id
            WHERE NOT EXISTS (
                  SELECT 1 FROM archive.memory_preservation_snapshots s
                  WHERE s.id=CASE WHEN jsonb_typeof(a.payload->'snapshotId')='number'
                                           AND pg_input_is_valid(a.payload->>'snapshotId','bigint')
                                  THEN (a.payload->>'snapshotId')::bigint ELSE NULL END
                    AND s.record_id::text=a.payload->>'recordId'
                    AND s.sha256=a.payload->>'sha256')
            """,expected.ValidIds);
        if(broken!=0)throw new InvalidDataException("Данные после миграции отличаются. / Migrated content does not match: audit snapshot links.");
    }

    private async Task VerifyDerivedDates(NpgsqlConnection db)
    {
        foreach(var expected in derivedDates)
        {
            var actual=await DigestRows(db,$"SELECT {expected.Columns} FROM archive.{expected.Table}");
            if(actual.Count!=expected.Count||actual.Digest!=expected.Digest)
                throw new InvalidDataException("Данные после миграции отличаются. / Migrated content does not match: "+expected.Table+" new dates.");
        }
    }

    private async Task Verify(NpgsqlConnection db)
    {
        int n=0;
        foreach(var table in baseline)
        {
            progress.Report("compare",n++,Tables);
            if(await ReadTable(db,table.Name,table.Columns)!=table)
                throw new InvalidDataException("Данные после миграции отличаются. / Migrated content does not match.");
        }
        if(auditBaseline is not null)await VerifyAudit(db);
        await VerifyDerivedDates(db);
        if(await Scalar(db,Sequence)!=sequence || await Scalar(db,$"""
            SELECT CASE WHEN (SELECT count(*) FROM public.archive_migrations)={PostgresRuntime.CurrentSchema} AND
                NOT EXISTS(SELECT FROM pg_index i JOIN pg_class c ON c.oid=i.indrelid
                    WHERE c.relnamespace='archive'::regnamespace AND NOT (i.indisvalid AND i.indisready)) AND
                NOT EXISTS(SELECT FROM pg_constraint WHERE connamespace='archive'::regnamespace AND NOT convalidated) AND
                NOT EXISTS(SELECT FROM pg_roles WHERE rolname IN ('archive_human','archive_agent','archive_collector')
                    AND (rolsuper OR rolbypassrls OR rolcreatedb OR rolcreaterole)) AND
                NOT EXISTS(SELECT FROM pg_class WHERE relnamespace='archive'::regnamespace AND relkind='r'
                    AND relname IN ('chats','messages','profile_records','attachments','import_heads','import_conflicts')
                    AND NOT (relrowsecurity AND relforcerowsecurity))
                THEN 'ok' ELSE 'error' END
            """)!="ok")throw new InvalidDataException("Проверка базы не пройдена. / Database verification failed.");
    }
}
