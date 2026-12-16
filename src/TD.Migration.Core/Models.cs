using System.Text.Json.Serialization;

namespace TD.Migration.Core;

/// <summary>Categorie di dati riconosciute dal rilevamento automatico.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DataCategory>))]
public enum DataCategory
{
    Desktop, Documents, Downloads, Pictures, Videos, Music, Favorites, Links, Contacts, SavedGames,
    PublicFolders, OneDrive, OutlookPst, OutlookSignatures, OfficeTemplates, CustomDictionaries,
    StickyNotes, Thunderbird, Firefox, ChromeBookmarks, EdgeBookmarks, BraveBookmarks, Wallpaper,
    SecondaryDrive, CustomFolder
}

/// <summary>Come viene calcolata la destinazione di un elemento sul computer di arrivo.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TargetKind>))]
public enum TargetKind
{
    /// <summary>Cartella nota di Windows (Desktop, Documenti...). TargetName = nome della cartella nota.</summary>
    KnownFolder,
    /// <summary>Percorso relativo al profilo utente di destinazione (es. AppData/Roaming/Thunderbird).</summary>
    ProfileRelative,
    /// <summary>Percorso relativo alla cartella Pubblica (C:\Users\Public).</summary>
    PublicRelative,
    /// <summary>Percorso assoluto originale (es. D:\Dati); se l'unità non esiste si usa una cartella di ripiego.</summary>
    AbsoluteOrFallback
}

/// <summary>Comportamento del ripristino quando la cartella di destinazione contiene già dati.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RestoreMode>))]
public enum RestoreMode
{
    /// <summary>Unisce i file con quelli esistenti applicando la politica dei conflitti.</summary>
    Merge,
    /// <summary>Ripristina sul posto solo se la destinazione è vuota, altrimenti in una cartella "Da verificare".</summary>
    OnlyIfTargetMissing
}

[JsonConverter(typeof(JsonStringEnumConverter<SourceKind>))]
public enum SourceKind { LocalComputer, OfflineDisk, Folder }

[JsonConverter(typeof(JsonStringEnumConverter<SkipReason>))]
public enum SkipReason
{
    Excluded, ReparsePoint, CloudOnly, AccessDenied, Locked, NotFound, PathTooLong, Error
}

/// <summary>Un elemento migrabile (una cartella o un insieme di file di un utente).</summary>
public sealed class MigrationItem
{
    public string Id { get; set; } = "";
    public DataCategory Category { get; set; }
    public string DisplayName { get; set; } = "";
    /// <summary>Nome dell'utente sorgente; null per elementi di sistema (cartelle pubbliche, dischi).</summary>
    public string? OwnerUser { get; set; }
    public string SourcePath { get; set; } = "";
    public TargetKind TargetKind { get; set; }
    public string TargetName { get; set; } = "";
    public bool Selected { get; set; } = true;
    /// <summary>Se valorizzato, solo i file il cui nome corrisponde a uno di questi modelli vengono inclusi.</summary>
    public List<string> IncludeFilePatterns { get; set; } = new();
    /// <summary>Modelli di esclusione: senza "/" confrontati col nome, con "/" col percorso relativo.</summary>
    public List<string> ExcludePatterns { get; set; } = new();
    public int MaxDepth { get; set; } = int.MaxValue;
    public RestoreMode RestoreMode { get; set; } = RestoreMode.Merge;
    public string? Note { get; set; }
    /// <summary>Intervento manuale richiesto dopo il ripristino (mostrato nel report).</summary>
    public string? ManualAction { get; set; }
    /// <summary>Per TargetKind.AbsoluteOrFallback: false = usa sempre la cartella di ripiego (es. dati da disco offline).</summary>
    public bool PreferSameLocation { get; set; } = true;

    // Valori calcolati dall'analisi
    public bool Exists { get; set; }
    public long FileCount { get; set; }
    public long TotalBytes { get; set; }
}

public sealed class UserProfileInfo
{
    public string UserName { get; set; } = "";
    public string? Sid { get; set; }
    public string ProfilePath { get; set; } = "";
    public bool IsCurrentUser { get; set; }
    public DateTime? LastUseUtc { get; set; }
    public List<MigrationItem> Items { get; set; } = new();
}

public sealed class ComputerInfo
{
    public string MachineName { get; set; } = "";
    public string OsDescription { get; set; } = "";
    public string? OsBuild { get; set; }
    public SourceKind SourceKind { get; set; }
    public string? RootPath { get; set; }
    public bool IsElevated { get; set; }
}

public sealed class FileRecord
{
    public int Index { get; set; }
    public string ItemId { get; set; } = "";
    /// <summary>Percorso relativo alla radice dell'elemento, con separatore "/".</summary>
    public string RelativePath { get; set; } = "";
    public long Size { get; set; }
    public DateTime LastWriteUtc { get; set; }
    public DateTime CreationUtc { get; set; }
    public FileAttributes Attributes { get; set; }
    public string? Sha256 { get; set; }
    /// <summary>Percorso del file dentro il backup (relativo alla cartella del backup).</summary>
    public string StoredName { get; set; } = "";
    public bool Failed { get; set; }
    public string? FailureReason { get; set; }
}

public sealed class SkippedEntry
{
    public string Path { get; set; } = "";
    public SkipReason Reason { get; set; }
    public string? Detail { get; set; }
    public string? ItemId { get; set; }
}

public sealed class InstalledApp
{
    public string Name { get; set; } = "";
    public string? Version { get; set; }
    public string? Publisher { get; set; }
    public string? InstallLocation { get; set; }
    public string Scope { get; set; } = "";
    public string? WingetId { get; set; }
    public string Recommendation { get; set; } = "Reinstallazione manuale";
}

/// <summary>Risultato dell'analisi: elementi, file e voci escluse.</summary>
public sealed class ScanResult
{
    public ComputerInfo Computer { get; set; } = new();
    public List<UserProfileInfo> Users { get; set; } = new();
    public List<MigrationItem> Items { get; set; } = new();
    public List<FileRecord> Files { get; set; } = new();
    public List<SkippedEntry> Skipped { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public long TotalBytes => Files.Sum(f => f.Size);
}
