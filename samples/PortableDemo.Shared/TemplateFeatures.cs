using System.Text;
using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.RetroAchievements;

namespace Companion.Template;

/// <summary>
/// The pieces most snesrecomp-style ports share, wired the way a real adapter would wire them. Everything here is
/// synthetic: the "runtime files" are written into the demo's own data folder, never into an installed game.
/// </summary>
public static class TemplateFeatures
{
    // ---- Music and languages (0.8.0) ----
    public static OptionDefinition MusicOption { get; } = new("music.original", "Music", "Use original music", OptionKind.Boolean, OptionValue.From(false),
        "Play the game's own music even when a pack is imported.");
    public static OptionDefinition LanguageOption { get; } = new("language", "Language", "Language", OptionKind.Choice, OptionValue.From("en"),
        "Applies the next time the game starts.", Choices: new[] { new ChoiceItem("en", "English"), new ChoiceItem("xx", "Example translation") });
    public static IReadOnlyList<Companion.Launcher.Music.MusicTrack> MusicTracks { get; } = new Companion.Launcher.Music.MusicTrack[]
    {
        new(1, "Title theme", "Title screen"), new(2, "Overworld", "Walking between towns"), new(3, "Battle", "Random encounters"),
        new(4, "Victory", "After a won battle"), new(5, "Town", "Inside towns"),
    };
    public static string MusicDirectory(string profileDirectory) => Path.Combine(profileDirectory, "msu");
    public static string TrackFileName(int number) => $"example-{number}.pcm";
    public static IReadOnlyList<Companion.Launcher.Languages.LanguageInfo> Languages(string dataRoot) => new Companion.Launcher.Languages.LanguageInfo[]
    {
        new("en", "English", true, "Built in"),
        new("xx", "Example translation", File.Exists(Path.Combine(dataRoot, "languages", "example.ips")), "From a patch you own", "Synthetic", KeepsAchievements: false),
    };
    public static Companion.Launcher.Languages.LanguagePatchMatch IdentifyPatch(string path) =>
        File.ReadAllText(path).StartsWith("PATCHEXAMPLE", StringComparison.Ordinal) ? new("xx", "Example translation")
            : throw new InvalidDataException("This is not the example translation patch.");

    public const string RetroAchievementsSection = "RetroAchievements";

    public static OptionDefinition RetroAchievementsOption { get; } = new("retroachievements.enabled", RetroAchievementsSection, "Use RetroAchievements",
        OptionKind.Boolean, OptionValue.From(false), "The game signs in with the saved token and awards Casual (softcore) achievements while you play.");

    /// <summary>The twelve SNES buttons, positional by default, plus launcher hotkeys the runtime implements.</summary>
    public static IReadOnlyList<InputActionDefinition> InputActions { get; } = SnesRecompGamepadMap.SnesActions().Concat(new InputActionDefinition[]
    {
        new("hotkey.menu", "Open the game menu", "Hotkeys", new[] { new PadBinding(PhysicalControl.Guide) }, Context: "hotkey"),
        new("hotkey.fast-forward", "Fast-forward (hold)", "Hotkeys", new[] { new PadBinding(PhysicalControl.RightTrigger) }, Context: "hotkey"),
        new("hotkey.quick-save", "Quick save", "Hotkeys", new[] { new PadBinding(PhysicalControl.RightShoulder, PhysicalControl.LeftTrigger) }, Context: "hotkey", AllowChord: true),
        new("hotkey.quick-load", "Quick load", "Hotkeys", new[] { new PadBinding(PhysicalControl.LeftShoulder, PhysicalControl.LeftTrigger) }, Context: "hotkey", AllowChord: true),
    }).ToArray();

    public static ControllerRuntimeFeatures ControllerFeatures { get; } = new(Vibration: true, StickShaping: true, StickInversion: true, Sensitivity: true, SwapSticks: false, TriggerDeadzone: true);

    public static string ConfigIni(string profileDirectory) => Path.Combine(profileDirectory, "config.ini");
    public static string CompanionInputPath(string profileDirectory) => Path.Combine(profileDirectory, "companion-input.ini");

    /// <summary>Migration: a fresh controller document starts from the runtime's existing <c>[GamepadMap] Controls</c>.</summary>
    public static ControllerConfiguration? ImportExisting(string profileDirectory)
    {
        var (document, _) = new NativeFileStore(ConfigIni(profileDirectory)).ReadIni();
        if (document?.Get("GamepadMap", "Controls") is not { Length: > 0 } controls) return null;
        var configuration = ControllerConfiguration.CreateDefault(InputActions);
        foreach (var (id, bindings) in SnesRecompGamepadMap.Read(controls, SnesRecompGamepadMap.SnesActionIds())) configuration.DefaultProfile.Bindings[id] = bindings;
        return configuration;
    }

    /// <summary>Writes the runtime's own files: the classic Controls line (so old builds keep working) and the full per-device file.</summary>
    public static void ExportToRuntime(string profileDirectory, ControllerConfiguration configuration)
    {
        Directory.CreateDirectory(profileDirectory);
        var store = new NativeFileStore(ConfigIni(profileDirectory));
        var (document, revision) = store.ReadIni();
        document ??= IniDocument.Parse("");
        document.Set("GamepadMap", "Controls", SnesRecompGamepadMap.Write(configuration.DefaultProfile, SnesRecompGamepadMap.SnesActionIds()));
        document.Set("GamepadMap", "GamepadDeadzone", SnesRecompGamepadMap.Deadzone(configuration.DefaultProfile).ToString(System.Globalization.CultureInfo.InvariantCulture));
        store.Write(document.ToBytes(), revision);
        CompanionInputIni.WriteFile(CompanionInputPath(profileDirectory), configuration, InputActions);
    }

    public static IReadOnlyList<OptionPreset> Presets { get; } = new[]
    {
        new OptionPreset("enhanced", "Enhanced", "Widescreen with integer scaling.", new Dictionary<string, JsonElement> { ["display.aspect"] = OptionValue.From("16:9"), ["display.integer"] = OptionValue.From(true) }),
        new OptionPreset("classic", "Classic", "The original 4:3 picture.", new Dictionary<string, JsonElement> { ["display.aspect"] = OptionValue.From("4:3"), ["display.integer"] = OptionValue.From(true) }),
    };

    public static IRaCredentialStore CredentialStore(string dataRoot) => new TokenFileStore(Path.Combine(dataRoot, "retroachievements.token"));

    /// <summary>
    /// A real game returns its verified ROM's RetroAchievements hash (see <see cref="RomIdentity"/>). The template has no
    /// ROM, so it names no set for seeded content and an unrecognised synthetic one otherwise.
    /// </summary>
    public static RaGameReference? GameFor(ProfileDescriptor profile) => profile.SeedId is null ? new RaGameReference("Companion Template (synthetic)") : null;

    public static IReadOnlyList<string> SaveSources(string profileDirectory) => new[] { Path.Combine(profileDirectory, "saves") };
    public static string BackupDirectory(string profileDirectory) => Path.Combine(profileDirectory, "save-backups");
    public static string LogDirectory(string profileDirectory) => Path.Combine(profileDirectory, "logs");

    public static LauncherTool DiagnosticsTool(Func<ProfileDescriptor, string> profileDirectory) => new("diagnostics", "Write a diagnostics report",
        "Records the launcher version and this profile's runtime files (names and sizes only) in the logs folder.", async context =>
        {
            var directory = profileDirectory(context.Profile);
            var logs = LogDirectory(directory);
            Directory.CreateDirectory(logs);
            context.Progress?.Report(new("Collecting file names…", 0.5));
            var report = new StringBuilder().AppendLine("Companion Template diagnostics (synthetic)").AppendLine("Launcher " + typeof(LauncherController).Assembly.GetName().Version);
            if (Directory.Exists(directory))
                foreach (var file in Directory.EnumerateFiles(directory).OrderBy(path => path, StringComparer.Ordinal))
                    report.AppendLine($"{Path.GetFileName(file)}\t{new FileInfo(file).Length}");
            await File.WriteAllTextAsync(Path.Combine(logs, "diagnostics.txt"), report.ToString(), context.CancellationToken);
        }, RequiresCleanDraft: false);
}
