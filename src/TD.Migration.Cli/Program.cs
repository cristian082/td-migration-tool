using System.Text;
using TD.Migration.Core;
using TD.Migration.Discovery;
using TD.Migration.Engine;
using TD.Migration.Reporting;
using TD.Migration.Services;

namespace TD.Migration.Cli;

/// <summary>
/// td-migrate: riga di comando di TD Migration Tool per tecnici e automazioni.
/// Le password non si passano mai come argomento (resterebbero visibili nell'elenco processi):
/// vengono chieste a video oppure lette dalla variabile d'ambiente TD_BACKUP_PASSWORD.
/// </summary>
public static class Program
{
    private const string PasswordEnv = "TD_BACKUP_PASSWORD";

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { Help(); return 0; }
        var a = new Args(args.Skip(1));
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); Console.Error.WriteLine("\nAnnullamento in corso..."); };
        try
        {
            return args[0].ToLowerInvariant() switch
            {
                "analyze" or "analizza" => Analyze(a),
                "backup" => await Backup(a, cts.Token),
                "resume" or "riprendi" => await Resume(a, cts.Token),
                "verify" or "verifica" => Verify(a, cts.Token),
                "restore" or "ripristina" => await Restore(a, cts.Token),
                "info" => Info(a),
                "version" or "--version" => Version(),
                _ => Unknown(args[0]),
            };
        }
        catch (OperationCanceledException) { Console.Error.WriteLine("Operazione annullata. I dati originali non sono stati modificati."); return 3; }
        catch (WrongPasswordException e) { Console.Error.WriteLine("ERRORE: " + e.Message); return 4; }
        catch (MigrationException e) { Console.Error.WriteLine("ERRORE: " + e.Message); return 2; }
        catch (ArgumentException e) { Console.Error.WriteLine("Parametri non validi: " + e.Message); return 1; }
    }

    private static int Version() { Console.WriteLine($"{AppInfo.ProductName} {AppInfo.Version} – {AppInfo.Manufacturer}"); return 0; }
    private static int Unknown(string c) { Console.Error.WriteLine($"Comando sconosciuto: {c}"); Help(); return 1; }

    private static void Help()
    {
        Console.WriteLine($"""
{AppInfo.ProductName} {AppInfo.Version} – {AppInfo.Manufacturer} ({AppInfo.Website})

Uso: td-migrate <comando> [opzioni]

  analyze  [--offline X:\] [--report file.html]           Analizza utenti e dati (nessuna modifica)
  backup   --dest <cartella> [opzioni di selezione]         Crea il backup portatile (disco esterno, NAS, UNC)
           --label <nome cliente>   --encrypt   --simulate   --parallel N   --no-verify
           --offline X:\            Sorgente: vecchio disco collegato via USB (sola lettura)
           --users a,b              Solo questi utenti
           --only desktop,documents Solo queste categorie (vedi 'analyze')
           --add-folder <percorso>  Aggiunge una cartella personalizzata (ripetibile)
           --include-drives         Include le cartelle dei dischi secondari
  resume   --backup <cartella>                             Riprende un backup interrotto
  verify   --backup <cartella>                             Verifica SHA-256 di tutto il backup
  info     --backup <cartella>                             Mostra contenuto e stato del backup
  restore  --backup <cartella> [--map vecchio=nuovo] [--map-path vecchio=C:\Users\nuovo]
           [--conflict keepboth|skip|newer|replace] [--simulate] [--only id1,id2] [--fallback <cartella>]

Password dei backup cifrati: richiesta a video o variabile d'ambiente {PasswordEnv}.
Nessun file esistente viene mai eliminato; i conflitti vengono rinominati.
""");
    }

    private static SourceDiscovery LoadSource(MigrationService svc, Args a)
    {
        var src = svc.Discover(a.Get("offline"), a.Has("include-drives"));
        var users = a.GetList("users");
        var only = a.GetList("only");
        foreach (var item in src.AllItems)
        {
            if (item.Category == DataCategory.SecondaryDrive) item.Selected = a.Has("include-drives");
            if (users.Count > 0 && item.OwnerUser is not null && !users.Contains(item.OwnerUser, StringComparer.OrdinalIgnoreCase)) item.Selected = false;
            if (only.Count > 0)
                item.Selected = only.Any(o => item.Category.ToString().Equals(o, StringComparison.OrdinalIgnoreCase)
                                              || item.Id.EndsWith("-" + o, StringComparison.OrdinalIgnoreCase) || item.Id.Equals(o, StringComparison.OrdinalIgnoreCase))
                                && (users.Count == 0 || item.OwnerUser is null || users.Contains(item.OwnerUser, StringComparer.OrdinalIgnoreCase));
        }
        int n = 0;
        foreach (var folder in a.GetAll("add-folder"))
        {
            if (!Directory.Exists(folder)) throw new MigrationException($"Cartella non trovata: {folder}");
            var custom = CategoryCatalog.CustomFolderItem(Path.GetFullPath(folder), ++n);
            custom.PreferSameLocation = a.Get("offline") is null;
            src.MachineItems.Add(custom);
        }
        return src;
    }

    private static int Analyze(Args a)
    {
        var svc = new MigrationService();
        var src = svc.Discover(a.Get("offline"), true);
        foreach (var i in src.AllItems.Where(i => i.Category == DataCategory.SecondaryDrive)) i.Selected = true;
        Console.WriteLine($"Computer: {src.Computer.MachineName} — {src.Computer.OsDescription}");
        var scan = svc.Analyze(src, ConsoleProgress());
        Console.WriteLine();
        foreach (var u in src.Users)
        {
            Console.WriteLine($"\nUtente: {u.UserName}{(u.IsCurrentUser ? " (corrente)" : "")}  [{u.ProfilePath}]");
            PrintItems(u.Items);
        }
        Console.WriteLine("\nElementi del computer:");
        PrintItems(src.MachineItems);
        Console.WriteLine($"\nTotale: {scan.Files.Count:N0} file, {ByteFormat.Format(scan.TotalBytes)}; esclusi {scan.Skipped.Count:N0}.");
        foreach (var w in scan.Warnings) Console.WriteLine("AVVISO: " + w);
        var apps = svc.InventoryApps(src);
        if (apps.Count > 0) Console.WriteLine($"Programmi installati rilevati: {apps.Count}");
        var report = ReportBuilder.ForAnalysis(scan, apps);
        var path = a.Get("report") ?? Path.Combine(svc.History.Folder, "report", $"analisi_{DateTime.Now:yyyyMMdd_HHmmss}.html");
        ReportWriter.WriteHtml(report, path);
        ReportWriter.WriteJson(report, Path.ChangeExtension(path, ".json"));
        Console.WriteLine($"Report: {path}");
        return 0;
    }

    private static void PrintItems(IEnumerable<MigrationItem> items)
    {
        foreach (var i in items.Where(i => i.Exists))
            Console.WriteLine($"  [{(i.Selected ? "x" : " ")}] {i.Id,-26} {i.DisplayName,-44} {i.FileCount,9:N0} file {ByteFormat.Format(i.TotalBytes),12}");
    }

    private static async Task<int> Backup(Args a, CancellationToken ct)
    {
        var dest = a.Require("dest");
        var svc = new MigrationService();
        var src = LoadSource(svc, a);
        var options = new BackupOptions
        {
            DestinationRoot = dest, Label = a.Get("label"), Simulate = a.Has("simulate"),
            Parallelism = a.GetInt("parallel", 4), VerifyAfterCopy = !a.Has("no-verify"),
        };
        if (a.Has("encrypt")) options.Password = NewPassword();
        Console.WriteLine($"Analisi di {src.Computer.MachineName}...");
        var scan = svc.Analyze(src, ConsoleProgress(), ct);
        Console.WriteLine($"\n{scan.Files.Count:N0} file da copiare ({ByteFormat.Format(scan.TotalBytes)}), {scan.Skipped.Count:N0} esclusi.");
        using var log = new MigrationLog(svc.NewLogPath("backup"));
        var run = await svc.BackupAsync(src, scan, options, log, ConsoleProgress(), ct);
        Console.WriteLine();
        return Summarize(run.Report, run.ReportPath, run.Result.Status is BackupStatus.Completed ? 0 : 5);
    }

    private static async Task<int> Resume(Args a, CancellationToken ct)
    {
        var folder = a.Require("backup");
        var header = BackupReader.ReadHeader(folder);
        var options = new BackupOptions { Parallelism = a.GetInt("parallel", 4), VerifyAfterCopy = !a.Has("no-verify") };
        if (header.Encrypted) options.Password = AskPassword();
        var svc = new MigrationService();
        using var log = new MigrationLog(svc.NewLogPath("ripresa"));
        var run = await svc.ResumeBackupAsync(folder, options, log, ConsoleProgress(), ct);
        Console.WriteLine();
        return Summarize(run.Report, run.ReportPath, run.Result.Status is BackupStatus.Completed ? 0 : 5);
    }

    private static int Verify(Args a, CancellationToken ct)
    {
        var folder = a.Require("backup");
        using var session = Open(folder);
        using var log = new MigrationLog();
        var res = BackupVerifier.Verify(session, log, ConsoleProgress(), ct);
        Console.WriteLine();
        Console.WriteLine(res.Success ? $"Verifica superata: {res.Ok:N0} file integri." : $"Verifica NON superata: {res.Problems.Count:N0} problemi su {res.Checked:N0} file.");
        foreach (var p in res.Problems.Take(50)) Console.WriteLine($"  {p.Path}: {p.Detail}");
        return res.Success ? 0 : 5;
    }

    private static int Info(Args a)
    {
        var folder = a.Require("backup");
        var h = BackupReader.ReadHeader(folder);
        Console.WriteLine($"Backup {h.BackupId}  etichetta: {h.Label ?? "—"}  creato: {h.CreatedUtc.ToLocalTime():dd/MM/yyyy HH:mm}");
        Console.WriteLine($"Stato: {h.Status}  cifrato: {(h.Encrypted ? "sì" : "no")}  file: {h.FileCount:N0}  dimensione: {ByteFormat.Format(h.TotalBytes)}  formato: {h.FormatVersion}");
        using var s = Open(folder);
        Console.WriteLine($"Sorgente: {s.Manifest.Source.MachineName} — {s.Manifest.Source.OsDescription}");
        foreach (var g in s.Manifest.Items.GroupBy(i => i.OwnerUser ?? "(computer)"))
        {
            Console.WriteLine($"\n{g.Key}:");
            foreach (var i in g) Console.WriteLine($"  {i.Id,-26} {i.DisplayName,-44} {i.FileCount,9:N0} file {ByteFormat.Format(i.TotalBytes),12}");
        }
        if (s.IsPlanOnly) Console.WriteLine("\nBackup NON completato: usare 'td-migrate resume'.");
        return 0;
    }

    private static async Task<int> Restore(Args a, CancellationToken ct)
    {
        var folder = a.Require("backup");
        using var session = Open(folder);
        var options = new RestoreOptions
        {
            Simulate = a.Has("simulate"), Parallelism = a.GetInt("parallel", 4),
            ConflictPolicy = a.Get("conflict")?.ToLowerInvariant() switch
            {
                null or "keepboth" => ConflictPolicy.KeepBoth,
                "skip" => ConflictPolicy.Skip,
                "newer" => ConflictPolicy.ReplaceIfNewer,
                "replace" => ConflictPolicy.ReplaceKeepOld,
                var x => throw new ArgumentException($"politica di conflitto sconosciuta: {x}"),
            },
            FallbackRoot = a.Get("fallback"),
        };
        if (a.Get("public") is { } pub) options.PublicRoot = pub;
        var only = a.GetList("only");
        if (only.Count > 0) options.ItemIds = new HashSet<string>(only, StringComparer.OrdinalIgnoreCase);

        var (targets, current) = MigrationService.LocalTargetUsers();
        var sourceUsers = session.Manifest.Items.Select(i => i.OwnerUser).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        options.UserMap = MigrationService.SuggestUserMap(sourceUsers, targets, current);
        foreach (var m in a.GetAll("map"))
        {
            var (from, to) = SplitPair(m);
            options.UserMap[from] = targets.FirstOrDefault(t => t.UserName.Equals(to, StringComparison.OrdinalIgnoreCase))
                ?? throw new MigrationException($"Utente \"{to}\" non trovato su questo computer.");
        }
        foreach (var m in a.GetAll("map-path"))
        {
            var (from, path) = SplitPair(m);
            options.UserMap[from] = new TargetUser { UserName = Path.GetFileName(path.TrimEnd('\\', '/')), ProfilePath = Path.GetFullPath(path),
                KnownFolders = KnownFolderResolver.Resolve(Path.GetFullPath(path), null, false) };
        }
        Console.WriteLine("Associazione utenti:");
        foreach (var s in sourceUsers)
            Console.WriteLine($"  {s} → {(options.UserMap.TryGetValue(s, out var t) ? t.ProfilePath : "NON ASSOCIATO (non verrà ripristinato)")}");

        var svc = new MigrationService();
        using var log = new MigrationLog(svc.NewLogPath(options.Simulate ? "anteprima" : "ripristino"));
        var run = await svc.RestoreAsync(session, options, log, ConsoleProgress(), ct);
        Console.WriteLine();
        foreach (var act in run.Report.ManualActions) Console.WriteLine("DA FARE: " + act);
        return Summarize(run.Report, run.ReportPath, run.Report.Errors.Count == 0 ? 0 : 5);
    }

    private static int Summarize(ReportData r, string? path, int code)
    {
        Console.WriteLine(r.Outcome);
        if (r.Errors.Count > 0) Console.WriteLine($"Errori: {r.Errors.Count:N0} (dettaglio nel report).");
        if (r.Conflicts.Count > 0) Console.WriteLine($"Conflitti gestiti: {r.Conflicts.Count:N0}.");
        if (path is not null) Console.WriteLine($"Report: {path}");
        return code;
    }

    private static BackupSession Open(string folder)
    {
        var header = BackupReader.ReadHeader(folder);
        return BackupReader.Open(folder, header.Encrypted ? AskPassword() : null);
    }

    private static (string, string) SplitPair(string s)
    {
        var i = s.IndexOf('=');
        if (i <= 0 || i == s.Length - 1) throw new ArgumentException($"formato atteso vecchio=nuovo: {s}");
        return (s[..i], s[(i + 1)..]);
    }

    private static string AskPassword(string prompt = "Password del backup: ")
    {
        var env = Environment.GetEnvironmentVariable(PasswordEnv);
        if (!string.IsNullOrEmpty(env)) return env;
        if (Console.IsInputRedirected) throw new MigrationException($"Password richiesta: impostare la variabile {PasswordEnv}.");
        Console.Write(prompt);
        var sb = new StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
            if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        }
        Console.WriteLine();
        return sb.ToString();
    }

    private static string NewPassword()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PasswordEnv))) return AskPassword();
        var p1 = AskPassword("Nuova password del backup (min. 8 caratteri): ");
        if (p1.Length < 8) throw new MigrationException("La password deve avere almeno 8 caratteri.");
        var p2 = AskPassword("Ripeti la password: ");
        if (p1 != p2) throw new MigrationException("Le due password non coincidono.");
        return p1;
    }

    private static IProgress<ProgressInfo> ConsoleProgress()
    {
        var last = DateTime.MinValue;
        return new SyncProgress(p =>
        {
            if (Console.IsOutputRedirected) return;
            if ((DateTime.Now - last).TotalMilliseconds < 250 && p.FilesDone < p.FilesTotal) return;
            last = DateTime.Now;
            var phase = p.Phase switch
            {
                OperationPhase.Analysis => "Analisi", OperationPhase.Copy => "Copia", OperationPhase.Verify => "Verifica",
                OperationPhase.Restore => "Ripristino", _ => p.Phase.ToString(),
            };
            var speed = p.BytesPerSecond > 0 ? $"{ByteFormat.Format((long)p.BytesPerSecond)}/s" : "";
            var eta = p.Remaining is { } r ? $"residuo {r:hh\\:mm\\:ss}" : "";
            var line = p.FilesTotal > 0
                ? $"{phase}: {p.Percent,5:0.0}%  {p.FilesDone:N0}/{p.FilesTotal:N0} file  {ByteFormat.Format(p.BytesDone)}  {speed}  {eta}"
                : $"{phase}: {p.FilesDone:N0} file  {ByteFormat.Format(p.BytesDone)}";
            Console.Write("\r" + line.PadRight(Math.Min(Console.WindowWidth > 0 ? Console.WindowWidth - 1 : 100, 110)));
        });
    }

    /// <summary>IProgress sincrono (Progress&lt;T&gt; usa il thread pool e mescolerebbe l'output).</summary>
    private sealed class SyncProgress(Action<ProgressInfo> action) : IProgress<ProgressInfo>
    {
        private readonly object _lock = new();
        public void Report(ProgressInfo value) { lock (_lock) action(value); }
    }
}

internal sealed class Args
{
    private readonly List<(string Key, string? Value)> _list = new();

    public Args(IEnumerable<string> args)
    {
        var arr = args.ToArray();
        for (int i = 0; i < arr.Length; i++)
        {
            if (!arr[i].StartsWith("--")) throw new ArgumentException($"argomento inatteso: {arr[i]}");
            var key = arr[i][2..];
            string? value = i + 1 < arr.Length && !arr[i + 1].StartsWith("--") ? arr[++i] : null;
            _list.Add((key.ToLowerInvariant(), value));
        }
    }

    public bool Has(string k) => _list.Any(x => x.Key == k);
    public string? Get(string k) => _list.LastOrDefault(x => x.Key == k).Value;
    public IEnumerable<string> GetAll(string k) => _list.Where(x => x.Key == k && x.Value is not null).Select(x => x.Value!);
    public string Require(string k) => Get(k) ?? throw new ArgumentException($"manca --{k}");
    public int GetInt(string k, int def) => int.TryParse(Get(k), out var v) && v > 0 ? v : def;
    public List<string> GetList(string k) => (Get(k) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
