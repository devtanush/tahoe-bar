using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TahoeBar;

public partial class TrayMenu : UserControl
{
    internal event Action<TrayEntry, bool>? EntrySelected;
    internal event Action? WindowsTrayRequested;
    internal event Action? AppMenuBackRequested;
    internal event Action<TrayCommand>? AppCommandSelected;

    public TrayMenu() => InitializeComponent();

    internal void PrepareMaterial(FrameworkElement anchor)
    {
        Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = DesiredSize;
        var top = anchor.PointToScreen(new Point(anchor.ActualWidth - size.Width + 14, anchor.ActualHeight + 7));
        var bottom = anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight + size.Height - 5));
        MenuSurface.Background = MenuBackdrop.Create(new Rect(top, bottom), out bool light) ?? AmbientMaterial.MenuBrush(this);
        AmbientMaterial.ApplyForegroundPalette(this, light);
    }

    internal void SetSnapshot(TraySnapshot snapshot)
    {
        TrayGridView.Visibility = Visibility.Visible;
        AppMenuView.Visibility = Visibility.Collapsed;
        var apps = snapshot.Entries.Where(entry => !entry.IsSystem).ToArray();
        var system = snapshot.Entries.Where(entry => entry.IsSystem).ToArray();
        AppIcons.ItemsSource = apps;
        SystemIcons.ItemsSource = system;
        SystemHeading.Visibility = system.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WindowsOverflowButton.Visibility = snapshot.HasOverflow ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = "Windows is not currently exposing any tray icons.";
        StatusText.Visibility = snapshot.Entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ShowAppMenu(string title, IReadOnlyList<TrayCommand> commands, string? status = null)
    {
        TrayGridView.Visibility = Visibility.Collapsed;
        AppMenuView.Visibility = Visibility.Visible;
        AppMenuTitle.Text = title;
        AppCommands.ItemsSource = commands;
        AppMenuStatus.Text = status ?? (commands.Count == 0 ? "The app has no accessible notification menu." : "");
        AppMenuStatus.Visibility = string.IsNullOrEmpty(AppMenuStatus.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnAppMenuBack(object sender, RoutedEventArgs e) => AppMenuBackRequested?.Invoke();

    private void OnAppCommand(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TrayCommand command }) AppCommandSelected?.Invoke(command);
    }

    internal void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }

    private void OnTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TrayEntry entry })
            EntrySelected?.Invoke(entry, false);
    }

    private void OnTileRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button { DataContext: TrayEntry entry })
        {
            e.Handled = true;
            EntrySelected?.Invoke(entry, true);
        }
    }

    private void OnOpenWindowsTray(object sender, RoutedEventArgs e)
        => WindowsTrayRequested?.Invoke();
}
