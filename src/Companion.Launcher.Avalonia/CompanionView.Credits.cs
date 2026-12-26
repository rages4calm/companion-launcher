using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Companion.Launcher.Core;

namespace Companion.Launcher.Avalonia;

/// <summary>The Credits page (<see cref="IGameCredits"/>): who made the game, and links to their site.</summary>
public sealed partial class CompanionView
{
    void BuildCredits()
    {
        var credits = ((IGameCredits)controller.Adapter).Credits.Validated();
        page.Children.Add(Display(Tr("Credits"), 28));
        var intro = Text(GameText(credits.Intro), 15);
        intro.Name = "credits.intro";
        page.Children.Add(intro);
        var links = new WrapPanel();
        for (var i = 0; i < credits.Links.Count; i++)
        {
            var link = credits.Links[i];
            var open = Button(GameText(link.Label), "credits.link:" + i, () => _ = OpenPageAsync(link.Address));
            if (i == 0) { open.Background = accent; open.Foreground = background; }
            ToolTip.SetTip(open, link.Address.AbsoluteUri);
            links.Children.Add(open);
        }
        if (links.Children.Count > 0) page.Children.Add(links);
        foreach (var group in credits.Groups)
        {
            var body = new StackPanel { Spacing = 8 };
            var title = Text(GameText(group.Title), 17, accent);
            title.FontWeight = FontWeight.Bold;
            body.Children.Add(title);
            if (!string.IsNullOrWhiteSpace(group.Note)) body.Children.Add(Text(GameText(group.Note), 13, muted));
            if (group.Entries.Any(entry => entry.Role is not null))
                foreach (var entry in group.Entries)
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
                    row.Children.Add(Text(entry.Name, 15));
                    if (entry.Role is { } role) { var words = Text(GameText(role), 15, muted); Grid.SetColumn(words, 1); row.Children.Add(words); }
                    body.Children.Add(row);
                }
            else
            {
                var names = new WrapPanel { ItemWidth = 180 };
                foreach (var entry in group.Entries) { var name = Text(entry.Name, 15); name.Margin = new Thickness(0, 0, 8, 6); names.Children.Add(name); }
                body.Children.Add(names);
            }
            var card = Card(body);
            card.Name = "credits.group:" + group.Title;
            page.Children.Add(card);
        }
        if (!string.IsNullOrWhiteSpace(credits.Closing)) page.Children.Add(Text(GameText(credits.Closing), 16));
    }

    /// <summary>Credits are read, not chosen: up and down scroll the page. False at the end, or on another page.</summary>
    bool ScrollCredits(int direction, bool wholePage = false)
    {
        if (current != "credits" || (Focused() is { } focus && InRail(focus)) || page.Parent is not ScrollViewer view) return false;
        var before = view.Offset.Y;
        var end = Math.Max(0, view.Extent.Height - view.Viewport.Height);
        view.Offset = new Vector(0, Math.Clamp(before + direction * view.Viewport.Height * (wholePage ? 0.9 : 0.25), 0, end));
        return Math.Abs(view.Offset.Y - before) > 0.5;
    }

    void CreditsKeys(object? sender, KeyEventArgs args)
    {
        if (current != "credits" || args.Key is not (Key.PageDown or Key.PageUp)) return;
        args.Handled = ScrollCredits(args.Key == Key.PageDown ? 1 : -1, wholePage: true);
    }
}
