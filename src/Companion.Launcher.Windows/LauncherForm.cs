using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.RetroAchievements;
using Companion.Launcher.Updates;

namespace Companion.Launcher.Windows;

/// <summary>A reusable launcher window. All game-specific behavior is supplied by its controller.</summary>
public sealed partial class LauncherForm : Form
{
    private readonly LauncherController controller;
    private readonly LauncherPalette palette;
    private readonly FlowLayoutPanel navigation = new();
    private readonly FlowLayoutPanel page = new();
    private Bitmap? backdrop, backdropScaled;
    private readonly Label status = new();
    private readonly ComboBox profiles = new();
    private readonly Button undoButton;
    private readonly Dictionary<string, Button> navigationButtons = new(StringComparer.Ordinal);
    private readonly ToolTip help = new() { AutoPopDelay = 15000 };
    private readonly System.Windows.Forms.Timer gameTimer = new() { Interval = 500 };
    private readonly List<RunningGame> runningGames = [];
    private readonly List<string> sections;
    private CancellationTokenSource? setupCancellation;
    private Button? playButton;
    private Button? resumeButton;
    private Label? readinessLabel;
    private string currentPage = "play";
    private Exception? pageError;
    private bool syncingProfile;
    private readonly UpdateService? updates;
    private readonly bool ownsUpdates;
    private UpdateCheck? updateCheck;
    private UpdateInstallResult? updateInstalled;
    private CancellationTokenSource? updateOperation;
    private string? updateMessage;
    private bool updateMessageError;
    private Label? updateDetail;
    private ProgressBar? updateProgress;
    private Button? updateInstallButton;
    private IReadOnlyList<LibraryDocument> library = Array.Empty<LibraryDocument>();
    private PictureBox? reader;
    private Image? readerImage;
    private Label? readerPosition;

    public LauncherForm(LauncherController controller) : this(controller, null) { }

    /// <param name="controller">The game's launcher controller.</param>
    /// <param name="updateService">
    /// Optional updater. When null and the adapter implements <see cref="IUpdatableGame"/>, one is created.
    /// Games that do not opt in get no Updates page.
    /// </param>
    public LauncherForm(LauncherController controller, UpdateService? updateService) : this(controller, updateService, null) { }

    /// <param name="controller">The game's launcher controller.</param>
    /// <param name="updateService">Optional updater; see the two-argument constructor.</param>
    /// <param name="controllerBackend">
    /// Live controller access for the Controller page. When null and the adapter implements <see cref="IControllerAwareGame"/>,
    /// the SDL3 backend is loaded from the game's folders. Tests pass a <see cref="SimulatedControllerBackend"/>.
    /// </param>
    public LauncherForm(LauncherController controller, UpdateService? updateService, IControllerBackend? controllerBackend)
    {
        this.controller = controller ?? throw new ArgumentNullException(nameof(controller));
        StartLanguage();
        uiContext = new FormSynchronizationContext(this);
        InitializeExtensions(controllerBackend);
        if (updateService is not null) updates = updateService;
        else if (controller.Adapter is IUpdatableGame updatable)
        {
            try { updates = new UpdateService(updatable); ownsUpdates = true; }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { updates = null; }
        }
        palette = new LauncherPalette(controller.Definition.Theme);
        sections = controller.Definition.Options.Select(option => option.Section).Distinct(StringComparer.Ordinal).Where(section => !IsOwnSection(section)).ToList();
        Text = controller.Definition.Title.Contains("Companion", StringComparison.OrdinalIgnoreCase)
            ? controller.Definition.Title : controller.Definition.Title + " Companion";
        var shownVersion = DisplayVersion(controller.Adapter);
        if (shownVersion is not null) Text += " " + shownVersion;
        // The title bar and taskbar show the launcher exe's own icon (its ApplicationIcon), not the generic one.
        if (ExecutableIcon() is { } icon) Icon = icon;
        BackColor = palette.Background;
        ForeColor = palette.Text;
        Font = LauncherPalette.Font();
        SetFirstSize();
        AutoScaleMode = AutoScaleMode.None;   // every size already is in the display's pixels (UiScale)
        StartPosition = FormStartPosition.CenterScreen;
        InitializePlacement();

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(218)));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(98)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(82)));
        Controls.Add(layout);

        navigation.FlowDirection = FlowDirection.TopDown;
        navigation.WrapContents = false;
        navigation.BackColor = palette.Rail;
        navigation.Padding = Pad(0, 28, 0, 20);   // page links run the full rail width; the brand keeps a gutter
        // The rail: pages on top, the version and "Check for updates" pinned at the bottom on every page.
        var rail = new Panel { Dock = DockStyle.Fill, BackColor = palette.Rail, Margin = Padding.Empty, Padding = Padding.Empty };
        rail.Controls.Add(BuildRailViewport());   // scrolls within its own space if the links outgrow it (LauncherForm.Rail.cs)
        rail.Controls.Add(BuildRailFooter());
        layout.Controls.Add(rail, 0, 0);
        layout.SetRowSpan(rail, 3);
        var brand = palette.Label(controller.Definition.Title, 16, palette.Accent);
        brand.Font = LauncherPalette.Font(16, FontStyle.Bold);
        brand.Font = palette.Display(16);
        brand.MaximumSize = new Size(Px(174), 0);
        brand.Margin = Pad(22, 0, 0, 4);
        navigation.Controls.Add(brand);
        var companion = palette.Label("C O M P A N I O N", 8, palette.Muted);
        companion.Margin = Pad(23, 0, 0, 8);
        navigation.Controls.Add(companion);
        navigation.Controls.Add(new Panel { Width = Px(170), Height = Px(22), Margin = Padding.Empty });
        AddNavigation("play", () => Tr("Play"));
        foreach (var section in sections) AddNavigation("section:" + section, () => GameText(section));
        if (controllerSession is not null) AddNavigation("controller", () => Tr("Controller"));
        if (retro is not null) AddNavigation("retroachievements", () => Tr("RetroAchievements"));
        if (controller.Adapter is Companion.Launcher.Music.IMusicPackGame) AddNavigation("music", () => Tr("Music"));
        if (JukeboxGame is not null) AddNavigation("jukebox", () => Tr("Jukebox"));
        if (controller.Adapter is Companion.Launcher.Languages.ILanguageGame) AddNavigation("language", () => Tr("Language"));
        if (controller.Definition.HasAchievements) AddNavigation("achievements", () => Tr("Achievements"));
        if (controller.Adapter is IGameSaves) AddNavigation("saves", () => Tr("Saves"));
        if (controller.Adapter is IGameTools gameTools && LauncherToolLayout.ForToolsPage(gameTools, sections).Count > 0) AddNavigation("tools", () => Tr("Tools"));
        if (controller.Definition.HasSetup) AddNavigation("setup", () => Tr("Game setup"));
        try { library = controller.ReadLibrary(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { library = Array.Empty<LibraryDocument>(); }
        if (library.Count > 0) AddNavigation("library", () => Tr("Manual & extras"));
        if (updates is not null) AddNavigation("updates", UpdatesTitle);
        if (controller.Adapter is IGameCredits) AddNavigation("credits", () => Tr("Credits"));
        Live(() =>
        {
            // The sidebar is as wide as its longest page name needs, within reason (0.20.6).
            var railWidth = Math.Clamp(navigationButtons.Values.Max(RailButton.WidthFor), Px(218), Px(300));
            layout.ColumnStyles[0].Width = railWidth;
            foreach (var link in navigationButtons.Values) link.Width = railWidth;
            brand.MaximumSize = new Size(railWidth - Px(218 - 174), 0);
        });

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = Pad(32, 20, 28, 8), BackColor = palette.Background };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(23)));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(header, 1, 0);
        var label = palette.Label("", 9, palette.Muted);
        Live(() => label.Text = Tr("YOUR GAME"));
        label.Margin = Padding.Empty;
        header.Controls.Add(label, 0, 0);
        headerTitle = label;
        var gameTitle = palette.Label(controller.Definition.Title, 14);
        headerGame = gameTitle;
        gameTitle.Font = LauncherPalette.Font(14, FontStyle.Bold);
        gameTitle.AutoSize = false;
        gameTitle.Dock = DockStyle.Fill;
        gameTitle.AutoEllipsis = true;
        header.Controls.Add(gameTitle, 0, 1);
        var profileLabel = palette.Label("", 9, palette.Muted);
        Live(() => profileLabel.Text = Tr("PROFILE"));
        profileLabel.Margin = Pad(16, 0, 0, 0);
        header.Controls.Add(profileLabel, 1, 0);
        ConfigureChoice(profiles);
        profiles.Dock = DockStyle.Top;
        profiles.Margin = Pad(16, 0, 0, 0);
        Live(() =>
        {
            profiles.AccessibleName = Tr("Game profile");
            syncingProfile = true;
            profiles.Items.Clear();
            foreach (var profile in controller.Profiles) profiles.Items.Add(new ProfileItem(profile));
            SynchronizeProfile();
        });
        profiles.SelectedIndexChanged += ProfileChanged;
        header.Controls.Add(profiles, 1, 1);

        page.Dock = DockStyle.Fill;
        page.FlowDirection = FlowDirection.TopDown;
        page.WrapContents = false;
        page.AutoScroll = true;
        page.Padding = Pad(32, 14, 28, 20);
        page.SizeChanged += (_, _) => ResizePage();
        pageHost.Controls.Add(page);
        layout.Controls.Add(pageHost, 1, 1);
        backdrop = LoadBackdrop(controller.Definition.Theme, palette.Background);
        if (backdrop is not null)
        {
            // The picture stays put behind scrolling content; cards keep their solid surface on top.
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(page, true);
            page.Paint += PaintBackdrop;
            page.BackColor = Color.Transparent;   // labels inherit it, so they show the picture instead of a box
            page.Scroll += (_, _) => page.Invalidate();
            page.Resize += (_, _) => { backdropScaled?.Dispose(); backdropScaled = null; page.Invalidate(); };
        }

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = Pad(32, 12, 28, 12), BackColor = palette.Rail };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(206)));
        status.Dock = DockStyle.Fill;
        status.ForeColor = palette.Muted;
        status.Font = LauncherPalette.Font(10);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.AutoEllipsis = true;
        // The status line, with the controller prompts under it while a controller is connected (0.11.0).
        var statusCell = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = palette.Rail, Height = Px(58) };
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));   // the row is the footer's height, not the panel's default 100 px
        promptStrip = new PromptStrip(palette) { Dock = DockStyle.Bottom, Height = Px(28), BackColor = palette.Rail, Visible = false };
        statusCell.Controls.Add(status);
        statusCell.Controls.Add(promptStrip);
        footer.Controls.Add(statusCell, 0, 0);
        // Changes save the moment they are made; this takes the last one back.
        undoButton = palette.Button(Tr("Undo last change"), UndoLastChange, width: 194);
        undoButton.Name = "undo";
        Live(() => palette.Relabel(undoButton, Tr("Undo last change"), 194));
        footer.Controls.Add(undoButton, 1, 0);
        layout.Controls.Add(footer, 1, 2);

        InitializePad(controllerBackend);
        if (rail.Controls["rail.footer"] is { } languageFooter) languageFooter.Controls.Add(BuildLanguagePicker());
        if (BuildSoundSwitch() is { } soundSwitch && rail.Controls["rail.footer"] is { } railFooter)
        {
            railFooter.Controls.Add(soundSwitch);
            railFooter.Controls.SetChildIndex(soundSwitch, 0);
        }
        ShowPage("play");
        Notify(Tr("Changes save as soon as you make them."));
        gameTimer.Tick += (_, _) => { RefreshRunningGames(); CheckForUpdatesWhenDue(); };
        gameTimer.Start();
        FormClosing += HandleClosing;
        Activated += (_, _) => ReloadAfterExternalChange();
        KeyPreview = true;
        KeyDown += ReaderKeys;
        KeyDown += CreditsKeys;
        InitializeChecks();
        if (updates is not null) Shown += (_, _) => { if (!unseen) StartOnUi(StartUpdatesAsync); };
    }

    /// <summary>The theme's background picture, already faded into the background colour at its opacity
    /// (so painting it is a plain copy), or null when the theme has none or it cannot be read.</summary>
    private static Bitmap? LoadBackdrop(LauncherTheme theme, Color background)
    {
        if (string.IsNullOrWhiteSpace(theme.BackgroundImage) || !File.Exists(theme.BackgroundImage)) return null;
        try
        {
            using var source = Image.FromFile(theme.BackgroundImage);
            var faded = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(faded);
            g.Clear(background);
            var matrix = new System.Drawing.Imaging.ColorMatrix { Matrix33 = (float)Math.Clamp(theme.BackgroundOpacity, 0, 1) };
            using var attributes = new System.Drawing.Imaging.ImageAttributes();
            attributes.SetColorMatrix(matrix);
            g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            return faded;
        }
        catch (Exception error) when (error is OutOfMemoryException or IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Controls given the plain background colour would cover the picture with a box; let it show through.
    /// Cards (surface colour), buttons and inputs keep their own fill.</summary>
    private void ClearBackdropBoxes(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            if (child.BackColor.ToArgb() == palette.Background.ToArgb() && child is Label or Panel or PictureBox) child.BackColor = Color.Transparent;
            ClearBackdropBoxes(child);
        }
    }

    private void PaintBackdrop(object? sender, PaintEventArgs e)
    {
        if (backdrop is null || page.ClientSize.Width <= 0 || page.ClientSize.Height <= 0) return;
        if (backdropScaled is null || backdropScaled.Size != page.ClientSize)
        {
            backdropScaled?.Dispose();
            backdropScaled = new Bitmap(page.ClientSize.Width, page.ClientSize.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(backdropScaled);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            // Cover: fill the page, cropping the picture's longer side around its centre.
            var scale = Math.Max(page.ClientSize.Width / (float)backdrop.Width, page.ClientSize.Height / (float)backdrop.Height);
            var w = backdrop.Width * scale; var h = backdrop.Height * scale;
            g.DrawImage(backdrop, (page.ClientSize.Width - w) / 2, (page.ClientSize.Height - h) / 2, w, h);
        }
        e.Graphics.DrawImageUnscaled(backdropScaled, 0, 0);
    }

    private void AddNavigation(string key, Func<string> title)
    {
        var button = new RailButton(palette, title()) { Size = Px(218, 42), Margin = Pad(0, 0, 0, 2) };
        button.Click += (_, _) => { if (key != currentPage) sounds.Play(UiSound.Page); ShowPage(key); };
        navigationButtons.Add(key, button);
        Live(() => button.Text = button.AccessibleName = title());
        navigation.Controls.Add(button);
    }

    private void ShowPage(string key) => HoldPage(() => BuildPage(key));

    private void BuildPage(string key)
    {
        FlushPendingEdit();   // a typed value is saved before its box goes away
        if (key != currentPage) optionErrors.Clear();
        currentPage = key;
        pageError = null;
        jukeboxDeck = null;
        page.SuspendLayout();
        foreach (var control in page.Controls.Cast<Control>().ToArray()) control.Dispose();
        page.Controls.Clear();
        playButton = resumeButton = playUpdateButton = null;
        updateAutomatic = null;
        stage = null;
        readinessLabel = null;
        LeavingPage();
        languageShown = null;
        availability = null;   // asked again when the page shows an option
        updateDetail = null;
        updateProgress = null;
        updateInstallButton = null;
        reader = null;
        readerPosition = null;
        readerImage?.Dispose();
        readerImage = null;
        var selected = key.StartsWith("document:", StringComparison.Ordinal) ? "library" : key;
        foreach (var entry in navigationButtons)
        {
            if (entry.Value is RailButton link) link.Selected = entry.Key == selected;
        }
        if (navigationButtons.TryGetValue(selected, out var current)) ShowRailLink(current);
        // Drawn before the page is built: a sidebar that scrolled would show a link twice until then.
        navigation.Update();
        foreach (var link in navigationButtons.Values) link.Update();
        try
        {
            if (key == "play") BuildPlayPage();
            else if (key == "achievements") BuildAchievementsPage();
            else if (key == "setup") BuildSetupPage();
            else if (key == "updates") BuildUpdatesPage();
            else if (key == "controller") BuildControllerPage();
            else if (key == "retroachievements") BuildRetroAchievementsPage();
            else if (key == "saves") BuildSavesPage();
            else if (key == "tools") BuildToolsPage();
            else if (key == "music") BuildMusicPage();
            else if (key == "jukebox") BuildJukeboxPage();
            else if (key == "language") BuildLanguagePage();
            else if (key == "library") BuildLibraryPage();
            else if (key == "credits") BuildCreditsPage();
            else if (key.StartsWith("document:", StringComparison.Ordinal)) BuildDocumentPage(key[9..]);
            else BuildOptionsPage(key[8..]);
        }
        catch (Exception error) { ShowPageError(error); }
        // The panel does not count its bottom padding when it scrolls: without this the last row stays cut off by a few pixels.
        if (key != "play" && key != "credits" && reader is null) page.Controls.Add(new Panel { Height = Px(24), Margin = Padding.Empty });
        if (backdrop is not null) ClearBackdropBoxes(page);
        // The Play page's stage runs edge to edge; everything under it keeps the usual gutter.
        page.Padding = key == "play" ? Pad(0, 0, 0, 20) : Pad(32, 14, 28, 20);
        // The stage already says which game this is; other pages keep the name in the header.
        if (headerTitle is not null) headerTitle.Visible = key != "play";
        if (headerGame is not null) headerGame.Visible = key != "play";
        if (key == "play")
            foreach (Control control in page.Controls)
                if (control is not PlayStage) control.Margin = new Padding(control.Margin.Left + Px(32), control.Margin.Top, control.Margin.Right + Px(28), control.Margin.Bottom);
        ResizePage();
        page.ResumeLayout(true);
        if (reader is null) page.AutoScroll = true;
        page.AutoScrollPosition = Point.Empty;
        RefreshActions();
    }

    private void Heading(string title, string description)
    {
        var heading = palette.Label(title, 25, palette.Title);
        heading.Font = palette.Display(25);
        heading.Margin = Pad(0, 0, 0, 10);
        page.Controls.Add(heading);
        if (!string.IsNullOrWhiteSpace(description)) page.Controls.Add(palette.Label(description, 11, palette.Muted));
        page.Controls.Add(new Panel { Height = Px(14), Margin = Padding.Empty });
    }

    private Label? headerTitle, headerGame;
    private Image? heroArt;
    private bool heroArtLoaded;
    private PlayStage? stage;

    private void BuildPlayPage()
    {
        if (!heroArtLoaded)
        {
            heroArtLoaded = true;
            // Key art, or else the faint background picture games set before 0.10.0, shown at full strength here.
            var path = controller.Definition.Theme.HeroImage ?? controller.Definition.Theme.BackgroundImage;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                try { using var stream = new MemoryStream(File.ReadAllBytes(path)); using var source = Image.FromStream(stream); heroArt = new Bitmap(source); }
                catch (Exception error) when (error is OutOfMemoryException or IOException or ArgumentException or UnauthorizedAccessException) { heroArt = null; }
            }
        }
        Readiness? readiness = null;
        try { readiness = controller.GetReadiness(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        stage = new PlayStage(palette, controller.Definition.Theme, controller.Definition.Title, controller.Definition.Description, heroArt);
        page.Controls.Add(stage);
        var profileTitle = palette.Label(GameText(controller.Profile.Title), 13, palette.Accent);
        profileTitle.Font = LauncherPalette.Font(13, FontStyle.Bold);
        profileTitle.BackColor = Color.Transparent;
        profileTitle.Margin = Pad(0, 0, 0, 2);
        stage.Foot.Controls.Add(profileTitle);
        readinessLabel = palette.Label("", 11);
        readinessLabel.BackColor = Color.Transparent;
        readinessLabel.Margin = Pad(0, 0, 0, 12);
        stage.Foot.Controls.Add(readinessLabel);
        var actions = new FlowLayoutPanel { WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.Transparent, Margin = Padding.Empty };
        stage.Foot.Controls.Add(actions);
        // One loud action that follows the state: until the game has what it needs it is "Choose …", then Play.
        var first = readiness?.Choose.Select(id => controller.Definition.Options.FirstOrDefault(option => option.Id == id)).OfType<OptionDefinition>().FirstOrDefault(option => option.Kind == OptionKind.Path);
        if (readiness is { Ready: false } && first is not null)
        {
            var choose = palette.Button(TrF($"Choose {LowerFirst(first.Label)}…"), () =>
            {
                var current = controller.Snapshot.Values.TryGetValue(first.Id, out var saved) && saved.ValueKind == System.Text.Json.JsonValueKind.String ? saved.GetString() ?? "" : "";
                if (PickFor(first, current) is not { } chosen) return;
                CommitOption(first, System.Text.Json.JsonSerializer.SerializeToElement(chosen));
                if (IsHandleCreated) BeginInvoke(RebuildPage); else RebuildPage();
            }, primary: true, width: 240);
            choose.Name = "play.primary-choose";
            choose.Height = Px(52);
            actions.Controls.Add(choose);
        }
        playButton = palette.Button(Tr("Play"), () => Launch(false), primary: readiness is not { Ready: false } || first is null, width: 200);
        playButton.Height = Px(52);
        playButton.Font = palette.Display(13);
        actions.Controls.Add(playButton);
        if (controller.Definition.CanResume)
        {
            resumeButton = palette.Button(Tr("Resume quick save"), () => Launch(true), width: 208);
            resumeButton.Height = Px(52);
            actions.Controls.Add(resumeButton);
        }
        if (updates is not null)
        {
            playUpdateButton = palette.Button("", () => ShowPage("updates"), width: 208);
            playUpdateButton.Name = "play.update";
            playUpdateButton.Height = Px(52);
            playUpdateButton.Visible = false;
            actions.Controls.Add(playUpdateButton);
            ShowUpdateNotice();
        }
        if (readiness is not null) AddPlayChoices(readiness);
        var profileDetails = new[]
        {
            string.IsNullOrWhiteSpace(controller.Profile.EditionId) ? null : TrF($"Edition: {controller.Profile.EditionId}"),
            string.IsNullOrWhiteSpace(controller.Profile.SeedId) ? null : TrF($"Seed: {controller.Profile.SeedId}")
        }.Where(value => value is not null);
        if (profileDetails.Any()) page.Controls.Add(palette.Label(string.Join("  ·  ", profileDetails), 10, palette.Muted));
        AddPlayExtras();
        if (sections.Count > 0)
        {
            page.Controls.Add(new Panel { Height = Px(20), Margin = Padding.Empty });
            var more = palette.Label(Tr("Make it yours"), 15, palette.Title);
            more.Font = palette.Display(15);
            page.Controls.Add(more);
            foreach (var section in sections)
            {
                var options = controller.Definition.Options.Where(option => option.Section == section).ToList();
                var card = new Panel { Height = Px(84), Margin = Pad(0, 0, 0, 10), BackColor = palette.Surface, Padding = Pad(18, 12, 18, 12) };
                var open = palette.Button(Tr("Open"), () => ShowPage("section:" + section), width: 90);
                open.Dock = DockStyle.Right;
                var name = palette.Label(GameText(section), 12);
                name.Font = LauncherPalette.Font(12, FontStyle.Bold);
                name.Dock = DockStyle.Top;
                var summary = palette.Label(string.Join(" · ", options.Take(3).Select(option => option.Label)), 10, palette.Muted);
                summary.AutoSize = false;
                summary.AutoEllipsis = true;
                summary.Dock = DockStyle.Fill;
                var words = new Panel { Dock = DockStyle.Fill, Padding = Pad(0, 0, 14, 0) };
                words.Controls.Add(summary);
                words.Controls.Add(name);
                card.Controls.Add(words);
                card.Controls.Add(open);
                page.Controls.Add(card);
            }
        }
    }

    /// <summary>The game's own words at the top of a section's page (<see cref="GameDefinition.SectionIntros"/>).</summary>
    private void AddSectionIntro(string section)
    {
        if (controller.Definition.SectionIntro(section) is not { } intro) return;
        var words = palette.Label(intro, 11);
        words.Name = "section-intro";
        words.Margin = Pad(0, 0, 0, 16);
        page.Controls.Add(words);
    }

    private void BuildOptionsPage(string section)
    {
        Heading(GameText(section), Tr("Changes save as soon as you make them."));
        AddSectionIntro(section);
        AddSectionTools(section);
        foreach (var option in controller.Definition.Options.Where(option => option.Section == section))
        {
            AddOptionControl(option);
            if (controller.Adapter is IGameTools tools) foreach (var tool in LauncherToolLayout.After(tools, section, option.Id)) AddToolCard(tool);
        }
        RefreshKeyConflicts();
    }

    private void AddOptionRow(OptionDefinition option, Control input)
    {
        var row = new TableLayoutPanel { Height = Px(100), ColumnCount = 2, RowCount = 2, Margin = Pad(0, 0, 0, 10), Padding = Pad(16, 12, 16, 12), BackColor = palette.Surface };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(26)));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var name = palette.Label(option.Label, 11);
        name.Name = "option-label:" + option.Id;
        name.Font = LauncherPalette.Font(11, FontStyle.Bold);
        name.Margin = Padding.Empty;
        row.Controls.Add(name, 0, 0);
        var description = palette.Label(option.Help ?? "", 10, palette.Muted);
        description.Margin = Padding.Empty;
        // A refused change explains itself here, beside the option, which keeps its saved value.
        optionErrors.TryGetValue(option.Id, out var refused);
        var error = palette.Label(refused ?? "", 10, palette.Error);
        error.Name = "option-error:" + option.Id;
        error.Margin = Pad(0, 6, 0, 0);
        error.Visible = refused is not null;
        // Key options: "Also used by …" when another key option on this page has the same key (filled by RefreshKeyConflicts).
        var conflict = palette.Label("", 10, palette.Error);
        conflict.Name = "option-conflict:" + option.Id;
        conflict.Margin = Pad(0, 6, 0, 0);
        conflict.Visible = false;
        var words = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, Margin = Padding.Empty, AutoSize = false };
        words.Controls.Add(description);
        words.Controls.Add(error);
        words.Controls.Add(conflict);
        row.Controls.Add(words, 0, 1);
        // A path needs the whole width: its box and Browse button sit on their own line under the words.
        var wide = option.Kind == OptionKind.Path;
        input.Dock = DockStyle.Top;
        if (wide)
        {
            row.RowCount = 3;
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(46)));
            input.Margin = Pad(0, 8, 0, 0);
            row.Controls.Add(input, 0, 2);
            row.SetColumnSpan(input, 2);
            row.SetColumnSpan(name, 2);
            row.SetColumnSpan(words, 2);
        }
        else
        {
            input.Margin = Pad(18, 4, 0, 0);
            row.Controls.Add(input, 1, 0);
            row.SetRowSpan(input, 2);
        }
        // Why the option is greyed out: a line of its own across the row, which Tab and the controller can reach (0.19.0).
        var note = new AvailabilityNote(palette) { Name = "option-note:" + option.Id, Dock = DockStyle.Fill, Visible = false };
        var noteRow = row.RowCount++;
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        row.Controls.Add(note, 0, noteRow);
        row.SetColumnSpan(note, 2);
        void Fit()
        {
            var width = Math.Max(Px(100), (int)((row.ClientSize.Width - row.Padding.Horizontal) * (wide ? 1 : .6)) - Px(16));
            name.MaximumSize = description.MaximumSize = error.MaximumSize = conflict.MaximumSize = new Size(width, 0);
            var measured = LauncherPalette.HeightOf(description, width);
            if (error.Visible) measured += LauncherPalette.HeightOf(error, width) + Px(8);
            if (conflict.Visible) measured += LauncherPalette.HeightOf(conflict, width) + Px(8);
            var noteHeight = note.Text.Length > 0 ? note.HeightFor(row.ClientSize.Width - row.Padding.Horizontal) : 0;
            row.RowStyles[noteRow].Height = noteHeight;
            row.Height = Math.Max(Px(wide ? 130 : 100), measured + Px(wide ? 58 + 46 : 58) + noteHeight);
        }
        row.SizeChanged += (_, _) => Fit();
        error.VisibleChanged += (_, _) => Fit();
        error.TextChanged += (_, _) => Fit();
        conflict.VisibleChanged += (_, _) => Fit();
        conflict.TextChanged += (_, _) => Fit();
        note.TextChanged += (_, _) => Fit();
        help.SetToolTip(input, option.Help);
        page.Controls.Add(row);
    }

    private void BuildAchievementsPage()
    {
        var snapshot = controller.ReadAchievements();
        Heading(GameText(snapshot.Title), Tr("Your progress in this profile."));
        var earned = snapshot.Entries.Count(entry => entry.UnlockedAt != 0);
        page.Controls.Add(palette.Label(TrF($"{earned} of {snapshot.Entries.Count} earned"), 12, palette.Accent));
        Actions().Controls.Add(palette.Button(Tr("Refresh progress"), () => ShowPage("achievements")));
        if (snapshot.Entries.Count == 0) page.Controls.Add(palette.Label(Tr("No achievements are available for this profile yet."), 11, palette.Muted));
        foreach (var entry in snapshot.Entries)
        {
            var earnedEntry = entry.UnlockedAt != 0;
            var row = new TableLayoutPanel { Height = Px(106), ColumnCount = 2, RowCount = 3, BackColor = palette.Surface, Margin = Pad(0, 0, 0, 10), Padding = Pad(15, 12, 15, 12) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(43)));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(27)));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(20)));
            var badge = palette.Label(earnedEntry ? "★" : "○", 23, earnedEntry ? palette.Accent : palette.Muted);
            badge.Margin = Padding.Empty;
            row.Controls.Add(badge, 0, 0);
            row.SetRowSpan(badge, 3);
            var title = palette.Label(GameText(entry.Title), 12);
            title.Font = LauncherPalette.Font(12, FontStyle.Bold);
            title.Margin = Padding.Empty;
            row.Controls.Add(title, 1, 0);
            var description = palette.Label(GameText(entry.Description), 10, palette.Muted);
            description.Margin = Padding.Empty;
            row.Controls.Add(description, 1, 1);
            var detail = earnedEntry ? Tr("Earned") : entry.Target > 1 ? $"{Math.Min(entry.Progress, entry.Target)} / {entry.Target}" : Tr("Locked");
            var progress = palette.Label(detail, 9, earnedEntry ? palette.Success : palette.Muted);
            progress.Margin = Padding.Empty;
            row.Controls.Add(progress, 1, 2);
            row.SizeChanged += (_, _) =>
            {
                var width = Math.Max(Px(100), row.Width - row.Padding.Horizontal - Px(55));
                title.MaximumSize = description.MaximumSize = new Size(width, 0);
                var measured = LauncherPalette.HeightOf(description, width);
                row.Height = Math.Max(Px(106), measured + Px(72));
            };
            page.Controls.Add(row);
        }
    }

    private void BuildSetupPage()
    {
        Heading(Tr("Game setup"), Tr("Prepare the game data for your selected profile."));
        var readiness = controller.GetReadiness();
        page.Controls.Add(palette.Label(GameText(readiness.Summary), 12, readiness.Ready ? palette.Success : palette.Muted));
        var setupButton = palette.Button(Tr("Run setup"), () => StartOnUi(RunSetupAsync), primary: true);
        setupButton.Enabled = setupCancellation is null && runningGames.Count == 0 && !controller.HasChanges;
        Actions().Controls.Add(setupButton);
        if (setupCancellation is not null) page.Controls.Add(palette.Label(Tr("Setup is running. You can cancel below."), 11, palette.Muted));
    }

    private async Task RunSetupAsync()
    {
        if (setupCancellation is not null) return;
        FlushPendingEdit();
        if (controller.HasChanges) { Notify(Tr("Some settings are not saved yet."), true); return; }
        setupCancellation = new CancellationTokenSource();
        var cancellation = setupCancellation;
        ShowPage("setup");
        var detail = palette.Label(Tr("Starting setup…"), 11);
        var progressBar = new ProgressBar { Height = Px(14), Style = ProgressBarStyle.Marquee, Margin = Pad(0, 8, 0, 16) };
        page.Controls.Add(detail);
        page.Controls.Add(progressBar);
        Actions().Controls.Add(palette.Button(Tr("Cancel setup"), () => cancellation.Cancel()));
        ResizePage();
        // Progress<T> posts each report; the gate drops the ones still queued when setup ends.
        var gate = new ProgressGate<OperationProgress>(value =>
        {
            Notify(value.Detail);
            if (detail.IsDisposed) return;
            detail.Text = value.Detail;
            progressBar.Style = value.Fraction is null ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
            if (value.Fraction is not null) progressBar.Value = (int)(Math.Clamp(value.Fraction.Value, 0, 1) * 100);
        });
        var progress = new Progress<OperationProgress>(gate.Report);
        try
        {
            await controller.SetupAsync(progress, cancellation.Token);
            gate.Close();
            controller.Reload();
            Notify(Tr("Setup complete."));
        }
        catch (OperationCanceledException) { gate.Close(); Notify(Tr("Setup cancelled.")); }
        catch (Exception error) { gate.Close(); Notify(error.Message, true); }
        finally
        {
            gate.Close();
            setupCancellation = null;
            cancellation.Dispose();
            if (!IsDisposed) ShowPage(currentPage);
        }
    }

    // ---------- updates (only for adapters that implement IUpdatableGame) ----------

    private async Task StartUpdatesAsync()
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
        watchingUpdates = true;
        await QuietUpdateCheckAsync();
    }

    private bool watchingUpdates, quietCheckRunning;
    private Button? playUpdateButton;
    private Label? updateAutomatic;

    /// <summary>The launcher's own check (0.31.0): at start, again after a failure, and every few hours while no game runs.</summary>
    private void CheckForUpdatesWhenDue()
    {
        if (!watchingUpdates || quietCheckRunning || runningGames.Count > 0 || setupCancellation is not null || updateOperation is not null || updateInstalled is not null) return;
        if (updates!.QuietCheckDue) StartOnUi(QuietUpdateCheckAsync);
    }

    private async Task QuietUpdateCheckAsync()
    {
        if (quietCheckRunning) return;
        quietCheckRunning = true;
        UpdateCheck? quiet;
        try { quiet = await updates!.QuietCheckAsync(); }
        finally { quietCheckRunning = false; }
        if (IsDisposed) return;
        if (updateAutomatic is not null) updateAutomatic.Text = updates.AutomaticCheckLine() ?? "";
        if (quiet?.Latest is not { } latest || updateOperation is not null || updateInstalled is not null) return;
        if (updateCheck?.Latest is { } known && known.Version >= latest.Version) { ShowUpdateNotice(); return; }   // already said
        updateCheck = quiet;
        ShowUpdateNotice();
        if (currentPage == "updates") ShowPage("updates");
        else if (status.ForeColor != palette.Error) Notify(TrF($"Version {latest.Version} is available. Open Updates to read what's new."));
    }

    /// <summary>The lasting signs of a new version: the sidebar link and the button beside Play. They go when it is installed or skipped.</summary>
    private void ShowUpdateNotice()
    {
        var latest = updateInstalled is null && updateCheck is { IsNewer: true, Latest: { } found } && !updates!.IsSkipped(found) ? found : null;
        announced = latest?.Version.ToString();
        var words = latest is null ? "" : TrF($"Version {latest.Version} is available");
        if (navigationButtons.TryGetValue("updates", out var button))
        {
            button.Text = UpdatesTitle();
            button.AccessibleDescription = words;
        }
        if (playUpdateButton is null) return;
        if (latest is not null) palette.Relabel(playUpdateButton, words, 208);
        playUpdateButton.Visible = latest is not null;
        ResizePage();   // the stage grows if the button needs a line of its own
    }

    private bool CanInstallUpdate(out string? reason)
    {
        reason = updates?.CannotInstallReason;
        if (reason is null && runningGames.Count > 0) reason = Tr("Close the game before updating.");
        if (reason is null && setupCancellation is not null) reason = Tr("Wait for setup to finish before updating.");
        if (reason is null && controller.HasChanges) reason = Tr("Some settings are not saved yet.");
        return reason is null && updateOperation is null && updateInstalled is null && updateCheck?.IsNewer == true;
    }

    private void BuildUpdatesPage()
    {
        var service = updates!;
        Heading(Tr("Updates"), Tr("Nothing is downloaded or installed until you choose to."));
        var thisVersion = palette.Label(TrF($"This version: {(service.CurrentVersion?.ToString() ?? LauncherVersion(controller.Adapter))}"), 12);
        thisVersion.Name = "update.version";
        page.Controls.Add(thisVersion);
        if (service.ManagedByRecompLauncher)
        {
            var managed = palette.Label(Tr(UpdateService.RecompLauncherNote), 12, palette.Text);
            managed.Name = "update.managed";
            page.Controls.Add(managed);
            return;
        }
        var latest = updateCheck?.Latest;
        var skipped = latest is not null && service.IsSkipped(latest);
        string summary;
        Color color;
        if (updateInstalled is { } installed) { summary = TrF($"Version {installed.Version} is installed. Restart to start using it."); color = palette.Success; }
        else if (updateCheck is null) { summary = Tr("Check to see whether a newer version is available."); color = palette.Muted; }
        else if (latest is null && updateCheck.PublishedReleases == 0) { summary = Tr("No releases published yet."); color = palette.Muted; }
        else if (latest is null) { summary = Tr("No release for this computer has been published yet."); color = palette.Muted; }
        else if (updateCheck.IsNewer) { summary = TrF($"Version {latest.Version} is available · {Megabytes(latest.Package.Size)} download{(skipped ? Tr(" · you skipped this version") : "")}"); color = palette.Accent; }
        else { summary = TrF($"You have the latest version ({updateCheck.Current?.ToString() ?? LauncherVersion(controller.Adapter)})."); color = palette.Success; }
        var heading = palette.Label(summary, 13, color);
        heading.Font = LauncherPalette.Font(13, FontStyle.Bold);
        heading.Name = "update.summary";
        page.Controls.Add(heading);
        if (latest is not null && updateInstalled is null)
        {
            page.Controls.Add(palette.Label(latest.Title, 11, palette.Muted));
            var notes = new TextBox
            {
                Name = "update.notes", Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, Height = Px(190),
                Text = latest.Notes.Length == 0 ? Tr("This release has no notes.") : latest.Notes.Replace("\n", Environment.NewLine),
                BackColor = palette.Surface, ForeColor = palette.Text, BorderStyle = BorderStyle.None, Font = LauncherPalette.Font(10),
                AccessibleName = Tr("What's new in this release"), Margin = Pad(0, 0, 0, 10)
            };
            page.Controls.Add(notes);
        }
        updateDetail = palette.Label(updateMessage == summary ? "" : updateMessage ?? "", 10, updateMessageError ? palette.Error : palette.Muted);
        updateDetail.Name = "update.detail";
        page.Controls.Add(updateDetail);
        updateProgress = new ProgressBar { Height = Px(14), Visible = updateOperation is not null, Margin = Pad(0, 4, 0, 10), AccessibleName = Tr("Update progress") };
        page.Controls.Add(updateProgress);
        var actions = Actions();
        if (updateInstalled is not null)
            actions.Controls.Add(palette.Button(Tr("Restart now"), RestartIntoUpdate, primary: true, width: 170));
        else if (updateOperation is not null)
            actions.Controls.Add(palette.Button(Tr("Cancel"), () => updateOperation?.Cancel(), width: 120));
        else
        {
            var newer = updateCheck?.IsNewer == true;
            if (newer)
            {
                updateInstallButton = palette.Button(Tr("Download and install"), () => StartOnUi(InstallUpdateAsync), primary: true, width: 220);
                actions.Controls.Add(updateInstallButton);
            }
            actions.Controls.Add(palette.Button(updateCheck is null ? Tr("Check for updates") : Tr("Check again"), () => StartOnUi(CheckUpdatesAsync), primary: !newer, width: 190));
            if (newer && !skipped) actions.Controls.Add(palette.Button(Tr("Skip this version"), SkipUpdate, width: 180));
            if (newer && !CanInstallUpdate(out var reason) && reason is not null) page.Controls.Add(palette.Label(reason, 10, palette.Muted));
        }
        page.Controls.Add(LabeledSwitch("update.check-on-start", Tr("Check for updates when the launcher starts"), service.Preferences.CheckOnStart, on =>
        {
            try { service.SetCheckOnStart(on); if (updateAutomatic is not null) updateAutomatic.Text = service.AutomaticCheckLine() ?? ""; Notify(on ? Tr("The launcher will check for updates when it starts.") : Tr("The launcher will not check for updates on its own.")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify(TrF($"Could not save that choice: {error.Message}"), true); }
        }, Pad(0, 8, 0, 6)));
        updateAutomatic = palette.Label(service.AutomaticCheckLine() ?? "", 10, palette.Muted);
        updateAutomatic.Name = "update.automatic";
        page.Controls.Add(updateAutomatic);
        page.Controls.Add(palette.Label(Tr("Updates install beside this folder as a new version folder. Your settings and saves stay in your user data folder and are never deleted, and this version stays in place as a fallback. Downloads are refused unless they match their published SHA-256 checksum."), 10, palette.Muted));
    }

    private async Task RunUpdateOperationAsync(Func<CancellationToken, Task> work)
    {
        if (updateOperation is not null) return;
        updateOperation = new CancellationTokenSource();
        var operation = updateOperation;
        updateMessage = null;
        updateMessageError = false;
        ShowPage("updates");
        try { await work(operation.Token); }
        catch (OperationCanceledException) { SetUpdateMessage(Tr("Cancelled. Nothing was changed."), false); }
        catch (UpdateException error) { SetUpdateMessage(error.Message, true); }
        catch (Exception error) { SetUpdateMessage(TrF($"The update stopped: {error.Message}"), true); }
        finally
        {
            updateOperation = null;
            operation.Dispose();
            if (!IsDisposed) { ShowPage(currentPage); }
        }
    }

    private void SetUpdateMessage(string message, bool error)
    {
        updateMessage = message;
        updateMessageError = error;
        Notify(message, error);
    }

    private Task CheckUpdatesAsync() => RunUpdateOperationAsync(async token =>
    {
        if (updateProgress is not null) updateProgress.Style = ProgressBarStyle.Marquee;
        if (updateDetail is not null) updateDetail.Text = Tr("Checking for a newer version…");
        updateCheck = await updates!.CheckAsync(token);
        ShowUpdateNotice();
        SetUpdateMessage(updateCheck.IsNewer ? Tr("Read what's new, then choose Download and install.") : updateCheck.Latest is not null ? Tr("Nothing to do.") : updateCheck.PublishedReleases == 0 ? Tr("No releases published yet.") : Tr("No release for this computer has been published yet."), false);
    });

    private async Task InstallUpdateAsync()
    {
        if (!CanInstallUpdate(out var reason)) { if (reason is not null) Notify(reason, true); return; }
        var release = updateCheck!.Latest!;
        await RunUpdateOperationAsync(async token =>
        {
            var progress = new Progress<UpdateProgress>(value =>
            {
                if (IsDisposed || updateOperation is null || updateProgress is null || updateDetail is null) return;   // a late report must not overwrite the result
                updateProgress.Style = value.Fraction is null ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
                if (value.Fraction is { } fraction) updateProgress.Value = (int)(fraction * 100);
                updateDetail.Text = value.Phase == "Downloading" ? TrF($"Downloading · {Megabytes(value.Done)} of {Megabytes(value.Total)}")
                    : value is { Phase: "Carrying your files", Total: > 1 } ? TrF($"Carrying your files · {value.Done:N0} of {value.Total:N0}") : Tr(value.Phase) + "…";
            });
            updateInstalled = await updates!.DownloadAndInstallAsync(release, progress, token);
            ShowUpdateNotice();
            var shortcuts = updateInstalled.Shortcuts.Count == 0 ? "" : updateInstalled.Shortcuts.Count == 1 ? Tr(" Updated 1 shortcut.") : TrF($" Updated {updateInstalled.Shortcuts.Count} shortcuts.");
            SetUpdateMessage(TrF($"Installed and verified {release.Version} in {updateInstalled.NewDirectory}.{shortcuts} {string.Join(" ", updateInstalled.Warnings)}").Trim(), false);
        });
    }

    private void SkipUpdate()
    {
        if (updateCheck?.Latest is not { } latest) return;
        try
        {
            updates!.SkipVersion(latest.Version);
            ShowUpdateNotice();
            SetUpdateMessage(TrF($"Version {latest.Version} will not be announced at start-up. A later version will be."), false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SetUpdateMessage(TrF($"Could not save that choice: {error.Message}"), true); }
        ShowPage("updates");
    }

    private void RestartIntoUpdate()
    {
        if (updateInstalled is null) return;
        try { UpdateService.StartInstalledLauncher(updateInstalled); Close(); }
        catch (Exception error) { Notify(TrF($"Could not start the new version: {error.Message} Start it from {updateInstalled.NewDirectory}."), true); }
    }

    private static string Megabytes(long bytes) => bytes < 1048576 ? $"{Math.Max(1, bytes / 1024)} KB" : $"{bytes / 1048576.0:0.0} MB";

    private FlowLayoutPanel Actions()
    {
        var actions = new FlowLayoutPanel { Height = Px(60), WrapContents = true, Margin = Pad(0, 6, 0, 12), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        page.Controls.Add(actions);
        return actions;
    }

    private void ConfigureChoice(ComboBox choice)
    {
        choice.DropDownStyle = ComboBoxStyle.DropDownList;
        choice.DrawMode = DrawMode.OwnerDrawFixed;
        choice.ItemHeight = Px(25);
        choice.BackColor = palette.Surface;
        choice.ForeColor = palette.Text;
        choice.FlatStyle = FlatStyle.Flat;
        choice.DrawItem += (_, args) =>
        {
            using var brush = new SolidBrush(palette.Surface);
            args.Graphics.FillRectangle(brush, args.Bounds);
            if (args.Index >= 0) TextRenderer.DrawText(args.Graphics, choice.Items[args.Index]!.ToString(), choice.Font,
                new Rectangle(args.Bounds.X + Px(6), args.Bounds.Y, args.Bounds.Width - Px(12), args.Bounds.Height),
                !choice.Enabled || choice.Items[args.Index] is OptionItem { Reason: not null } ? palette.Muted
                    : (args.State & DrawItemState.Selected) != 0 ? palette.Accent : palette.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            args.DrawFocusRectangle();
        };
    }

    private void SynchronizeProfile()
    {
        syncingProfile = true;
        profiles.SelectedIndex = profiles.Items.Cast<ProfileItem>().Select((item, index) => (item, index))
            .First(pair => pair.item.Profile.Id == controller.Profile.Id).index;
        syncingProfile = false;
    }

    private void ProfileChanged(object? sender, EventArgs args)
    {
        if (syncingProfile || profiles.SelectedItem is not ProfileItem selection) return;
        FlushPendingEdit();
        if (selection.Profile.Id == controller.Profile.Id) return;
        if (controller.HasChanges)
        {
            SynchronizeProfile();
            Notify(Tr("Some settings are not saved yet."), true);
            return;
        }
        try
        {
            controller.SelectProfile(selection.Profile.Id);
            jukebox?.Dispose();   // the jukebox plays a profile's own game data: a new profile gets a new player
            jukebox = null;
            ShowPage(currentPage);
            Notify(TrF($"Loaded {GameText(controller.Profile.Title)}."));
        }
        catch (Exception error) { SynchronizeProfile(); Notify(error.Message, true); }
    }

    private void Launch(bool resume)
    {
        try
        {
            FlushPendingEdit();
            CommitExtensionsNow();
            if (controller.HasChanges) { Notify(Tr("Some settings could not be saved, so the game was not started."), true); return; }
            var plan = controller.BuildLaunchPlan(resume);
            var backupNote = BackupBeforePlay();
            controllerSession?.Backend?.Suspend();
            if (ownsPadBackend) padBackend?.Suspend();
            StopJukebox();   // the game's own sound takes over
            var running = ProcessGameRuntime.Start(plan);
            runningGames.Add(running);
            sounds.Play(UiSound.Launch);
            Notify(TrF($"Game started.{backupNote}"));
        }
        catch (Exception error) { sounds.Play(UiSound.Error); Notify(error.Message, true); }
        RefreshActions();
    }

    private void RefreshRunningGames()
    {
        var finished = false;
        int? failedExit = null;
        foreach (var running in runningGames.Where(running => running.HasExited).ToArray())
        {
            try { if (running.ExitCode != 0) failedExit = running.ExitCode; } catch (InvalidOperationException) { }
            runningGames.Remove(running);
            running.Dispose();
            finished = true;
        }
        if (finished)
        {
            lastExitCode = failedExit;
            if (controller.ReloadIfClean() && currentPage.StartsWith("section:", StringComparison.Ordinal)) ShowPage(currentPage);
            if (currentPage is "play" or "achievements" or "retroachievements" or "saves" or "music" or "language") ShowPage(currentPage);
            Notify(failedExit is { } code ? TrF($"The game closed unexpectedly (exit code {code}).{(DiagnosticsDirectory() is { } logs ? TrF($" Logs: {logs}") : "")}")
                : Tr("Game closed. Your progress is ready to view."), failedExit is not null);
        }
        // While a game runs nothing can be started, so its files are not looked at twice a second (0.20.4). They are when it ends.
        RefreshActions(lookAtGame: runningGames.Count == 0);
    }

    private void RefreshActions(bool lookAtGame = true)
    {
        var busy = setupCancellation is not null || updateOperation is not null;
        if (!busy) CommitExtensionsNow();
        undoButton.Enabled = !busy && controller.CanUndo;
        help.SetToolTip(undoButton, controller.UndoDescription is { } last ? TrF($"Undo: {last}") : Tr("Nothing to undo yet."));
        if (railCheckButton is not null) railCheckButton.Enabled = !busy;
        profiles.Enabled = !busy && runningGames.Count == 0;
        foreach (var entry in navigationButtons) entry.Value.Enabled = !busy;
        if (updateInstallButton is not null) updateInstallButton.Enabled = CanInstallUpdate(out _);
        if (!lookAtGame) return;
        try
        {
            var readiness = controller.GetReadiness();
            if (readinessLabel is not null)
            {
                readinessLabel.Text = GameText(readiness.Summary);
                readinessLabel.ForeColor = readiness.Ready ? palette.Success : palette.Muted;
            }
            // A choice made elsewhere (or a file that appeared) changes what the Play page asks for: redraw it.
            if (currentPage == "play" && string.Join("|", readiness.Choose.Where(id => controller.Definition.Options.Any(option => option.Id == id))) != playChooseKey && IsHandleCreated)
                BeginInvoke(RebuildPage);
            var launchable = readiness.Ready && !busy && !controller.HasChanges && runningGames.Count == 0;
            if (playButton is not null) playButton.Enabled = launchable;
            if (resumeButton is not null) resumeButton.Enabled = launchable;
        }

        catch (Exception error)
        {
            if (playButton is not null) playButton.Enabled = false;
            if (resumeButton is not null) resumeButton.Enabled = false;
            if (readinessLabel is not null) { readinessLabel.Text = error.Message; readinessLabel.ForeColor = palette.Error; }
        }
        if (!busy) UpdateChecks();
    }

    private void Notify(string message, bool error = false)
    {
        status.Text = message;
        status.ForeColor = error ? palette.Error : palette.Muted;
        help.SetToolTip(status, message);
    }

    private void ShowPageError(Exception error)
    {
        pageError = error;
        Heading(Tr("Could not open this page"), error.Message);
        Notify(error.Message, true);
    }

    /// <summary>The icon embedded in the running exe, or null when it has none of its own (the form then keeps the default).</summary>
    internal static Icon? ExecutableIcon()
    {
        try { return Environment.ProcessPath is { } path ? Icon.ExtractAssociatedIcon(path) : null; }
        catch (Exception error) when (error is ArgumentException or IOException or System.ComponentModel.Win32Exception) { return null; }
    }

    private void ResizePage()
    {
        var width = Math.Max(Px(300), page.ClientSize.Width - page.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 2);
        foreach (Control control in page.Controls)
        {
            var inner = currentPage == "play" && control is not PlayStage ? width - Px(60) : width;
            if (control is PlayStage played) { played.Width = page.ClientSize.Width - SystemInformation.VerticalScrollBarWidth; played.Height = played.PreferredHeight(page.ClientSize.Height); }
            else if (control is Label label) label.MaximumSize = new Size(inner, 0);
            else control.Width = inner;
        }
        if (reader is not null) reader.Height = Math.Max(Px(240), page.ClientSize.Height - reader.Top - page.Padding.Bottom - 4);
    }

    private void BuildLibraryPage()
    {
        Heading(Tr("Manual & extras"), Tr("The documents that came with the game. Use the arrow keys to turn pages."));
        foreach (var document in library)
        {
            var pages = document.Pages.Count(File.Exists);
            var card = new Panel { Height = Px(84), Margin = Pad(0, 0, 0, 10), BackColor = palette.Surface, Padding = Pad(18, 12, 18, 12) };
            var open = palette.Button(Tr("Read"), () => ShowPage("document:" + document.Id + ":0"), width: 90);
            open.Dock = DockStyle.Right;
            open.AccessibleName = TrF($"Read {GameText(document.Title)}");
            var name = palette.Label(GameText(document.Title), 12);
            name.Font = LauncherPalette.Font(12, FontStyle.Bold);
            name.Dock = DockStyle.Top;
            var summary = palette.Label((string.IsNullOrWhiteSpace(document.Description) ? "" : GameText(document.Description) + "  ·  ") + (pages == 1 ? Tr("1 page") : TrF($"{pages} pages")), 10, palette.Muted);
            summary.AutoSize = false;
            summary.AutoEllipsis = true;
            summary.Dock = DockStyle.Fill;
            var words = new Panel { Dock = DockStyle.Fill, Padding = Pad(0, 0, 14, 0) };
            words.Controls.Add(summary);
            words.Controls.Add(name);
            card.Controls.Add(words);
            card.Controls.Add(open);
            page.Controls.Add(card);
        }
    }

    private void BuildDocumentPage(string reference)
    {
        var split = reference.LastIndexOf(':');
        var id = split > 0 ? reference[..split] : reference;
        var document = library.FirstOrDefault(item => item.Id == id) ?? throw new InvalidOperationException(Tr("That document is no longer available."));
        var pages = document.Pages.Where(File.Exists).ToList();
        var index = split > 0 && int.TryParse(reference[(split + 1)..], out var parsed) ? Math.Clamp(parsed, 0, pages.Count - 1) : 0;
        currentPage = "document:" + id + ":" + index;
        var title = palette.Label(GameText(document.Title), 18);
        title.Font = LauncherPalette.Font(18, FontStyle.Bold);
        page.Controls.Add(title);
        var actions = Actions();
        actions.Controls.Add(palette.Button(Tr("All documents"), () => ShowPage("library"), width: 150));
        var previous = palette.Button(Tr("Previous"), () => ShowPage("document:" + id + ":" + (index - 1)), width: 110);
        previous.Enabled = index > 0;
        var next = palette.Button(Tr("Next"), () => ShowPage("document:" + id + ":" + (index + 1)), primary: true, width: 110);
        next.Enabled = index < pages.Count - 1;
        actions.Controls.Add(previous);
        actions.Controls.Add(next);
        var path = pages[index];
        actions.Controls.Add(palette.Button(Tr("Open full size"), () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }), width: 150));
        readerPosition = palette.Label(TrF($"Page {index + 1} of {pages.Count}"), 11, palette.Muted);
        readerPosition.Margin = Pad(12, 14, 0, 0);
        actions.Controls.Add(readerPosition);
        using (var stream = File.OpenRead(path))
        using (var decoded = Image.FromStream(stream))
            readerImage = new Bitmap(decoded); // a copy, so the file is not held open
        reader = new PictureBox { Image = readerImage, SizeMode = PictureBoxSizeMode.Zoom, BackColor = palette.Background, Height = Px(480), Margin = Padding.Empty,
            AccessibleName = TrF($"{GameText(document.Title)}, page {index + 1} of {pages.Count}"), AccessibleRole = AccessibleRole.Graphic };
        page.Controls.Add(reader);
        page.AutoScroll = false;
    }

    private void ReaderKeys(object? sender, KeyEventArgs args)
    {
        if (!currentPage.StartsWith("document:", StringComparison.Ordinal) || ActiveControl is ComboBox { DroppedDown: true } or TextBoxBase) return;
        var split = currentPage.LastIndexOf(':');
        if (split <= 9 || !int.TryParse(currentPage[(split + 1)..], out var index)) return;
        var target = args.KeyCode switch
        {
            Keys.Right or Keys.PageDown or Keys.Space => index + 1,
            Keys.Left or Keys.PageUp or Keys.Back => index - 1,
            Keys.Home => 0,
            Keys.End => int.MaxValue,
            _ => -2
        };
        if (args.KeyCode == Keys.Escape) { ShowPage("library"); args.Handled = true; return; }
        if (target == -2 || target < 0) return;
        ShowPage(currentPage[..(split + 1)] + target);
        args.Handled = true;
        args.SuppressKeyPress = true;
    }

    private void HandleClosing(object? sender, FormClosingEventArgs args)
    {
        if (updateOperation is not null)
        {
            updateOperation.Cancel();
            args.Cancel = true;
            Notify(Tr("Cancelling the update safely. Close the launcher when it has finished."));
            return;
        }
        if (setupCancellation is not null)
        {
            setupCancellation.Cancel();
            args.Cancel = true;
            Notify(Tr("Cancelling setup. Close the launcher when it has finished."));
            return;
        }
        // Changes are already saved; a typed value still in its box is saved now.
        FlushPendingEdit();
        CommitExtensionsNow();
    }

    /// <summary>Renders every declared page without launching the game or applying settings.</summary>
    public IReadOnlyList<string> RenderSmokeTest(string outputDirectory)
    {
        outputDirectory = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(outputDirectory) || File.Exists(outputDirectory)) throw new IOException("Smoke-test output must be a fresh directory.");
        Directory.CreateDirectory(outputDirectory);
        var images = new List<string>();
        rememberPlacement = false;
        HideFromScreen();
        Show();
        try
        {
            var draftChecks = VerifyDraftControls();
            var index = 0;
            var keys = navigationButtons.Keys.Concat(library.Select(document => "document:" + document.Id + ":0")).ToList();
            foreach (var key in keys)
            {
                ShowPage(key);
                if (pageError is not null) throw new InvalidOperationException("Could not render " + key + ".", pageError);
                stage?.Settle();   // render the finished stage, not a frame of its entrance
                PerformLayout();
                Application.DoEvents();
                using var bitmap = new Bitmap(Width, Height);
                DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size));
                var image = Path.Combine(outputDirectory, $"{index++:00}-{SafeName(key)}.png");
                bitmap.Save(image, System.Drawing.Imaging.ImageFormat.Png);
                images.Add(image);
            }
            File.WriteAllText(Path.Combine(outputDirectory, "smoke-test.json"), JsonSerializer.Serialize(new
            {
                gameId = controller.Definition.Id,
                pageCount = images.Count,
                images,
                clientWidth = ClientSize.Width,
                clientHeight = ClientSize.Height,
                gameLaunched = false,
                settingsApplied = false,
                draftChecks
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { Hide(); }
        return images;
    }

    /// <summary>
    /// Checks the settings controls without writing anything (smoke tests may run on a real profile): Booleans render as
    /// switches, nothing is unsaved, Undo starts disabled and Play is not blocked by a draft. Saving is covered by the UI tests.
    /// </summary>
    private object VerifyDraftControls()
    {
        var option = controller.Definition.Options.FirstOrDefault(value => value.Kind == OptionKind.Boolean && !IsOwnSection(value.Section));
        if (option is null) return new { tested = false, reason = "No boolean option was declared." };
        if (controller.HasChanges) throw new InvalidOperationException("Smoke testing requires a clean saved profile.");
        ShowPage("section:" + option.Section);
        if (page.Controls.Find("option:" + option.Id, true).OfType<OnOffSwitch>().SingleOrDefault() is null)
            throw new InvalidOperationException("A Boolean option did not render as an on/off switch.");
        if (undoButton.Enabled && !controller.CanUndo) throw new InvalidOperationException("Undo was offered with nothing to undo.");
        if (Controls.Find("launcher.version", true).Length != 1) throw new InvalidOperationException("The launcher version is not shown in the sidebar.");
        ShowPage("play");
        return new { tested = true, savesImmediately = true, switchRendered = true, undoStartsDisabled = true, versionShown = true };
    }

    private static string SafeName(string value) => string.Concat(value.Select(character => char.IsLetterOrDigit(character) ? character : '-'));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            gameTimer.Stop();
            gameTimer.Dispose();
            help.Dispose();
            readerImage?.Dispose();
            backdrop?.Dispose();
            backdropScaled?.Dispose();
            setupCancellation?.Cancel();
            updateOperation?.Cancel();
            if (ownsUpdates) updates?.Dispose();
            checks?.Dispose();
            DisposeExtensions();
            DisposePad();
            DisposeJukebox();
            foreach (var running in runningGames) running.Dispose();
            runningGames.Clear();
        }
        base.Dispose(disposing);
    }

    private sealed record ProfileItem(ProfileDescriptor Profile) { public override string ToString() => GameText(Profile.Title); }
    private sealed class OptionItem(ChoiceItem choice)
    {
        public ChoiceItem Choice => choice;
        /// <summary>Why it cannot be picked now, or null; <see cref="Shown"/> then includes the reason.</summary>
        public string? Reason { get; set; }
        public string Shown { get; set; } = choice.Label;
        public override string ToString() => Shown;
    }

    /// <summary>The version to show at all times: the adapter's own (<see cref="IGameVersion"/>), else the
    /// update service's current version, else none.</summary>
    /// <summary>"0.1.0+3f2c9e1" (the SDK appends the commit) is shown as "0.1.0": build metadata is not a version a player compares.</summary>
    internal static string WithoutBuildMetadata(string version) => version.Trim().Split('+')[0];

    private static string? DisplayVersion(object adapter)
    {
        try
        {
            if (adapter is IGameVersion own && !string.IsNullOrWhiteSpace(own.DisplayVersion)) return WithoutBuildMetadata(own.DisplayVersion);
            if (adapter is Companion.Launcher.Updates.IUpdatableGame updatable && !string.IsNullOrWhiteSpace(updatable.CurrentVersion)) return WithoutBuildMetadata(updatable.CurrentVersion!);
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or IOException) { }
        return null;
    }

}
