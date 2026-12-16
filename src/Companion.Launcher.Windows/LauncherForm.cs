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
    private readonly Button apply;
    private readonly Button revert;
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
        ClientSize = new Size(1120, 800);
        MinimumSize = new Size(960, 720);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        InitializePlacement();

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 218));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 98));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
        Controls.Add(layout);

        navigation.Dock = DockStyle.Fill;
        navigation.FlowDirection = FlowDirection.TopDown;
        navigation.WrapContents = false;
        navigation.AutoScroll = true;
        navigation.BackColor = palette.Rail;
        navigation.Padding = new Padding(22, 28, 14, 20);
        layout.Controls.Add(navigation, 0, 0);
        layout.SetRowSpan(navigation, 3);
        var brand = palette.Label(controller.Definition.Title, 16, palette.Accent);
        brand.Font = LauncherPalette.Font(16, FontStyle.Bold);
        brand.MaximumSize = new Size(170, 0);
        navigation.Controls.Add(brand);
        navigation.Controls.Add(palette.Label("COMPANION", 10, palette.Muted));
        if (shownVersion is not null) navigation.Controls.Add(palette.Label(shownVersion, 9, palette.Muted));
        navigation.Controls.Add(new Panel { Width = 170, Height = 22, Margin = Padding.Empty });
        AddNavigation("play", "Play");
        foreach (var section in sections) AddNavigation("section:" + section, section);
        if (controllerSession is not null) AddNavigation("controller", "Controller");
        if (retro is not null) AddNavigation("retroachievements", "RetroAchievements");
        if (controller.Adapter is Companion.Launcher.Music.IMusicPackGame) AddNavigation("music", "Music");
        if (controller.Adapter is Companion.Launcher.Languages.ILanguageGame) AddNavigation("language", "Language");
        if (controller.Definition.HasAchievements) AddNavigation("achievements", "Achievements");
        if (controller.Adapter is IGameSaves) AddNavigation("saves", "Saves");
        if (controller.Adapter is IGameTools { Tools.Count: > 0 }) AddNavigation("tools", "Tools");
        if (controller.Definition.HasSetup) AddNavigation("setup", "Game setup");
        try { library = controller.ReadLibrary(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { library = Array.Empty<LibraryDocument>(); }
        if (library.Count > 0) AddNavigation("library", "Manual & extras");
        if (updates is { PlatformPublished: true }) AddNavigation("updates", "Updates");

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(32, 20, 28, 8), BackColor = palette.Background };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(header, 1, 0);
        var label = palette.Label("YOUR GAME", 9, palette.Muted);
        label.Margin = Padding.Empty;
        header.Controls.Add(label, 0, 0);
        var gameTitle = palette.Label(controller.Definition.Title, 14);
        gameTitle.Font = LauncherPalette.Font(14, FontStyle.Bold);
        gameTitle.AutoSize = false;
        gameTitle.Dock = DockStyle.Fill;
        gameTitle.AutoEllipsis = true;
        header.Controls.Add(gameTitle, 0, 1);
        var profileLabel = palette.Label("PROFILE", 9, palette.Muted);
        profileLabel.Margin = new Padding(16, 0, 0, 0);
        header.Controls.Add(profileLabel, 1, 0);
        ConfigureChoice(profiles);
        profiles.Dock = DockStyle.Top;
        profiles.Margin = new Padding(16, 0, 0, 0);
        profiles.AccessibleName = "Game profile";
        foreach (var profile in controller.Profiles) profiles.Items.Add(new ProfileItem(profile));
        SynchronizeProfile();
        profiles.SelectedIndexChanged += ProfileChanged;
        header.Controls.Add(profiles, 1, 1);

        page.Dock = DockStyle.Fill;
        page.FlowDirection = FlowDirection.TopDown;
        page.WrapContents = false;
        page.AutoScroll = true;
        page.Padding = new Padding(32, 14, 28, 20);
        page.SizeChanged += (_, _) => ResizePage();
        layout.Controls.Add(page, 1, 1);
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

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(32, 12, 28, 12), BackColor = palette.Rail };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 176));
        status.Dock = DockStyle.Fill;
        status.ForeColor = palette.Muted;
        status.Font = LauncherPalette.Font(10);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.AutoEllipsis = true;
        footer.Controls.Add(status, 0, 0);
        revert = palette.Button("Revert", Revert, width: 104);
        apply = palette.Button("Apply settings", Apply, primary: true, width: 164);
        footer.Controls.Add(revert, 1, 0);
        footer.Controls.Add(apply, 2, 0);
        layout.Controls.Add(footer, 1, 2);

        ShowPage("play");
        Notify("Your saved settings are loaded.");
        gameTimer.Tick += (_, _) => RefreshRunningGames();
        gameTimer.Start();
        FormClosing += HandleClosing;
        Activated += (_, _) => ReloadAfterExternalChange();
        KeyPreview = true;
        KeyDown += ReaderKeys;
        if (updates is { PlatformPublished: true }) Shown += (_, _) => StartOnUi(StartUpdatesAsync);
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

    private void AddNavigation(string key, string title)
    {
        var button = palette.Button(title, () => ShowPage(key), width: 172);
        button.Height = 48;
        button.Margin = new Padding(0, 0, 0, 6);
        button.AccessibleName = title;
        navigationButtons.Add(key, button);
        navigation.Controls.Add(button);
    }

    private void ShowPage(string key)
    {
        currentPage = key;
        pageError = null;
        page.SuspendLayout();
        foreach (var control in page.Controls.Cast<Control>().ToArray()) control.Dispose();
        page.Controls.Clear();
        playButton = resumeButton = null;
        readinessLabel = null;
        LeavingPage();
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
            entry.Value.BackColor = entry.Key == selected ? palette.Surface : palette.Rail;
            entry.Value.ForeColor = entry.Key == selected ? palette.Accent : palette.Muted;
            entry.Value.FlatAppearance.BorderColor = entry.Key == selected ? palette.Line : palette.Rail;
        }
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
            else if (key == "language") BuildLanguagePage();
            else if (key == "library") BuildLibraryPage();
            else if (key.StartsWith("document:", StringComparison.Ordinal)) BuildDocumentPage(key[9..]);
            else BuildOptionsPage(key[8..]);
        }
        catch (Exception error) { ShowPageError(error); }
        if (backdrop is not null) ClearBackdropBoxes(page);
        ResizePage();
        page.ResumeLayout(true);
        if (reader is null) page.AutoScroll = true;
        page.AutoScrollPosition = Point.Empty;
        RefreshActions();
    }

    private void Heading(string title, string description)
    {
        var heading = palette.Label(title, 25);
        heading.Font = LauncherPalette.Font(25, FontStyle.Bold);
        heading.Margin = new Padding(0, 0, 0, 10);
        page.Controls.Add(heading);
        if (!string.IsNullOrWhiteSpace(description)) page.Controls.Add(palette.Label(description, 11, palette.Muted));
        page.Controls.Add(new Panel { Height = 14, Margin = Padding.Empty });
    }

    private void BuildPlayPage()
    {
        Heading("Ready for another adventure?", controller.Definition.Description);
        var profileTitle = palette.Label(controller.Profile.Title, 14, palette.Accent);
        profileTitle.Font = LauncherPalette.Font(14, FontStyle.Bold);
        page.Controls.Add(profileTitle);
        readinessLabel = palette.Label("", 12);
        page.Controls.Add(readinessLabel);
        var actions = Actions();
        playButton = palette.Button("Play", () => Launch(false), primary: true);
        actions.Controls.Add(playButton);
        if (controller.Definition.CanResume)
        {
            resumeButton = palette.Button("Resume quick save", () => Launch(true), width: 208);
            actions.Controls.Add(resumeButton);
        }
        var profileDetails = new[]
        {
            string.IsNullOrWhiteSpace(controller.Profile.EditionId) ? null : "Edition: " + controller.Profile.EditionId,
            string.IsNullOrWhiteSpace(controller.Profile.SeedId) ? null : "Seed: " + controller.Profile.SeedId
        }.Where(value => value is not null);
        page.Controls.Add(palette.Label(string.Join("  ·  ", profileDetails), 10, palette.Muted));
        AddPlayExtras();
        if (sections.Count > 0)
        {
            page.Controls.Add(new Panel { Height = 20, Margin = Padding.Empty });
            page.Controls.Add(palette.Label("Make it yours", 14));
            foreach (var section in sections)
            {
                var options = controller.Definition.Options.Where(option => option.Section == section).ToList();
                var card = new Panel { Height = 84, Margin = new Padding(0, 0, 0, 10), BackColor = palette.Surface, Padding = new Padding(18, 12, 18, 12) };
                var open = palette.Button("Open", () => ShowPage("section:" + section), width: 90);
                open.Dock = DockStyle.Right;
                var name = palette.Label(section, 12);
                name.Font = LauncherPalette.Font(12, FontStyle.Bold);
                name.Dock = DockStyle.Top;
                var summary = palette.Label(string.Join(" · ", options.Take(3).Select(option => option.Label)), 10, palette.Muted);
                summary.AutoSize = false;
                summary.AutoEllipsis = true;
                summary.Dock = DockStyle.Fill;
                var words = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 14, 0) };
                words.Controls.Add(summary);
                words.Controls.Add(name);
                card.Controls.Add(words);
                card.Controls.Add(open);
                page.Controls.Add(card);
            }
        }
    }

    private void BuildOptionsPage(string section)
    {
        Heading(section, "Choose your settings, then Apply when you are ready.");
        AddSectionTools(section);
        foreach (var option in controller.Definition.Options.Where(option => option.Section == section)) AddOptionControl(option);
    }

    private void AddOptionControl(OptionDefinition option)
    {
        {
            var value = controller.Snapshot.Values.TryGetValue(option.Id, out var saved) ? saved : option.DefaultValue;
            Control input;
            switch (option.Kind)
            {
                case OptionKind.Boolean:
                    var checkbox = new CheckBox { Text = "Enabled", AutoSize = true, Checked = value.ValueKind == JsonValueKind.True, ForeColor = palette.Text, Height = 34 };
                    checkbox.CheckedChanged += (_, _) => SetOption(option.Id, JsonSerializer.SerializeToElement(checkbox.Checked));
                    input = checkbox;
                    break;
                case OptionKind.Integer:
                    var number = new NumericUpDown { Minimum = option.Minimum ?? int.MinValue, Maximum = option.Maximum ?? int.MaxValue, BackColor = palette.Surface, ForeColor = palette.Text, BorderStyle = BorderStyle.FixedSingle };
                    number.Value = Math.Clamp(value.GetInt32(), number.Minimum, number.Maximum);
                    number.ValueChanged += (_, _) => SetOption(option.Id, JsonSerializer.SerializeToElement((int)number.Value));
                    input = number;
                    break;
                case OptionKind.Choice:
                    var choice = new ComboBox();
                    ConfigureChoice(choice);
                    var choices = option.Choices ?? throw new InvalidOperationException("This choice has no values: " + option.Label);
                    foreach (var item in choices) choice.Items.Add(new OptionItem(item));
                    var selected = choices.Select((item, index) => (item, index)).FirstOrDefault(pair => pair.item.Value == value.GetString());
                    choice.SelectedIndex = selected.item is null ? -1 : selected.index;
                    choice.SelectedIndexChanged += (_, _) =>
                    {
                        if (choice.SelectedItem is OptionItem item) SetOption(option.Id, JsonSerializer.SerializeToElement(item.Choice.Value));
                    };
                    input = choice;
                    break;
                case OptionKind.Text:
                    var text = new TextBox { Text = value.GetString() ?? "", BackColor = palette.Surface, ForeColor = palette.Text, BorderStyle = BorderStyle.FixedSingle };
                    text.TextChanged += (_, _) => SetOption(option.Id, JsonSerializer.SerializeToElement(text.Text));
                    input = text;
                    break;
                default: throw new InvalidOperationException("Unsupported option type: " + option.Kind);
            }
            input.Name = "option:" + option.Id;
            input.AccessibleName = option.Label;
            input.AccessibleDescription = option.Help;
            AddOptionRow(option, input);
        }
    }

    private void AddOptionRow(OptionDefinition option, Control input)
    {
        var row = new TableLayoutPanel { Height = 100, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(16, 12, 16, 12), BackColor = palette.Surface };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var name = palette.Label(option.Label, 11);
        name.Font = LauncherPalette.Font(11, FontStyle.Bold);
        name.Margin = Padding.Empty;
        row.Controls.Add(name, 0, 0);
        var description = palette.Label(option.Help ?? "", 10, palette.Muted);
        description.Margin = Padding.Empty;
        row.Controls.Add(description, 0, 1);
        input.Dock = DockStyle.Top;
        input.Margin = new Padding(18, 4, 0, 0);
        row.Controls.Add(input, 1, 0);
        row.SetRowSpan(input, 2);
        row.SizeChanged += (_, _) =>
        {
            var width = Math.Max(100, (int)((row.ClientSize.Width - row.Padding.Horizontal) * .6) - 16);
            name.MaximumSize = description.MaximumSize = new Size(width, 0);
            var measured = TextRenderer.MeasureText(description.Text, description.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak);
            row.Height = Math.Max(100, measured.Height + 58);
        };
        help.SetToolTip(input, option.Help);
        page.Controls.Add(row);
    }

    private void BuildAchievementsPage()
    {
        var snapshot = controller.ReadAchievements();
        Heading(snapshot.Title, "Your progress in this profile.");
        var earned = snapshot.Entries.Count(entry => entry.UnlockedAt != 0);
        page.Controls.Add(palette.Label($"{earned} of {snapshot.Entries.Count} earned", 12, palette.Accent));
        Actions().Controls.Add(palette.Button("Refresh progress", () => ShowPage("achievements")));
        if (snapshot.Entries.Count == 0) page.Controls.Add(palette.Label("No achievements are available for this profile yet.", 11, palette.Muted));
        foreach (var entry in snapshot.Entries)
        {
            var earnedEntry = entry.UnlockedAt != 0;
            var row = new TableLayoutPanel { Height = 106, ColumnCount = 2, RowCount = 3, BackColor = palette.Surface, Margin = new Padding(0, 0, 0, 10), Padding = new Padding(15, 12, 15, 12) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 43));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            var badge = palette.Label(earnedEntry ? "★" : "○", 23, earnedEntry ? palette.Accent : palette.Muted);
            badge.Margin = Padding.Empty;
            row.Controls.Add(badge, 0, 0);
            row.SetRowSpan(badge, 3);
            var title = palette.Label(entry.Title, 12);
            title.Font = LauncherPalette.Font(12, FontStyle.Bold);
            title.Margin = Padding.Empty;
            row.Controls.Add(title, 1, 0);
            var description = palette.Label(entry.Description, 10, palette.Muted);
            description.Margin = Padding.Empty;
            row.Controls.Add(description, 1, 1);
            var detail = earnedEntry ? "Earned" : entry.Target > 1 ? $"{Math.Min(entry.Progress, entry.Target)} / {entry.Target}" : "Locked";
            var progress = palette.Label(detail, 9, earnedEntry ? palette.Success : palette.Muted);
            progress.Margin = Padding.Empty;
            row.Controls.Add(progress, 1, 2);
            row.SizeChanged += (_, _) =>
            {
                var width = Math.Max(100, row.Width - row.Padding.Horizontal - 55);
                title.MaximumSize = description.MaximumSize = new Size(width, 0);
                var measured = TextRenderer.MeasureText(description.Text, description.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak);
                row.Height = Math.Max(106, measured.Height + 72);
            };
            page.Controls.Add(row);
        }
    }

    private void BuildSetupPage()
    {
        Heading("Game setup", "Prepare the game data for your selected profile.");
        var readiness = controller.GetReadiness();
        page.Controls.Add(palette.Label(readiness.Summary, 12, readiness.Ready ? palette.Success : palette.Muted));
        var setupButton = palette.Button("Run setup", () => StartOnUi(RunSetupAsync), primary: true);
        setupButton.Enabled = setupCancellation is null && runningGames.Count == 0 && !controller.HasChanges;
        Actions().Controls.Add(setupButton);
        if (setupCancellation is not null) page.Controls.Add(palette.Label("Setup is running. You can cancel below.", 11, palette.Muted));
    }

    private async Task RunSetupAsync()
    {
        if (setupCancellation is not null) return;
        if (controller.HasChanges) { Notify("Apply or revert your changes before running setup.", true); return; }
        setupCancellation = new CancellationTokenSource();
        var cancellation = setupCancellation;
        ShowPage("setup");
        var detail = palette.Label("Starting setup…", 11);
        var progressBar = new ProgressBar { Height = 14, Style = ProgressBarStyle.Marquee, Margin = new Padding(0, 8, 0, 16) };
        page.Controls.Add(detail);
        page.Controls.Add(progressBar);
        Actions().Controls.Add(palette.Button("Cancel setup", () => cancellation.Cancel()));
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
            Notify("Setup complete.");
        }
        catch (OperationCanceledException) { gate.Close(); Notify("Setup cancelled."); }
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
                    ? $"Updated to {finished.Version}. Your settings and saves came along; the previous version stays in {finished.PreviousDirectory} until you remove it."
                    : $"Updated to {finished.Version}. Your settings and saves came along.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var quiet = await service.QuietCheckAsync();
        if (quiet?.Latest is not { } latest || IsDisposed) return;
        updateCheck ??= quiet;
        if (navigationButtons.TryGetValue("updates", out var button))
        {
            button.Text = "Updates · " + latest.Version;
            button.AccessibleDescription = $"Version {latest.Version} is available";
        }
        if (currentPage == "updates") ShowPage("updates");
        else if (status.ForeColor != palette.Error) Notify($"Version {latest.Version} is available. Open Updates to read what's new.");
    }

    private bool CanInstallUpdate(out string? reason)
    {
        reason = updates?.CannotInstallReason;
        if (reason is null && runningGames.Count > 0) reason = "Close the game before updating.";
        if (reason is null && setupCancellation is not null) reason = "Wait for setup to finish before updating.";
        if (reason is null && controller.HasChanges) reason = "Apply or revert your settings before updating.";
        return reason is null && updateOperation is null && updateInstalled is null && updateCheck?.IsNewer == true;
    }

    private void BuildUpdatesPage()
    {
        var service = updates!;
        Heading("Updates", "Nothing is downloaded or installed until you choose to.");
        page.Controls.Add(palette.Label("This version: " + (service.CurrentVersion?.ToString() ?? "unknown"), 12));
        if (service.ManagedByRecompLauncher)
        {
            var managed = palette.Label(UpdateService.RecompLauncherNote, 12, palette.Text);
            managed.Name = "update.managed";
            page.Controls.Add(managed);
            return;
        }
        var latest = updateCheck?.Latest;
        var skipped = latest is not null && service.IsSkipped(latest);
        string summary;
        Color color;
        if (updateInstalled is { } installed) { summary = $"Version {installed.Version} is installed. Restart to start using it."; color = palette.Success; }
        else if (updateCheck is null) { summary = "Check to see whether a newer version is available."; color = palette.Muted; }
        else if (latest is null) { summary = "No release for this computer was found."; color = palette.Muted; }
        else if (updateCheck.IsNewer) { summary = $"Version {latest.Version} is available · {Megabytes(latest.Package.Size)} download" + (skipped ? " · you skipped this version" : ""); color = palette.Accent; }
        else { summary = $"You have the latest version ({updateCheck.Current})."; color = palette.Success; }
        var heading = palette.Label(summary, 13, color);
        heading.Font = LauncherPalette.Font(13, FontStyle.Bold);
        heading.Name = "update.summary";
        page.Controls.Add(heading);
        if (latest is not null && updateInstalled is null)
        {
            page.Controls.Add(palette.Label(latest.Title, 11, palette.Muted));
            var notes = new TextBox
            {
                Name = "update.notes", Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, Height = 190,
                Text = latest.Notes.Length == 0 ? "This release has no notes." : latest.Notes.Replace("\n", Environment.NewLine),
                BackColor = palette.Surface, ForeColor = palette.Text, BorderStyle = BorderStyle.None, Font = LauncherPalette.Font(10),
                AccessibleName = "What's new in this release", Margin = new Padding(0, 0, 0, 10)
            };
            page.Controls.Add(notes);
        }
        updateDetail = palette.Label(updateMessage ?? "", 10, updateMessageError ? palette.Error : palette.Muted);
        updateDetail.Name = "update.detail";
        page.Controls.Add(updateDetail);
        updateProgress = new ProgressBar { Height = 14, Visible = updateOperation is not null, Margin = new Padding(0, 4, 0, 10), AccessibleName = "Update progress" };
        page.Controls.Add(updateProgress);
        var actions = Actions();
        if (updateInstalled is not null)
            actions.Controls.Add(palette.Button("Restart now", RestartIntoUpdate, primary: true, width: 170));
        else if (updateOperation is not null)
            actions.Controls.Add(palette.Button("Cancel", () => updateOperation?.Cancel(), width: 120));
        else
        {
            var newer = updateCheck?.IsNewer == true;
            if (newer)
            {
                updateInstallButton = palette.Button("Download and install", () => StartOnUi(InstallUpdateAsync), primary: true, width: 220);
                actions.Controls.Add(updateInstallButton);
            }
            actions.Controls.Add(palette.Button(updateCheck is null ? "Check for updates" : "Check again", () => StartOnUi(CheckUpdatesAsync), primary: !newer, width: 190));
            if (newer && !skipped) actions.Controls.Add(palette.Button("Skip this version", SkipUpdate, width: 180));
            if (newer && !CanInstallUpdate(out var reason) && reason is not null) page.Controls.Add(palette.Label(reason, 10, palette.Muted));
        }
        var checkOnStart = new CheckBox
        {
            Name = "update.check-on-start", Text = "Check for updates when the launcher starts", AutoSize = true, Height = 34,
            Checked = service.Preferences.CheckOnStart, ForeColor = palette.Text, Margin = new Padding(0, 8, 0, 6)
        };
        checkOnStart.CheckedChanged += (_, _) =>
        {
            try { service.SetCheckOnStart(checkOnStart.Checked); Notify(checkOnStart.Checked ? "The launcher will check for updates when it starts." : "The launcher will not check for updates on its own."); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Notify("Could not save that choice: " + error.Message, true); }
        };
        page.Controls.Add(checkOnStart);
        page.Controls.Add(palette.Label("Updates install beside this folder as a new version folder. Your settings and saves stay in your user data folder " +
            "and are never deleted, and this version stays in place as a fallback. Downloads are refused unless they match their published SHA-256 checksum.", 10, palette.Muted));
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
        catch (OperationCanceledException) { SetUpdateMessage("Cancelled. Nothing was changed.", false); }
        catch (UpdateException error) { SetUpdateMessage(error.Message, true); }
        catch (Exception error) { SetUpdateMessage("The update stopped: " + error.Message, true); }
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
        if (updateDetail is not null) updateDetail.Text = "Checking for a newer version…";
        updateCheck = await updates!.CheckAsync(token);
        SetUpdateMessage(updateCheck.IsNewer ? "Read what's new, then choose Download and install." : updateCheck.Latest is null ? "No downloadable release was found." : "Nothing to do.", false);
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
                updateDetail.Text = value.Phase == "Downloading" ? $"Downloading · {Megabytes(value.Done)} of {Megabytes(value.Total)}" : value.Phase + "…";
            });
            updateInstalled = await updates!.DownloadAndInstallAsync(release, progress, token);
            var shortcuts = updateInstalled.Shortcuts.Count == 0 ? "" : $" Updated {updateInstalled.Shortcuts.Count} shortcut{(updateInstalled.Shortcuts.Count == 1 ? "" : "s")}.";
            SetUpdateMessage($"Installed and verified {release.Version} in {updateInstalled.NewDirectory}.{shortcuts} {string.Join(" ", updateInstalled.Warnings)}".Trim(), false);
        });
    }

    private void SkipUpdate()
    {
        if (updateCheck?.Latest is not { } latest) return;
        try
        {
            updates!.SkipVersion(latest.Version);
            if (navigationButtons.TryGetValue("updates", out var button)) button.Text = "Updates";
            SetUpdateMessage($"Version {latest.Version} will not be announced at start-up. A later version will be.", false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SetUpdateMessage("Could not save that choice: " + error.Message, true); }
        ShowPage("updates");
    }

    private void RestartIntoUpdate()
    {
        if (updateInstalled is null) return;
        try { UpdateService.StartInstalledLauncher(updateInstalled); Close(); }
        catch (Exception error) { Notify("Could not start the new version: " + error.Message + " Start it from " + updateInstalled.NewDirectory + ".", true); }
    }

    private static string Megabytes(long bytes) => bytes < 1048576 ? $"{Math.Max(1, bytes / 1024)} KB" : $"{bytes / 1048576.0:0.0} MB";

    private FlowLayoutPanel Actions()
    {
        var actions = new FlowLayoutPanel { Height = 60, WrapContents = true, Margin = new Padding(0, 6, 0, 12), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        page.Controls.Add(actions);
        return actions;
    }

    private void ConfigureChoice(ComboBox choice)
    {
        choice.DropDownStyle = ComboBoxStyle.DropDownList;
        choice.DrawMode = DrawMode.OwnerDrawFixed;
        choice.ItemHeight = 25;
        choice.BackColor = palette.Surface;
        choice.ForeColor = palette.Text;
        choice.FlatStyle = FlatStyle.Flat;
        choice.DrawItem += (_, args) =>
        {
            using var brush = new SolidBrush(palette.Surface);
            args.Graphics.FillRectangle(brush, args.Bounds);
            if (args.Index >= 0) TextRenderer.DrawText(args.Graphics, choice.Items[args.Index]!.ToString(), choice.Font,
                new Rectangle(args.Bounds.X + 6, args.Bounds.Y, args.Bounds.Width - 12, args.Bounds.Height),
                (args.State & DrawItemState.Selected) != 0 ? palette.Accent : palette.Text,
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
        if (selection.Profile.Id == controller.Profile.Id) return;
        if (controller.HasChanges)
        {
            SynchronizeProfile();
            Notify("Apply or revert your changes before switching profiles.", true);
            return;
        }
        try
        {
            controller.SelectProfile(selection.Profile.Id);
            ShowPage(currentPage);
            Notify("Loaded " + controller.Profile.Title + ".");
        }
        catch (Exception error) { SynchronizeProfile(); Notify(error.Message, true); }
    }

    private void SetOption(string id, JsonElement value)
    {
        try { controller.SetOption(id, value); Notify(controller.HasChanges ? "You have unapplied changes." : "Your settings match the saved profile."); }
        catch (Exception error) { Notify(error.Message, true); }
        RefreshActions();
    }

    private void Apply()
    {
        try { controller.Apply(); Notify("Settings applied."); }
        catch (Exception error) { Notify(error.Message, true); }
        RefreshActions();
    }

    private void Revert()
    {
        try { controller.Reload(); ShowPage(currentPage); Notify("Your saved settings are loaded."); }
        catch (Exception error) { Notify(error.Message, true); }
        RefreshActions();
    }

    private void Launch(bool resume)
    {
        try
        {
            if (controller.HasChanges) { Notify("Apply or revert your changes before starting the game.", true); return; }
            var plan = controller.BuildLaunchPlan(resume);
            var backupNote = BackupBeforePlay();
            controllerSession?.Backend?.Suspend();
            var running = ProcessGameRuntime.Start(plan);
            runningGames.Add(running);
            Notify("Game started." + backupNote);
        }
        catch (Exception error) { Notify(error.Message, true); }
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
            Notify(failedExit is { } code ? $"The game closed unexpectedly (exit code {code})." + (DiagnosticsDirectory() is { } logs ? " Logs: " + logs : "")
                : "Game closed. Your progress is ready to view.", failedExit is not null);
        }
        RefreshActions();
    }

    private void RefreshActions()
    {
        var busy = setupCancellation is not null || updateOperation is not null;
        apply.Enabled = !busy && controller.HasChanges;
        revert.Enabled = !busy && controller.HasChanges;
        profiles.Enabled = !busy && runningGames.Count == 0;
        foreach (var entry in navigationButtons) entry.Value.Enabled = !busy;
        try
        {
            var readiness = controller.GetReadiness();
            if (readinessLabel is not null)
            {
                readinessLabel.Text = readiness.Summary;
                readinessLabel.ForeColor = readiness.Ready ? palette.Success : palette.Muted;
            }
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
        if (updateInstallButton is not null) updateInstallButton.Enabled = CanInstallUpdate(out _);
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
        Heading("Could not open this page", error.Message);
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
        var width = Math.Max(300, page.ClientSize.Width - page.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 2);
        foreach (Control control in page.Controls)
        {
            if (control is Label label) label.MaximumSize = new Size(width, 0);
            else control.Width = width;
        }
        if (reader is not null) reader.Height = Math.Max(240, page.ClientSize.Height - reader.Top - page.Padding.Bottom - 4);
    }

    private void BuildLibraryPage()
    {
        Heading("Manual & extras", "The documents that came with the game. Use the arrow keys to turn pages.");
        foreach (var document in library)
        {
            var pages = document.Pages.Count(File.Exists);
            var card = new Panel { Height = 84, Margin = new Padding(0, 0, 0, 10), BackColor = palette.Surface, Padding = new Padding(18, 12, 18, 12) };
            var open = palette.Button("Read", () => ShowPage("document:" + document.Id + ":0"), width: 90);
            open.Dock = DockStyle.Right;
            open.AccessibleName = "Read " + document.Title;
            var name = palette.Label(document.Title, 12);
            name.Font = LauncherPalette.Font(12, FontStyle.Bold);
            name.Dock = DockStyle.Top;
            var summary = palette.Label((string.IsNullOrWhiteSpace(document.Description) ? "" : document.Description + "  ·  ") + (pages == 1 ? "1 page" : pages + " pages"), 10, palette.Muted);
            summary.AutoSize = false;
            summary.AutoEllipsis = true;
            summary.Dock = DockStyle.Fill;
            var words = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, 14, 0) };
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
        var document = library.FirstOrDefault(item => item.Id == id) ?? throw new InvalidOperationException("That document is no longer available.");
        var pages = document.Pages.Where(File.Exists).ToList();
        var index = split > 0 && int.TryParse(reference[(split + 1)..], out var parsed) ? Math.Clamp(parsed, 0, pages.Count - 1) : 0;
        currentPage = "document:" + id + ":" + index;
        var title = palette.Label(document.Title, 18);
        title.Font = LauncherPalette.Font(18, FontStyle.Bold);
        page.Controls.Add(title);
        var actions = Actions();
        actions.Controls.Add(palette.Button("All documents", () => ShowPage("library"), width: 150));
        var previous = palette.Button("Previous", () => ShowPage("document:" + id + ":" + (index - 1)), width: 110);
        previous.Enabled = index > 0;
        var next = palette.Button("Next", () => ShowPage("document:" + id + ":" + (index + 1)), primary: true, width: 110);
        next.Enabled = index < pages.Count - 1;
        actions.Controls.Add(previous);
        actions.Controls.Add(next);
        var path = pages[index];
        actions.Controls.Add(palette.Button("Open full size", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }), width: 150));
        readerPosition = palette.Label($"Page {index + 1} of {pages.Count}", 11, palette.Muted);
        readerPosition.Margin = new Padding(12, 14, 0, 0);
        actions.Controls.Add(readerPosition);
        using (var stream = File.OpenRead(path))
        using (var decoded = Image.FromStream(stream))
            readerImage = new Bitmap(decoded); // a copy, so the file is not held open
        reader = new PictureBox { Image = readerImage, SizeMode = PictureBoxSizeMode.Zoom, BackColor = palette.Background, Height = 480, Margin = Padding.Empty,
            AccessibleName = $"{document.Title}, page {index + 1} of {pages.Count}", AccessibleRole = AccessibleRole.Graphic };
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
            Notify("Cancelling the update safely. Close the launcher when it has finished.");
            return;
        }
        if (setupCancellation is not null)
        {
            setupCancellation.Cancel();
            args.Cancel = true;
            Notify("Cancelling setup. Close the launcher when it has finished.");
            return;
        }
        if (controller.HasChanges && MessageBox.Show(this, "Close without applying your changes?", "Unapplied settings",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) args.Cancel = true;
    }

    /// <summary>Renders every declared page without launching the game or applying settings.</summary>
    public IReadOnlyList<string> RenderSmokeTest(string outputDirectory)
    {
        outputDirectory = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(outputDirectory) || File.Exists(outputDirectory)) throw new IOException("Smoke-test output must be a fresh directory.");
        Directory.CreateDirectory(outputDirectory);
        var images = new List<string>();
        rememberPlacement = false;
        StartPosition = FormStartPosition.CenterScreen;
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

    private object VerifyDraftControls()
    {
        var option = controller.Definition.Options.FirstOrDefault(value => value.Kind == OptionKind.Boolean && !IsOwnSection(value.Section));
        if (option is null) return new { tested = false, reason = "No boolean option was declared." };
        if (controller.HasChanges) throw new InvalidOperationException("Smoke testing requires a clean saved profile.");
        var originalProfile = controller.Profile.Id;
        var originalRevision = controller.Snapshot.Revision;
        ShowPage("section:" + option.Section);
        var checkbox = page.Controls.Find("option:" + option.Id, true).OfType<CheckBox>().Single();
        var edited = !checkbox.Checked;
        checkbox.Checked = edited;
        if (!controller.HasChanges) throw new InvalidOperationException("Option edits did not create a draft.");
        ShowPage("play");
        if (playButton is null || playButton.Enabled || !apply.Enabled || !revert.Enabled)
            throw new InvalidOperationException("Unapplied changes did not disable Play or enable Apply/Revert.");
        var profileSwitchTested = profiles.Items.Count > 1;
        if (profileSwitchTested)
        {
            profiles.SelectedIndex = (profiles.SelectedIndex + 1) % profiles.Items.Count;
            if (controller.Profile.Id != originalProfile || ((ProfileItem)profiles.SelectedItem!).Profile.Id != originalProfile)
                throw new InvalidOperationException("A dirty profile switch discarded a draft.");
        }
        ShowPage("section:" + option.Section);
        checkbox = page.Controls.Find("option:" + option.Id, true).OfType<CheckBox>().Single();
        if (checkbox.Checked != edited) throw new InvalidOperationException("Navigation discarded an unapplied option.");
        if (controller.Snapshot.Revision != originalRevision) throw new InvalidOperationException("A draft edit wrote the saved revision.");
        Revert();
        if (controller.HasChanges) throw new InvalidOperationException("Revert did not restore saved options.");
        return new { tested = true, navigationPreservedDraft = true, dirtyPlayDisabled = true, profileSwitchTested, revertRestoredSaved = true };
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
            DisposeExtensions();
            foreach (var running in runningGames) running.Dispose();
            runningGames.Clear();
        }
        base.Dispose(disposing);
    }

    private sealed record ProfileItem(ProfileDescriptor Profile) { public override string ToString() => Profile.Title; }
    private sealed record OptionItem(ChoiceItem Choice) { public override string ToString() => Choice.Label; }

    /// <summary>The version to show at all times: the adapter's own (<see cref="IGameVersion"/>), else the
    /// update service's current version, else none.</summary>
    private static string? DisplayVersion(object adapter)
    {
        try
        {
            if (adapter is IGameVersion own && !string.IsNullOrWhiteSpace(own.DisplayVersion)) return own.DisplayVersion.Trim();
            if (adapter is Companion.Launcher.Updates.IUpdatableGame updatable && !string.IsNullOrWhiteSpace(updatable.CurrentVersion)) return updatable.CurrentVersion!.Trim();
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or IOException) { }
        return null;
    }

}
