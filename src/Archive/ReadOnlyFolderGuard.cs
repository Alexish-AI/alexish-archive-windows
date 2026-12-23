using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Alexish.Archive;

/// <summary>
/// Enforces the owner's Downloads directory as read-only. Lexical paths and
/// final paths obtained from open handles are both checked. A guard whose
/// protected folder could not be established fails closed for every write.
/// It never enumerates or reads file contents of the protected folder.
/// </summary>
public sealed class ReadOnlyFolderGuard
{
    private readonly string[] roots;
    internal string Root { get; }
    internal bool Available { get; }
    internal string? UnavailableReason { get; }

    internal ReadOnlyFolderGuard(string root)
    {
        var built=Build(root);
        Root=built.Root;
        roots=built.Roots;
        UnavailableReason=built.Error;
        Available=UnavailableReason is null&&roots.Length>0;
    }

    private ReadOnlyFolderGuard(string root,string[] roots,string error)
    {
        Root=root;this.roots=roots;UnavailableReason=error;Available=false;
    }

    internal static ReadOnlyFolderGuard ForSystemDownloads()=>ForResolver(ExportWatch.Downloads);

    // Keeping discovery behind a resolver makes the failure mode testable
    // without special-casing the real shell folder or touching its contents.
    internal static ReadOnlyFolderGuard ForResolver(Func<string?> resolve)
    {
        try
        {
            var located=resolve();
            if(string.IsNullOrWhiteSpace(located))
                return new("",[],"Windows не сообщила расположение папки «Загрузки».");
            return new ReadOnlyFolderGuard(located);
        }
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            return new("",[],"Не удалось определить папку «Загрузки»: "+error.Message);
        }
    }

    private static (string Root,string[] Roots,string? Error) Build(string root)
    {
        try
        {
            if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root))
                throw new ArgumentException("Защищённая папка должна быть задана абсолютным путём.");
            var normalized=Normalize(root);
            if(!IsLocalDrivePath(normalized))
                throw new ArgumentException("Защищённая папка должна находиться на локальном диске.");
            var canonical=CanonicalNearest(normalized)??throw new IOException("Не удалось получить окончательный путь защищённой папки.");
            if(!IsLocalDrivePath(canonical))
                throw new IOException("Окончательный путь защищённой папки не является локальным путём диска.");
            var set=new HashSet<string>(StringComparer.OrdinalIgnoreCase){normalized,canonical};
            return (normalized,set.ToArray(),null);
        }
        catch(Exception error) when(IsPathFailure(error))
        {
            return ("",[],"Не удалось нормализовать папку «Загрузки»: "+error.Message);
        }
    }

    internal bool Contains(string? path)
    {
        // If the protected folder or the path is unknown, a caller asking
        // "may this be Downloads?" receives yes. Dangerous callers then block.
        if(!Available||string.IsNullOrWhiteSpace(path))return true;
        string full;
        try{full=Normalize(path);}
        catch(Exception error) when(IsPathFailure(error)){return true;}
        if(!IsLocalDrivePath(full))return true;
        foreach(var root in roots)if(Inside(root,full))return true;
        string? canonical;
        try{canonical=CanonicalNearest(full);}
        catch(Exception error) when(IsPathFailure(error)){return true;}
        if(canonical is null||!IsLocalDrivePath(canonical))return true;
        foreach(var root in roots)if(Inside(root,canonical))return true;
        return false;
    }

    internal bool ContainsHandle(SafeFileHandle handle)
    {
        if(!Available)return true;
        string? final;
        try{final=NativeFinalPath(handle);}
        catch{return true;}
        if(string.IsNullOrEmpty(final)||!IsLocalDrivePath(final))return true;
        try
        {
            var normalized=Normalize(final);
            foreach(var root in roots)if(Inside(root,normalized))return true;
            return false;
        }
        catch(Exception error) when(error is ArgumentException or IOException or NotSupportedException or PathTooLongException){return true;}
    }

    internal void EnsureWritable(string? path,string operation)
    {
        if(!Available)throw Unavailable(operation);
        if(string.IsNullOrWhiteSpace(path))throw new UnauthorizedAccessException(
            $"Не удалось проверить путь: папка «Загрузки» защищена от записи; операция «{operation}» запрещена.");
        if(Contains(path))throw ReadOnly(operation);
    }

    internal void EnsureUsable(string operation)
    {
        if(!Available)throw Unavailable(operation);
    }

    internal void EnsureHandleWritable(SafeFileHandle handle,string operation)
    {
        if(!Available)throw Unavailable(operation);
        if(ContainsHandle(handle))throw ReadOnly(operation);
    }

    internal static UnauthorizedAccessException ReadOnly(string operation)=>
        new($"Папка «Загрузки» доступна только для чтения: операция «{operation}» запрещена.");

    private UnauthorizedAccessException Unavailable(string operation)=>
        new($"Не удалось достоверно определить или проверить папку «Загрузки»: операция «{operation}» заблокирована. {UnavailableReason}".Trim());

    private static bool IsLocalDrivePath(string path)=>
        path.Length>=3&&char.IsAsciiLetter(path[0])&&path[1]==':'&&path[2]=='\\'&&
        !path.StartsWith(@"\\",StringComparison.Ordinal);

    private static bool IsPathFailure(Exception error)=>error is ArgumentException or IOException or
        UnauthorizedAccessException or NotSupportedException or PathTooLongException or System.Security.SecurityException;

    internal static string Normalize(string path)
    {
        if(string.IsNullOrWhiteSpace(path))throw new ArgumentException("Путь не указан.");
        path=path.Trim();
        if(path.Contains('\0'))throw new ArgumentException("Путь содержит недопустимый символ.");
        if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))path=@"\\"+path[8..];
        else if(path.StartsWith(@"\\?\",StringComparison.Ordinal))
        {
            var rest=path[4..];
            if(!IsDriveAbsolute(rest))throw new ArgumentException("Неподдерживаемый путь устройства.");
            path=rest;
        }
        else if(path.StartsWith(@"\\.\",StringComparison.Ordinal)||path.StartsWith(@"\??\",StringComparison.Ordinal))
        {
            var rest=path[4..];
            if(!IsDriveAbsolute(rest))throw new ArgumentException("Неподдерживаемый путь устройства.");
            path=rest;
        }
        var drive=path.Length>=2&&char.IsAsciiLetter(path[0])&&path[1]==':';
        if(path.IndexOf(':',drive?2:0)>=0)
            throw new ArgumentException("Потоки NTFS и имена устройств не поддерживаются.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool IsDriveAbsolute(string path)=>path.Length>=3&&char.IsAsciiLetter(path[0])&&
        path[1]==':'&&path[2]=='\\';

    private static bool Inside(string root,string path)
    {
        var relative=Path.GetRelativePath(root,path);
        return relative=="."||!Path.IsPathRooted(relative)&&relative!=".."&&
            !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)&&
            !relative.StartsWith("../",StringComparison.Ordinal);
    }

    private static string? CanonicalNearest(string full)
    {
        var current=full;
        var suffix=new List<string>();
        while(!Directory.Exists(current)&&!File.Exists(current))
        {
            var parent=Path.GetDirectoryName(current);
            if(parent is null||parent.Equals(current,StringComparison.OrdinalIgnoreCase))return null;
            var name=Path.GetFileName(current);
            if(name.Length>0)suffix.Add(name);
            current=parent;
        }
        var canonical=Canonical(current);
        if(canonical is null)return null;
        for(var i=suffix.Count-1;i>=0;i--)canonical=Path.Combine(canonical,suffix[i]);
        return Normalize(canonical);
    }

    private static string? Canonical(string existing)
    {
        // Follow a junction/symlink here: this is the canonical lexical
        // comparison used before a protected operation; the guarded writer
        // separately pins handles with OPEN_REPARSE_POINT and rejects links.
        using var handle=CreateFileW(existing,0x00100080,7,IntPtr.Zero,3,0x02000000,IntPtr.Zero);
        if(handle.IsInvalid)return null;
        var buffer=new StringBuilder(512);
        var size=GetFinalPathNameByHandleW(handle,buffer,(uint)buffer.Capacity,0);
        if(size==0)return null;
        if(size>=buffer.Capacity)
        {
            buffer.EnsureCapacity((int)size+1);
            size=GetFinalPathNameByHandleW(handle,buffer,(uint)buffer.Capacity,0);
            if(size==0||size>=buffer.Capacity)return null;
        }
        return FromFinal(buffer.ToString());
    }

    internal static string? NativeFinalPath(SafeFileHandle handle)
    {
        if(handle.IsInvalid||handle.IsClosed)return null;
        var buffer=new StringBuilder(512);
        var size=GetFinalPathNameByHandleW(handle,buffer,(uint)buffer.Capacity,0);
        if(size==0)return null;
        if(size>=buffer.Capacity)
        {
            buffer.EnsureCapacity((int)size+1);
            size=GetFinalPathNameByHandleW(handle,buffer,(uint)buffer.Capacity,0);
            if(size==0||size>=buffer.Capacity)return null;
        }
        return FromFinal(buffer.ToString());
    }

    private static string FromFinal(string path)
    {
        if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))return @"\\"+path[8..];
        if(path.StartsWith(@"\\?\",StringComparison.Ordinal))return path[4..];
        return path;
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,uint size,uint flags);
}

internal static class ProtectedDownloads
{
    private static readonly Lazy<ReadOnlyFolderGuard> Guard=new(ReadOnlyFolderGuard.ForSystemDownloads);
    // Never null: an unavailable Known Folder is represented by a guard that
    // rejects every potentially dangerous operation instead of disabling it.
    internal static ReadOnlyFolderGuard Current=>Guard.Value;
    internal static bool IsInside(string? path)=>Current.Contains(path);
    internal static void EnsureWritable(string? path,string operation)=>Current.EnsureWritable(path,operation);
}
