namespace Companion.Launcher.Windows;

/// <summary>
/// The sidebar's page list (0.12.1). A game with many pages must never push a link under the version line and
/// "Check for updates" at the foot. When the links do not fit they first tighten (42 px down to 32), then the list
/// scrolls with the mouse wheel behind a thin themed thumb, never system scrollbars, which are light and, beside a 218 px
/// link, brought a horizontal bar that hid the last link. The focused or current page's link is always scrolled into view.
/// </summary>
public sealed partial class LauncherForm
{
    private static int RailLinkHeight => Px(42);
    private static int RailLinkCompact => Px(32);
    private Panel? railViewport;
    private Panel? railThumb;
    private Panel? railEdge;

    private static Color Blend(Color a, Color b, float amount) => Color.FromArgb(
        (int)(a.R + (b.R - a.R) * amount), (int)(a.G + (b.G - a.G) * amount), (int)(a.B + (b.B - a.B) * amount));
    private int railOffset;

    /// <summary>Puts the page list in a clipping viewport above the footer. Call once, before links are added.</summary>
    private Control BuildRailViewport()
    {
        navigation.Dock = DockStyle.None;
        navigation.AutoScroll = false;
        navigation.AutoSize = true;
        navigation.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        navigation.Location = Point.Empty;
        railViewport = new Panel { Name = "rail.pages", Dock = DockStyle.Fill, BackColor = palette.Rail, Margin = Padding.Empty, Padding = Padding.Empty };
        railThumb = new Panel { Name = "rail.scroll", Width = Px(3), BackColor = Blend(palette.Rail, palette.Muted, .55f), Visible = false };
        railEdge = new Panel { Name = "rail.edge", Height = Px(1), Dock = DockStyle.Bottom, BackColor = palette.Line, Visible = false };
        railViewport.Controls.Add(railThumb);
        railViewport.Controls.Add(railEdge);
        railViewport.Controls.Add(navigation);
        railThumb.BringToFront();
        railEdge.BringToFront();
        railViewport.Resize += (_, _) => FitRail();
        navigation.SizeChanged += (_, _) => PlaceRail();
        railViewport.MouseWheel += RailWheel;
        navigation.MouseWheel += RailWheel;
        navigation.ControlAdded += (_, args) =>
        {
            args.Control!.MouseWheel += RailWheel;
            if (args.Control is RailButton link) link.GotFocus += (_, _) => ShowRailLink(link);
            FitRail();
        };
        Load += (_, _) => FitRail();
        return railViewport;
    }

    /// <summary>Tightens the links when they do not all fit at full height, then places the list.</summary>
    private void FitRail()
    {
        if (railViewport is null) return;
        navigation.Width = railViewport.ClientSize.Width;
        var links = navigation.Controls.OfType<RailButton>().ToList();
        if (links.Count > 0)
        {
            var others = navigation.Padding.Vertical + navigation.Controls.Cast<Control>().Where(control => control is not RailButton).Sum(control => control.Height + control.Margin.Vertical);
            var room = railViewport.ClientSize.Height - others - links.Sum(link => link.Margin.Vertical);
            var height = Math.Clamp(room / links.Count, RailLinkCompact, RailLinkHeight);
            foreach (var link in links.Where(link => link.Height != height)) link.Height = height;
        }
        PlaceRail();
    }

    private int RailOverflow => railViewport is null ? 0 : Math.Max(0, navigation.Height - railViewport.ClientSize.Height);

    private void PlaceRail()
    {
        if (railViewport is null || railThumb is null) return;
        railOffset = Math.Clamp(railOffset, 0, RailOverflow);
        navigation.Top = -railOffset;
        var overflow = RailOverflow;
        railThumb.Visible = overflow > 0;
        if (railEdge is not null) railEdge.Visible = overflow > railOffset;   // more links below: a hairline over the foot
        if (overflow > 0)
        {
            var view = railViewport.ClientSize.Height;
            var length = Math.Max(Px(24), view * view / navigation.Height);
            railThumb.SetBounds(railViewport.ClientSize.Width - Px(5), (view - length) * railOffset / overflow, Px(3), length);
        }
    }

    private void RailWheel(object? sender, MouseEventArgs args)
    {
        if (RailOverflow == 0) return;
        railOffset -= args.Delta / 120 * Px(44);
        PlaceRail();
        if (args is HandledMouseEventArgs handled) handled.Handled = true;
    }

    /// <summary>Scrolls the page list just enough to show <paramref name="link"/> (with a little air around it).</summary>
    private void ShowRailLink(Control link)
    {
        if (railViewport is null || RailOverflow == 0) return;
        var view = railViewport.ClientSize.Height;
        if (link.Top - Px(8) < railOffset) railOffset = link.Top - Px(8);                    // link.Top is within the list
        else if (link.Bottom + Px(8) > railOffset + view) railOffset = link.Bottom + Px(8) - view;
        PlaceRail();
    }
}
