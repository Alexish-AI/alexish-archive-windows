using System.Text.Json;

namespace Alexish.Archive;

public sealed record ObjectReference(string Entity, Guid Id);
public sealed record ProjectQuery(
    string Name = "", string[]? Sources = null, string[]? Models = null,
    string Sort = "changed", bool Descending = true, int Offset = 0, int Limit = 60,
    ObjectReference? Object = null);
public sealed record ProjectEdit(string Name, string? Description = null, int? ExpectedVersion = null);
public sealed record ProjectLinks(ObjectReference[] Items, bool Included);

public sealed partial class ArchiveStore
{
    private const string ProjectsMetadata = """
        SELECT project_id,count(*) AS count,
            array_agg(DISTINCT source ORDER BY source) AS sources,
            array_agg(DISTINCT model ORDER BY model) AS models
        FROM (
            SELECT l.project_id,coalesce(r.source,c.source) AS source,coalesce(
                CASE WHEN jsonb_typeof(r.raw->'model')='string' THEN nullif(left(r.raw->>'model',500),'') END,
                nullif(c.model,'')
            ) AS model
            FROM archive.project_links l JOIN candidates p ON p.id=l.project_id
            LEFT JOIN archive.profile_records r ON r.id=l.memory_id
            LEFT JOIN archive.attachments f ON f.id=l.file_id
            LEFT JOIN archive.messages m ON m.id=f.message_id
            LEFT JOIN archive.events e ON e.id=l.event_id
            LEFT JOIN archive.chats c ON c.id=coalesce(l.chat_id,m.chat_id,e.chat_id,r.origin_chat_id)
            WHERE l.included
        ) objects
        GROUP BY project_id
        """;

    // Include files and technical events of linked chats. An explicit reference
    // to the same event or another copy of a blob must not inflate the size.
    private const string ProjectSize = """
        WITH links AS MATERIALIZED (
            SELECT chat_id,file_id,memory_id,event_id FROM archive.project_links
            WHERE project_id=p.id AND included
        ), blobs AS (
            SELECT f.sha256,f.size FROM links l JOIN archive.attachments f ON f.id=l.file_id
            UNION ALL
            SELECT f.sha256,f.size FROM links l JOIN archive.messages m ON m.chat_id=l.chat_id
            JOIN archive.attachments f ON f.message_id=m.id
        ), event_ids AS (
            SELECT event_id FROM links WHERE event_id IS NOT NULL
            UNION
            SELECT e.id FROM archive.events e JOIN links l ON e.chat_id=l.chat_id
        ), sizes AS (
            SELECT max(size) AS bytes FROM blobs GROUP BY sha256
            UNION ALL
            SELECT octet_length(coalesce(revision.text,m.text)) FROM links l JOIN archive.messages m ON m.chat_id=l.chat_id
            LEFT JOIN LATERAL (
                SELECT text FROM archive.message_edits WHERE message_id=m.id ORDER BY version DESC LIMIT 1
            ) revision ON true
            UNION ALL
            SELECT octet_length(coalesce(revision.text,r.text)) FROM links l JOIN archive.profile_records r ON r.id=l.memory_id
            LEFT JOIN LATERAL (
                SELECT text FROM archive.profile_edits WHERE record_id=r.id ORDER BY version DESC LIMIT 1
            ) revision ON true
            UNION ALL
            SELECT octet_length(coalesce(revision.payload,e.payload)::text) FROM event_ids i JOIN archive.events e ON e.id=i.event_id
            LEFT JOIN LATERAL (
                SELECT payload FROM archive.event_versions WHERE event_id=e.id ORDER BY version DESC LIMIT 1
            ) revision ON true
        )
        SELECT coalesce(sum(bytes),0)::bigint FROM sizes
        """;

    public async Task<JsonElement[]> WorkspaceObjectProjects(ObjectReference item)
    {
        ValidateObjectReference(item);
        await using var session = await Open(Human);
        return await session.Rows("""
            SELECT to_jsonb(p.name) FROM archive.project_links l JOIN archive.projects p ON p.id=l.project_id
            WHERE l.entity=$1 AND l.object_id=$2 AND l.included AND p.archived_at IS NULL
            ORDER BY p.name COLLATE archive.unicode,p.id
            """, item.Entity,item.Id);
    }

    public async Task<JsonElement> WorkspaceProjects(ProjectQuery query, CancellationToken cancel)
    {
        var name = query.Name?.Trim() ?? "";
        var sources = query.Sources ?? [];
        var models = query.Models ?? [];
        if (name.Length > 200 || query.Offset < 0 || query.Limit is < 1 or > 100 ||
            sources.Length > 64 || models.Length > 64 ||
            sources.Concat(models).Any(value => string.IsNullOrEmpty(value) || value.Length > 500))
            throw new ArgumentException("Неверные параметры списка проектов.");
        if (query.Object is { } item) ValidateObjectReference(item);

        var key = query.Sort switch
        {
            "name" => "lower(p.name COLLATE archive.unicode)",
            "added" or "archiveAdded" => "p.archive_added_at",
            "changed" or "archiveModified" => "p.archive_modified_at",
            "sourceCreated" => "p.source_created_at",
            "sourceUpdated" => "p.source_updated_at",
            "exported" => "p.exported_at",
            "size" => "p.size",
            "source" => "lower(array_to_string(p.sources, ', ') COLLATE archive.unicode)",
            "model" => "lower(array_to_string(p.models, ', ') COLLATE archive.unicode)",
            _ => throw new ArgumentException("Неизвестная сортировка проектов.")
        };
        var order = $"{key} {(query.Descending ? "DESC" : "ASC")} NULLS LAST, p.archive_added_at DESC NULLS LAST, p.id";
        // Sorting by size needs every candidate's total. Other sorts only size the visible page.
        var limit = $"ORDER BY {order} LIMIT $4 OFFSET $5";
        var beforeSize = query.Sort == "size" ? "" : limit;
        var afterSize = query.Sort == "size" ? limit : "";
        await using var session = await Open(Human);
        var rows = await session.RowsCancelable($"""
            WITH candidates AS MATERIALIZED (
                SELECT * FROM archive.projects
                WHERE archived_at IS NULL AND ($1='' OR strpos(lower(name COLLATE archive.unicode),lower($1 COLLATE archive.unicode))>0)
            ), metadata AS ({ProjectsMetadata}),
            filtered AS MATERIALIZED (
                SELECT p.*,coalesce(m.count,0) AS count,
                    coalesce(array_remove(m.sources,NULL),ARRAY[]::text[]) AS sources,
                    coalesce(array_remove(m.models,NULL),ARRAY[]::text[]) AS models
                FROM candidates p LEFT JOIN metadata m ON m.project_id=p.id
                WHERE (cardinality($2::text[])=0 OR m.sources && $2)
                    AND (cardinality($3::text[])=0 OR m.models && $3)
            ), sized AS (
                SELECT p.*, ({ProjectSize}) AS size FROM (SELECT p.* FROM filtered p {beforeSize}) p
            ), page AS (SELECT p.* FROM sized p {afterSize})
            SELECT jsonb_build_object('total',(SELECT count(*) FROM filtered),'items',coalesce((
                SELECT jsonb_agg(jsonb_build_object(
                    'entity','project','type','project','id',p.id,'name',p.name,'description',p.description,
                    'version',p.version,'added',p.archive_added_at,'changed',p.archive_modified_at,'size',p.size,
                    'sourceCreatedAt',p.source_created_at,'sourceUpdatedAt',p.source_updated_at,'exportedAt',p.exported_at,
                    'archiveAddedAt',p.archive_added_at,'archiveModifiedAt',p.archive_modified_at,
                    'count',p.count,'sources',p.sources,'models',p.models,'linked',coalesce(l.included,false)
                ) ORDER BY {order})
                FROM page p LEFT JOIN archive.project_links l ON l.project_id=p.id AND l.entity=$6 AND l.object_id=$7
            ),'[]'::jsonb))
            """, cancel, name, sources, models, query.Limit, query.Offset, query.Object?.Entity, query.Object?.Id);
        return rows[0];
    }

    public async Task<JsonElement[]> WorkspaceProjectOptions()
    {
        await using var session = await Open(Human);
        return await session.Rows("""
            SELECT jsonb_build_object('id',id,'name',name) FROM archive.projects WHERE archived_at IS NULL
            ORDER BY lower(name COLLATE archive.unicode),id
            """);
    }

    public async Task<JsonElement?> WorkspaceProject(Guid id)
    {
        await using var session = await Open(Human);
        var rows = await session.Rows($"""
            SELECT jsonb_build_object('id',p.id,'entity','project','type','project','version',p.version,
                'name',p.name,'description',p.description,
                'count',(SELECT count(*) FROM archive.project_links WHERE project_id=p.id AND included),
                'added',p.archive_added_at,'changed',p.archive_modified_at,'archivedAt',p.archived_at,'size',({ProjectSize}),
                'sourceCreatedAt',p.source_created_at,'sourceUpdatedAt',p.source_updated_at,'exportedAt',p.exported_at,
                'archiveAddedAt',p.archive_added_at,'archiveModifiedAt',p.archive_modified_at)
            FROM archive.projects p WHERE p.id=$1
            """, id);
        return rows.Length == 1 ? rows[0] : null;
    }

    public async Task<Guid> WorkspaceSaveProject(Guid? id, ProjectEdit edit)
    {
        var name = edit.Name?.Trim() ?? "";
        var description = edit.Description?.Trim() ?? "";
        if (name.Length is < 1 or > 200 || description.Length > 12000 ||
            name.Contains('\0') || description.Contains('\0') || id.HasValue != edit.ExpectedVersion.HasValue)
            throw new ArgumentException("Укажи название и проверь описание проекта.");
        await using var session = await Open(Human);
        if (id is null)
        {
            id = Guid.NewGuid();
            await session.Exec("INSERT INTO archive.projects(id,name,description,archive_added_at) VALUES($1,$2,$3,now())", id.Value, name, description);
        }
        else
        {
            var changed = await session.Scalar<int>("""
                WITH updated AS (
                    UPDATE archive.projects SET name=$2,description=$3,version=version+1,changed_at=clock_timestamp(),archive_modified_at=clock_timestamp()
                    WHERE id=$1 AND version=$4 RETURNING 1
                ) SELECT count(*)::int FROM updated
                """, id.Value, name, description, edit.ExpectedVersion);
            if (changed == 0)
            {
                if (!await session.Scalar<bool>("SELECT EXISTS(SELECT 1 FROM archive.projects WHERE id=$1)", id.Value))
                    throw new KeyNotFoundException();
                throw new InvalidOperationException("Проект уже изменился. Открой его заново перед сохранением.");
            }
        }
        await session.Commit();
        return id.Value;
    }

    public async Task WorkspaceSetProjectLinks(Guid project, ProjectLinks request)
    {
        if (request.Items is not { Length: >= 1 and <= 100 })
            throw new ArgumentException("Выбери от 1 до 100 объектов.");
        foreach (var item in request.Items) ValidateObjectReference(item);
        var items = request.Items.Distinct().ToArray();
        await using var session = await Open(Human);
        // Serialize simultaneous changes for the same project.
        if ((await session.Rows("SELECT to_jsonb(id) FROM archive.projects WHERE id=$1 FOR UPDATE", project)).Length == 0)
            throw new KeyNotFoundException();
        var result = (await session.Rows("""
            WITH targets AS MATERIALIZED (
                SELECT c.id AS chat_id,f.id AS file_id,r.id AS memory_id,e.id AS event_id
                FROM unnest($2::text[],$3::uuid[]) AS i(entity,id)
                LEFT JOIN archive.chats c ON i.entity='chat' AND c.id=i.id
                LEFT JOIN archive.attachments f ON i.entity='file' AND f.id=i.id
                LEFT JOIN archive.profile_records r ON i.entity='memory' AND r.id=i.id
                LEFT JOIN archive.events e ON i.entity='event' AND e.id=i.id
                WHERE coalesce(c.id,f.id,r.id,e.id) IS NOT NULL
            ), changes AS (
                INSERT INTO archive.project_links AS l(project_id,chat_id,file_id,memory_id,event_id,included)
                SELECT $1,chat_id,file_id,memory_id,event_id,$4 FROM targets
                ON CONFLICT (project_id,entity,object_id) DO UPDATE
                SET included=excluded.included,changed_at=clock_timestamp()
                WHERE l.included IS DISTINCT FROM excluded.included
                RETURNING 1
            )
            SELECT jsonb_build_object('valid',(SELECT count(*) FROM targets),'changed',EXISTS(SELECT 1 FROM changes))
            """, project, items.Select(item => item.Entity).ToArray(), items.Select(item => item.Id).ToArray(), request.Included))[0];
        if (result.GetProperty("valid").GetInt32() != items.Length) throw new KeyNotFoundException();
        if (result.GetProperty("changed").GetBoolean())
            await session.Exec("UPDATE archive.projects SET changed_at=clock_timestamp(),archive_modified_at=clock_timestamp() WHERE id=$1", project);
        await session.Commit();
    }

    private static void ValidateObjectReference(ObjectReference? item)
    {
        if (item is null || item.Id == Guid.Empty || item.Entity is not ("chat" or "file" or "memory" or "event"))
            throw new ArgumentException("Неверная ссылка на объект архива.");
    }
}
