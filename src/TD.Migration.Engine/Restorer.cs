using System.Collections.Concurrent;
using System.Security.Cryptography;
using TD.Migration.Core;
using TD.Migration.Security;

namespace TD.Migration.Engine;

public enum RestoreOutcome { Restored, RestoredRenamed, ReplacedKeepingOld, Identical, SkippedConflict, Failed, Planned }

public sealed class RestoreFileResult
{
    public string ItemId { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public string? TargetPath { get; set; }
    public RestoreOutcome Outcome { get; set; }
    public string? Detail { get; set; }
}

public sealed class RestoreItemPlan
{
    public MigrationItem Item { get; set; } = new();
    public string? TargetRoot { get; set; }
    public bool Redirected { get; set; }
    public string? Problem { get; set; }
}

public sealed class RestoreResult
{
    public bool Simulated { get; set; }
    public DateTime StartedUtc { get; set; }
    public TimeSpan Duration { get; set; }
    public List<RestoreItemPlan> Plans { get; set; } = new();
    public List<RestoreFileResult> Files { get; set; } = new();
    public List<string> ManualActions { get; set; } = new();
    public long BytesWritten { get; set; }
    public long? RequiredBytes { get; set; }
    public int Count(RestoreOutcome o) => Files.Count(f => f.Outcome == o);
    public int Verified => Files.Count(f => f.Outcome is RestoreOutcome.Restored or RestoreOutcome.RestoredRenamed or RestoreOutcome.ReplacedKeepingOld or RestoreOutcome.Identical);
}

/// <summary>
/// Ripristino sul nuovo computer. Regole di sicurezza:
///  - nessun file esistente viene eliminato: in caso di conflitto si rinomina;
///  - ogni file viene scritto come .tdpart, verificato con SHA-256 e solo allora rinominato;
///  - i percorsi del manifest sono validati e confinati nella cartella di destinazione;
///  - non si scrive attraverso junction o collegamenti simbolici presenti nella destinazione.
/// </summary>
public sealed class Restorer(MigrationLog log)
{
    public const string RenamedSuffix = " (migrato)";
    public const string OldSuffix = " (precedente)";

    public RestoreResult Plan(BackupSession session, RestoreOptions options) => Run(session, options, simulate: true);

    public Task<RestoreResult> RunAsync(BackupSession session, RestoreOptions options, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default) =>
        Task.Run(() => Run(session, options, options.Simulate, progress, ct), CancellationToken.None);

    private RestoreResult Run(BackupSession session, RestoreOptions options, bool simulate,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var result = new RestoreResult { Simulated = simulate, StartedUtc = DateTime.UtcNow };
        if (session.IsPlanOnly)
            throw new MigrationException("Il backup non è stato completato: riprendere il backup sul vecchio computer prima di ripristinarlo.");
        var manifest = session.Manifest;
        var items = manifest.Items.Where(i => options.ItemIds is null || options.ItemIds.Contains(i.Id)).ToList();

        // 1. Pianificazione delle destinazioni per elemento
        var plans = new Dictionary<string, RestoreItemPlan>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var plan = new RestoreItemPlan { Item = item };
            try
            {
                plan.TargetRoot = ResolveTargetRoot(item, options, out var redirectedNote);
                if (plan.TargetRoot is not null && item.RestoreMode == RestoreMode.OnlyIfTargetMissing && HasContent(plan.TargetRoot))
                {
                    var docs = DocumentsOf(item, options);
                    plan.TargetRoot = Path.Combine(docs, "TD Migration", "Da verificare", PathSafety.ToSafeName(item.DisplayName));
                    plan.Redirected = true;
                    result.ManualActions.Add($"{item.DisplayName} ({item.OwnerUser}): la destinazione conteneva già dati, il contenuto è stato messo in \"{plan.TargetRoot}\". {item.ManualAction}");
                }
                else if (item.ManualAction is not null && manifest.Files.Any(f => f.ItemId == item.Id))
                    result.ManualActions.Add($"{item.DisplayName}{(item.OwnerUser is null ? "" : $" ({item.OwnerUser})")}: {item.ManualAction}");
                if (redirectedNote is not null) result.ManualActions.Add(redirectedNote);
            }
            catch (MigrationException e) { plan.Problem = e.Message; }
            plans[item.Id] = plan;
            result.Plans.Add(plan);
            log.Info($"{item.DisplayName}: {(plan.TargetRoot ?? "non ripristinabile")} {(plan.Problem ?? "")}".TrimEnd());
        }

        var files = manifest.Files.Where(f => !f.Failed && plans.ContainsKey(f.ItemId)).ToList();
        result.RequiredBytes = files.Sum(f => f.Size);
        var tracker = new ProgressTracker(OperationPhase.Restore, files.Count, result.RequiredBytes.Value, progress);
        var outcomes = new ConcurrentBag<RestoreFileResult>();
        var checkedDirs = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var nameLocks = new object();
        long written = 0;

        if (!simulate) CheckSpace(plans.Values, files, log);

        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Parallelism), CancellationToken = ct }, rec =>
        {
            var plan = plans[rec.ItemId];
            var r = new RestoreFileResult { ItemId = rec.ItemId, RelativePath = rec.RelativePath };
            try
            {
                if (plan.TargetRoot is null) throw new MigrationException(plan.Problem ?? "Destinazione non disponibile per questo elemento.");
                var target = PathSafety.CombineUnder(plan.TargetRoot, rec.RelativePath);
                r.TargetPath = target;
                if (simulate)
                {
                    r.Outcome = RestoreOutcome.Planned;
                    r.Detail = File.Exists(target) ? "Esiste già: verrà applicata la politica dei conflitti." : null;
                }
                else
                {
                    EnsureNoLinks(plan.TargetRoot, Path.GetDirectoryName(target)!, checkedDirs);
                    RestoreFile(session, rec, target, options, r, nameLocks, tracker, ct);
                    if (r.Outcome is not (RestoreOutcome.Identical or RestoreOutcome.SkippedConflict)) Interlocked.Add(ref written, rec.Size);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or MigrationException or InvalidDataException)
            {
                r.Outcome = RestoreOutcome.Failed;
                r.Detail = e is MigrationException or InvalidDataException ? e.Message : IoErrors.Describe(e);
                log.Error($"Ripristino non riuscito: {rec.ItemId}/{rec.RelativePath} — {r.Detail}");
            }
            outcomes.Add(r);
            tracker.FileDone(rec.RelativePath);
        });
        tracker.Report(true);
        result.Files = outcomes.OrderBy(o => o.ItemId).ThenBy(o => o.RelativePath, StringComparer.Ordinal).ToList();
        result.BytesWritten = written;
        result.Duration = DateTime.UtcNow - result.StartedUtc;
        log.Info($"Ripristino {(simulate ? "simulato" : "terminato")}: {result.Count(RestoreOutcome.Restored)} ripristinati, " +
                 $"{result.Count(RestoreOutcome.RestoredRenamed)} rinominati per conflitto, {result.Count(RestoreOutcome.Identical)} già identici, " +
                 $"{result.Count(RestoreOutcome.SkippedConflict)} saltati, {result.Count(RestoreOutcome.Failed)} errori.");
        return result;
    }

    private void RestoreFile(BackupSession session, FileRecord rec, string target, RestoreOptions options, RestoreFileResult r,
        object nameLocks, ProgressTracker tracker, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string finalPath = target;
        bool replaceExisting = false;

        if (Directory.Exists(target)) throw new MigrationException("Nella destinazione esiste una cartella con lo stesso nome del file.");
        if (File.Exists(target))
        {
            var existing = new FileInfo(target);
            if (existing.Length == rec.Size && rec.Sha256 is not null
                && string.Equals(Hashing.Sha256File(target, ct), rec.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                r.Outcome = RestoreOutcome.Identical;
                tracker.AddBytes(rec.Size);
                return;
            }
            switch (options.ConflictPolicy)
            {
                case ConflictPolicy.Skip:
                    r.Outcome = RestoreOutcome.SkippedConflict;
                    r.Detail = "Esiste già un file diverso con lo stesso nome: lasciato invariato.";
                    tracker.AddBytes(rec.Size);
                    return;
                case ConflictPolicy.ReplaceIfNewer when rec.LastWriteUtc <= existing.LastWriteTimeUtc:
                    r.Outcome = RestoreOutcome.SkippedConflict;
                    r.Detail = "Il file presente è più recente o uguale: lasciato invariato.";
                    tracker.AddBytes(rec.Size);
                    return;
                case ConflictPolicy.ReplaceIfNewer:
                case ConflictPolicy.ReplaceKeepOld:
                    replaceExisting = true;
                    break;
                default:
                    lock (nameLocks) finalPath = UniqueName(target, RenamedSuffix);
                    break;
            }
        }

        var tmp = finalPath + ".tdpart";
        for (int attempt = 0; ; attempt++)
        {
            long counted = 0;
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long len;
                using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    len = session.ReadInto(rec, dst, hash, n => { counted += n; tracker.AddBytes(n); }, ct);
                    dst.Flush(true);
                }
                var hex = Hashing.ToHex(hash.GetHashAndReset());
                if (len != rec.Size || !string.Equals(hex, rec.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    BackupWriter.TryDelete(tmp);
                    throw new MigrationException("Verifica d'integrità non superata: il file nel backup è danneggiato. Il file non è stato ripristinato.");
                }
                FileTimes.Apply(tmp, rec, attributes: false);
                lock (nameLocks)
                {
                    if (replaceExisting && File.Exists(target))
                    {
                        var old = UniqueName(target, OldSuffix);
                        File.Move(target, old);
                        r.Detail = $"Il file precedente è stato conservato come \"{Path.GetFileName(old)}\".";
                        r.Outcome = RestoreOutcome.ReplacedKeepingOld;
                    }
                    else if (File.Exists(finalPath))
                    {
                        finalPath = UniqueName(target, RenamedSuffix); // comparso nel frattempo
                    }
                    File.Move(tmp, finalPath, overwrite: false);
                }
                FileTimes.Apply(finalPath, rec, attributes: true);
                if (r.Outcome != RestoreOutcome.ReplacedKeepingOld)
                {
                    r.Outcome = finalPath == target ? RestoreOutcome.Restored : RestoreOutcome.RestoredRenamed;
                    if (finalPath != target) r.Detail = $"Esisteva già un file diverso: salvato come \"{Path.GetFileName(finalPath)}\".";
                }
                r.TargetPath = finalPath;
                return;
            }
            catch (OperationCanceledException) { BackupWriter.TryDelete(tmp); throw; }
            catch (IOException e) when (attempt < options.RetryCount && e is not FileNotFoundException and not DirectoryNotFoundException && !IoErrors.IsDiskFull(e))
            {
                tracker.AddBytes(-counted);
                BackupWriter.TryDelete(tmp);
                log.Warn($"Tentativo {attempt + 1} di ripristino non riuscito per {finalPath}: {IoErrors.Describe(e)}");
                Thread.Sleep(options.RetryDelayMs * (attempt + 1));
            }
            catch { BackupWriter.TryDelete(tmp); throw; }
        }
    }

    internal static string UniqueName(string path, string suffix)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var candidate = Path.Combine(dir, name + suffix + ext);
        for (int i = 2; File.Exists(candidate) || File.Exists(candidate + ".tdpart"); i++)
            candidate = Path.Combine(dir, $"{name}{suffix.TrimEnd(')')} {i}){ext}");
        return candidate;
    }

    /// <summary>Calcola la cartella di destinazione di un elemento sul nuovo computer.</summary>
    public static string? ResolveTargetRoot(MigrationItem item, RestoreOptions options, out string? note)
    {
        note = null;
        switch (item.TargetKind)
        {
            case TargetKind.PublicRelative:
                return item.TargetName.Length == 0 ? options.PublicRoot : PathSafety.CombineUnder(options.PublicRoot, item.TargetName);
            case TargetKind.AbsoluteOrFallback:
            {
                var original = item.TargetName;
                var root = Path.GetPathRoot(original);
                if (options.RestoreSecondaryToSameDrive && item.PreferSameLocation && !string.IsNullOrEmpty(root)
                    && OperatingSystem.IsWindows() && !IsSystemDrive(root) && IsFixedDrive(root))
                    return original;
                var fallback = options.FallbackRoot ?? Path.Combine(DocumentsOf(item, options), "TD Migration", "Altri dischi");
                var rel = Path.GetRelativePath(string.IsNullOrEmpty(root) ? "/" : root, original);
                var driveName = string.IsNullOrEmpty(root) ? "radice" : PathSafety.ToSafeName(root.TrimEnd('\\', '/', ':').Replace(":", ""));
                var target = PathSafety.CombineUnder(Path.Combine(fallback, "Unità " + driveName), rel.Replace('\\', '/'));
                note = $"\"{original}\" ripristinata in \"{target}\" (unità originale non disponibile o di sistema).";
                return target;
            }
        }
        var user = MapUser(item, options);
        if (item.TargetKind == TargetKind.ProfileRelative)
            return PathSafety.CombineUnder(user.ProfilePath, item.TargetName);
        // KnownFolder: "Documents" oppure "Documents/sottocartella"
        var parts = item.TargetName.Split('/', 2);
        var baseDir = user.KnownFolders.TryGetValue(parts[0], out var kf) && !string.IsNullOrWhiteSpace(kf)
            ? kf : DefaultKnownFolder(user.ProfilePath, parts[0]);
        return parts.Length == 1 ? baseDir : PathSafety.CombineUnder(baseDir, parts[1]);
    }

    private static TargetUser MapUser(MigrationItem item, RestoreOptions options)
    {
        if (item.OwnerUser is null) throw new MigrationException("Elemento senza utente associato.");
        if (options.UserMap.TryGetValue(item.OwnerUser, out var u)) return u;
        throw new MigrationException($"Utente \"{item.OwnerUser}\" non associato a nessun utente del nuovo computer: elemento non ripristinato.");
    }

    private static string DocumentsOf(MigrationItem item, RestoreOptions options)
    {
        TargetUser? user = null;
        if (item.OwnerUser is not null) options.UserMap.TryGetValue(item.OwnerUser, out user);
        user ??= options.UserMap.Values.FirstOrDefault();
        if (user is null) return options.FallbackRoot ?? options.PublicRoot;
        return user.KnownFolders.TryGetValue("Documents", out var d) ? d : DefaultKnownFolder(user.ProfilePath, "Documents");
    }

    private static string DefaultKnownFolder(string profile, string key) => key switch
    {
        "SavedGames" => Path.Combine(profile, "Saved Games"),
        _ => Path.Combine(profile, key),
    };

    private static bool IsSystemDrive(string root) =>
        string.Equals(Path.GetPathRoot(Environment.SystemDirectory), root, StringComparison.OrdinalIgnoreCase);

    private static bool IsFixedDrive(string root)
    {
        try { var d = new DriveInfo(root); return d.IsReady && d.DriveType == DriveType.Fixed; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    private static bool HasContent(string dir)
    {
        try { return Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Impedisce di scrivere attraverso junction/collegamenti simbolici sotto la radice di destinazione.</summary>
    private static void EnsureNoLinks(string root, string dir, ConcurrentDictionary<string, bool> cache)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        while (current.Length > fullRoot.Length && PathSafety.IsSameOrInside(current, fullRoot))
        {
            if (cache.TryGetValue(current, out var safe))
            {
                if (safe) return;
                throw new MigrationException($"La destinazione contiene un collegamento simbolico o una junction ({current}): per sicurezza il file non è stato scritto.");
            }
            var info = new DirectoryInfo(current);
            bool ok = !info.Exists || info.LinkTarget is null;
            cache[current] = ok;
            if (!ok) throw new MigrationException($"La destinazione contiene un collegamento simbolico o una junction ({current}): per sicurezza il file non è stato scritto.");
            current = Path.GetDirectoryName(current)!;
        }
    }

    private static void CheckSpace(IEnumerable<RestoreItemPlan> plans, List<FileRecord> files, MigrationLog log)
    {
        var bytesByRoot = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var planById = plans.Where(p => p.TargetRoot is not null).ToDictionary(p => p.Item.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            if (!planById.TryGetValue(f.ItemId, out var p)) continue;
            var root = Path.GetPathRoot(Path.GetFullPath(p.TargetRoot!)) ?? "/";
            bytesByRoot[root] = bytesByRoot.GetValueOrDefault(root) + f.Size;
        }
        foreach (var (root, bytes) in bytesByRoot)
        {
            var free = SystemFreeSpaceProvider.Instance.GetFreeBytes(root);
            if (free is long fb && fb < bytes * 1.02)
                throw new MigrationException($"Spazio insufficiente su {root}: servono {ByteFormat.Format(bytes)}, disponibili {ByteFormat.Format(fb)}.");
            log.Info($"Spazio su {root}: richiesti {ByteFormat.Format(bytes)}, disponibili {(free is long f2 ? ByteFormat.Format(f2) : "sconosciuto")}.");
        }
    }
}
