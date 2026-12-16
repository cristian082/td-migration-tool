using System.Net;
using System.Text;
using System.Text.Json;
using TD.Migration.Core;
using TD.Migration.Engine;

namespace TD.Migration.Reporting;

public sealed class ReportItemRow
{
    public string Name { get; set; } = "";
    public string? User { get; set; }
    public long Files { get; set; }
    public long Bytes { get; set; }
    public string? Destination { get; set; }
    public string? Note { get; set; }
}

public sealed class ReportProblem
{
    public string Path { get; set; } = "";
    public string Message { get; set; } = "";
}

/// <summary>Dati del report. Non contiene password, chiavi o token.</summary>
public sealed class ReportData
{
    public string Title { get; set; } = "";
    public string Operation { get; set; } = "";
    public string ToolVersion { get; set; } = AppInfo.Version;
    public string? Technician { get; set; } = AppInfo.Manufacturer;
    public string? SourceComputer { get; set; }
    public string? SourceOs { get; set; }
    public string? TargetComputer { get; set; }
    public string? BackupFolder { get; set; }
    public bool Encrypted { get; set; }
    public bool Simulated { get; set; }
    public DateTime Started { get; set; }
    public TimeSpan Duration { get; set; }
    public List<string> Users { get; set; } = new();
    public long FilesTotal { get; set; }
    public long BytesTotal { get; set; }
    public long FilesProcessed { get; set; }
    public long FilesVerified { get; set; }
    public long FilesExcluded { get; set; }
    public Dictionary<string, int> ExclusionsByReason { get; set; } = new();
    public List<ReportItemRow> Items { get; set; } = new();
    public List<ReportProblem> Errors { get; set; } = new();
    public List<ReportProblem> Conflicts { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> ManualActions { get; set; } = new();
    public List<InstalledApp> AppsToReinstall { get; set; } = new();
    public string Outcome { get; set; } = "";
    public string OutcomeLevel { get; set; } = "ok"; // ok | warn | error
}

public static class ReportBuilder
{
    private const int MaxListed = 2000;

    public static readonly Dictionary<SkipReason, string> ReasonNames = new()
    {
        [SkipReason.Excluded] = "Esclusi da regola",
        [SkipReason.ReparsePoint] = "Collegamenti/junction non seguiti",
        [SkipReason.CloudOnly] = "Solo cloud (non scaricati)",
        [SkipReason.AccessDenied] = "Accesso negato",
        [SkipReason.Locked] = "Bloccati",
        [SkipReason.NotFound] = "Non trovati",
        [SkipReason.PathTooLong] = "Percorso troppo lungo",
        [SkipReason.Error] = "Errori di lettura",
    };

    public static ReportData ForAnalysis(ScanResult scan, IEnumerable<InstalledApp>? apps)
    {
        var r = new ReportData
        {
            Title = "Analisi del computer", Operation = "Analisi", Started = DateTime.Now,
            SourceComputer = scan.Computer.MachineName, SourceOs = scan.Computer.OsDescription,
            Users = scan.Users.Select(u => u.UserName).ToList(),
            FilesTotal = scan.Files.Count, BytesTotal = scan.TotalBytes, FilesExcluded = scan.Skipped.Count,
            Warnings = scan.Warnings.ToList(),
        };
        FillItems(r, scan.Items, null);
        FillExclusions(r, scan.Skipped);
        r.AppsToReinstall = apps?.ToList() ?? new();
        r.Outcome = "Analisi completata. Nessun dato è stato modificato.";
        return r;
    }

    public static ReportData ForBackup(ScanResult scan, BackupResult res, BackupOptions opt)
    {
        var r = new ReportData
        {
            Title = res.Simulated ? "Simulazione del backup" : "Backup per la migrazione",
            Operation = "Backup", Started = res.StartedUtc.ToLocalTime(), Duration = res.Duration,
            SourceComputer = scan.Computer.MachineName, SourceOs = scan.Computer.OsDescription,
            BackupFolder = res.BackupFolder, Encrypted = !string.IsNullOrEmpty(opt.Password), Simulated = res.Simulated,
            Users = scan.Users.Select(u => u.UserName).ToList(),
            FilesTotal = res.FilesTotal, BytesTotal = res.BytesTotal,
            FilesProcessed = res.FilesCopied + res.FilesAlreadyPresent,
            FilesVerified = res.Verify?.Ok ?? 0, FilesExcluded = scan.Skipped.Count,
            Warnings = scan.Warnings.ToList(),
        };
        FillItems(r, scan.Items, null);
        FillExclusions(r, scan.Skipped);
        foreach (var f in (res.Manifest?.Files ?? scan.Files).Where(f => f.Failed).Take(MaxListed))
            r.Errors.Add(new ReportProblem { Path = f.ItemId + "/" + f.RelativePath, Message = f.FailureReason ?? "Errore" });
        foreach (var p in res.Verify?.Problems.Take(MaxListed) ?? [])
            r.Errors.Add(new ReportProblem { Path = p.Path, Message = p.Detail ?? "" });
        r.AppsToReinstall = res.Manifest?.Applications ?? new();
        if (res.Simulated)
        {
            r.Outcome = $"Simulazione: verrebbero copiati {res.FilesTotal} file ({ByteFormat.Format(res.BytesTotal)}). Spazio richiesto stimato {ByteFormat.Format(res.RequiredBytes)}.";
            r.OutcomeLevel = "ok";
        }
        else SetOutcome(r, res.Status == BackupStatus.Completed && (res.Verify?.Success ?? true), r.Errors.Count,
            "Backup completato e verificato.", "Backup completato con errori: controllare l'elenco.");
        r.ManualActions.Add("Conservare il disco di backup fino a quando il cliente non ha verificato i dati sul nuovo computer.");
        if (r.Encrypted) r.ManualActions.Add("Il backup è cifrato: senza la password non è recuperabile. Comunicarla al cliente in modo sicuro, separata dal disco.");
        return r;
    }

    public static ReportData ForRestore(BackupSession session, RestoreResult res, string targetComputer)
    {
        var m = session.Manifest;
        var r = new ReportData
        {
            Title = res.Simulated ? "Anteprima del ripristino" : "Report di migrazione",
            Operation = "Ripristino", Started = res.StartedUtc.ToLocalTime(), Duration = res.Duration,
            SourceComputer = m.Source.MachineName, SourceOs = m.Source.OsDescription, TargetComputer = targetComputer,
            BackupFolder = session.Folder, Encrypted = session.Header.Encrypted, Simulated = res.Simulated,
            Users = m.Users.Select(u => u.UserName).ToList(),
            FilesTotal = res.Files.Count, BytesTotal = SumBytes(m, res),
            FilesProcessed = res.Files.Count(f => f.Outcome != RestoreOutcome.Failed),
            FilesVerified = res.Simulated ? 0 : res.Verified, FilesExcluded = m.Skipped.Count,
            Warnings = m.Warnings.ToList(), ManualActions = res.ManualActions.Distinct().ToList(),
        };
        var dest = res.Plans.ToDictionary(p => p.Item.Id, p => p.TargetRoot ?? p.Problem);
        FillItems(r, res.Plans.Select(p => p.Item), dest);
        FillExclusions(r, m.Skipped);
        foreach (var f in res.Files.Where(f => f.Outcome == RestoreOutcome.Failed).Take(MaxListed))
            r.Errors.Add(new ReportProblem { Path = f.ItemId + "/" + f.RelativePath, Message = f.Detail ?? "" });
        foreach (var f in res.Files.Where(f => f.Outcome is RestoreOutcome.RestoredRenamed or RestoreOutcome.SkippedConflict or RestoreOutcome.ReplacedKeepingOld).Take(MaxListed))
            r.Conflicts.Add(new ReportProblem { Path = f.TargetPath ?? f.RelativePath, Message = f.Detail ?? "" });
        r.AppsToReinstall = m.Applications;
        if (m.Applications.Count > 0)
            r.ManualActions.Add($"Reinstallare i programmi necessari al cliente ({m.Applications.Count} rilevati sul vecchio PC, elenco in fondo al report).");
        if (res.Simulated)
        {
            r.Outcome = $"Anteprima: {res.Files.Count} file da ripristinare, nessuna modifica eseguita.";
            r.OutcomeLevel = r.Errors.Count > 0 ? "warn" : "ok";
        }
        else SetOutcome(r, r.Errors.Count == 0, r.Errors.Count,
            "Migrazione completata: tutti i file ripristinati sono stati verificati con SHA-256.",
            "Migrazione completata con errori: alcuni file non sono stati ripristinati.");
        return r;
    }

    private static long SumBytes(BackupManifest m, RestoreResult res)
    {
        var ids = res.Plans.Select(p => p.Item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return m.Files.Where(f => !f.Failed && ids.Contains(f.ItemId)).Sum(f => f.Size);
    }

    private static void SetOutcome(ReportData r, bool ok, int errors, string okText, string errText)
    {
        r.Outcome = ok && errors == 0 ? okText : errText;
        r.OutcomeLevel = ok && errors == 0 ? (r.Conflicts.Count > 0 ? "warn" : "ok") : "error";
        if (ok && errors == 0 && r.Conflicts.Count > 0) r.Outcome += $" {r.Conflicts.Count} conflitti gestiti senza perdita di dati.";
    }

    private static void FillItems(ReportData r, IEnumerable<MigrationItem> items, Dictionary<string, string?>? dest)
    {
        foreach (var i in items)
            r.Items.Add(new ReportItemRow
            {
                Name = i.DisplayName, User = i.OwnerUser, Files = i.FileCount, Bytes = i.TotalBytes,
                Destination = dest is not null && dest.TryGetValue(i.Id, out var d) ? d : null, Note = i.Note,
            });
    }

    private static void FillExclusions(ReportData r, List<SkippedEntry> skipped)
    {
        r.ExclusionsByReason = skipped.GroupBy(s => s.Reason)
            .ToDictionary(g => ReasonNames.GetValueOrDefault(g.Key, g.Key.ToString()), g => g.Count());
        foreach (var s in skipped.Where(s => s.Reason is SkipReason.AccessDenied or SkipReason.Error or SkipReason.Locked).Take(MaxListed))
            r.Warnings.Add($"Non letto: {s.Path} — {s.Detail}");
    }
}

public static class ReportWriter
{
    public static void WriteJson(ReportData data, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(data, Json.Options));
    }

    public static void WriteHtml(ReportData d, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, RenderHtml(d), new UTF8Encoding(false));
    }

    /// <summary>Scrive report.html e report.json nella cartella indicata. Restituisce il percorso dell'HTML.</summary>
    public static string WriteBoth(ReportData d, string folder, string baseName)
    {
        var html = Path.Combine(folder, baseName + ".html");
        WriteHtml(d, html);
        WriteJson(d, Path.Combine(folder, baseName + ".json"));
        return html;
    }

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    /// <summary>Logo ufficiale Tecnico Digitale incorporato come immagine (data URI), così il report resta un file unico.</summary>
    private static readonly Lazy<string> LogoDataUri = new(() =>
    {
        using var stream = typeof(ReportWriter).Assembly.GetManifestResourceStream("TD.Migration.Reporting.logo.svg");
        if (stream is null) return "";
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return "data:image/svg+xml;base64," + Convert.ToBase64String(ms.ToArray());
    });

    public static string RenderHtml(ReportData d)
    {
        var sb = new StringBuilder();
        var when = $"{d.Started:dd/MM/yyyy HH:mm} · durata {d.Duration:hh\\:mm\\:ss}" + (d.Simulated ? " · SIMULAZIONE: nessun dato modificato" : "");
        var color = d.OutcomeLevel switch { "error" => "#b42318", "warn" => "#b54708", _ => "#328800" };
        sb.Append($$"""
<!DOCTYPE html>
<html lang="it"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{{E(d.Title)}} – {{E(AppInfo.ProductName)}}</title>
<style>
:root{--ink:#1d2939;--muted:#667085;--line:#e4e7ec;--brand:#035ba6;--bg:#f8fafc}
*{box-sizing:border-box}body{font-family:"Segoe UI",system-ui,sans-serif;color:var(--ink);background:var(--bg);margin:0;padding:32px;line-height:1.45}
.page{max-width:1000px;margin:0 auto;background:#fff;border:1px solid var(--line);border-radius:12px;padding:32px 40px}
header{display:flex;justify-content:space-between;align-items:flex-start;border-bottom:3px solid var(--brand);padding-bottom:16px;margin-bottom:24px}
.brand{font-weight:700;color:var(--brand);font-size:20px}.brand small{display:block;color:var(--muted);font-weight:400;font-size:13px}
h1{font-size:24px;margin:0 0 4px}h2{font-size:17px;margin:28px 0 10px;border-bottom:1px solid var(--line);padding-bottom:6px}
.outcome{border-left:6px solid {{color}};background:#fff;padding:12px 16px;margin:16px 0;font-weight:600;color:{{color}};border-radius:4px;box-shadow:0 0 0 1px var(--line)}
.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:12px}
.card{border:1px solid var(--line);border-radius:8px;padding:10px 14px}.card b{display:block;font-size:20px}.card span{color:var(--muted);font-size:13px}
table{width:100%;border-collapse:collapse;font-size:13.5px}th,td{text-align:left;padding:6px 8px;border-bottom:1px solid var(--line);vertical-align:top}
th{background:#f2f4f7;font-weight:600}td.n{text-align:right;white-space:nowrap}.muted{color:var(--muted)}
ul{padding-left:20px}li{margin:3px 0}.path{font-family:Consolas,monospace;font-size:12.5px;word-break:break-all}
footer{margin-top:32px;color:var(--muted);font-size:12px;border-top:1px solid var(--line);padding-top:10px}
@media print{body{background:#fff;padding:0}.page{border:0;padding:0} }
</style></head><body><div class="page">
<header><div><h1>{{E(d.Title)}}</h1><div class="muted">{{when}}</div></div>
<div class="brand">{{(LogoDataUri.Value.Length > 0 ? $"<img src=\"{LogoDataUri.Value}\" alt=\"Tecnico Digitale\" style=\"height:56px;display:block;margin-bottom:4px\">" : E(AppInfo.Manufacturer))}}<small>{{E(AppInfo.ProductName)}} {{E(d.ToolVersion)}}<br>{{E(AppInfo.Website)}}</small></div></header>
<div class="outcome">{{E(d.Outcome)}}</div>
<div class="grid">
<div class="card"><span>Computer sorgente</span><b style="font-size:15px">{{E(d.SourceComputer)}}</b><span>{{E(d.SourceOs)}}</span></div>
""");
        if (d.TargetComputer is not null)
            sb.Append($"""<div class="card"><span>Computer di destinazione</span><b style="font-size:15px">{E(d.TargetComputer)}</b></div>""");
        sb.Append($"""
<div class="card"><span>File</span><b>{d.FilesTotal:N0}</b><span>{E(ByteFormat.Format(d.BytesTotal))}</span></div>
<div class="card"><span>Elaborati / verificati</span><b>{d.FilesProcessed:N0} / {d.FilesVerified:N0}</b><span>verifica SHA-256</span></div>
<div class="card"><span>Esclusi</span><b>{d.FilesExcluded:N0}</b><span>vedi dettaglio</span></div>
<div class="card"><span>Errori / conflitti</span><b>{d.Errors.Count:N0} / {d.Conflicts.Count:N0}</b><span>{(d.Encrypted ? "backup cifrato AES-256" : "backup non cifrato")}</span></div>
</div>
""");
        sb.Append($"<h2>Utenti</h2><p>{E(string.Join(", ", d.Users))}</p>");
        if (d.BackupFolder is not null) sb.Append($"<p class=\"muted\">Backup: <span class=\"path\">{E(d.BackupFolder)}</span></p>");

        sb.Append("<h2>Dati migrati</h2><table><tr><th>Elemento</th><th>Utente</th><th class=\"n\">File</th><th class=\"n\">Dimensione</th>");
        bool hasDest = d.Items.Any(i => i.Destination is not null);
        if (hasDest) sb.Append("<th>Destinazione</th>");
        sb.Append("</tr>");
        foreach (var i in d.Items)
        {
            sb.Append($"<tr><td>{E(i.Name)}{(i.Note is null ? "" : $"<br><span class=\"muted\">{E(i.Note)}</span>")}</td><td>{E(i.User ?? "—")}</td><td class=\"n\">{i.Files:N0}</td><td class=\"n\">{E(ByteFormat.Format(i.Bytes))}</td>");
            if (hasDest) sb.Append($"<td class=\"path\">{E(i.Destination)}</td>");
            sb.Append("</tr>");
        }
        sb.Append("</table>");

        if (d.ManualActions.Count > 0)
        {
            sb.Append("<h2>Operazioni ancora necessarie</h2><ul>");
            foreach (var a in d.ManualActions) sb.Append($"<li>{E(a)}</li>");
            sb.Append("</ul>");
        }
        if (d.ExclusionsByReason.Count > 0)
        {
            sb.Append("<h2>File esclusi</h2><table><tr><th>Motivo</th><th class=\"n\">Numero</th></tr>");
            foreach (var (k, v) in d.ExclusionsByReason) sb.Append($"<tr><td>{E(k)}</td><td class=\"n\">{v:N0}</td></tr>");
            sb.Append("</table><p class=\"muted\">Cache, file temporanei, componenti di sistema, password e cookie dei browser non vengono copiati per scelta.</p>");
        }
        AppendProblems(sb, "Errori", d.Errors);
        AppendProblems(sb, "Conflitti gestiti (nessun file è stato eliminato)", d.Conflicts);
        if (d.Warnings.Count > 0)
        {
            sb.Append("<h2>Avvisi</h2><ul>");
            foreach (var w in d.Warnings.Take(500)) sb.Append($"<li>{E(w)}</li>");
            sb.Append("</ul>");
        }
        if (d.AppsToReinstall.Count > 0)
        {
            sb.Append("<h2>Programmi rilevati sul vecchio computer</h2><table><tr><th>Programma</th><th>Versione</th><th>Produttore</th><th>Indicazione</th></tr>");
            foreach (var a in d.AppsToReinstall)
                sb.Append($"<tr><td>{E(a.Name)}</td><td>{E(a.Version)}</td><td>{E(a.Publisher)}</td><td>{E(a.Recommendation)}</td></tr>");
            sb.Append("</table><p class=\"muted\">I programmi non vengono copiati: vanno reinstallati con gli installer ufficiali e, se necessario, riattivati.</p>");
        }
        sb.Append($"""<footer>Report generato da {E(AppInfo.ProductName)} {E(d.ToolVersion)} – {E(AppInfo.Manufacturer)} · {E(AppInfo.Website)}. Il report non contiene password né credenziali.</footer></div></body></html>""");
        return sb.ToString();
    }

    private static void AppendProblems(StringBuilder sb, string title, List<ReportProblem> list)
    {
        if (list.Count == 0) return;
        sb.Append($"<h2>{E(title)} ({list.Count:N0})</h2><table><tr><th>File</th><th>Dettaglio</th></tr>");
        foreach (var p in list) sb.Append($"<tr><td class=\"path\">{E(p.Path)}</td><td>{E(p.Message)}</td></tr>");
        sb.Append("</table>");
    }
}

/// <summary>Cronologia delle migrazioni (file JSON Lines in %LOCALAPPDATA%\TecnicoDigitale\TDMigration).</summary>
public sealed class HistoryStore(string? folder = null)
{
    public string Folder { get; } = folder ?? DefaultFolder();

    private static string DefaultFolder()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        if (string.IsNullOrEmpty(local)) local = Path.GetTempPath();
        return Path.Combine(local, "TecnicoDigitale", "TDMigration");
    }

    public string FilePath => Path.Combine(Folder, "history.jsonl");

    public sealed class Entry
    {
        public DateTime Date { get; set; }
        public string Operation { get; set; } = "";
        public string? Source { get; set; }
        public string? Target { get; set; }
        public string Outcome { get; set; } = "";
        public string OutcomeLevel { get; set; } = "";
        public string? ReportPath { get; set; }
        public string? BackupFolder { get; set; }
        public long Files { get; set; }
        public long Bytes { get; set; }
    }

    public void Add(ReportData d, string? reportPath)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var e = new Entry
            {
                Date = DateTime.Now, Operation = d.Title, Source = d.SourceComputer, Target = d.TargetComputer,
                Outcome = d.Outcome, OutcomeLevel = d.OutcomeLevel, ReportPath = reportPath, BackupFolder = d.BackupFolder,
                Files = d.FilesTotal, Bytes = d.BytesTotal,
            };
            File.AppendAllText(FilePath, JsonSerializer.Serialize(e, Json.Compact) + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public List<Entry> Load()
    {
        var list = new List<Entry>();
        if (!File.Exists(FilePath)) return list;
        foreach (var line in File.ReadLines(FilePath))
        {
            try { if (JsonSerializer.Deserialize<Entry>(line, Json.Compact) is { } e) list.Add(e); }
            catch (JsonException) { }
        }
        return list.OrderByDescending(e => e.Date).ToList();
    }
}
