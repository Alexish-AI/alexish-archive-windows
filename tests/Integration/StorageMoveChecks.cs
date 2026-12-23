using Alexish.Archive;
using Npgsql;

namespace Integration;

// Compact regression for the same nested guarded lease used by the upgrade:
// StorageLocation.CopyArchive pins the staging directory for its final
// rename, then VerifyArchive opens Settings and starts PostgreSQL inside it.
internal static class StorageMoveChecks
{
    public static async Task Run(string freshRoot,string pgBin,Action<bool,string> check)
    {
        var source=Path.Combine(freshRoot,"original");
        var destination=Path.Combine(freshRoot,"moved");
        Directory.CreateDirectory(source);
        var settings=Settings.Load(source);
        settings.SetupComplete=true;settings.BackupIntervalHours=0;settings.Save(source);
        var secrets=settings.Secrets();
        var chatId=Guid.Empty;
        await using(var original=new PostgresRuntime(source,pgBin,settings,secrets))
        {
            await original.Start();
            await using var store=new ArchiveStore(original,source);
            await store.Seed();
            chatId=await store.Ingest(ArchiveStore.Human,Ids.Stable("collection","ChatGPT"),
                new IncomingChat("ChatGPT","storage-move-account","storage-move-chat","Storage move chat",null,null,
                    [new("m1","user","storage-move-marker")],[]));
            check((await store.Search(ArchiveStore.Human,"storage-move-marker","literal")).Length==1,
                "storage move fixture: original archive is searchable before transfer");
            await original.StopVerified();
        }
        NpgsqlConnection.ClearAllPools();
        var storage=new StorageLocation(source);
        var change=storage.Schedule(source,destination,false);
        var switched=await storage.Switch(source,change,pgBin);
        check(switched,"normal storage move copies and verifies the temporary copy without a guarded-descriptor conflict");
        check(StorageLocation.ActiveRoot(source)==destination&&
              File.Exists(Path.Combine(destination,"database","PG_VERSION"))&&
              File.Exists(Path.Combine(destination,"schema.version"))&&
              File.ReadAllText(Path.Combine(destination,"schema.version")).Trim()==PostgresRuntime.CurrentSchema.ToString()&&
              File.Exists(Path.Combine(destination,".archive-storage-link.json"))&&
              File.ReadAllText(Path.Combine(destination,".archive-storage-link.json")).Contains("original",StringComparison.Ordinal),
            "storage move publishes the verified copy and switches the active pointer");
        check(Directory.Exists(source)&&File.Exists(Path.Combine(source,"settings.json"))&&
              File.Exists(Path.Combine(source,"database","PG_VERSION"))&&
              File.ReadAllText(Path.Combine(source,"schema.version")).Trim()==PostgresRuntime.CurrentSchema.ToString(),
            "storage move keeps the original archive folder available as the rollback copy");
        NpgsqlConnection.ClearAllPools();
        var movedSettings=Settings.Load(destination);
        await using(var moved=new PostgresRuntime(destination,pgBin,movedSettings,movedSettings.Secrets()))
        {
            await moved.Start(requireExisting:true);
            await using var store=new ArchiveStore(moved,destination);
            await using var s=await store.Open(ArchiveStore.Human);
            check(await s.Scalar<string>("SELECT title FROM archive.chats WHERE id=$1",chatId)=="Storage move chat"&&
                  (await store.Search(ArchiveStore.Human,"storage-move-marker","literal")).Length==1,
                "opened storage in the new folder preserves the chat and search after the guarded move");
            var verify=await store.WorkspaceVerifyFiles(default);
            check(verify.GetProperty("missing").GetInt32()==0&&verify.GetProperty("damaged").GetInt32()==0,
                "normal storage move leaves the moved archive verifiable by the application");
            await moved.StopVerified();
        }
        NpgsqlConnection.ClearAllPools();
        check(Directory.Exists(source)&&File.Exists(Path.Combine(source,"settings.json")),
            "rollback copy is still present after opening the moved archive");
    }
}
