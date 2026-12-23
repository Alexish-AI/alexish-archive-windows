using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Alexish.Archive;

internal sealed record SftpSettings(string Host,int Port,string User,string Directory,string Fingerprint,string ProtectedPassword)
{
    public object Public()=>new {Host,Port,User,Directory,Fingerprint};
}

internal sealed record SftpSettingsEdit(string Host,int Port,string User,string Directory,string Fingerprint,string? Password);

internal sealed class SftpBackups(SftpSettings settings,Guid backupSetId,Func<byte[]> recoveryKey,ReadOnlyFolderGuard? guard=null)
{
    private const string StagingPrefix=".alexish-sftp-";
    private readonly ReadOnlyFolderGuard readOnly=guard??ProtectedDownloads.Current;
    internal static string StagingDirectory(string destination)=>Path.Combine(Path.GetDirectoryName(destination)!,StagingPrefix+Guid.NewGuid().ToString("N")[..10]);

    internal static async Task ClearStaging(string destination,string staging,ReadOnlyFolderGuard? guard=null)
    {
        const string operation="удаление временной копии SFTP";
        var readOnly=guard??ProtectedDownloads.Current;
        var name=Path.GetFileName(staging);
        var sibling=string.Equals(Path.GetDirectoryName(staging),Path.GetDirectoryName(destination),StringComparison.OrdinalIgnoreCase);
        if(!sibling || !name.StartsWith(StagingPrefix,StringComparison.Ordinal) || name.Length!=StagingPrefix.Length+10 ||
            !name[StagingPrefix.Length..].All(Uri.IsHexDigit))return;
        try
        {
            using var parent=GuardedDirectory.Pin(Path.GetDirectoryName(staging)!,operation,readOnly,needDelete:false);
            using var folder=parent.OpenExistingDirectory(name,needDelete:true,operation);
            var manifest=await BackupManifest.Read(folder.FullPath);
            if(!manifest.EncryptedSftp)return;
            using(var blobs=folder.OpenExistingDirectory("blobs",needDelete:true,operation))
            {
                foreach(var file in manifest.Contents())_=folder.TryDeleteFile(file.File.Replace('/','\\'),operation);
                blobs.DeleteEmpty(operation);
            }
            _=folder.TryDeleteFile("manifest.json",operation);
            folder.DeleteEmpty(operation);
        }
        catch(Exception cleanup) when(cleanup is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
    }

    internal static SftpSettings Configure(SftpSettingsEdit edit,SftpSettings? previous)
    {
        var host=edit.Host?.Trim();
        var user=edit.User?.Trim();
        var directory=edit.Directory?.Trim().TrimEnd('/');
        var fingerprint=edit.Fingerprint?.Trim().TrimEnd('=');
        if(string.IsNullOrEmpty(host) || host.Length>253 || Uri.CheckHostName(host)==UriHostNameType.Unknown ||
            edit.Port is <1 or >65535 || string.IsNullOrEmpty(user) || user.Length>256 || user.Any(char.IsControl) ||
            string.IsNullOrEmpty(directory) || directory.Length>1024 || !directory.StartsWith('/') ||
            directory.Contains('\\') || directory.Any(char.IsControl) || directory[1..].Split('/').Any(part=>part is "" or "." or "..") ||
            fingerprint is not {Length:50} || !fingerprint.StartsWith("SHA256:",StringComparison.Ordinal) ||
            !Convert.TryFromBase64String(fingerprint[7..]+"=",new byte[32],out var bytes) || bytes!=32)
            throw new ArgumentException("Укажи сервер, порт, имя пользователя, абсолютную папку и отпечаток ключа SHA256 в формате OpenSSH.");
        if(string.IsNullOrEmpty(edit.Password))
        {
            if(previous is null || !host.Equals(previous.Host,StringComparison.OrdinalIgnoreCase) || user!=previous.User ||
                edit.Port!=previous.Port || fingerprint!=previous.Fingerprint)
                throw new ArgumentException("Введи пароль для выбранных сервера, ключа и пользователя.");
            return previous with {Directory=directory};
        }
        if(edit.Password.Length>4096)throw new ArgumentException("Пароль SFTP слишком длинный.");
        var clear=Encoding.UTF8.GetBytes(edit.Password);
        try
        {
            var secret=Convert.ToBase64String(ProtectedData.Protect(clear,null,DataProtectionScope.CurrentUser));
            return new(host,edit.Port,user,directory,fingerprint,secret);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    private async Task<SftpClient> Connect(CancellationToken cancel)
    {
        var clear=ProtectedData.Unprotect(Convert.FromBase64String(settings.ProtectedPassword),null,DataProtectionScope.CurrentUser);
        SftpClient client;
        try
        {
            var info=new PasswordConnectionInfo(settings.Host,settings.Port,settings.User,Encoding.UTF8.GetString(clear))
                {Timeout=TimeSpan.FromSeconds(15)};
            client=new SftpClient(info){OperationTimeout=TimeSpan.FromSeconds(25),KeepAliveInterval=TimeSpan.FromSeconds(12)};
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
        var pinned=Convert.FromBase64String(settings.Fingerprint[7..]+"=");
        client.HostKeyReceived+=(_,key)=>key.CanTrust=CryptographicOperations.FixedTimeEquals(pinned,SHA256.HashData(key.HostKey));
        try
        {
            await client.ConnectAsync(cancel);
            var folder=await client.GetAttributesAsync(settings.Directory,cancel);
            if(!folder.IsDirectory || folder.IsSymbolicLink)throw new InvalidDataException("Папка SFTP недоступна.");
            return client;
        }
        catch { client.Dispose();throw; }
    }

    public async Task Check(CancellationToken cancel)
    {
        using var client=await Connect(cancel);
        var test=PathFor(".alexish-check-"+Guid.NewGuid().ToString("N"));
        await client.CreateDirectoryAsync(test,cancel);
        await client.DeleteDirectoryAsync(test,cancel);
    }

    public async Task Upload(string local,CancellationToken cancel,Action<long,long>? progress=null)
    {
        using var client=await Connect(cancel);
        var final=Path.GetFileName(local);
        var name=final+"-"+Guid.NewGuid().ToString("N")[..10]+".incomplete";
        var manifest=await BackupManifest.Read(local,cancel);
        if(!Backups.ManagedBackupName().IsMatch(final) || manifest.BackupSetId!=backupSetId)
            throw new InvalidDataException("Копия не принадлежит этому архиву.");
        try
        {
            var existing=await ReadManifest(client,final,cancel);
            if(existing.BackupSetId!=manifest.BackupSetId || existing.Created!=manifest.Created || existing.Database!=manifest.Database)
                throw new InvalidDataException("На сервере уже есть другая копия с таким именем.");
            return;
        }
        catch(SftpPathNotFoundException) { }

        await client.CreateDirectoryAsync(PathFor(name),cancel);
        await client.CreateDirectoryAsync(PathFor(name,"blobs"),cancel);
        var key=recoveryKey();
        var identity=final;
        var total=manifest.Contents().Sum(file=>file.Size);
        long done=0;
        progress?.Invoke(done,total);
        try
        {
            foreach(var file in manifest.Contents())
            {
                await using var source=File.OpenRead(Path.Combine(local,file.File));
                var savedSize=await PutEncrypted(client,name,file.File,identity,source,key,cancel);
                await using var saved=await client.OpenAsync(PathFor(name,file.File),FileMode.Open,FileAccess.Read,cancel);
                await using var verifier=new BackupDigest();
                await BackupEncryption.Read(saved,savedSize,verifier,key,identity+"/"+file.File,file.Size,cancel);
                if(verifier.Length!=file.Size || verifier.Finish()!=file.Sha256)
                    throw new InvalidDataException("Сервер SFTP сохранил файл с неверной контрольной суммой.");
                done+=file.Size;
                progress?.Invoke(done,total);
            }
            var bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest with {EncryptedSftp=true},Settings.Json);
            using var index=new MemoryStream(bytes,writable:false);
            await PutEncrypted(client,name,"manifest.json",identity,index,key,cancel);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        var verified=await ReadManifest(client,name,cancel,identity);
        if(verified.Database!=manifest.Database || verified.Workspace!=manifest.Workspace ||
            verified.PortableSettings!=manifest.PortableSettings || !verified.Files.SequenceEqual(manifest.Files))
            throw new InvalidDataException("Манифест SFTP не прошёл проверку.");
        if(await client.ExistsAsync(PathFor(final),cancel))throw new IOException("Имя резервной копии SFTP уже занято.");
        await client.RenameFileAsync(PathFor(name),PathFor(final),cancel);
    }

    public async Task<IReadOnlyList<RemoteBackup>> List(CancellationToken cancel)
    {
        using var client=await Connect(cancel);
        return await List(client,cancel);
    }

    private async Task<IReadOnlyList<RemoteBackup>> List(SftpClient client,CancellationToken cancel)
    {
        var entries=new List<RemoteBackup>();
        var candidates=0;
        await foreach(var folder in client.ListDirectoryAsync(settings.Directory,cancel))
        {
            if(!folder.IsDirectory || folder.IsSymbolicLink || !Backups.ManagedBackupName().IsMatch(folder.Name))continue;
            candidates++;
            try
            {
                var manifest=await ReadManifest(client,folder.Name,cancel);
                var bytes=manifest.Contents().Sum(file=>file.Size);
                entries.Add(new(folder.Name,manifest.Created,bytes,manifest.BackupSetId));
            }
            catch(Exception error) when(error is SftpPathNotFoundException or InvalidDataException or CryptographicException or
                System.Text.Json.JsonException or OverflowException or EndOfStreamException) { }
        }
        if(candidates>0 && entries.Count==0)
            throw new InvalidDataException("Проверь ключ восстановления и манифесты на сервере SFTP.");
        return entries.OrderByDescending(item=>item.Created).ToArray();
    }

    public async Task Expire(string newest,int days,CancellationToken cancel)
    {
        if(backupSetId==Guid.Empty || days is <1 or >3650)return;
        using var client=await Connect(cancel);
        var deadline=DateTimeOffset.UtcNow.AddDays(-days);
        foreach(var entry in await List(client,cancel))
        {
            if(entry.Name==newest || entry.BackupSetId!=backupSetId || entry.Created>=deadline ||
                !Backups.IsExpiredStamp(entry.Name,entry.Created,deadline))continue;
            var manifest=await ReadManifest(client,entry.Name,cancel);
            if(manifest.BackupSetId!=backupSetId || manifest.Created!=entry.Created)continue;
            var known=manifest.Contents().ToDictionary(file=>file.File,file=>(long?)BackupEncryption.EncryptedSize(file.Size),StringComparer.Ordinal);
            known.Add("manifest.json",null);
            if(!await OnlyKnownFiles(client,entry.Name,known,null,cancel) ||
                !await OnlyKnownFiles(client,entry.Name,known,"blobs",cancel) || known.Count!=0)continue;
            var retired=entry.Name+".expired";
            await client.RenameFileAsync(PathFor(entry.Name),PathFor(retired),cancel);
            foreach(var file in manifest.Contents())await client.DeleteFileAsync(PathFor(retired,file.File),cancel);
            await client.DeleteDirectoryAsync(PathFor(retired,"blobs"),cancel);
            await client.DeleteFileAsync(PathFor(retired,"manifest.json"),cancel);
            await client.DeleteDirectoryAsync(PathFor(retired),cancel);
        }
    }

    private async Task<bool> OnlyKnownFiles(SftpClient client,string name,Dictionary<string,long?> known,string? subfolder,CancellationToken cancel)
    {
        var hasBlobs=false;
        await foreach(var file in client.ListDirectoryAsync(PathFor(name,subfolder),cancel))
        {
            if(file.Name is "." or "..")continue;
            if(file.IsSymbolicLink)return false;
            if(subfolder is null && file.Name=="blobs" && file.IsDirectory){hasBlobs=true;continue;}
            var relative=subfolder is null?file.Name:subfolder+"/"+file.Name;
            if(!file.IsRegularFile || !known.Remove(relative,out var size) || size is not null && size!=file.Length)return false;
        }
        return subfolder is not null || hasBlobs;
    }

    public async Task Download(string name,string local,CancellationToken cancel,Action<long,long>? progress=null)
    {
        const string operation="загрузка резервной копии SFTP";
        if(!Backups.ManagedBackupName().IsMatch(name))throw new ArgumentException("Выбери завершённую резервную копию SFTP.");
        if(string.IsNullOrWhiteSpace(local))throw new ArgumentException("Не указан каталог загрузки SFTP.",nameof(local));
        var localFull=Path.GetFullPath(local);
        readOnly.EnsureWritable(localFull,"загрузка резервной копии SFTP");
        if(Directory.Exists(localFull)||File.Exists(localFull))throw new IOException("Каталог загрузки уже занят.");
        using var client=await Connect(cancel);
        var metadata=await client.GetAttributesAsync(PathFor(name),cancel);
        if(!metadata.IsDirectory || metadata.IsSymbolicLink)throw new InvalidDataException("Папка копии SFTP недоступна.");
        var manifest=await ReadManifest(client,name,cancel);
        var capacity=new DriveInfo(Path.GetPathRoot(localFull)!).AvailableFreeSpace;
        var total=manifest.Contents().Sum(file=>file.Size);
        StorageLocation.CheckCapacity(capacity,total);
        var localParent=Path.GetDirectoryName(localFull)??throw new IOException("У каталога загрузки нет родительской папки.");
        var localName=Path.GetFileName(localFull);
        using var parentDirectory=GuardedDirectory.PinOrCreate(localParent,operation,readOnly);
        using var localDirectory=parentDirectory.CreateNewDirectory(localName,operation);
        using(var blobs=localDirectory.CreateNewDirectory("blobs",operation)){}
        long done=0;
        progress?.Invoke(done,total);
        var key=recoveryKey();
        var created=new List<string>();
        try
        {
            foreach(var file in manifest.Contents())
            {
                var path=PathFor(name,file.File);
                var size=(await client.GetAttributesAsync(path,cancel)).Size;
                await using var remote=await client.OpenAsync(path,FileMode.Open,FileAccess.Read,cancel);
                var relative=file.File.Replace('/','\\');
                if(size!=BackupEncryption.EncryptedSize(file.Size))throw new InvalidDataException("Размер файла на сервере SFTP не совпал.");
                await using(var target=localDirectory.OpenNewFile(relative,FileShare.None,operation))
                {
                    created.Add(relative);
                    await BackupEncryption.Read(remote,size,target,key,name+"/"+file.File,file.Size,cancel);
                }
                await file.Verify(localDirectory.FullPath,cancel);
                done+=file.Size;
                progress?.Invoke(done,total);
            }
            using var saved=localDirectory.OpenNewFile("manifest.json",FileShare.None,operation);
            created.Add("manifest.json");
            System.Text.Json.JsonSerializer.Serialize(saved,manifest,Settings.Json);
            saved.Flush();
        }
        catch
        {
            try
            {
                foreach(var path in created)_=localDirectory.TryDeleteFile(path,operation);
                localDirectory.DeleteDirectory("blobs",false,operation);
                localDirectory.DeleteEmpty(operation);
            }
            catch(Exception cleanup) when(cleanup is IOException or UnauthorizedAccessException) { }
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private async Task<BackupManifest> ReadManifest(SftpClient client,string name,CancellationToken cancel,string? identity=null)
    {
        var path=PathFor(name,"manifest.json");
        var size=(await client.GetAttributesAsync(path,cancel)).Size;
        await using var file=await client.OpenAsync(path,FileMode.Open,FileAccess.Read,cancel);
        using var buffer=new MemoryStream();
        var key=recoveryKey();
        try { await BackupEncryption.Read(file,size,buffer,key,(identity??name)+"/manifest.json",128*1024*1024,cancel); }
        finally { CryptographicOperations.ZeroMemory(key); }
        buffer.Position=0;
        var manifest=await BackupManifest.Read(buffer,cancel);
        if(!manifest.EncryptedSftp)throw new InvalidDataException("Неверный формат копии SFTP.");
        return manifest;
    }

    private async Task<long> PutEncrypted(SftpClient client,string name,string file,string identity,Stream source,byte[] key,CancellationToken cancel)
    {
        var path=PathFor(name,file);
        await using(var remote=await client.OpenAsync(path,FileMode.CreateNew,FileAccess.Write,cancel))
            await BackupEncryption.Write(source,remote,key,identity+"/"+file,cancel);
        var saved=await client.GetAttributesAsync(path,cancel);
        if(saved.Size!=BackupEncryption.EncryptedSize(source.Length))
            throw new InvalidDataException("Сервер SFTP сохранил файл не полностью.");
        return saved.Size;
    }

    private string PathFor(string name,string? file=null)=>settings.Directory+"/"+name+(file is null?"":"/"+file);
}

internal sealed record RemoteBackup(string Name,DateTimeOffset Created,long Size,[property:JsonIgnore]Guid? BackupSetId);
