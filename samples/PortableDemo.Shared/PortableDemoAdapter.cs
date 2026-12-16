using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.RetroAchievements;

namespace Companion.Template;

public sealed class PortableDemoAdapter : JsonGameAdapterBase, IRetroAchievementsGame, IControllerAwareGame, IGameSaves, IGameTools, IGamePresets, IGameDiagnostics, Companion.Launcher.Music.IMusicPackGame, Companion.Launcher.Languages.ILanguageGame
{
    // Music packs and languages
    public IReadOnlyList<Companion.Launcher.Music.MusicTrack> Tracks => TemplateFeatures.MusicTracks;
    public string MusicDirectory(ProfileDescriptor profile) => TemplateFeatures.MusicDirectory(ProfileDirectory(profile));
    public string TrackFileName(int number) => TemplateFeatures.TrackFileName(number);
    public string LanguageOptionId => "language";
    public IReadOnlyList<Companion.Launcher.Languages.LanguageInfo> Languages(ProfileDescriptor profile) => TemplateFeatures.Languages(DataRoot);
    public string? PatchDirectory(ProfileDescriptor profile) => Path.Combine(DataRoot, "languages");
    public Companion.Launcher.Languages.LanguagePatchMatch IdentifyPatch(ProfileDescriptor profile, string path) => TemplateFeatures.IdentifyPatch(path);

    readonly bool mobile;
    public static readonly GameDefinition Game = new("example-trail", "Companion Template", "A reusable launcher example. No game or ROM is included.", new OptionDefinition[] {
        new("display.integer", "Display", "Integer scaling", OptionKind.Boolean, OptionValue.From(true), "Example engine setting."),
        new("display.aspect", "Display", "Aspect ratio", OptionKind.Choice, OptionValue.From("16:9"), Choices: new[] { new ChoiceItem("4:3", "4:3"), new ChoiceItem("16:9", "16:9"), new ChoiceItem("21:9", "21:9") }),
        new("audio.volume", "Audio", "Music volume", OptionKind.Integer, OptionValue.From(80), Minimum: 0, Maximum: 100),
        new("player.label", "Game", "Player label", OptionKind.Text, OptionValue.From("Player")),
        TemplateFeatures.RetroAchievementsOption, TemplateFeatures.MusicOption, TemplateFeatures.LanguageOption }, HasSetup: true, CanResume: true);

    public PortableDemoAdapter(string dataRoot, bool mobile = false) : base(Game, new[] { new ProfileDescriptor("original", "Original example", "original"), new ProfileDescriptor("challenge", "Challenge example", "challenge") }, dataRoot)
    {
        this.mobile = mobile;
    }

    /// <summary>Tests point RetroAchievements at a synthetic server; null uses retroachievements.org.</summary>
    public HttpMessageHandler? RaHandler { get; init; }

    string Engine => Path.Combine(AppContext.BaseDirectory, "Engine", OperatingSystem.IsWindows() ? "SampleEngine.exe" : "SampleEngine");
    string Marker(ProfileDescriptor profile) => Path.Combine(ProfileDirectory(profile), "synthetic-ready.txt");
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
        !File.Exists(Marker(profile)) ? new(false, "Run the synthetic setup example to enable Play.") :
        !mobile && !File.Exists(Engine) ? new(false, "Build the sample engine first.") : new(true, "Ready to run the synthetic example.");

    public override async Task SetupAsync(ProfileDescriptor profile, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        for (var step = 0; step < 3; step++) { cancellationToken.ThrowIfCancellationRequested(); progress?.Report(new("Preparing synthetic example…", step / 3.0)); await Task.Delay(100, cancellationToken); }
        Directory.CreateDirectory(ProfileDirectory(profile));
        cancellationToken.ThrowIfCancellationRequested();
        File.WriteAllText(Marker(profile), "This is synthetic demo data, not game assets.");
    }

    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) =>
        new(mobile ? "embedded-demo" : Engine, ProfileDirectory(profile), new[] { "--receipt", Path.Combine(ProfileDirectory(profile), "last-run.json"), "--profile", profile.Id, resume ? "--resume" : "--new", "--label", values["player.label"].GetString()! });

    // RetroAchievements
    public string RaClientName => "CompanionTemplate";
    public IRaCredentialStore CredentialStore(ProfileDescriptor profile) => TemplateFeatures.CredentialStore(DataRoot);
    public RaGameReference? GameFor(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => TemplateFeatures.GameFor(profile);
    public HttpMessageHandler? RaHttpHandler => RaHandler;

    // Controllers
    public IReadOnlyList<InputActionDefinition> InputActions => TemplateFeatures.InputActions;
    public string ControllerConfigurationPath(ProfileDescriptor profile) => Path.Combine(DataRoot, "controllers.json");
    public ControllerConfiguration? ImportExisting(ProfileDescriptor profile) => TemplateFeatures.ImportExisting(ProfileDirectory(profile));
    public void ExportToRuntime(ProfileDescriptor profile, ControllerConfiguration configuration) => TemplateFeatures.ExportToRuntime(ProfileDirectory(profile), configuration);
    public IEnumerable<string> Sdl3SearchDirectories => new[] { Path.Combine(AppContext.BaseDirectory, "Engine"), AppContext.BaseDirectory };
    public ControllerRuntimeFeatures RuntimeFeatures => TemplateFeatures.ControllerFeatures;

    // Saves, tools, presets, logs
    public IReadOnlyList<string> SaveSources(ProfileDescriptor profile) => TemplateFeatures.SaveSources(ProfileDirectory(profile));
    public string BackupDirectory(ProfileDescriptor profile) => TemplateFeatures.BackupDirectory(ProfileDirectory(profile));
    public IReadOnlyList<LauncherTool> Tools => new[] { TemplateFeatures.DiagnosticsTool(ProfileDirectory) };
    public IReadOnlyList<OptionPreset> Presets => TemplateFeatures.Presets;
    public string? LogDirectory(ProfileDescriptor profile) => TemplateFeatures.LogDirectory(ProfileDirectory(profile));
}
