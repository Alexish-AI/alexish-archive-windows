using System.Text;

namespace Alexish.Archive;

public static class Importers
{
    // Compatibility endpoint. Use exactly the same normalization, saved input,
    // retry journal, access checks and transaction boundaries as the worker.
    public static async Task<int> ImportJson(ArchiveStore store,string source,string text,string account="unknown-import")
    {
        if(source is not ("ChatGPT" or "Claude" or "Archive") || string.IsNullOrWhiteSpace(account)||account.Length>256)
            throw new ArgumentException("Проверь источник и аккаунт.");
        using var stream=new MemoryStream(Encoding.UTF8.GetBytes(text));
        var (_,id)=await store.StageImport(source,account,"export.json","application/json",stream,CancellationToken.None);
        var progress=await new ImportService(store,new Health()).Process(id,CancellationToken.None);
        if(progress!=null)return progress.Chats;
        await using var db=await store.Open(ArchiveStore.Human);
        var rows=await db.Rows("SELECT progress FROM archive.import_runs WHERE id=$1 AND state IN ('done','partial')",id);
        if(rows.Length==0)throw new ArgumentException("Проверь формат выгрузки и аккаунт.");
        return rows[0].GetProperty("Chats").GetInt32();
    }
}
