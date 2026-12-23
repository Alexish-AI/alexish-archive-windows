using System.Runtime.InteropServices;
using System.Text;

namespace Alexish.Archive;

// PostgreSQL's native Windows tools still use the machine ANSI code page
// in some launch paths. Never pass a path which can change during conversion.
internal static class PostgresPath
{
    [DllImport("kernel32.dll")]private static extern uint GetACP();
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern uint GetShortPathNameW(string input,StringBuilder output,int size);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct FindData
    {
        public uint Flags;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
        public uint High,Low,Reserved,Extra;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string Name;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)]public string Alternate;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern IntPtr FindFirstFileW(string path,out FindData data);
    [DllImport("kernel32.dll")]private static extern bool FindClose(IntPtr file);
    private static readonly Encoding Ansi=CodePagesEncodingProvider.Instance.GetEncoding((int)GetACP())??Encoding.UTF8;
    private static bool RoundTrips(string text)=>Ansi.GetString(Ansi.GetBytes(text))==text;
    // On Windows a server GUC may contain native bytes even for a UTF-8
    // database. Request the raw value as hex so a non-ASCII path cannot
    // break the Npgsql decoder. Compare only with the two expected paths.
    internal static bool Matches(string? hex,string full)
    {
        if(hex==null)return false;
        var raw=Convert.FromHexString(hex);
        var alias=ForTool(full);
        foreach(var encoding in new[]{Encoding.UTF8,Ansi})
        {
            var text=encoding.GetString(raw);
            if(!encoding.GetBytes(text).AsSpan().SequenceEqual(raw))continue;
            var path=Path.TrimEndingDirectorySeparator(text.Replace('/','\\'));
            if(Deployment.Same(path,full)||Deployment.Same(path,alias))return true;
        }
        return false;
    }
    internal static string ForTool(string path)
    {
        var full=Path.GetFullPath(path);
        if(full.Length<182&&RoundTrips(full))return full;
        var folder=Directory.Exists(full)?full:Path.GetDirectoryName(full)!;
        var end=full==folder?"":Path.GetFileName(full);
        var b=new StringBuilder(32768);
        var n=GetShortPathNameW(folder,b,b.Capacity);
        if(n>0&&n<b.Capacity&&RoundTrips(b.ToString()))return Path.Combine(b.ToString(),end);
        // Some user accounts can open the selected folder, but cannot list
        // all ancestors. Resolve just the components the code page cannot encode.
        string parent=Path.GetPathRoot(folder)!;
        foreach(var part in folder[parent.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries))
        {
            var next=Path.Combine(parent,part);
            if(!RoundTrips(part))
            {
                var h=FindFirstFileW(next,out var data);
                if(h!=(IntPtr)(-1))
                {
                    FindClose(h);
                    if(!string.IsNullOrEmpty(data.Alternate)&&Deployment.Same(data.Name,part))next=Path.Combine(parent,data.Alternate);
                }
            }
            parent=next;
        }
        var result=Path.Combine(parent,end);
        if(!RoundTrips(result)||result.Length>216)
            throw new InvalidOperationException("Выбери более короткий путь без специальных символов. / Choose a shorter local path with supported characters.");
        return result;
    }
}
