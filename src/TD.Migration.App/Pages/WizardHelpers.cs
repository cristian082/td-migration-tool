using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TD.Migration.Core;

namespace TD.Migration.App.Pages;

internal static class WizardHelpers
{
    /// <summary>Disegna la barra dei passaggi della procedura guidata.</summary>
    public static void BuildSteps(WrapPanel bar, IReadOnlyList<string> names, int current)
    {
        bar.Children.Clear();
        for (int i = 0; i < names.Count; i++)
        {
            bool done = i < current, active = i == current;
            var border = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(0, 0, 6, 6),
            };
            border.SetResourceReference(Border.BackgroundProperty, active ? "Accent" : done ? "InfoBg" : "Surface2");
            var text = new TextBlock { Text = $"{i + 1}. {names[i]}", FontSize = 12 };
            text.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentFg" : done ? "Fg" : "Muted");
            if (active) text.FontWeight = FontWeights.SemiBold;
            border.Child = text;
            bar.Children.Add(border);
        }
    }

    public static TextBlock Text(string text, string? brush = null, double size = 14, bool bold = false, Thickness? margin = null)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Margin = margin ?? new Thickness(0, 2, 0, 2) };
        if (bold) t.FontWeight = FontWeights.SemiBold;
        if (brush is not null) t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    public static TextBlock Heading(string text) => Text(text, null, 16, true, new Thickness(0, 12, 0, 4));

    public static Border Box(UIElement child, bool warning = false) => new()
    {
        Child = child,
        Style = (Style)Application.Current.FindResource(warning ? "WarnBox" : "InfoBox"),
    };

    /// <summary>Unità adatte come destinazione: rimovibili, fisse non di sistema, di rete.</summary>
    public static IEnumerable<(string Root, string Label, long Free)> DestinationDrives()
    {
        var sys = Path.GetPathRoot(Environment.SystemDirectory);
        foreach (var d in DriveInfo.GetDrives())
        {
            (string, string, long)? entry = null;
            try
            {
                if (!d.IsReady || d.DriveType is DriveType.CDRom or DriveType.Ram or DriveType.NoRootDirectory) continue;
                if (string.Equals(d.RootDirectory.FullName, sys, StringComparison.OrdinalIgnoreCase)) continue;
                var kind = d.DriveType switch { DriveType.Removable => "USB", DriveType.Network => "Rete", _ => "Disco" };
                var name = string.IsNullOrWhiteSpace(d.VolumeLabel) ? kind : d.VolumeLabel;
                entry = (d.RootDirectory.FullName, $"{d.Name.TrimEnd('\\')} {name} — {ByteFormat.Format(d.AvailableFreeSpace)} liberi", d.AvailableFreeSpace);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (entry is { } e) yield return e;
        }
    }

    public static string? PickFolder(string title, string? initial = null)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrEmpty(initial) && Directory.Exists(initial)) dlg.InitialDirectory = initial;
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    public static string Truncate(string? s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s ?? "" : "…" + s[^(max - 1)..];
}
