namespace Alexish.Archive;

// Opt-in portable build. Never use installation defaults or a storage redirect here.
internal static class IsolatedReview
{
#if ISOLATED_REVIEW
    public static bool Enabled => true;
#else
    public static bool Enabled => false;
#endif

    public static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "data"));

    public static void ValidateRoot(string root)
    {
        if (!Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("Проверка требует отдельной локальной папки.");
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Папка приёмки недоступна или перенаправлена.");
        if (Directory.EnumerateFileSystemEntries(root, ".archive-storage*").Any() ||
            File.Exists(Path.Combine(root, ".alexish-demo")) ||
            File.Exists(Path.Combine(root, "llm-connections.json")))
            throw new InvalidDataException("Проверь изоляцию папки приёмки.");
        // Check before descending. Junctions can be present in a database tablespace.
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var folder))
            foreach (var item in new DirectoryInfo(folder).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Проверка через ссылки запрещена.");
                if (item is DirectoryInfo) pending.Push(item.FullName);
            }
        if (!File.Exists(Path.Combine(root, "settings.json")) ||
            !File.Exists(Path.Combine(root, "database", "PG_VERSION")) ||
            !Directory.Exists(Path.Combine(root, "blobs")))
            throw new InvalidDataException("Нужно отдельное восстановленное хранилище.");
    }

    public static void CheckSettings(Settings settings)
    {
        if (settings.Lan != null || settings.CodexRoot != null || settings.BackupDirectory != null || settings.BackupEnabled ||
            settings.BackupSftp != null || settings.BackupIntervalHours != 0 || !settings.CollectionPaused ||
            settings.Autostart || settings.ExtensionOrigins.Length != 0)
            throw new InvalidDataException("В папке приёмки должны быть отключены все подключения.");
        settings.WebPort = 0;
    }

    // Match the route selected by ASP.NET Core, including case and trailing-slash aliases.
    public static bool Allows(string method, string? route)
    {
        if (route is null) return HttpMethods.IsGet(method); // Static files.
        if (HttpMethods.IsGet(method))
            return !route.StartsWith("/api/agent/", StringComparison.Ordinal) &&
                !route.StartsWith("/api/collector/", StringComparison.Ordinal) &&
                !route.StartsWith("/api/pair/", StringComparison.Ordinal) && route != "/api/backups/sftp";
        if (HttpMethods.IsPost(method))
            return route is "/api/session" or "/api/shutdown" or "/api/workspace/items" or
                "/api/workspace/memberships" or "/api/workspace/projects/list" or
                "/api/workspace/chats/{id:guid}" or "/api/workspace/chats/{id:guid}/find" or
                "/api/workspace/chats/{id:guid}/bookmarks" or "/api/workspace/storage/verify" or
                "/api/workspace/organization/inventory";
        return HttpMethods.IsPut(method) && route is "/api/language" or
            "/api/workspace/preferences/{key}" or "/api/workspace/chats/{id:guid}/position";
    }
}
