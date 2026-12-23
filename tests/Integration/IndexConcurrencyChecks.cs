using System.Text.Json;
using Alexish.Archive;

namespace Integration;

internal static class IndexConcurrencyChecks
{
    public static async Task Run(ArchiveStore store, Action<bool,string> check)
    {
        var human=ArchiveStore.Human;
        var collection=Ids.Stable("collection","DeepSeek Harness");
        var chat=Guid.NewGuid();var eventId=Guid.NewGuid();
        await using(var db=await store.Open(human))
        {
            await db.Exec("INSERT INTO archive.chats(id,collection_id,source,account,external_id,title,model_access) VALUES($1,$2,'DeepSeek Harness','index-synthetic','index-concurrent-chat','Index concurrency',false)",chat,collection);
            await db.Exec("INSERT INTO archive.messages(id,chat_id,external_id,role,text,raw,position,source_time,hash) VALUES($1,$2,'index-old','user','index-concurrent-existing','{}'::jsonb,1,now(),'index-old-hash')",Guid.NewGuid(),chat);
            await db.Exec("INSERT INTO archive.events(id,chat_id,kind,payload,position,source_time) VALUES($1,$2,'dsh:tool/call','{\"seq\":99,\"arguments\":\"index-concurrent-original\"}'::jsonb,1,now())",eventId,chat);
            await db.Commit();
        }
        await store.ReindexSearch(CancellationToken.None);
        check((await store.Search(human,"index-concurrent-existing","literal")).Length>=1,"index concurrency fixture indexed");

        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reindex=Task.Run(()=>store.ReindexSearch(CancellationToken.None,(done,total)=>
        {
            if(done==0)
            {
                entered.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            }
        }));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var insert=Task.Run(async()=>
        {
            await using var other=await store.Open(human);
            await other.Exec("INSERT INTO archive.messages(id,chat_id,external_id,role,text,raw,position,source_time,hash) VALUES($1,$2,'index-new','user','index-concurrent-new-message','{}'::jsonb,2,now(),'index-new-hash')",Guid.NewGuid(),chat);
            await other.Commit();
        });
        var version=Task.Run(async()=>
        {
            await using var other=await store.Open(human);
            await other.Scalar<int>("SELECT archive.record_event_version($1::uuid,$2::uuid,$3::text,$4::jsonb,$5::timestamptz)",eventId,chat,"dsh:tool/call","{\"seq\":99,\"arguments\":\"index-concurrent-versioned\"}",DateTimeOffset.UtcNow);
            await other.Commit();
        });
        await Task.Delay(400);
        check(!insert.IsCompleted&&!version.IsCompleted,"reindex EXCLUSIVE lock blocks concurrent import insert and event-version append");
        release.SetResult();
        await Task.WhenAll(reindex,insert,version).WaitAsync(TimeSpan.FromSeconds(30));
        check((await store.Search(human,"index-concurrent-new-message","literal")).Length>=1&&(await store.Search(human,"index-concurrent-existing","literal")).Length>=1,
            "after reindex commit both existing and concurrently imported message are searchable (no lost rows)");
        await using(var verify=await store.Open(human))
        {
            var versioned=await verify.Scalar<long>("SELECT count(*) FROM archive.search_chunks WHERE kind='event' AND record_id=$1 AND version=1 AND content LIKE '%index-concurrent-versioned%'",eventId);
            var old=await verify.Scalar<long>("SELECT count(*) FROM archive.search_chunks WHERE kind='event' AND record_id=$1 AND version=0 AND content LIKE '%index-concurrent-versioned%'",eventId);
            check(versioned>=1&&old==0,"concurrent event revision is indexed as version 1 and not shown as original version 0");
            var total=await verify.Scalar<long>("SELECT count(DISTINCT record_id||':'||version) FROM archive.search_chunks WHERE kind='message' AND record_id IN (SELECT id FROM archive.messages WHERE chat_id=$1)",chat);
            check(total==2,"message index contains every current message exactly once");
        }
        using(var cts=new CancellationTokenSource())
        {
            var cancelled=false;
            try{await store.ReindexSearch(cts.Token,(done,total)=>{if(done>=total&&total>0)cts.Cancel();});}
            catch(OperationCanceledException){cancelled=true;}
            check(cancelled&&(await store.Search(human,"index-concurrent-existing","literal")).Length>=1&&(await store.Search(human,"index-concurrent-new-message","literal")).Length>=1,
                "cancellation after the final page but before COMMIT rolls back and keeps the complete previous index");
            check(await verifyWith(store,"SELECT count(*) FROM archive.search_chunks WHERE kind='event' AND record_id='"+eventId+"' AND version=1")>0,"rolled back rebuild keeps the concurrently accepted event version indexed");
        }
    }
    private static async Task<long> verifyWith(ArchiveStore store,string sql)
    {
        await using var db=await store.Open(ArchiveStore.Human);
        return await db.Scalar<long>(sql);
    }
}
