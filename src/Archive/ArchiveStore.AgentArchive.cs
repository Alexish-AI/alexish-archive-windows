using System.Text.Json;

namespace Alexish.Archive;

public sealed record AgentArchiveIssue(Guid ProfileId,int Minutes);

public sealed partial class ArchiveStore
{
    private static string ArchiveTarget(string entity) => entity switch
    {
        "chat" => "chats", "file" => "attachments", "memory" => "profile_records",
        "event" => "event_originals", "project" => "projects", _ => throw new ArgumentException("Неизвестный вид объекта.")
    };

    public async Task<JsonElement[]> AgentArchiveTickets(string entity,Guid target)
    {
        _ = ArchiveTarget(entity);
        await using var session = await Open(Human);
        return await session.Rows("""
            SELECT jsonb_build_object('id',g.id,'profileName',p.name,'expiresAt',g.expires_at)
            FROM archive.agent_archive_tickets g JOIN archive.profiles p ON p.id=g.profile_id
            WHERE g.entity=$1 AND g.object_id=$2 AND p.enabled AND g.expires_at>clock_timestamp() AND g.used_at IS NULL AND g.revoked_at IS NULL
            ORDER BY g.expires_at DESC,g.id
            """,entity,target);
    }

    public async Task<JsonElement> IssueAgentArchiveTicket(string entity,Guid target,AgentArchiveIssue issue)
    {
        if (issue.Minutes is <1 or >60 || issue.ProfileId==Guid.Empty) throw new ArgumentException("Укажи подключение и срок от 1 до 60 минут.");
        var table = ArchiveTarget(entity);
        var eligible = entity=="chat" ? "AND o.hidden AND o.model_access" : entity=="memory" ? "AND o.model_access" : "";
        var ticket = Guid.NewGuid();
        await using var session = await Open(Human);
        var rows = await session.Rows($"""
            WITH permitted AS (
                SELECT p.id AS profile,o.archived_at FROM archive.profiles p CROSS JOIN archive.{table} o
                WHERE p.id=$1 AND p.enabled AND p.kind='agent' AND o.id=$2 AND o.archived_at IS NOT NULL {eligible}
                FOR UPDATE OF p, o
            ), issued AS (
                INSERT INTO archive.agent_archive_tickets(id,profile_id,entity,object_id,expires_at,archive_mark)
                SELECT $3,profile,$4,$2,clock_timestamp()+make_interval(mins=>$5),archived_at FROM permitted
                RETURNING id,expires_at
            ) SELECT jsonb_build_object('id',id,'expiresAt',expires_at) FROM issued
            """,issue.ProfileId,target,ticket,entity,issue.Minutes);
        if(rows.Length==0) throw new ArgumentException("Объект должен быть в архиве и разрешён к чтению, а подключение активно.");
        await session.Exec("DELETE FROM archive.agent_archive_tickets WHERE expires_at<clock_timestamp()-interval '7 days'");
        await session.Commit();
        return rows[0];
    }

    public async Task RevokeAgentArchiveTicket(string entity,Guid target,Guid ticket)
    {
        _ = ArchiveTarget(entity);
        await using var session = await Open(Human);
        await session.Exec("""
            UPDATE archive.agent_archive_tickets SET revoked_at=clock_timestamp()
            WHERE id=$1 AND entity=$2 AND object_id=$3 AND revoked_at IS NULL AND used_at IS NULL
            """,ticket,entity,target);
        await session.Commit();
    }

    public async Task<JsonElement?> RedeemAgentArchiveTicket(Access agent,Guid ticket,int offset,int length,CancellationToken cancel = default,bool textOnly=false)
    {
        if (agent.Kind!="agent" || agent.Profile is null) throw new UnauthorizedAccessException();
        if (offset is <0 or >100000000 || length is <1 or >10000) throw new ArgumentException("Неверные границы архивного фрагмента.");
        await using var session = await Open(agent);
        var rows = await session.RowsCancelable("""
            WITH redeemed AS MATERIALIZED (SELECT archive.agent_redeem_archive($1,$2,$3,$4) AS response)
            SELECT response FROM redeemed WHERE response IS NOT NULL
            """,cancel,ticket,offset,length,textOnly);
        await session.Commit();
        return rows.Length==1 ? rows[0] : null;
    }
}
