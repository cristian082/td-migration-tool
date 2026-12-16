using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using TD.Migration.Core;
using TD.Migration.Discovery;
using TD.Migration.Engine;
using TD.Migration.Reporting;
using TD.Migration.Security;
using TD.Migration.Services;

namespace TD.Migration.Tests;

public static class SecurityTests
{
    [Test("Path traversal e percorsi assoluti nel manifest vengono rifiutati")]
    public static void PathSafety_RejectsTraversal()
    {
        foreach (var bad in new[] { "../evil.txt", "a/../../b", "/etc/passwd", "C:\\Windows\\x", "a//b", "a/./b", "file.txt:stream", "CON", "dir/nul.txt", "a\0b" })
            Assert.Throws<InvalidDataException>(() => PathSafety.ValidateRelative(bad));
        Assert.Equal("Documenti/Lavoro/fattura è.pdf", PathSafety.ValidateRelative("Documenti\\Lavoro\\fattura è.pdf"));
        using var t = new TempDir();
        Assert.Throws<InvalidDataException>(() => PathSafety.CombineUnder(t.Path, "x/../../fuori.txt"));
        Assert.True(PathSafety.CombineUnder(t.Path, "a/b.txt").StartsWith(t.Path));
    }

    [Test("Cifratura AES-256-GCM: andata e ritorno con dimensioni ai bordi dei blocchi")]
    public static void Crypto_RoundTrip()
    {
        var key = BackupCrypto.DeriveMasterKey("Password di prova!", BackupCrypto.NewSalt(), 100_000);
        foreach (var size in new[] { 0, 1, 1000, BackupCrypto.ChunkSize - 1, BackupCrypto.ChunkSize, BackupCrypto.ChunkSize + 1, 3 * BackupCrypto.ChunkSize + 777 })
        {
            var data = RandomNumberGenerator.GetBytes(size);
            var enc = BackupCrypto.EncryptBytes(data, key);
            Assert.True(size < 32 || enc.AsSpan().IndexOf(data.AsSpan(0, 32)) < 0, "dati in chiaro nel cifrato");
            var dec = BackupCrypto.DecryptBytes(enc, key);
            Assert.True(data.AsSpan().SequenceEqual(dec), $"round-trip fallito con {size} byte");
        }
    }

    [Test("Cifratura: chiave errata, dati alterati, troncamento e blocchi rimossi vengono rilevati")]
    public static void Crypto_DetectsTampering()
    {
        var key = BackupCrypto.DeriveMasterKey("giusta-123", BackupCrypto.NewSalt(), 100_000);
        var wrong = BackupCrypto.DeriveMasterKey("sbagliata-123", BackupCrypto.NewSalt(), 100_000);
        var data = RandomNumberGenerator.GetBytes(2 * BackupCrypto.ChunkSize + 10);
        var enc = BackupCrypto.EncryptBytes(data, key);
        Assert.Throws<AuthenticationTagMismatchException>(() => BackupCrypto.DecryptBytes(enc, wrong));
        var tampered = (byte[])enc.Clone(); tampered[200] ^= 0x01;
        Assert.Throws<AuthenticationTagMismatchException>(() => BackupCrypto.DecryptBytes(tampered, key));
        var truncated = enc.AsSpan(0, enc.Length - 30).ToArray();
        Assert.Throws<CryptographicException>(() => BackupCrypto.DecryptBytes(truncated, key));
        // Rimozione dell'ultimo blocco: i primi due blocchi da 1 MiB senza blocco finale
        int firstTwo = 41 + 2 * (5 + BackupCrypto.ChunkSize + 16);
        Assert.Throws<CryptographicException>(() => BackupCrypto.DecryptBytes(enc.AsSpan(0, firstTwo).ToArray(), key));
        var extra = enc.Concat(new byte[] { 1, 2, 3 }).ToArray();
        Assert.Throws<CryptographicException>(() => BackupCrypto.DecryptBytes(extra, key));
    }

    [Test("Report HTML: nomi di file ostili vengono codificati e la password non compare in report e registro")]
    public static async Task Report_NoInjection_NoSecrets()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 2);
        const string pwd = "SegretoXYZ-98765";
        var src = Fixture.Discover(disk);
        var scan = Fixture.Scan(src);
        scan.Items[0].Note = "<script>alert(1)</script>";
        var logPath = t.Sub("log.txt");
        using (var log = new MigrationLog(logPath))
        {
            var res = await new BackupWriter(log).CreateAsync(scan, new BackupOptions { DestinationRoot = Directory.CreateDirectory(t.Sub("dest")).FullName, Password = pwd });
            var report = ReportBuilder.ForBackup(scan, res, new BackupOptions { Password = pwd });
            var html = ReportWriter.RenderHtml(report);
            Assert.True(!html.Contains("<script>"), "tag script non codificato");
            Assert.True(!html.Contains(pwd), "password nel report HTML");
            ReportWriter.WriteJson(report, t.Sub("r.json"));
            Assert.True(!File.ReadAllText(t.Sub("r.json")).Contains(pwd), "password nel report JSON");
        }
        Assert.True(!File.ReadAllText(logPath).Contains(pwd), "password nel registro");
        foreach (var f in Directory.EnumerateFiles(Fixture.BackupFolder(t), "*", SearchOption.AllDirectories))
            Assert.True(!File.ReadAllText(f, Encoding.Latin1).Contains(pwd), $"password nel file {f}");
    }
}

public static class DiscoveryTests
{
    [Test("Disco offline: trova installazione e profili, ignora Default/Public e cartelle di sistema")]
    public static void Offline_FindsProfiles()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 1);
        Assert.Equal(1, DiscoveryService.FindWindowsInstallations([disk, t.Path]).Count);
        var d = Fixture.Discover(disk);
        Assert.Equal(1, d.Users.Count);
        Assert.Equal("Mario Rossi", d.Users[0].UserName);
        Assert.True(d.MachineItems.Any(i => i.Category == DataCategory.PublicFolders));
        var drives = d.MachineItems.Where(i => i.Category == DataCategory.SecondaryDrive).Select(i => Path.GetFileName(i.SourcePath)).ToList();
        Assert.True(drives.Contains("Dati") && !drives.Contains("Program Files") && !drives.Contains("Windows") && !drives.Contains("Users"), string.Join(",", drives));
        Assert.True(d.MachineItems.Where(i => i.Category == DataCategory.SecondaryDrive).All(i => !i.PreferSameLocation), "i dati del disco offline non devono tornare sul vecchio disco");
    }

    [Test("Disco offline: riconosce Desktop e Documenti reindirizzati su OneDrive")]
    public static void Offline_OneDriveRedirect()
    {
        using var t = new TempDir();
        var u = t.Sub("Users", "Anna");
        Fixture.Write(Path.Combine(u, "NTUSER.DAT"), "x");
        Directory.CreateDirectory(Path.Combine(u, "Documents"));
        Fixture.Write(Path.Combine(u, "OneDrive - Studio Bianchi", "Documenti", "contratto.txt"), "c");
        var known = DiscoveryService.GuessOfflineKnownFolders(u);
        Assert.True(known["Documents"].EndsWith(Path.Combine("OneDrive - Studio Bianchi", "Documenti")), known["Documents"]);
        Assert.Equal(Path.Combine(u, "Desktop"), known["Desktop"]);
    }

    [Test("Analisi: esclude cache, temporanei, password Mozilla/Chrome, OST e non segue i collegamenti simbolici")]
    public static void Scanner_Exclusions()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 3);
        var docs = Path.Combine(disk, "Users", "Mario Rossi", "Documents");
        File.CreateSymbolicLink(Path.Combine(docs, "collegamento-esterno"), t.Path);
        File.CreateSymbolicLink(Path.Combine(docs, "file-link.txt"), Path.Combine(docs, "日本語のファイル.txt"));
        var scan = Fixture.Scan(Fixture.Discover(disk));
        var names = scan.Files.Select(f => f.RelativePath).ToList();
        foreach (var excluded in new[] { "logins.json", "key4.db", "Login Data", "data_0", "cache.ost", "desktop.ini", "~$bozza.docx", "app.exe" })
            Assert.True(!names.Any(n => n.EndsWith(excluded)), $"{excluded} non doveva essere incluso");
        foreach (var included in new[] { "prefs.js", "Bookmarks", "posta.pst", "Firma.htm", "Promemoria.txt", "archivio.dat", "Condiviso.txt", ".nascosto" })
            Assert.True(names.Any(n => n.EndsWith(included)), $"{included} doveva essere incluso");
        Assert.Equal(2, scan.Skipped.Count(s => s.Reason == SkipReason.ReparsePoint));
        Assert.True(!names.Any(n => n.Contains("collegamento-esterno")));
    }

    [Test("Analisi: una cartella personalizzata dentro Documenti non viene copiata due volte")]
    public static void Scanner_NoDuplicatesForNestedItems()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 10);
        var d = Fixture.Discover(disk);
        var nested = Path.Combine(disk, "Users", "Mario Rossi", "Documents", "Archivio");
        d.MachineItems.Add(CategoryCatalog.CustomFolderItem(nested, 1));
        var scan = Fixture.Scan(d);
        Assert.Equal(10, scan.Files.Count(f => f.ItemId == "custom-001"));
        Assert.True(!scan.Files.Any(f => f.ItemId == "u01-documents" && f.RelativePath.StartsWith("Archivio/")), "file duplicati in Documenti");
    }
}

public static class EngineTests
{
    [Test("Backup + verifica + ripristino: migliaia di file, Unicode, percorsi lunghi, file grande, date preservate")]
    public static async Task FullRoundTrip_Plain()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 3000, bigFileBytes: 12 * 1024 * 1024);
        var (res, scan) = await Fixture.Backup(t);
        Assert.Equal(BackupStatus.Completed, res.Status);
        Assert.True(res.Verify!.Success && res.Verify.Ok == scan.Files.Count, "verifica post-backup");
        Assert.True(scan.Files.Count > 3000);
        Assert.True(scan.Files.Any(f => f.RelativePath.Length > 260), "manca il caso percorso lungo");

        using var session = BackupReader.Open(res.BackupFolder!, null);
        var opt = Fixture.RestoreTo(t);
        var rr = await new Restorer(new MigrationLog()).RunAsync(session, opt);
        Assert.Equal(0, rr.Count(RestoreOutcome.Failed));
        Assert.Equal(scan.Files.Count, rr.Count(RestoreOutcome.Restored));

        var profile = opt.UserMap["Mario Rossi"].ProfilePath;
        var srcUser = Path.Combine(disk, "Users", "Mario Rossi");
        foreach (var rel in new[] { "Desktop/Promemoria.txt", "Documents/Contabilità 2026/Fattura n°12 – €.txt", "Documents/日本語のファイル.txt", "Videos/video grande.mp4", "Downloads/.nascosto" })
        {
            var a = Path.Combine(srcUser, rel); var b = Path.Combine(profile, rel);
            Assert.Equal(Fixture.Sha(a), Fixture.Sha(b), rel);
            Assert.Equal(File.GetLastWriteTimeUtc(a), File.GetLastWriteTimeUtc(b), "data di modifica " + rel);
        }
        Assert.True(File.Exists(Path.Combine(profile, "Documents", "File di Outlook", "posta.pst")), "PST in Documenti\\File di Outlook");
        Assert.True(File.Exists(Path.Combine(profile, "AppData", "Roaming", "Thunderbird", "profiles.ini")));
        Assert.True(File.Exists(Path.Combine(opt.PublicRoot, "Documents", "Condiviso.txt")));
        Assert.True(Directory.EnumerateFiles(opt.FallbackRoot!, "archivio.dat", SearchOption.AllDirectories).Any(), "dati del disco secondario");
        Assert.True(!Directory.EnumerateFiles(t.Sub("target"), "*.tdpart", SearchOption.AllDirectories).Any(), "file temporanei rimasti");
        // I dati originali non sono stati toccati
        Assert.True(File.Exists(Path.Combine(srcUser, "AppData", "Roaming", "Thunderbird", "Profiles", "x1.default", "logins.json")));
    }

    [Test("Backup cifrato: nomi dei file non visibili, ripristino corretto, password errata rifiutata")]
    public static async Task Encrypted_RoundTrip()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 20, bigFileBytes: 3 * 1024 * 1024 + 5);
        var (res, scan) = await Fixture.Backup(t, password: "Cliente-Rossi-2026!");
        Assert.Equal(BackupStatus.Completed, res.Status);
        var all = Directory.EnumerateFiles(res.BackupFolder!, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "report" + Path.DirectorySeparatorChar)).ToList();
        Assert.True(!all.Any(f => f.Contains("Promemoria") || f.Contains("Contabilità")), "nomi in chiaro nel backup cifrato");
        Assert.True(!File.ReadAllText(Path.Combine(res.BackupFolder!, BackupHeader.FileName)).Contains("Mario"), "dati personali nell'intestazione");
        Assert.Throws<WrongPasswordException>(() => BackupReader.Open(res.BackupFolder!, "password-sbagliata"));
        Assert.Throws<MigrationException>(() => BackupReader.Open(res.BackupFolder!, null));
        using var session = BackupReader.Open(res.BackupFolder!, "Cliente-Rossi-2026!");
        var opt = Fixture.RestoreTo(t);
        var rr = await new Restorer(new MigrationLog()).RunAsync(session, opt);
        Assert.Equal(0, rr.Count(RestoreOutcome.Failed));
        var rel = Path.Combine("Videos", "video grande.mp4");
        Assert.Equal(Fixture.Sha(Path.Combine(disk, "Users", "Mario Rossi", rel)), Fixture.Sha(Path.Combine(opt.UserMap["Mario Rossi"].ProfilePath, rel)));
    }

    [Test("Conflitti: identici saltati, KeepBoth rinomina, Skip non tocca, ReplaceKeepOld conserva il vecchio — nulla viene eliminato")]
    public static async Task Restore_Conflicts()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 2);
        var (res, _) = await Fixture.Backup(t);
        using var session = BackupReader.Open(res.BackupFolder!, null);

        foreach (var policy in new[] { ConflictPolicy.KeepBoth, ConflictPolicy.Skip, ConflictPolicy.ReplaceKeepOld })
        {
            using var tt = new TempDir();
            var opt = Fixture.RestoreTo(tt);
            opt.ConflictPolicy = policy;
            var desk = Path.Combine(opt.UserMap["Mario Rossi"].ProfilePath, "Desktop");
            Fixture.Write(Path.Combine(desk, "Promemoria.txt"), "versione già presente sul nuovo PC");
            File.Copy(Path.Combine(disk, "Users", "Mario Rossi", "Documents", "日本語のファイル.txt"),
                Path.Combine(Directory.CreateDirectory(Path.Combine(opt.UserMap["Mario Rossi"].ProfilePath, "Documents")).FullName, "日本語のファイル.txt"));
            var rr = await new Restorer(new MigrationLog()).RunAsync(session, opt);
            Assert.Equal(0, rr.Count(RestoreOutcome.Failed));
            Assert.Equal(1, rr.Count(RestoreOutcome.Identical), "file identico");
            var files = Directory.GetFiles(desk).Select(Path.GetFileName).OrderBy(x => x).ToList();
            switch (policy)
            {
                case ConflictPolicy.KeepBoth:
                    Assert.Equal("versione già presente sul nuovo PC", File.ReadAllText(Path.Combine(desk, "Promemoria.txt")));
                    Assert.Equal("Chiamare il commercialista", File.ReadAllText(Path.Combine(desk, "Promemoria (migrato).txt")));
                    break;
                case ConflictPolicy.Skip:
                    Assert.Equal(1, files.Count(f => f!.StartsWith("Promemoria")));
                    Assert.Equal(1, rr.Count(RestoreOutcome.SkippedConflict));
                    break;
                case ConflictPolicy.ReplaceKeepOld:
                    Assert.Equal("Chiamare il commercialista", File.ReadAllText(Path.Combine(desk, "Promemoria.txt")));
                    Assert.Equal("versione già presente sul nuovo PC", File.ReadAllText(Path.Combine(desk, "Promemoria (precedente).txt")));
                    break;
            }
        }
    }

    [Test("Ripristino ripetuto: la seconda esecuzione riconosce i file identici e non crea duplicati")]
    public static async Task Restore_Twice_IsIdempotent()
    {
        using var t = new TempDir();
        Fixture.CreateDisk(t, smallFiles: 30);
        var (res, scan) = await Fixture.Backup(t);
        using var session = BackupReader.Open(res.BackupFolder!, null);
        var opt = Fixture.RestoreTo(t);
        await new Restorer(new MigrationLog()).RunAsync(session, opt);
        var second = await new Restorer(new MigrationLog()).RunAsync(session, opt);
        // Thunderbird/Chrome hanno destinazione già popolata: vengono reindirizzati in "Da verificare" (non sovrascritti)
        Assert.Equal(0, second.Count(RestoreOutcome.Failed));
        Assert.Equal(0, second.Count(RestoreOutcome.RestoredRenamed));
        Assert.True(second.Plans.Where(p => p.Redirected).All(p => p.Item.RestoreMode == RestoreMode.OnlyIfTargetMissing));
        Assert.True(second.Count(RestoreOutcome.Identical) >= scan.Files.Count - second.Plans.Where(p => p.Redirected).Sum(p => (int)p.Item.FileCount));
    }

    [Test("Simulazione: backup e ripristino simulati non scrivono nulla")]
    public static async Task Simulation_WritesNothing()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 5);
        var scan = Fixture.Scan(Fixture.Discover(disk));
        var dest = Directory.CreateDirectory(t.Sub("dest")).FullName;
        var r = await new BackupWriter(new MigrationLog()).CreateAsync(scan, new BackupOptions { DestinationRoot = dest, Simulate = true });
        Assert.True(r.Simulated && r.RequiredBytes > 0);
        Assert.Equal(0, Directory.GetFileSystemEntries(dest).Length);

        var (real, _) = await Fixture.Backup(t, disk);
        using var session = BackupReader.Open(real.BackupFolder!, null);
        var opt = Fixture.RestoreTo(t);
        opt.Simulate = true;
        var rr = await new Restorer(new MigrationLog()).RunAsync(session, opt);
        Assert.True(rr.Files.All(f => f.Outcome == RestoreOutcome.Planned));
        Assert.Equal(0, Directory.GetFileSystemEntries(opt.UserMap["Mario Rossi"].ProfilePath).Length);
    }

    [Test("Interruzione e ripresa: dopo l'annullamento il backup riprende senza ricopiare e rileva i file modificati")]
    public static async Task Backup_InterruptAndResume()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 400);
        using var cts = new CancellationTokenSource();
        int copied = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() => Fixture.Backup(t, disk, configure: w =>
            w.AfterFileCopied = _ => { if (Interlocked.Increment(ref copied) == 100) cts.Cancel(); }, ct: cts.Token));
        var folder = Fixture.BackupFolder(t);
        Assert.Equal(BackupStatus.Cancelled, BackupReader.ReadHeader(folder).Status);
        Assert.True(!File.Exists(Path.Combine(folder, BackupManifest.PlainName)), "manifest finale non deve esistere");
        Assert.True(!Directory.EnumerateFiles(folder, "*.tdpart", SearchOption.AllDirectories).Any(), "file parziali lasciati come validi");
        Assert.Throws<MigrationException>(() => new Restorer(new MigrationLog()).Plan(BackupReader.Open(folder, null), Fixture.RestoreTo(t)));

        // Un file già copiato viene modificato prima della ripresa
        var changed = Path.Combine(disk, "Users", "Mario Rossi", "Desktop", "Promemoria.txt");
        File.WriteAllText(changed, "Testo modificato dopo l'interruzione");
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(5));

        var log = new MigrationLog();
        var resumed = await new BackupWriter(log).ResumeAsync(folder, new BackupOptions { RetryDelayMs = 10 });
        Assert.Equal(BackupStatus.Completed, resumed.Status);
        Assert.True(resumed.FilesAlreadyPresent >= 90, $"già presenti: {resumed.FilesAlreadyPresent}");
        Assert.True(resumed.Verify!.Success);
        Assert.True(!File.Exists(Path.Combine(folder, "journal.jsonl")));
        using var session = BackupReader.Open(folder, null);
        var opt = Fixture.RestoreTo(t);
        var rr = await new Restorer(log).RunAsync(session, opt);
        Assert.Equal(0, rr.Count(RestoreOutcome.Failed));
        Assert.Equal("Testo modificato dopo l'interruzione", File.ReadAllText(Path.Combine(opt.UserMap["Mario Rossi"].ProfilePath, "Desktop", "Promemoria.txt")));
    }

    [Test("Backup danneggiato: la verifica lo rileva e il file corrotto non viene ripristinato")]
    public static async Task CorruptedBackup_Detected()
    {
        using var t = new TempDir();
        Fixture.CreateDisk(t, smallFiles: 5);
        var (res, _) = await Fixture.Backup(t);
        var victim = Path.Combine(res.BackupFolder!, "data", "u01-desktop", "Promemoria.txt");
        var bytes = File.ReadAllBytes(victim); bytes[0] ^= 0xFF; File.WriteAllBytes(victim, bytes);
        using var session = BackupReader.Open(res.BackupFolder!, null);
        var v = BackupVerifier.Verify(session, new MigrationLog());
        Assert.Equal(1, v.Problems.Count);
        var opt = Fixture.RestoreTo(t);
        var rr = await new Restorer(new MigrationLog()).RunAsync(session, opt);
        Assert.Equal(1, rr.Count(RestoreOutcome.Failed));
        Assert.True(!File.Exists(Path.Combine(opt.UserMap["Mario Rossi"].ProfilePath, "Desktop", "Promemoria.txt")), "file corrotto ripristinato");
        Assert.True(!Directory.EnumerateFiles(t.Sub("target"), "*.tdpart", SearchOption.AllDirectories).Any());
    }

    [Test("Manifest ostile con '../' viene rifiutato all'apertura del backup")]
    public static async Task MaliciousManifest_Rejected()
    {
        using var t = new TempDir();
        Fixture.CreateDisk(t, smallFiles: 1);
        var (res, _) = await Fixture.Backup(t);
        var path = Path.Combine(res.BackupFolder!, BackupManifest.PlainName);
        var node = JsonNode.Parse(File.ReadAllText(path))!;
        node["files"]![0]!["relativePath"] = "../../../../fuori.txt";
        File.WriteAllText(path, node.ToJsonString());
        Assert.Throws<InvalidDataException>(() => BackupReader.Open(res.BackupFolder!, null));
    }

    [Test("Destinazione con junction/collegamento simbolico: il ripristino non scrive attraverso il collegamento")]
    public static async Task Restore_DoesNotFollowTargetSymlinks()
    {
        using var t = new TempDir();
        Fixture.CreateDisk(t, smallFiles: 3);
        var (res, _) = await Fixture.Backup(t);
        using var session = BackupReader.Open(res.BackupFolder!, null);
        var opt = Fixture.RestoreTo(t);
        var outside = Directory.CreateDirectory(t.Sub("fuori")).FullName;
        var docs = Directory.CreateDirectory(Path.Combine(opt.UserMap["Mario Rossi"].ProfilePath, "Documents")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(docs, "Archivio"), outside);
        var rr = await new Restorer(new MigrationLog()).RunAsync(session, opt);
        Assert.True(rr.Files.Where(f => f.RelativePath.StartsWith("Archivio/")).All(f => f.Outcome == RestoreOutcome.Failed));
        Assert.Equal(0, Directory.GetFileSystemEntries(outside).Length);
    }

    [Test("Disco pieno: il controllo preliminare blocca il backup prima di scrivere")]
    public static async Task DiskFull_Precheck()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 5);
        var scan = Fixture.Scan(Fixture.Discover(disk));
        var dest = Directory.CreateDirectory(t.Sub("dest")).FullName;
        var e = await Assert.ThrowsAsync<MigrationException>(() =>
            new BackupWriter(new MigrationLog(), new FakeSpace(1000)).CreateAsync(scan, new BackupOptions { DestinationRoot = dest }));
        Assert.True(e.Message.Contains("Spazio insufficiente"));
        Assert.Equal(0, Directory.GetFileSystemEntries(dest).Length);
    }

    [Test("Rimozione del disco di destinazione durante il backup: interruzione pulita e messaggio chiaro")]
    public static async Task DestinationRemoved_DuringBackup()
    {
        using var t = new TempDir();
        Fixture.CreateDisk(t, smallFiles: 300);
        int n = 0;
        bool unplugged = false;
        await Assert.ThrowsAsync<DestinationUnavailableException>(() => Fixture.Backup(t, configure: w =>
        {
            // Dopo 50 file la destinazione "sparisce", come un disco USB scollegato
            w.DestinationExists = path => !unplugged && Directory.Exists(path);
            w.AfterFileCopied = _ => { if (Interlocked.Increment(ref n) == 50) unplugged = true; };
        }));
        var folder = Fixture.BackupFolder(t);
        Assert.Equal(BackupStatus.Cancelled, BackupReader.ReadHeader(folder).Status);
        Assert.True(!File.Exists(Path.Combine(folder, BackupManifest.PlainName)), "manifest finale non deve esistere");
        // Il disco viene ricollegato: il backup riprende e si completa
        var resumed = await new BackupWriter(new MigrationLog()).ResumeAsync(folder, new BackupOptions { RetryDelayMs = 10 });
        Assert.Equal(BackupStatus.Completed, resumed.Status);
        Assert.True(resumed.FilesAlreadyPresent >= 40 && resumed.Verify!.Success);
    }

    [Test("Ripristino parziale e utenti con nomi diversi")]
    public static async Task Restore_PartialAndUserMapping()
    {
        using var t = new TempDir();
        Fixture.CreateDisk(t, smallFiles: 5);
        var (res, _) = await Fixture.Backup(t);
        using var session = BackupReader.Open(res.BackupFolder!, null);
        var opt = Fixture.RestoreTo(t, targetUser: "Utente Nuovo PC");
        opt.ItemIds = ["u01-desktop"];
        var rr = await new Restorer(new MigrationLog()).RunAsync(session, opt);
        var profile = opt.UserMap["Mario Rossi"].ProfilePath;
        Assert.True(File.Exists(Path.Combine(profile, "Desktop", "Promemoria.txt")));
        Assert.True(!Directory.Exists(Path.Combine(profile, "Documents")));
        Assert.True(rr.Files.All(f => f.ItemId == "u01-desktop"));

        // Utente non associato: gli elementi vengono segnalati, non ripristinati altrove
        var none = Fixture.RestoreTo(t);
        none.UserMap.Clear();
        none.ItemIds = ["u01-desktop"];
        var rn = await new Restorer(new MigrationLog()).RunAsync(session, none);
        Assert.True(rn.Files.All(f => f.Outcome == RestoreOutcome.Failed) && rn.Plans[0].Problem!.Contains("non associato"));
    }

    [Test("Associazione automatica utenti: stesso nome oppure unico utente → utente corrente")]
    public static void SuggestUserMap()
    {
        var cur = new TargetUser { UserName = "cliente", ProfilePath = "/u/cliente" };
        var other = new TargetUser { UserName = "Mario", ProfilePath = "/u/mario" };
        var m1 = MigrationService.SuggestUserMap(["Mario", "Anna"], [cur, other], cur);
        Assert.Equal("/u/mario", m1["Mario"].ProfilePath);
        Assert.Equal("/u/cliente", m1["Anna"].ProfilePath);
        var m2 = MigrationService.SuggestUserMap(["Mario Rossi"], [cur], cur);
        Assert.Equal("/u/cliente", m2["Mario Rossi"].ProfilePath);
    }

    [Test("Destinazione già usata (Thunderbird presente): il profilo va in 'Da verificare' senza sovrascrivere", OnlyOn = null)]
    public static async Task Restore_OnlyIfMissing_Redirects()
    {
        using var t = new TempDir();
        Fixture.CreateDisk(t, smallFiles: 1);
        var (res, _) = await Fixture.Backup(t);
        using var session = BackupReader.Open(res.BackupFolder!, null);
        var opt = Fixture.RestoreTo(t);
        var tb = Path.Combine(opt.UserMap["Mario Rossi"].ProfilePath, "AppData", "Roaming", "Thunderbird");
        Fixture.Write(Path.Combine(tb, "profiles.ini"), "profilo nuovo");
        var rr = await new Restorer(new MigrationLog()).RunAsync(session, opt);
        Assert.Equal("profilo nuovo", File.ReadAllText(Path.Combine(tb, "profiles.ini")));
        Assert.True(Directory.EnumerateFiles(Path.Combine(opt.UserMap["Mario Rossi"].ProfilePath, "Documents", "TD Migration", "Da verificare"), "prefs.js", SearchOption.AllDirectories).Any());
        Assert.True(rr.ManualActions.Any(a => a.Contains("Thunderbird")));
    }

    [Test("File bloccato da un altro programma: segnalato come errore dopo i tentativi, il backup prosegue", OnlyOn = "windows")]
    public static async Task LockedFile_ReportedAndContinues()
    {
        using var t = new TempDir();
        var disk = Fixture.CreateDisk(t, smallFiles: 5);
        var locked = Path.Combine(disk, "Users", "Mario Rossi", "Desktop", "Promemoria.txt");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var (res, _) = await Fixture.Backup(t);
        Assert.Equal(BackupStatus.CompletedWithErrors, res.Status);
        Assert.Equal(1, res.FilesFailed);
        Assert.True(res.Manifest!.Files.Single(f => f.Failed).FailureReason!.Contains("bloccato"));
    }

    private sealed class FakeSpace(long free) : IFreeSpaceProvider
    {
        public long? GetFreeBytes(string path) => free;
    }
}
