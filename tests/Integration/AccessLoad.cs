using System.Diagnostics;
using System.Text.Json;
using Alexish.Archive;

internal static class AccessLoad
{
    public static async Task Run(ArchiveStore store,string root)
    {
        const int chats=10_000;
        const string fixture="access-load-synthetic";
        var allowed=Ids.Stable("collection","Kimi");
        var denied=Ids.Stable("collection","Claude");
        var profile=await store.CreateProfile(new("Artificial load test","agent",[allowed],null));
        var agent=(await store.Authenticate(profile.Token))!;
        var library=await store.WorkspaceSaveLibrary(null,new("Материалы нагрузочного теста","dynamic",new(Sources:["Kimi"],Name:"load-probe",Types:["document"])));
        await store.SetAgentLibraryGrants(profile.Id,new([library]));
        await using(var session=await store.Open(ArchiveStore.Human))
        {
            await session.Exec("""
                INSERT INTO archive.chats(id,collection_id,source,account,external_id,title,model_access,hidden)
                SELECT md5($4||'chat'||i)::uuid,CASE WHEN i%2=0 THEN $1 ELSE $2 END,
                    CASE WHEN i%2=0 THEN 'Kimi' ELSE 'Claude' END,$4,i::text,'Artificial chat '||i,i%10<>0,i%20=2
                FROM generate_series(1,$3) series(i)
                """,allowed,denied,chats,fixture);
            await session.Exec("""
                INSERT INTO archive.messages(id,chat_id,external_id,role,text,raw,hash,position)
                SELECT md5($2||'message'||i)::uuid,md5($2||'chat'||i)::uuid,'m','user','loadprobe synthetic corpus','{}','fixture',1
                FROM generate_series(1,$1) series(i)
                """,chats,fixture);
            await session.Exec("""
                INSERT INTO archive.attachments(id,message_id,external_id,name,mime,sha256,size,archived_at)
                SELECT md5($2||'file'||i)::uuid,md5($2||'message'||i)::uuid,'f','load-probe.txt','text/plain',repeat('0',64),1,
                    CASE WHEN i%20=4 THEN now() END FROM generate_series(1,$1) series(i)
                """,chats,fixture);
            await session.Exec("""
                INSERT INTO archive.agent_material_denials(profile_id,file_id)
                SELECT $3,md5($2||'file'||i)::uuid FROM generate_series(1,$1) series(i) WHERE i%20=6
                """,chats,fixture,profile.Id);
            await session.Commit();
        }
        var expected=Enumerable.Range(1,chats).Count(i=>i%2==0&&i%10!=0&&i%20 is not (2 or 4 or 6));
        var durations=new List<double>();
        var returned=new HashSet<Guid>();
        for(var offset=0;offset<=expected;offset+=100)
        {
            var clock=Stopwatch.StartNew();
            var page=(await store.AgentLibrary(agent,library,offset,100))!.Value.GetProperty("items");
            durations.Add(clock.Elapsed.TotalMilliseconds);
            foreach(var item in page.EnumerateArray())
                if(!returned.Add(item.GetProperty("id").GetGuid())) throw new InvalidDataException("Duplicate library row");
        }
        if (returned.Count!=expected) throw new InvalidDataException("Unexpected number of visible library rows");
        var search=new List<double>();
        for(var attempt=0;attempt<5;attempt++)
        {
            var clock=Stopwatch.StartNew();
            if((await store.Search(agent,"loadprobe","words",limit:100)).Length!=100) throw new InvalidDataException("Expected search page");
            search.Add(clock.Elapsed.TotalMilliseconds);
        }
        await using(var session=await store.Open(agent))
        {
            var exposed=await session.Scalar<int>("SELECT count(*)::int FROM archive.attachments");
            if(exposed!=expected) throw new InvalidDataException("RLS does not match the artificial fixture");
        }
        var report=new { chats,attachments=chats,visible=returned.Count,libraryPages=durations.Count,
            firstPageMs=Math.Round(durations[0],1),maxPageMs=Math.Round(durations.Max(),1),
            libraryMedianMs=Math.Round(durations.Order().ElementAt(durations.Count/2),1),
            searchMedianMs=Math.Round(search.Order().ElementAt(search.Count/2),1) };
        await File.WriteAllTextAsync(Path.Combine(root,"access-load.json"),JsonSerializer.Serialize(report,Settings.Json));
        Console.WriteLine(JsonSerializer.Serialize(report));
    }
}
