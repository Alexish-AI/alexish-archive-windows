namespace Alexish.Archive;

public sealed partial class ArchiveStore
{
    private string UploadPath(Access a,Guid message,string external,Guid upload)=>Path.Combine(BlobDirectory,".upload-"+Ids.Hash((a.Profile?.ToString()??"human")+"|"+message+"|"+external+"|"+upload));
    private async Task CheckUpload(Access a,Guid message)
    {await using var s=await Open(a);if(a.Kind=="human"){if(await s.Scalar<int>("SELECT count(*)::int FROM archive.messages WHERE id=$1",message)!=1)throw new UnauthorizedAccessException();}else if(!await s.Scalar<bool>("SELECT coalesce(archive.message_allowed($1,true),false)",message))throw new UnauthorizedAccessException();}
    public async Task<long> UploadChunk(Access a,Guid message,string external,Guid upload,long offset,Stream input)
    {await CheckUpload(a,message);return await WriteUploadChunk(a,message,external,upload,offset,input);}
    private async Task<long> WriteUploadChunk(Access a,Guid message,string external,Guid upload,long offset,Stream input)
    {
        if(offset<0||offset>4L*1024*1024*1024||external.Length>1000)throw new ArgumentException("Неверное вложение");
        var bytes=new MemoryStream();var buffer=new byte[65536];int n;while((n=await input.ReadAsync(buffer))>0){if(bytes.Length+n>1024*1024)throw new ArgumentException("Пакет больше 1 МБ");bytes.Write(buffer,0,n);}var data=bytes.ToArray();
        await WriteGate.WaitAsync();try
        {
            var path=UploadPath(a,message,external,upload);
            using var blobs=GuardedDirectory.PinOrCreate(BlobDirectory,"загрузка фрагмента");
            await using var file=blobs.OpenFile(Path.GetFileName(path),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,"загрузка фрагмента");
            if(file.Length!=offset)
            {
                // A lost acknowledgement may replay the same packet; compare it before confirming.
                if(offset+data.Length<=file.Length){file.Position=offset;var old=new byte[data.Length];await file.ReadExactlyAsync(old);if(old.AsSpan().SequenceEqual(data))return file.Length;}
                throw new InvalidOperationException("Смещение передачи изменилось: "+file.Length);
            }
            if(offset+data.Length>4L*1024*1024*1024)throw new ArgumentException("Файл больше 4 ГБ");file.Position=offset;await file.WriteAsync(data);file.Flush(true);return file.Length;
        }finally{WriteGate.Release();}
    }
    private async Task CheckSourceUpload(Access a,Guid collection,string source)
    {if(a.Kind!="collector"||collection!=Ids.Stable("collection",source))throw new UnauthorizedAccessException();await using var s=await Open(a);if(!await s.Scalar<bool>("SELECT coalesce(archive.collection_allowed($1,true),false)",collection))throw new UnauthorizedAccessException();}
    public async Task<long> UploadSourceChunk(Access a,Guid collection,string source,string external,Guid upload,long offset,Stream input)
    {await CheckSourceUpload(a,collection,source);return await WriteUploadChunk(a,collection,"source:"+source+":"+external,upload,offset,input);}
    public async Task<Guid> CompleteSourceUpload(Access a,Guid collection,string source,string account,string external,Guid upload,string name,string mime,long size)
    {
        await CheckSourceUpload(a,collection,source);var path=UploadPath(a,collection,"source:"+source+":"+external,upload);var receipt=path+".receipt";if(File.Exists(receipt)&&Guid.TryParse(await File.ReadAllTextAsync(receipt),out var saved))return saved;if(!File.Exists(path))throw new KeyNotFoundException();Guid result;
        await using(var file=File.OpenRead(path)){if(file.Length!=size)throw new InvalidOperationException("Файл передан не полностью");result=await PutSourceFile(source,account,name,mime,file);}GuardedFiles.WriteAllText(receipt,result.ToString(),"подтверждение загрузки");if(File.Exists(path)&&!GuardedFiles.TryDelete(path,"завершение загрузки"))throw new IOException("Временный файл загрузки не удалён.");return result;
    }
    public async Task<Guid> CompleteUpload(Access a,Guid message,string external,Guid upload,string name,string mime,long size)
    {
        await CheckUpload(a,message);var path=UploadPath(a,message,external,upload);var receipt=path+".receipt";if(File.Exists(receipt)&&Guid.TryParse(await File.ReadAllTextAsync(receipt),out var saved))return saved;if(!File.Exists(path))throw new KeyNotFoundException();Guid result;
        await using(var file=File.OpenRead(path)){if(file.Length!=size)throw new InvalidOperationException("Файл передан не полностью");result=await PutFile(a,message,external,name,mime,file);}
        GuardedFiles.WriteAllText(receipt,result.ToString(),"подтверждение загрузки");if(File.Exists(path)&&!GuardedFiles.TryDelete(path,"завершение загрузки"))throw new IOException("Временный файл загрузки не удалён.");return result;
    }
}
