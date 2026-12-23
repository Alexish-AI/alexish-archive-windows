using System.Text.Json;

namespace Alexish.Archive;

internal sealed record WizardJobEdit(Guid ModelId,string Task,bool Confirmed,string? ReviewStamp);

public sealed partial class ArchiveStore
{
    private const string FileDuplicateSignatures = """
        SELECT sha256 AS signature,'file' AS entity,id FROM archive.attachments
        UNION ALL
        SELECT sha256,'source',id FROM archive.source_files
        """;

    private const string ChatDuplicateSignatures = """
        SELECT encode(sha256(convert_to(string_agg(m.role||':'||m.hash,',' ORDER BY m.position,m.id),'UTF8')),'hex') AS signature,
            'chat' AS entity,m.chat_id AS id
        FROM archive.messages m WHERE m.role IN ('user','human','assistant') GROUP BY m.chat_id
        """;

    private const string MemoryDuplicateSignatures = """
        SELECT encode(sha256(convert_to(r.text,'UTF8')),'hex') AS signature,'memory' AS entity,r.id
        FROM archive.profile_records r WHERE r.text<>''
        """;

    private const string DuplicateFileItems = """
        SELECT p.signature,p.entity,p.id,jsonb_build_object(
            'id',f.id,'entity',p.entity,'type',f.type,'name',f.name,'source',f.source,'account',c.account,'model',f.model,
            'chatId',f.chat_id,'chatName',f.chat_name,'matchId',f.match_id,
            'added',f.received_at,'size',f.size,'mime',f.mime,'format',f.extension,
            'archived',f.archived_at IS NOT NULL,'parentArchived',c.archived_at IS NOT NULL OR c.hidden) AS item
        FROM picked p JOIN files f ON f.id=p.id JOIN archive.chats c ON c.id=f.chat_id WHERE p.entity='file'
        UNION ALL
        SELECT p.signature,p.entity,p.id,jsonb_build_object(
            'id',s.id,'entity',p.entity,'name',s.name,'source',s.source,'account',s.account,'added',s.received_at,'size',s.size)
        FROM picked p JOIN archive.source_files s ON s.id=p.id WHERE p.entity='source'
        """;

    private const string DuplicateChatItems = """
        SELECT p.signature,p.entity,p.id,jsonb_build_object(
            'id',c.id,'entity',p.entity,'type','chat','name',c.name,'source',c.source,'account',c.account,'model',c.model,
            'added',c.archive_added_at,'archived',c.archived_at IS NOT NULL OR c.hidden) AS item
        FROM picked p JOIN chat_names c ON c.id=p.id
        """;

    private const string DuplicateMemoryItems = $"""
        SELECT p.signature,p.entity,p.id,jsonb_build_object(
            'id',r.id,'entity',p.entity,'type',CASE WHEN r.kind ILIKE '%instruction%' THEN 'instruction' ELSE 'memory' END,
            'name',{WorkspaceMemoryName},'source',r.source,'account',r.account,'chatId',c.id,'chatName',c.name,'excerpt',left(r.text,160),
            'added',r.archive_added_at,'archived',r.archived_at IS NOT NULL,
            'parentArchived',c.archived_at IS NOT NULL OR coalesce(c.hidden,false)) AS item
        FROM picked p JOIN archive.profile_records r ON r.id=p.id LEFT JOIN chat_names c ON c.id=r.origin_chat_id
        """;

    private static readonly (string Key,string Name,string[] Types)[] StandardLibraries = [
        ("images","Изображения",["image"]),("documents","Документы",["document"]),("media","Аудио и видео",["audio","video"]),
        ("code","Код",["code"]),("memory","Память и инструкции",["memory","instruction"])
    ];

    internal async Task<JsonElement> OrganizationWizard()
    {
        await using var db=await Open(Human);
        return (await db.Rows("""
            SELECT coalesce((SELECT jsonb_build_object('inventory',w.inventory,'integrity',w.integrity,'checkedAt',w.checked_at,
                'librariesDone',w.libraries_done,'jobs',coalesce((
                    SELECT jsonb_agg(jsonb_build_object('id',id,'task',task,'state',state,'processed',processed,'total',total,
                        'partsPerMinute',CASE WHEN active_seconds>0 AND timed_parts>0 THEN timed_parts*60.0/active_seconds END,
                        'secondsRemaining',CASE WHEN state='running' AND active_seconds>0 AND timed_parts>0 THEN (total-processed)*active_seconds/timed_parts END,
                        'error',error) ORDER BY created_at)
                    FROM archive.model_jobs WHERE id IN (w.project_job,w.classify_job,w.memory_job,w.classify_chats_job)), '[]'))
                FROM archive.organization_wizard w WHERE id),'{}')
            """))[0];
    }

    internal async Task<JsonElement> InventoryForOrganization(CancellationToken cancel, WorkspaceOperations.Operation? progress=null)
    {
        var integrity=await WorkspaceVerifyFiles(cancel, (done,total)=>progress?.Report("verifying",done,total));
        progress?.Report("inventory");
        await using var db=await Open(Human);
        var inventory=(await db.RowsCancelable($"""
            WITH {WorkspaceSources}, file_types AS ({WorkspaceFiles}),
            file_signatures AS ({FileDuplicateSignatures}), chat_signatures AS ({ChatDuplicateSignatures}),
            memory_signatures AS ({MemoryDuplicateSignatures})
            SELECT jsonb_build_object('counts',jsonb_build_object(
                'chats',(SELECT count(*) FROM archive.chats),'messages',(SELECT count(*) FROM archive.messages),
                'attachments',(SELECT count(*) FROM archive.attachments),'memory',(SELECT count(*) FROM archive.profile_records),
                'projects',(SELECT count(*) FROM archive.projects),'sources',(SELECT count(*) FROM archive.source_files)),
                'types',(SELECT coalesce(jsonb_object_agg(type,amount),jsonb_build_object()) FROM (SELECT type,count(*) amount FROM file_types GROUP BY type) x),
                'duplicates',jsonb_build_object(
                    'fileHashes',(SELECT count(*) FROM (SELECT 1 FROM file_signatures GROUP BY signature HAVING count(*)>1) x),
                    'chatGroups',(SELECT count(*) FROM (SELECT 1 FROM chat_signatures GROUP BY signature HAVING count(*)>1) x),
                    'memoryGroups',(SELECT count(*) FROM (SELECT 1 FROM memory_signatures GROUP BY signature HAVING count(*)>1) x)))
            """,cancel))[0];
        await db.Exec("""
            INSERT INTO archive.organization_wizard(id,inventory,integrity,checked_at) VALUES(true,$1::jsonb,$2::jsonb,clock_timestamp())
            ON CONFLICT(id) DO UPDATE SET inventory=excluded.inventory,integrity=excluded.integrity,checked_at=excluded.checked_at
            """,inventory.GetRawText(),integrity.GetRawText());
        await db.Commit();
        return await OrganizationWizard();
    }

    internal async Task<JsonElement> OrganizationDuplicates(string kind,int offset,string? group,CancellationToken cancel)
    {
        var (signatures,items)=kind switch
        {
            "files"=>(FileDuplicateSignatures,DuplicateFileItems),
            "chats"=>(ChatDuplicateSignatures,DuplicateChatItems),
            "memory"=>(MemoryDuplicateSignatures,DuplicateMemoryItems),
            _=>throw new ArgumentException("Неизвестный тип дубликатов.")
        };
        if(offset<0 || group is not null && (group.Length!=64 || group.Any(ch=>ch is not (>= '0' and <= '9' or >= 'a' and <= 'f'))))
            throw new ArgumentException("Неверная страница или группа дубликатов.");

        const int groupPageSize=12;
        const int itemsPerGroup=4;
        const int memberPageSize=24;
        var groupOffset=group is null ? offset : 0;
        var memberOffset=group is null ? 0 : offset;
        await using var db=await Open(Human);
        return (await db.RowsCancelable($"""
            WITH {WorkspaceSources}, files AS NOT MATERIALIZED ({WorkspaceFiles}),
            signatures AS MATERIALIZED (
                SELECT * FROM ({signatures}) s WHERE $1::text IS NULL OR s.signature=$1
            ),
            matches AS MATERIALIZED (
                SELECT signature,count(*) AS amount FROM signatures GROUP BY signature HAVING count(*)>1
            ),
            page AS MATERIALIZED (
                SELECT signature,amount FROM matches ORDER BY amount DESC,signature LIMIT $2 OFFSET $3
            ),
            numbered AS (
                SELECT s.*, row_number() OVER (PARTITION BY s.signature ORDER BY s.entity,s.id) AS position
                FROM signatures s JOIN page USING(signature)
            ),
            picked AS MATERIALIZED (
                SELECT signature,entity,id FROM numbered WHERE position>$4 AND position<=$4::bigint+$5
            ),
            members AS ({items}),
            group_items AS (
                SELECT signature,jsonb_agg(item ORDER BY entity,id) AS items FROM members GROUP BY signature
            )
            SELECT jsonb_build_object(
                'limit',CASE WHEN $1 IS NULL THEN $2::integer ELSE $5::integer END,
                'total',(SELECT CASE WHEN $1 IS NULL THEN count(*) ELSE coalesce(max(amount),0) END FROM matches),
                'groups',coalesce((SELECT jsonb_agg(jsonb_build_object(
                    'signature',p.signature,'count',p.amount,'items',coalesce(g.items,'[]')) ORDER BY p.amount DESC,p.signature)
                    FROM page p LEFT JOIN group_items g USING(signature)),'[]'))
            """,cancel,group,group is null ? groupPageSize : 1,groupOffset,memberOffset,group is null ? itemsPerGroup : memberPageSize))[0];
    }

    internal async Task<JsonElement> InstallStandardLibraries()
    {
        await using var db=await Open(Human);
        await db.Exec("SELECT pg_advisory_xact_lock(1820450)");
        var ready=await db.Scalar<bool>("SELECT EXISTS(SELECT 1 FROM archive.organization_wizard WHERE id AND integrity IS NOT NULL)");
        if(!ready)throw new InvalidOperationException("Сначала проверь состав и целостность архива.");
        var done=await db.Scalar<bool>("SELECT libraries_done FROM archive.organization_wizard WHERE id");
        if(!done)
        {
            foreach(var library in StandardLibraries)
                await db.Exec("""
                    INSERT INTO archive.libraries(id,name,kind,rule)
                    SELECT $1,$2,'dynamic',$3::jsonb WHERE NOT EXISTS (
                        SELECT 1 FROM archive.libraries WHERE lower(name COLLATE archive.unicode)=lower($2 COLLATE archive.unicode))
                    ON CONFLICT(id) DO NOTHING
                    """,Ids.Stable("organization-library",library.Key),library.Name,NormalizeLibraryRule(new(Types:library.Types)));
            await db.Exec("UPDATE archive.organization_wizard SET libraries_done=true WHERE id");
        }
        await db.Commit();
        return await OrganizationWizard();
    }

    internal async Task<Guid> StartWizardJob(ArchiveModel scope,string task)
    {
        var column=task switch {"projects"=>"project_job","classify"=>"classify_job","memory"=>"memory_job",
            ChatClassificationTask=>"classify_chats_job",
            _=>throw new ArgumentException("Неизвестный этап мастера.")};
        await using var db=await Open(Human);
        await db.Exec("SELECT pg_advisory_xact_lock(1820450)");
        if(!await db.Scalar<bool>("SELECT EXISTS(SELECT 1 FROM archive.organization_wizard WHERE id AND libraries_done)"))
            throw new InvalidOperationException("Сначала создай стандартные библиотеки в мастере.");
        var existing=await db.Rows($"""
            SELECT to_jsonb(j.id) FROM archive.organization_wizard w
            JOIN archive.model_jobs j ON j.id=w.{column}
            WHERE w.id AND j.state<>'stopped' AND (j.task<>$1 OR j.state<>'complete')
            FOR UPDATE OF j
            """,ChatClassificationTask);
        if(existing.Length>0)return existing[0].GetGuid();
        var job=await QueueModelJob(db,scope,task)??throw new InvalidOperationException("Для этой модели уже есть незавершённая задача.");
        await db.Exec($"UPDATE archive.organization_wizard SET {column}=$1 WHERE id",job);
        await db.Commit();
        return job;
    }
}
