using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32;
using TD.Migration.Core;

namespace TD.Migration.Discovery;

/// <summary>Insieme dei dati trovati su una sorgente (PC in uso, disco offline o cartella).</summary>
public sealed class SourceDiscovery
{
    public ComputerInfo Computer { get; set; } = new();
    public List<UserProfileInfo> Users { get; set; } = new();
    public List<MigrationItem> MachineItems { get; set; } = new();
    public List<string> Warnings { get; set; } = new();

    public IEnumerable<MigrationItem> AllItems => Users.SelectMany(u => u.Items).Concat(MachineItems);
}

public static class DiscoveryService
{
    private static readonly HashSet<string> SystemProfiles = new(StringComparer.OrdinalIgnoreCase)
    { "Default", "Default User", "All Users", "Public", "defaultuser0", "defaultuser100000", "WDAGUtilityAccount" };

    private static readonly HashSet<string> SystemRootFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "Recovery", "$WinREAgent", "Windows", "Windows.old",
        "Program Files", "Program Files (x86)", "ProgramData", "Users", "Documents and Settings", "PerfLogs",
        "MSOCache", "Config.Msi", "$SysReset", "$Windows.~BT", "$Windows.~WS", "$GetCurrent", "OneDriveTemp",
        "Intel", "AMD", "NVIDIA", "Drivers", "inetpub", "ESD", "boot", "EFI", "TD-Backup"
    };

    /// <summary>Analizza il computer in uso (solo Windows).</summary>
    [SupportedOSPlatform("windows")]
    public static SourceDiscovery DiscoverLocal(bool includeSecondaryDrives = true)
    {
        var result = new SourceDiscovery { Computer = WindowsInfo.GetComputerInfo() };
        int index = 0;
        foreach (var p in WindowsInfo.GetProfiles(result.Warnings))
        {
            p.Items = CategoryCatalog.BuildProfileItems(p.UserName, p.ProfilePath,
                KnownFolderResolver.Resolve(p.ProfilePath, p.Sid, p.IsCurrentUser), ++index);
            result.Users.Add(p);
        }
        var pub = Environment.GetEnvironmentVariable("PUBLIC");
        if (!string.IsNullOrEmpty(pub) && Directory.Exists(pub))
            result.MachineItems.Add(CategoryCatalog.PublicFoldersItem(pub));
        if (includeSecondaryDrives)
        {
            var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            int n = 0;
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                    if (drive.RootDirectory.FullName.Equals(sysRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    result.MachineItems.AddRange(RootDataFolders(drive.RootDirectory.FullName, ref n));
                }
                catch (IOException) { }
            }
        }
        return result;
    }

    /// <summary>Cerca installazioni di Windows nelle radici indicate (es. lettere di unità di dischi USB).</summary>
    public static List<string> FindWindowsInstallations(IEnumerable<string> roots)
    {
        var found = new List<string>();
        foreach (var root in roots)
        {
            try
            {
                if (File.Exists(Path.Combine(root, "Windows", "System32", "config", "SOFTWARE"))
                    && Directory.Exists(Path.Combine(root, "Users")))
                    found.Add(root);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    public static IEnumerable<string> CandidateOfflineRoots()
    {
        var sys = OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory) : "/";
        foreach (var d in DriveInfo.GetDrives())
        {
            bool ok;
            try { ok = d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable; } catch { ok = false; }
            if (ok && !string.Equals(d.RootDirectory.FullName, sys, StringComparison.OrdinalIgnoreCase))
                yield return d.RootDirectory.FullName;
        }
    }

    /// <summary>
    /// Analizza un disco offline (vecchio disco collegato via USB) o una copia della sua struttura.
    /// Il disco viene solo letto. Le cartelle note sono dedotte dalla struttura delle cartelle.
    /// </summary>
    public static SourceDiscovery DiscoverOffline(string root, bool includeRootFolders = true)
    {
        var result = new SourceDiscovery
        {
            Computer = new ComputerInfo
            {
                MachineName = $"Disco offline ({root.TrimEnd('\\', '/')})",
                OsDescription = DescribeOfflineWindows(root),
                SourceKind = SourceKind.OfflineDisk,
                RootPath = root,
            },
        };
        var usersDir = Path.Combine(root, "Users");
        int index = 0;
        foreach (var dir in CategoryCatalog.SafeDirectories(usersDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(dir);
            if (SystemProfiles.Contains(name)) continue;
            var info = new DirectoryInfo(dir);
            if (info.LinkTarget is not null) continue; // junction di compatibilità
            if (!File.Exists(Path.Combine(dir, "NTUSER.DAT")) && !Directory.Exists(Path.Combine(dir, "Desktop"))
                && !Directory.Exists(Path.Combine(dir, "Documents")))
                continue;
            var known = GuessOfflineKnownFolders(dir);
            var profile = new UserProfileInfo
            {
                UserName = name, ProfilePath = dir,
                LastUseUtc = SafeLastWrite(Path.Combine(dir, "NTUSER.DAT")),
            };
            profile.Items = CategoryCatalog.BuildProfileItems(name, dir, known, ++index);
            result.Users.Add(profile);
        }
        if (result.Users.Count == 0)
            result.Warnings.Add("Nessun profilo utente trovato nella cartella Users del disco.");
        var pub = Path.Combine(usersDir, "Public");
        if (Directory.Exists(pub)) result.MachineItems.Add(CategoryCatalog.PublicFoldersItem(pub));
        if (includeRootFolders)
        {
            int n = 0;
            var rootItems = RootDataFolders(root, ref n);
            foreach (var i in rootItems) i.PreferSameLocation = false; // il vecchio disco potrebbe essere ancora collegato
            result.MachineItems.AddRange(rootItems);
        }
        return result;
    }

    /// <summary>Cartelle dati nella radice di un disco (escluse quelle di sistema). Non selezionate per impostazione predefinita.</summary>
    public static List<MigrationItem> RootDataFolders(string root, ref int counter)
    {
        var list = new List<MigrationItem>();
        foreach (var dir in CategoryCatalog.SafeDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(dir);
            if (SystemRootFolders.Contains(name) || name.StartsWith('$') || name.StartsWith("TD-Backup", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var info = new DirectoryInfo(dir);
                if (info.LinkTarget is not null) continue;
                if (info.Attributes.HasFlag(FileAttributes.System) && info.Attributes.HasFlag(FileAttributes.Hidden)) continue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            list.Add(new MigrationItem
            {
                Id = $"drv-{++counter:000}", Category = DataCategory.SecondaryDrive,
                DisplayName = $"{dir}", SourcePath = dir, Selected = false,
                TargetKind = TargetKind.AbsoluteOrFallback, TargetName = dir,
                Note = "Cartella nella radice di un disco: verificare se contiene dati del cliente.",
            });
        }
        return list;
    }

    /// <summary>Deduce le cartelle note di un profilo offline, riconoscendo il reindirizzamento su OneDrive.</summary>
    public static Dictionary<string, string> GuessOfflineKnownFolders(string profileDir)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var oneDrives = CategoryCatalog.SafeDirectories(profileDir)
            .Where(d => Path.GetFileName(d).StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var kf in CategoryCatalog.KnownFolders)
        {
            var local = CategoryCatalog.DefaultKnownFolderPath(profileDir, kf.Key);
            if (kf.Key is "Desktop" or "Documents" or "Pictures" && IsEmptyOrMissing(local))
            {
                // Nomi possibili in OneDrive: inglesi o localizzati in italiano
                string[] names = kf.Key switch
                {
                    "Desktop" => ["Desktop"],
                    "Documents" => ["Documents", "Documenti"],
                    _ => ["Pictures", "Immagini"],
                };
                var redirected = oneDrives.SelectMany(o => names.Select(n => Path.Combine(o, n))).FirstOrDefault(Directory.Exists);
                if (redirected is not null) { result[kf.Key] = redirected; continue; }
            }
            result[kf.Key] = local;
        }
        return result;
    }

    private static bool IsEmptyOrMissing(string dir)
    {
        try
        {
            return !Directory.Exists(dir) || !Directory.EnumerateFileSystemEntries(dir)
                .Any(e => !Path.GetFileName(e).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase));
        }
        catch { return true; }
    }

    private static DateTime? SafeLastWrite(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null; } catch { return null; }
    }

    private static string DescribeOfflineWindows(string root)
    {
        // Senza caricare l'hive SOFTWARE (previsto nella v0.4) si deduce solo la presenza di Windows.
        var hasWin11Marker = Directory.Exists(Path.Combine(root, "Windows", "SystemApps", "MicrosoftWindows.Client.CBS_cw5n1h2txyewy"));
        return hasWin11Marker ? "Windows 10/11 (installazione offline)" : "Windows (installazione offline)";
    }
}

/// <summary>Risoluzione delle cartelle note di Windows per un utente.</summary>
public static class KnownFolderResolver
{
    private static readonly (string Key, Guid Id, string RegValue)[] Map =
    [
        ("Desktop", new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), "Desktop"),
        ("Documents", new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), "Personal"),
        ("Downloads", new("374DE290-123F-4565-9164-39C4925E467B"), "{374DE290-123F-4565-9164-39C4925E467B}"),
        ("Pictures", new("33E28130-4E1E-4676-835A-98395C3BC3BB"), "My Pictures"),
        ("Videos", new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), "My Video"),
        ("Music", new("4BD8D571-6D19-48D3-BE97-422220080E43"), "My Music"),
        ("Favorites", new("1777F761-68AD-4D8A-87BD-30B759FA33DD"), "Favorites"),
        ("Links", new("BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968"), "{BFB9D5E0-C6A9-404C-B2B2-AE6DB6AF4968}"),
        ("Contacts", new("56784854-C6CB-462B-8169-88E350ACB882"), "{56784854-C6CB-462B-8169-88E350ACB882}"),
        ("SavedGames", new("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4"), "{4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4}"),
    ];

    /// <summary>
    /// Per l'utente corrente usa SHGetKnownFolderPath; per altri utenti legge "User Shell Folders" se il loro
    /// registro è caricato (utente connesso), altrimenti usa i percorsi predefiniti del profilo.
    /// </summary>
    public static Dictionary<string, string> Resolve(string profilePath, string? sid, bool isCurrentUser)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows())
        {
            foreach (var k in Map) result[k.Key] = CategoryCatalog.DefaultKnownFolderPath(profilePath, k.Key);
            return result;
        }
        foreach (var k in Map)
        {
            string? path = null;
            if (isCurrentUser) path = GetKnownFolderPath(k.Id);
            else if (sid is not null) path = ReadUserShellFolder(sid, k.RegValue, profilePath);
            result[k.Key] = string.IsNullOrWhiteSpace(path) ? CategoryCatalog.DefaultKnownFolderPath(profilePath, k.Key) : path;
        }
        return result;
    }

    [SupportedOSPlatform("windows")]
    private static string? ReadUserShellFolder(string sid, string valueName, string profilePath)
    {
        try
        {
            using var key = Registry.Users.OpenSubKey($@"{sid}\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            if (key?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw) return null;
            var replaced = raw.Replace("%USERPROFILE%", profilePath, StringComparison.OrdinalIgnoreCase);
            return replaced.Contains('%') ? null : replaced;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static string? GetKnownFolderPath(Guid id)
    {
        int hr = SHGetKnownFolderPath(id, 0x00008000 /* KF_FLAG_DONT_VERIFY */, IntPtr.Zero, out var ptr);
        try { return hr == 0 ? Marshal.PtrToStringUni(ptr) : null; }
        finally { if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);
}

/// <summary>Informazioni sul computer Windows in uso.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsInfo
{
    public static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static ComputerInfo GetComputerInfo()
    {
        string os = RuntimeInformation.OSDescription;
        string? build = null;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            build = k?.GetValue("CurrentBuild") as string;
            var display = k?.GetValue("DisplayVersion") as string;
            var edition = k?.GetValue("EditionID") as string;
            if (int.TryParse(build, out var b))
                os = $"{(b >= 22000 ? "Windows 11" : "Windows 10")} {edition} {display} (build {build})".Replace("  ", " ");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return new ComputerInfo
        {
            MachineName = Environment.MachineName, OsDescription = os, OsBuild = build,
            SourceKind = SourceKind.LocalComputer, IsElevated = IsElevated(),
            RootPath = Path.GetPathRoot(Environment.SystemDirectory),
        };
    }

    /// <summary>Profili utente reali (locali, di dominio e Microsoft Entra ID) presenti nel computer.</summary>
    public static List<UserProfileInfo> GetProfiles(List<string> warnings)
    {
        var list = new List<UserProfileInfo>();
        string? currentSid;
        using (var id = WindowsIdentity.GetCurrent()) currentSid = id.User?.Value;
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (root is null) { warnings.Add("Elenco profili non leggibile dal registro."); return list; }
        foreach (var sid in root.GetSubKeyNames())
        {
            if (!(sid.StartsWith("S-1-5-21-") || sid.StartsWith("S-1-12-1-")) || sid.EndsWith(".bak")) continue;
            using var k = root.OpenSubKey(sid);
            var path = k?.GetValue("ProfileImagePath") as string;
            if (string.IsNullOrWhiteSpace(path)) continue;
            path = Environment.ExpandEnvironmentVariables(path);
            if (!Directory.Exists(path)) { warnings.Add($"Profilo registrato ma cartella assente: {path}"); continue; }
            string name;
            try { name = new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value.Split('\\').Last(); }
            catch { name = Path.GetFileName(path); }
            DateTime? lastUse = null;
            try
            {
                if (k?.GetValue("LocalProfileLoadTimeHigh") is int hi && k.GetValue("LocalProfileLoadTimeLow") is int lo)
                    lastUse = DateTime.FromFileTimeUtc(((long)(uint)hi << 32) | (uint)lo);
            }
            catch (ArgumentOutOfRangeException) { }
            list.Add(new UserProfileInfo
            {
                UserName = name, Sid = sid, ProfilePath = path, IsCurrentUser = sid == currentSid, LastUseUtc = lastUse,
            });
        }
        return list.OrderByDescending(p => p.IsCurrentUser).ThenBy(p => p.UserName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Profili del computer di destinazione, per l'associazione degli utenti al ripristino.</summary>
    public static List<TargetUser> GetTargetUsers()
    {
        var warnings = new List<string>();
        return GetProfiles(warnings).Select(p => new TargetUser
        {
            UserName = p.UserName, ProfilePath = p.ProfilePath,
            KnownFolders = KnownFolderResolver.Resolve(p.ProfilePath, p.Sid, p.IsCurrentUser),
        }).ToList();
    }
}
