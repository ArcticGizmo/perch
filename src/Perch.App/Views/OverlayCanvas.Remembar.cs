using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Perch.Avalonia.Rendering;
using Perch.Avalonia.Theming;
using Perch.Data.Remembar;
using Perch.Theming;

namespace Perch.Avalonia.Views;

/// <summary>
/// The overlay's Remembar strip: Remembar's logo, then the controls of Remembar's own floating strip lying flat (the
/// three counters, a divider, then a note with a pencil and a plus side by side at the right, where the overlay keeps
/// its "+" buttons), so it reads as that strip docked into the panel. The icons are sized off the row height. Overdue (alarm clock) and coming up (calendar) fill their pill in red and amber when there's something in
/// them; later (inbox) is never alarming; a zero goes quiet.
///
/// <para>A click on the counters opens Remembar's Tasks window, the note opens Notes with a new note, the plus opens
/// quick add. The actions go to Remembar over its control pipe (<see cref="RemembarPipe"/>); the canvas only raises
/// events. While Remembar isn't running the line says so and has no buttons. A one-line strip (like GitHub alerts):
/// its height comes from the font's line height (the Hypertree line metric), shared by measure and paint.</para>
/// </summary>
public sealed partial class OverlayCanvas
{
    private enum RemembarPart { None, Body, Note, Add }

    private bool _remembarEnabled;
    private RemembarStatus _remembar = RemembarStatus.Empty;
    private RemembarFeed _remembarFeed = RemembarFeed.Off;
    private RemembarPart _hoveredRemembar;
    private Rect _remembarRect, _remembarNoteRect, _remembarAddRect;

    /// <summary>The counters were clicked: open Remembar's Tasks window.</summary>
    public event Action? RemembarOpenRequested;

    /// <summary>The plus: open Remembar's quick add.</summary>
    public event Action? RemembarQuickAddRequested;

    /// <summary>The note: open Remembar's Notes with a new note.</summary>
    public event Action? RemembarNoteRequested;

    private bool RemembarStripVisible => _remembarEnabled;
    private double RemembarStripHeight => RemembarStripVisible ? HypertreeLineHeight + 12 : 0;

    /// <summary>Show/hide the strip (the "Remembar" setting). Changes the panel height, so relayout.</summary>
    public void SetShowRemembar(bool enabled)
    {
        if (_remembarEnabled == enabled) return;
        _remembarEnabled = enabled;
        RemeasurePanel();
    }

    /// <summary>Replaces the strip's contents (UI thread). One line whatever the state, so only a repaint.</summary>
    internal void SetRemembar(RemembarStatus status, RemembarFeed feed)
    {
        _remembar = status;
        _remembarFeed = feed;
        if (RemembarStripVisible) InvalidateVisual();
    }

    private RemembarPart HitTestRemembar(Point p)
    {
        if (!ShowFullPanel || !RemembarStripVisible || !_remembarRect.Contains(p)) return RemembarPart.None;
        if (_remembarNoteRect.Width > 0 && _remembarNoteRect.Contains(p)) return RemembarPart.Note;
        if (_remembarAddRect.Width > 0 && _remembarAddRect.Contains(p)) return RemembarPart.Add;
        return _remembarFeed == RemembarFeed.Live ? RemembarPart.Body : RemembarPart.None;
    }

    // Hover state for the pointer at p; true when over one of the strip's controls (it takes the hand cursor).
    private bool UpdateRemembarHover(Point p)
    {
        var part = HitTestRemembar(p);
        if (part != _hoveredRemembar) { _hoveredRemembar = part; InvalidateVisual(); }
        return part != RemembarPart.None;
    }

    private bool RouteRemembarClick(Point p)
    {
        switch (HitTestRemembar(p))
        {
            case RemembarPart.Note: RemembarNoteRequested?.Invoke(); return true;
            case RemembarPart.Add: RemembarQuickAddRequested?.Invoke(); return true;
            case RemembarPart.Body: RemembarOpenRequested?.Invoke(); return true;
            default: return false;
        }
    }

    private void DrawRemembarStrip(DrawingContext ctx, double width, double top)
    {
        double h = RemembarStripHeight;
        double midY = top + h / 2;
        double right = width - (HorizPad - 4);
        _remembarRect = new Rect(0, top, width, h);
        _remembarNoteRect = _remembarAddRect = default;

        // Everything is sized off the row's height (itself the font's line height plus padding), so the icons fill the
        // line rather than floating small in it, and grow with it.
        double logo = h - 10;
        DrawRemembarLogo(ctx, HorizPad + logo / 2 - 1, midY, logo);

        if (_remembarFeed != RemembarFeed.Live)
        {
            double textX = HorizPad + 22, textRight = width - HorizPad;
            var name = OverlayDraw.Text("Remembar", HyperRowSize, MutedBrush);
            OverlayDraw.TextLeftMid(ctx, name, textX, midY);
            string detail = _remembarFeed == RemembarFeed.NotRunning ? "not running" : "connecting…";
            var detailFt = OverlayDraw.Text(detail, HyperMetaSize, MutedBrush);
            if (textRight - detailFt.Width > textX + name.Width + 12)
                OverlayDraw.TextLeftMid(ctx, detailFt, textRight - detailFt.Width, midY);
            return;
        }

        // The two buttons sit together at the right, the note just before the +, behind a divider.
        double box = h - 6;
        _remembarAddRect = new Rect(right - box, midY - box / 2, box, box);
        _remembarNoteRect = new Rect(_remembarAddRect.Left - box - 1, midY - box / 2, box, box);

        // The counters (and the hover wash that says "click opens Tasks") fill the space from the logo to the divider.
        double countersLeft = HorizPad + logo + 2, countersRight = _remembarNoteRect.Left - 5;
        if (_hoveredRemembar == RemembarPart.Body)
            OverlayDraw.Panel(ctx, new Rect(countersLeft, top + 3, Math.Max(0, countersRight - countersLeft), h - 6), FeedHoverBrush, null, 6);

        DrawRemembarButton(ctx, _remembarNoteRect, RemembarNoteIcon, _hoveredRemembar == RemembarPart.Note);
        DrawRemembarButton(ctx, _remembarAddRect, RemembarAddIcon, _hoveredRemembar == RemembarPart.Add);

        var divider = OverlayDraw.Pen(Palette.SeparatorBrush, 1);
        ctx.DrawLine(divider, new Point(countersRight + 2.5, top + 6), new Point(countersRight + 2.5, top + h - 6));

        double slot = Math.Max(0, (countersRight - countersLeft) / 3), pillH = h - 6;
        DrawRemembarCounter(ctx, countersLeft + slot * 0.5, midY, pillH, RemembarOverdueIcon, _remembar.Overdue, Palette.Active.StatusError);
        DrawRemembarCounter(ctx, countersLeft + slot * 1.5, midY, pillH, RemembarUpcomingIcon, _remembar.Upcoming, Palette.Active.StatusAwaiting);
        DrawRemembarCounter(ctx, countersLeft + slot * 2.5, midY, pillH, RemembarLaterIcon, _remembar.Later, null);
    }

    // One counter, centred on cx: an icon and its count in one pill, so the colour says they belong together. Overdue
    // and coming up (an alarm colour) fill the pill when there's something in them; later fills it with a quiet
    // sunken tone; at zero the whole counter goes faint rather than shouting.
    private static void DrawRemembarCounter(DrawingContext ctx, double cx, double midY, double pillH, Geometry icon, int n, Rgb? alarm)
    {
        const double gap = 3.5;
        double iconSize = (pillH - 6) * 0.9;
        IBrush ink;
        IBrush? fill = null;
        if (n > 0 && alarm is { } a)
        {
            fill = OverlayDraw.Brush(a.ToColor());
            ink = OverlayDraw.Brush(Contrast.BestForeground(a).ToColor());
        }
        else if (n > 0)
        {
            fill = Palette.SurfaceSunkenBrush;
            ink = FgBrush;
        }
        else ink = MutedBrush;

        var count = OverlayDraw.Text(n > 99 ? "99+" : n.ToString(), 11.5, ink, FontWeight.SemiBold);
        pillH = Math.Max(pillH, count.Height + 3);   // never shorter than the count's line, whatever the row
        double w = iconSize + gap + count.Width;
        var pill = new Rect(cx - w / 2 - 6, midY - pillH / 2, w + 12.5, pillH);

        using (n == 0 ? ctx.PushOpacity(0.55) : default(DrawingContext.PushedState?))
        {
            if (fill is not null) OverlayDraw.Panel(ctx, pill, fill, null, pillH / 2);
            double iconLeft = pill.Left + 6;
            IBrush iconInk = n > 0 && alarm is null ? MutedBrush : ink;
            DrawRemembarIcon(ctx, icon, iconLeft + iconSize / 2, midY, iconSize, iconInk);
            OverlayDraw.TextLeftMid(ctx, count, iconLeft + iconSize + gap, midY);
        }
    }

    // The note and plus: a muted icon in a small square that lights up under the pointer.
    private static void DrawRemembarButton(DrawingContext ctx, Rect box, Geometry icon, bool hovered)
    {
        if (hovered) OverlayDraw.Panel(ctx, box, FeedHoverBrush, null, 5);
        DrawRemembarIcon(ctx, icon, box.Center.X, box.Center.Y, (box.Height - 6) * 0.9, hovered ? Palette.AccentBrush : MutedBrush);
    }

    // A Material Design icon (24-unit grid, as Remembar draws them) centred on (cx, cy) at size×size.
    private static void DrawRemembarIcon(DrawingContext ctx, Geometry icon, double cx, double cy, double size, IBrush brush)
    {
        double scale = size / 24;
        var m = Matrix.CreateTranslation(-12, -12) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(cx, cy);
        using (ctx.PushTransform(m))
            ctx.DrawGeometry(brush, null, icon);
    }

    // Remembar's own logo (its icon.png), centred on (cx, cy). Loaded once; a missing asset just leaves a gap.
    private static readonly Lazy<Bitmap?> RemembarLogo = new(() =>
    {
        try { return new Bitmap(AssetLoader.Open(new Uri("avares://perch/Assets/remembar.png"))); }
        catch { return null; }
    });

    internal static void DrawRemembarLogo(DrawingContext ctx, double cx, double cy, double size)
    {
        if (RemembarLogo.Value is { } logo)
            ctx.DrawImage(logo, new Rect(cx - size / 2, cy - size / 2, size, size));
    }

    // Remembar's strip icons, verbatim from its Views/Ui Icons (Material Design paths), parsed once.
    private static readonly Geometry RemembarOverdueIcon = Geometry.Parse(
        "M22 5.72l-4.6-3.86-1.29 1.53 4.6 3.86L22 5.72zM7.88 3.39L6.6 1.86 2 5.71l1.29 1.53 4.59-3.85zM12.5 8H11v6l4.75 2.85.75-1.23-4-2.37V8zM12 4c-4.97 0-9 4.03-9 9s4.02 9 9 9c4.97 0 9-4.03 9-9s-4.03-9-9-9zm0 16c-3.87 0-7-3.13-7-7s3.13-7 7-7 7 3.13 7 7-3.13 7-7 7z");
    private static readonly Geometry RemembarUpcomingIcon = Geometry.Parse(
        "M19 4h-1V2h-2v2H8V2H6v2H5c-1.11 0-1.99.9-1.99 2L3 20c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zm0 16H5V10h14v10zM9 14H7v-2h2v2zm4 0h-2v-2h2v2zm4 0h-2v-2h2v2zm-8 4H7v-2h2v2zm4 0h-2v-2h2v2zm4 0h-2v-2h2v2z");
    private static readonly Geometry RemembarLaterIcon = Geometry.Parse(
        "M19 3H4.99c-1.11 0-1.98.89-1.98 2L3 19c0 1.1.88 2 1.99 2H19c1.1 0 2-.9 2-2V5c0-1.11-.9-2-2-2zm0 12h-4c0 1.66-1.35 3-3 3s-3-1.35-3-3H4.99V5H19v10z");
    private static readonly Geometry RemembarNoteIcon = Geometry.Parse(
        "M18.13 12L19.39 10.74C19.83 10.3 20.39 10.06 21 10V9L15 3H5C3.89 3 3 3.89 3 5V19C3 20.1 3.89 21 5 21H11V19.13L11.13 19H5V5H12V12H18.13M14 4.5L19.5 10H14V4.5M19.13 13.83L21.17 15.87L15.04 22H13V19.96L19.13 13.83M22.85 14.19L21.87 15.17L19.83 13.13L20.81 12.15C21 11.95 21.33 11.95 21.53 12.15L22.85 13.47C23.05 13.67 23.05 14 22.85 14.19Z");
    private static readonly Geometry RemembarAddIcon = Geometry.Parse("M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z");

    // The dwell tooltip: what the hovered part does, or the counts in words with the first few tasks of each.
    private void ShowRemembarTooltip()
    {
        if (!RemembarStripVisible || _remembarRect.Width <= 0) return;
        var lines = new List<OverlayTooltip.Line>();
        Rect anchor = _remembarRect;
        switch (_hoveredRemembar)
        {
            case RemembarPart.Note:
                lines.Add(new("New note", OverlayTooltip.FgColor, true));
                lines.Add(new("Opens Remembar's notes", OverlayTooltip.MutedColor, false));
                anchor = _remembarNoteRect.Translate(new Vector(-110, 0));
                break;
            case RemembarPart.Add:
                lines.Add(new("Quick add", OverlayTooltip.FgColor, true));
                lines.Add(new("A task, due dates in plain English", OverlayTooltip.MutedColor, false));
                anchor = _remembarAddRect.Translate(new Vector(-110, 0));
                break;
            case RemembarPart.Body:
                AddRemembarBucketLines(lines, "overdue", _remembar.Overdue, Palette.Red);
                AddRemembarBucketLines(lines, "coming up", _remembar.Upcoming, Palette.Yellow);
                lines.Add(new($"{_remembar.Later} later", _remembar.Later > 0 ? OverlayTooltip.FgColor : OverlayTooltip.MutedColor, true));
                if (_remembar.Doing > 0) lines.Add(new($"{_remembar.Doing} in progress", OverlayTooltip.MutedColor, false));
                lines.Add(new("Click to see your tasks", OverlayTooltip.MutedColor, false));
                break;
            default:
                return;
        }
        Tooltip().ShowLines(lines, ToScreen(anchor.Left + (anchor == _remembarRect ? HorizPad : 0), anchor.Bottom + 4));
    }

    private void AddRemembarBucketLines(List<OverlayTooltip.Line> lines, string label, int n, Color color)
    {
        lines.Add(new($"{n} {label}", n > 0 ? color : OverlayTooltip.MutedColor, true));
        string bucket = label == "overdue" ? "overdue" : "upcoming";
        int shown = 0;
        foreach (var t in _remembar.Tasks)
        {
            if (t.Bucket != bucket) continue;
            if (shown == 3) { lines.Add(new($"  … and {n - shown} more", OverlayTooltip.MutedColor, false)); break; }
            string due = t.DueText is { Length: > 0 } d ? $"  ·  {d}" : "";
            lines.Add(new($"  {OverlayDraw.Truncate(t.Title, 11, 220)}{due}", OverlayTooltip.MutedColor, false));
            shown++;
        }
    }
}
