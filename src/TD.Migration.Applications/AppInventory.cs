using System.Runtime.Versioning;
using Microsoft.Win32;
using TD.Migration.Core;

namespace TD.Migration.Applications;

/// <summary>
/// Inventario dei programmi installati (sola lettura). Fonti: chiavi Uninstall a 64 e 32 bit della macchina
/// e dell'utente corrente. La reinstallazione automatica tramite Winget è prevista nella v0.6:
/// per ora l'inventario serve al report "programmi da reinstallare".
/// </summary>
public static class AppInventory
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    /// <summary>Adattatori noti: indicazioni specifiche per programmi comuni presso i clienti.</summary>
    private static readonly (string Match, string Recommendation)[] Hints =
    [
        ("Microsoft 365", "Reinstallare da office.com e accedere con l'account del cliente (licenza legata all'account)."),
        ("Microsoft Office", "Reinstallare Office e riattivare con il codice Product Key o l'account Microsoft."),
        ("Adobe Acrobat", "Reinstallare e accedere con l'Adobe ID: richiede riattivazione."),
        ("Adobe", "Reinstallare dall'app Creative Cloud: richiede riattivazione."),
        ("AutoCAD", "Reinstallare dal portale Autodesk: richiede riattivazione della licenza."),
        ("TeamViewer", "Reinstallare: l'ID cambia sul nuovo computer."),
        ("AnyDesk", "Reinstallare: l'ID cambia sul nuovo computer."),
        ("Thunderbird", "Installare Thunderbird prima di avviarlo: il profilo viene ripristinato da TD Migration Tool."),
        ("Firefox", "Installare Firefox: il profilo viene ripristinato da TD Migration Tool."),
        ("Google Chrome", "Installare Chrome e accedere all'account Google per sincronizzare."),
        ("Brave", "Installare Brave e attivare la sincronizzazione."),
        ("Dropbox", "Reinstallare e accedere: i file si sincronizzano dal cloud."),
        ("Java", "Installare solo se richiesto da un programma del cliente."),
        ("Visual C++", "Componente di sistema: viene installato dai programmi che lo richiedono."),
        (".NET", "Componente di sistema: viene installato dai programmi che lo richiedono."),
        ("Driver", "Driver specifico del vecchio hardware: non reinstallare sul nuovo PC."),
    ];

    public static List<InstalledApp> GetInstalledApps(List<string>? warnings = null)
    {
        var apps = new List<InstalledApp>();
        if (!OperatingSystem.IsWindows()) return apps;
        Read(apps, RegistryHive.LocalMachine, RegistryView.Registry64, "Computer (64 bit)", warnings);
        Read(apps, RegistryHive.LocalMachine, RegistryView.Registry32, "Computer (32 bit)", warnings);
        Read(apps, RegistryHive.CurrentUser, RegistryView.Default, "Utente corrente", warnings);
        return apps
            .GroupBy(a => (a.Name.ToLowerInvariant(), a.Version))
            .Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    [SupportedOSPlatform("windows")]
    private static void Read(List<InstalledApp> apps, RegistryHive hive, RegistryView view, string scope, List<string>? warnings)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var root = baseKey.OpenSubKey(UninstallPath);
            if (root is null) return;
            foreach (var sub in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(sub);
                if (k is null) continue;
                var name = (k.GetValue("DisplayName") as string)?.Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                if (k.GetValue("ParentKeyName") is string) continue;
                var release = k.GetValue("ReleaseType") as string;
                if (release is "Update" or "Hotfix" or "Security Update") continue;
                var app = new InstalledApp
                {
                    Name = name,
                    Version = k.GetValue("DisplayVersion") as string,
                    Publisher = k.GetValue("Publisher") as string,
                    InstallLocation = k.GetValue("InstallLocation") as string,
                    Scope = scope,
                };
                app.Recommendation = Recommend(app);
                apps.Add(app);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            warnings?.Add($"Inventario programmi incompleto ({scope}): {e.Message}");
        }
    }

    public static string Recommend(InstalledApp app)
    {
        foreach (var (match, rec) in Hints)
            if (app.Name.Contains(match, StringComparison.OrdinalIgnoreCase)) return rec;
        return "Reinstallare manualmente con l'installer ufficiale del produttore.";
    }
}
