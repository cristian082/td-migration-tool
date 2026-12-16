using TD.Migration.Applications;
using TD.Migration.Core;
using TD.Migration.Discovery;
using TD.Migration.Engine;
using TD.Migration.Reporting;

namespace TD.Migration.Services;

/// <summary>
/// Orchestrazione dei flussi completi, condivisa da interfaccia grafica e riga di comando:
/// rilevamento → analisi → backup → report, e apertura backup → anteprima → ripristino → report.
/// </summary>
public sealed class MigrationService
{
    public HistoryStore History { get; }
    public string LogFolder { get; }

    public MigrationService(HistoryStore? history = null)
    {
        History = history ?? new HistoryStore();
        LogFolder = Path.Combine(History.Folder, "logs");
    }

    /// <summary>Rileva i dati sul PC in uso (Windows) oppure su un disco offline / cartella con struttura Users.</summary>
    public SourceDiscovery Discover(string? offlineRoot = null, bool includeSecondaryDrives = true)
    {
        if (!string.IsNullOrWhiteSpace(offlineRoot)) return DiscoveryService.DiscoverOffline(offlineRoot, includeSecondaryDrives);
        if (!OperatingSystem.IsWindows())
            throw new MigrationException("Il rilevamento del computer in uso funziona solo su Windows: indicare un disco offline.");
        return DiscoveryService.DiscoverLocal(includeSecondaryDrives);
    }

    public ScanResult Analyze(SourceDiscovery source, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var scanner = new Scanner { GlobalExcludes = CategoryCatalog.GlobalExcludes };
        var scan = scanner.Scan(source.AllItems, source.Computer, source.Users, progress, ct);
        scan.Warnings.AddRange(source.Warnings);
        if (OperatingSystem.IsWindows() && source.Computer.SourceKind == SourceKind.LocalComputer && !source.Computer.IsElevated
            && source.Users.Count > 1)
            scan.Warnings.Add("Il programma non è eseguito come amministratore: i profili di altri utenti potrebbero non essere leggibili.");
        return scan;
    }

    public List<InstalledApp> InventoryApps(SourceDiscovery source, List<string>? warnings = null) =>
        source.Computer.SourceKind == SourceKind.LocalComputer ? AppInventory.GetInstalledApps(warnings) : new();

    public string NewLogPath(string operation) => Path.Combine(LogFolder, $"{operation}_{DateTime.Now:yyyyMMdd_HHmmss}.log");

    public sealed record BackupRun(BackupResult Result, ReportData Report, string? ReportPath);

    public async Task<BackupRun> BackupAsync(SourceDiscovery source, ScanResult scan, BackupOptions options, MigrationLog log,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var apps = InventoryApps(source, scan.Warnings);
        var writer = new BackupWriter(log);
        var result = await writer.CreateAsync(scan, options, apps, progress, ct);
        return Finish(scan, result, options, log);
    }

    public async Task<BackupRun> ResumeBackupAsync(string folder, BackupOptions options, MigrationLog log,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var writer = new BackupWriter(log);
        var result = await writer.ResumeAsync(folder, options, progress, ct);
        var m = result.Manifest!;
        var scan = new ScanResult { Computer = m.Source, Users = m.Users, Items = m.Items, Files = m.Files, Skipped = m.Skipped, Warnings = m.Warnings };
        return Finish(scan, result, options, log);
    }

    private BackupRun Finish(ScanResult scan, BackupResult result, BackupOptions options, MigrationLog log)
    {
        var report = ReportBuilder.ForBackup(scan, result, options);
        string? path = null;
        if (!result.Simulated && result.BackupFolder is not null)
        {
            try { path = ReportWriter.WriteBoth(report, Path.Combine(result.BackupFolder, "report"), "report-backup"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Warn($"Report non salvato nel backup: {e.Message}"); }
        }
        path ??= ReportWriter.WriteBoth(report, Path.Combine(History.Folder, "report"), $"backup_{DateTime.Now:yyyyMMdd_HHmmss}");
        History.Add(report, path);
        return new BackupRun(result, report, path);
    }

    public sealed record RestoreRun(RestoreResult Result, ReportData Report, string? ReportPath);

    public async Task<RestoreRun> RestoreAsync(BackupSession session, RestoreOptions options, MigrationLog log,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var restorer = new Restorer(log);
        var result = await restorer.RunAsync(session, options, progress, ct);
        var report = ReportBuilder.ForRestore(session, result, Environment.MachineName);
        string folder;
        var firstUser = options.UserMap.Values.FirstOrDefault();
        if (!result.Simulated && firstUser is not null)
        {
            var docs = firstUser.KnownFolders.TryGetValue("Documents", out var d) ? d : Path.Combine(firstUser.ProfilePath, "Documents");
            folder = Path.Combine(docs, "TD Migration", "Report");
        }
        else folder = Path.Combine(History.Folder, "report");
        string? path = null;
        try { path = ReportWriter.WriteBoth(report, folder, $"migrazione_{DateTime.Now:yyyyMMdd_HHmmss}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.Warn($"Report non salvato: {e.Message}"); }
        History.Add(report, path);
        return new RestoreRun(result, report, path);
    }

    /// <summary>
    /// Associazione automatica utenti: stesso nome, altrimenti l'utente corrente del nuovo PC
    /// quando sia il backup sia il nuovo PC hanno un solo utente.
    /// </summary>
    public static Dictionary<string, TargetUser> SuggestUserMap(IEnumerable<string> sourceUsers, IReadOnlyList<TargetUser> targets, TargetUser? current)
    {
        var map = new Dictionary<string, TargetUser>(StringComparer.OrdinalIgnoreCase);
        var src = sourceUsers.ToList();
        foreach (var s in src)
        {
            var same = targets.FirstOrDefault(t => t.UserName.Equals(s, StringComparison.OrdinalIgnoreCase));
            if (same is not null) map[s] = same;
        }
        var unmatched = src.Where(s => !map.ContainsKey(s)).ToList();
        if (unmatched.Count == 1 && current is not null && !map.Values.Contains(current)) map[unmatched[0]] = current;
        return map;
    }

    /// <summary>Utenti del computer in uso, per il ripristino.</summary>
    public static (List<TargetUser> All, TargetUser? Current) LocalTargetUsers()
    {
        if (!OperatingSystem.IsWindows()) return (new(), null);
        var all = WindowsInfo.GetTargetUsers();
        var current = all.FirstOrDefault(u => u.ProfilePath.Equals(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase));
        return (all, current);
    }
}
