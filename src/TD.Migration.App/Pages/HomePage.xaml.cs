using System.Windows;
using System.Windows.Controls;

namespace TD.Migration.App.Pages;

public partial class HomePage : UserControl
{
    public HomePage() => InitializeComponent();

    private static void Go(UserControl page, string titleKey) => MainWindow.Instance.Navigate(page, App.T(titleKey));

    private void Transfer_Click(object sender, RoutedEventArgs e) => Go(new BackupWizard(BackupPurpose.Transfer), "Home.Transfer");
    private void Receive_Click(object sender, RoutedEventArgs e) => Go(new RestoreWizard(), "Home.Receive");
    private void Backup_Click(object sender, RoutedEventArgs e) => Go(new BackupWizard(BackupPurpose.Backup), "Home.Backup");
    private void Restore_Click(object sender, RoutedEventArgs e) => Go(new RestoreWizard(), "Home.Restore");
    private void Recover_Click(object sender, RoutedEventArgs e) => Go(new BackupWizard(BackupPurpose.RecoverOfflineDisk), "Home.Recover");
    private void Analyze_Click(object sender, RoutedEventArgs e) => Go(new AnalyzePage(), "Home.Analyze");
    private void History_Click(object sender, RoutedEventArgs e) => Go(new HistoryPage(), "Home.History");
    private void Settings_Click(object sender, RoutedEventArgs e) => Go(new SettingsPage(), "Home.Settings");
}
