using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using TD.Migration.App.Pages;
using TD.Migration.Core;

namespace TD.Migration.App;

/// <summary>Una pagina che sta eseguendo un'operazione e non va abbandonata senza conferma.</summary>
public interface IBusyPage
{
    bool IsBusy { get; }
}

public partial class MainWindow : Window
{
    public static MainWindow Instance { get; private set; } = null!;

    public MainWindow()
    {
        InitializeComponent();
        Instance = this;
        VersionText.Text = $"{AppInfo.ProductName} {AppInfo.Version} · nessuna telemetria · funziona offline";
        AdminBadge.Visibility = Ui.IsElevated ? Visibility.Visible : Visibility.Collapsed;
        GoHome();
    }

    public void Navigate(UserControl page, string title)
    {
        if (Host.Content is IBusyPage { IsBusy: true }
            && !Ui.Confirm("È in corso un'operazione. Uscendo verrà annullata (i dati originali restano intatti). Continuare?"))
            return;
        Host.Content = page;
        PageTitle.Text = title;
        HomeButton.Visibility = page is HomePage ? Visibility.Collapsed : Visibility.Visible;
    }

    public void GoHome() => Navigate(new HomePage(), "");

    private void Home_Click(object sender, RoutedEventArgs e) => GoHome();

    private void Site_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        Ui.OpenPath(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (Host.Content is IBusyPage { IsBusy: true }
            && !Ui.Confirm("È in corso un'operazione. Chiudendo verrà interrotta: potrà essere ripresa in seguito. Chiudere?"))
            e.Cancel = true;
    }
}
