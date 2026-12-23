using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Alexish.Archive;

public sealed class Settings
{
    public int Format { get; set; } = 1;
    public int DatabasePort { get; set; }
    public int WebPort { get; set; } = 0;
    public bool SetupComplete { get; set; }
    public bool Autostart { get; set; }
    public bool OpenOnStartup { get; set; }
    public bool CollectionPaused { get; set; }
    public bool NotifyProblems { get; set; } = true;
    public bool NotifyBackups { get; set; } = true;
    public string Language { get; set; } = "ru";
    public int BackupIntervalHours { get; set; } = 24;
    public int BackupRetentionDays { get; set; }
    public bool BackupEnabled { get; set; }
    // Update checks are manual unless the owner explicitly enables a local
    // schedule. All four fields are additive: older settings.json files load
    // with the defaults below and keep their previous values.
    public string? UpdateDirectory { get; set; }
    public bool UpdateCheckEnabled { get; set; }
    public int UpdateCheckIntervalHours { get; set; } = 24;
    public bool UpdateNetworkEnabled { get; set; }
    // Incremented only when an explicit save touches the backup section.
    // SetupWizard compares it with the revision captured in a draft, so a
    // later deliberate change to automatic backup consent supersedes an
    // unfinished wizard even after application restarts.
    public long BackupDecisionRevision { get; set; }
    public Dictionary<string,string> DialogPaths { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Guid BackupSetId { get; set; } = Guid.NewGuid();
    public string? CodexRoot { get; set; }
    public string? BackupDirectory { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal SftpSettings? BackupSftp { get; set; }
    [System.Text.Json.Serialization.JsonInclude]
    internal string? ProtectedBackupRecoveryKey { get; private set; }
    public string ProtectedSecrets { get; set; } = "";
    public string[] ExtensionOrigins { get; set; } = [];
    [System.Text.Json.Serialization.JsonInclude]
    internal AgentLanConfig? Lan { get; set; }
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static Settings Load(string directory)
    {
        GuardedFiles.EnsureDirectory(directory,"загрузка настроек архива");
        var path = Path.Combine(directory, "settings.json");
        if (File.Exists(path))
        {
            var raw=File.ReadAllText(path);
            var explicitBackup=false;
            using(var document=JsonDocument.Parse(raw))
                explicitBackup=document.RootElement.ValueKind==JsonValueKind.Object&&
                    document.RootElement.TryGetProperty("backupEnabled",out _);
            var value = JsonSerializer.Deserialize<Settings>(raw, Json) ?? throw new InvalidDataException("Настройки повреждены");
            if (value.Format != 1) throw new InvalidDataException("Версия настроек не поддерживается");
            // Normalize legacy language aliases (ru-RU, en_US, pt-br, ...) without
            // discarding an unknown future selection.
            value.Language = InterfaceLanguages.NormalizeStored(value.Language);
            // Existing users who already chose a backup folder keep automatic
            // backups enabled. A fresh/legacy default with no folder is an
            // unconfigured voluntary feature, not an active failure.
            if(!explicitBackup)value.BackupEnabled=!string.IsNullOrWhiteSpace(value.BackupDirectory);
            value.DialogPaths=new(value.DialogPaths??new(),StringComparer.OrdinalIgnoreCase);
            return value;
        }
        if (Directory.Exists(Path.Combine(directory, "database"))) throw new InvalidDataException("База существует, но настройки потеряны. Нужна резервная копия; пустая база не создаётся.");
        var s = new Settings();
        s.ProtectedSecrets = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Secrets())), null, DataProtectionScope.CurrentUser));
        s.Save(directory);
        return s;
    }
    public Secrets Secrets() => JsonSerializer.Deserialize<Secrets>(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedSecrets), null, DataProtectionScope.CurrentUser)) ?? throw new InvalidDataException("Ключи недоступны");
    public void Save(string directory)
    {
        SettingsPersistence.Write(directory,this);
    }

    internal void ReplaceWith(Settings other)
    {
        Format=other.Format;DatabasePort=other.DatabasePort;WebPort=other.WebPort;
        SetupComplete=other.SetupComplete;Autostart=other.Autostart;OpenOnStartup=other.OpenOnStartup;
        CollectionPaused=other.CollectionPaused;NotifyProblems=other.NotifyProblems;NotifyBackups=other.NotifyBackups;
        Language=other.Language;BackupIntervalHours=other.BackupIntervalHours;BackupRetentionDays=other.BackupRetentionDays;
        BackupEnabled=other.BackupEnabled;BackupDecisionRevision=other.BackupDecisionRevision;
        UpdateDirectory=other.UpdateDirectory;UpdateCheckEnabled=other.UpdateCheckEnabled;
        UpdateCheckIntervalHours=other.UpdateCheckIntervalHours;UpdateNetworkEnabled=other.UpdateNetworkEnabled;
        DialogPaths=new(other.DialogPaths??new(),StringComparer.OrdinalIgnoreCase);BackupSetId=other.BackupSetId;
        CodexRoot=other.CodexRoot;BackupDirectory=other.BackupDirectory;BackupSftp=other.BackupSftp;
        ProtectedBackupRecoveryKey=other.ProtectedBackupRecoveryKey;ProtectedSecrets=other.ProtectedSecrets;
        ExtensionOrigins=other.ExtensionOrigins;Lan=other.Lan;
    }

    internal byte[] BackupRecoveryKey() => ProtectedBackupRecoveryKey is string saved ?
        ProtectedData.Unprotect(Convert.FromBase64String(saved),null,DataProtectionScope.CurrentUser):
        throw new InvalidOperationException("Создай ключ восстановления на странице настроек SFTP.");

    internal void SetBackupRecoveryKey(string directory,byte[] key)
    {
        lock(SettingsPersistence.Sync)
        {
            if(ProtectedBackupRecoveryKey is not null)throw new InvalidOperationException("Ключ восстановления уже настроен.");
            ProtectedBackupRecoveryKey=Convert.ToBase64String(ProtectedData.Protect(key,null,DataProtectionScope.CurrentUser));
            try { Save(directory); }
            catch { ProtectedBackupRecoveryKey=null;throw; }
        }
    }
}
public sealed class Secrets
{
    public string Admin { get; set; } = Ids.Token();
    public string Human { get; set; } = Ids.Token();
    public string Collector { get; set; } = Ids.Token();
    public string Agent { get; set; } = Ids.Token();
}
