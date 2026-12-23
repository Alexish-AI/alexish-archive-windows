using System.Text.Json;

namespace Alexish.Archive;

public sealed record AgentProjectGrants(Guid[] Projects);
public sealed record AgentLibraryGrants(Guid[] Libraries);

public sealed partial class ArchiveStore
{
    public Task<Guid[]> ReadAgentProjectGrants(Guid profile) => ReadGroupGrants(profile,false);
    public Task<Guid[]> ReadAgentLibraryGrants(Guid profile) => ReadGroupGrants(profile,true);

    private async Task<Guid[]> ReadGroupGrants(Guid profile,bool library)
    {
        await using var session = await Open(Human);
        if (await session.Scalar<int>("SELECT count(*)::int FROM archive.profiles WHERE id=$1 AND kind='agent' AND enabled",profile)==0)
            throw new KeyNotFoundException();
        var (table,key) = library ? ("agent_library_grants","library_id") : ("agent_project_grants","project_id");
        var rows = await session.Rows($"SELECT to_jsonb({key}) FROM archive.{table} WHERE profile_id=$1 ORDER BY {key}",profile);
        return rows.Select(row=>row.GetGuid()).ToArray();
    }

    public async Task<JsonElement[]> AgentProjectOptions()
    {
        await using var session = await Open(Human);
        return await session.Rows("""
            SELECT jsonb_build_object('id',id,'name',name,'archived',archived_at IS NOT NULL)
            FROM archive.projects ORDER BY archived_at IS NOT NULL,lower(name COLLATE archive.unicode),id
            """);
    }

    public Task SetAgentProjectGrants(Guid profile,AgentProjectGrants grants) => SetGroupGrants(profile,grants.Projects,false);
    public Task SetAgentLibraryGrants(Guid profile,AgentLibraryGrants grants) => SetGroupGrants(profile,grants.Libraries,true);

    private async Task SetGroupGrants(Guid profile,Guid[]? grants,bool library)
    {
        if (grants is not {Length: <=200} || grants.Contains(Guid.Empty))
            throw new ArgumentException(library ? "Выбери до 200 библиотек." : "Выбери до 200 проектов.");
        var ids = grants.Distinct().ToArray();
        var (groups,table,key) = library ? ("libraries","agent_library_grants","library_id") : ("projects","agent_project_grants","project_id");
        await using var session = await Open(Human);
        var locked = await session.Rows("SELECT to_jsonb(id) FROM archive.profiles WHERE id=$1 AND kind='agent' AND enabled FOR UPDATE",profile);
        if (locked.Length==0) throw new KeyNotFoundException();
        if (await session.Scalar<int>($"SELECT count(*)::int FROM archive.{groups} WHERE id=ANY($1)",ids)!=ids.Length)
            throw new ArgumentException(library ? "Одна из библиотек недоступна." : "Один из проектов недоступен.");
        await session.Exec($"DELETE FROM archive.{table} WHERE profile_id=$1 AND NOT {key}=ANY($2)",profile,ids);
        await session.Exec($"""
            INSERT INTO archive.{table}(profile_id,{key})
            SELECT $1,id FROM unnest($2::uuid[]) AS choices(id) ON CONFLICT DO NOTHING
            """,profile,ids);
        await session.Commit();
    }

    public async Task<JsonElement[]> AgentProjects(Access access,int offset,int limit,CancellationToken cancel = default)
    {
        ValidateAgentGroupPage(access,offset,limit);
        await using var session = await Open(access);
        return await session.RowsCancelable("""
            SELECT jsonb_build_object('id',p.id,'name',p.name)
            FROM archive.projects p ORDER BY lower(p.name COLLATE archive.unicode),p.id LIMIT $1 OFFSET $2
            """,cancel,limit,offset);
    }

    public async Task<JsonElement?> AgentProject(Access access,Guid id,int offset,int limit,CancellationToken cancel = default)
    {
        ValidateAgentGroupPage(access,offset,limit);
        await using var session = await Open(access);
        var rows = await session.RowsCancelable("""
            SELECT jsonb_build_object('id',p.id,'name',p.name,'offset',$2,'limit',$3,'items',(
                SELECT coalesce(jsonb_agg(jsonb_build_object('entity',q.entity,'id',q.object_id)
                    ORDER BY q.entity,q.object_id),'[]')
                FROM (SELECT l.entity,l.object_id FROM archive.project_links l WHERE l.project_id=p.id
                      ORDER BY l.entity,l.object_id LIMIT $3 OFFSET $2) q
            )) FROM archive.projects p WHERE p.id=$1
            """,cancel,id,offset,limit);
        return rows.Length==1 ? rows[0] : null;
    }

    public async Task<JsonElement[]> AgentLibraries(Access access,int offset,int limit,CancellationToken cancel = default)
    {
        ValidateAgentGroupPage(access,offset,limit);
        await using var session = await Open(access);
        return await session.RowsCancelable("""
            SELECT jsonb_build_object('id',b.id,'name',b.name,'kind',b.kind)
            FROM archive.libraries b ORDER BY lower(b.name COLLATE archive.unicode),b.id LIMIT $1 OFFSET $2
            """,cancel,limit,offset);
    }

    public async Task<JsonElement?> AgentLibrary(Access access,Guid id,int offset,int limit,CancellationToken cancel = default)
    {
        ValidateAgentGroupPage(access,offset,limit);
        await using var session = await Open(access);
        var rows = await session.RowsCancelable("""
            SELECT jsonb_build_object('id',b.id,'name',b.name,'kind',b.kind,'offset',$2,'limit',$3,'items',(
                SELECT coalesce(jsonb_agg(jsonb_build_object('entity',q.entity,'id',q.id) ORDER BY q.entity,q.id),'[]')
                FROM (
                    SELECT ref.entity,ref.id FROM (
                        SELECT l.entity,l.object_id AS id FROM archive.library_links l WHERE b.kind='manual' AND l.library_id=b.id
                        UNION ALL
                        (SELECT 'file',f.id FROM archive.attachments f WHERE b.kind='dynamic' AND archive.agent_library_contains(b.id,'file',f.id)
                         ORDER BY f.id LIMIT ($2::bigint+$3))
                        UNION ALL
                        (SELECT 'memory',r.id FROM archive.profile_records r WHERE b.kind='dynamic' AND archive.agent_library_contains(b.id,'memory',r.id)
                         ORDER BY r.id LIMIT ($2::bigint+$3))
                        UNION ALL
                        (SELECT 'event',e.id FROM archive.events e WHERE b.kind='dynamic' AND archive.agent_library_contains(b.id,'event',e.id)
                         ORDER BY e.id LIMIT ($2::bigint+$3))
                    ) ref ORDER BY ref.entity,ref.id LIMIT $3 OFFSET $2
                ) q
            )) FROM archive.libraries b WHERE b.id=$1
            """,cancel,id,offset,limit);
        return rows.Length==1 ? rows[0] : null;
    }

    private static void ValidateAgentGroupPage(Access access,int offset,int limit)
    {
        if (access.Kind!="agent" || access.Profile is null) throw new UnauthorizedAccessException();
        if (offset<0 || limit is <1 or >100) throw new ArgumentException("Неверные параметры списка.");
    }
}
