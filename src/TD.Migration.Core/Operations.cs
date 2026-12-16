using System.Diagnostics;
using System.Text;
using System.Text.Json.Serialization;

namespace TD.Migration.Core;

[JsonConverter(typeof(JsonStringEnumConverter<ConflictPolicy>))]
public enum ConflictPolicy
{
    /// <summary>Mantiene entrambi: il file migrato riceve il suffisso " (migrato)". Predefinito.</summary>
    KeepBoth,
    /// <summary>Non tocca il file esistente.</summary>
    Skip,
    /// <summary>Sostituisce solo se il file del backup è più recente; il vecchio viene rinominato, mai eliminato.</summary>
    ReplaceIfNewer,
    /// <summary>Sostituisce sempre; il vecchio viene rinominato " (precedente)", mai eliminato.</summary>
    ReplaceKeepOld
}

public enum OperationPhase { Analysis, SpaceCheck, Copy, Verify, Restore, Finalize, Done }

public sealed record ProgressInfo(
    OperationPhase Phase,
    string? CurrentFile,
    long FilesDone,
    long FilesTotal,
    long BytesDone,
    long BytesTotal,
    double BytesPerSecond,
    TimeSpan? Remaining)
{
    public double Percent => BytesTotal > 0 ? Math.Min(100, BytesDone * 100.0 / BytesTotal)
        : FilesTotal > 0 ? FilesDone * 100.0 / FilesTotal : 0;
}

/// <summary>Calcola velocità e tempo residuo con media mobile.</summary>
public sealed class ProgressTracker(OperationPhase phase, long filesTotal, long bytesTotal, IProgress<ProgressInfo>? sink)
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private long _files, _bytes, _lastReportTicks;
    private string? _current;

    public long FilesDone => Interlocked.Read(ref _files);
    public long BytesDone => Interlocked.Read(ref _bytes);

    public void AddBytes(long n) { Interlocked.Add(ref _bytes, n); Report(false); }
    public void FileDone(string? name) { _current = name; Interlocked.Increment(ref _files); Report(false); }
    public void SetCurrent(string name) { _current = name; Report(false); }

    public void Report(bool force)
    {
        if (sink is null) return;
        var now = _sw.ElapsedTicks;
        var last = Interlocked.Read(ref _lastReportTicks);
        if (!force && now - last < Stopwatch.Frequency / 5) return; // max 5 aggiornamenti al secondo
        Interlocked.Exchange(ref _lastReportTicks, now);
        var secs = _sw.Elapsed.TotalSeconds;
        var bytes = BytesDone;
        var speed = secs > 0.5 ? bytes / secs : 0;
        TimeSpan? eta = speed > 0 && bytesTotal > bytes ? TimeSpan.FromSeconds((bytesTotal - bytes) / speed) : null;
        sink.Report(new ProgressInfo(phase, _current, FilesDone, filesTotal, bytes, bytesTotal, speed, eta));
    }
}

[JsonConverter(typeof(JsonStringEnumConverter<LogLevel>))]
public enum LogLevel { Info, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message);

/// <summary>Registro operazioni thread-safe su file e in memoria. Non registrare mai password o chiavi.</summary>
public sealed class MigrationLog : IDisposable
{
    private readonly object _lock = new();
    private readonly StreamWriter? _writer;
    private readonly List<LogEntry> _entries = new();
    public event Action<LogEntry>? EntryAdded;

    public MigrationLog(string? filePath = null)
    {
        if (filePath is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        _writer = new StreamWriter(new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false))
        { AutoFlush = true };
    }

    public IReadOnlyList<LogEntry> Entries { get { lock (_lock) return _entries.ToList(); } }
    public int Count(LogLevel level) { lock (_lock) return _entries.Count(e => e.Level == level); }

    public void Info(string m) => Add(LogLevel.Info, m);
    public void Warn(string m) => Add(LogLevel.Warning, m);
    public void Error(string m) => Add(LogLevel.Error, m);

    private void Add(LogLevel level, string message)
    {
        var e = new LogEntry(DateTime.Now, level, message);
        lock (_lock)
        {
            _entries.Add(e);
            try { _writer?.WriteLine($"{e.Time:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}"); }
            catch (IOException) { /* il registro non deve interrompere la migrazione */ }
        }
        EntryAdded?.Invoke(e);
    }

    public void Dispose() { lock (_lock) _writer?.Dispose(); }
}

public sealed class BackupOptions
{
    /// <summary>Cartella in cui creare il backup (disco esterno o percorso UNC).</summary>
    public string DestinationRoot { get; set; } = "";
    public string? Label { get; set; }
    /// <summary>Se valorizzata il backup viene cifrato (AES-256-GCM). Non viene mai salvata.</summary>
    public string? Password { get; set; }
    public int Parallelism { get; set; } = 4;
    public int RetryCount { get; set; } = 3;
    public int RetryDelayMs { get; set; } = 1000;
    public bool Simulate { get; set; }
    public bool VerifyAfterCopy { get; set; } = true;
    /// <summary>Margine di sicurezza sullo spazio richiesto.</summary>
    public double SpaceMargin { get; set; } = 0.05;
}

public sealed class TargetUser
{
    public string UserName { get; set; } = "";
    public string ProfilePath { get; set; } = "";
    /// <summary>Percorsi reali delle cartelle note dell'utente di destinazione (es. Documenti reindirizzati su OneDrive).</summary>
    public Dictionary<string, string> KnownFolders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class RestoreOptions
{
    public string? Password { get; set; }
    /// <summary>Associazione utente sorgente → utente di destinazione.</summary>
    public Dictionary<string, TargetUser> UserMap { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string PublicRoot { get; set; } = OperatingSystem.IsWindows()
        ? Environment.GetEnvironmentVariable("PUBLIC") ?? @"C:\Users\Public" : "/tmp/Public";
    /// <summary>Dove ripristinare i dati di dischi secondari se l'unità originale non esiste.</summary>
    public string? FallbackRoot { get; set; }
    public bool RestoreSecondaryToSameDrive { get; set; } = true;
    public ConflictPolicy ConflictPolicy { get; set; } = ConflictPolicy.KeepBoth;
    /// <summary>Elementi da ripristinare (null = tutti quelli presenti nel backup).</summary>
    public HashSet<string>? ItemIds { get; set; }
    public bool Simulate { get; set; }
    public int Parallelism { get; set; } = 4;
    public int RetryCount { get; set; } = 3;
    public int RetryDelayMs { get; set; } = 1000;
}
