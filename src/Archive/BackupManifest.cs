using System.Security.Cryptography;
using System.Text.Json;

namespace Alexish.Archive;

internal sealed record BackupFile(string File,string Sha256,long Size)
{
    public async Task Verify(string directory,CancellationToken cancel=default)
    {
        await using var stream=new FileStream(Path.Combine(directory,File),FileMode.Open,FileAccess.Read,FileShare.Read,
            64*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
        if(stream.Length!=Size || Convert.ToHexStringLower(await SHA256.HashDataAsync(stream,cancel))!=Sha256)
            throw new InvalidDataException("Повреждена резервная копия: "+Path.GetFileName(File));
    }

    internal static bool ValidHash(string? value) => value is { Length:64 } && value.All(ch=>ch is >= '0' and <= '9' or >= 'a' and <= 'f');
}

internal sealed record BackupManifest(int Format,DateTimeOffset Created,BackupFile Database,BackupFile[] Files,
    BackupFile? Workspace,Guid? BackupSetId=null,bool EncryptedSftp=false,BackupFile? PortableSettings=null)
{
    internal IEnumerable<BackupFile> Contents() => new[]{Database}.Concat(Files)
        .Concat(Workspace is null ? [] : [Workspace])
        .Concat(PortableSettings is null ? [] : [PortableSettings]);

    public static async Task<BackupManifest> Read(string directory,CancellationToken cancel=default)
    {
        await using var stream=File.OpenRead(Path.Combine(directory,"manifest.json"));
        return await Read(stream,cancel);
    }

    public static async Task<BackupManifest> Read(Stream stream,CancellationToken cancel)
    {
        if(stream.Length is < 2 or > 128*1024*1024)throw new InvalidDataException("Некорректный размер манифеста резервной копии.");
        var manifest=await JsonSerializer.DeserializeAsync<BackupManifest>(stream,Settings.Json,cancel);
        if(manifest is not {Format:1,Database:{File:"archive.dump",Size:>0},Files:not null} ||
            !BackupFile.ValidHash(manifest.Database.Sha256) ||
            manifest.Workspace is { } display && (display.File!="workspace-ui.json" || display.Size is < 2 or > 2097152 || !BackupFile.ValidHash(display.Sha256)) ||
            manifest.PortableSettings is { } portable && (portable.File!="settings-portable.json" || portable.Size is < 2 or > 2097152 || !BackupFile.ValidHash(portable.Sha256)))
            throw new InvalidDataException("Некорректный манифест резервной копии.");
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var file in manifest.Files)
            if(file is null || file.Size<0 || !BackupFile.ValidHash(file.Sha256) || file.File!="blobs/"+file.Sha256 || !names.Add(file.File))
                throw new InvalidDataException("Некорректный список файлов резервной копии.");
        return manifest;
    }

    public async Task Verify(string directory,CancellationToken cancel=default)
    {
        foreach(var file in Contents()) await file.Verify(directory,cancel);
    }
}
