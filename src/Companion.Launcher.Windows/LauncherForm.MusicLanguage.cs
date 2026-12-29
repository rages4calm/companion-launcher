using System.Diagnostics;
using Companion.Launcher.Core;
using Companion.Launcher.Languages;
using Companion.Launcher.Music;

namespace Companion.Launcher.Windows;

/// <summary>Pages added in 0.8.0: Music (MSU-1 packs) and Language.</summary>
public sealed partial class LauncherForm
{
    private CancellationTokenSource? musicOperation;

    /// <summary>Test hook: answers a file or folder prompt ("music-zip", "music-folder", "language-patch") with a path, or
    /// null for cancel. Null shows the system dialog.</summary>
    public Func<string, string?>? PickPath { get; set; }
    /// <summary>Test hook: receives a web page the player asked to open. Null opens the default browser.</summary>
    public Action<Uri>? OpenWebPage { get; set; }

    private bool IsMediaSection(string section) =>
        (section == "Music" && controller.Adapter is IMusicPackGame) || (section == "Language" && controller.Adapter is ILanguageGame);

    private string? Pick(string kind)
    {
        if (PickPath is not null) return PickPath(kind);
        if (kind == "music-folder")
        {
            using var folder = new FolderBrowserDialog { Description = Tr("Choose the folder that holds the music pack's .pcm files"), UseDescriptionForTitle = true };
            return folder.ShowDialog(this) == DialogResult.OK ? folder.SelectedPath : null;
        }
        using var file = new OpenFileDialog
        {
            Title = kind == "music-zip" ? Tr("Choose the music pack's ZIP file") : Tr("Choose the translation patch"),
            Filter = kind == "music-zip" ? $"{Tr("ZIP archives")} (*.zip)|*.zip|{Tr("All files")} (*.*)|*.*" : $"{Tr("Patches")} (*.ips;*.bps;*.ups)|*.ips;*.bps;*.ups|{Tr("All files")} (*.*)|*.*",
        };
        return file.ShowDialog(this) == DialogResult.OK ? file.FileName : null;
    }

    private void OpenPage(Uri page)
    {
        if (OpenWebPage is not null) { OpenWebPage(page); return; }
        try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { Notify(TrF($"Could not open the browser: {error.Message}"), true); }
    }

    // ---------- music ----------

    private void BuildMusicPage()
    {
        var game = (IMusicPackGame)controller.Adapter;
        var profile = controller.Profile;
        Heading(Tr("Music"), Tr("Play the game with a replacement soundtrack (an MSU-1 music pack). Choose the pack's ZIP or its folder: the files can be named anything with a track number, and nothing needs renaming or patching."));
        AddSectionIntro(Tr("Music"));
        foreach (var option in controller.Definition.Options.Where(option => option.Section == "Music")) AddOptionControl(option);
        var status = MusicPackImporter.Read(game, profile);
        var busy = runningGames.Count > 0 || musicOperation is not null;
        page.Controls.Add(palette.Label(status.Summary(game.Tracks.Count) + (status.Source is { } source ? TrF($"\nImported from {source}{(status.Imported is { } when ? TrF($" on {when.LocalDateTime:g}.") : ".")}") : ""), 11));
        var actions = Actions();
        var zip = palette.Button(Tr("Import ZIP…"), () => StartOnUi(() => ImportMusicAsync("music-zip")), primary: true, width: 160);
        zip.Name = "music.import-zip";
        var folder = palette.Button(Tr("Import folder…"), () => StartOnUi(() => ImportMusicAsync("music-folder")), width: 170);
        folder.Name = "music.import-folder";
        zip.Enabled = folder.Enabled = !busy;
        actions.Controls.Add(zip);
        actions.Controls.Add(folder);
        if (status.Installed)
        {
            var remove = palette.Button(Tr("Remove pack"), () =>
            {
                var ok = Confirm?.Invoke("music-remove") ?? MessageBox.Show(this, Tr("Remove the imported music pack? The game goes back to its original music."), Tr("Remove music pack"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                if (!ok) return;
                try { MusicPackImporter.Remove(game, profile); Notify(Tr("Music pack removed. The game plays its original music.")); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify(error.Message, true); }
                ShowPage("music");
            }, width: 150);
            remove.Name = "music.remove";
            remove.Enabled = !busy;
            actions.Controls.Add(remove);
            actions.Controls.Add(palette.Button(Tr("Open music folder"), () => OpenFolder(game.MusicDirectory(profile)), width: 190));
        }
        if (runningGames.Count > 0) page.Controls.Add(palette.Label(Tr("Close the game before changing its music."), 10, palette.Muted));
        if (status.Installed && status.Missing.Count > 0)
            page.Controls.Add(palette.Label(TrF($"Missing (original music plays): {string.Join(", ", status.Missing.Select(t => $"{t.Number} {GameText(t.Title)}"))}"), 10, palette.Muted));
        if (status.Ignored.Count > 0)
            page.Controls.Add(palette.Label(TrF($"Not used from the pack:\n{string.Join("\n", status.Ignored.Take(12))}{(status.Ignored.Count > 12 ? TrF($"\n…and {status.Ignored.Count - 12} more") : "")}"), 10, palette.Muted));

        page.Controls.Add(palette.Label(Tr("Known packs"), 13, palette.Accent));
        if (game.KnownPacks.Count == 0) page.Controls.Add(palette.Label(Tr("No music packs are known for this game yet. Any MSU-1 pack made for it can be imported above."), 10, palette.Muted));
        foreach (var pack in game.KnownPacks)
        {
            var row = new TableLayoutPanel { Name = "music-pack:" + pack.Id, Height = Px(74), ColumnCount = 2, BackColor = palette.Surface, Margin = Pad(0, 0, 0, 6), Padding = Pad(14, 8, 10, 8) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(190)));
            var size = pack.Size is { } bytes ? $" · {Megabytes(bytes)}" : "";
            var mark = status.KnownPackId == pack.Id ? Tr(" · imported") : "";
            var words = palette.Label(TrF($"{pack.Title} by {pack.Author}") + $"{size}{mark}\n{GameText(pack.Notes)}", 10);
            row.Controls.Add(words, 0, 0);
            row.SizeChanged += (_, _) =>
            {
                var width = Math.Max(Px(100), row.ClientSize.Width - row.Padding.Horizontal - (int)row.ColumnStyles[1].Width - words.Margin.Horizontal);
                words.MaximumSize = new Size(width, 0);
                row.Height = Math.Max(Px(74), LauncherPalette.HeightOf(words, width) + words.Margin.Vertical + row.Padding.Vertical);
            };
            var open = palette.Button(Tr("Open download page"), () => { OpenPage(pack.Page); Notify(Tr("Opened the download page in your browser. When the download finishes, use Import ZIP.")); }, width: 204);
            open.Name = "music-pack-page:" + pack.Id;
            row.ColumnStyles[1].Width = open.Width + open.Margin.Horizontal;   // the button is as wide as its words
            row.Controls.Add(open, 1, 0);
            page.Controls.Add(row);
        }

        page.Controls.Add(palette.Label(Tr("Tracks"), 13, palette.Accent));
        var lines = game.Tracks.Select(t => $"{(status.Found.Contains(t.Number) ? "✓" : "·")} {t.Number,3}  {GameText(t.Title)}" + (t.Scene.Length > 0 ? " — " + GameText(t.Scene) : ""));
        var list = palette.Label(string.Join("\n", lines), 10);
        list.Name = "music.tracks";
        page.Controls.Add(list);
    }

    private async Task ImportMusicAsync(string kind)
    {
        if (musicOperation is not null || runningGames.Count > 0) return;
        var source = Pick(kind);
        if (source is null) return;
        var game = (IMusicPackGame)controller.Adapter;
        musicOperation = new CancellationTokenSource();
        var gate = new ProgressGate<OperationProgress>(value => Notify(value.Detail));
        var progress = new Progress<OperationProgress>(gate.Report);   // made here, not in the task: it reports on the thread that made it
        try
        {
            var status = await Task.Run(() => MusicPackImporter.ImportAsync(game, controller.Profile, source, progress, musicOperation.Token));
            gate.Close();
            var known = game.KnownPacks.FirstOrDefault(p => p.Id == status.KnownPackId);
            Notify((known is not null ? TrF($"Recognised {known.Title}. ") : "") + status.Summary(game.Tracks.Count));
        }
        catch (OperationCanceledException) { gate.Close(); Notify(Tr("Import cancelled. The previous music was kept.")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { gate.Close(); Notify(TrF($"{error.Message} The previous music was kept."), true); }
        finally
        {
            gate.Close();
            musicOperation.Dispose();
            musicOperation = null;
            if (!IsDisposed) ShowPage(currentPage);
        }
    }

    // ---------- language ----------

    private Action? languageShown;   // moves "(chosen)" on the Language page after a change

    private void BuildLanguagePage()
    {
        var game = (ILanguageGame)controller.Adapter;
        var profile = controller.Profile;
        Heading(Tr("Language"), Tr("Choose the language the game is played in. Translations come from patches you own; the game applies them each time it starts and never changes your ROM."));
        AddSectionIntro(Tr("Language"));
        foreach (var option in controller.Definition.Options.Where(option => option.Section == "Language")) AddOptionControl(option);
        string? Chosen() => controller.Snapshot.Values.TryGetValue(game.LanguageOptionId, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;
        foreach (var language in game.Languages(profile))
        {
            var row = new Panel { Name = "language:" + language.Code, Height = Px(58), BackColor = palette.Surface, Margin = Pad(0, 0, 0, 6), Padding = Pad(14, 8, 10, 8), Width = Px(640) };
            var state = language.Ready ? Tr("Ready") : Tr("Needs its patch");
            var notes = new List<string>();
            if (language.Credit.Length > 0) notes.Add(language.Credit);
            if (language.Detail.Length > 0) notes.Add(GameText(language.Detail));
            if (!language.KeepsAchievements) notes.Add(Tr("RetroAchievements are off while playing in it"));
            string Words() => $"{language.Name}{(language.Code == Chosen() ? Tr(" (chosen)") : "")} · {state}\n{string.Join(" · ", notes)}";
            var label = palette.Label(Words(), 10, language.Ready ? (Color?)null : palette.Muted);
            label.Location = new Point(row.Padding.Left, row.Padding.Top);
            row.Controls.Add(label);
            languageShown += () => label.Text = Words();
            // The notes (credit, state, achievements) can run past one line: wrap them and grow the row to fit.
            row.SizeChanged += (_, _) =>
            {
                var width = Math.Max(Px(100), row.Width - row.Padding.Horizontal);
                label.MaximumSize = new Size(width, 0);
                row.Height = Math.Max(Px(58), LauncherPalette.HeightOf(label, width) + row.Padding.Vertical + Px(4));
            };
            page.Controls.Add(row);
        }
        if (game.PatchDirectory(profile) is { } directory)
        {
            var actions = Actions();
            var add = palette.Button(Tr("Add translation patch…"), () =>
            {
                if (Pick("language-patch") is not { } path) return;
                try
                {
                    var match = LanguagePatches.Add(game, profile, path);
                    Notify(TrF($"{match.Name} is ready. Choose it above."));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { Notify(error.Message, true); }
                ShowPage("language");
            }, primary: true, width: 220);
            add.Name = "language.add-patch";
            actions.Controls.Add(add);
            actions.Controls.Add(palette.Button(Tr("Open patch folder"), () => { Directory.CreateDirectory(directory); OpenFolder(directory); }, width: 190));
        }
    }
}
