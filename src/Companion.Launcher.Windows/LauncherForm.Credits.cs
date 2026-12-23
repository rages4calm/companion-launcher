using Companion.Launcher.Core;
using Companion.Launcher.Input;

namespace Companion.Launcher.Windows;

/// <summary>The Credits page (<see cref="IGameCredits"/>): who made the game, and links to their site.</summary>
public sealed partial class LauncherForm
{
    private void BuildCreditsPage()
    {
        var credits = ((IGameCredits)controller.Adapter).Credits.Validated();
        Heading("Credits", "");
        var intro = palette.Label(credits.Intro, 11);
        intro.Name = "credits.intro";
        page.Controls.Add(intro);
        if (credits.Links.Count > 0)
        {
            var actions = Actions();
            for (var i = 0; i < credits.Links.Count; i++)
            {
                var link = credits.Links[i];
                var width = TextRenderer.MeasureText(link.Label, LauncherPalette.Font(11, FontStyle.Bold)).Width + 48;
                var open = palette.Button(link.Label, () => OpenPage(link.Address), primary: i == 0, width: Math.Max(170, width));
                open.Name = "credits.link:" + i;
                open.AccessibleDescription = "Opens " + link.Address.AbsoluteUri + " in your browser";
                actions.Controls.Add(open);
            }
        }
        foreach (var group in credits.Groups) page.Controls.Add(CreditCard(group));
        if (!string.IsNullOrWhiteSpace(credits.Closing))
        {
            var closing = palette.Label(credits.Closing, 12, palette.Title);
            closing.Name = "credits.closing";
            closing.Margin = new Padding(0, 8, 0, 8);
            page.Controls.Add(closing);
        }
        // Windows Forms leaves the page's own padding (14 + 20) out of the scroll range, which cut off the last line.
        page.Controls.Add(new Panel { Height = 34, Margin = Padding.Empty });
    }

    /// <summary>Title, note, then the names read down each column. Heights come from the font, so any display scale fits.</summary>
    private Control CreditCard(CreditGroup group)
    {
        var roles = group.Entries.Any(entry => entry.Role is not null);
        var columns = roles ? 2 : 3;
        var rows = roles ? group.Entries.Count : (group.Entries.Count + columns - 1) / columns;
        using var bodyFont = LauncherPalette.Font(11);
        var line = (int)Math.Ceiling(bodyFont.Height * 1.35);
        var titleHeight = (int)Math.Ceiling(line * 1.45);
        var noteHeight = string.IsNullOrWhiteSpace(group.Note) ? 0 : line * 2;
        var card = new TableLayoutPanel
        {
            Name = "credits.group:" + group.Title, ColumnCount = columns, RowCount = rows + 2, BackColor = palette.Surface,
            Padding = new Padding(18, 12, 18, 12), Margin = new Padding(0, 0, 0, 10), Height = titleHeight + noteHeight + rows * line + 26
        };
        for (var i = 0; i < columns; i++) card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, titleHeight));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, noteHeight));
        for (var i = 0; i < rows; i++) card.RowStyles.Add(new RowStyle(SizeType.Absolute, line));
        void Add(string text, int column, int row, Color? color, FontStyle style = FontStyle.Regular, float size = 11, bool wide = false)
        {
            var label = palette.Label(text, size, color);
            label.Font = LauncherPalette.Font(size, style);
            label.AutoSize = false;
            label.Dock = DockStyle.Fill;
            label.Margin = Padding.Empty;
            label.AutoEllipsis = true;
            card.Controls.Add(label, column, row);
            if (wide) card.SetColumnSpan(label, columns);
        }
        Add(group.Title, 0, 0, palette.Accent, FontStyle.Bold, 12, wide: true);
        if (noteHeight > 0) Add(group.Note!, 0, 1, palette.Muted, size: 10, wide: true);
        for (var i = 0; i < group.Entries.Count; i++)
        {
            var entry = group.Entries[i];
            if (roles)
            {
                Add(entry.Name, 0, i + 2, null);
                if (entry.Role is { } role) Add(role, 1, i + 2, palette.Muted);
            }
            else Add(entry.Name, i / rows, i % rows + 2, null);
        }
        return card;
    }

    /// <summary>Credits are read, not chosen: up and down scroll the page. False at the end, or on another page. In the sidebar, up and
    /// down still choose a page, but Page Up and Page Down (<paramref name="wholePage"/>) scroll: clicking "Credits" leaves the focus there.</summary>
    private bool ScrollCredits(int direction, bool wholePage = false)
    {
        if (currentPage != "credits" || (!wholePage && ActiveControl is { } focus && IsRail(focus))) return false;
        var before = -page.AutoScrollPosition.Y;
        var step = wholePage ? page.ClientSize.Height - 60 : page.ClientSize.Height / 4;
        page.AutoScrollPosition = new Point(0, Math.Max(0, before + direction * step));
        return -page.AutoScrollPosition.Y != before;
    }

    private void CreditsKeys(object? sender, KeyEventArgs args)
    {
        if (currentPage != "credits" || ActiveControl is ComboBox { DroppedDown: true }) return;
        switch (args.KeyCode)
        {
            case Keys.PageDown: ScrollCredits(1, wholePage: true); break;
            case Keys.PageUp: ScrollCredits(-1, wholePage: true); break;
            case Keys.Home: page.AutoScrollPosition = Point.Empty; break;
            case Keys.End: page.AutoScrollPosition = new Point(0, page.DisplayRectangle.Height); break;
            default: return;
        }
        args.Handled = true;
    }
}
