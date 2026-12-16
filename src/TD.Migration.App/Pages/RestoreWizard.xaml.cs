using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TD.Migration.Core;
using TD.Migration.Engine;
using TD.Migration.Network;
using TD.Migration.Services;

namespace TD.Migration.App.Pages;

/// <summary>Procedura guidata: backup → contenuto → utenti → anteprima → ripristino → report.</summary>
public partial class RestoreWizard : UserControl, IBusyPage
{
    private static readonly string[] StepNames = ["Backup", "Contenuto", "Utenti", "Anteprima", "Ripristino", "Report"];
    private const int SPick = 0, SContent = 1, SUsers = 2, SPreview = 3, SRun = 4, SReport = 5;

    private readonly MigrationService _service = new();
    private readonly FrameworkElement[] _steps;
    private readonly ObservableCollection<string> _log = new();
    private readonly HashSet<string> _selectedItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ComboBox> _userCombos = new(StringComparer.OrdinalIgnoreCase);
    private int _step;
    private CancellationTokenSource? _cts;
    private BackupSession? _session;
    private BackupHeader? _header;
    private IDisposable? _nasConnection;
    private List<TargetUser> _targets = new();
    private TargetUser? _currentUser;
    private MigrationService.RestoreRun? _lastRun;

    public bool IsBusy => _cts is not null;

    private sealed record Found(string Folder, string Display);
    private sealed record UserOption(TargetUser? User, string Display)
    {
        public override string ToString() => Display;
    }

    public RestoreWizard()
    {
        InitializeComponent();
        _steps = [StepPick, StepContent, StepUsers, StepPreview, StepRun, StepReport];
        RunLog.ItemsSource = _log;
        switch (App.Settings.ConflictPolicy)
        {
            case ConflictPolicy.Skip: PolicySkip.IsChecked = true; break;
            case ConflictPolicy.ReplaceIfNewer: PolicyNewer.IsChecked = true; break;
            case ConflictPolicy.ReplaceKeepOld: PolicyReplace.IsChecked = true; break;
        }
        ShowStep(SPick);
        Loaded += async (_, _) => await SearchBackupsAsync();
        Unloaded += (_, _) => { _session?.Dispose(); _nasConnection?.Dispose(); };
    }

    private void ShowStep(int step)
    {
        _step = step;
        for (int i = 0; i < _steps.Length; i++) _steps[i].Visibility = i == step ? Visibility.Visible : Visibility.Collapsed;
        WizardHelpers.BuildSteps(StepsBar, StepNames, step);
        BackButton.Visibility = step is SContent or SUsers or SPreview ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Visibility = step is SRun or SReport ? Visibility.Collapsed : Visibility.Visible;
        NextButton.IsEnabled = true;
        NextButton.Content = step == SPreview ? "Avvia il ripristino" : App.T("Wizard.Next");
        CancelButton.Content = step == SReport ? "Torna alla Home" : App.T("Wizard.Cancel");
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        switch (_step)
        {
            case SPick: await OpenBackupAsync(); break;
            case SContent:
                if (_selectedItems.Count == 0) { Ui.ShowError("Selezionare almeno un elemento da ripristinare."); return; }
                BuildUsers();
                ShowStep(SUsers);
                break;
            case SUsers:
                ShowStep(SPreview);
                await PreviewAsync();
                break;
            case SPreview: await RunRestoreAsync(); break;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_step > SPick && _step <= SPreview) ShowStep(_step - 1);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            if (Ui.Confirm("Interrompere il ripristino? I file già ripristinati restano al loro posto e verificati; si potrà ripetere il ripristino in seguito (i file identici verranno saltati)."))
                _cts.Cancel();
            return;
        }
        MainWindow.Instance.GoHome();
    }

    // ---------------------------------------------------------------- scelta del backup

    private async void Search_Click(object sender, RoutedEventArgs e) => await SearchBackupsAsync();

    private async Task SearchBackupsAsync()
    {
        FoundList.ItemsSource = null;
        OpenStatus.Text = "Ricerca dei backup sui dischi collegati…";
        var found = await Task.Run(() =>
        {
            var list = new List<Found>();
            foreach (var (root, _, _) in WizardHelpers.DestinationDrives())
                Search(root, 0, list);
            return list;
        });
        FoundList.ItemsSource = found;
        OpenStatus.Text = found.Count == 0 ? "Nessun backup trovato automaticamente: indicare la cartella con «Sfoglia…»." : "";
        if (found.Count == 1) FoundList.SelectedIndex = 0;
    }

    private static void Search(string dir, int depth, List<Found> list)
    {
        try
        {
            if (File.Exists(Path.Combine(dir, BackupHeader.FileName)))
            {
                var h = BackupReader.ReadHeader(dir);
                list.Add(new Found(dir, $"{h.Label ?? Path.GetFileName(dir)} — {h.CreatedUtc.ToLocalTime():dd/MM/yyyy HH:mm} — {ByteFormat.Format(h.TotalBytes)}{(h.Encrypted ? " — cifrato" : "")}  ({dir})"));
                return;
            }
            if (depth >= 2) return;
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('$') || name is "System Volume Information" or "Windows" or "Program Files" or "Program Files (x86)") continue;
                Search(sub, depth + 1, list);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or MigrationException) { }
    }

    private void Found_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FoundList.SelectedItem is Found f) BackupPath.Text = f.Folder;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var f = WizardHelpers.PickFolder("Seleziona la cartella TD-Backup_… da ripristinare", BackupPath.Text);
        if (f is not null) BackupPath.Text = f;
    }

    private void BackupPath_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (InfoCard is null) return;
        var path = BackupPath.Text.Trim();
        NasPanel.Visibility = NetworkShare.IsUncPath(path) ? Visibility.Visible : Visibility.Collapsed;
        _header = null;
        InfoCard.Visibility = Visibility.Collapsed;
        try
        {
            if (path.Length == 0 || !File.Exists(Path.Combine(path, BackupHeader.FileName))) return;
            _header = BackupReader.ReadHeader(path);
            InfoText.Text = $"Backup «{_header.Label ?? "senza nome"}» del {_header.CreatedUtc.ToLocalTime():dd/MM/yyyy HH:mm}\n" +
                            $"{_header.FileCount:N0} file, {ByteFormat.Format(_header.TotalBytes)} · stato: {StatusText(_header.Status)}" +
                            $" · {(_header.Encrypted ? "cifrato" : "non cifrato")} · versione {_header.ToolVersion}";
            PasswordRow.Visibility = _header.Encrypted ? Visibility.Visible : Visibility.Collapsed;
            InfoCard.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or MigrationException)
        {
            OpenStatus.Text = Ui.Describe(ex);
        }
    }

    private static string StatusText(BackupStatus s) => s switch
    {
        BackupStatus.Completed => "completo",
        BackupStatus.CompletedWithErrors => "completo con errori",
        BackupStatus.InProgress or BackupStatus.Cancelled => "NON completato (riprenderlo sul vecchio PC)",
        _ => s.ToString(),
    };

    private void ConnectNas_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _nasConnection?.Dispose();
            _nasConnection = NetworkShare.Connect(BackupPath.Text.Trim(), NasUser.Text.Trim(), NasPassword.Password);
            NasPassword.Clear();
            BackupPath_TextChanged(this, null!);
        }
        catch (Exception ex) { Ui.ShowError(Ui.Describe(ex)); }
    }

    private async Task OpenBackupAsync()
    {
        var path = BackupPath.Text.Trim();
        if (_header is null) { Ui.ShowError("Selezionare una cartella di backup valida."); return; }
        var password = _header.Encrypted ? BackupPassword.Password : null;
        NextButton.IsEnabled = false;
        OpenStatus.Text = _header.Encrypted ? "Verifica della password e lettura del contenuto…" : "Lettura del contenuto…";
        try
        {
            _session?.Dispose();
            _session = await Task.Run(() => BackupReader.Open(path, password));
            BackupPassword.Clear();
            if (_session.IsPlanOnly)
            {
                Ui.ShowError("Questo backup non è stato completato. Riprenderlo sul vecchio computer (pulsante «Riprendi il backup» o comando td-migrate resume) prima di ripristinarlo.");
                return;
            }
            (_targets, _currentUser) = MigrationService.LocalTargetUsers();
            BuildContent();
            ShowStep(SContent);
        }
        catch (Exception ex) { Ui.ShowError(Ui.Describe(ex)); }
        finally
        {
            NextButton.IsEnabled = true;
            OpenStatus.Text = "";
        }
    }

    // ---------------------------------------------------------------- contenuto

    private void BuildContent()
    {
        var m = _session!.Manifest;
        ContentIntro.Text = $"Backup di {m.Source.MachineName} ({m.Source.OsDescription}) creato il {m.CreatedUtc.ToLocalTime():dd/MM/yyyy HH:mm}.";
        ContentPanel.Children.Clear();
        _selectedItems.Clear();
        var failedCount = m.Files.Count(f => f.Failed);
        if (failedCount > 0)
            ContentPanel.Children.Add(WizardHelpers.Box(WizardHelpers.Text($"{failedCount} file non erano stati copiati durante il backup (vedi il report del backup)."), warning: true));
        foreach (var g in m.Items.Where(i => i.FileCount > 0).GroupBy(i => i.OwnerUser ?? "Computer"))
        {
            var panel = new StackPanel { Margin = new Thickness(24, 4, 0, 8) };
            foreach (var item in g)
            {
                _selectedItems.Add(item.Id);
                var content = new StackPanel();
                content.Children.Add(WizardHelpers.Text($"{item.DisplayName} — {item.FileCount:N0} file, {Ui.Bytes(item.TotalBytes)}"));
                if (item.Note is not null) content.Children.Add(WizardHelpers.Text(item.Note, "Muted", 12));
                var cb = new CheckBox { IsChecked = true, Content = content };
                var id = item.Id;
                cb.Checked += (_, _) => { _selectedItems.Add(id); UpdateContentSummary(); };
                cb.Unchecked += (_, _) => { _selectedItems.Remove(id); UpdateContentSummary(); };
                panel.Children.Add(cb);
            }
            ContentPanel.Children.Add(new Expander { Header = WizardHelpers.Text(g.Key, null, 15, true), IsExpanded = true, Content = panel });
        }
        UpdateContentSummary();
    }

    private void UpdateContentSummary()
    {
        var items = _session!.Manifest.Items.Where(i => _selectedItems.Contains(i.Id)).ToList();
        ContentSummary.Text = $"Selezionati: {items.Sum(i => i.FileCount):N0} file, {Ui.Bytes(items.Sum(i => i.TotalBytes))}";
    }

    // ---------------------------------------------------------------- utenti

    private void BuildUsers()
    {
        UsersPanel.Children.Clear();
        _userCombos.Clear();
        var sourceUsers = _session!.Manifest.Items.Where(i => _selectedItems.Contains(i.Id))
            .Select(i => i.OwnerUser).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var suggested = MigrationService.SuggestUserMap(sourceUsers, _targets, _currentUser);
        if (sourceUsers.Count == 0)
            UsersPanel.Children.Add(WizardHelpers.Text("Gli elementi selezionati non appartengono a un utente specifico.", "Muted"));
        foreach (var su in sourceUsers)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var label = WizardHelpers.Text($"{su}  →", null, 15, true);
            label.Width = 260;
            label.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);
            var combo = new ComboBox { MinWidth = 380 };
            combo.Items.Add(new UserOption(null, "(non ripristinare questo utente)"));
            foreach (var t in _targets)
                combo.Items.Add(new UserOption(t, $"{t.UserName}{(t == _currentUser ? " (utente corrente)" : "")} — {t.ProfilePath}"));
            combo.SelectedIndex = suggested.TryGetValue(su, out var s) ? _targets.IndexOf(s) + 1 : 0;
            combo.SelectionChanged += (_, _) => UpdateAdminNotice();
            row.Children.Add(combo);
            _userCombos[su] = combo;
            UsersPanel.Children.Add(row);
        }
        UpdateAdminNotice();
    }

    private void UpdateAdminNotice()
    {
        bool needsAdmin = !Ui.IsElevated && _userCombos.Values.Any(c => c.SelectedItem is UserOption { User: { } u } && u != _currentUser);
        UsersAdminNotice.Visibility = needsAdmin ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Elevate_Click(object sender, RoutedEventArgs e) => Ui.RelaunchAsAdmin();

    private RestoreOptions BuildOptions(bool simulate)
    {
        var options = new RestoreOptions
        {
            Simulate = simulate,
            Parallelism = App.Settings.Parallelism,
            ItemIds = new HashSet<string>(_selectedItems, StringComparer.OrdinalIgnoreCase),
            ConflictPolicy = PolicySkip.IsChecked == true ? ConflictPolicy.Skip
                : PolicyNewer.IsChecked == true ? ConflictPolicy.ReplaceIfNewer
                : PolicyReplace.IsChecked == true ? ConflictPolicy.ReplaceKeepOld
                : ConflictPolicy.KeepBoth,
        };
        foreach (var (src, combo) in _userCombos)
            if (combo.SelectedItem is UserOption { User: { } u }) options.UserMap[src] = u;
        return options;
    }

    // ---------------------------------------------------------------- anteprima

    private async Task PreviewAsync()
    {
        PreviewPanel.Children.Clear();
        PreviewBar.Visibility = Visibility.Visible;
        NextButton.IsEnabled = false;
        PreviewStatus.Text = "Calcolo delle destinazioni e dei conflitti…";
        try
        {
            var options = BuildOptions(simulate: true);
            var session = _session!;
            var plan = await Task.Run(() => new Restorer(new MigrationLog()).Plan(session, options));
            var conflicts = plan.Files.Count(f => f.Detail is not null);
            var problems = plan.Plans.Where(p => p.Problem is not null).ToList();
            PreviewStatus.Text = "Nessun file è stato ancora scritto. Controllare e avviare.";
            PreviewPanel.Children.Add(WizardHelpers.Heading("Riepilogo"));
            PreviewPanel.Children.Add(WizardHelpers.Text($"{plan.Files.Count(f => f.Outcome == RestoreOutcome.Planned):N0} file da ripristinare ({Ui.Bytes(plan.RequiredBytes ?? 0)})."));
            if (conflicts > 0)
                PreviewPanel.Children.Add(WizardHelpers.Text($"{conflicts:N0} file esistono già sul nuovo PC: verranno confrontati e gestiti senza eliminare nulla.", "Warn"));
            PreviewPanel.Children.Add(WizardHelpers.Heading("Destinazioni"));
            foreach (var p in plan.Plans.Where(p => p.Item.FileCount > 0))
                PreviewPanel.Children.Add(WizardHelpers.Text($"{p.Item.DisplayName}{(p.Item.OwnerUser is null ? "" : $" ({p.Item.OwnerUser})")} → {p.TargetRoot ?? p.Problem}",
                    p.Problem is not null ? "Danger" : p.Redirected ? "Warn" : null));
            if (plan.ManualActions.Count > 0)
            {
                PreviewPanel.Children.Add(WizardHelpers.Heading("Operazioni manuali da fare dopo"));
                foreach (var a in plan.ManualActions.Distinct()) PreviewPanel.Children.Add(WizardHelpers.Text("• " + a));
            }
            if (problems.Count > 0)
                PreviewPanel.Children.Add(WizardHelpers.Box(WizardHelpers.Text($"{problems.Count} elementi non verranno ripristinati (utente non associato o destinazione non valida)."), warning: true));
            NextButton.IsEnabled = plan.Files.Any(f => f.Outcome == RestoreOutcome.Planned);
        }
        catch (Exception ex)
        {
            Ui.ShowError(Ui.Describe(ex));
            ShowStep(SUsers);
        }
        finally { PreviewBar.Visibility = Visibility.Collapsed; }
    }

    // ---------------------------------------------------------------- ripristino

    private async Task RunRestoreAsync()
    {
        var options = BuildOptions(simulate: false);
        App.Settings.ConflictPolicy = options.ConflictPolicy;
        App.Settings.Save();
        ShowStep(SRun);
        CancelButton.Content = "Interrompi";
        _log.Clear();
        _cts = new CancellationTokenSource();
        using var log = new MigrationLog(_service.NewLogPath("ripristino"));
        log.EntryAdded += entry =>
        {
            if (entry.Level == LogLevel.Info) return;
            Dispatcher.BeginInvoke(() =>
            {
                _log.Add($"{entry.Time:HH:mm:ss} {(entry.Level == LogLevel.Error ? "ERRORE" : "Avviso")}: {entry.Message}");
                if (_log.Count > 1000) _log.RemoveAt(0);
            });
        };
        var progress = new Progress<ProgressInfo>(p =>
        {
            RunBar.Value = p.Percent;
            RunFiles.Text = $"{p.FilesDone:N0} / {p.FilesTotal:N0}";
            RunBytes.Text = $"{Ui.Bytes(p.BytesDone)} / {Ui.Bytes(p.BytesTotal)}";
            RunSpeed.Text = p.BytesPerSecond > 0 ? $"{Ui.Bytes((long)p.BytesPerSecond)}/s" : "—";
            RunEta.Text = Ui.Eta(p.Remaining);
            RunCurrent.Text = p.CurrentFile ?? "";
        });
        try
        {
            var ct = _cts.Token;
            var session = _session!;
            _lastRun = await Task.Run(() => _service.RestoreAsync(session, options, log, progress, ct), ct);
            ShowStep(SReport);
            var r = _lastRun.Result;
            ReportTitle.Text = "Ripristino terminato";
            ReportOutcome.Text = _lastRun.Report.Outcome;
            ReportOutcome.SetResourceReference(TextBlock.ForegroundProperty, _lastRun.Report.OutcomeLevel switch { "error" => "Danger", "warn" => "Warn", _ => "Ok" });
            ReportDetails.Text = $"Ripristinati {r.Count(RestoreOutcome.Restored):N0} · rinominati per conflitto {r.Count(RestoreOutcome.RestoredRenamed):N0} · " +
                                 $"già identici {r.Count(RestoreOutcome.Identical):N0} · lasciati invariati {r.Count(RestoreOutcome.SkippedConflict):N0} · " +
                                 $"errori {r.Count(RestoreOutcome.Failed):N0} · durata {r.Duration:hh\\:mm\\:ss}" +
                                 (_lastRun.ReportPath is null ? "" : $"\nReport salvato in: {_lastRun.ReportPath}");
            OpenReportButton.Visibility = _lastRun.ReportPath is null ? Visibility.Collapsed : Visibility.Visible;
            ManualPanel.Children.Clear();
            if (_lastRun.Report.ManualActions.Count > 0)
            {
                ManualPanel.Children.Add(WizardHelpers.Heading("Da completare"));
                foreach (var a in _lastRun.Report.ManualActions) ManualPanel.Children.Add(WizardHelpers.Text("• " + a));
            }
        }
        catch (Exception ex)
        {
            ShowStep(SReport);
            ReportTitle.Text = ex is OperationCanceledException ? "Ripristino interrotto" : "Ripristino non completato";
            ReportOutcome.Text = Ui.Describe(ex);
            ReportOutcome.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
            ReportDetails.Text = "I file già ripristinati sono verificati e restano al loro posto. Ripetendo il ripristino i file identici vengono saltati automaticamente.";
            OpenReportButton.Visibility = Visibility.Collapsed;
        }
        finally { _cts = null; }
    }

    private void OpenReport_Click(object sender, RoutedEventArgs e) => Ui.OpenPath(_lastRun?.ReportPath);
}
