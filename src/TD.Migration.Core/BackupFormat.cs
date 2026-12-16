using System.Text.Json.Serialization;

namespace TD.Migration.Core;

[JsonConverter(typeof(JsonStringEnumConverter<BackupStatus>))]
public enum BackupStatus { InProgress, Completed, CompletedWithErrors, Cancelled, Failed }

/// <summary>
/// Intestazione in chiaro del backup (td-backup.json). Non contiene nomi di file né dati personali:
/// in un backup cifrato tutto il resto (manifest compreso) è cifrato.
/// </summary>
public sealed class BackupHeader
{
    public const string FileName = "td-backup.json";
    public string Format { get; set; } = "TD-MIGRATION-BACKUP";
    public int FormatVersion { get; set; } = AppInfo.BackupFormatVersion;
    public string ToolVersion { get; set; } = AppInfo.Version;
    public Guid BackupId { get; set; } = Guid.NewGuid();
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedUtc { get; set; }
    public BackupStatus Status { get; set; } = BackupStatus.InProgress;
    /// <summary>Etichetta libera scelta dal tecnico (es. nome cliente). Visibile anche se il backup è cifrato.</summary>
    public string? Label { get; set; }
    public bool Encrypted { get; set; }
    public KdfInfo? Kdf { get; set; }
    /// <summary>HMAC di verifica della chiave (Base64): permette di riconoscere una password errata.</summary>
    public string? KeyCheck { get; set; }
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
}

public sealed class KdfInfo
{
    public string Algorithm { get; set; } = "PBKDF2-HMAC-SHA256";
    public int Iterations { get; set; }
    public string Salt { get; set; } = "";
}

/// <summary>Manifest completo del backup (manifest.json oppure manifest.json.tde se cifrato).</summary>
public sealed class BackupManifest
{
    public const string PlainName = "manifest.json";
    public const string EncryptedName = "manifest.json.tde";
    public const string PlanPlainName = "manifest.plan.json";
    public const string PlanEncryptedName = "manifest.plan.json.tde";

    public int FormatVersion { get; set; } = AppInfo.BackupFormatVersion;
    public string ToolVersion { get; set; } = AppInfo.Version;
    public Guid BackupId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public ComputerInfo Source { get; set; } = new();
    public List<UserProfileInfo> Users { get; set; } = new();
    public List<MigrationItem> Items { get; set; } = new();
    public List<FileRecord> Files { get; set; } = new();
    public List<SkippedEntry> Skipped { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<InstalledApp> Applications { get; set; } = new();
}
