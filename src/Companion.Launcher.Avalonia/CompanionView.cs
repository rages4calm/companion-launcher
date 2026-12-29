using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.Updates;

namespace Companion.Launcher.Avalonia;

/// <summary>Shared desktop/mobile view. Game behavior stays in the adapter and host launch service.</summary>
public sealed partial class CompanionView : UserControl
{
    readonly LauncherController controller;
    readonly IGameLaunchService launches;
    readonly StackPanel page = new() { Spacing = 12, Margin = new Thickness(20) };
    readonly StackPanel rail = new() { Spacing = 2, Margin = new Thickness(0, 20, 0, 16) };
    TextBlock? headerTitle;
    readonly Grid footer = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"), Margin = new Thickness(16) };
    readonly Grid top = new() { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto") };
    readonly StackPanel header = new() { Spacing = 8, Margin = new Thickness(20, 16) };
    readonly WrapPanel footerActions = new() { Orientation = Orientation.Horizontal };
    readonly ScrollViewer pageScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly TextBlock status = new() { Name = "status", TextWrapping = TextWrapping.Wrap };
    readonly ComboBox profiles = new() { Name = "profiles", MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly ComboBox navigation = new() { Name = "navigation", HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Dictionary<string, string> pages = new();
    readonly Grid layout = new() { ColumnDefinitions = new ColumnDefinitions("220,*"), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
    readonly IBrush background, surface, foreground, muted, accent;
    readonly IBrush errorBrush = new SolidColorBrush(Color.Parse("#FFA6A2"));
    readonly IBrush successBrush = new SolidColorBrush(Color.Parse("#9EDBB3"));
    Control? railHost;
    StackPanel? compactVersion;
    Action? fitStage;
    readonly List<Control> editControls = new();
    Button? play, resume;
    CancellationTokenSource? setup;
    bool changingProfile, busy;
    IReadOnlyList<LibraryDocument> library = Array.Empty<LibraryDocument>();
    string? reading;
    int readingPage;
    Bitmap? readerBitmap;
    string current = "play";
    readonly Dictionary<string, string> editErrors = new();
    readonly UpdateService? updates;
    UpdateCheck? updateCheck;
    UpdateInstallResult? updateInstalled;
    CancellationTokenSource? updateOperation;
    string? updateMessage;
    TextBlock? updateDetail;
    ProgressBar? updateProgress;
    bool updatesStarted;

    public LauncherController Controller => controller;
    public bool IsBusy => busy;
    /// <summary>Changes save as they are made, so only running setup or an update keeps the window open.</summary>
    public bool CanClose { get { FlushPendingEdit(); CommitExtensionsNow(); return setup is null && updateOperation is null; } }
    public UpdateService? Updates => updates;
    /// <summary>Set after an update installs; the host decides how to close (the default closes the window or app).</summary>
    public UpdateInstallResult? InstalledUpdate => updateInstalled;
    public string CurrentPage => current;
    public IReadOnlyList<string> PageIds => pages.Keys.ToArray();

    public CompanionView(LauncherController controller, IGameLaunchService launches) : this(controller, launches, null) { }

    /// <summary>
    /// <paramref name="updateService"/> is optional: when null and the adapter implements <see cref="IUpdatableGame"/>,
    /// one is created. Games that do not opt in get no Updates page.
    /// </summary>
    public CompanionView(LauncherController controller, IGameLaunchService launches, UpdateService? updateService) : this(controller, launches, updateService, null) { }

    /// <summary>
    /// <paramref name="controllerBackend"/> is optional: when null and the adapter implements <see cref="IControllerAwareGame"/>,
    /// SDL3 is loaded from the game's folders on desktop. Tests pass a <see cref="SimulatedControllerBackend"/>.
    /// </summary>
    public CompanionView(LauncherController controller, IGameLaunchService launches, UpdateService? updateService, IControllerBackend? controllerBackend)
        : this(controller, launches, updateService, controllerBackend, null) { }

    /// <summary>
    /// For hosts with their own input and audio (0.14.0): Android passes <c>AndroidControllers.Backend</c> and an
    /// <c>AndroidUiSoundOutput</c>, since SDL3 is not loaded there. Null keeps the default for the platform.
    /// </summary>
    public CompanionView(LauncherController controller, IGameLaunchService launches, UpdateService? updateService, IControllerBackend? controllerBackend, IUiSoundOutput? soundOutput)
    {
        this.controller = controller;
        this.launches = launches;
        StartLanguage();
        InitializeExtensions(controllerBackend);
        InitializePad(controllerBackend, soundOutput);
        AttachedToVisualTree += (_, _) => PruneImports();
        if (updateService is not null) updates = updateService;
        else if (controller.Adapter is IUpdatableGame updatable)
        {
            try { updates = new UpdateService(updatable); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { updates = null; }
        }
        var theme = controller.Definition.Theme;
        background = Brush(theme.Background, "#10121A"); surface = Brush(theme.Surface, "#1B1E2B");
        foreground = Brush(theme.Text, "#F1F2F7"); muted = Brush(theme.Muted, "#A3A8BB"); accent = Brush(theme.Accent, "#AD8DFF");
        Background = background;
        LoadBranding();
        try { library = controller.ReadLibrary(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { library = Array.Empty<LibraryDocument>(); }
        FillPages();
        KeyDown += ReaderKeys;
        KeyDown += CreditsKeys;

        var brand = Display(controller.Definition.Title, 21, accent);
        brand.Margin = new Thickness(20, 0, 16, 0);
        rail.Children.Add(brand);
        var companion = Text("C O M P A N I O N", 10, muted);
        companion.Margin = new Thickness(21, 2, 16, 16);
        rail.Children.Add(companion);
        foreach (var pair in pages) { var id = pair.Key; var link = RailLink("", "nav:" + id, () => Navigate(id)); Live(() => link.Content = id == "updates" ? UpdatesTitle() : pages[id]); rail.Children.Add(link); }
        // The rail: pages on top, the version and "Check for updates" pinned at the bottom on every page.
        var railFooter = VersionBlock("rail");
        railFooter.Margin = new Thickness(16);
        DockPanel.SetDock(railFooter, Dock.Bottom);
        var host = new DockPanel();
        host.Children.Add(railFooter);
        host.Children.Add(new ScrollViewer { Content = rail, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        railHost = host;
        Grid.SetRowSpan(host, 3); layout.Children.Add(host);
        headerTitle = Display(controller.Definition.Title, 22);
        header.Children.Add(headerTitle);
        header.Children.Add(profiles);
        top.Children.Add(header);
        Place(top, 1, 0);
        Live(() =>
        {
            changingProfile = true;
            profiles.ItemsSource = controller.Profiles.Select(profile => new ProfileItem(profile)).ToArray();
            profiles.SelectedIndex = Math.Max(0, controller.Profiles.ToList().FindIndex(profile => profile.Id == controller.Profile.Id));
            changingProfile = false;
        });
        profiles.SelectionChanged += (_, _) =>
        {
            if (changingProfile || profiles.SelectedItem is not ProfileItem item) return;
            Try(() => { FlushPendingEdit(); editErrors.Clear(); controller.SelectProfile(item.Profile.Id); jukebox?.Dispose(); jukebox = null; Navigate(current); });
            changingProfile = true;
            profiles.SelectedIndex = controller.Profiles.ToList().FindIndex(profile => profile.Id == controller.Profile.Id);
            changingProfile = false;
        };
        Live(() =>
        {
            navigation.ItemsSource = pages.Select(pair => new PageItem(pair.Key, pair.Value)).ToArray();
            navigation.SelectedIndex = Math.Max(0, pages.Keys.ToList().IndexOf(current));
        });
        navigation.SelectionChanged += (_, _) => { if (navigation.SelectedItem is PageItem item && item.Id != current) Navigate(item.Id); };
        navigation.Margin = new Thickness(20, 0);
        top.Children.Add(navigation);
        pageScroll.Content = page;
        pageScroll.SizeChanged += (_, _) => fitStage?.Invoke();
        Place(pageScroll, 1, 1);
        footer.Children.Add(status);
        footer.Children.Add(promptBar);   // controller prompts, while a controller is connected (0.11.0)
        // Changes save the moment they are made; this takes the last one back.
        undo = Button("", "undo", UndoLastChange);
        Live(() => undo.Content = Tr("Undo last change"));
        footerActions.Children.Add(undo); footer.Children.Add(footerActions);
        compactVersion = VersionBlock("footer");
        footer.Children.Add(compactVersion);
        Place(footer, 1, 2);
        Content = layout;
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        Navigate("play");
        Notify(Tr("Changes save as soon as you make them."));
        InitializeChecks();
        if (updates is null) return;
        updateTimer.Tick += (_, _) => CheckForUpdatesWhenDue();
        AttachedToVisualTree += (_, _) => { updateTimer.Start(); if (!updatesStarted) { updatesStarted = true; _ = StartUpdatesAsync(); } };
        DetachedFromVisualTree += (_, _) => updateTimer.Stop();
    }

    static IBrush Brush(string value, string fallback) { try { return new SolidColorBrush(Color.Parse(value)); } catch (FormatException) { return new SolidColorBrush(Color.Parse(fallback)); } }
    void Place(Control control, int column, int row) { Grid.SetColumn(control, column); Grid.SetRow(control, row); layout.Children.Add(control); }
    TextBlock Text(string value, double size = 14, IBrush? color = null) => new() { Text = value, FontSize = size, Foreground = color ?? foreground, TextWrapping = TextWrapping.Wrap };
    Button Button(string text, string name, Action click)
    {
        var button = new Button { Name = name, Content = text, Padding = new Thickness(16, 10), Margin = new Thickness(0, 0, 8, 4), MinHeight = 44, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        button.Click += (_, _) =>
        {
            // Sidebar links make the page sound (only when the page changes); every other button the accept sound.
            if (!name.StartsWith("nav:", StringComparison.Ordinal)) sounds.Play(UiSound.Accept);
            else if (name != "nav:" + current) sounds.Play(UiSound.Page);
            click();
        };
        return button;
    }

    /// <summary>Too low for the full stage: phones held sideways, small windows, or an open on-screen keyboard.</summary>
    bool Short => Bounds.Height is > 0 and < 680;

    void UpdateResponsiveLayout()
    {
        var compact = Bounds.Width < 700;
        if (railHost is not null) railHost.IsVisible = !compact;
        if (compactVersion is not null) compactVersion.IsVisible = compact;
        navigation.IsVisible = compact;
        if (compactLanguage is not null) compactLanguage.IsVisible = compact;
        layout.ColumnDefinitions[0].Width = new GridLength(compact ? 0 : 220);

        // Low and wide: the bars above and below the page take one line where they can, so the page keeps the height.
        // Controls only move within their grids, never between parents, so a box being typed in keeps the focus.
        var low = Short && Bounds.Width >= 640;
        if (headerTitle is not null) headerTitle.IsVisible = current != "play" && !low;   // the stage already names the game
        header.Margin = low ? new Thickness(20, 6) : new Thickness(20, 16);
        navigation.Margin = low ? new Thickness(0, 6, 20, 6) : new Thickness(20, 0);
        var beside = low && compact;
        Grid.SetColumnSpan(header, beside ? 1 : 2);
        Grid.SetRow(navigation, beside ? 0 : 1); Grid.SetColumn(navigation, beside ? 1 : 0); Grid.SetColumnSpan(navigation, beside ? 1 : 2);
        footer.Margin = low ? new Thickness(20, 6) : new Thickness(16);
        // With the sidebar shown, Undo fits beside the status line; without it, beside the version and update button.
        var undoBeside = low && !compact;
        Grid.SetColumnSpan(status, undoBeside ? 1 : 2);
        status.VerticalAlignment = undoBeside ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        Grid.SetRow(promptBar, 1); Grid.SetColumnSpan(promptBar, 2);
        promptBar.Margin = new Thickness(0, low ? 2 : 8, 0, 0);
        Grid.SetRow(footerActions, undoBeside ? 0 : 2); Grid.SetColumn(footerActions, undoBeside ? 1 : 0); Grid.SetColumnSpan(footerActions, low ? 1 : 2);
        footerActions.Margin = new Thickness(0, undoBeside ? 0 : low ? 2 : 8, 0, 0);
        if (compactVersion is not null)
        {
            Grid.SetRow(compactVersion, beside ? 2 : 3); Grid.SetColumn(compactVersion, beside ? 1 : 0); Grid.SetColumnSpan(compactVersion, beside ? 1 : 2);
            compactVersion.Orientation = beside ? Orientation.Horizontal : Orientation.Vertical;
            compactVersion.Spacing = beside ? 12 : 6;
            compactVersion.Margin = new Thickness(0, beside ? 2 : 8, 0, 0);
            foreach (var child in compactVersion.Children) child.VerticalAlignment = beside ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        }
        fitStage?.Invoke();
    }

    public void Navigate(string id)
    {
        if (!pages.ContainsKey(id)) throw new ArgumentException("Unknown launcher page.");
        FlushPendingEdit();   // a typed value is saved before its box goes away
        if (id != current) editErrors.Clear();
        LeavingPage(id);
        current = id;
        navigation.SelectedIndex = pages.Keys.ToList().IndexOf(id);
        MarkRail(id);
        page.Children.Clear(); editControls.Clear(); unavailable.Clear(); availability = null; languageShown = null; play = resume = playUpdate = null; updateAutomatic = null; updateDetail = null; updateProgress = null; fitStage = null;
        readerBitmap?.Dispose(); readerBitmap = null;
        if (id != "library") reading = null;
        try
        {
            if (id == "play") BuildPlay();
            else if (id == "achievements") BuildAchievements();
            else if (id == "setup") BuildSetup();
            else if (id == "updates") BuildUpdates();
            else if (id == "library") { if (reading is null) BuildLibrary(); else BuildReader(); }
            else if (!BuildExtensionPage(id)) BuildOptions(id[8..]);
        }
        catch (Exception error) { page.Children.Add(Text(Tr("Could not open this page"), 22)); page.Children.Add(Text(error.Message)); Notify(error.Message); }
        // A page opens at its top. One that is only built again (a setting changed, a tool ended) stays where the player was.
        var now = reading is null ? id : $"{id}:{reading}:{readingPage}";
        if (now != shownPage) pageScroll.Offset = default;
        shownPage = now;
        Refresh(); UpdateResponsiveLayout();
    }

    /// <summary>The page, or the page of a document, that is on view.</summary>
    string? shownPage;

    void BuildPlay()
    {
        var readiness = controller.GetReadiness();
        var foot = new StackPanel { Spacing = 6 };
        var profile = Text(GameText(controller.Profile.Title), 17, accent);
        profile.Name = "play.profile";
        profile.FontWeight = FontWeight.Bold;
        foot.Children.Add(profile);
        readinessText = Text(GameText(readiness.Summary));
        foot.Children.Add(readinessText);
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        // One loud action that follows the state: until the game has what it needs it is "Choose …", then Play.
        var first = readiness.Choose.Select(id => controller.Definition.Options.FirstOrDefault(option => option.Id == id)).OfType<OptionDefinition>().FirstOrDefault(option => option.Kind == OptionKind.Path);
        if (!readiness.Ready && first is not null)
        {
            var choose = Button(TrF($"Choose {LowerFirst(first.Label)}…"), "play.primary-choose", async () =>
            {
                if (await PickForAsync(first) is not { } chosen) return;
                CommitOption(first, OptionValue.From(chosen));
                Navigate(current);
            });
            choose.Background = accent; choose.Foreground = background; choose.MinHeight = 50; choose.FontWeight = FontWeight.Bold;
            actions.Children.Add(choose);
        }
        play = Button(Tr("Play"), "play", () => _ = LaunchAsync(false)); play.MinHeight = 50; play.MinWidth = 180; play.FontSize = 17; play.FontWeight = FontWeight.Bold;
        if (displayFamily is not null) play.FontFamily = displayFamily;
        if (readiness.Ready || first is null) { play.Background = accent; play.Foreground = background; }
        actions.Children.Add(play);
        if (controller.Definition.CanResume) { resume = Button(Tr("Resume quick save"), "resume", () => _ = LaunchAsync(true)); resume.MinHeight = 50; actions.Children.Add(resume); }
        if (updates is not null)
        {
            playUpdate = Button("", "play.update", () => Navigate("updates")); playUpdate.MinHeight = 50;
            actions.Children.Add(playUpdate);
            ShowUpdateNotice();
        }
        foot.Children.Add(actions);
        page.Children.Add(BuildStage(readiness, foot));
        AddPlayChoices(readiness);
        AddPlayExtras();
        foreach (var pair in pages.Where(pair => pair.Key != "play"))
        {
            var id = pair.Key;
            page.Children.Add(Button(pair.Value, "open:" + id, () => Navigate(id)));
        }
        AddCompactLanguage();
    }

    /// <summary>The game's own words at the top of a section's page (<see cref="GameDefinition.SectionIntros"/>).</summary>
    void AddSectionIntro(string section)
    {
        if (controller.Definition.SectionIntro(section) is not { } intro) return;
        var words = Text(intro, 15);
        words.Name = "section-intro";
        words.Margin = new Thickness(0, 4, 0, 8);
        page.Children.Add(words);
    }

    void BuildOptions(string section)
    {
        page.Children.Add(Display(GameText(section), 28));
        page.Children.Add(Text(Tr("Changes save as soon as you make them."), 14, muted));
        AddSectionIntro(section);
        var tools = controller.Adapter as IGameTools;
        if (tools is not null) foreach (var tool in LauncherToolLayout.AtTop(controller.Definition, tools, section)) AddToolCard(tool);
        foreach (var option in controller.Definition.Options.Where(option => option.Section == section))
        {
            AddOptionCard(option);
            if (tools is not null) foreach (var tool in LauncherToolLayout.After(tools, section, option.Id)) AddToolCard(tool);
        }
        RefreshKeyConflicts();
    }

    void BuildLibrary()
    {
        page.Children.Add(Text(Tr("Manual & extras"), 26));
        page.Children.Add(Text(Tr("The documents that came with the game. Use the arrow keys to turn pages."), 14, muted));
        foreach (var document in library)
        {
            var words = new StackPanel { Spacing = 8 };
            words.Children.Add(Text(GameText(document.Title), 18));
            var count = document.Pages.Count(File.Exists);
            words.Children.Add(Text((string.IsNullOrWhiteSpace(document.Description) ? "" : GameText(document.Description) + "  ·  ") + (count == 1 ? Tr("1 page") : TrF($"{count} pages")), 14, muted));
            var id = document.Id;
            words.Children.Add(Button(Tr("Read"), "read:" + id, () => { reading = id; readingPage = 0; Navigate("library"); }));
            page.Children.Add(new Border { Background = surface, Padding = new Thickness(16), Child = words, CornerRadius = new CornerRadius(4) });
        }
    }

    void BuildReader()
    {
        var document = library.FirstOrDefault(item => item.Id == reading) ?? throw new InvalidOperationException(Tr("That document is no longer available."));
        var files = document.Pages.Where(File.Exists).ToList();
        readingPage = Math.Clamp(readingPage, 0, files.Count - 1);
        page.Children.Add(Text(GameText(document.Title), 24));
        var actions = new WrapPanel();
        actions.Children.Add(Button(Tr("All documents"), "library-all", () => { reading = null; Navigate("library"); }));
        var previous = Button(Tr("Previous"), "page-previous", () => Turn(-1)); previous.IsEnabled = readingPage > 0;
        var next = Button(Tr("Next"), "page-next", () => Turn(1)); next.IsEnabled = readingPage < files.Count - 1; next.Background = accent; next.Foreground = background;
        actions.Children.Add(previous); actions.Children.Add(next);
        actions.Children.Add(Text(TrF($"Page {readingPage + 1} of {files.Count}"), 14, muted));
        page.Children.Add(actions);
        using (var stream = File.OpenRead(files[readingPage])) readerBitmap = new Bitmap(stream);
        page.Children.Add(new Image { Name = "reader", Source = readerBitmap, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Stretch });
    }

    void Turn(int delta) { readingPage += delta; Navigate("library"); }

    void ReaderKeys(object? sender, KeyEventArgs args)
    {
        if (current != "library" || reading is null) return;
        if (args.Key is Key.Right or Key.PageDown) Turn(1);
        else if (args.Key is Key.Left or Key.PageUp) Turn(-1);
        else if (args.Key == Key.Home) { readingPage = 0; Navigate("library"); }
        else if (args.Key == Key.End) { readingPage = int.MaxValue; Navigate("library"); }
        else if (args.Key == Key.Escape) { reading = null; Navigate("library"); }
        else return;
        args.Handled = true;
    }

    void BuildAchievements()
    {
        var snapshot = controller.ReadAchievements();
        page.Children.Add(Text(GameText(snapshot.Title), 26));
        page.Children.Add(Text(TrF($"{snapshot.Entries.Count(entry => entry.UnlockedAt > 0)} of {snapshot.Entries.Count} earned"), 16, accent));
        page.Children.Add(Button(Tr("Refresh progress"), "refresh-achievements", () => Navigate("achievements")));
        foreach (var entry in snapshot.Entries)
        {
            var words = new StackPanel { Spacing = 8 };
            words.Children.Add(Text((entry.UnlockedAt > 0 ? "★  " : "○  ") + GameText(entry.Title), 18, entry.UnlockedAt > 0 ? accent : foreground));
            words.Children.Add(Text(GameText(entry.Description), 14, muted));
            words.Children.Add(Text(entry.UnlockedAt > 0 ? Tr("Earned") : entry.Progress > 0 ? $"{entry.Progress} / {entry.Target}" : Tr("Locked"), 13, muted));
            page.Children.Add(new Border { Background = surface, Padding = new Thickness(16), Child = words, CornerRadius = new CornerRadius(4) });
        }
    }

    void BuildSetup()
    {
        page.Children.Add(Text(Tr("Game setup"), 26)); page.Children.Add(Text(GameText(controller.GetReadiness().Summary)));
        var button = Button(Tr("Run setup"), "setup-start", () => _ = SetupAsync()); button.IsEnabled = !busy && !controller.HasChanges; page.Children.Add(button);
        if (setup is not null) page.Children.Add(Button(Tr("Cancel setup"), "setup-cancel", () => setup.Cancel()));
    }

    async Task SetupAsync()
    {
        if (busy) return;
        setup = new CancellationTokenSource(); busy = true; Navigate("setup");
        // A status line queued just before setup ends must not replace its outcome.
        var gate = new ProgressGate<OperationProgress>(value => Notify(value.Detail));
        try
        {
            await controller.SetupAsync(new Progress<OperationProgress>(value => Dispatcher.UIThread.Post(() => gate.Report(value))), setup.Token);
            gate.Close(); controller.Reload(); Notify(Tr("Setup complete."));
        }
        catch (OperationCanceledException) { gate.Close(); Notify(Tr("Setup cancelled.")); }
        catch (Exception error) { gate.Close(); Notify(error.Message); }
        finally { gate.Close(); setup.Dispose(); setup = null; busy = false; Navigate(current); }
    }

    async Task LaunchAsync(bool isResume)
    {
        if (busy) return;
        try
        {
            FlushPendingEdit();
            CommitExtensionsNow();
            if (controller.HasChanges) throw new InvalidOperationException(Tr("Some settings could not be saved, so the game was not started."));
            var plan = controller.BuildLaunchPlan(isResume);
            var backupNote = BackupBeforePlay();
            inputTimer.Stop();
            controllerSession?.Backend?.Suspend();
            StopJukebox();   // the game's own sound takes over
            busy = true; Refresh(); Notify(TrF($"Game running.{backupNote}"));
            sounds.Play(UiSound.Launch);
            lastRunError = null;
            await launches.RunAsync(plan);
            controller.ReloadIfClean(); Notify(Tr("Game closed."));
        }
        catch (Exception error) { sounds.Play(UiSound.Error); lastRunError = error.Message; Notify(error.Message + (DiagnosticsDirectory() is { } logs ? TrF($" Logs: {logs}") : "")); }
        finally { busy = false; Navigate(current); }
    }

    void Refresh()
    {
        profiles.IsEnabled = !busy && updateOperation is null;
        foreach (var control in editControls) control.IsEnabled = !busy && !unavailable.Contains(control);
        if (!busy && updateOperation is null) CommitExtensionsNow();
        if (undo is not null)
        {
            undo.IsEnabled = !busy && controller.CanUndo;
            ToolTip.SetTip(undo, controller.UndoDescription is { } last ? TrF($"Undo: {last}") : Tr("Nothing to undo yet."));
        }
        foreach (var check in checkButtons) check.IsEnabled = !busy && updateOperation is null;
        try
        {
            var readiness = controller.GetReadiness();
            // A choice made elsewhere (or a file that appeared) changes what the Play page asks for: redraw it.
            if (current == "play" && string.Join("|", readiness.Choose.Where(id => controller.Definition.Options.Any(option => option.Id == id))) != playChooseKey)
                Dispatcher.UIThread.Post(() => Navigate("play"));
            var ready = !busy && !controller.HasChanges && readiness.Ready;
            if (play is not null) play.IsEnabled = ready;
            if (resume is not null) resume.IsEnabled = ready;
        }
        catch (Exception error) { if (play is not null) play.IsEnabled = false; if (resume is not null) resume.IsEnabled = false; Notify(error.Message); }
        if (!busy && updateOperation is null) UpdateChecks();
    }
    void Try(Action action) { try { action(); } catch (Exception error) { Notify(error.Message); } finally { Refresh(); } }
    void Notify(string message) => Notify(message, false);
    void Notify(string message, bool error) { status.Text = message; status.Foreground = error ? errorBrush : muted; }
    public void RequestClose() { if (updateOperation is not null) { updateOperation.Cancel(); Notify(Tr("Cancelling the update safely; close again when it finishes.")); } else if (setup is not null) { setup.Cancel(); Notify(Tr("Cancelling setup; close again when it finishes.")); } else Notify(Tr("Some settings could not be saved.")); }
    // ---------- updates (only for adapters that implement IUpdatableGame) ----------

    async Task StartUpdatesAsync()
    {
        var service = updates!;
        try
        {
            if (service.FinishPending() is { } finished)
                Notify(finished.PreviousStillPresent
                    ? TrF($"Updated to {finished.Version}. Your settings and saves came along; the previous version stays in {finished.PreviousDirectory} until you remove it.")
                    : TrF($"Updated to {finished.Version}. Your settings and saves came along."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        await QuietUpdateCheckAsync();
    }

    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    bool quietCheckRunning;
    Button? playUpdate;
    TextBlock? updateAutomatic;

    /// <summary>The launcher's own check (0.31.0): at start, again after a failure, and every few hours while no game runs.
    /// A timer calls this; it does nothing until <see cref="UpdateService.QuietCheckDue"/>.</summary>
    public void CheckForUpdatesWhenDue()
    {
        if (updates is null || !updatesStarted || quietCheckRunning || busy || updateOperation is not null || updateInstalled is not null) return;
        if (updates.QuietCheckDue) _ = QuietUpdateCheckAsync();
    }

    async Task QuietUpdateCheckAsync()
    {
        if (quietCheckRunning) return;
        quietCheckRunning = true;
        UpdateCheck? quiet;
        try { quiet = await updates!.QuietCheckAsync(); }
        finally { quietCheckRunning = false; }
        if (updateAutomatic is not null) updateAutomatic.Text = updates.AutomaticCheckLine() ?? "";
        if (quiet?.Latest is not { } latest || updateOperation is not null || updateInstalled is not null) return;
        if (updateCheck?.Latest is { } known && known.Version >= latest.Version) { ShowUpdateNotice(); return; }   // already said
        updateCheck = quiet;
        ShowUpdateNotice();
        if (current == "updates") Navigate("updates");
        else Notify(TrF($"Version {latest.Version} is available. Open Updates to read what's new."));
    }

    /// <summary>The lasting signs of a new version: the sidebar link and the button beside Play (the only one on a phone,
    /// which has no sidebar). They go when it is installed or skipped.</summary>
    void ShowUpdateNotice()
    {
        var latest = updateInstalled is null && updateCheck is { IsNewer: true, Latest: { } found } && !updates!.IsSkipped(found) ? found : null;
        announced = latest?.Version.ToString();
        foreach (var button in rail.Children.OfType<Button>().Where(button => button.Name == "nav:updates")) button.Content = UpdatesTitle();
        if (playUpdate is null) return;
        playUpdate.Content = latest is null ? "" : TrF($"Version {latest.Version} is available");
        playUpdate.IsVisible = latest is not null;
        fitStage?.Invoke();
    }

    string? InstallBlockedReason()
    {
        var reason = updates?.CannotInstallReason;
        if (reason is null && busy) reason = Tr("Wait for the game or setup to finish before updating.");
        if (reason is null && controller.HasChanges) reason = Tr("Some settings are not saved yet.");
        return reason;
    }

    void BuildUpdates()
    {
        var service = updates!;
        page.Children.Add(Text(Tr("Updates"), 26));
        page.Children.Add(Text(Tr("Nothing is downloaded or installed until you choose to."), 14, muted));
        var thisVersion = Text(TrF($"This version: {(service.CurrentVersion?.ToString() ?? LauncherVersion())}"));
        thisVersion.Name = "update-version";
        page.Children.Add(thisVersion);
        if (service.ManagedByRecompLauncher)
        {
            var managed = Text(Tr(UpdateService.RecompLauncherNote), 14);
            managed.Name = "update-managed";
            page.Children.Add(managed);
            return;
        }
        var latest = updateCheck?.Latest;
        var skipped = latest is not null && service.IsSkipped(latest);
        var summary = updateInstalled is { } installed ? TrF($"Version {installed.Version} is installed. Restart to start using it.")
            : updateCheck is null ? Tr("Check to see whether a newer version is available.")
            : UpdateSummary(updateCheck) + (updateCheck.IsNewer && skipped ? Tr(" · you skipped this version") : "");
        var heading = Text(summary, 18, updateCheck?.IsNewer == true || updateInstalled is not null ? accent : foreground);
        heading.Name = "update-summary";
        page.Children.Add(heading);
        if (latest is not null && updateInstalled is null)
        {
            page.Children.Add(Text(latest.Title, 14, muted));
            var notes = new TextBlock { Name = "update-notes", Text = latest.Notes.Length == 0 ? Tr("This release has no notes.") : latest.Notes, TextWrapping = TextWrapping.Wrap, Foreground = foreground, FontSize = 13 };
            page.Children.Add(new Border { Background = surface, Padding = new Thickness(16), CornerRadius = new CornerRadius(4), MaxHeight = 260,
                Child = new ScrollViewer { Content = notes, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } });
        }
        updateDetail = Text(updateMessage == summary ? "" : updateMessage ?? "", 13, muted);
        updateDetail.Name = "update-detail";
        page.Children.Add(updateDetail);
        updateProgress = new ProgressBar { Name = "update-progress", IsVisible = updateOperation is not null, IsIndeterminate = true, Minimum = 0, Maximum = 100, Height = 8 };
        page.Children.Add(updateProgress);
        var actions = new WrapPanel();
        if (updateInstalled is not null)
        {
            var restart = Button(Tr("Restart now"), "update-restart", RestartIntoUpdate); restart.Background = accent; restart.Foreground = background;
            actions.Children.Add(restart);
        }
        else if (updateOperation is not null) actions.Children.Add(Button(Tr("Cancel"), "update-cancel", () => updateOperation?.Cancel()));
        else
        {
            var newer = updateCheck?.IsNewer == true;
            var reason = service.OpensInBrowser ? null : InstallBlockedReason();
            if (newer && service.OpensInBrowser)
            {
                var download = Button(Tr("Download in the browser"), "update-download", () => _ = OpenUpdateAsync(() => service.DownloadAddress(latest!),
                    Tr("Opened the download in your browser. When it finishes, open the file to install it over this app.")));
                download.Background = accent; download.Foreground = background;
                actions.Children.Add(download);
            }
            else if (newer)
            {
                var install = Button(Tr("Download and install"), "update-install", () => _ = InstallUpdateAsync());
                install.Background = accent; install.Foreground = background; install.IsEnabled = reason is null;
                actions.Children.Add(install);
            }
            actions.Children.Add(Button(updateCheck is null ? Tr("Check for updates") : Tr("Check again"), "update-check", () => _ = CheckUpdatesAsync()));
            if (newer && !skipped) actions.Children.Add(Button(Tr("Skip this version"), "update-skip", SkipUpdate));
            if (service.OpensInBrowser && updateCheck?.PublishedReleases > 0)
                actions.Children.Add(Button(Tr("Open the release page"), "update-page", () => _ = OpenUpdateAsync(() => service.ReleasePage(latest), Tr("Opened the release page in your browser."))));
            if (newer && reason is not null) page.Children.Add(Text(reason, 13, muted));
        }
        page.Children.Add(actions);
        page.Children.Add(LabeledSwitch("update-check-on-start", Tr("Check for updates when the launcher starts"), service.Preferences.CheckOnStart, on =>
        {
            try { service.SetCheckOnStart(on); if (updateAutomatic is not null) updateAutomatic.Text = service.AutomaticCheckLine() ?? ""; Notify(on ? Tr("The launcher will check for updates when it starts.") : Tr("The launcher will not check for updates on its own.")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify(TrF($"Could not save that choice: {error.Message}"), true); }
        }));
        updateAutomatic = Text(service.AutomaticCheckLine() ?? "", 13, muted);
        updateAutomatic.Name = "update-automatic";
        page.Children.Add(updateAutomatic);
        page.Children.Add(Text(service.OpensInBrowser
            ? Tr("Your browser downloads the new version, and Android installs it over this app. Do not remove this app first: your settings and saves stay only if the new version is installed over it.")
            : Tr("Updates install beside this folder as a new version folder. Your settings and saves stay in your user data folder and are never deleted, and this version stays in place as a fallback. Downloads are refused unless they match their published SHA-256 checksum."), 13, muted));
    }

    /// <summary>Android: the browser downloads, Android installs. Nothing to wait for here.</summary>
    async Task OpenUpdateAsync(Func<Uri> address, string opened)
    {
        try { if (await OpenPageAsync(address())) Notify(opened); }
        catch (UpdateException error) { Notify(error.Message, true); }
    }

    async Task RunUpdateOperationAsync(Func<CancellationToken, Task> work)
    {
        if (updateOperation is not null) return;
        updateOperation = new CancellationTokenSource();
        var operation = updateOperation;
        updateMessage = null;
        Navigate("updates");
        foreach (var button in rail.Children.OfType<Button>().Concat(checkButtons)) button.IsEnabled = false;
        navigation.IsEnabled = false;
        try { await work(operation.Token); }
        catch (OperationCanceledException) { updateMessage = Tr("Cancelled. Nothing was changed."); }
        catch (UpdateException error) { updateMessage = error.Message; }
        catch (Exception error) { updateMessage = TrF($"The update stopped: {error.Message}"); }
        finally
        {
            updateOperation = null;
            operation.Dispose();
            foreach (var button in rail.Children.OfType<Button>().Concat(checkButtons)) button.IsEnabled = true;
            navigation.IsEnabled = true;
            if (updateMessage is not null) Notify(updateMessage);
            Navigate(current);
        }
    }

    Task CheckUpdatesAsync() => RunUpdateOperationAsync(async token =>
    {
        if (updateDetail is not null) updateDetail.Text = Tr("Checking for a newer version…");
        updateCheck = await updates!.CheckAsync(token);
        ShowUpdateNotice();
        updateMessage = !updateCheck.IsNewer ? UpdateSummary(updateCheck)
            : updates.OpensInBrowser ? Tr("Read what's new, then choose Download in the browser.") : Tr("Read what's new, then choose Download and install.");
    });

    async Task InstallUpdateAsync()
    {
        if (InstallBlockedReason() is { } reason) { Notify(reason); return; }
        if (updateCheck?.Latest is not { } release || !updateCheck.IsNewer) return;
        await RunUpdateOperationAsync(async token =>
        {
            var progress = new Progress<UpdateProgress>(value => Dispatcher.UIThread.Post(() =>
            {
                if (updateOperation is null || updateProgress is null || updateDetail is null) return;   // a late report must not overwrite the result
                updateProgress.IsIndeterminate = value.Fraction is null;
                if (value.Fraction is { } fraction) updateProgress.Value = fraction * 100;
                updateDetail.Text = value.Phase == "Downloading" ? TrF($"Downloading · {value.Done / 1048576.0:0.0} of {value.Total / 1048576.0:0.0} MB")
                    : value is { Phase: "Carrying your files", Total: > 1 } ? TrF($"Carrying your files · {value.Done:N0} of {value.Total:N0}") : Tr(value.Phase) + "…";
            }));
            updateInstalled = await updates!.DownloadAndInstallAsync(release, progress, token);
            ShowUpdateNotice();
            updateMessage = TrF($"Installed and verified {release.Version} in {updateInstalled.NewDirectory}. {string.Join(" ", updateInstalled.Warnings)}").Trim();
        });
    }

    void SkipUpdate()
    {
        if (updateCheck?.Latest is not { } latest) return;
        try
        {
            updates!.SkipVersion(latest.Version);
            ShowUpdateNotice();
            updateMessage = TrF($"Version {latest.Version} will not be announced at start-up. A later version will be.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { updateMessage = TrF($"Could not save that choice: {error.Message}"); }
        Notify(updateMessage);
        Navigate("updates");
    }

    void RestartIntoUpdate()
    {
        if (updateInstalled is null) return;
        try
        {
            UpdateService.StartInstalledLauncher(updateInstalled);
            if (Application.Current?.ApplicationLifetime is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
            else if (TopLevel.GetTopLevel(this) is Window window) window.Close();
        }
        catch (Exception error) { Notify(TrF($"Could not start the new version: {error.Message} Start it from {updateInstalled.NewDirectory}.")); }
    }

    record ProfileItem(ProfileDescriptor Profile) { public override string ToString() => GameText(Profile.Title); }
    record PageItem(string Id, string Title) { public override string ToString() => Title; }
}
