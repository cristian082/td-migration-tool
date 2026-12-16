using System.IO;
using System.Windows;
using System.Windows.Controls;
using TD.Migration.Core;
using TD.Migration.Reporting;
using TD.Migration.Services;

namespace TD.Migration.App.Pages;

public partial class AnalyzePage : UserControl, IBusyPage
{
    private readonly MigrationService _service = new();
    private CancellationTokenSource? _cts;
    private string? _reportPath;

    public bool IsBusy => _cts is not null;

    public AnalyzePage()
    {
        InitializeComponent();
        ElevateButton.Visibility = Ui.IsElevated ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Elevate_Click(object sender, RoutedEventArgs e) => Ui.RelaunchAsAdmin();
    private void Report_Click(object sender, RoutedEventArgs e) => Ui.OpenPath(_reportPath);

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        StartButton.IsEnabled = false;
        Bar.Visibility = Visibility.Visible;
        ResultPanel.Children.Clear();
        _cts = new CancellationTokenSource();
        var progress = new Progress<ProgressInfo>(p => Status.Text = $"{p.FilesDone:N0} file analizzati · {Ui.Bytes(p.BytesDone)}");
        try
        {
            var ct = _cts.Token;
            var (src, scan, apps) = await Task.Run(() =>
            {
                var s = _service.Discover(null, includeSecondaryDrives: true);
                foreach (var i in s.AllItems) i.Selected = true;
                var sc = _service.Analyze(s, progress, ct);
                var a = _service.InventoryApps(s, sc.Warnings);
                return (s, sc, a);
            }, ct);
            var report = ReportBuilder.ForAnalysis(scan, apps);
            _reportPath = ReportWriter.WriteBoth(report, Path.Combine(_service.History.Folder, "report"), $"analisi_{DateTime.Now:yyyyMMdd_HHmmss}");
            _service.History.Add(report, _reportPath);
            ReportButton.IsEnabled = true;
            Status.Text = $"{src.Computer.MachineName} — {src.Computer.OsDescription}";

            ResultPanel.Children.Add(WizardHelpers.Heading($"Totale: {scan.Files.Count:N0} file, {Ui.Bytes(scan.TotalBytes)}"));
            foreach (var u in src.Users)
            {
                ResultPanel.Children.Add(WizardHelpers.Heading($"{u.UserName}{(u.IsCurrentUser ? " (utente corrente)" : "")} — {Ui.Bytes(u.Items.Sum(i => i.TotalBytes))}"));
                foreach (var i in u.Items.Where(i => i.FileCount > 0))
                    ResultPanel.Children.Add(WizardHelpers.Text($"{i.DisplayName}: {i.FileCount:N0} file, {Ui.Bytes(i.TotalBytes)}"));
            }
            var machine = src.MachineItems.Where(i => i.FileCount > 0).ToList();
            if (machine.Count > 0)
            {
                ResultPanel.Children.Add(WizardHelpers.Heading("Cartelle pubbliche e altri dischi"));
                foreach (var i in machine) ResultPanel.Children.Add(WizardHelpers.Text($"{i.DisplayName}: {i.FileCount:N0} file, {Ui.Bytes(i.TotalBytes)}"));
            }
            ResultPanel.Children.Add(WizardHelpers.Heading($"Programmi installati: {apps.Count}"));
            ResultPanel.Children.Add(WizardHelpers.Text("L'elenco completo con le indicazioni di reinstallazione è nel report.", "Muted"));
            foreach (var w in scan.Warnings) ResultPanel.Children.Add(WizardHelpers.Box(WizardHelpers.Text(w), warning: true));
        }
        catch (Exception ex)
        {
            Status.Text = Ui.Describe(ex);
        }
        finally
        {
            _cts = null;
            Bar.Visibility = Visibility.Collapsed;
            StartButton.IsEnabled = true;
        }
    }
}
