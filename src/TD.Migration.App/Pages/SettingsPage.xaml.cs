using System.IO;
using System.Windows;
using System.Windows.Controls;
using TD.Migration.Core;
using TD.Migration.Reporting;

namespace TD.Migration.App.Pages;

public partial class SettingsPage : UserControl
{
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        var s = App.Settings;
        (s.Theme switch { "Chiaro" => ThemeLight, "Scuro" => ThemeDark, _ => ThemeSystem }).IsChecked = true;
        AdvancedCheck.IsChecked = s.AdvancedMode;
        foreach (var n in new[] { 1, 2, 4, 8 }) ParallelBox.Items.Add(n);
        ParallelBox.SelectedItem = s.Parallelism is 1 or 2 or 4 or 8 ? s.Parallelism : 4;
        AboutText.Text = $"{AppInfo.ProductName} {AppInfo.Version}\n{AppInfo.Manufacturer} – {AppInfo.Website}\n" +
                         "Software proprietario di Tecnico Digitale – CRISOFT di Cristiano Salidu.\n" +
                         $"Formato di backup: versione {AppInfo.BackupFormatVersion}. Nessuna telemetria, nessun account, funziona senza Internet.";
        _loading = false;
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.Theme = ThemeLight.IsChecked == true ? "Chiaro" : ThemeDark.IsChecked == true ? "Scuro" : "Sistema";
        App.ApplyTheme(App.Settings.Theme);
        App.Settings.Save();
    }

    private void Advanced_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        App.Settings.AdvancedMode = AdvancedCheck.IsChecked == true;
        App.Settings.Save();
    }

    private void Parallel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ParallelBox.SelectedItem is not int n) return;
        App.Settings.Parallelism = n;
        App.Settings.Save();
    }

    private void DataFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = new HistoryStore().Folder;
        Directory.CreateDirectory(dir);
        Ui.OpenPath(dir);
    }
}
