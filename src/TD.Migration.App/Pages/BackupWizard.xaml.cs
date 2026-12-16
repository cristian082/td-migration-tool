using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TD.Migration.Core;
using TD.Migration.Discovery;
using TD.Migration.Engine;
using TD.Migration.Network;
using TD.Migration.Services;

namespace TD.Migration.App.Pages;

public enum BackupPurpose { Transfer, Backup, RecoverOfflineDisk }

/// <summary>Procedura guidata: sorgente → analisi → selezione → destinazione → verifica → copia → report.</summary>
public partial class BackupWizard : UserControl, IBusyPage
{
    private static readonly string[] StepNames = ["Sorgente", "Analisi", "Selezione", "Destinazione", "Verifica", "Trasferimento", "Report"];
    private const int SSource = 0, SAnalysis = 1, SSelect = 2, SDest = 3, SCheck = 4, SRun = 5, SReport = 6;

    private readonly BackupPurpose _purpose;
    private readonly MigrationService _service = new();
    private readonly FrameworkElement[] _steps;
    private int _step;
    private CancellationTokenSource? _cts;
    private SourceDiscovery? _source;
    private ScanResult? _finalScan;
    private IDisposable? _nasConnection;
    private int _customCount;
    private MigrationService.BackupRun? _lastRun;
    private string? _lastFolder;
    private readonly ObservableCollection<string> _log = new();

    public bool IsBusy => _cts is not null;

    private sealed record OfflineRoot(string Root, string Display);

    public BackupWizard(BackupPurpose purpose)
    {
        InitializeComponent();
        _purpose = purpose;
        _steps = [StepSource, StepAnalysis, StepSelect, StepDestination, StepCheck, StepRun, StepReport];
        RunLog.ItemsSource = _log;
        foreach (var n in new[] { 1, 2, 4, 8 }) ParallelBox.Items.Add(n);
        ParallelBox.SelectedItem = App.Settings.Parallelism is 1 or 2 or 4 or 8 ? App.Settings.Parallelism : 4;
        AdvancedPanel.Visibility = App.Settings.AdvancedMode ? Visibility.Visible : Visibility.Collapsed;
        AddFolderButton.Visibility = App.Settings.AdvancedMode ? Visibility.Visible : Visibility.Collapsed;
        AdminNotice.Visibility = Ui.IsElevated ? Visibility.Collapsed : Visibility.Visible;

        switch (purpose)
        {
            case BackupPurpose.Transfer:
                SourceIntro.Text = "I dati di questo computer verranno preparati per il nuovo PC. Nulla viene modificato o cancellato qui.";
                LanNotice.Visibility = Visibility.Visible;
                break;
            case BackupPurpose.Backup:
                SourceIntro.Text = "Crea un backup portatile, verificabile e facoltativamente cifrato.";
                break;
            case BackupPurpose.RecoverOfflineDisk:
                SourceTitle.Text = "Recupero dati da un vecchio disco";
                SourceIntro.Text = "Collega il vecchio disco con un adattatore SATA/USB o NVMe/USB. I dati vengono letti senza avviare il vecchio sistema e senza modificare il disco.";
                RadioOffline.IsChecked = true;
                break;
        }
        RefreshOffline();
        ShowStep(SSource);
    }

    // ---------------------------------------------------------------- navigazione

    private void ShowStep(int step)
    {
        _step = step;
        for (int i = 0; i < _steps.Length; i++) _steps[i].Visibility = i == step ? Visibility.Visible : Visibility.Collapsed;
        WizardHelpers.BuildSteps(StepsBar, StepNames, step);
        BackButton.Visibility = step is SSelect or SDest or SCheck ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = step is SAnalysis or SRun or SReport ? Visibility.Collapsed : Visibility.Visible;
        NextButton.IsEnabled = true;
        NextButton.Content = step == SCheck
            ? (SimulateCheck.IsChecked == true ? "Avvia simulazione" : "Avvia il backup")
            : App.T("Wizard.Next");
        CancelButton.Content = step == SReport ? "Torna alla Home" : App.T("Wizard.Cancel");
        if (step == SDest) PrepareDestination();
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        switch (_step)
        {
            case SSource: await RunAnalysisAsync(); break;
            case SSelect:
                if (_source!.AllItems.All(i => !i.Selected)) { Ui.ShowError("Selezionare almeno un elemento."); return; }
                ShowStep(SDest);
                break;
            case SDest:
                if (ValidateDestination()) { ShowStep(SCheck); await RunPreliminaryCheckAsync(); }
                break;
            case SCheck: await RunBackupAsync(); break;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_step is SSelect) ShowStep(SSource);
        else if (_step is SDest) ShowStep(SSelect);
        else if (_step is SCheck) ShowStep(SDest);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            if (Ui.Confirm("Annullare l'operazione? I file già copiati restano validi e il backup potrà essere ripreso."))
                _cts.Cancel();
            return;
        }
        _nasConnection?.Dispose();
        MainWindow.Instance.GoHome();
    }

    // ---------------------------------------------------------------- sorgente

    private void SourceMode_Changed(object sender, RoutedEventArgs e)
    {
        if (OfflinePanel is null) return; // durante InitializeComponent
        OfflinePanel.IsEnabled = RadioOffline.IsChecked == true;
    }

    private void RefreshOffline_Click(object sender, RoutedEventArgs e) => RefreshOffline();

    private void RefreshOffline()
    {
        OfflineRoots.Items.Clear();
        foreach (var root in DiscoveryService.FindWindowsInstallations(DiscoveryService.CandidateOfflineRoots()))
            OfflineRoots.Items.Add(new OfflineRoot(root, $"{root}  (Windows con cartella Users)"));
        if (OfflineRoots.Items.Count > 0) OfflineRoots.SelectedIndex = 0;
    }

    private void BrowseOffline_Click(object sender, RoutedEventArgs e)
    {
        var folder = WizardHelpers.PickFolder("Seleziona la radice del vecchio disco (la cartella che contiene Users)");
        if (folder is null) return;
        if (!Directory.Exists(Path.Combine(folder, "Users")))
        {
            Ui.ShowError("La cartella scelta non contiene la cartella «Users». Selezionare la radice del disco (es. E:\\).");
            return;
        }
        var item = new OfflineRoot(folder, folder);
        OfflineRoots.Items.Add(item);
        OfflineRoots.SelectedItem = item;
    }

    private void Elevate_Click(object sender, RoutedEventArgs e) => Ui.RelaunchAsAdmin();

    // ---------------------------------------------------------------- analisi

    private async Task RunAnalysisAsync()
    {
        string? offline = null;
        if (RadioOffline.IsChecked == true)
        {
            if (OfflineRoots.SelectedItem is not OfflineRoot r) { Ui.ShowError("Collegare il vecchio disco e selezionarlo dall'elenco (oppure con «Sfoglia…»)."); return; }
            offline = r.Root;
        }
        ShowStep(SAnalysis);
        _cts = new CancellationTokenSource();
        var progress = new Progress<ProgressInfo>(p => AnalysisText.Text = $"{p.FilesDone:N0} file trovati · {Ui.Bytes(p.BytesDone)}");
        try
        {
            var ct = _cts.Token;
            (_source, var counts) = await Task.Run(() =>
            {
                var src = _service.Discover(offline, includeSecondaryDrives: true);
                // Prima analisi di tutti gli elementi per mostrare le dimensioni, poi si ripristinano le scelte predefinite
                var defaults = src.AllItems.ToDictionary(i => i, i => i.Selected);
                foreach (var i in src.AllItems) i.Selected = true;
                var scan = _service.Analyze(src, progress, ct);
                foreach (var (item, sel) in defaults) item.Selected = sel;
                return (src, scan);
            }, ct);
            LabelBox.Text = _source.Computer.SourceKind == SourceKind.OfflineDisk ? "" : _source.Computer.MachineName;
            BuildSelection(counts);
            ShowStep(SSelect);
        }
        catch (Exception ex)
        {
            Ui.ShowError(Ui.Describe(ex));
            ShowStep(SSource);
        }
        finally { _cts = null; }
    }

    // ---------------------------------------------------------------- selezione

    private void BuildSelection(ScanResult scan)
    {
        SelectionPanel.Children.Clear();
        bool advanced = App.Settings.AdvancedMode;
        foreach (var user in _source!.Users)
        {
            var visible = user.Items.Where(i => i.Exists && (advanced || i.FileCount > 0)).ToList();
            var header = $"{user.UserName}{(user.IsCurrentUser ? " (utente corrente)" : "")} — {Ui.Bytes(visible.Sum(i => i.TotalBytes))}";
            SelectionPanel.Children.Add(Group(header, visible, expanded: true));
        }
        var machine = _source.MachineItems.Where(i => i.Exists && (advanced || i.FileCount > 0)).ToList();
        if (machine.Count > 0)
            SelectionPanel.Children.Add(Group("Computer: cartelle pubbliche e altri dischi", machine, expanded: true));
        var notReadable = scan.Skipped.Count(s => s.Reason == SkipReason.AccessDenied);
        if (notReadable > 0)
            SelectionPanel.Children.Add(WizardHelpers.Box(WizardHelpers.Text($"{notReadable} cartelle non sono leggibili con i permessi attuali. Avviare come amministratore per includerle."), warning: true));
        UpdateSummary();
    }

    private Expander Group(string header, List<MigrationItem> items, bool expanded)
    {
        var panel = new StackPanel { Margin = new Thickness(24, 4, 0, 8) };
        foreach (var item in items) panel.Children.Add(ItemCheckBox(item));
        if (items.Count == 0) panel.Children.Add(WizardHelpers.Text("Nessun dato trovato.", "Muted"));
        return new Expander { Header = WizardHelpers.Text(header, null, 15, true), IsExpanded = expanded, Content = panel };
    }

    private CheckBox ItemCheckBox(MigrationItem item)
    {
        var content = new StackPanel();
        content.Children.Add(WizardHelpers.Text($"{item.DisplayName} — {item.FileCount:N0} file, {Ui.Bytes(item.TotalBytes)}"));
        if (item.Note is not null) content.Children.Add(WizardHelpers.Text(item.Note, "Muted", 12));
        var cb = new CheckBox { IsChecked = item.Selected, Content = content, Tag = item };
        cb.Checked += (_, _) => { item.Selected = true; UpdateSummary(); };
        cb.Unchecked += (_, _) => { item.Selected = false; UpdateSummary(); };
        return cb;
    }

    private void UpdateSummary()
    {
        var sel = _source!.AllItems.Where(i => i.Selected && i.Exists).ToList();
        SelectionSummary.Text = $"Selezionati: {sel.Sum(i => i.FileCount):N0} file, {Ui.Bytes(sel.Sum(i => i.TotalBytes))}";
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = WizardHelpers.PickFolder("Cartella personalizzata da includere");
        if (folder is null || _source is null) return;
        var item = CategoryCatalog.CustomFolderItem(folder, ++_customCount);
        item.PreferSameLocation = _source.Computer.SourceKind == SourceKind.LocalComputer;
        _source.MachineItems.Add(item);
        var scan = await Task.Run(() => new Scanner { GlobalExcludes = CategoryCatalog.GlobalExcludes }
            .Scan([item], _source.Computer, []));
        BuildSelection(scan);
    }

    // ---------------------------------------------------------------- destinazione

    private void PrepareDestination()
    {
        DriveButtons.Children.Clear();
        foreach (var (root, label, _) in WizardHelpers.DestinationDrives())
        {
            if (_source?.Computer.RootPath is { } src && string.Equals(src, root, StringComparison.OrdinalIgnoreCase)) continue;
            var b = new Button { Content = label, Tag = root };
            b.Click += (_, _) => DestPath.Text = root;
            DriveButtons.Children.Add(b);
        }
        if (DriveButtons.Children.Count == 0)
            DriveButtons.Children.Add(WizardHelpers.Text("Nessun disco esterno rilevato: collegarlo, oppure indicare un percorso di rete.", "Muted"));
        UpdateDestInfo();
    }

    private void BrowseDest_Click(object sender, RoutedEventArgs e)
    {
        var f = WizardHelpers.PickFolder("Cartella in cui creare il backup", DestPath.Text);
        if (f is not null) DestPath.Text = f;
    }

    private void DestPath_TextChanged(object sender, TextChangedEventArgs e) => UpdateDestInfo();

    private void UpdateDestInfo()
    {
        if (DestFree is null) return;
        var path = DestPath.Text.Trim();
        NasPanel.Visibility = NetworkShare.IsUncPath(path) ? Visibility.Visible : Visibility.Collapsed;
        if (path.Length == 0) { DestFree.Text = ""; return; }
        var free = SystemFreeSpaceProvider.Instance.GetFreeBytes(path);
        DestFree.Text = free is long f ? $"Spazio libero: {Ui.Bytes(f)}" : "Percorso non raggiungibile (per un NAS inserire le credenziali e premere «Connetti»).";
    }

    private void ConnectNas_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _nasConnection?.Dispose();
            _nasConnection = NetworkShare.Connect(DestPath.Text.Trim(), NasUser.Text.Trim(), NasPassword.Password);
            NasPassword.Clear();
            UpdateDestInfo();
        }
        catch (Exception ex) { Ui.ShowError(Ui.Describe(ex)); }
    }

    private void Encrypt_Changed(object sender, RoutedEventArgs e)
    {
        var on = EncryptCheck.IsChecked == true;
        PasswordPanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        PasswordWarning.Visibility = PasswordPanel.Visibility;
    }

    private bool ValidateDestination()
    {
        var path = DestPath.Text.Trim();
        if (path.Length == 0) { Ui.ShowError("Indicare la cartella di destinazione."); return false; }
        if (!Directory.Exists(path)) { Ui.ShowError("La destinazione non esiste o non è raggiungibile."); return false; }
        if (_source?.AllItems.Any(i => i.Selected && PathSafety.IsSameOrInside(path, i.SourcePath)) == true)
        {
            Ui.ShowError("La destinazione si trova dentro una cartella da copiare: scegliere un altro disco o cartella.");
            return false;
        }
        if (EncryptCheck.IsChecked == true)
        {
            if (Pwd1.Password.Length < 8) { Ui.ShowError("La password deve avere almeno 8 caratteri."); return false; }
            if (Pwd1.Password != Pwd2.Password) { Ui.ShowError("Le due password non coincidono."); return false; }
        }
        return true;
    }

    private BackupOptions BuildOptions() => new()
    {
        DestinationRoot = DestPath.Text.Trim(),
        Label = string.IsNullOrWhiteSpace(LabelBox.Text) ? null : LabelBox.Text.Trim(),
        Password = EncryptCheck.IsChecked == true ? Pwd1.Password : null,
        Simulate = SimulateCheck.IsChecked == true,
        Parallelism = ParallelBox.SelectedItem is int p ? p : 4,
    };

    // ---------------------------------------------------------------- verifica preliminare

    private async Task RunPreliminaryCheckAsync()
    {
        CheckPanel.Children.Clear();
        CheckBar.Visibility = Visibility.Visible;
        NextButton.IsEnabled = false;
        CheckStatus.Text = "Analisi finale dei file selezionati…";
        _cts = new CancellationTokenSource();
        try
        {
            var ct = _cts.Token;
            _finalScan = await Task.Run(() => _service.Analyze(_source!, null, ct), ct);
            var options = BuildOptions();
            long required = BackupWriter.EstimateRequiredBytes(_finalScan.Files, options.Password is not null, options.SpaceMargin);
            long? free = SystemFreeSpaceProvider.Instance.GetFreeBytes(options.DestinationRoot);
            bool spaceOk = free is null || free.Value >= required;
            CheckStatus.Text = spaceOk ? "Tutto pronto. Controllare il riepilogo e avviare." : "Spazio insufficiente sulla destinazione.";

            CheckPanel.Children.Add(WizardHelpers.Heading("Riepilogo"));
            CheckPanel.Children.Add(WizardHelpers.Text($"Verranno copiati {_finalScan.Files.Count:N0} file ({Ui.Bytes(_finalScan.TotalBytes)}) da {_source!.Computer.MachineName}."));
            CheckPanel.Children.Add(WizardHelpers.Text($"Spazio richiesto stimato: {Ui.Bytes(required)} · disponibile: {(free is long f ? Ui.Bytes(f) : "sconosciuto")}",
                spaceOk ? "Ok" : "Danger", 14, true));
            CheckPanel.Children.Add(WizardHelpers.Text(options.Password is not null ? "Backup cifrato con AES-256-GCM." : "Backup non cifrato: i file saranno leggibili anche aprendo il disco con Esplora file.", "Muted"));
            if (options.Simulate) CheckPanel.Children.Add(WizardHelpers.Box(WizardHelpers.Text("Modalità simulazione: non verrà scritto alcun file.")));

            CheckPanel.Children.Add(WizardHelpers.Heading("Cosa verrà trasferito"));
            foreach (var g in _finalScan.Items.Where(i => i.FileCount > 0).GroupBy(i => i.OwnerUser ?? "Computer"))
                CheckPanel.Children.Add(WizardHelpers.Text($"{g.Key}: " + string.Join(", ", g.Select(i => $"{i.DisplayName} ({Ui.Bytes(i.TotalBytes)})"))));

            CheckPanel.Children.Add(WizardHelpers.Heading("Cosa verrà escluso"));
            foreach (var grp in _finalScan.Skipped.GroupBy(s => s.Reason))
                CheckPanel.Children.Add(WizardHelpers.Text($"{Reporting.ReportBuilder.ReasonNames.GetValueOrDefault(grp.Key, grp.Key.ToString())}: {grp.Count():N0}"));
            CheckPanel.Children.Add(WizardHelpers.Text("Sempre esclusi: programmi installati, cache, file temporanei, password e cookie dei browser, componenti di sistema.", "Muted"));

            var manual = _finalScan.Items.Where(i => i.FileCount > 0 && i.ManualAction is not null).Select(i => $"• {i.DisplayName}: {i.ManualAction}").ToList();
            if (manual.Count > 0)
            {
                CheckPanel.Children.Add(WizardHelpers.Heading("Interventi manuali previsti dopo il ripristino"));
                foreach (var m in manual) CheckPanel.Children.Add(WizardHelpers.Text(m));
            }
            foreach (var w in _finalScan.Warnings) CheckPanel.Children.Add(WizardHelpers.Box(WizardHelpers.Text(w), warning: true));
            NextButton.IsEnabled = spaceOk && _finalScan.Files.Count > 0;
            NextButton.Content = options.Simulate ? "Avvia simulazione" : "Avvia il backup";
        }
        catch (Exception ex)
        {
            Ui.ShowError(Ui.Describe(ex));
            ShowStep(SDest);
        }
        finally
        {
            _cts = null;
            CheckBar.Visibility = Visibility.Collapsed;
        }
    }

    // ---------------------------------------------------------------- esecuzione

    private Progress<ProgressInfo> RunProgress() => new(p =>
    {
        RunTitle.Text = p.Phase switch
        {
            OperationPhase.Verify => "Verifica d'integrità (SHA-256)…",
            _ => "Copia in corso…",
        };
        RunBar.Value = p.Percent;
        RunFiles.Text = $"{p.FilesDone:N0} / {p.FilesTotal:N0}";
        RunBytes.Text = $"{Ui.Bytes(p.BytesDone)} / {Ui.Bytes(p.BytesTotal)}";
        RunSpeed.Text = p.BytesPerSecond > 0 ? $"{Ui.Bytes((long)p.BytesPerSecond)}/s" : "—";
        RunEta.Text = Ui.Eta(p.Remaining);
        RunCurrent.Text = p.CurrentFile ?? "";
    });

    private MigrationLog NewLog(string operation)
    {
        var log = new MigrationLog(_service.NewLogPath(operation));
        log.EntryAdded += entry =>
        {
            if (entry.Level == LogLevel.Info) return;
            Dispatcher.BeginInvoke(() =>
            {
                _log.Add($"{entry.Time:HH:mm:ss} {(entry.Level == LogLevel.Error ? "ERRORE" : "Avviso")}: {entry.Message}");
                if (_log.Count > 1000) _log.RemoveAt(0);
            });
        };
        return log;
    }

    private async Task RunBackupAsync()
    {
        var options = BuildOptions();
        ShowStep(SRun);
        _log.Clear();
        _cts = new CancellationTokenSource();
        CancelButton.Content = "Interrompi";
        using var log = NewLog(options.Simulate ? "simulazione" : "backup");
        try
        {
            var progress = RunProgress();
            var ct = _cts.Token;
            _lastRun = await Task.Run(() => _service.BackupAsync(_source!, _finalScan!, options, log, progress, ct), ct);
            _lastFolder = _lastRun.Result.BackupFolder;
            ShowReport(_lastRun, null);
        }
        catch (Exception ex)
        {
            _lastFolder ??= FindNewestBackupFolder(options.DestinationRoot);
            ShowReport(null, ex);
        }
        finally
        {
            _cts = null;
            App.Settings.Parallelism = options.Parallelism;
            App.Settings.Save();
        }
    }

    private async void Resume_Click(object sender, RoutedEventArgs e)
    {
        if (_lastFolder is null) return;
        var options = BuildOptions();
        options.Simulate = false;
        ShowStep(SRun);
        _cts = new CancellationTokenSource();
        CancelButton.Content = "Interrompi";
        using var log = NewLog("ripresa");
        try
        {
            var progress = RunProgress();
            var ct = _cts.Token;
            var folder = _lastFolder;
            _lastRun = await Task.Run(() => _service.ResumeBackupAsync(folder, options, log, progress, ct), ct);
            ShowReport(_lastRun, null);
        }
        catch (Exception ex) { ShowReport(null, ex); }
        finally { _cts = null; }
    }

    private static string? FindNewestBackupFolder(string root)
    {
        try
        {
            return new DirectoryInfo(root).GetDirectories("TD-Backup_*").OrderByDescending(d => d.CreationTimeUtc)
                .FirstOrDefault(d => File.Exists(Path.Combine(d.FullName, BackupHeader.FileName)))?.FullName;
        }
        catch { return null; }
    }

    private void ShowReport(MigrationService.BackupRun? run, Exception? error)
    {
        ShowStep(SReport);
        OpenReportButton.Visibility = run?.ReportPath is not null ? Visibility.Visible : Visibility.Collapsed;
        OpenFolderButton.Visibility = _lastFolder is not null && run?.Result.Simulated != true ? Visibility.Visible : Visibility.Collapsed;
        ResumeButton.Visibility = Visibility.Collapsed;
        if (run is not null)
        {
            var r = run.Result;
            ReportTitle.Text = r.Simulated ? "Simulazione completata" : "Backup terminato";
            ReportOutcome.Text = run.Report.Outcome;
            ReportOutcome.SetResourceReference(TextBlock.ForegroundProperty, run.Report.OutcomeLevel switch { "error" => "Danger", "warn" => "Warn", _ => "Ok" });
            ReportDetails.Text = $"File: {r.FilesTotal:N0} ({Ui.Bytes(r.BytesTotal)}) · copiati {r.FilesCopied:N0} · non copiati {r.FilesFailed:N0}" +
                                 (r.Verify is { } v ? $" · verificati {v.Ok:N0}/{v.Checked:N0}" : "") +
                                 $" · durata {r.Duration:hh\\:mm\\:ss}" + (r.BackupFolder is null ? "" : $"\nCartella: {r.BackupFolder}");
            NextStepsBox.Visibility = r.Simulated ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            bool cancelled = error is OperationCanceledException;
            ReportTitle.Text = cancelled ? "Backup interrotto" : "Backup non completato";
            ReportOutcome.Text = Ui.Describe(error!);
            ReportOutcome.SetResourceReference(TextBlock.ForegroundProperty, cancelled ? "Warn" : "Danger");
            ReportDetails.Text = _lastFolder is not null
                ? "I file già copiati sono validi. Quando la destinazione è disponibile, premere «Riprendi il backup»: verranno copiati solo i file mancanti o modificati."
                : "Nessun dato originale è stato modificato.";
            ResumeButton.Visibility = _lastFolder is not null && error is OperationCanceledException or DestinationUnavailableException
                ? Visibility.Visible : Visibility.Collapsed;
            NextStepsBox.Visibility = Visibility.Collapsed;
        }
    }

    private void OpenReport_Click(object sender, RoutedEventArgs e) => Ui.OpenPath(_lastRun?.ReportPath);
    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Ui.OpenPath(_lastFolder);
}
