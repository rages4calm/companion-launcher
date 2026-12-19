using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.RetroAchievements;
using Companion.Template;

namespace Companion.Demo;

public sealed class DemoAdapter : JsonGameAdapterBase, IRetroAchievementsGame, IControllerAwareGame, IGameSaves, IGameTools, IGamePresets, IGameDiagnostics, Companion.Launcher.Music.IMusicPackGame, Companion.Launcher.Languages.ILanguageGame
{
    // Music packs and languages
    public IReadOnlyList<Companion.Launcher.Music.MusicTrack> Tracks => TemplateFeatures.MusicTracks;
    public string MusicDirectory(ProfileDescriptor profile) => TemplateFeatures.MusicDirectory(ProfileDirectory(profile));
    public string TrackFileName(int number) => TemplateFeatures.TrackFileName(number);
    public string LanguageOptionId => "language";
    public IReadOnlyList<Companion.Launcher.Languages.LanguageInfo> Languages(ProfileDescriptor profile) => TemplateFeatures.Languages(DataRoot);
    public string? PatchDirectory(ProfileDescriptor profile) => Path.Combine(DataRoot, "languages");
    public Companion.Launcher.Languages.LanguagePatchMatch IdentifyPatch(ProfileDescriptor profile, string path) => TemplateFeatures.IdentifyPatch(path);

    private static readonly GameDefinition Game = new(
        "example-trail", "Companion Template", "A synthetic example for future games. No ROM or game assets are included.",
        new OptionDefinition[] {
            new("display.aspect", "Display", "Aspect ratio", OptionKind.Choice, OptionValue.From("16:9"), "Each engine decides which display options it supports.", Choices: new[] { new ChoiceItem("4:3", "4:3"), new ChoiceItem("16:9", "16:9"), new ChoiceItem("21:9", "21:9") }),
            new("display.integer", "Display", "Integer scaling", OptionKind.Boolean, OptionValue.From(true), "Example setting passed to the synthetic engine."),
            new("audio.volume", "Audio", "Music volume", OptionKind.Integer, OptionValue.From(80), "Range 0-100.", 0, 100),
            new("player.label", "Game", "Player label", OptionKind.Text, OptionValue.From("Player"), "A harmless text option used by the process fixture."),
            TemplateFeatures.RetroAchievementsOption, TemplateFeatures.MusicOption, TemplateFeatures.LanguageOption },
        Branding: Theme);

    /// <summary>
    /// The demo's branding (0.10.0): its own palette and synthetic key art (scripts/make_demo_keyart.py), so the stage shows
    /// what a game's art does. The display face is Windows' Bahnschrift when present; nothing is bundled.
    /// </summary>
    private static LauncherTheme Theme => new("#0B1316", "#16242A", "#F2B544", "#EEF2EE", "#93A7A6")
    {
        HeroImage = Path.Combine(AppContext.BaseDirectory, "Assets", "keyart.jpg"),
        Kicker = "Synthetic demo · Recompiled",
        TitleColor = "#FFF1D6",
        DisplayFont = OperatingSystem.IsWindows() ? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.Fonts), "bahnschrift.ttf") : null
    };

    public DemoAdapter() : base(Game, new[] {
        new ProfileDescriptor("original", "Original example", "original"),
        new ProfileDescriptor("challenge", "Challenge example", "challenge"),
        new ProfileDescriptor("seed-example", "Seeded example", "original", "demo-42") },
        System.Environment.GetEnvironmentVariable("COMPANION_DEMO_DATA") ?? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "CompanionTemplateDemo")) { }

    private static string Engine => Path.Combine(AppContext.BaseDirectory, "Engine", "SampleEngine.exe");

    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
        File.Exists(Engine) ? new(true, "Ready to run the synthetic process example.") : new(false, "Build the demo to supply its synthetic process fixture.");

    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) =>
        new(Engine, Path.GetDirectoryName(Engine)!, new[] {
            "--receipt", Path.Combine(ProfileDirectory(profile), "last-run.json"),
            "--profile", profile.Id, "--settings", Path.Combine(ProfileDirectory(profile), "settings.json"),
            "--aspect", values["display.aspect"].GetString()!, "--label", values["player.label"].GetString()! });

    /// <summary>Tests point RetroAchievements at a synthetic server; null uses retroachievements.org.</summary>
    public HttpMessageHandler? RaHandler { get; init; }

    // RetroAchievements: the launcher signs in and shows progress; the game's rcheevos client awards unlocks.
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
