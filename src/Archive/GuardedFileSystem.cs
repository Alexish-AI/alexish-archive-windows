using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Alexish.Archive;

internal enum GuardedDirectoryMode
{
    OpenExisting=1,
    CreateNew=2,
    OpenOrCreate=3,
}

internal readonly record struct GuardedDirectoryIdentity(uint VolumeSerialNumber,ulong FileIndex);

/// <summary>
/// A pinned local directory and its ancestors. Directories are opened with
/// FILE_FLAG_OPEN_REPARSE_POINT, inspected through their handles, and kept
/// without FILE_SHARE_DELETE while the lease is alive. Children are created,
/// opened, deleted and renamed relative to these handles with NtCreateFile
/// and SetFileInformationByHandle, so a path swap cannot redirect the action.
/// </summary>
internal sealed class GuardedDirectory:IDisposable
{
    // A directory opened for deletion/rename is exclusive against every other
    // opener on Windows because its handle does not share FILE_SHARE_DELETE and
    // asks for DELETE access. Nested work inside such a directory (settings,
    // schema marker, a storage switch) must reuse that already verified lease
    // instead of opening the same path a second time. The registry only shares
    // handles created by this process; external opens still observe the same
    // Windows sharing conflict and cannot rename or replace the pinned path.
    private sealed class Lease
    {
        internal readonly List<SafeFileHandle> Handles;
        internal int References=1;
        internal bool Registered;
        internal bool Released;
        internal string? Key;
        internal Lease(List<SafeFileHandle> handles){Handles=handles;}
        internal SafeFileHandle Handle=>Handles[^1];
    }
    private static readonly object registryGate=new();
    private static readonly Dictionary<string,Lease> deleteLeases=new(StringComparer.OrdinalIgnoreCase);
    private readonly Lease lease;
    private readonly ReadOnlyFolderGuard guard;
    private readonly string operation;
    private readonly bool canDelete;
    private bool deleteHandle;
    private GuardedDirectoryIdentity? renameIdentity;
    private bool renameRegistration;
    private bool disposed;

    private GuardedDirectory(Lease lease,string fullPath,ReadOnlyFolderGuard guard,string operation,bool canDelete)
    {
        this.lease=lease;FullPath=fullPath;this.guard=guard;this.operation=operation;this.canDelete=canDelete;
        deleteHandle=canDelete;
    }

    internal string FullPath { get; private set; }

    private void RequireDeleteRight(string operation)
    {
        if(!canDelete)
            throw GuardedPolicy.Denied(operation,"дескриптор открыт без права удаления или переименования каталога.");
    }
    private void RequireCurrentDeleteHandle(string operation)
    {
        RequireDeleteRight(operation);
        if(!deleteHandle||lease.Handle.IsClosed||lease.Handle.IsInvalid)
            throw GuardedPolicy.Denied(operation,"дескриптор каталога не имеет действующего права удаления.");
    }
    private bool BeginExclusiveMutation(string operation)
    {
        lock(registryGate)
        {
            if(lease.Released||lease.References!=1)
                throw new IOException("Каталог ещё используется другой операцией.");
            var wasRegistered=lease.Registered;
            if(wasRegistered&&lease.Key is string key&&deleteLeases.TryGetValue(key,out var current)&&ReferenceEquals(current,lease))
                deleteLeases.Remove(key);
            lease.Registered=false;lease.Key=null;
            return wasRegistered;
        }
    }
    private void RestoreRegistration(bool wasRegistered,string path)
    {
        if(!wasRegistered)return;
        lock(registryGate)
        {
            if(lease.Released||lease.Registered||deleteLeases.ContainsKey(path))return;
            deleteLeases[path]=lease;lease.Registered=true;lease.Key=path;
        }
    }

    private static void RegisterExclusive(Lease lease,string path)
    {
        lock(registryGate)
        {
            if(!deleteLeases.TryAdd(path,lease))
                throw new IOException("Каталог уже удерживается другой операцией.");
            lease.Registered=true;lease.Key=path;
        }
    }

    private static SafeFileHandle OpenRenamedDirectory(SafeFileHandle parent,string name,bool needDelete,string operation)
    {
        // Directory.Move is synchronous, but a just-renamed directory can
        // briefly return NOT_FOUND to a handle-relative open on Windows (file
        // system filters and antivirus may observe the old name for a moment).
        // The move already succeeded; retry only this reopen with the requested
        // delete capability (a wrapper that legally had it must keep it).
        for(var attempt=0;;attempt++)
        {
            try{return SafeNative.OpenDirectoryRelative(parent,name,GuardedDirectoryMode.OpenExisting,needDelete,operation);}
            catch(IOException) when(attempt<40){Thread.Sleep(50);}
        }
    }

    internal static GuardedDirectory Pin(string path,string operation,ReadOnlyFolderGuard? guard=null,bool create=false,bool needDelete=false)
    {
        guard??=ProtectedDownloads.Current;
        guard.EnsureUsable(operation);
        var full=PreparePath(path,operation);
        guard.EnsureWritable(full,operation);
        if(!needDelete)
        {
            lock(registryGate)
                if(deleteLeases.TryGetValue(full,out var active)&&!active.Released)
                {
                    guard.EnsureHandleWritable(active.Handle,operation);
                    active.References++;
                    return new GuardedDirectory(active,full,guard,operation,canDelete:false);
                }
        }
        var components=full[3..].Split('\\',StringSplitOptions.RemoveEmptyEntries);
        if(needDelete&&components.Length==0)throw GuardedPolicy.Denied(operation,"корневой каталог диска нельзя удалить или переименовать.");
        var handles=new List<SafeFileHandle>();
        try
        {
            var root=SafeNative.OpenRootDirectory(full[..3],operation);
            handles.Add(root);
            SafeNative.EnsureNotReparse(root,operation);
            guard.EnsureHandleWritable(root,operation);
            _=SafeNative.LocalFinalPath(root,operation);
            var current=root;
            for(var index=0;index<components.Length;index++)
            {
                var directory=SafeNative.OpenDirectoryRelative(current,components[index],
                    create?GuardedDirectoryMode.OpenOrCreate:GuardedDirectoryMode.OpenExisting,
                    needDelete&&index==components.Length-1,operation);
                handles.Add(directory);
                SafeNative.EnsureNotReparse(directory,operation);
                guard.EnsureHandleWritable(directory,operation);
                _=SafeNative.LocalFinalPath(directory,operation);
                current=directory;
            }
            var final=SafeNative.LocalFinalPath(current,operation);
            var lease=new Lease(handles);
            var result=new GuardedDirectory(lease,final,guard,operation,canDelete:needDelete);
            if(needDelete)RegisterExclusive(lease,final);
            handles=null!;
            return result;
        }
        catch
        {
            if(handles is not null)for(var index=handles.Count-1;index>=0;index--)handles[index].Dispose();
            throw;
        }
    }

    internal static GuardedDirectory PinOrCreate(string path,string operation,ReadOnlyFolderGuard? guard=null)=>
        Pin(path,operation,guard,create:true,needDelete:false);

    internal GuardedDirectory OpenChild(string name,GuardedDirectoryMode mode,bool needDelete,string? operation=null)
    {
        ThrowIfDisposed();
        var op=operation??this.operation;
        SafeNative.ValidateLeaf(name,op);
        var child=SafeNative.OpenDirectoryRelative(lease.Handle,name,mode,needDelete,op);
        try
        {
            SafeNative.EnsureNotReparse(child,op);
            guard.EnsureHandleWritable(child,op);
            var final=SafeNative.LocalFinalPath(child,op);
            var lease=new Lease(new List<SafeFileHandle>{child});
            var result=new GuardedDirectory(lease,final,guard,op,canDelete:needDelete);
            if(needDelete)RegisterExclusive(lease,final);
            return result;
        }
        catch { child.Dispose();throw; }
    }

    internal GuardedDirectory CreateNewDirectory(string name,string operation)=>
        OpenChild(name,GuardedDirectoryMode.CreateNew,needDelete:true,operation);

    internal GuardedDirectory OpenExistingDirectory(string name,bool needDelete,string operation)=>
        OpenChild(name,GuardedDirectoryMode.OpenExisting,needDelete,operation);

    internal GuardedDirectory CreateDirectory(string name,string operation)=>
        OpenChild(name,GuardedDirectoryMode.CreateNew,needDelete:false,operation);

    internal void EnsureRelativeDirectory(string relative,string operation)
    {
        ThrowIfDisposed();
        var parts=RelativeParts(relative,operation);
        if(parts.Length==0)return;
        var opened=new List<SafeFileHandle>();
        try
        {
            var current=lease.Handle;
            foreach(var part in parts)
            {
                var next=SafeNative.OpenDirectoryRelative(current,part,GuardedDirectoryMode.OpenOrCreate,false,operation);
                opened.Add(next);
                SafeNative.EnsureNotReparse(next,operation);
                guard.EnsureHandleWritable(next,operation);
                _=SafeNative.LocalFinalPath(next,operation);
                current=next;
            }
        }
        finally { for(var index=opened.Count-1;index>=0;index--)opened[index].Dispose(); }
    }

    private GuardedDirectory? OpenDescendantLease(string[] parts,string operation)
    {
        if(parts.Length==0)return null;
        var opened=new List<SafeFileHandle>();
        try
        {
            var current=lease.Handle;
            foreach(var part in parts)
            {
                var next=SafeNative.OpenDirectoryRelative(current,part,GuardedDirectoryMode.OpenExisting,false,operation);
                opened.Add(next);
                SafeNative.EnsureNotReparse(next,operation);
                guard.EnsureHandleWritable(next,operation);
                _=SafeNative.LocalFinalPath(next,operation);
                current=next;
            }
            var final=SafeNative.LocalFinalPath(current,operation);
            var nested=new GuardedDirectory(new Lease(opened),final,guard,operation,canDelete:false);
            opened=null!;
            return nested;
        }
        catch
        {
            if(opened is not null)for(var index=opened.Count-1;index>=0;index--)opened[index].Dispose();
            throw;
        }
    }

    internal FileStream OpenFile(string relative,FileMode mode,FileAccess access,FileShare share,string operation)
    {
        ThrowIfDisposed();
        if(mode is not (FileMode.Open or FileMode.Create or FileMode.CreateNew or FileMode.OpenOrCreate))
            throw new ArgumentOutOfRangeException(nameof(mode));
        var parts=RelativeParts(relative,operation);
        if(parts.Length==0)throw GuardedPolicy.Denied(operation,"не указано имя файла.");
        var leaf=parts[^1];
        var parentLease=OpenDescendantLease(parts[..^1],operation);
        var parent=parentLease??this;
        SafeFileHandle? file=null;
        FileStream? stream=null;
        try
        {
            file=SafeNative.OpenFileRelative(parent.lease.Handle,leaf,access,share,mode,operation);
            SafeNative.EnsureNotReparse(file,operation);
            guard.EnsureHandleWritable(file,operation);
            _=SafeNative.LocalFinalPath(file,operation);
            // A hard link placed outside Downloads can alias a file inside the
            // protected folder. Truncating or writing through that name would
            // change protected content while the final path looks external.
            // Reads stay allowed; writes to files with more than one link fail
            // closed before the stream can modify anything.
            if((access&FileAccess.Write)!=0)SafeNative.EnsureNoHardLinks(file,operation);
            stream=new GuardedFileStream(file,access,parentLease);
            file=null;
            parentLease=null;
            if(mode==FileMode.Create)stream.SetLength(0);
            return stream;
        }
        catch
        {
            stream?.Dispose();
            file?.Dispose();
            parentLease?.Dispose();
            throw;
        }
    }

    internal FileStream OpenNewFile(string relative,FileShare share,string operation)=>
        OpenFile(relative,FileMode.CreateNew,FileAccess.Write,share,operation);

    internal FileStream CreateSpool(string prefix,string operation)
    {
        ThrowIfDisposed();
        var name=prefix+Guid.NewGuid().ToString("N");
        SafeNative.ValidateLeaf(name,operation);
        SafeFileHandle? file=null;
        try
        {
            file=SafeNative.OpenSpool(lease.Handle,name,operation);
            SafeNative.EnsureNotReparse(file,operation);
            guard.EnsureHandleWritable(file,operation);
            _=SafeNative.LocalFinalPath(file,operation);
            var stream=new GuardedFileStream(file,FileAccess.ReadWrite,null);
            file=null;
            return stream;
        }
        catch{file?.Dispose();throw;}
    }

    internal FileStream OpenExistingFile(string relative,FileAccess access,FileShare share,string operation)=>
        OpenFile(relative,FileMode.Open,access,share,operation);

    internal FileStream OpenExistingForDeletion(string relative,string operation)
    {
        ThrowIfDisposed();
        var parts=RelativeParts(relative,operation);
        if(parts.Length==0)throw GuardedPolicy.Denied(operation,"не указано имя файла.");
        var parentLease=OpenDescendantLease(parts[..^1],operation);
        var parent=parentLease??this;
        SafeFileHandle? file=null;
        try
        {
            file=SafeNative.OpenFileForDeleteRead(parent.lease.Handle,parts[^1],operation);
            SafeNative.EnsureNotReparse(file,operation);
            guard.EnsureHandleWritable(file,operation);
            _=SafeNative.LocalFinalPath(file,operation);
            SafeNative.EnsureNoHardLinks(file,operation);
            var stream=new GuardedFileStream(file,FileAccess.Read,parentLease);
            file=null;parentLease=null;
            return stream;
        }
        catch
        {
            file?.Dispose();
            parentLease?.Dispose();
            throw;
        }
    }

    internal void WriteAllText(string relative,string text,string operation)
    {
        var bytes=new UTF8Encoding(false).GetBytes(text);
        WriteAllBytes(relative,bytes,operation);
    }

    internal void WriteAllBytes(string relative,byte[] bytes,string operation)
    {
        using var output=OpenFile(relative,FileMode.Create,FileAccess.Write,FileShare.Read,operation);
        output.Write(bytes,0,bytes.Length);
        output.Flush(true);
    }

    internal void AppendAllText(string relative,string text,string operation)
    {
        var bytes=new UTF8Encoding(false).GetBytes(text);
        for(var attempt=0;;attempt++)
        {
            try
            {
                using var output=OpenFile(relative,FileMode.Open,FileAccess.Write,FileShare.Read,operation);
                output.Seek(0,SeekOrigin.End);
                output.Write(bytes,0,bytes.Length);
                output.Flush(true);
                return;
            }
            catch(FileNotFoundException) when(attempt==0)
            {
                try
                {
                    using var created=OpenNewFile(relative,FileShare.Read,operation);
                    created.Write(bytes,0,bytes.Length);
                    created.Flush(true);
                    return;
                }
                catch(IOException) when(attempt==0) { }
            }
        }
    }

    internal void CopyFileFrom(string source,string destinationRelative,string operation)
    {
        using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        using var output=OpenNewFile(destinationRelative,FileShare.None,operation);
        input.CopyTo(output,65536);
        output.Flush(true);
    }

    internal bool TryDeleteFile(string relative,string operation)
    {
        ThrowIfDisposed();
        var parts=RelativeParts(relative,operation);
        if(parts.Length==0)return false;
        var parentLease=OpenDescendantLease(parts[..^1],operation);
        var parent=parentLease??this;
        try
        {
            using var file=SafeNative.OpenFileForDelete(parent.lease.Handle,parts[^1],operation);
            SafeNative.EnsureNotReparse(file,operation);
            guard.EnsureHandleWritable(file,operation);
            _=SafeNative.LocalFinalPath(file,operation);
            SafeNative.EnsureNoHardLinks(file,operation);
            SafeNative.DeleteHandle(file,operation);
            return true;
        }
        catch(FileNotFoundException){return false;}
        finally { parentLease?.Dispose(); }
    }

    internal void RenameFile(string relative,string newRelative,bool replace,string operation)
    {
        ThrowIfDisposed();
        var oldParts=RelativeParts(relative,operation);
        var newParts=RelativeParts(newRelative,operation);
        if(oldParts.Length==0||newParts.Length==0||
            !oldParts[..^1].SequenceEqual(newParts[..^1],StringComparer.OrdinalIgnoreCase))
            throw GuardedPolicy.Denied(operation,"переименование между разными каталогами не поддерживается защищённым помощником.");
        var newName=newParts[^1];
        SafeNative.ValidateLeaf(newName,operation);
        var parentLease=OpenDescendantLease(oldParts[..^1],operation);
        var parent=parentLease??this;
        try
        {
            using var file=SafeNative.OpenFileForRename(parent.lease.Handle,oldParts[^1],operation);
            SafeNative.EnsureNotReparse(file,operation);
            guard.EnsureHandleWritable(file,operation);
            _=SafeNative.LocalFinalPath(file,operation);
            SafeNative.EnsureNoHardLinks(file,operation);
            // SetFileInformationByHandle(FileRenameInfo) rejects a non-null
            // RootDirectory on current Windows. The parent is still pinned
            // without FILE_SHARE_DELETE, so its path cannot be swapped while
            // MoveFile renames the checked directory entry itself.
            File.Move(Path.Combine(parent.FullPath,oldParts[^1]),Path.Combine(parent.FullPath,newName),replace);
        }
        finally { parentLease?.Dispose(); }
    }

    private SafeFileHandle OpenVerifiedSource(SafeFileHandle parent,string name,bool needDelete,string operation)
    {
        var handle=SafeNative.OpenDirectoryRelative(parent,name,GuardedDirectoryMode.OpenExisting,needDelete,operation);
        try
        {
            SafeNative.EnsureNotReparse(handle,operation);
            guard.EnsureHandleWritable(handle,operation);
            _=SafeNative.LocalFinalPath(handle,operation);
            var identity=SafeNative.DirectoryIdentity(handle,operation);
            if(renameIdentity is { } known&&known!=identity)
                throw new IOException("Исходный каталог больше не совпадает с проверенным каталогом.");
            renameIdentity=identity;
            return handle;
        }
        catch { handle.Dispose();throw; }
    }
    private void EnsureRenameHandle(SafeFileHandle parent,string oldName,string operation)
    {
        var current=lease.Handle;
        if(!current.IsClosed&&!current.IsInvalid&&deleteHandle)
        {
            var actual=SafeNative.DirectoryIdentity(current,operation);
            if(renameIdentity is { } known&&known!=actual)
                throw new IOException("Исходный каталог больше не совпадает с проверенным каталогом.");
            renameIdentity=actual;
            return;
        }
        if(!current.IsClosed&&!current.IsInvalid)
        {
            current.Dispose();
            lock(registryGate)
            {
                if(lease.Registered&&lease.Key is string key&&deleteLeases.TryGetValue(key,out var active)&&ReferenceEquals(active,lease))
                    deleteLeases.Remove(key);
                lease.Registered=false;lease.Key=null;
            }
        }
        // A temporary sharing lock can prevent reopening with DELETE even
        // though the source still exists. The previous attempt returned its
        // original error; once the lock is gone this call reopens by the
        // pinned parent name and accepts the object only by file identity.
        var reopened=OpenVerifiedSource(parent,oldName,true,operation);
        lease.Handles.Add(reopened);
        deleteHandle=true;
    }
    private void TryRestoreSourceAfterFailedRename(SafeFileHandle parent,string oldFull,string operation)
    {
        var oldName=Path.GetFileName(oldFull);
        SafeFileHandle? restored=null;
        try
        {
            // Prefer the original DELETE-capable lease. If a transient sharing
            // lock still blocks it, retain a read/write identity-confirmed
            // handle so the next retry can upgrade after the lock is released.
            try { restored=OpenVerifiedSource(parent,oldName,true,operation);deleteHandle=true; }
            catch(Exception first) when(first is IOException or UnauthorizedAccessException)
            {
                restored=OpenVerifiedSource(parent,oldName,false,operation);
                deleteHandle=false;
            }
            lease.Handles.Add(restored);
            restored=null;
            RestoreRegistration(renameRegistration,oldFull);
        }
        catch
        {
            restored?.Dispose();
            // The original rename failure is rethrown by the caller. The next
            // call may try to reacquire the verified source again if the
            // temporary lock has disappeared; a missing/replaced directory
            // will fail the identity check instead.
        }
    }
    internal void RenameTo(string newName,bool replace,string operation)
    {
        RequireDeleteRight(operation);
        ThrowIfDisposed();
        SafeNative.ValidateLeaf(newName,operation);
        var parentPath=Path.GetDirectoryName(FullPath)??throw GuardedPolicy.Denied(operation,"не удалось определить родительский каталог.");
        using var parent=Pin(parentPath,operation,guard);
        var oldFull=FullPath;
        var newFull=Path.Combine(parent.FullPath,newName);
        EnsureRenameHandle(parent.lease.Handle,Path.GetFileName(oldFull),operation);
        var identity=renameIdentity??throw new IOException("Тождество исходного каталога не подтверждено.");
        var wasRegistered=BeginExclusiveMutation(operation);
        if(wasRegistered)renameRegistration=true;
        lease.Handle.Dispose();
        try
        {
            Directory.Move(oldFull,newFull);
        }
        catch(Exception original) when(original is IOException or UnauthorizedAccessException or ArgumentException)
        {
            TryRestoreSourceAfterFailedRename(parent.lease.Handle,oldFull,operation);
            throw;
        }
        var reopened=OpenRenamedDirectory(parent.lease.Handle,newName,true,operation);
        if(SafeNative.DirectoryIdentity(reopened,operation)!=identity)
        {
            reopened.Dispose();
            throw new IOException("Переименованный каталог не совпадает с проверенным исходным каталогом.");
        }
        lease.Handles.Add(reopened);
        deleteHandle=true;
        FullPath=newFull;
        if(renameRegistration)
        {
            RegisterExclusive(lease,newFull);
            renameRegistration=false;
        }
    }

    internal void RenameDirectory(string oldName,string newName,bool replace,string operation)
    {
        ThrowIfDisposed();
        using var child=OpenChild(oldName,GuardedDirectoryMode.OpenExisting,needDelete:true,operation);
        SafeNative.ValidateLeaf(newName,operation);
        SafeNative.EnsureNotReparse(child.lease.Handle,operation);
        guard.EnsureHandleWritable(child.lease.Handle,operation);
        var identity=SafeNative.DirectoryIdentity(child.lease.Handle,operation);
        var oldFull=child.FullPath;
        var newFull=Path.Combine(FullPath,newName);
        child.BeginExclusiveMutation(operation);
        child.lease.Handle.Dispose();
        Directory.Move(oldFull,newFull);
        var reopened=OpenRenamedDirectory(lease.Handle,newName,true,operation);
        if(SafeNative.DirectoryIdentity(reopened,operation)!=identity)
        {
            reopened.Dispose();
            throw new IOException("Переименованный каталог не совпадает с проверенным исходным каталогом.");
        }
        child.lease.Handles.Add(reopened);
        child.deleteHandle=true;
        child.FullPath=newFull;
    }

    internal void DeleteEmpty(string operation)
    {
        RequireCurrentDeleteHandle(operation);
        ThrowIfDisposed();
        var wasRegistered=BeginExclusiveMutation(operation);
        try
        {
            SafeNative.EnsureNotReparse(lease.Handle,operation);
            guard.EnsureHandleWritable(lease.Handle,operation);
            SafeNative.DeleteHandle(lease.Handle,operation);
        }
        catch
        {
            RestoreRegistration(wasRegistered,FullPath);
            throw;
        }
    }

    internal void DeleteDirectory(string name,bool recursive,string operation)
    {
        using var child=OpenChild(name,GuardedDirectoryMode.OpenExisting,needDelete:true,operation);
        if(recursive)child.DeleteTree(operation);
        child.DeleteEmpty(operation);
    }

    internal void DeleteTree(string operation)
    {
        RequireCurrentDeleteHandle(operation);
        ThrowIfDisposed();
        var root=FullPath;
        var wasRegistered=BeginExclusiveMutation(operation);
        try
        {
            foreach(var entry in Directory.EnumerateFileSystemEntries(FullPath))
            {
                var name=Path.GetFileName(entry);
                SafeNative.ValidateLeaf(name,operation);
                var attributes=File.GetAttributes(entry);
                if((attributes&FileAttributes.ReparsePoint)!=0)
                    throw GuardedPolicy.Denied(operation,"в очищаемом каталоге обнаружена символическая ссылка или junction.");
                if((attributes&FileAttributes.Directory)!=0)
                {
                    using var child=OpenChild(name,GuardedDirectoryMode.OpenExisting,needDelete:true,operation);
                    child.DeleteTree(operation);
                    child.DeleteEmpty(operation);
                }
                else
                {
                    _=TryDeleteFile(name,operation);
                }
            }
        }
        finally { RestoreRegistration(wasRegistered,root); }
    }

    private static string PreparePath(string path,string operation)
    {
        string full;
        try{full=ReadOnlyFolderGuard.Normalize(path);}
        catch(Exception error) when(error is ArgumentException or IOException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            throw GuardedPolicy.Denied(operation,"не удалось надёжно нормализовать путь.");
        }
        if(full.Length<3||!char.IsAsciiLetter(full[0])||full[1]!=':'||full[2]!='\\'||full.StartsWith(@"\\",StringComparison.Ordinal))
            throw GuardedPolicy.Denied(operation,"поддерживаются только локальные абсолютные пути на диске.");
        if(full.Length>3)
            foreach(var component in full[3..].Split('\\',StringSplitOptions.RemoveEmptyEntries))
                SafeNative.ValidateLeaf(component,operation);
        return full;
    }

    private static string[] RelativeParts(string relative,string operation)
    {
        if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative))
            throw GuardedPolicy.Denied(operation,"относительный путь не указан или является абсолютным.");
        var normalized=relative.Replace('/','\\');
        var parts=new List<string>();
        foreach(var part in normalized.Split('\\',StringSplitOptions.None))
        {
            if(part==".")continue;
            if(part.Length==0||part=="..")
                throw GuardedPolicy.Denied(operation,"относительный путь содержит недопустимый компонент.");
            SafeNative.ValidateLeaf(part,operation);
            parts.Add(part);
        }
        return parts.ToArray();
    }

    private void ThrowIfDisposed()
    {
        if(disposed)throw new ObjectDisposedException(nameof(GuardedDirectory));
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        List<SafeFileHandle>? release=null;
        lock(registryGate)
        {
            if(lease.Released)return;
            lease.References--;
            if(lease.References!=0)return;
            lease.Released=true;
            if(lease.Registered&&lease.Key is string key&&deleteLeases.TryGetValue(key,out var current)&&ReferenceEquals(current,lease))
                deleteLeases.Remove(key);
            lease.Registered=false;lease.Key=null;
            release=lease.Handles;
        }
        for(var index=release.Count-1;index>=0;index--)release[index].Dispose();
    }
}

internal sealed class GuardedFileStream:FileStream
{
    private readonly GuardedDirectory? lease;

    internal GuardedFileStream(SafeFileHandle handle,FileAccess access,GuardedDirectory? lease)
        :base(handle,access,65536,isAsync:false)
    {
        this.lease=lease;
    }

    protected override void Dispose(bool disposing)
    {
        try{base.Dispose(disposing);}
        finally{if(disposing)lease?.Dispose();}
    }
}

internal static class GuardedPolicy
{
    internal static UnauthorizedAccessException Denied(string operation,string reason)=>
        new($"Операция «{operation}» заблокирована защитой папки «Загрузки»: {reason}");
}

[StructLayout(LayoutKind.Sequential)]
internal struct SafeUnicodeString
{
    public ushort Length;
    public ushort MaximumLength;
    public IntPtr Buffer;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SafeIoStatusBlock
{
    public IntPtr Status;
    public IntPtr Information;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SafeObjectAttributes
{
    public uint Length;
    public IntPtr RootDirectory;
    public IntPtr ObjectName;
    public uint Attributes;
    public IntPtr SecurityDescriptor;
    public IntPtr SecurityQualityOfService;
}

[StructLayout(LayoutKind.Sequential)]
internal struct SafeAttributeTagInfo
{
    public uint FileAttributes;
    public uint ReparseTag;
}

internal static class SafeNative
{
    private const uint Synchronize=0x00100000;
    private const uint ReadAttributes=0x00000080;
    private const uint Traverse=0x00000020;
    private const uint Delete=0x00010000;
    private const uint GenericRead=0x80000000;
    private const uint GenericWrite=0x40000000;
    private const uint ObjCaseInsensitive=0x40;
    private const uint ObjDontReparse=0x1000;
    private const uint FileDirectoryFile=0x00000001;
    private const uint FileNonDirectoryFile=0x00000040;
    private const uint FileOpenReparsePoint=0x00200000;
    private const uint FileDeleteOnClose=0x00001000;
    private const uint FileSynchronousIoNonAlert=0x00000020;
    private const uint FileNormal=0x00000080;
    private const uint AccessDeniedStatus=0xC0000022u;
    private const uint ReparseEncounteredStatus=0xC000050Bu;
    private const uint NotFoundStatus=0xC0000034u;
    private const uint PathNotFoundStatus=0xC000003Au;
    private const uint NoSuchFileStatus=0xC000000Fu;

    internal static SafeFileHandle OpenRootDirectory(string root,string operation)
    {
        var handle=CreateFileW(root,Synchronize|ReadAttributes|Traverse,3,IntPtr.Zero,
            3,0x02200000,IntPtr.Zero);
        if(handle.IsInvalid)
        {
            var error=Marshal.GetLastWin32Error();
            handle.Dispose();
            throw Win32Error(error,operation);
        }
        return handle;
    }

    internal static SafeFileHandle OpenDirectoryRelative(SafeFileHandle parent,string name,GuardedDirectoryMode mode,
        bool needDelete,string operation)
    {
        var access=Synchronize|ReadAttributes|Traverse|(needDelete?Delete:0);
        return CreateRelative(parent,name,access,3,(uint)mode,
            FileDirectoryFile|FileOpenReparsePoint|FileSynchronousIoNonAlert,operation);
    }

    internal static SafeFileHandle OpenFileRelative(SafeFileHandle parent,string name,FileAccess access,FileShare share,
        FileMode mode,string operation)
    {
        var desired=Synchronize|ReadAttributes;
        if((access&FileAccess.Read)!=0)desired|=GenericRead;
        if((access&FileAccess.Write)!=0)desired|=GenericWrite;
        var disposition=mode switch
        {
            FileMode.Open=>1u,
            FileMode.CreateNew=>2u,
            FileMode.Create or FileMode.OpenOrCreate=>3u,
            _=>throw new ArgumentOutOfRangeException(nameof(mode)),
        };
        return CreateRelative(parent,name,desired,ShareMask(share),disposition,
            FileNonDirectoryFile|FileOpenReparsePoint|FileSynchronousIoNonAlert,operation);
    }

    internal static SafeFileHandle OpenFileForDelete(SafeFileHandle parent,string name,string operation)=>
        CreateRelative(parent,name,Synchronize|ReadAttributes|Delete,ShareMask(FileShare.Read|FileShare.Write|FileShare.Delete),
            1,FileNonDirectoryFile|FileOpenReparsePoint|FileSynchronousIoNonAlert,operation);

    internal static SafeFileHandle OpenFileForRename(SafeFileHandle parent,string name,string operation)=>
        CreateRelative(parent,name,Synchronize|ReadAttributes|Delete,ShareMask(FileShare.Read|FileShare.Write|FileShare.Delete),
            1,FileNonDirectoryFile|FileOpenReparsePoint|FileSynchronousIoNonAlert,operation);

    internal static SafeFileHandle OpenFileForDeleteRead(SafeFileHandle parent,string name,string operation)=>
        CreateRelative(parent,name,Synchronize|ReadAttributes|Delete|GenericRead,
            ShareMask(FileShare.Read|FileShare.Write|FileShare.Delete),
            1,FileNonDirectoryFile|FileOpenReparsePoint|FileSynchronousIoNonAlert,operation);

    internal static SafeFileHandle OpenSpool(SafeFileHandle parent,string name,string operation)=>
        CreateRelative(parent,name,Synchronize|ReadAttributes|GenericRead|GenericWrite|Delete,0,2,
            FileNonDirectoryFile|FileOpenReparsePoint|FileSynchronousIoNonAlert|FileDeleteOnClose,operation);

    private static uint ShareMask(FileShare share)
    {
        uint mask=0;
        if((share&FileShare.Read)!=0)mask|=1;
        if((share&FileShare.Write)!=0)mask|=2;
        if((share&FileShare.Delete)!=0)mask|=4;
        return mask;
    }

    private static SafeFileHandle CreateRelative(SafeFileHandle parent,string name,uint desired,uint share,uint disposition,
        uint options,string operation)
    {
        if(parent.IsInvalid||parent.IsClosed||string.IsNullOrEmpty(name)||name.Length>32765)
            throw GuardedPolicy.Denied(operation,"некорректный дескриптор каталога или имя объекта.");
        var nameBytes=Marshal.StringToHGlobalUni(name);
        var stringPointer=Marshal.AllocHGlobal(Marshal.SizeOf<SafeUnicodeString>());
        try
        {
            var unicode=new SafeUnicodeString
            {
                Length=(ushort)(name.Length*2),MaximumLength=(ushort)((name.Length+1)*2),Buffer=nameBytes,
            };
            Marshal.StructureToPtr(unicode,stringPointer,false);
            var attributes=new SafeObjectAttributes
            {
                Length=(uint)Marshal.SizeOf<SafeObjectAttributes>(),
                RootDirectory=parent.DangerousGetHandle(),
                ObjectName=stringPointer,
                Attributes=ObjCaseInsensitive|ObjDontReparse,
            };
            long allocation=0;
            var status=NtCreateFile(out var raw,desired,ref attributes,out _,ref allocation,FileNormal,share,
                disposition,options,IntPtr.Zero,0);
            if(status<0)throw StatusError(status,operation);
            return new SafeFileHandle(raw,ownsHandle:true);
        }
        finally
        {
            Marshal.FreeHGlobal(stringPointer);
            Marshal.FreeHGlobal(nameBytes);
        }
    }

    internal static void EnsureNotReparse(SafeFileHandle handle,string operation)
    {
        if(!GetFileInformationByHandleEx(handle,9,out var info,(uint)Marshal.SizeOf<SafeAttributeTagInfo>()))
            throw GuardedPolicy.Denied(operation,"не удалось проверить атрибуты открытого объекта; запись не подтверждена.");
        if((info.FileAttributes&(uint)FileAttributes.ReparsePoint)!=0)
            throw GuardedPolicy.Denied(operation,"символические ссылки, junction и другие reparse points запрещены для этой операции.");
    }

    internal static string LocalFinalPath(SafeFileHandle handle,string operation)
    {
        var raw=ReadOnlyFolderGuard.NativeFinalPath(handle);
        if(string.IsNullOrEmpty(raw))throw GuardedPolicy.Denied(operation,"не удалось получить окончательный путь открытого объекта.");
        string normalized;
        try{normalized=ReadOnlyFolderGuard.Normalize(raw);}
        catch(Exception error) when(error is ArgumentException or IOException or NotSupportedException or PathTooLongException)
        {
            throw GuardedPolicy.Denied(operation,"не удалось нормализовать окончательный путь открытого объекта.");
        }
        if(normalized.Length<3||!char.IsAsciiLetter(normalized[0])||normalized[1]!=':'||normalized[2]!='\\'||
            normalized.StartsWith(@"\\",StringComparison.Ordinal))
            throw GuardedPolicy.Denied(operation,"окончательный путь открытого объекта не находится на локальном диске.");
        return normalized;
    }

    internal static void ValidateLeaf(string name,string operation)
    {
        if(string.IsNullOrEmpty(name)||name is "." or ".."||name.Length>255||name.EndsWith(' ')||name.EndsWith('.')||
            name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
            throw GuardedPolicy.Denied(operation,"имя содержит зарезервированные символы, точку или пробел в конце либо относится к другому каталогу.");
    }

    internal static void RenameRelative(SafeFileHandle parent,SafeFileHandle handle,string newName,bool replace,string operation)
    {
        ValidateLeaf(newName,operation);
        var nameBytes=newName.Length*2;
        var sixtyFourBit=IntPtr.Size==8;
        var rootOffset=sixtyFourBit?8:4;
        var lengthOffset=sixtyFourBit?16:8;
        var nameOffset=sixtyFourBit?20:12;
        var buffer=Marshal.AllocHGlobal(nameOffset+nameBytes);
        try
        {
            for(var index=0;index<nameOffset+nameBytes;index++)Marshal.WriteByte(buffer,index,0);
            Marshal.WriteByte(buffer,0,(byte)(replace?1:0));
            Marshal.WriteIntPtr(buffer,rootOffset,parent.DangerousGetHandle());
            Marshal.WriteInt32(buffer,lengthOffset,nameBytes);
            Marshal.Copy(newName.ToCharArray(),0,IntPtr.Add(buffer,nameOffset),newName.Length);
            if(!SetFileInformationByHandle(handle,3,buffer,(uint)(nameOffset+nameBytes)))
                throw Win32Error(Marshal.GetLastWin32Error(),operation);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static void EnsureNoHardLinks(SafeFileHandle handle,string operation)
    {
        if(!GetFileInformationByHandle(handle,out var info))
            throw GuardedPolicy.Denied(operation,"не удалось определить число жёстких ссылок файла; запись не подтверждена.");
        if(info.NumberOfLinks>1)
            throw GuardedPolicy.Denied(operation,"файл имеет несколько жёстких ссылок (hard link) и может быть связан с содержимым защищённой папки.");
    }

    internal static GuardedDirectoryIdentity DirectoryIdentity(SafeFileHandle handle,string operation)
    {
        if(handle.IsClosed||handle.IsInvalid||!GetFileInformationByHandle(handle,out var info))
            throw GuardedPolicy.Denied(operation,"не удалось подтвердить тождество открытого каталога.");
        return new(info.VolumeSerialNumber,((ulong)info.FileIndexHigh<<32)|info.FileIndexLow);
    }

    internal static void DeleteHandle(SafeFileHandle handle,string operation)
    {
        var buffer=Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(buffer,0,1);
            if(!SetFileInformationByHandle(handle,4,buffer,4))
                throw Win32Error(Marshal.GetLastWin32Error(),operation);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static Exception StatusError(int status,string operation)
    {
        var code=RtlNtStatusToDosError(status);
        var inner=new Win32Exception((int)code);
        if(status==unchecked((int)AccessDeniedStatus))
            return new UnauthorizedAccessException(GuardedPolicy.Denied(operation,"Windows запретила доступ к пути.").Message,inner);
        if(status==unchecked((int)ReparseEncounteredStatus))
            return GuardedPolicy.Denied(operation,"символические ссылки, junction и другие reparse points запрещены для этой операции.");
        if(status==unchecked((int)NotFoundStatus)||status==unchecked((int)PathNotFoundStatus)||status==unchecked((int)NoSuchFileStatus))
            return new FileNotFoundException(GuardedPolicy.Denied(operation,"путь не найден.").Message,inner);
        return new IOException(GuardedPolicy.Denied(operation,inner.Message).Message,inner);
    }

    private static Exception Win32Error(int error,string operation)
    {
        var inner=new Win32Exception(error);
        if(error==5)
            return new UnauthorizedAccessException(GuardedPolicy.Denied(operation,"Windows запретила доступ к пути.").Message,inner);
        if(error is 2 or 3)
            return new FileNotFoundException(GuardedPolicy.Denied(operation,"путь не найден.").Message,inner);
        return new IOException(GuardedPolicy.Denied(operation,inner.Message).Message,inner);
    }

    [DllImport("ntdll.dll",ExactSpelling=true)]
    private static extern int NtCreateFile(out IntPtr handle,uint desiredAccess,ref SafeObjectAttributes attributes,
        out SafeIoStatusBlock ioStatus,ref long allocationSize,uint fileAttributes,uint shareAccess,uint createDisposition,
        uint createOptions,IntPtr eaBuffer,uint eaLength);

    [DllImport("ntdll.dll")]
    private static extern uint RtlNtStatusToDosError(int status);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,
        uint creation,uint flags,IntPtr template);

    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle,int informationClass,IntPtr buffer,uint size);

    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int informationClass,
        out SafeAttributeTagInfo info,uint size);

    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out SafeByHandleFileInformation info);
}

[StructLayout(LayoutKind.Sequential)]
internal struct SafeByHandleFileInformation
{
    public uint FileAttributes;
    public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
    public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
    public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
    public uint VolumeSerialNumber;
    public uint FileSizeHigh;
    public uint FileSizeLow;
    public uint NumberOfLinks;
    public uint FileIndexHigh;
    public uint FileIndexLow;
}

/// <summary>
/// Absolute-path convenience wrappers for small state files. They pin the
/// parent directory, perform the mutation through handles relative to it and
/// apply the same fail-closed policy as the guarded directory helpers.
/// Reads intentionally stay outside this class and remain unrestricted.
/// </summary>
internal static class GuardedFiles
{
    internal static void WriteAllText(string path,string text,string operation,ReadOnlyFolderGuard? guard=null)
    {
        var full=Path.GetFullPath(path);
        var parent=Path.GetDirectoryName(full)??throw GuardedPolicy.Denied(operation,"у файла нет родительского каталога.");
        using var directory=GuardedDirectory.PinOrCreate(parent,operation,guard);
        directory.WriteAllText(Path.GetFileName(full),text,operation);
    }

    internal static void WriteAllBytes(string path,byte[] bytes,string operation,ReadOnlyFolderGuard? guard=null)
    {
        var full=Path.GetFullPath(path);
        var parent=Path.GetDirectoryName(full)??throw GuardedPolicy.Denied(operation,"у файла нет родительского каталога.");
        using var directory=GuardedDirectory.PinOrCreate(parent,operation,guard);
        directory.WriteAllBytes(Path.GetFileName(full),bytes,operation);
    }

    internal static void WriteAllTextAtomic(string path,string text,string operation,ReadOnlyFolderGuard? guard=null)
    {
        WriteAllBytesAtomic(path,new UTF8Encoding(false).GetBytes(text),operation,guard);
    }

    internal static void WriteAllBytesAtomic(string path,byte[] bytes,string operation,ReadOnlyFolderGuard? guard=null)
    {
        var full=Path.GetFullPath(path);
        var parent=Path.GetDirectoryName(full)??throw GuardedPolicy.Denied(operation,"у файла нет родительского каталога.");
        var name=Path.GetFileName(full);
        var temp=name+".tmp-"+Guid.NewGuid().ToString("N")[..12];
        using var directory=GuardedDirectory.PinOrCreate(parent,operation,guard);
        try
        {
            using(var output=directory.OpenNewFile(temp,FileShare.None,operation))
            {
                output.Write(bytes,0,bytes.Length);
                output.Flush(true);
            }
            directory.RenameFile(temp,name,true,operation);
        }
        finally
        {
            try{_=directory.TryDeleteFile(temp,operation);}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }

    internal static void AppendAllText(string path,string text,string operation,ReadOnlyFolderGuard? guard=null)
    {
        var full=Path.GetFullPath(path);
        var parent=Path.GetDirectoryName(full)??throw GuardedPolicy.Denied(operation,"у файла нет родительского каталога.");
        using var directory=GuardedDirectory.PinOrCreate(parent,operation,guard);
        directory.AppendAllText(Path.GetFileName(full),text,operation);
    }

    internal static void EnsureDirectory(string path,string operation,ReadOnlyFolderGuard? guard=null)
    {
        using var directory=GuardedDirectory.PinOrCreate(Path.GetFullPath(path),operation,guard);
    }

    internal static void CopyFileNew(string source,string destination,string operation,ReadOnlyFolderGuard? guard=null)
    {
        var full=Path.GetFullPath(destination);
        var parent=Path.GetDirectoryName(full)??throw GuardedPolicy.Denied(operation,"у файла нет родительского каталога.");
        using var directory=GuardedDirectory.PinOrCreate(parent,operation,guard);
        directory.CopyFileFrom(source,Path.GetFileName(full),operation);
    }

    internal static bool TryDelete(string path,string operation,ReadOnlyFolderGuard? guard=null)
    {
        var full=Path.GetFullPath(path);
        var parent=Path.GetDirectoryName(full);
        if(parent is null)return false;
        GuardedDirectory directory;
        try { directory=GuardedDirectory.Pin(parent,operation,guard); }
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
        using(directory)return directory.TryDeleteFile(Path.GetFileName(full),operation);
    }
}
