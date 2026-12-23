namespace Alexish.Archive;

internal sealed record LocalReleaseCheck(string? Version,string? Directory);

internal static class ReleaseOrder
{
    public static bool IsNewer(string? candidate,string? current)
    {
        var proposed=Parse(candidate)??throw new ArgumentException("Введи версию из имени установщика.");
        var installed=Parse(current)??throw new InvalidOperationException("Не удалось определить версию приложения.");
        var compare=proposed.Version.CompareTo(installed.Version);
        if(compare!=0)return compare>0;
        if(proposed.Labels.Length==0 || installed.Labels.Length==0)
            return proposed.Labels.Length==0 && installed.Labels.Length>0;
        foreach(var (left,right) in proposed.Labels.Zip(installed.Labels))
        {
            var leftNumber=int.TryParse(left,out var first);
            var rightNumber=int.TryParse(right,out var second);
            compare=leftNumber && rightNumber ? first.CompareTo(second)
                : leftNumber!=rightNumber ? leftNumber?-1:1 : string.CompareOrdinal(left,right);
            if(compare!=0)return compare>0;
        }
        return proposed.Labels.Length>installed.Labels.Length;
    }

    // Shared local-folder policy for the existing manual check and for the
    // remembered update folder. Network paths and non-local drives are not
    // accepted; the normalized path has no trailing separator (except a root).
    internal static string ValidateFolder(string? folder)
    {
        if(string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) ||
            folder.StartsWith(@"\\",StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(folder)!).DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !Directory.Exists(folder))
            throw new ArgumentException("Выбери существующую папку с установщиками на локальном диске.");
        var full=Path.GetFullPath(folder);
        return full.Length>3 ? Path.TrimEndingDirectorySeparator(full) : full;
    }

    public static string? FindInstaller(string folder)
    {
        const string prefix="Alexish-Archive-";
        const string suffix="-setup.exe";
        folder=ValidateFolder(folder);

        string? latest=null;
        try
        {
            foreach(var file in Directory.EnumerateFiles(folder,prefix+"*"+suffix,SearchOption.TopDirectoryOnly))
            {
                var name=Path.GetFileName(file);
                if(!name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase) || name.Length<=prefix.Length+suffix.Length)
                    continue;
                var candidate=name[prefix.Length..^suffix.Length];
                if(Parse(candidate) is not null && (latest is null || IsNewer(candidate,latest)))latest=candidate;
            }
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException("Не удалось прочитать папку с установщиками.",error);
        }
        return latest;
    }

    private static (Version Version,string[] Labels)? Parse(string? value)
    {
        var pieces=(value ?? "").Split('-',2);
        var labels=pieces.Length==2 ? pieces[1].Split('.') : [];
        if(value?.Length>80 || !Version.TryParse(pieces[0],out var number) || number.Build<0 || number.Revision>=0 ||
            labels.Any(label=>label.Length==0 || label.Any(ch=>!char.IsAsciiLetterOrDigit(ch) && ch!='-')))
            return null;
        return (number,labels);
    }
}
