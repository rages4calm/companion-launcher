using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Input;
using Avalonia.Threading;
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
    readonly StackPanel rail = new() { Spacing = 10, Margin = new Thickness(16) };
    readonly StackPanel footer = new() { Spacing = 8, Margin = new Thickness(16) };
    readonly TextBlock status = new() { Name = "status", TextWrapping = TextWrapping.Wrap };
    readonly ComboBox profiles = new() { Name = "profiles", MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly ComboBox navigation = new() { Name = "navigation", HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Dictionary<string, string> pages = new();
    readonly Grid layout = new() { ColumnDefinitions = new ColumnDefinitions("220,*"), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
    readonly IBrush background, surface, foreground, muted, accent;
    readonly List<Control> editControls = new();
    Button? apply, revert, play, resume;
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
    public bool CanClose => !controller.HasChanges && editErrors.Count == 0 && setup is null && updateOperation is null;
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
    {
        this.controller = controller;
        this.launches = launches;
        InitializeExtensions(controllerBackend);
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
        pages.Add("play", "Play");
        foreach (var section in controller.Definition.Options.Select(option => option.Section).Distinct().Where(section => !IsOwnSection(section))) pages.Add("section:" + section, section);
        AddExtensionPages();
        if (controller.Definition.HasSetup) pages.Add("setup", "Game setup");
        if (controller.Definition.HasAchievements) pages.Add("achievements", "Achievements");
        if (updates is { PlatformPublished: true }) pages.Add("updates", "Updates");
        try { library = controller.ReadLibrary(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { library = Array.Empty<LibraryDocument>(); }
        if (library.Count > 0) pages.Add("library", "Manual & extras");
        KeyDown += ReaderKeys;

        rail.Children.Add(Text(controller.Definition.Title, 22, accent));
        rail.Children.Add(Text("COMPANION", 12, muted));
        foreach (var pair in pages) { var id = pair.Key; rail.Children.Add(Button(pair.Value, "nav:" + id, () => Navigate(id))); }
        Grid.SetRowSpan(rail, 4); layout.Children.Add(rail);
        var header = new StackPanel { Spacing = 8, Margin = new Thickness(20, 16) };
        header.Children.Add(Text(controller.Definition.Title, 22));
        header.Children.Add(profiles);
        Place(header, 1, 0);
        profiles.ItemsSource = controller.Profiles.Select(profile => new ProfileItem(profile)).ToArray();
        profiles.SelectedIndex = 0;
        profiles.SelectionChanged += (_, _) =>
        {
            if (changingProfile || profiles.SelectedItem is not ProfileItem item) return;
            Try(() => { if (editErrors.Count > 0) throw new InvalidOperationException("Correct or revert invalid input before switching profiles."); controller.SelectProfile(item.Profile.Id); Navigate(current); });
            changingProfile = true;
            profiles.SelectedIndex = controller.Profiles.ToList().FindIndex(profile => profile.Id == controller.Profile.Id);
            changingProfile = false;
        };
        navigation.ItemsSource = pages.Select(pair => new PageItem(pair.Key, pair.Value)).ToArray();
        navigation.SelectedIndex = 0;
        navigation.SelectionChanged += (_, _) => { if (navigation.SelectedItem is PageItem item && item.Id != current) Navigate(item.Id); };
        navigation.Margin = new Thickness(20, 0);
        Place(navigation, 1, 1);
        Place(new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, 1, 2);
        footer.Children.Add(status);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        apply = Button("Apply settings", "apply", () => Try(() => { if (editErrors.Count > 0) throw new InvalidOperationException(editErrors.Values.First()); controller.Apply(); Navigate(current); Notify("Settings applied."); }));
        revert = Button("Revert", "revert", () => Try(() => { controller.Reload(); editErrors.Clear(); Navigate(current); Notify("Saved settings reloaded."); }));
        actions.Children.Add(revert); actions.Children.Add(apply); footer.Children.Add(actions);
        Place(footer, 1, 3);
        Content = layout;
        SizeChanged += (_, _) => UpdateResponsiveLayout();
        Navigate("play");
        if (updates is { PlatformPublished: true }) AttachedToVisualTree += (_, _) => { if (!updatesStarted) { updatesStarted = true; _ = StartUpdatesAsync(); } };
    }

    static IBrush Brush(string value, string fallback) { try { return new SolidColorBrush(Color.Parse(value)); } catch (FormatException) { return new SolidColorBrush(Color.Parse(fallback)); } }
    void Place(Control control, int column, int row) { Grid.SetColumn(control, column); Grid.SetRow(control, row); layout.Children.Add(control); }
    TextBlock Text(string value, double size = 14, IBrush? color = null) => new() { Text = value, FontSize = size, Foreground = color ?? foreground, TextWrapping = TextWrapping.Wrap };
    Button Button(string text, string name, Action click)
    {
        var button = new Button { Name = name, Content = text, Padding = new Thickness(16, 10), Margin = new Thickness(0, 0, 8, 4), MinHeight = 44, HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Click += (_, _) => click(); return button;
    }

    void UpdateResponsiveLayout()
    {
        var compact = Bounds.Width < 700;
        rail.IsVisible = !compact; navigation.IsVisible = compact;
        layout.ColumnDefinitions[0].Width = new GridLength(compact ? 0 : 220);
    }

    public void Navigate(string id)
    {
        if (!pages.ContainsKey(id)) throw new ArgumentException("Unknown launcher page.");
        LeavingPage(id);
        current = id;
        navigation.SelectedIndex = pages.Keys.ToList().IndexOf(id);
        foreach (var button in rail.Children.OfType<Button>())
        {
            button.Background = button.Name == "nav:" + id ? accent : surface;
            button.Foreground = button.Name == "nav:" + id ? background : foreground;
        }
        page.Children.Clear(); editControls.Clear(); play = resume = null; updateDetail = null; updateProgress = null;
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
        catch (Exception error) { page.Children.Add(Text("Could not open this page", 22)); page.Children.Add(Text(error.Message)); Notify(error.Message); }
        Refresh(); UpdateResponsiveLayout();
    }

    void BuildPlay()
    {
        page.Children.Add(Text("Ready to play", 28));
        page.Children.Add(Text(controller.Definition.Description, 14, muted));
        page.Children.Add(Text(controller.Profile.Title, 18, accent));
        page.Children.Add(Text(controller.GetReadiness().Summary));
        var actions = new WrapPanel();
        play = Button("Play", "play", () => _ = LaunchAsync(false)); play.Background = accent; play.Foreground = background;
        actions.Children.Add(play);
        if (controller.Definition.CanResume) { resume = Button("Resume quick save", "resume", () => _ = LaunchAsync(true)); actions.Children.Add(resume); }
        page.Children.Add(actions);
        AddPlayExtras();
        foreach (var pair in pages.Where(pair => pair.Key != "play"))
        {
            var id = pair.Key;
            page.Children.Add(Button(pair.Value, "open:" + id, () => Navigate(id)));
        }
    }

    void BuildOptions(string section)
    {
        page.Children.Add(Text(section, 26));
        foreach (var option in controller.Definition.Options.Where(option => option.Section == section)) AddOptionCard(option);
    }

    void AddOptionCard(OptionDefinition option)
    {
        {
            var value = controller.Snapshot.Values[option.Id];
            var card = new StackPanel { Spacing = 8 };
            card.Children.Add(Text(option.Label, 16));
            if (option.Help.Length > 0) card.Children.Add(Text(option.Help, 13, muted));
            Control input;
            if (option.Kind == OptionKind.Boolean)
            {
                var control = new CheckBox { Content = "Enabled", IsChecked = value.GetBoolean() };
                control.IsCheckedChanged += (_, _) => Edit(option.Id, OptionValue.From(control.IsChecked == true)); input = control;
            }
            else if (option.Kind == OptionKind.Integer)
            {
                var control = new NumericUpDown { Minimum = option.Minimum ?? int.MinValue, Maximum = option.Maximum ?? int.MaxValue, Value = value.GetInt32(), Increment = 1, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Stretch };
                control.ValueChanged += (_, _) =>
                {
                    if (control.Value is not { } number || decimal.Truncate(number) != number) { editErrors[option.Id] = option.Label + ": enter a whole number."; Notify(editErrors[option.Id]); Refresh(); }
                    else Edit(option.Id, OptionValue.From((int)number));
                }; input = control;
            }
            else if (option.Kind == OptionKind.Choice)
            {
                var choices = option.Choices!.Select(choice => new ChoiceDisplay(choice)).ToArray();
                var control = new ComboBox { ItemsSource = choices, SelectedIndex = Array.FindIndex(choices, choice => choice.Item.Value == value.GetString()), HorizontalAlignment = HorizontalAlignment.Stretch };
                control.SelectionChanged += (_, _) => { if (control.SelectedItem is ChoiceDisplay choice) Edit(option.Id, OptionValue.From(choice.Item.Value)); }; input = control;
            }
            else
            {
                var control = new TextBox { Text = value.GetString(), MaxLength = 16384 };
                control.TextChanged += (_, _) => Edit(option.Id, OptionValue.From(control.Text ?? "")); input = control;
            }
            input.Name = "option:" + option.Id; editControls.Add(input); card.Children.Add(input);
            page.Children.Add(new Border { Background = surface, Padding = new Thickness(16), CornerRadius = new CornerRadius(4), Child = card });
        }
    }

    void Edit(string id, JsonElement value)
    {
        try { controller.SetOption(id, value); editErrors.Remove(id); Notify("Unapplied changes."); }
        catch (Exception error) { editErrors[id] = error.Message; Notify(error.Message); }
        Refresh();
    }

    void BuildLibrary()
    {
        page.Children.Add(Text("Manual & extras", 26));
        page.Children.Add(Text("The documents that came with the game. Use the arrow keys to turn pages.", 14, muted));
        foreach (var document in library)
        {
            var words = new StackPanel { Spacing = 8 };
            words.Children.Add(Text(document.Title, 18));
            var count = document.Pages.Count(File.Exists);
            words.Children.Add(Text((string.IsNullOrWhiteSpace(document.Description) ? "" : document.Description + "  ·  ") + (count == 1 ? "1 page" : count + " pages"), 14, muted));
            var id = document.Id;
            words.Children.Add(Button("Read", "read:" + id, () => { reading = id; readingPage = 0; Navigate("library"); }));
            page.Children.Add(new Border { Background = surface, Padding = new Thickness(16), Child = words, CornerRadius = new CornerRadius(4) });
        }
    }

    void BuildReader()
    {
        var document = library.FirstOrDefault(item => item.Id == reading) ?? throw new InvalidOperationException("That document is no longer available.");
        var files = document.Pages.Where(File.Exists).ToList();
        readingPage = Math.Clamp(readingPage, 0, files.Count - 1);
        page.Children.Add(Text(document.Title, 24));
        var actions = new WrapPanel();
        actions.Children.Add(Button("All documents", "library-all", () => { reading = null; Navigate("library"); }));
        var previous = Button("Previous", "page-previous", () => Turn(-1)); previous.IsEnabled = readingPage > 0;
        var next = Button("Next", "page-next", () => Turn(1)); next.IsEnabled = readingPage < files.Count - 1; next.Background = accent; next.Foreground = background;
        actions.Children.Add(previous); actions.Children.Add(next);
        actions.Children.Add(Text($"Page {readingPage + 1} of {files.Count}", 14, muted));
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
        page.Children.Add(Text(snapshot.Title, 26));
        page.Children.Add(Text($"{snapshot.Entries.Count(entry => entry.UnlockedAt > 0)} of {snapshot.Entries.Count} earned", 16, accent));
        page.Children.Add(Button("Refresh progress", "refresh-achievements", () => Navigate("achievements")));
        foreach (var entry in snapshot.Entries)
        {
            var words = new StackPanel { Spacing = 8 };
            words.Children.Add(Text((entry.UnlockedAt > 0 ? "★  " : "○  ") + entry.Title, 18, entry.UnlockedAt > 0 ? accent : foreground));
            words.Children.Add(Text(entry.Description, 14, muted));
            words.Children.Add(Text(entry.UnlockedAt > 0 ? "Earned" : entry.Progress > 0 ? $"{entry.Progress} / {entry.Target}" : "Locked", 13, muted));
            page.Children.Add(new Border { Background = surface, Padding = new Thickness(16), Child = words, CornerRadius = new CornerRadius(4) });
        }
    }

    void BuildSetup()
    {
        page.Children.Add(Text("Game setup", 26)); page.Children.Add(Text(controller.GetReadiness().Summary));
        var button = Button("Run setup", "setup-start", () => _ = SetupAsync()); button.IsEnabled = !busy && !controller.HasChanges && editErrors.Count == 0; page.Children.Add(button);
        if (setup is not null) page.Children.Add(Button("Cancel setup", "setup-cancel", () => setup.Cancel()));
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
            gate.Close(); controller.Reload(); Notify("Setup complete.");
        }
        catch (OperationCanceledException) { gate.Close(); Notify("Setup cancelled."); }
        catch (Exception error) { gate.Close(); Notify(error.Message); }
        finally { gate.Close(); setup.Dispose(); setup = null; busy = false; Navigate(current); }
    }

    async Task LaunchAsync(bool isResume)
    {
        if (busy) return;
        try
        {
            var plan = controller.BuildLaunchPlan(isResume);
            var backupNote = BackupBeforePlay();
            inputTimer.Stop();
            controllerSession?.Backend?.Suspend();
            busy = true; Refresh(); Notify("Game running." + backupNote);
            lastRunError = null;
            await launches.RunAsync(plan);
            controller.ReloadIfClean(); Notify("Game closed.");
        }
        catch (Exception error) { lastRunError = error.Message; Notify(error.Message + (DiagnosticsDirectory() is { } logs ? " Logs: " + logs : "")); }
        finally { busy = false; Navigate(current); }
    }

    void Refresh()
    {
        profiles.IsEnabled = !busy && updateOperation is null;
        foreach (var control in editControls) control.IsEnabled = !busy;
        if (apply is not null) apply.IsEnabled = !busy && controller.HasChanges && editErrors.Count == 0;
        if (revert is not null) revert.IsEnabled = !busy && (controller.HasChanges || editErrors.Count > 0);
        try
        {
            var ready = !busy && !controller.HasChanges && editErrors.Count == 0 && controller.GetReadiness().Ready;
            if (play is not null) play.IsEnabled = ready;
            if (resume is not null) resume.IsEnabled = ready;
        }
        catch (Exception error) { if (play is not null) play.IsEnabled = false; if (resume is not null) resume.IsEnabled = false; Notify(error.Message); }
    }
    void Try(Action action) { try { action(); } catch (Exception error) { Notify(error.Message); } finally { Refresh(); } }
    void Notify(string message) { status.Text = message; status.Foreground = muted; }
    public void RequestClose() { if (updateOperation is not null) { updateOperation.Cancel(); Notify("Cancelling the update safely; close again when it finishes."); } else if (setup is not null) { setup.Cancel(); Notify("Cancelling setup; close again when it finishes."); } else Notify("Apply or revert your changes before closing."); }
    // ---------- updates (only for adapters that implement IUpdatableGame) ----------

    async Task StartUpdatesAsync()
    {
        var service = updates!;
        try
        {
            if (service.FinishPending() is { } finished)
                Notify(finished.PreviousStillPresent
                    ? $"Updated to {finished.Version}. Your settings and saves came along; the previous version stays in {finished.PreviousDirectory} until you remove it."
                    : $"Updated to {finished.Version}. Your settings and saves came along.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var quiet = await service.QuietCheckAsync();
        if (quiet?.Latest is not { } latest) return;
        updateCheck ??= quiet;
        foreach (var button in rail.Children.OfType<Button>().Where(button => button.Name == "nav:updates")) button.Content = "Updates · " + latest.Version;
        if (current == "updates") Navigate("updates");
        else Notify($"Version {latest.Version} is available. Open Updates to read what's new.");
    }

    string? InstallBlockedReason()
    {
        var reason = updates?.CannotInstallReason;
        if (reason is null && busy) reason = "Wait for the game or setup to finish before updating.";
        if (reason is null && (controller.HasChanges || editErrors.Count > 0)) reason = "Apply or revert your settings before updating.";
        return reason;
    }

    void BuildUpdates()
    {
        var service = updates!;
        page.Children.Add(Text("Updates", 26));
        page.Children.Add(Text("Nothing is downloaded or installed until you choose to.", 14, muted));
        page.Children.Add(Text("This version: " + (service.CurrentVersion?.ToString() ?? "unknown")));
        if (service.ManagedByRecompLauncher)
        {
            var managed = Text(UpdateService.RecompLauncherNote, 14);
            managed.Name = "update-managed";
            page.Children.Add(managed);
            return;
        }
        var latest = updateCheck?.Latest;
        var skipped = latest is not null && service.IsSkipped(latest);
        var summary = updateInstalled is { } installed ? $"Version {installed.Version} is installed. Restart to start using it."
            : updateCheck is null ? "Check to see whether a newer version is available."
            : latest is null ? "No release for this computer was found."
            : updateCheck.IsNewer ? $"Version {latest.Version} is available" + (skipped ? " · you skipped this version" : "")
            : $"You have the latest version ({updateCheck.Current}).";
        var heading = Text(summary, 18, updateCheck?.IsNewer == true || updateInstalled is not null ? accent : foreground);
        heading.Name = "update-summary";
        page.Children.Add(heading);
        if (latest is not null && updateInstalled is null)
        {
            page.Children.Add(Text(latest.Title, 14, muted));
            var notes = new TextBlock { Name = "update-notes", Text = latest.Notes.Length == 0 ? "This release has no notes." : latest.Notes, TextWrapping = TextWrapping.Wrap, Foreground = foreground, FontSize = 13 };
            page.Children.Add(new Border { Background = surface, Padding = new Thickness(16), CornerRadius = new CornerRadius(4), MaxHeight = 260,
                Child = new ScrollViewer { Content = notes, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } });
        }
        updateDetail = Text(updateMessage ?? "", 13, muted);
        updateDetail.Name = "update-detail";
        page.Children.Add(updateDetail);
        updateProgress = new ProgressBar { Name = "update-progress", IsVisible = updateOperation is not null, IsIndeterminate = true, Minimum = 0, Maximum = 100, Height = 8 };
        page.Children.Add(updateProgress);
        var actions = new WrapPanel();
        if (updateInstalled is not null)
        {
            var restart = Button("Restart now", "update-restart", RestartIntoUpdate); restart.Background = accent; restart.Foreground = background;
            actions.Children.Add(restart);
        }
        else if (updateOperation is not null) actions.Children.Add(Button("Cancel", "update-cancel", () => updateOperation?.Cancel()));
        else
        {
            var newer = updateCheck?.IsNewer == true;
            var reason = InstallBlockedReason();
            if (newer)
            {
                var install = Button("Download and install", "update-install", () => _ = InstallUpdateAsync());
                install.Background = accent; install.Foreground = background; install.IsEnabled = reason is null;
                actions.Children.Add(install);
            }
            actions.Children.Add(Button(updateCheck is null ? "Check for updates" : "Check again", "update-check", () => _ = CheckUpdatesAsync()));
            if (newer && !skipped) actions.Children.Add(Button("Skip this version", "update-skip", SkipUpdate));
            if (newer && reason is not null) page.Children.Add(Text(reason, 13, muted));
        }
        page.Children.Add(actions);
        var checkOnStart = new CheckBox { Name = "update-check-on-start", Content = "Check for updates when the launcher starts", IsChecked = service.Preferences.CheckOnStart };
        checkOnStart.IsCheckedChanged += (_, _) =>
        {
            try { service.SetCheckOnStart(checkOnStart.IsChecked == true); Notify(checkOnStart.IsChecked == true ? "The launcher will check for updates when it starts." : "The launcher will not check for updates on its own."); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify("Could not save that choice: " + error.Message); }
        };
        page.Children.Add(checkOnStart);
        page.Children.Add(Text("Updates install beside this folder as a new version folder. Your settings and saves stay in your user data folder and are never deleted, " +
            "and this version stays in place as a fallback. Downloads are refused unless they match their published SHA-256 checksum.", 13, muted));
    }

    async Task RunUpdateOperationAsync(Func<CancellationToken, Task> work)
    {
        if (updateOperation is not null) return;
        updateOperation = new CancellationTokenSource();
        var operation = updateOperation;
        updateMessage = null;
        Navigate("updates");
        foreach (var button in rail.Children.OfType<Button>()) button.IsEnabled = false;
        navigation.IsEnabled = false;
        try { await work(operation.Token); }
        catch (OperationCanceledException) { updateMessage = "Cancelled. Nothing was changed."; }
        catch (UpdateException error) { updateMessage = error.Message; }
        catch (Exception error) { updateMessage = "The update stopped: " + error.Message; }
        finally
        {
            updateOperation = null;
            operation.Dispose();
            foreach (var button in rail.Children.OfType<Button>()) button.IsEnabled = true;
            navigation.IsEnabled = true;
            if (updateMessage is not null) Notify(updateMessage);
            Navigate(current);
        }
    }

    Task CheckUpdatesAsync() => RunUpdateOperationAsync(async token =>
    {
        if (updateDetail is not null) updateDetail.Text = "Checking for a newer version…";
        updateCheck = await updates!.CheckAsync(token);
        updateMessage = updateCheck.IsNewer ? "Read what's new, then choose Download and install." : updateCheck.Latest is null ? "No downloadable release was found." : "Nothing to do.";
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
                updateDetail.Text = value.Phase == "Downloading" ? $"Downloading · {value.Done / 1048576.0:0.0} of {value.Total / 1048576.0:0.0} MB" : value.Phase + "…";
            }));
            updateInstalled = await updates!.DownloadAndInstallAsync(release, progress, token);
            updateMessage = $"Installed and verified {release.Version} in {updateInstalled.NewDirectory}. {string.Join(" ", updateInstalled.Warnings)}".Trim();
        });
    }

    void SkipUpdate()
    {
        if (updateCheck?.Latest is not { } latest) return;
        try
        {
            updates!.SkipVersion(latest.Version);
            foreach (var button in rail.Children.OfType<Button>().Where(button => button.Name == "nav:updates")) button.Content = "Updates";
            updateMessage = $"Version {latest.Version} will not be announced at start-up. A later version will be.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { updateMessage = "Could not save that choice: " + error.Message; }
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
        catch (Exception error) { Notify("Could not start the new version: " + error.Message + " Start it from " + updateInstalled.NewDirectory + "."); }
    }

    record ProfileItem(ProfileDescriptor Profile) { public override string ToString() => Profile.Title; }
    record PageItem(string Id, string Title) { public override string ToString() => Title; }
    record ChoiceDisplay(ChoiceItem Item) { public override string ToString() => Item.Label; }
}
