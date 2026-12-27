using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Companion.Launcher.Core;
using Companion.Launcher.Languages;
using Companion.Launcher.Music;

namespace Companion.Launcher.Avalonia;

/// <summary>Pages added in 0.8.0: Music (MSU-1 packs) and Language.</summary>
public sealed partial class CompanionView
{
    CancellationTokenSource? musicOperation;
    bool confirmMusicRemove;

    /// <summary>Test hook: answers a file or folder prompt ("music-zip", "music-folder", "language-patch") with a path, or
    /// null for cancel. Null shows the platform picker.</summary>
    public Func<string, string?>? PickPath { get; set; }
    /// <summary>Test hook: whether Steam runs. Null looks for its process.</summary>
    public Func<bool>? SteamIsRunning { get; set; }
    /// <summary>Test hook: receives a web page the player asked to open. Null asks the platform to open it.</summary>
    public Action<Uri>? OpenWebPage { get; set; }

    bool IsMediaSection(string section) =>
        (section == "Music" && controller.Adapter is IMusicPackGame) || (section == "Language" && controller.Adapter is ILanguageGame);

    void AddMediaPages()
    {
        if (controller.Adapter is IMusicPackGame) pages.Add("music", Tr("Music"));
        if (JukeboxGame is not null) pages.Add("jukebox", Tr("Jukebox"));
        if (controller.Adapter is ILanguageGame) pages.Add("language", Tr("Language"));
    }

    /// <summary>
    /// A music pack or patch to import once. A pick with no local path is copied first (0.17.0); the caller passes the
    /// result to <see cref="DiscardCopy"/> when the import is done, since the game keeps its own copy.
    /// </summary>
    async Task<Picked?> PickAsync(string kind)
    {
        if (PickPath is not null) return PickPath(kind) is { } path ? new Picked(path, false) : null;
        PickedItem? item;
        if (PickItem is not null) item = PickItem(kind);
        else
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null) return null;
            if (kind == "music-folder")
                item = PickedItem.From((await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Tr("Choose the folder that holds the music pack's .pcm files") })).FirstOrDefault());
            else
                item = PickedItem.From((await storage.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = kind == "music-zip" ? Tr("Choose the music pack's ZIP file") : Tr("Choose the translation patch"),
                    FileTypeFilter = kind == "music-zip"
                        ? new[] { new FilePickerFileType(Tr("ZIP archives")) { Patterns = new[] { "*.zip" } } }
                        : new[] { new FilePickerFileType(Tr("Patches")) { Patterns = new[] { "*.ips", "*.bps", "*.ups" } } },
                })).FirstOrDefault());
        }
        if (item is null) return null;
        try { return await ResolvePickedAsync(item); }
        finally { item.Dispose(); }
    }

    async Task<bool> OpenPageAsync(Uri page)
    {
        if (OpenWebPage is not null) { OpenWebPage(page); return true; }
        var launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (launcher is not null && await launcher.LaunchUriAsync(page)) return true;
        Notify(TrF($"Could not open the browser. The page is {page.AbsoluteUri}"));
        return false;
    }

    // ---------- music ----------

    void BuildMusic()
    {
        var game = (IMusicPackGame)controller.Adapter;
        var profile = controller.Profile;
        page.Children.Add(Text(Tr("Music"), 26));
        page.Children.Add(Text(Tr("Play the game with a replacement soundtrack (an MSU-1 music pack). Choose the pack's ZIP or its folder: the files can be named anything with a track number, and nothing needs renaming or patching."), 14, muted));
        AddSectionIntro(Tr("Music"));
        foreach (var option in controller.Definition.Options.Where(option => option.Section == "Music")) AddOptionCard(option);
        var status = MusicPackImporter.Read(game, profile);
        var blocked = busy || musicOperation is not null;
        page.Children.Add(Text(status.Summary(game.Tracks.Count) + (status.Source is { } source ? TrF($" Imported from {source}.") : ""), 15));
        var row = new StackPanel { Orientation = global::Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        var zip = Primary(Tr("Import ZIP…"), "music.import-zip", () => _ = ImportMusicAsync("music-zip"));
        var folder = Button(Tr("Import folder…"), "music.import-folder", () => _ = ImportMusicAsync("music-folder"));
        zip.IsEnabled = folder.IsEnabled = !blocked;
        row.Children.Add(zip);
        row.Children.Add(folder);
        if (status.Installed)
        {
            var remove = Button(confirmMusicRemove ? Tr("Confirm: remove the pack") : Tr("Remove pack"), "music.remove", () =>
            {
                if (!confirmMusicRemove) { confirmMusicRemove = true; Navigate("music"); return; }
                confirmMusicRemove = false;
                Try(() => { MusicPackImporter.Remove(game, profile); Notify(Tr("Music pack removed. The game plays its original music.")); });
                Navigate("music");
            });
            remove.IsEnabled = !blocked;
            row.Children.Add(remove);
        }
        page.Children.Add(row);
        if (busy) page.Children.Add(Text(Tr("Close the game before changing its music."), 12, muted));
        if (status.Installed && status.Missing.Count > 0)
            page.Children.Add(Text(TrF($"Missing (original music plays): {string.Join(", ", status.Missing.Select(t => $"{t.Number} {GameText(t.Title)}"))}"), 12, muted));
        if (status.Ignored.Count > 0)
            page.Children.Add(Text(TrF($"Not used from the pack:\n{string.Join("\n", status.Ignored.Take(12))}{(status.Ignored.Count > 12 ? TrF($"\n…and {status.Ignored.Count - 12} more") : "")}"), 12, muted));

        page.Children.Add(Text(Tr("Known packs"), 18, accent));
        if (game.KnownPacks.Count == 0) page.Children.Add(Text(Tr("No music packs are known for this game yet. Any MSU-1 pack made for it can be imported above."), 13, muted));
        foreach (var pack in game.KnownPacks)
        {
            var words = new StackPanel { Spacing = 6 };
            words.Children.Add(Text(TrF($"{pack.Title} by {pack.Author}") + (pack.Size is { } bytes ? $" · {bytes / 1048576.0:0.0} MB" : "") + (status.KnownPackId == pack.Id ? Tr(" · imported") : ""), 15));
            if (pack.Notes.Length > 0) words.Children.Add(Text(GameText(pack.Notes), 12, muted));
            words.Children.Add(Button(Tr("Open download page"), "music-pack-page:" + pack.Id, () =>
            {
                _ = OpenPageAsync(pack.Page);
                Notify(Tr("Opened the download page in your browser. When the download finishes, use Import ZIP."));
            }));
            page.Children.Add(Card(words));
        }

        page.Children.Add(Text(Tr("Tracks"), 18, accent));
        page.Children.Add(Text(string.Join("\n", game.Tracks.Select(t => $"{(status.Found.Contains(t.Number) ? "✓" : "·")} {t.Number,3}  {GameText(t.Title)}" + (t.Scene.Length > 0 ? " — " + GameText(t.Scene) : ""))), 13));
    }

    async Task ImportMusicAsync(string kind)
    {
        if (musicOperation is not null || busy) return;
        var picked = await PickAsync(kind);
        if (picked is null) return;
        var source = picked.Path;
        var game = (IMusicPackGame)controller.Adapter;
        musicOperation = new CancellationTokenSource();
        var gate = new ProgressGate<OperationProgress>(value => Notify(value.Detail));
        var progress = new Progress<OperationProgress>(value => Dispatcher.UIThread.Post(() => gate.Report(value)));
        try
        {
            var status = await Task.Run(() => MusicPackImporter.ImportAsync(game, controller.Profile, source, progress, musicOperation.Token));
            gate.Close();
            var known = game.KnownPacks.FirstOrDefault(p => p.Id == status.KnownPackId);
            Notify((known is not null ? TrF($"Recognised {known.Title}. ") : "") + status.Summary(game.Tracks.Count));
        }
        catch (OperationCanceledException) { gate.Close(); Notify(Tr("Import cancelled. The previous music was kept.")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { gate.Close(); Notify(TrF($"{error.Message} The previous music was kept.")); }
        finally { gate.Close(); musicOperation.Dispose(); musicOperation = null; DiscardCopy(picked); Navigate(current); }
    }

    // ---------- language ----------

    Action? languageShown;   // moves "(chosen)" on the Language page after a change

    void BuildLanguage()
    {
        var game = (ILanguageGame)controller.Adapter;
        var profile = controller.Profile;
        page.Children.Add(Text(Tr("Language"), 26));
        page.Children.Add(Text(Tr("Choose the language the game is played in. Translations come from patches you own; the game applies them each time it starts and never changes your ROM."), 14, muted));
        AddSectionIntro(Tr("Language"));
        foreach (var option in controller.Definition.Options.Where(option => option.Section == "Language")) AddOptionCard(option);
        string? Chosen() => controller.Snapshot.Values.TryGetValue(game.LanguageOptionId, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String ? value.GetString() : null;
        foreach (var language in game.Languages(profile))
        {
            var words = new StackPanel { Spacing = 4 };
            string Title() => $"{language.Name}{(language.Code == Chosen() ? Tr(" (chosen)") : "")} · {(language.Ready ? Tr("Ready") : Tr("Needs its patch"))}";
            var title = Text(Title(), 15, language.Ready ? null : muted);
            languageShown += () => title.Text = Title();
            words.Children.Add(title);
            var notes = new List<string>();
            if (language.Credit.Length > 0) notes.Add(language.Credit);
            if (language.Detail.Length > 0) notes.Add(GameText(language.Detail));
            if (!language.KeepsAchievements) notes.Add(Tr("RetroAchievements are off while playing in it"));
            if (notes.Count > 0) words.Children.Add(Text(string.Join(" · ", notes), 12, muted));
            var card = Card(words);
            card.Name = "language:" + language.Code;
            page.Children.Add(card);
        }
        if (game.PatchDirectory(profile) is not null)
            page.Children.Add(Primary(Tr("Add translation patch…"), "language.add-patch", () => _ = AddPatchAsync(game, profile)));
    }

    async Task AddPatchAsync(ILanguageGame game, ProfileDescriptor profile)
    {
        if (await PickAsync("language-patch") is not { } picked) return;
        var path = picked.Path;
        Try(() =>
        {
            var match = LanguagePatches.Add(game, profile, path);
            Notify(TrF($"{match.Name} is ready. Choose it above."));
        });
        DiscardCopy(picked);
        Navigate("language");
    }
}
