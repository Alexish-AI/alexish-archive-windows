using System.Text.Json;

namespace Alexish.Archive;

public sealed record ChatReadingPosition(Guid Id,int Offset=0,string? Branch=null);

public sealed partial class ArchiveStore
{
    public async Task<ChatReadingPosition?> ReadChatPosition(Guid chat)
    {
        await using var db=await Open(Human);
        var rows=await db.Rows("""
            SELECT jsonb_build_object('id',message_id,'offset',offset_pixels,'branch',branch)
            FROM archive.chat_positions WHERE chat_id=$1
            """,chat);
        return rows.Length==0 ? null : rows[0].Deserialize<ChatReadingPosition>(Settings.Json);
    }

    public async Task SaveChatPosition(Guid chat,ChatReadingPosition position)
    {
        if(position.Id==Guid.Empty || position.Branch is {Length:>120} || position.Branch?.Contains('\0')==true)
            throw new ArgumentException("Неверная позиция чтения.");
        await using var db=await Open(Human);
        var saved=await db.Scalar<bool>("""
            WITH updated AS (
                INSERT INTO archive.chat_positions(chat_id,message_id,offset_pixels,branch)
                SELECT m.chat_id,m.id,$3,$4::text FROM archive.messages m WHERE m.chat_id=$1 AND m.id=$2
                ON CONFLICT(chat_id) DO UPDATE SET message_id=excluded.message_id,offset_pixels=excluded.offset_pixels,branch=excluded.branch
                RETURNING 1
            ) SELECT EXISTS(SELECT 1 FROM updated)
            """,chat,position.Id,Math.Clamp(position.Offset,0,500000),position.Branch);
        if(!saved)throw new KeyNotFoundException();
        await db.Commit();
    }
}

public sealed record ChatLookup(string? Text = null, string Mode = "words", string[]? Branch = null, int Offset = 0);
public sealed record BookmarkChange(bool Bookmarked);

public sealed partial class ArchiveStore
{
    private static string[] WorkspaceBranchMembers(string[]? branch)
    {
        if (branch?.Length > 10000 || branch?.Any(value => string.IsNullOrEmpty(value) || value.Length > 1000) == true)
            throw new ArgumentException("Неверная ветка беседы.");
        return branch ?? [];
    }

    public async Task<JsonElement?> WorkspaceChatLookup(Guid id, ChatLookup query, bool bookmarks, CancellationToken cancel)
    {
        const int pageSize = 20;
        var term = query.Text?.Trim() ?? "";
        if (query.Offset < 0 || term.Length > 1000 || query.Mode is not ("words" or "literal") || (!bookmarks && term.Length == 0))
            throw new ArgumentException("Неверные параметры поиска в беседе.");

        var branch = WorkspaceBranchMembers(query.Branch);
        var literal = query.Mode == "literal";
        var match = literal ? LiteralMatch(term,3) : "d.search @@ archive.fts_query($3)";
        var snippet = literal ? LiteralSnippet(3) : "archive.fts_headline(d.content,$3)";

        // Select a single matching chunk from the current revision. Old revisions stay in the archive.
        // Bookmarks use original message UUIDs and are independent of revisions, pages and sources.
        var pick = bookmarks ? """
            SELECT m.id, m.role, coalesce(m.source_time,m.received_at) AS time, m.position, b.created_at AS bookmarked_at
            FROM archive.messages m JOIN archive.message_bookmarks b ON b.message_id=m.id
            WHERE m.chat_id=$1 AND (cardinality($2::text[])=0 OR m.external_id=ANY($2))
            """ : $"""
            SELECT DISTINCT ON (m.id) m.id, m.role, coalesce(m.source_time,m.received_at) AS time, m.position,
                d.version, d.part, NULL::timestamptz AS bookmarked_at
            FROM archive.messages m
            JOIN archive.search_chunks d ON d.kind='message' AND d.record_id=m.id
            WHERE m.chat_id=$1 AND (cardinality($2::text[])=0 OR m.external_id=ANY($2))
                AND d.version=coalesce((
                    SELECT max(e.version) FROM archive.message_edits e WHERE e.message_id=m.id
                ),0) AND ({match})
            ORDER BY m.id,d.part
            """;
        var join = bookmarks ? """
            JOIN archive.messages m ON m.id=p.id
            LEFT JOIN LATERAL (
                SELECT text FROM archive.message_edits WHERE message_id=p.id ORDER BY version DESC LIMIT 1
            ) e ON true
            """ : """
            JOIN archive.search_chunks d ON d.kind='message' AND d.record_id=p.id AND d.version=p.version AND d.part=p.part
            """;
        if (bookmarks) snippet = "left(coalesce(e.text,m.text),320)";
        var pageParameters = bookmarks ? "LIMIT $3 OFFSET $4" : "LIMIT $4 OFFSET $5";
        var values = bookmarks
            ? new object?[] { id, branch, pageSize, query.Offset }
            : [id, branch, term, pageSize, query.Offset];

        await using var session = await Open(Human);
        var rows = await session.RowsCancelable($"""
            WITH matched AS MATERIALIZED ({pick}),
            page AS (
                SELECT * FROM matched ORDER BY time, position, id {pageParameters}
            )
            SELECT jsonb_build_object('total',(SELECT count(*) FROM matched),'limit',{(bookmarks ? "$3" : "$4")},'items',coalesce((
                SELECT jsonb_agg(jsonb_build_object('id',p.id,'role',p.role,'time',p.time,'snippet',{snippet},
                    'bookmarkedAt',p.bookmarked_at) ORDER BY p.time,p.position,p.id)
                FROM page p {join}
            ),'[]'::jsonb))
            FROM archive.chats WHERE id=$1
            """,cancel,values);
        return rows.Length == 1 ? rows[0] : null;
    }

    public async Task<bool> WorkspaceSetBookmark(Guid chat, Guid message, bool bookmarked)
    {
        await using var session = await Open(Human);
        if (await session.Scalar<long>("SELECT count(*) FROM archive.messages WHERE chat_id=$1 AND id=$2",chat,message) == 0)
            return false;
        if (bookmarked)
            await session.Exec("INSERT INTO archive.message_bookmarks(message_id) VALUES ($1) ON CONFLICT DO NOTHING",message);
        else
            await session.Exec("DELETE FROM archive.message_bookmarks WHERE message_id=$1",message);
        await session.Commit();
        return true;
    }
}
