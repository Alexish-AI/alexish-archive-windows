using System.Security.Cryptography;

namespace Alexish.Archive;

internal sealed class WorkspacePdf(ArchiveStore store,Health health)
{
    private sealed record Verified(long Size,DateTime Modified,DateTime Expires);
    private readonly Dictionary<string,Verified> verified = [];
    private readonly SemaphoreSlim gate = new(1,1);

    public async Task<IResult> Open(Guid id,CancellationToken cancel)
    {
        var file=await store.FileInfo(ArchiveStore.Human,id);
        if(file is null || file.Mime!="application/pdf" && !file.Name.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase)) return Results.NotFound();
        if(file.Size>512L*1024*1024) return Results.StatusCode(413);
        var path=Path.Combine(store.BlobDirectory,file.Sha256);
        await gate.WaitAsync(cancel);
        FileStream? stream=null;
        try
        {
            if(!File.Exists(path)) return Results.NotFound();
            stream=File.OpenRead(path);
            var modified=File.GetLastWriteTimeUtc(stream.SafeFileHandle);
            var now=DateTime.UtcNow;
            var fresh=verified.TryGetValue(file.Sha256,out var previous) && previous.Expires>now && previous.Modified==modified && previous.Size==file.Size;
            if(stream.Length!=file.Size || !fresh &&
                file.Sha256!=Convert.ToHexStringLower(await SHA256.HashDataAsync(stream,cancel)))
            {
                verified.Remove(file.Sha256);
                health.Set("integrity:"+id,"red","Не подтверждена контрольная сумма вложения.");
                return Results.StatusCode(422);
            }
            if(verified.Count>=64 && !verified.ContainsKey(file.Sha256))
                verified.Remove(verified.MinBy(entry=>entry.Value.Expires).Key);
            if(!fresh) verified[file.Sha256]=new(file.Size,modified,now.AddMinutes(2));
            health.Clear("integrity:"+id);
            stream.Position=0;
            var response=Results.File(stream,"application/octet-stream",file.Name,enableRangeProcessing:true);
            stream=null;
            return response;
        }
        finally
        {
            if(stream is not null) await stream.DisposeAsync();
            gate.Release();
        }
    }
}
