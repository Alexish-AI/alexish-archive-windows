using System.Text.Json;

namespace Alexish.Archive;

public sealed record WorkspaceQuery(
    string Section = "search", string? Text = null, string Mode = "words",
    string[]? Types = null, string[]? Sources = null, string[]? Models = null,
    string? Name = null, string? Extension = null, long? MinBytes = null, long? MaxBytes = null,
    DateTimeOffset? AddedFrom = null, DateTimeOffset? AddedBefore = null,
    DateTimeOffset? ChangedFrom = null, DateTimeOffset? ChangedBefore = null,
    string Archive = "active", string Sort = "relevance", bool Descending = true,
    int Offset = 0, int Limit = 60, Guid? ProjectId = null, bool WithoutProject = false,
    Guid? LibraryId = null, string? MemoryCategory = null, string? ChatCategory = null,
    // Explicit per-date filters. AddedFrom/ChangedFrom stay aliases for archive
    // dates; source dates are never substituted with archive or message dates.
    DateTimeOffset? SourceCreatedFrom = null, DateTimeOffset? SourceCreatedBefore = null,
    DateTimeOffset? SourceUpdatedFrom = null, DateTimeOffset? SourceUpdatedBefore = null,
    DateTimeOffset? ExportedFrom = null, DateTimeOffset? ExportedBefore = null,
    DateTimeOffset? ArchiveAddedFrom = null, DateTimeOffset? ArchiveAddedBefore = null,
    DateTimeOffset? ArchiveModifiedFrom = null, DateTimeOffset? ArchiveModifiedBefore = null);
public sealed record WorkspaceChatQuery(int Offset = 0, Guid? At = null, string[]? Branch = null, bool End = false);

public sealed partial class ArchiveStore
{
    private static readonly string[] FileTypes = ["image", "document", "audio", "video", "code", "file"];
    private static readonly string[] LibraryObjectTypes = [.. FileTypes, "memory", "instruction", "event"];
    private static readonly string[] LinkableTypes = ["chat", .. FileTypes, "memory", "instruction", "event"];
    private static readonly string[] WorkspaceTypes = [.. LinkableTypes, "project"];

    private const string ObjectProjects = """
        FROM archive.project_links l JOIN archive.projects linked ON linked.id=l.project_id
        WHERE l.entity=p.entity AND l.object_id=p.id AND l.included AND linked.archived_at IS NULL
        """;

    // Files belong to their original message. Classification is a view of saved metadata.
    private const string WorkspaceSources = """
        chat_names AS NOT MATERIALIZED (
            SELECT c.id, c.source, c.account, c.model, c.hidden, c.created_at,c.archived_at,
                c.archive_added_at,c.archive_modified_at,c.source_created_at,c.source_updated_at,c.exported_at,
                coalesce(title.title, c.title) AS name, title.created_at AS renamed_at
            FROM archive.chats c
            LEFT JOIN LATERAL (
                SELECT e.title,coalesce(h.source_at,e.created_at) AS created_at
                FROM archive.chat_edits e LEFT JOIN archive.import_heads h
                  ON h.entity='chat' AND h.object_id=e.chat_id AND h.managed_version=e.version
                WHERE e.chat_id=c.id ORDER BY e.version DESC LIMIT 1
            ) title ON true
        ),
        file_names AS NOT MATERIALIZED (
            SELECT f.id, f.name, f.mime, f.size, f.received_at, f.archive_added_at, f.archive_modified_at,
                f.source_created_at, f.source_updated_at, f.exported_at, f.linked_message_time, m.id AS message_id, m.chat_id,
                CASE WHEN f.name ~ '\.[^.]+$' THEN lower(substring(f.name FROM '\.([^.]+)$')) ELSE '' END AS extension,
                c.name AS chat_name, c.source, c.model, c.hidden,f.archived_at
            FROM archive.attachments f
            JOIN archive.messages m ON m.id=f.message_id
            JOIN chat_names c ON c.id=m.chat_id
        )
        """;

    private const string WorkspaceFiles = """
        SELECT 'file' AS entity,
            CASE
                WHEN f.mime LIKE 'image/%' THEN 'image'
                WHEN f.mime LIKE 'audio/%' THEN 'audio'
                WHEN f.mime LIKE 'video/%' THEN 'video'
                WHEN f.extension IN ('cs','js','mjs','ts','jsx','tsx','py','rb','rs','go','java','php','sql','sh','ps1','json','xml','yaml','yml','css','html','htm','cpp','c','h','toml') THEN 'code'
                WHEN f.extension IN ('txt','md','markdown','pdf','doc','docx','xls','xlsx','ppt','pptx','csv','tsv','odt','ods','odp','rtf')
                    OR f.mime LIKE 'text/%' OR f.mime='application/pdf' THEN 'document'
                ELSE 'file'
            END AS type, f.id, f.name, f.source, f.model, f.chat_id, f.chat_name, f.hidden, f.archive_added_at AS received_at,
            f.archive_modified_at AS changed_at,
            f.source_created_at, f.source_updated_at, f.exported_at, f.archive_added_at, f.archive_modified_at, f.linked_message_time,
            f.size, f.mime, f.extension, f.message_id AS match_id,
            f.archived_at,NULL::text AS memory_category
        FROM file_names f
        """;

    private const string WorkspaceMemoryName = """
        coalesce(CASE WHEN jsonb_typeof(r.raw->'title')='string' THEN nullif(left(r.raw->>'title', 400),'') END,
            CASE WHEN jsonb_typeof(r.raw->'name')='string' THEN nullif(left(r.raw->>'name', 400),'') END,
            nullif(left(r.raw->>'filename',400),''),
            CASE WHEN r.source='Codex' AND jsonb_typeof(r.raw->'path')='string'
                 THEN nullif(left(regexp_replace(r.raw->>'path','^.*[\\/]',''),400),'')
                 ELSE nullif(left(r.raw->>'path',400),'') END,
            CASE WHEN r.kind='instructions'
                 THEN r.source||' · '||coalesce(nullif(left(regexp_replace(split_part(r.external_id,':',2),'^.*/',''),400),''),'Инструкции')
                 WHEN r.kind='project-instructions' THEN r.source||' · Инструкции проекта'
                 ELSE NULL END,
            CASE WHEN r.kind='profile-settings' THEN r.source||' · Настройки профиля'
                 WHEN r.external_id LIKE '%:project_memories:%' THEN r.source||' · Память проекта'
                 WHEN r.external_id LIKE '%:summary' THEN r.source||' · Сводка памяти'
                 WHEN r.kind ILIKE '%instruction%' THEN r.source||' · Инструкции'
                 WHEN r.kind='memory' THEN r.source||' · Запись памяти'
                 ELSE r.source||' · '||r.kind END)
        """;

    private static string LastChatChange(string id, string renamed) => $"""
        greatest({renamed}, (SELECT source_updated_at FROM archive.chats WHERE id={id}), (
            SELECT greatest(coalesce(max(m.source_time),max(m.received_at)),max(edit.created_at))
            FROM archive.messages m LEFT JOIN LATERAL (
                SELECT coalesce(h.source_at,e.created_at) AS created_at
                FROM archive.message_edits e LEFT JOIN archive.import_heads h
                  ON h.entity='message' AND h.object_id=e.message_id AND h.managed_version=e.version
                WHERE e.message_id=m.id ORDER BY e.version DESC LIMIT 1
            ) edit ON true WHERE m.chat_id={id}
        ), (SELECT max(greatest(
            CASE WHEN v.version IS NOT NULL THEN coalesce(v.source_time,e.received_at) ELSE coalesce(e.source_time,e.received_at) END,
            coalesce(v.created_at,e.received_at)))
            FROM archive.events e LEFT JOIN LATERAL (
                SELECT version,source_time,created_at FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1
            ) v ON true WHERE e.chat_id={id}))
        """;

    public async Task<JsonElement> WorkspaceItems(WorkspaceQuery query, CancellationToken cancellationToken)
    {
        var term = query.Text?.Trim() ?? "";
        var name = query.Name?.Trim() ?? "";
        var extension = query.Extension?.Trim().TrimStart('.').ToLowerInvariant() ?? "";
        if (term.Length > 1000 || name.Length > 500 || extension.Length > 50 ||
            query.Offset < 0 || query.Limit is < 1 or > 100 ||
            query.Mode is not ("words" or "literal") ||
            query.Archive is not ("active" or "include" or "only") ||
            query.MinBytes < 0 || query.MaxBytes < 0 || query.MinBytes > query.MaxBytes ||
            query.AddedFrom >= query.AddedBefore || query.ChangedFrom >= query.ChangedBefore ||
            query.SourceCreatedFrom >= query.SourceCreatedBefore || query.SourceUpdatedFrom >= query.SourceUpdatedBefore ||
            query.ExportedFrom >= query.ExportedBefore || query.ArchiveAddedFrom >= query.ArchiveAddedBefore ||
            query.ArchiveModifiedFrom >= query.ArchiveModifiedBefore ||
            query.ProjectId == Guid.Empty || query.WithoutProject && query.ProjectId.HasValue ||
            query.MemoryCategory is { } category && category != "uncategorized" && !MemoryCategories.Contains(category) ||
            query.ChatCategory is { } chatCategory && chatCategory != "uncategorized" && !ChatCategories.Contains(chatCategory) ||
            query.Section == "project-picker" && !query.ProjectId.HasValue ||
            query.LibraryId == Guid.Empty || (query.Section is "library-picker" or "library-exceptions" && !query.LibraryId.HasValue) ||
            query.Section == "project-items" && !query.ProjectId.HasValue && !query.WithoutProject)
            throw new ArgumentException("Проверь параметры поиска и границы диапазонов.");
        var sources = query.Sources ?? [];
        var models = query.Models ?? [];
        var types = query.Types ?? [];
        if (types.Length > WorkspaceTypes.Length || types.Any(type => !WorkspaceTypes.Contains(type)) ||
            sources.Length > 64 || models.Length > 64 ||
            sources.Concat(models).Any(value => string.IsNullOrEmpty(value) || value.Length > 500))
            throw new ArgumentException("Неверные фильтры.");

        string[] sectionTypes = query.Section switch
        {
            "search" => WorkspaceTypes,
            "chats" => ["chat"],
            "archive" => WorkspaceTypes,
            "library" or "library-picker" or "library-exceptions" => LibraryObjectTypes,
            "memory" => ["memory", "instruction"],
            "project-items" or "project-picker" => LinkableTypes,
            _ => throw new ArgumentException("Неизвестный список.")
        };
        var included = types.Length == 0 ? sectionTypes : sectionTypes.Intersect(types).ToArray();
        if (included.Length == 0)
            return JsonSerializer.SerializeToElement(new { items = Array.Empty<object>(), total = 0 });

        var sort = query.Sort switch
        {
            "name" => "lower(p.name COLLATE archive.unicode)",
            "type" => "p.type",
            // Legacy names added/changed mean archive dates, never source dates.
            "added" or "archiveAdded" => "p.archive_added_at",
            "changed" or "archiveModified" => "p.archive_modified_at",
            "sourceCreated" => "p.source_created_at",
            "sourceUpdated" => "p.source_updated_at",
            // Chat list date choices. "created" prefers the conversation's own
            // source creation date and only then falls back to the first known
            // source-dated message. Import and edit times are never substituted.
            "lastMessage" => "p.last_message_at",
            "created" => "coalesce(p.source_created_at,p.first_message_at)",
            "exported" => "p.exported_at",
            "linkedMessage" => "p.linked_message_time",
            "archivedAt" => "p.archived_at",
            "size" => "p.size",
            "source" => "p.source",
            "model" => "p.model",
            "chat" => "p.chat_name",
            "format" => "p.extension",
            "project" => $"(SELECT string_agg(linked.name,', ' ORDER BY linked.name COLLATE archive.unicode) {ObjectProjects})",
            "relevance" => "p.score",
            _ => throw new ArgumentException("Неизвестная сортировка.")
        };
        var direction = query.Descending ? "DESC" : "ASC";
        var order = $"{sort} {direction} NULLS LAST, p.archive_added_at DESC NULLS LAST, p.entity, p.id";
        var branches = new List<string>();
        var pageChange = "p.changed_at";
        if (included.Contains("chat"))
            branches.Add($"""
                SELECT 'chat' AS entity, 'chat' AS type, c.id, c.name, c.source, c.model,
                    NULL::uuid AS chat_id, NULL::text AS chat_name, c.hidden, c.archive_added_at AS received_at,
                    c.archive_modified_at AS changed_at,
                    c.source_created_at, c.source_updated_at, c.exported_at, c.archive_added_at, c.archive_modified_at,
                    NULL::timestamptz AS linked_message_time,
                    NULL::bigint AS size, NULL::text AS mime, NULL::text AS extension, NULL::uuid AS match_id,
                    c.archived_at,NULL::text AS memory_category
                FROM chat_names c
                """);
        if (included.Any(FileTypes.Contains)) branches.Add(WorkspaceFiles);
        if (included.Contains("memory") || included.Contains("instruction"))
            branches.Add($"""
                SELECT 'memory', CASE WHEN r.kind ILIKE '%instruction%' THEN 'instruction' ELSE 'memory' END, r.id,
                    {WorkspaceMemoryName}, r.source,
                CASE WHEN jsonb_typeof(r.raw->'model')='string' THEN nullif(left(r.raw->>'model', 500),'') END,
                    c.id, c.name, coalesce(c.hidden,false), r.archive_added_at AS received_at,
                    r.archive_modified_at AS changed_at,
                    r.source_created_at, r.source_updated_at, r.exported_at, r.archive_added_at, r.archive_modified_at,
                    NULL::timestamptz AS linked_message_time,
                    octet_length(coalesce(revision.text,r.text))::bigint, NULL::text, NULL::text, r.id,r.archived_at,
                    {MemoryCategory}
                FROM archive.profile_records r
                LEFT JOIN chat_names c ON c.id=r.origin_chat_id
                LEFT JOIN archive.memory_categories category ON category.record_id=r.id
                LEFT JOIN LATERAL (
                    SELECT text,created_at FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1
                ) revision ON true
                """);
        if (included.Contains("event"))
            branches.Add("""
                SELECT 'event','event',e.id,coalesce(v.kind,e.kind),c.source,c.model,c.id,c.name,c.hidden,
                    e.archive_added_at AS received_at,
                    CASE WHEN v.version IS NOT NULL THEN greatest(e.archive_modified_at,v.created_at) ELSE e.archive_modified_at END AS changed_at,
                    CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE e.source_created_at END AS source_created_at,
                    e.source_updated_at, e.exported_at, e.archive_added_at,
                    CASE WHEN v.version IS NOT NULL THEN greatest(e.archive_modified_at,v.created_at) ELSE e.archive_modified_at END AS archive_modified_at,
                    NULL::timestamptz AS linked_message_time,
                    NULL::bigint,NULL::text,NULL::text,e.id,e.archived_at,NULL::text
                FROM archive.events e JOIN chat_names c ON c.id=e.chat_id
                LEFT JOIN LATERAL (
                    SELECT version,kind,source_time,created_at FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1
                ) v ON true
                """);
        if (included.Contains("project"))
            branches.Add("""
                SELECT 'project','project',p.id,p.name,NULL::text,NULL::text,NULL::uuid,NULL::text,
                    false,p.archive_added_at AS received_at,p.archive_modified_at AS changed_at,
                    p.source_created_at,p.source_updated_at,p.exported_at,p.archive_added_at,p.archive_modified_at,
                    NULL::timestamptz AS linked_message_time,
                    NULL::bigint,NULL::text,NULL::text,p.id,p.archived_at,NULL::text
                FROM archive.projects p
                """);

        // Keep the text query on the existing chunk index and use the latest manual revision.
        // Query values are bound separately. The SQL fragments above come only from allowlists.
        var chunkMatch = query.Mode == "literal" ? LiteralMatch(term,1) : "d.search @@ archive.fts_query($1)";
        var rank = query.Mode == "literal" ? "1.0" : "ts_rank_cd(d.search,archive.fts_query($1))";
        var nameMatch = query.Mode == "literal" ? "strpos(labels.name,$1)>0" : """
            strpos(lower(labels.name COLLATE archive.unicode),lower($1 COLLATE archive.unicode))>0
            OR archive.fts_vector(labels.name) @@ archive.fts_query($1)
            """;
        var snippet = query.Mode == "literal" ? LiteralSnippet(1) : "archive.fts_headline(d.content,$1)";
        var projectMatch = query.Mode == "literal" ? "strpos(p.description,$1)>0" : """
            archive.fts_vector(p.description) @@ archive.fts_query($1)
            """;
        var projectHits = included.Contains("project") ? $"EXISTS(SELECT 1 FROM archive.projects p WHERE labels.entity='project' AND p.id=labels.id AND ({projectMatch}))" : "false";
        var projectFilter = query.Section == "project-picker" ? """
            NOT EXISTS (SELECT 1 FROM archive.project_links l WHERE l.entity=candidates.entity
                AND l.object_id=candidates.id AND l.project_id=$16 AND l.included)
            """ : """
            ($16::uuid IS NULL OR EXISTS (SELECT 1 FROM archive.project_links l WHERE l.entity=candidates.entity
                AND l.object_id=candidates.id AND l.project_id=$16 AND l.included))
            """;
        var archiveMode = query.Section == "archive" ? "only" : query.Archive;
        var libraryMembership = query.Section switch
        {
            "library-exceptions" => "b.kind='dynamic' AND NOT bl.included",
            "library-picker" => "b.kind='manual' AND bl.included IS DISTINCT FROM true",
            _ => LibraryMembership("candidates")
        };
        // Message-date aggregates are needed only for the Chats section. Other
        // sections keep typed NULL columns and never scan archive.messages for
        // the list date; the shared WorkspaceFiles fragment stays unchanged.
        var chatDateColumns = query.Section == "chats";
        var chatDatesCte = chatDateColumns ? """
            ,
            chat_dates AS MATERIALIZED (
                SELECT m.chat_id, max(coalesce(m.source_created_at,m.source_time)) AS last_message_at,
                    min(coalesce(m.source_created_at,m.source_time)) AS first_message_at
                FROM archive.messages m
                WHERE m.chat_id IN (SELECT id FROM labels WHERE entity='chat')
                    AND m.role IN ('user','human','assistant')
                GROUP BY m.chat_id
            )
            """ : "";
        var chatDateSelect = chatDateColumns ? "d.last_message_at,d.first_message_at"
            : "NULL::timestamptz AS last_message_at,NULL::timestamptz AS first_message_at";
        var chatDatesJoin = chatDateColumns ? "LEFT JOIN chat_dates d ON labels.entity='chat' AND d.chat_id=labels.id" : "";
        await using var session = await Open(Human);
        var rows = await session.RowsCancelable($"""
            WITH {WorkspaceSources},
            candidates(entity,type,id,name,source,model,chat_id,chat_name,hidden,received_at,changed_at,
                source_created_at,source_updated_at,exported_at,archive_added_at,archive_modified_at,linked_message_time,
                size,mime,extension,match_id,archived_at,memory_category)
            AS NOT MATERIALIZED ({string.Join("\nUNION ALL\n", branches)}),
            labels AS MATERIALIZED (
                SELECT * FROM candidates
                WHERE (type=ANY($2) OR ($18 AND type='instruction'))
                    AND CASE $3 WHEN 'only' THEN archived_at IS NOT NULL OR (entity='chat' AND hidden)
                        WHEN 'active' THEN archived_at IS NULL AND NOT hidden ELSE true END
                    AND ($20::text IS NULL OR (entity='memory' AND coalesce(memory_category,'uncategorized')=$20))
                    AND ($21::text IS NULL OR (entity='chat' AND coalesce(
                        (SELECT category FROM archive.chat_categories WHERE chat_id=candidates.id),'uncategorized')=$21))
                    AND (cardinality($4::text[])=0 OR source=ANY($4))
                    AND (cardinality($5::text[])=0 OR model=ANY($5))
                    AND ($6='' OR strpos(lower(name COLLATE archive.unicode),lower($6 COLLATE archive.unicode))>0)
                    AND ($7='' OR extension=$7)
                    AND ($8::bigint IS NULL OR size >= $8) AND ($9::bigint IS NULL OR size <= $9)
                    AND ($10::timestamptz IS NULL OR received_at >= $10) AND ($11::timestamptz IS NULL OR received_at < $11)
                    AND ($12::timestamptz IS NULL OR changed_at >= $12) AND ($13::timestamptz IS NULL OR changed_at < $13)
                    AND ($22::timestamptz IS NULL OR source_created_at >= $22) AND ($23::timestamptz IS NULL OR source_created_at < $23)
                    AND ($24::timestamptz IS NULL OR source_updated_at >= $24) AND ($25::timestamptz IS NULL OR source_updated_at < $25)
                    AND ($26::timestamptz IS NULL OR exported_at >= $26) AND ($27::timestamptz IS NULL OR exported_at < $27)
                    AND ($28::timestamptz IS NULL OR archive_added_at >= $28) AND ($29::timestamptz IS NULL OR archive_added_at < $29)
                    AND ($30::timestamptz IS NULL OR archive_modified_at >= $30) AND ($31::timestamptz IS NULL OR archive_modified_at < $31)
                    AND ({projectFilter})
                    AND (NOT $17 OR (entity<>'project' AND NOT EXISTS (
                        SELECT 1 FROM archive.project_links l WHERE l.entity=candidates.entity AND l.object_id=candidates.id AND l.included
                    )))
                    AND ($19::uuid IS NULL OR EXISTS (
                        SELECT 1 FROM archive.libraries b LEFT JOIN archive.library_links bl
                            ON bl.library_id=b.id AND bl.entity=candidates.entity AND bl.object_id=candidates.id
                        WHERE b.id=$19 AND ({libraryMembership})
                    ))
            ){chatDatesCte},
            chunk_hits AS MATERIALIZED (
                SELECT DISTINCT ON (d.kind,d.record_id) d.kind,d.record_id,d.version,d.part,({rank})::double precision AS rank
                FROM archive.search_chunks d
                WHERE $1<>'' AND ({chunkMatch})
                    AND CASE d.kind WHEN 'message' THEN d.version=coalesce((
                        SELECT max(e.version) FROM archive.message_edits e WHERE e.message_id=d.record_id
                    ),0) WHEN 'profile' THEN d.version=coalesce((
                        SELECT max(e.version) FROM archive.profile_edits e WHERE e.record_id=d.record_id
                    ),0) WHEN 'event' THEN d.version=coalesce((
                        SELECT max(e.version) FROM archive.event_versions e WHERE e.event_id=d.record_id
                    ),0) ELSE d.version=0 END
                ORDER BY d.kind,d.record_id,rank DESC,d.part
            ),
            chat_hits AS MATERIALIZED (
                SELECT DISTINCT ON (m.chat_id) m.chat_id, h.*
                FROM chunk_hits h JOIN archive.messages m ON h.kind='message' AND m.id=h.record_id
                ORDER BY m.chat_id,h.rank DESC,h.record_id
            ),
            matching AS MATERIALIZED (
                SELECT labels.*, h.kind AS hit_kind, h.record_id AS hit_id, h.version AS hit_version, h.part AS hit_part,
                    greatest(coalesce(h.rank,ch.rank,0),CASE WHEN $1<>'' AND (({nameMatch}) OR {projectHits}) THEN 1 ELSE 0 END) AS score,
                    ch.record_id AS chat_hit_id,ch.version AS chat_hit_version,ch.part AS chat_hit_part,
                    {chatDateSelect}
                FROM labels
                LEFT JOIN chunk_hits h ON h.record_id=labels.match_id AND h.kind=CASE labels.entity
                    WHEN 'file' THEN 'message' WHEN 'memory' THEN 'profile' WHEN 'event' THEN 'event' END
                LEFT JOIN chat_hits ch ON labels.entity='chat' AND ch.chat_id=labels.id
                {chatDatesJoin}
                WHERE $1='' OR ({nameMatch}) OR {projectHits} OR h.record_id IS NOT NULL OR ch.record_id IS NOT NULL
            ),
            page AS (
                SELECT p.* FROM matching p ORDER BY {order} LIMIT $14 OFFSET $15
            )
            SELECT jsonb_build_object('total',(SELECT count(*) FROM matching),'items',coalesce((
                SELECT jsonb_agg(jsonb_build_object(
                    'entity',p.entity,'type',p.type,'id',p.id,'name',p.name,'source',p.source,'model',p.model,
                    'chatId',p.chat_id,'chatName',p.chat_name,'archived',p.archived_at IS NOT NULL OR (p.entity='chat' AND p.hidden),
                    'parentArchived',p.hidden AND p.entity<>'chat','added',p.archive_added_at,'archivedAt',p.archived_at,
                    'changed',{pageChange},'size',p.size,
                    'sourceCreatedAt',p.source_created_at,'sourceUpdatedAt',p.source_updated_at,'exportedAt',p.exported_at,
                    'archiveAddedAt',p.archive_added_at,'archiveModifiedAt',p.archive_modified_at,'linkedMessageTime',p.linked_message_time,'mime',p.mime,'format',p.extension,'relevance',CASE WHEN $1<>'' THEN p.score END,
                    'lastMessageAt',p.last_message_at,'firstMessageAt',p.first_message_at,
                    'matchId',coalesce(p.chat_hit_id,p.hit_id),'snippet',CASE WHEN d.content IS NOT NULL THEN {snippet} END,
                    'projects',coalesce((SELECT jsonb_agg(jsonb_build_object('id',linked.id,'name',linked.name)
                        ORDER BY linked.name COLLATE archive.unicode,linked.id) {ObjectProjects}),'[]'::jsonb),
                    'libraries',coalesce((
                        SELECT jsonb_agg(jsonb_build_object('id',b.id,'name',b.name) ORDER BY b.name COLLATE archive.unicode,b.id)
                        FROM archive.libraries b LEFT JOIN archive.library_links bl
                            ON bl.library_id=b.id AND bl.entity=p.entity AND bl.object_id=p.id
                        WHERE p.entity NOT IN ('chat','project') AND ({LibraryMembership("p")})
                    ),'[]'::jsonb)
                ) ORDER BY {order}) FROM page p
                LEFT JOIN archive.search_chunks d ON d.kind=coalesce(p.hit_kind,'message')
                    AND d.record_id=coalesce(p.hit_id,p.chat_hit_id)
                    AND d.version=coalesce(p.hit_version,p.chat_hit_version) AND d.part=coalesce(p.hit_part,p.chat_hit_part)
            ),'[]'::jsonb))
            """, cancellationToken, term, included, archiveMode, sources, models, name, extension, query.MinBytes, query.MaxBytes,
            query.AddedFrom?.ToUniversalTime(), query.AddedBefore?.ToUniversalTime(),
            query.ChangedFrom?.ToUniversalTime(), query.ChangedBefore?.ToUniversalTime(), query.Limit, query.Offset,
            query.ProjectId, query.WithoutProject, query.Section is "search" or "memory" &&
                included.Contains("memory") && !included.Contains("instruction"), query.LibraryId,query.MemoryCategory,query.ChatCategory,
            query.SourceCreatedFrom?.ToUniversalTime(), query.SourceCreatedBefore?.ToUniversalTime(),
            query.SourceUpdatedFrom?.ToUniversalTime(), query.SourceUpdatedBefore?.ToUniversalTime(),
            query.ExportedFrom?.ToUniversalTime(), query.ExportedBefore?.ToUniversalTime(),
            query.ArchiveAddedFrom?.ToUniversalTime(), query.ArchiveAddedBefore?.ToUniversalTime(),
            query.ArchiveModifiedFrom?.ToUniversalTime(), query.ArchiveModifiedBefore?.ToUniversalTime());
        return rows[0];
    }

    public async Task<JsonElement> WorkspaceFacets()
    {
        await using var session = await Open(Human);
        return (await session.Rows($"""
            WITH {WorkspaceSources}
            SELECT jsonb_build_object(
                'importStamp',(SELECT max(updated_at) FROM archive.import_runs WHERE state NOT IN ('running','queued','handling')),
                'sources',coalesce((SELECT jsonb_agg(source ORDER BY source) FROM (
                    SELECT source FROM archive.chats UNION SELECT source FROM archive.profile_records
                ) sources),'[]'::jsonb),
                'models',coalesce((SELECT jsonb_agg(model ORDER BY model) FROM (
                    SELECT model FROM archive.chats WHERE model IS NOT NULL AND model <> ''
                    UNION SELECT left(raw->>'model',500) FROM archive.profile_records
                    WHERE jsonb_typeof(raw->'model')='string' AND raw->>'model' <> ''
                ) models),'[]'::jsonb),
                'formats',coalesce((SELECT jsonb_agg(extension ORDER BY extension) FROM (
                    SELECT DISTINCT extension FROM file_names WHERE extension <> ''
                ) formats),'[]'::jsonb)
            )
            """))[0];
    }

    public async Task<JsonElement?> WorkspaceMemory(Guid id)
    {
        await using var session = await Open(Human);
        var rows = await session.Rows($"""
            SELECT to_jsonb(r)-'raw'||jsonb_build_object(
                'original_text',r.text,'text',coalesce(e.text,r.text),'version',coalesce(e.version,0),
                'category',{MemoryCategory},'manual_category',category.category,
                'model',CASE WHEN jsonb_typeof(r.raw->'model')='string' THEN left(r.raw->>'model',500) END,
                'provenance',CASE WHEN jsonb_typeof(r.raw->'provenance')='string' THEN left(r.raw->>'provenance',500) END,
                'edits',coalesce((SELECT jsonb_agg(to_jsonb(rev) ORDER BY rev.version DESC) FROM archive.profile_edits rev WHERE rev.record_id=r.id),'[]'),
                'variants',coalesce((SELECT jsonb_agg(to_jsonb(v) ORDER BY v.received_at DESC) FROM archive.profile_variants v WHERE v.record_id=r.id),'[]')
            ) FROM archive.profile_records r
            LEFT JOIN archive.memory_categories category ON category.record_id=r.id
            LEFT JOIN LATERAL (SELECT text,version FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1) e ON true
            WHERE r.id=$1
            """, id);
        return rows.Length == 1 ? rows[0] : null;
    }

    public async Task<JsonElement> WorkspaceMemberships(ObjectReference[] items)
    {
        if (items is not { Length: >= 1 and <= 100 }) throw new ArgumentException("Выбери от 1 до 100 объектов.");
        foreach (var item in items)
            if (item?.Entity != "project") ValidateObjectReference(item);
        var entities = items.Select(item => item.Entity).ToArray();
        var ids = items.Select(item => item.Id).ToArray();
        await using var session = await Open(Human);
        return (await session.Rows($"""
            WITH {WorkspaceSources},
            requested AS (SELECT * FROM unnest($1::text[],$2::uuid[]) AS u(entity,id)),
            materials(entity,type,id,name,source,model,chat_id,chat_name,hidden,received_at,changed_at,
                source_created_at,source_updated_at,exported_at,archive_added_at,archive_modified_at,linked_message_time,
                size,mime,extension,match_id,archived_at,memory_category) AS NOT MATERIALIZED (
                {WorkspaceFiles}
                UNION ALL
                SELECT 'memory',CASE WHEN r.kind ILIKE '%instruction%' THEN 'instruction' ELSE 'memory' END,r.id,
                    coalesce(nullif(left(r.raw->>'title',400),''),nullif(left(r.raw->>'name',400),''),r.kind),
                    r.source,CASE WHEN jsonb_typeof(r.raw->'model')='string' THEN nullif(left(r.raw->>'model',500),'') END,
                    r.origin_chat_id,NULL,false,r.archive_added_at,r.archive_modified_at,
                    r.source_created_at,r.source_updated_at,r.exported_at,r.archive_added_at,r.archive_modified_at,NULL::timestamptz,
                    octet_length(coalesce(e.text,r.text))::bigint,NULL,NULL,r.id,r.archived_at,NULL
                FROM archive.profile_records r
                LEFT JOIN LATERAL (SELECT text,created_at FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1) e ON true
                UNION ALL
                    SELECT 'event','event',e.id,coalesce(v.kind,e.kind),c.source,c.model,e.chat_id,NULL,false,
                        e.archive_added_at,
                        CASE WHEN v.version IS NOT NULL THEN greatest(e.archive_modified_at,v.created_at) ELSE e.archive_modified_at END,
                        CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE e.source_created_at END,
                        e.source_updated_at,e.exported_at,e.archive_added_at,
                        CASE WHEN v.version IS NOT NULL THEN greatest(e.archive_modified_at,v.created_at) ELSE e.archive_modified_at END,
                        NULL::timestamptz,
                        NULL,NULL,NULL,e.id,e.archived_at,NULL::text
                FROM archive.events e JOIN chat_names c ON c.id=e.chat_id
                LEFT JOIN LATERAL (
                    SELECT version,kind,source_time,created_at FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1
                ) v ON true
            )
            SELECT jsonb_build_object(
                'projects',coalesce((
                    SELECT jsonb_agg(DISTINCT p.name ORDER BY p.name) FROM requested i
                    JOIN archive.project_links l ON l.entity=i.entity AND l.object_id=i.id AND l.included
                    JOIN archive.projects p ON p.id=l.project_id AND p.archived_at IS NULL
                ),'[]'::jsonb),
                'libraries',coalesce((
                    SELECT jsonb_agg(DISTINCT b.name ORDER BY b.name) FROM requested i
                    JOIN materials p ON p.entity=i.entity AND p.id=i.id CROSS JOIN archive.libraries b
                    LEFT JOIN archive.library_links bl ON bl.library_id=b.id AND bl.entity=p.entity AND bl.object_id=p.id
                    WHERE ({LibraryMembership("p")})
                ),'[]'::jsonb)
            )
            """,entities,ids))[0];
    }

    public async Task<JsonElement?> WorkspaceChat(Guid id,int offset,Guid? at,string[]? branch,CancellationToken cancel,bool end=false)
    {
        const int pageSize = 40;
        if (offset < 0)
            throw new ArgumentException("Неверная страница беседы.");
        var members = WorkspaceBranchMembers(branch);
        await using var session = await Open(Human);
        var chat = await session.RowsCancelable("""
            SELECT jsonb_build_object('id',c.id,'title',coalesce(e.title,c.title),'original_title',c.title,
                'source',c.source,'model',c.model,'hidden',c.hidden,'model_access',c.model_access,
                'category',category.category,'title_version',coalesce(e.version,0),
                'source_created_at',c.source_created_at,'source_updated_at',c.source_updated_at,'exported_at',c.exported_at,
                'archive_added_at',c.archive_added_at,'archive_modified_at',c.archive_modified_at,'linked_message_time',NULL::timestamptz,
                'event_count',(SELECT count(*) FROM archive.events WHERE chat_id=c.id))
            FROM archive.chats c
            LEFT JOIN archive.chat_categories category ON category.chat_id=c.id
            LEFT JOIN LATERAL (SELECT title,version FROM archive.chat_edits WHERE chat_id=c.id ORDER BY version DESC LIMIT 1) e ON true
            WHERE c.id=$1
            """,cancel,id);
        if (chat.Length == 0) return null;
        var total = await session.Scalar<long>("""
            SELECT count(*) FROM archive.messages WHERE chat_id=$1 AND (cardinality($2::text[])=0 OR external_id=ANY($2))
            """,id,members);
        if (end) offset = checked((int)(Math.Max(0,total-1)/pageSize*pageSize));

        if (at is Guid message)
        {
            var before = await session.RowsCancelable("""
                SELECT jsonb_build_object('before', (
                    SELECT count(*) FROM archive.messages m WHERE m.chat_id=hit.chat_id
                        AND (cardinality($3::text[])=0 OR m.external_id=ANY($3))
                        AND (coalesce(m.source_time,m.received_at),m.position,m.id)
                    < (coalesce(hit.source_time,hit.received_at),hit.position,hit.id)
                )) FROM archive.messages hit WHERE hit.id=$2 AND hit.chat_id=$1
                    AND (cardinality($3::text[])=0 OR hit.external_id=ANY($3))
                """,cancel,id,message,members);
            if (before.Length == 0) return null;
            offset = checked((int)(before[0].GetProperty("before").GetInt64() / pageSize * pageSize));
        }
        var rows = await session.RowsCancelable($"""
            WITH page AS (
                SELECT m.* FROM archive.messages m WHERE chat_id=$1 AND (cardinality($4::text[])=0 OR external_id=ANY($4))
                ORDER BY coalesce(source_time,received_at),position,id LIMIT $2 OFFSET $3
            )
            SELECT jsonb_build_object(
                'id',m.id,'external_id',m.external_id,'role',m.role,'text',left(coalesce(e.text,m.text),24000),
                'length',length(coalesce(e.text,m.text)),'version',coalesce(e.version,0),
                'original_preview',CASE WHEN e.version IS NOT NULL THEN left(m.text,24000) END,
                'bookmarked',EXISTS(SELECT 1 FROM archive.message_bookmarks b WHERE b.message_id=m.id),
                'time',coalesce(m.source_time,m.received_at),'source_time',m.source_time,'received_at',m.received_at,'parent_id',m.parent_id,
                'source_created_at',m.source_created_at,'source_updated_at',m.source_updated_at,'exported_at',m.exported_at,
                'archive_added_at',m.archive_added_at,'archive_modified_at',m.archive_modified_at,
                'attachments',coalesce((SELECT jsonb_agg(a ORDER BY a.received_at,a.id) FROM (
                    SELECT id,name,mime,size,received_at,external_id,source_created_at,source_updated_at,exported_at,archive_added_at,archive_modified_at,linked_message_time FROM archive.attachments f WHERE f.message_id=m.id
                ) a),'[]'::jsonb),
                'missing',coalesce((SELECT jsonb_agg(r.name) FROM archive.attachment_refs r WHERE r.message_id=m.id AND NOT EXISTS (
                    SELECT 1 FROM archive.attachments a WHERE a.message_id=r.message_id AND a.external_id=r.external_id
                )),'[]'::jsonb),
                {WorkspaceMessagePresentation}
            )
            FROM page m LEFT JOIN LATERAL (
                SELECT text,version FROM archive.message_edits WHERE message_id=m.id ORDER BY version DESC LIMIT 1
            ) e ON true
            {WorkspaceMessageStructure}
            ORDER BY coalesce(m.source_time,m.received_at),m.position,m.id
            """,cancel,id,pageSize,offset,members);
        return JsonSerializer.SerializeToElement(new { chat=chat[0], messages=rows, offset, total, limit=pageSize });
    }

    public async Task<JsonElement?> WorkspaceChatDetails(Guid id)
    {
        await using var session = await Open(Human);
        var rows = await session.Rows("""
            SELECT jsonb_build_object('original',c.title,'edits',
                coalesce((SELECT jsonb_agg(e ORDER BY e.version DESC) FROM archive.chat_edits e WHERE e.chat_id=c.id),'[]'::jsonb))
            FROM archive.chats c WHERE c.id=$1
            """,id);
        return rows.Length == 1 ? rows[0] : null;
    }

    public async Task<JsonElement?> WorkspaceMessage(Guid id)
    {
        await using var session = await Open(Human);
        var rows = await session.Rows("""
            SELECT jsonb_build_object(
                'text',coalesce(e.text,m.text),'original_text',m.text,'version',coalesce(e.version,0),'raw',m.raw,
                'edits',coalesce((SELECT jsonb_agg(to_jsonb(rev)-'search' ORDER BY rev.version DESC) FROM archive.message_edits rev WHERE rev.message_id=m.id),'[]'::jsonb),
                'variants',coalesce((SELECT jsonb_agg(v ORDER BY v.received_at DESC) FROM archive.message_variants v WHERE v.message_id=m.id),'[]'::jsonb)
            ) FROM archive.messages m LEFT JOIN LATERAL (
                SELECT text,version FROM archive.message_edits WHERE message_id=m.id ORDER BY version DESC LIMIT 1
            ) e ON true WHERE m.id=$1
            """,id);
        return rows.Length == 1 ? rows[0] : null;
    }

    public async Task<JsonElement[]> WorkspaceEvents(Guid id,int offset)
    {
        if (offset < 0) throw new ArgumentException("Неверная страница событий.");
        await using var session = await Open(Human);
        return await session.Rows("""
            SELECT jsonb_build_object('id',e.id,'kind',coalesce(v.kind,e.kind),
                'time',CASE WHEN v.version IS NOT NULL THEN coalesce(v.source_time,e.received_at) ELSE coalesce(e.source_time,e.received_at) END,
                'source_time',CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE e.source_time END,
                'source_created_at',CASE WHEN v.version IS NOT NULL THEN v.source_time ELSE e.source_created_at END,
                'source_updated_at',e.source_updated_at,'exported_at',e.exported_at,
                'archive_added_at',e.archive_added_at,
                'archive_modified_at',CASE WHEN v.version IS NOT NULL THEN coalesce(v.created_at,e.archive_modified_at) ELSE e.archive_modified_at END,
                'version',coalesce(v.version,0),'original_kind',e.kind,
                'payload_type',coalesce(CASE WHEN jsonb_typeof(p.payload#>'{payload,type}')='string' THEN left(p.payload#>>'{payload,type}',100) END,
                    CASE WHEN jsonb_typeof(p.payload->'type')='string' THEN left(p.payload->>'type',100) END))
            FROM archive.events e
            LEFT JOIN LATERAL (
                SELECT version,kind,payload,source_time,created_at FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1
            ) v ON true
            CROSS JOIN LATERAL (SELECT coalesce(v.payload,e.payload) AS payload) p
            WHERE e.chat_id=$1
            ORDER BY e.position,e.id LIMIT 40 OFFSET $2
            """,id,offset);
    }

    public async Task<JsonElement?> WorkspaceBranches(Guid id)
    {
        await using var session = await Open(Human);
        // Return links and identifiers only. The original mapping stays in the saved event.
        var rows = await session.Rows("""
            WITH map AS (
                SELECT payload->'mapping' AS tree FROM archive.events
                WHERE chat_id=$1 AND jsonb_typeof(payload->'mapping')='object' ORDER BY position DESC LIMIT 1
            ), links AS MATERIALIZED (
                SELECT m.external_id,m.parent_id,m.role FROM archive.messages m
                JOIN archive.chats c ON c.id=m.chat_id
                WHERE m.chat_id=$1 AND c.source IN ('DeepSeek','Grok','Claude','ChatGPT')
                    AND NOT EXISTS(SELECT FROM map)
            ), parents AS (
                SELECT parent_id,count(*) AS children FROM links WHERE parent_id IS NOT NULL GROUP BY parent_id
            )
            SELECT jsonb_build_object('nodes',coalesce((
                SELECT jsonb_object_agg(n.key,jsonb_build_object(
                    'parent',n.value->>'parent','messageId',CASE WHEN jsonb_typeof(n.value->'message')='object'
                        THEN coalesce(n.value#>>'{message,id}',n.key) END,
                    'role',n.value#>>'{message,author,role}',
                    'leaf',CASE WHEN jsonb_typeof(n.value->'children')='array'
                        THEN jsonb_array_length(n.value->'children')=0 ELSE true END
                )) FROM map CROSS JOIN LATERAL jsonb_each(map.tree) n
            ),(
                -- File imports keep parent links without copying a mapping event.
                -- Disconnected roots alone do not prove a branch.
                SELECT jsonb_object_agg(m.external_id,jsonb_build_object(
                    'parent',m.parent_id,'messageId',m.external_id,'role',m.role,'leaf',p.parent_id IS NULL))
                FROM links m LEFT JOIN parents p ON p.parent_id=m.external_id
                WHERE EXISTS(SELECT FROM parents b JOIN links l ON l.external_id=b.parent_id WHERE b.children>1)
            ),'{}'::jsonb))
            """,id);
        return rows[0];
    }
}
