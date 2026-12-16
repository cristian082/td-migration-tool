using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using TD.Migration.Core;
using TD.Migration.Security;

namespace TD.Migration.Engine;

public sealed class BackupResult
{
    public string? BackupFolder { get; set; }
    public BackupStatus Status { get; set; }
    public bool Simulated { get; set; }
    public int FilesTotal { get; set; }
    public int FilesCopied { get; set; }
    public int FilesAlreadyPresent { get; set; }
    public int FilesFailed { get; set; }
    public long BytesTotal { get; set; }
    public long BytesCopied { get; set; }
    public long RequiredBytes { get; set; }
    public long? FreeBytes { get; set; }
    public DateTime StartedUtc { get; set; }
    public TimeSpan Duration { get; set; }
    public VerifyResult? Verify { get; set; }
    public BackupManifest? Manifest { get; set; }
}

public sealed class VerifyResult
{
    public int Checked { get; set; }
    public int Ok { get; set; }
    public List<SkippedEntry> Problems { get; set; } = new();
    public bool Success => Problems.Count == 0;
}

/// <summary>Backup aperto per lettura: intestazione, manifest e chiave (se cifrato).</summary>
public sealed class BackupSession : IDisposable
{
    public required string Folder { get; init; }
    public required BackupHeader Header { get; init; }
    public required BackupManifest Manifest { get; init; }
    public byte[]? Key { get; init; }
    /// <summary>True se il manifest è quello pianificato di un backup non terminato.</summary>
    public bool IsPlanOnly { get; init; }

    public string StoredPath(FileRecord rec) => PathSafety.CombineUnder(Folder, rec.StoredName);

    /// <summary>Apre in lettura il contenuto originale di un file del backup (decifrandolo se necessario) verso un flusso.</summary>
    public long ReadInto(FileRecord rec, Stream? destination, IncrementalHash hash, Action<long>? onBytes, CancellationToken ct)
    {
        using var src = new FileStream(StoredPath(rec), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        if (Key is not null) return BackupCrypto.Decrypt(src, destination, Key, hash, onBytes, ct);
        var buf = new byte[1 << 20];
        long total = 0; int r;
        while ((r = src.Read(buf)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buf, 0, r);
            destination?.Write(buf, 0, r);
            total += r;
            onBytes?.Invoke(r);
        }
        return total;
    }

    public void Dispose() { if (Key is not null) CryptographicOperations.ZeroMemory(Key); }
}

public static class BackupReader
{
    public static BackupHeader ReadHeader(string folder)
    {
        var path = Path.Combine(folder, BackupHeader.FileName);
        if (!File.Exists(path)) throw new MigrationException("La cartella selezionata non contiene un backup di TD Migration Tool.");
        BackupHeader header;
        try { header = Json.Deserialize<BackupHeader>(File.ReadAllBytes(path)); }
        catch (JsonException e) { throw new MigrationException("L'intestazione del backup è danneggiata.", e); }
        if (header.Format != "TD-MIGRATION-BACKUP") throw new MigrationException("Formato di backup non riconosciuto.");
        if (header.FormatVersion > AppInfo.BackupFormatVersion)
            throw new MigrationException($"Il backup è stato creato con una versione più recente del programma (formato {header.FormatVersion}). Aggiornare TD Migration Tool.");
        return header;
    }

    public static BackupSession Open(string folder, string? password)
    {
        folder = Path.GetFullPath(folder);
        var header = ReadHeader(folder);
        byte[]? key = null;
        if (header.Encrypted)
        {
            if (string.IsNullOrEmpty(password)) throw new MigrationException("Il backup è cifrato: inserire la password.");
            if (header.Kdf is null || header.KeyCheck is null) throw new MigrationException("Parametri di cifratura mancanti nel backup.");
            if (header.Kdf.Iterations < 100_000 || header.Kdf.Iterations > 10_000_000) throw new MigrationException("Parametri di cifratura non validi.");
            key = BackupCrypto.DeriveMasterKey(password, Convert.FromBase64String(header.Kdf.Salt), header.Kdf.Iterations);
            if (!BackupCrypto.VerifyKeyCheck(key, Convert.FromBase64String(header.KeyCheck)))
            {
                CryptographicOperations.ZeroMemory(key);
                throw new WrongPasswordException();
            }
        }
        string finalName = header.Encrypted ? BackupManifest.EncryptedName : BackupManifest.PlainName;
        string planName = header.Encrypted ? BackupManifest.PlanEncryptedName : BackupManifest.PlanPlainName;
        bool planOnly = !File.Exists(Path.Combine(folder, finalName));
        var manifestPath = Path.Combine(folder, planOnly ? planName : finalName);
        if (!File.Exists(manifestPath)) throw new MigrationException("Il manifest del backup è mancante: il backup è incompleto o danneggiato.");
        BackupManifest manifest;
        try
        {
            var bytes = File.ReadAllBytes(manifestPath);
            if (key is not null) bytes = BackupCrypto.DecryptBytes(bytes, key);
            manifest = Json.Deserialize<BackupManifest>(bytes);
        }
        catch (Exception e) when (e is JsonException or CryptographicException or InvalidDataException)
        {
            throw new MigrationException("Il manifest del backup è danneggiato.", e);
        }
        Validate(manifest);
        return new BackupSession { Folder = folder, Header = header, Manifest = manifest, Key = key, IsPlanOnly = planOnly };
    }

    /// <summary>Il manifest è un dato non fidato: si validano tutti i percorsi prima di usarli.</summary>
    private static void Validate(BackupManifest m)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in m.Items)
        {
            PathSafety.ValidateRelative(item.Id);
            if (item.Id.Contains('/') || !ids.Add(item.Id)) throw new InvalidDataException($"Elemento non valido nel manifest: {item.Id}");
            if (item.TargetKind != TargetKind.AbsoluteOrFallback && item.TargetName.Length > 0)
                PathSafety.ValidateRelative(item.TargetName);
        }
        foreach (var f in m.Files)
        {
            if (!ids.Contains(f.ItemId)) throw new InvalidDataException($"File associato a un elemento inesistente: {f.ItemId}");
            PathSafety.ValidateRelative(f.RelativePath);
            var stored = PathSafety.ValidateRelative(f.StoredName);
            if (!stored.StartsWith("data/", StringComparison.Ordinal)) throw new InvalidDataException($"Percorso di archiviazione non valido: {f.StoredName}");
            if (f.Size < 0) throw new InvalidDataException("Dimensione di file non valida nel manifest.");
        }
    }
}

/// <summary>Crea e riprende i backup portatili su disco esterno, NAS o cartella condivisa.</summary>
public sealed class BackupWriter(MigrationLog log, IFreeSpaceProvider? freeSpace = null)
{
    private const string JournalName = "journal.jsonl";
    private readonly IFreeSpaceProvider _space = freeSpace ?? SystemFreeSpaceProvider.Instance;

    /// <summary>Chiamato dopo ogni file copiato (usato dai test per simulare interruzioni).</summary>
    public Action<FileRecord>? AfterFileCopied { get; set; }

    /// <summary>Controllo di presenza della destinazione (sostituibile nei test per simulare lo scollegamento del disco).</summary>
    public Func<string, bool> DestinationExists { get; set; } = Directory.Exists;

    public static long EstimateRequiredBytes(IReadOnlyCollection<FileRecord> files, bool encrypted, double margin)
    {
        long data = files.Sum(f => f.Size);
        long overhead = encrypted ? files.Sum(f => 45 + 21 * (f.Size / BackupCrypto.ChunkSize + 1)) : 0;
        long manifest = files.Count * 400L + (1 << 20);
        return (long)((data + overhead + manifest) * (1 + margin));
    }

    public async Task<BackupResult> CreateAsync(ScanResult scan, BackupOptions options, IEnumerable<InstalledApp>? apps = null,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        bool encrypted = !string.IsNullOrEmpty(options.Password);
        var result = new BackupResult { StartedUtc = started, Simulated = options.Simulate, FilesTotal = scan.Files.Count, BytesTotal = scan.TotalBytes };
        result.RequiredBytes = EstimateRequiredBytes(scan.Files, encrypted, options.SpaceMargin);
        result.FreeBytes = _space.GetFreeBytes(options.DestinationRoot);
        log.Info($"Backup: {scan.Files.Count} file, {ByteFormat.Format(scan.TotalBytes)}, spazio richiesto stimato {ByteFormat.Format(result.RequiredBytes)}, libero {(result.FreeBytes is long fb ? ByteFormat.Format(fb) : "sconosciuto")}.");

        if (result.FreeBytes is long free && free < result.RequiredBytes)
            throw new MigrationException($"Spazio insufficiente sulla destinazione: servono circa {ByteFormat.Format(result.RequiredBytes)}, disponibili {ByteFormat.Format(free)}.");
        if (options.Simulate)
        {
            log.Info("Modalità simulazione: nessun file è stato scritto.");
            result.Status = BackupStatus.Completed;
            result.Duration = DateTime.UtcNow - started;
            return result;
        }
        if (!Directory.Exists(options.DestinationRoot))
            throw new DestinationUnavailableException($"La destinazione non è raggiungibile: {options.DestinationRoot}");

        var name = $"TD-Backup_{PathSafety.ToSafeName(options.Label ?? scan.Computer.MachineName)}_{DateTime.Now:yyyyMMdd_HHmmss}";
        var folder = Path.Combine(options.DestinationRoot, name);
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, "data"));

        var header = new BackupHeader { Label = options.Label, Encrypted = encrypted, FileCount = scan.Files.Count, TotalBytes = scan.TotalBytes };
        byte[]? key = null;
        if (encrypted)
        {
            if (!BackupCrypto.IsSupported) throw new MigrationException("AES-GCM non è supportato da questo sistema.");
            var salt = BackupCrypto.NewSalt();
            header.Kdf = new KdfInfo { Iterations = BackupCrypto.DefaultIterations, Salt = Convert.ToBase64String(salt) };
            key = BackupCrypto.DeriveMasterKey(options.Password!, salt, BackupCrypto.DefaultIterations);
            header.KeyCheck = Convert.ToBase64String(BackupCrypto.ComputeKeyCheck(key));
        }
        try
        {
            var manifest = new BackupManifest
            {
                BackupId = header.BackupId, CreatedUtc = header.CreatedUtc, Source = scan.Computer,
                Users = scan.Users, Items = scan.Items, Files = scan.Files, Skipped = scan.Skipped,
                Warnings = scan.Warnings, Applications = apps?.ToList() ?? new(),
            };
            foreach (var f in manifest.Files)
                f.StoredName = encrypted ? $"data/{f.Index % 256:x2}/{f.Index:x8}.tde" : $"data/{f.ItemId}/{f.RelativePath}";
            WriteJsonAtomic(Path.Combine(folder, BackupHeader.FileName), header, null);
            WriteJsonAtomic(Path.Combine(folder, encrypted ? BackupManifest.PlanEncryptedName : BackupManifest.PlanPlainName), manifest, key);
            log.Info($"Cartella di backup: {folder}{(encrypted ? " (cifrato AES-256-GCM)" : "")}");
            result.BackupFolder = folder;
            return await RunAsync(folder, header, manifest, key, options, new Dictionary<int, JournalEntry>(), result, progress, ct);
        }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Riprende un backup interrotto: i file già completati e invariati non vengono ricopiati.</summary>
    public async Task<BackupResult> ResumeAsync(string folder, BackupOptions options, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        using var session = BackupReader.Open(folder, options.Password);
        if (!session.IsPlanOnly && session.Header.Status is BackupStatus.Completed or BackupStatus.CompletedWithErrors)
            throw new MigrationException("Questo backup è già completo: non c'è nulla da riprendere.");
        var done = ReadJournal(Path.Combine(session.Folder, JournalName));
        log.Info($"Ripresa del backup {session.Folder}: {done.Count} file già completati secondo il registro.");
        var result = new BackupResult
        {
            StartedUtc = DateTime.UtcNow, BackupFolder = session.Folder, FilesTotal = session.Manifest.Files.Count,
            BytesTotal = session.Manifest.Files.Sum(f => f.Size),
        };
        var keyCopy = session.Key?.ToArray();
        try { return await RunAsync(session.Folder, session.Header, session.Manifest, keyCopy, options, done, result, progress, ct); }
        finally { if (keyCopy is not null) CryptographicOperations.ZeroMemory(keyCopy); }
    }

    private sealed record JournalEntry(int I, string H, long S, long M);

    private async Task<BackupResult> RunAsync(string folder, BackupHeader header, BackupManifest manifest, byte[]? key,
        BackupOptions options, Dictionary<int, JournalEntry> done, BackupResult result, IProgress<ProgressInfo>? progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var itemsById = manifest.Items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
        var tracker = new ProgressTracker(OperationPhase.Copy, manifest.Files.Count, manifest.Files.Sum(f => f.Size), progress);
        header.Status = BackupStatus.InProgress;
        WriteJsonAtomic(Path.Combine(folder, BackupHeader.FileName), header, null);

        var journalLock = new object();
        using var journal = new StreamWriter(new FileStream(Path.Combine(folder, JournalName), FileMode.Append, FileAccess.Write, FileShare.Read));
        int copied = 0, already = 0, failed = 0;
        long bytesCopied = 0;
        Exception? fatal = null;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);

        await Task.Run(() =>
        {
            try
            {
                Parallel.ForEach(manifest.Files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Parallelism), CancellationToken = linked.Token }, rec =>
                {
                    var item = itemsById[rec.ItemId];
                    var source = Path.Combine(item.SourcePath, rec.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                    var dest = PathSafety.CombineUnder(folder, rec.StoredName);
                    if (done.TryGetValue(rec.Index, out var j) && IsStillValid(j, rec, source, dest, key is not null))
                    {
                        rec.Sha256 = j.H;
                        Interlocked.Increment(ref already);
                        tracker.AddBytes(rec.Size);
                        tracker.FileDone(rec.RelativePath);
                        return;
                    }
                    rec.Failed = false; rec.FailureReason = null;
                    try
                    {
                        long n = CopyWithRetry(rec, source, dest, folder, key, options, tracker, linked.Token);
                        Interlocked.Add(ref bytesCopied, n);
                        Interlocked.Increment(ref copied);
                        lock (journalLock)
                        {
                            journal.WriteLine(JsonSerializer.Serialize(new JournalEntry(rec.Index, rec.Sha256!, rec.Size, rec.LastWriteUtc.Ticks), Json.Compact));
                            journal.Flush();
                        }
                        AfterFileCopied?.Invoke(rec);
                    }
                    catch (MigrationException e) // errore bloccante: destinazione scollegata o piena
                    {
                        fatal ??= e;
                        linked.Cancel();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
                    {
                        rec.Failed = true;
                        rec.FailureReason = IoErrors.Describe(e);
                        Interlocked.Increment(ref failed);
                        log.Error($"Non copiato: {source} — {rec.FailureReason}");
                    }
                    tracker.FileDone(rec.RelativePath);
                });
            }
            catch (OperationCanceledException) { /* gestito sotto: annullamento o errore bloccante */ }
        }, CancellationToken.None).ConfigureAwait(false);

        tracker.Report(true);
        result.FilesCopied = copied; result.FilesAlreadyPresent = already; result.FilesFailed = failed; result.BytesCopied = bytesCopied;
        result.BackupFolder = folder;

        if (fatal is not null || ct.IsCancellationRequested)
        {
            header.Status = BackupStatus.Cancelled;
            TryWriteHeader(folder, header);
            journal.Flush();
            if (fatal is not null)
            {
                log.Error(fatal.Message + " Il backup può essere ripreso quando la destinazione torna disponibile.");
                throw fatal;
            }
            log.Warn("Backup annullato dall'utente. Può essere ripreso in seguito.");
            ct.ThrowIfCancellationRequested();
        }

        manifest.CompletedUtc = DateTime.UtcNow;
        header.CompletedUtc = manifest.CompletedUtc;
        header.Status = failed > 0 ? BackupStatus.CompletedWithErrors : BackupStatus.Completed;
        WriteJsonAtomic(Path.Combine(folder, key is not null ? BackupManifest.EncryptedName : BackupManifest.PlainName), manifest, key);
        journal.Dispose();
        TryDelete(Path.Combine(folder, JournalName));
        TryDelete(Path.Combine(folder, key is not null ? BackupManifest.PlanEncryptedName : BackupManifest.PlanPlainName));
        WriteJsonAtomic(Path.Combine(folder, BackupHeader.FileName), header, null);
        log.Info($"Copia terminata: {copied} copiati, {already} già presenti, {failed} non copiati, {ByteFormat.Format(bytesCopied)} in {sw.Elapsed:hh\\:mm\\:ss}.");

        if (options.VerifyAfterCopy)
        {
            result.Verify = BackupVerifier.Verify(folder, manifest, key, log, progress, ct);
            if (!result.Verify.Success && header.Status == BackupStatus.Completed)
            {
                header.Status = BackupStatus.CompletedWithErrors;
                WriteJsonAtomic(Path.Combine(folder, BackupHeader.FileName), header, null);
            }
        }
        result.Status = header.Status;
        result.Manifest = manifest;
        result.Duration = DateTime.UtcNow - result.StartedUtc;
        return result;
    }

    private static bool IsStillValid(JournalEntry j, FileRecord rec, string source, string dest, bool encrypted)
    {
        try
        {
            var fi = new FileInfo(source);
            var di = new FileInfo(dest);
            if (!fi.Exists || !di.Exists) return false;
            if (fi.Length != j.S || fi.LastWriteTimeUtc.Ticks != j.M) return false; // sorgente modificata dopo la copia
            if (encrypted ? di.Length < j.S : di.Length != j.S) return false;
            rec.Size = j.S;
            rec.LastWriteUtc = new DateTime(j.M, DateTimeKind.Utc);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private long CopyWithRetry(FileRecord rec, string source, string dest, string folder, byte[]? key,
        BackupOptions options, ProgressTracker tracker, CancellationToken ct)
    {
        var tmp = dest + ".tdpart";
        for (int attempt = 0; ; attempt++)
        {
            long counted = 0;
            // Non ricreare mai la cartella del backup: se è sparita il disco è stato scollegato o la condivisione persa.
            if (!DestinationExists(folder))
                throw new DestinationUnavailableException("Il disco o la condivisione di destinazione non è più disponibile (scollegato?).");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total;
                using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
                using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    if (key is not null)
                    {
                        total = BackupCrypto.Encrypt(src, dst, key, hash, n => { counted += n; tracker.AddBytes(n); }, ct);
                    }
                    else
                    {
                        var buf = new byte[1 << 20];
                        total = 0; int r;
                        while ((r = src.Read(buf)) > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            hash.AppendData(buf, 0, r);
                            dst.Write(buf, 0, r);
                            total += r; counted += r;
                            tracker.AddBytes(r);
                        }
                    }
                    dst.Flush(true);
                }
                var info = new FileInfo(source);
                rec.Size = total;
                rec.LastWriteUtc = info.LastWriteTimeUtc;
                rec.Sha256 = Hashing.ToHex(hash.GetHashAndReset());
                File.Move(tmp, dest, overwrite: true);
                if (key is null) FileTimes.Apply(dest, rec, attributes: false);
                return total;
            }
            catch (OperationCanceledException) { TryDelete(tmp); throw; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                tracker.AddBytes(-counted);
                TryDelete(tmp);
                if (!DestinationExists(folder))
                    throw new DestinationUnavailableException("Il disco o la condivisione di destinazione non è più disponibile (scollegato?).", e);
                if (e is IOException io && IoErrors.IsDiskFull(io))
                    throw new MigrationException("Spazio esaurito sulla destinazione durante la copia.", e);
                bool retryable = e is IOException and not FileNotFoundException and not DirectoryNotFoundException;
                if (!retryable || attempt >= options.RetryCount) throw;
                log.Warn($"Tentativo {attempt + 1} non riuscito per {source}: {IoErrors.Describe(e)} Nuovo tentativo...");
                Thread.Sleep(options.RetryDelayMs * (attempt + 1));
            }
        }
    }

    private static Dictionary<int, JournalEntry> ReadJournal(string path)
    {
        var map = new Dictionary<int, JournalEntry>();
        if (!File.Exists(path)) return map;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var e = JsonSerializer.Deserialize<JournalEntry>(line, Json.Compact);
                if (e is not null && e.H.Length == 64) map[e.I] = e;
            }
            catch (JsonException) { /* riga incompleta per interruzione improvvisa: ignorata */ }
        }
        return map;
    }

    internal static void WriteJsonAtomic<T>(string path, T value, byte[]? key)
    {
        var bytes = Json.Serialize(value);
        if (key is not null) bytes = BackupCrypto.EncryptBytes(bytes, key);
        var tmp = path + ".tdpart";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes);
            fs.Flush(true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryWriteHeader(string folder, BackupHeader header)
    {
        try { WriteJsonAtomic(Path.Combine(folder, BackupHeader.FileName), header, null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Verifica d'integrità: ricalcola lo SHA-256 di ogni file del backup e lo confronta col manifest.</summary>
public static class BackupVerifier
{
    public static VerifyResult Verify(BackupSession session, MigrationLog log, IProgress<ProgressInfo>? progress = null, CancellationToken ct = default) =>
        Verify(session.Folder, session.Manifest, session.Key, log, progress, ct);

    public static VerifyResult Verify(string folder, BackupManifest manifest, byte[]? key, MigrationLog log,
        IProgress<ProgressInfo>? progress = null, CancellationToken ct = default)
    {
        var files = manifest.Files.Where(f => !f.Failed).ToList();
        var tracker = new ProgressTracker(OperationPhase.Verify, files.Count, files.Sum(f => f.Size), progress);
        var result = new VerifyResult();
        var problems = new ConcurrentBag<SkippedEntry>();
        int ok = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, rec =>
        {
            var path = PathSafety.CombineUnder(folder, rec.StoredName);
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
                long len;
                if (key is not null) len = BackupCrypto.Decrypt(src, null, key, hash, n => tracker.AddBytes(n), ct);
                else
                {
                    var buf = new byte[1 << 20]; int r; len = 0;
                    while ((r = src.Read(buf)) > 0) { hash.AppendData(buf, 0, r); len += r; tracker.AddBytes(r); }
                }
                var hex = Hashing.ToHex(hash.GetHashAndReset());
                if (len != rec.Size || !string.Equals(hex, rec.Sha256, StringComparison.OrdinalIgnoreCase))
                    problems.Add(new SkippedEntry { Path = rec.ItemId + "/" + rec.RelativePath, Reason = SkipReason.Error, Detail = "Contenuto diverso dall'originale (SHA-256 non corrispondente).", ItemId = rec.ItemId });
                else Interlocked.Increment(ref ok);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
            {
                problems.Add(new SkippedEntry { Path = rec.ItemId + "/" + rec.RelativePath, Reason = e is FileNotFoundException or DirectoryNotFoundException ? SkipReason.NotFound : SkipReason.Error, Detail = IoErrors.Describe(e), ItemId = rec.ItemId });
            }
            tracker.FileDone(rec.RelativePath);
        });
        result.Checked = files.Count;
        result.Ok = ok;
        result.Problems = problems.OrderBy(p => p.Path, StringComparer.Ordinal).ToList();
        tracker.Report(true);
        if (result.Success) log.Info($"Verifica d'integrità superata: {ok} file controllati con SHA-256.");
        else foreach (var p in result.Problems) log.Error($"Verifica non superata: {p.Path} — {p.Detail}");
        return result;
    }
}
