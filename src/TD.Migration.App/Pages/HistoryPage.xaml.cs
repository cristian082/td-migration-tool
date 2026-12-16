using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TD.Migration.Reporting;

namespace TD.Migration.App.Pages;

public partial class HistoryPage : UserControl
{
    private readonly HistoryStore _store = new();

    public HistoryPage()
    {
        InitializeComponent();
        List.ItemsSource = _store.Load();
    }

    private void OpenSelected()
    {
        if (List.SelectedItem is HistoryStore.Entry { ReportPath: { } p } && File.Exists(p)) Ui.OpenPath(p);
        else if (List.SelectedItem is not null) Ui.ShowError("Il report di questa operazione non è più disponibile (era sul disco di backup o è stato spostato).");
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e) => OpenSelected();
    private void Open_Click(object sender, RoutedEventArgs e) => OpenSelected();

    private void Logs_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(_store.Folder, "logs");
        Directory.CreateDirectory(dir);
        Ui.OpenPath(dir);
    }
}
