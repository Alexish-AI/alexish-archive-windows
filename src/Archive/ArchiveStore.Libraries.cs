using System.Text.Json;

namespace Alexish.Archive;

public sealed record LibraryEdit(string Name, string Kind, WorkspaceQuery? Rule = null, int? ExpectedVersion = null);

public sealed partial class ArchiveStore
{
    private static string LibraryRuleMatch(string item) => $"""
        archive.library_matches(b.rule,{item}.type,{item}.entity,{item}.id,{item}.name,{item}.source,
            {item}.model,{item}.extension,{item}.size,{item}.received_at,{item}.changed_at)
        """;

    private static string LibraryMembership(string item) => $"""
        CASE b.kind WHEN 'manual' THEN coalesce(bl.included,false)
        ELSE bl.included IS DISTINCT FROM false AND ({LibraryRuleMatch(item)}) END
        """;

    public async Task<JsonElement[]> WorkspaceLibraries()
    {
        await using var session = await Open(Human);
        return await session.Rows("""
            SELECT jsonb_build_object('id',id,'name',name,'kind',kind,'rule',rule,'version',version,
                'archiveAddedAt',archive_added_at,'archiveModifiedAt',archive_modified_at)
            FROM archive.libraries ORDER BY lower(name COLLATE archive.unicode),id
            """);
    }

    public async Task<Guid> WorkspaceSaveLibrary(Guid? id, LibraryEdit edit)
    {
        var name = edit.Name?.Trim() ?? "";
        if (name.Length is < 1 or > 160 || name.Contains('\0') || edit.Kind is not ("manual" or "dynamic") ||
            id.HasValue != edit.ExpectedVersion.HasValue)
            throw new ArgumentException("Укажи название и тип библиотеки.");
        var rule = edit.Kind == "dynamic" ? NormalizeLibraryRule(edit.Rule ?? new()) : "{}";
        await using var session = await Open(Human);
        if (id is null)
        {
            id = Guid.NewGuid();
            await session.Exec("INSERT INTO archive.libraries(id,name,kind,rule,archive_added_at) VALUES($1,$2,$3,$4::jsonb,now())", id.Value,name,edit.Kind,rule);
        }
        else
        {
            var count = await session.Scalar<int>("""
                WITH updated AS (
                    UPDATE archive.libraries SET name=$2,rule=$4::jsonb,version=version+1,changed_at=clock_timestamp(),archive_modified_at=clock_timestamp()
                    WHERE id=$1 AND kind=$3 AND version=$5 RETURNING 1
                ) SELECT count(*)::int FROM updated
                """, id.Value,name,edit.Kind,rule,edit.ExpectedVersion);
            if (count == 0) throw new InvalidOperationException("Библиотека изменилась. Открой её заново перед сохранением.");
        }
        await session.Commit();
        return id.Value;
    }

    private static string NormalizeLibraryRule(WorkspaceQuery query,bool allowChats=false)
    {
        var types = query.Types ?? [];
        var sources = query.Sources ?? [];
        var models = query.Models ?? [];
        var name = query.Name?.Trim() ?? "";
        var extension = query.Extension?.Trim().TrimStart('.').ToLowerInvariant() ?? "";
        if (types.Length > (allowChats?LinkableTypes.Length:LibraryObjectTypes.Length) ||
            types.Any(type => !LibraryObjectTypes.Contains(type) && !(allowChats && type=="chat")) ||
            sources.Length > 64 || models.Length > 64 ||
            sources.Concat(models).Any(value => string.IsNullOrEmpty(value) || value.Length > 500 || value.Contains('\0')) ||
            name.Length > 500 || name.Contains('\0') || extension.Length > 50 || extension.Contains('\0') ||
            query.MinBytes < 0 || query.MaxBytes < 0 || query.MinBytes > query.MaxBytes ||
            query.AddedFrom >= query.AddedBefore || query.ChangedFrom >= query.ChangedBefore ||
            query.ProjectId == Guid.Empty || query.WithoutProject && query.ProjectId.HasValue)
            throw new ArgumentException("Проверь условия динамической библиотеки.");
        var rule = new Dictionary<string,object>();
        if (types.Length != 0) rule["types"] = types.Distinct().ToArray();
        if (sources.Length != 0) rule["sources"] = sources.Distinct().ToArray();
        if (models.Length != 0) rule["models"] = models.Distinct().ToArray();
        if (name.Length != 0) rule["name"] = name;
        if (extension.Length != 0) rule["extension"] = extension;
        if (query.MinBytes is { } min) rule["minBytes"] = min;
        if (query.MaxBytes is { } max) rule["maxBytes"] = max;
        if (query.AddedFrom is { } addedFrom) rule["addedFrom"] = addedFrom.ToUniversalTime();
        if (query.AddedBefore is { } addedBefore) rule["addedBefore"] = addedBefore.ToUniversalTime();
        if (query.ChangedFrom is { } changedFrom) rule["changedFrom"] = changedFrom.ToUniversalTime();
        if (query.ChangedBefore is { } changedBefore) rule["changedBefore"] = changedBefore.ToUniversalTime();
        if (query.ProjectId is { } project) rule["projectId"] = project;
        if (query.WithoutProject) rule["withoutProject"] = true;
        return JsonSerializer.Serialize(rule);
    }

    public async Task WorkspaceDeleteLibrary(Guid id, int version)
    {
        await using var session = await Open(Human);
        var count = await session.Scalar<int>("""
            WITH removed AS (DELETE FROM archive.libraries WHERE id=$1 AND version=$2 RETURNING 1)
            SELECT count(*)::int FROM removed
            """, id,version);
        if (count == 0) throw new InvalidOperationException("Библиотека изменилась. Обнови список.");
        await session.Commit();
    }

    public async Task WorkspaceSetLibraryLinks(Guid library, ProjectLinks request)
    {
        if (request.Items is not { Length: >= 1 and <= 100 } ||
            request.Items.Any(item => item is null || item.Id == Guid.Empty || item.Entity is not ("file" or "memory" or "event")))
            throw new ArgumentException("Выбери от 1 до 100 сохранённых материалов.");
        var items = request.Items.Distinct().ToArray();
        await using var session = await Open(Human);
        var libraries = await session.Rows("SELECT to_jsonb(kind) FROM archive.libraries WHERE id=$1 FOR UPDATE", library);
        if (libraries.Length == 0) throw new KeyNotFoundException();
        var dynamic = libraries[0].GetString() == "dynamic";
        if (dynamic == request.Included)
        {
            await session.Exec("""
                DELETE FROM archive.library_links AS l USING unnest($2::text[],$3::uuid[]) AS i(entity,id)
                WHERE l.library_id=$1 AND l.entity=i.entity AND l.object_id=i.id
                """, library, items.Select(item => item.Entity).ToArray(), items.Select(item => item.Id).ToArray());
        }
        else
        {
            var valid = await session.Scalar<int>("""
                WITH targets AS MATERIALIZED (
                    SELECT f.id AS file_id,r.id AS memory_id,e.id AS event_id
                    FROM unnest($2::text[],$3::uuid[]) AS i(entity,id)
                    LEFT JOIN archive.attachments f ON i.entity='file' AND f.id=i.id
                    LEFT JOIN archive.profile_records r ON i.entity='memory' AND r.id=i.id
                    LEFT JOIN archive.events e ON i.entity='event' AND e.id=i.id
                    WHERE coalesce(f.id,r.id,e.id) IS NOT NULL
                ), saved AS (
                    INSERT INTO archive.library_links(library_id,file_id,memory_id,event_id,included)
                    SELECT $1,file_id,memory_id,event_id,$4 FROM targets
                    ON CONFLICT(library_id,entity,object_id) DO NOTHING
                ) SELECT count(*)::int FROM targets
                """, library, items.Select(item => item.Entity).ToArray(), items.Select(item => item.Id).ToArray(), request.Included);
            if (valid != items.Length) throw new KeyNotFoundException();
        }
        await session.Commit();
    }
}
