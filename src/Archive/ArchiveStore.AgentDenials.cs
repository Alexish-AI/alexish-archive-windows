using System.Text.Json;

namespace Alexish.Archive;

public sealed record ChatAgentDenial(bool Denied);

public sealed partial class ArchiveStore
{
    public async Task<JsonElement[]> ChatAgentDenials(Guid chat)
    {
        await using var session = await Open(Human);
        if (!await session.Scalar<bool>("SELECT EXISTS(SELECT 1 FROM archive.chats WHERE id=$1)",chat))
            throw new KeyNotFoundException();
        return await session.Rows("""
            SELECT jsonb_build_object('id',p.id,'name',p.name,'denied',d.chat_id IS NOT NULL)
            FROM archive.profiles p LEFT JOIN archive.agent_chat_denials d ON d.profile_id=p.id AND d.chat_id=$1
            WHERE p.enabled AND p.kind='agent' ORDER BY lower(p.name COLLATE archive.unicode),p.id
            """,chat);
    }

    public async Task SetChatAgentDenial(Guid chat,Guid profile,bool denied)
    {
        await using var session = await Open(Human);
        var target = await session.Rows("""
            SELECT to_jsonb(p.id) FROM archive.profiles p CROSS JOIN archive.chats c
            WHERE p.id=$2 AND p.kind='agent' AND p.enabled AND c.id=$1 FOR UPDATE OF p
            """,chat,profile);
        if (target.Length==0) throw new KeyNotFoundException();
        await session.Exec(denied ?
            "INSERT INTO archive.agent_chat_denials(chat_id,profile_id) VALUES($1,$2) ON CONFLICT DO NOTHING" :
            "DELETE FROM archive.agent_chat_denials WHERE chat_id=$1 AND profile_id=$2",chat,profile);
        await session.Commit();
    }

    private static (string Table,string Column) AgentMaterial(string entity) => entity switch
    {
        "file" => ("attachments","file_id"),
        "memory" => ("profile_records","record_id"),
        "event" => ("event_originals","event_id"),
        _ => throw new ArgumentException("Неизвестный вид материала.")
    };

    public async Task<JsonElement[]> MaterialAgentDenials(string entity,Guid id)
    {
        var (table,_) = AgentMaterial(entity);
        await using var session = await Open(Human);
        if (!await session.Scalar<bool>($"SELECT EXISTS(SELECT 1 FROM archive.{table} WHERE id=$1)",id))
            throw new KeyNotFoundException();
        return await session.Rows("""
            SELECT jsonb_build_object('id',p.id,'name',p.name,'denied',d.object_id IS NOT NULL)
            FROM archive.profiles p LEFT JOIN archive.agent_material_denials d
                ON d.profile_id=p.id AND d.entity=$1 AND d.object_id=$2
            WHERE p.enabled AND p.kind='agent' ORDER BY lower(p.name COLLATE archive.unicode),p.id
            """,entity,id);
    }

    public async Task SetMaterialAgentDenial(string entity,Guid id,Guid profile,bool denied)
    {
        var (table,column) = AgentMaterial(entity);
        await using var session = await Open(Human);
        var target = await session.Rows($"""
            SELECT to_jsonb(p.id) FROM archive.profiles p CROSS JOIN archive.{table} material
            WHERE p.id=$2 AND p.kind='agent' AND p.enabled AND material.id=$1 FOR UPDATE OF p
            """,id,profile);
        if (target.Length==0) throw new KeyNotFoundException();
        await session.Exec(denied ?
            $"INSERT INTO archive.agent_material_denials({column},profile_id) VALUES($1,$2) ON CONFLICT DO NOTHING" :
            $"DELETE FROM archive.agent_material_denials WHERE {column}=$1 AND profile_id=$2",id,profile);
        await session.Commit();
    }
}
