#if DEBUG
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Perch.Avalonia.Theming;

namespace Perch.Avalonia.Windows;

/// <summary>
/// The Debug page: developer actions that only debug builds offer. It sits at the bottom of the nav, apart
/// from the real pages, and is tinted with the theme's warning hue so it's obvious that it exists and that
/// it isn't a user setting. Put new debug-only actions here rather than in menus. The whole file compiles
/// away in a release build.
/// </summary>
internal sealed partial class SettingsWindow
{
    private const string DebugKey = "debug";

    // The tint layer behind the Debug nav button. It's a separate element with an opacity, not a blended
    // brush, so it keeps using the cached Palette.WarnBrush. A theme swap recolours that brush in place, so
    // the tint follows the theme without this window having to restyle anything.
    private Border? _debugNavTint;

    private void AddDebugPage(StackPanel nav)
    {
        AddPage(nav, DebugKey, "Debug", BuildDebugPage);

        // AddNavItem appended a plain nav button. Move it into a host that paints the tint behind it, set a
        // little apart from the real pages.
        var (_, item) = _navItems[^1];
        nav.Children.Remove(item);
        _debugNavTint = new Border { Background = Palette.WarnBrush, IsHitTestVisible = false };
        nav.Children.Add(new Panel
        {
            Margin = new Thickness(0, 16, 0, 8),
            Children = { _debugNavTint, item },
        });
        StyleDebugNavItem(item, selected: false);
    }

    // The button stays transparent so the tint shows through. Selection deepens the tint and brightens the
    // text. The warning-coloured left edge is always on, which marks the item even when it's not selected.
    // Unselected text is FgBrush rather than the other items' muted text, so it keeps its contrast on the tint.
    private void StyleDebugNavItem(Button item, bool selected)
    {
        if (_debugNavTint is { } tint) tint.Opacity = selected ? 0.30 : 0.16;
        item.Background = Brushes.Transparent;
        item.Foreground = selected ? Palette.TitleBrush : Palette.FgBrush;
        item.BorderBrush = Palette.WarnBrush;
    }

    private void BuildDebugPage(StackPanel page)
    {
        page.Children.Add(SettingsUi.SectionTitle("Debug"));
        page.Children.Add(SettingsUi.BodyText(
            "Developer actions for testing. Only debug builds have this page."));

        // Docked mode's recovery when explorer.exe restarts (OverlayCanvas.OnShellRestarted). Only where the
        // OS can reserve the edge at all.
        if (PlatformServices.EdgeReservation.IsSupported)
        {
            page.Children.Add(SettingsUi.Separator());
            page.Children.Add(SettingsUi.SectionTitle("Docked mode"));
            var row = SettingsUi.ButtonRow();
            var restart = SettingsUi.FlatButton("Restart explorer.exe");
            restart.HorizontalAlignment = HorizontalAlignment.Left;
            restart.Click += (_, _) => PlatformServices.EdgeReservation.RestartShell();
            row.Children.Add(restart);
            page.Children.Add(row);
            page.Children.Add(SettingsUi.BodyText(
                "Ends the explorer.exe that owns the taskbar, the way a crash would, to test that the docked " +
                "column takes its space back. Windows normally starts a new one; if no taskbar is back after " +
                "about 8 seconds, Perch starts it. The taskbar disappears for a few seconds, and File Explorer " +
                "windows in the same process close. See docs/docked-explorer-restart-testing.md."));
        }
    }
}
#endif
