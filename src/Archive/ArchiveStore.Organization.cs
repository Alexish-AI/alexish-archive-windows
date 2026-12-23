using System.Text.Json;

namespace Alexish.Archive;

public sealed record MemoryCategorization(string? Category);
public sealed record ChatCategorization(string? Category);
public sealed record ObjectArchiveChange(ObjectReference[] Items, bool Archived, bool Removed=false);

public sealed partial class ArchiveStore
{
    private static readonly string[] MemoryCategories = ["about","preferences","instructions","knowledge"];
    private const string MemoryCategory = """
        coalesce(category.category, CASE
            WHEN lower(r.kind) LIKE '%instruction%' THEN 'instructions'
            WHEN lower(r.kind) IN ('about','about-user','about_user','user-profile','profile') THEN 'about'
            WHEN lower(r.kind) IN ('preference','preferences','user-preferences') THEN 'preferences'
            WHEN lower(r.kind) LIKE '%memory%' OR lower(r.kind) IN ('knowledge','experience') THEN 'knowledge'
        END)
        """;

    public async Task WorkspaceCategorizeMemory(Guid id, string? category)
    {
        if (category is not null && !MemoryCategories.Contains(category))
            throw new ArgumentException("Неизвестная категория записи.");
        await using var session = await Open(Human);
        if (!await session.Scalar<bool>("SELECT EXISTS(SELECT 1 FROM archive.profile_records WHERE id=$1)", id))
            throw new KeyNotFoundException();
        if (category is null)
            await session.Exec("DELETE FROM archive.memory_categories WHERE record_id=$1", id);
        else
            await session.Exec("""
                INSERT INTO archive.memory_categories(record_id,category) VALUES($1,$2)
                ON CONFLICT(record_id) DO UPDATE SET category=excluded.category,changed_at=clock_timestamp()
                """, id,category);
        await session.Commit();
    }

    public async Task WorkspaceCategorizeChat(Guid id,string? category)
    {
        if (category is not null && !ChatCategories.Contains(category))
            throw new ArgumentException("Неизвестная категория чата.");
        await using var session=await Open(Human);
        var chat=await session.Rows("SELECT to_jsonb(id) FROM archive.chats WHERE id=$1 FOR NO KEY UPDATE",id);
        if (chat.Length==0) throw new KeyNotFoundException();
        // A cleared category is also an owner decision and blocks later automated proposals.
        await session.Exec("""
            INSERT INTO archive.chat_categories(chat_id,category) VALUES($1,$2::text)
            ON CONFLICT(chat_id) DO UPDATE SET category=excluded.category,changed_at=clock_timestamp()
            """,id,category);
        await session.Commit();
    }

    public async Task WorkspaceSetArchived(ObjectArchiveChange request)
    {
        if (request.Items is not { Length: >= 1 and <= 100 } ||
            request.Items.Any(item => item is null || item.Id == Guid.Empty ||
                item.Entity is not ("file" or "memory" or "event" or "project" or "chat")))
            throw new ArgumentException("Выбери от 1 до 100 объектов архива.");
        await using var session = await Open(Human);
        foreach (var group in request.Items.Distinct().GroupBy(item => item.Entity).OrderBy(group => group.Key))
        {
            var (table, extra) = group.Key switch
            {
                "chat" => ("chats",",hidden=$2,model_access=false"),
                "file" => ("attachments",""),
                "memory" => ("profile_records",""),
                "event" => ("event_originals",""),
                "project" => ("projects",""),
                _ => throw new ArgumentException("Неизвестный вид объекта.")
            };
            var ids = group.Select(item => item.Id).ToArray();
            var count = await session.Scalar<int>($"""
                WITH targets AS MATERIALIZED (
                    SELECT id FROM archive.{table} WHERE id=ANY($1) ORDER BY id FOR UPDATE
                ), updated AS (
                    UPDATE archive.{table} SET archived_at=CASE WHEN $2
                        THEN coalesce(archived_at,clock_timestamp()) ELSE NULL END,archive_modified_at=clock_timestamp(){extra}
                    WHERE id IN (SELECT id FROM targets) RETURNING id
                ), audited AS (
                    INSERT INTO archive.audit(action,target,payload)
                    SELECT CASE WHEN $2 THEN 'archive-object' ELSE 'unarchive-object' END,id,jsonb_build_object('type',$3::text)
                    FROM updated
                ) SELECT count(*)::int FROM updated
                """, ids,request.Archived,group.Key);
            if (count != ids.Length) throw new KeyNotFoundException();
            if(!request.Archived)
                await session.Exec("DELETE FROM archive.import_removals WHERE entity=$1 AND object_id=ANY($2)",group.Key,ids);
            else if(request.Removed && group.Key is "chat" or "memory" or "file")
                await session.Exec("INSERT INTO archive.import_removals(entity,object_id) SELECT $1,id FROM unnest($2::uuid[]) u(id) ON CONFLICT DO NOTHING",group.Key,ids);
        }
        await session.Commit();
    }
}
