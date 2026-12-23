namespace Alexish.Archive;

// Resolves the initial folder for a native chooser. Each purpose has its own
// remembered last location; an unavailable remembered path falls back to the
// purpose-specific sensible location. Codex additionally checks CODEX_HOME
// and the standard ~/.codex discovery when no explicit path is selected.
internal static class DialogPathPolicy
{
    internal static bool Existing(string? path)=>!string.IsNullOrWhiteSpace(path)&&Directory.Exists(path);
    private static string? Full(string? path)
    {
        if(!Existing(path))return null;
        try{return Path.GetFullPath(path!);}catch(Exception error) when(error is ArgumentException or NotSupportedException or PathTooLongException){return null;}
    }
    // CODEX_HOME is only a first preference. If it points to a missing or
    // unusable folder, the standard per-user ~/.codex location is still tried
    // before the generic profile fallback.
    internal static string? DiscoverCodex(string? environmentOverride=null,string? profileOverride=null)
    {
        var environment=environmentOverride??Environment.GetEnvironmentVariable("CODEX_HOME");
        if(Full(environment) is {} fromEnvironment)return fromEnvironment;
        var profile=profileOverride??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if(string.IsNullOrWhiteSpace(profile))return null;
        try{return Full(Path.Combine(profile,".codex"));}catch(ArgumentException){return null;}
    }
    internal static string Initial(Settings settings,string root,string purpose,string? requested,
        Func<string?>? codex=null,Func<string?>? downloads=null)
        =>Initial(settings.DialogPaths,settings.CodexRoot,settings.BackupDirectory,root,purpose,requested,codex,downloads);
    internal static string Initial(IReadOnlyDictionary<string,string> rememberedPaths,string? codexRoot,string? backupDirectory,
        string root,string purpose,string? requested,Func<string?>? codex=null,Func<string?>? downloads=null)
    {
        if(Existing(requested))requested=Path.GetFullPath(requested!);
        if(Full(rememberedPaths.GetValueOrDefault(purpose)) is {} remembered)return remembered;
        if(purpose=="codex")
        {
            if(Full(codexRoot) is {} selected)return selected;
            var discovered=codex?.Invoke();
            if(Existing(discovered))return Path.GetFullPath(discovered!);
        }
        if(Existing(requested))return requested!;
        var fallback=purpose switch
        {
            "backup" when Existing(backupDirectory)=>backupDirectory,
            "import"=>downloads?.Invoke(),
            "storage" or "restore"=>Path.GetDirectoryName(root),
            _=>null
        };
        if(Existing(fallback))return Path.GetFullPath(fallback!);
        var profile=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Existing(profile)?profile:AppContext.BaseDirectory;
    }
}
