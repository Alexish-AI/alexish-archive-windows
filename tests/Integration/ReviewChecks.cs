using Alexish.Archive;

internal static class ReviewChecks
{
    internal static void Run(string root, Action<bool, string> check)
    {
        static bool Refuses(Action action)
        {
            try { action(); return false; }
            catch (InvalidDataException) { return true; }
        }

        var path = Path.Combine(root, "review-fixture");
        Directory.CreateDirectory(path);
        check(Refuses(() => IsolatedReview.ValidateRoot(path)), "приёмка не создаёт пустую базу");
        Directory.CreateDirectory(Path.Combine(path, "blobs"));
        Directory.CreateDirectory(Path.Combine(path, "database"));
        File.WriteAllText(Path.Combine(path, "database", "PG_VERSION"), "18");
        File.WriteAllText(Path.Combine(path, "settings.json"), "{}");
        IsolatedReview.ValidateRoot(path);
        foreach (var name in new[] { ".archive-storage-link.json", ".archive-storage-location.json",
            ".archive-storage-status.json", "llm-connections.json", ".alexish-demo" })
        {
            var file = Path.Combine(path, name);
            File.WriteAllText(file, "{}");
            check(Refuses(() => IsolatedReview.ValidateRoot(path)), "запрет перенаправления или подключения " + name);
            File.Delete(file);
        }

        var clean = new Settings { CollectionPaused = true, BackupIntervalHours = 0, WebPort = 1234 };
        IsolatedReview.CheckSettings(clean);
        check(clean.WebPort == 0, "приёмка запрашивает отдельный локальный порт");
        foreach (var unsafeChange in new Action<Settings>[] {
            s => s.CodexRoot = path, s => s.BackupDirectory = path, s => s.CollectionPaused = false,
            s => s.BackupIntervalHours = 1, s => s.BackupEnabled = true, s => s.Autostart = true, s => s.ExtensionOrigins = ["test"] })
        {
            var test = new Settings { CollectionPaused = true, BackupIntervalHours = 0 };
            unsafeChange(test);
            check(Refuses(() => IsolatedReview.CheckSettings(test)), "запрет активной настройки приёмки");
        }
        check(IsolatedReview.Allows("GET", "/api/workspace/memory/{id:guid}") &&
            IsolatedReview.Allows("POST", "/api/workspace/items") &&
            IsolatedReview.Allows("POST", "/api/workspace/chats/{id:guid}") &&
            IsolatedReview.Allows("PUT", "/api/workspace/chats/{id:guid}/position"),
            "приёмка разрешает чтение и позицию чата");
        check(new[] { "/api/agent/search", "/api/collector/chats", "/api/pair/status", "/api/backups/sftp" }
            .All(route => !IsolatedReview.Allows("GET", route)), "закрыты внешние маршруты приёмки");
        check(new[] { "/api/workspace/storage/location", "/api/import/{source}", "/api/settings", "/api/restore",
            "/api/workspace/llm/search", "/api/workspace/llm/schedules", "/api/backup", "/api/pair/start",
            "/api/agent-lan", "/api/workspace/archive", "/api/collection-pause", "/api/messages/{id:guid}/edit" }
            .All(route => new[] { "POST", "PUT", "DELETE" }.All(method => !IsolatedReview.Allows(method, route))),
            "приёмка запрещает изменение архива и включение интеграций");
    }
}
