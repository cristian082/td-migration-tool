using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using TD.Migration.Core;
using TD.Migration.Reporting;

namespace TD.Migration.App;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        Settings = AppSettings.Load();
        ApplyTheme(Settings.Theme);
        base.OnStartup(e);
    }

    /// <summary>Applica il tema: "Chiaro", "Scuro" oppure "Sistema".</summary>
    public static void ApplyTheme(string theme)
    {
        bool dark = theme switch
        {
            "Scuro" => true,
            "Chiaro" => false,
            _ => SystemUsesDarkTheme(),
        };
        var dict = new ResourceDictionary { Source = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative) };
        Current.Resources.MergedDictionaries[0] = dict;
    }

    private static bool SystemUsesDarkTheme()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    /// <summary>Testo localizzato dal dizionario delle stringhe.</summary>
    public static string T(string key) => Current.TryFindResource(key) as string ?? key;

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var dir = Path.Combine(new HistoryStore().Folder, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "errori-applicazione.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {e.Exception}\n\n");
        }
        catch { }
        MessageBox.Show("Si è verificato un errore imprevisto:\n\n" + e.Exception.Message +
                        "\n\nI dati originali non sono stati modificati. Il dettaglio è stato salvato nel registro errori.",
            AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

/// <summary>Impostazioni dell'applicazione (settings.json nella cartella dati del programma).</summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = "Sistema";
    public bool AdvancedMode { get; set; }
    public int Parallelism { get; set; } = 4;
    public ConflictPolicy ConflictPolicy { get; set; } = ConflictPolicy.KeepBoth;

    private static string FilePath => Path.Combine(new HistoryStore().Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json.Options) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json.Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

public static class Ui
{
    public static void OpenPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch (Exception e) { MessageBox.Show("Impossibile aprire: " + path + "\n" + e.Message, AppInfo.ProductName); }
    }

    public static void ShowError(string message) =>
        MessageBox.Show(message, AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Warning);

    public static bool Confirm(string message) =>
        MessageBox.Show(message, AppInfo.ProductName, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public static bool IsElevated => OperatingSystem.IsWindows() && TD.Migration.Discovery.WindowsInfo.IsElevated();

    /// <summary>Riavvia il programma con privilegi di amministratore (richiesta UAC).</summary>
    public static void RelaunchAsAdmin()
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // L'utente ha annullato la richiesta UAC: si resta senza privilegi.
        }
    }

    public static string Bytes(long b) => ByteFormat.Format(b);

    public static string Eta(TimeSpan? t) => t is { } v ? (v.TotalHours >= 1 ? v.ToString(@"h\:mm\:ss") : v.ToString(@"m\:ss")) : "—";

    public static string Describe(Exception e) => e switch
    {
        MigrationException m => m.Message,
        OperationCanceledException => "Operazione annullata. I dati originali non sono stati modificati.",
        UnauthorizedAccessException => "Accesso negato. Provare ad avviare il programma come amministratore.",
        IOException io => "Errore di lettura/scrittura: " + io.Message,
        _ => e.Message,
    };
}
