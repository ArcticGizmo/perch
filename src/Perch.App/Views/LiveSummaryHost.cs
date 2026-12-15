using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Perch.Avalonia.Theming;

namespace Perch.Avalonia.Views;

/// <summary>
/// The live Summary plus a real search box, laid over the slot the owner-drawn view leaves for it in the "What's
/// using it now" heading row, so the box scrolls with the page and sits beside the list it filters. Typing filters the
/// applications and processes as you go; Esc clears.
/// </summary>
internal sealed class LiveSummaryHost : Panel
{
    public LiveSummaryView View { get; }
    public TextBox Search { get; }

    public LiveSummaryHost(LiveSummaryView view)
    {
        View = view;
        Search = new TextBox
        {
            PlaceholderText = "Search processes, commands or PIDs",
            FontSize = 12,
            Padding = new Thickness(8, 4),
            MinHeight = 0,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Palette.SurfaceSunkenBrush,
            BorderBrush = Palette.BorderBrush,
        };
        Search.TextChanged += (_, _) => View.Filter = Search.Text;
        Search.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || string.IsNullOrEmpty(Search.Text)) return;
            Search.Text = "";
            e.Handled = true;
        };
        Children.Add(view);
        Children.Add(Search);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        View.Measure(availableSize);
        var slot = View.SearchSlot;
        Search.Measure(new Size(slot.Width, slot.Height));
        return View.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        View.Arrange(new Rect(finalSize));
        // The view's slot is in its own coordinates, which are ours: it fills the host.
        var slot = View.SearchSlot;
        Search.IsVisible = slot.Width >= 120;
        Search.Arrange(slot.Width >= 120 ? slot : default);
        return finalSize;
    }
}
