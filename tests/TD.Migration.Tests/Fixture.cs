using System.Security.Cryptography;
using TD.Migration.Core;
using TD.Migration.Discovery;
using TD.Migration.Engine;
using TD.Migration.Security;

namespace TD.Migration.Tests;

/// <summary>Dati sintetici: un finto disco Windows con profili utente. Nessun dato personale reale.</summary>
public static class Fixture
{
    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public static void WriteRandom(string path, int size, int seed)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var rnd = new Random(seed);
        var buf = new byte[size];
        rnd.NextBytes(buf);
        File.WriteAllBytes(path, buf);
    }

    /// <summary>Crea un disco offline sintetico con l'utente "Mario Rossi" e restituisce la radice.</summary>
    public static string CreateDisk(TempDir t, int smallFiles = 50, int bigFileBytes = 0)
    {
        var root = t.Sub("disk");
        Write(Path.Combine(root, "Windows", "System32", "config", "SOFTWARE"), "hive");
        var u = Path.Combine(root, "Users", "Mario Rossi");
        Write(Path.Combine(u, "NTUSER.DAT"), "hive");
        Write(Path.Combine(u, "Desktop", "Promemoria.txt"), "Chiamare il commercialista");
        Write(Path.Combine(u, "Desktop", "desktop.ini"), "[.ShellClassInfo]");
        Write(Path.Combine(u, "Documents", "Contabilità 2026", "Fattura n°12 – €.txt"), "Importo: 120 €");
        Write(Path.Combine(u, "Documents", "日本語のファイル.txt"), "unicode");
        Write(Path.Combine(u, "Documents", "Ελληνικά", "αρχείο.txt"), "greco");
        Write(Path.Combine(u, "Documents", "~$bozza.docx"), "lock temporaneo");
        Write(Path.Combine(u, "Pictures", "Vacanze", "foto.jpg"), "jpeg");
        Write(Path.Combine(u, "Downloads", ".nascosto"), "file nascosto");
        // Percorso lungo (> 260 caratteri)
        var deep = Path.Combine(u, "Documents", "Progetti");
        for (int i = 0; i < 8; i++) deep = Path.Combine(deep, $"Sottocartella con nome molto lungo numero {i:00}");
        Write(Path.Combine(deep, "documento in percorso lungo.txt"), "percorso lungo");
        for (int i = 0; i < smallFiles; i++)
            Write(Path.Combine(u, "Documents", "Archivio", $"cartella{i % 20:00}", $"file_{i:0000}.txt"), $"contenuto {i}");
        if (bigFileBytes > 0) WriteRandom(Path.Combine(u, "Videos", "video grande.mp4"), bigFileBytes, 42);
        // Programmi: Thunderbird con file da escludere, Chrome con cache
        var tb = Path.Combine(u, "AppData", "Roaming", "Thunderbird", "Profiles", "x1.default");
        Write(Path.Combine(tb, "prefs.js"), "user_pref(\"mail.x\", 1);");
        Write(Path.Combine(tb, "Mail", "Local Folders", "Inbox"), "From: test");
        Write(Path.Combine(tb, "logins.json"), "{\"segreto\":1}");
        Write(Path.Combine(tb, "key4.db"), "chiave");
        Write(Path.Combine(u, "AppData", "Roaming", "Thunderbird", "profiles.ini"), "[Profile0]");
        var chrome = Path.Combine(u, "AppData", "Local", "Google", "Chrome", "User Data");
        Write(Path.Combine(chrome, "Default", "Bookmarks"), "{\"roots\":{}}");
        Write(Path.Combine(chrome, "Default", "Login Data"), "password cifrate DPAPI");
        Write(Path.Combine(chrome, "Default", "Cache", "data_0"), "cache");
        Write(Path.Combine(u, "AppData", "Local", "Microsoft", "Outlook", "posta.pst"), "pst");
        Write(Path.Combine(u, "AppData", "Local", "Microsoft", "Outlook", "cache.ost"), "ost");
        Write(Path.Combine(u, "AppData", "Roaming", "Microsoft", "Signatures", "Firma.htm"), "<p>Mario</p>");
        // Profili di sistema da ignorare
        Write(Path.Combine(root, "Users", "Default", "NTUSER.DAT"), "x");
        Write(Path.Combine(root, "Users", "Public", "Documents", "Condiviso.txt"), "pubblico");
        Write(Path.Combine(root, "Dati", "Gestionale", "archivio.dat"), "dati gestionale");
        Write(Path.Combine(root, "Program Files", "App", "app.exe"), "exe");
        return root;
    }

    public static SourceDiscovery Discover(string root, bool includeRootFolders = true)
    {
        var d = DiscoveryService.DiscoverOffline(root, includeRootFolders);
        foreach (var i in d.AllItems.Where(i => i.Category == DataCategory.SecondaryDrive)) i.Selected = true;
        return d;
    }

    public static ScanResult Scan(SourceDiscovery d) =>
        new Scanner { GlobalExcludes = CategoryCatalog.GlobalExcludes }.Scan(d.AllItems, d.Computer, d.Users);

    public static RestoreOptions RestoreTo(TempDir t, string sourceUser = "Mario Rossi", string targetUser = "mrossi")
    {
        var profile = t.Sub("target", "Users", targetUser);
        Directory.CreateDirectory(profile);
        return new RestoreOptions
        {
            UserMap = { [sourceUser] = new TargetUser { UserName = targetUser, ProfilePath = profile, KnownFolders = KnownFolderResolver.Resolve(profile, null, false) } },
            PublicRoot = t.Sub("target", "Users", "Public"),
            FallbackRoot = t.Sub("target", "AltriDischi"),
            RetryDelayMs = 10,
        };
    }

    public static async Task<(BackupResult Result, ScanResult Scan)> Backup(TempDir t, string? diskRoot = null, string? password = null,
        Action<BackupWriter>? configure = null, CancellationToken ct = default)
    {
        var scan = Scan(Discover(diskRoot ?? t.Sub("disk")));
        var dest = t.Sub("dest");
        Directory.CreateDirectory(dest);
        var writer = new BackupWriter(new MigrationLog());
        configure?.Invoke(writer);
        var res = await writer.CreateAsync(scan, new BackupOptions { DestinationRoot = dest, Password = password, Label = "Test", RetryDelayMs = 10 }, ct: ct);
        return (res, scan);
    }

    public static string Sha(string path) => Hashing.Sha256File(path);

    public static string BackupFolder(TempDir t) => Directory.GetDirectories(t.Sub("dest")).Single();
}
