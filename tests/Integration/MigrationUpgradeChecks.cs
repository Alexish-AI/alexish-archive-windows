using Alexish.Archive;
using Npgsql;

namespace Integration;

internal static class MigrationUpgradeChecks
{
    public static async Task Run(string root,string pgBin,Action<bool,string> check)
    {
        Directory.CreateDirectory(root);
        var settings=Settings.Load(root);var secrets=settings.Secrets();
        var collection=Guid.NewGuid();
        var chat=Ids.Stable("chat","synthetic-migration-chat");
        var message=Ids.Stable("message","synthetic-migration-message");
        var attachment=Ids.Stable("attachment","synthetic-migration-attachment");
        var profile=Ids.Stable("profile","synthetic-migration-profile");
        var project=Ids.Stable("project","synthetic-migration-project");
        var eventId=Ids.Stable("event","synthetic-migration-event");
        var messageTime=new DateTimeOffset(2024,2,3,4,5,6,TimeSpan.Zero);
        var pg28=new PostgresRuntime(root,pgBin,settings,secrets){SchemaCeiling=28};
        await pg28.Start();
        check(File.ReadAllText(Path.Combine(root,"schema.version")).Trim()=="28","upgrade fixture: isolated cluster starts at schema 28");
        await using(var db=new NpgsqlConnection(new NpgsqlConnectionStringBuilder{Host="127.0.0.1",Port=settings.DatabasePort,Database="alexish_archive",Username="postgres",Password=secrets.Admin}.ConnectionString))
        {
            await db.OpenAsync();await using var tx=await db.BeginTransactionAsync();
            async Task Exec(string sql,params object?[] values)
            {
                await using var cmd=new NpgsqlCommand(sql,db,tx);
                for(var i=0;i<values.Length;i++)cmd.Parameters.AddWithValue(values[i]??DBNull.Value);
                await cmd.ExecuteNonQueryAsync();
            }
            await Exec("INSERT INTO archive.collections(id,name) VALUES($1,'Migration synthetic')",collection);
            await Exec("INSERT INTO archive.chats(id,collection_id,source,account,external_id,title,model_access) VALUES($1,$2,'DeepSeek Harness','synthetic','migration-chat','Synthetic migration chat',false)",chat,collection);
            await Exec("INSERT INTO archive.messages(id,chat_id,external_id,role,text,raw,position,source_time,hash) VALUES($1,$2,'migration-message','user','migration-original-marker','{}'::jsonb,1,$3,'hash-migration')",message,chat,messageTime);
            await Exec("INSERT INTO archive.attachments(id,message_id,external_id,name,mime,sha256,size,source_time) VALUES($1,$2,'migration-file','synthetic.txt','text/plain',$3,3,$4)",attachment,message,new string('a',64),messageTime);
            await Exec("INSERT INTO archive.events(id,chat_id,kind,payload,position,source_time) VALUES($1,$2,'dsh:user/message','{\"seq\":1,\"text\":\"migration-event-original\"}'::jsonb,1,$3)",eventId,chat,messageTime);
            await Exec("INSERT INTO archive.profile_records(id,collection_id,source,account,external_id,kind,text,raw,model_access) VALUES($1,$2,'Claude','synthetic','migration-memory','memory','migration-memory-marker','{}'::jsonb,false)",profile,collection);
            await Exec("INSERT INTO archive.profile_variants(id,record_id,text,raw,hash) VALUES($1,$2,'migration-variant','{}'::jsonb,'migration-variant-hash')",Guid.NewGuid(),profile);
            await Exec("INSERT INTO archive.profile_edits(record_id,version,text) VALUES($1,1,'migration-user-edit')",profile);
            await Exec("INSERT INTO archive.projects(id,name,description) VALUES($1,'Synthetic migration project','preserved')",project);
            await Exec("INSERT INTO archive.audit(action,target,payload) VALUES('existing-action',$1,'{\"marker\":\"migration-audit-marker\"}'::jsonb)",chat);
            await tx.CommitAsync();
        }
        await pg28.StopVerified();
        NpgsqlConnection.ClearAllPools();

        await using(var upgrade=new PostgresRuntime(root,pgBin,settings,secrets)) { await upgrade.Start(); }
        NpgsqlConnection.ClearAllPools();
        check(File.ReadAllText(Path.Combine(root,"schema.version")).Trim()==PostgresRuntime.CurrentSchema.ToString(),"upgrade: schema marker advances from 28 to current schema");
        await using(var second=new PostgresRuntime(root,pgBin,settings,secrets))
        {
            await second.Start();
            await using var admin=new NpgsqlConnection(new NpgsqlConnectionStringBuilder{Host="127.0.0.1",Port=settings.DatabasePort,Database="alexish_archive",Username="postgres",Password=secrets.Admin}.ConnectionString);
            await admin.OpenAsync();
            await using(var version=new NpgsqlCommand("SELECT max(version) FROM public.archive_migrations",admin))
                check(Convert.ToInt32(await version.ExecuteScalarAsync())==PostgresRuntime.CurrentSchema,"upgrade: all migrations 29-current recorded and repeat start is idempotent");
            await using var store=new ArchiveStore(second,root);
            await using var s=await store.Open(ArchiveStore.Human);
            check(await s.Scalar<string>("SELECT text FROM archive.messages WHERE id=$1",message)=="migration-original-marker"&&
                await s.Scalar<string>("SELECT text FROM archive.profile_edits WHERE record_id=$1",profile)=="migration-user-edit"&&
                await s.Scalar<string>("SELECT payload->>'marker' FROM archive.audit WHERE action='existing-action' AND target=$1",chat)=="migration-audit-marker"&&
                await s.Scalar<string>("SELECT name FROM archive.projects WHERE id=$1",project)=="Synthetic migration project"&&
                await s.Scalar<long>("SELECT count(*) FROM archive.profile_variants WHERE record_id=$1",profile)==1,
                "upgrade: messages, memory edits/variants, project and audit survive migrations 29-36");
            check(await s.Scalar<bool>("SELECT source_created_at=$2 AND archive_added_at IS NOT NULL FROM archive.messages WHERE id=$1",message,messageTime.UtcDateTime)&&
                await s.Scalar<bool>("SELECT source_time IS NULL AND linked_message_time=$2 FROM archive.attachments WHERE id=$1",attachment,messageTime.UtcDateTime),
                "upgrade: source, archive and linked-message dates stay separate on existing rows");
            check(await s.Scalar<bool>("SELECT payload->>'text'='migration-event-original' AND source_created_at=$2 FROM archive.events WHERE id=$1",eventId,messageTime.UtcDateTime),
                "upgrade: original DSH event and its source date survive untouched");
            check((await store.Search(ArchiveStore.Human,"migration-original-marker","literal")).Length>=1,"upgrade: existing preserved message is searchable");
            check(await store.ReindexSearch(CancellationToken.None)>0&&(await store.Search(ArchiveStore.Human,"migration-original-marker","literal")).Length>=1,
                "upgrade: reindex on migrated schema keeps preserved message searchable");
            check(await s.Scalar<bool>("SELECT NOT has_table_privilege('archive_agent','archive.active_health_problems','SELECT') AND NOT has_table_privilege('archive_collector','archive.active_health_problems','SELECT')")&&
                await s.Scalar<bool>("SELECT NOT has_table_privilege('archive_collector','archive.events','UPDATE') AND NOT has_table_privilege('archive_agent','archive.event_versions','INSERT')")&&
                await s.Scalar<bool>("SELECT NOT has_table_privilege('archive_agent','archive.memory_preservation_snapshots','SELECT') AND NOT has_table_privilege('archive_collector','archive.memory_preservation_snapshots','SELECT')")&&
                await s.Scalar<bool>("SELECT has_table_privilege('archive_human','archive.active_health_problems','SELECT')"),
                "upgrade: owner Health access remains; collector/agent RLS privileges stay restricted");
            var healthState=new Health();await healthState.InitializeAsync(store);
            healthState.Set("migration-health-check","yellow","Synthetic persistent warning");
            using(var wait=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                while(await s.Scalar<long>("SELECT count(*) FROM archive.active_health_problems WHERE key=$1","migration-health-check")==0&&!wait.IsCancellationRequested)
                    await Task.Delay(50,wait.Token);
            }
            var restored=new Health();await restored.InitializeAsync(store);
            check(restored.Snapshot().Issues.Any(i=>i.Key=="migration-health-check"&&i.Count==1),"upgrade: active Health state persists across initialization on migrated schema");
            await healthState.DrainAsync(TimeSpan.FromSeconds(10)); await restored.DrainAsync(TimeSpan.FromSeconds(10));
        }
    }
}
