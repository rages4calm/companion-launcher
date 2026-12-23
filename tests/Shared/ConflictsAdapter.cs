using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Languages;
using Companion.Launcher.RetroAchievements;

/// <summary>0.19.0 fixture: a language that rules out other settings, and a choice that needs a file. Synthetic only.</summary>
internal sealed class ConflictsAdapter(string dataRoot) : JsonGameAdapterBase(
    new GameDefinition("conflicts", "Conflicts Probe", "Synthetic.", new[]
    {
        new OptionDefinition("language", "Language", "Language", OptionKind.Choice, OptionValue.From("en"), "The language the game is played in.",
            Choices: new[] { new ChoiceItem("en", "English"), new ChoiceItem("de", "German"), new ChoiceItem("xx", "Testish") }),
        new OptionDefinition("lang.names", "Language", "Original names", OptionKind.Boolean, OptionValue.From(true), "Keeps the names of the first release."),
        new OptionDefinition("script", "Mods", "Script", OptionKind.Choice, OptionValue.From("original"), "Which English script to read.",
            Choices: new[] { new ChoiceItem("original", "Original script"), new ChoiceItem("definitive", "Definitive script"), new ChoiceItem("short", "Short script") }),
        new OptionDefinition("mod.dash", "Mods", "Dash button", OptionKind.Boolean, OptionValue.From(false), "Hold B to run."),
        new OptionDefinition("mod.font", "Mods", "Sharper font", OptionKind.Choice, OptionValue.From("on"), "Redraws the letters.",
            Choices: new[] { new ChoiceItem("off", "Off"), new ChoiceItem("on", "On") }),
        new OptionDefinition("mod.speed", "Mods", "Text speed", OptionKind.Integer, OptionValue.From(3), "1 is slow.", 1, 9),
        OptionDefinition.FilePath("mod.file", "Mods", "Extra patch", "my-patch.ips", PathPicker.File("Patches", "ips"), "A patch of your own."),
        OptionDefinition.KeyBinding("mod.key", "Mods", "Dash key", "X"),
        new OptionDefinition("mod.name", "Mods", "Hero name", OptionKind.Text, OptionValue.From("Nobody"), "Up to five letters."),
        new OptionDefinition("retroachievements.enabled", "RetroAchievements", "Use RetroAchievements", OptionKind.Boolean, OptionValue.From(true)),
    })
    {
        SectionIntros = new Dictionary<string, string>
        {
            ["Language"] = "Some mods only work in English.", ["RetroAchievements"] = "Achievements need the original script.",
        }
    },
    new[] { new ProfileDescriptor("original", "Original", "original") }, dataRoot), IOptionAvailability, ILanguageGame, IRetroAchievementsGame
{
    public const string FontReason = "The German script has its own letters, so this font would leave the umlauts out.";
    public const string FileNote = "Dash is on, so only the menus of this patch are used.";
    public string ScriptPatch => Path.Combine(DataRoot, "definitive.ips");
    public int Asked { get; private set; }
    public bool Fails { get; set; }

    public OptionAvailability CheckOptions(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values)
    {
        Asked++;
        if (Fails) throw new IOException("synthetic disk error");
        var answer = new OptionAvailability().Disable("no.such.option", "Ignored.");
        if (values["mod.dash"].GetBoolean()) answer.Note("mod.file", FileNote).Note("script", "Dash is on.");
        if (!File.Exists(ScriptPatch)) answer.DisableChoice("script", "definitive", "needs its .ips file");
        if (values["language"].GetString() == "de")
            foreach (var id in new[] { "lang.names", "mod.font", "mod.speed", "mod.file", "mod.key", "mod.name" }) answer.Disable(id, FontReason);
        return answer;
    }

    public string LanguageOptionId => "language";
    public IReadOnlyList<LanguageInfo> Languages(ProfileDescriptor profile) => new[] { new LanguageInfo("en", "English", true), new LanguageInfo("de", "German", true) };
    public string RaClientName => "ConflictsProbe";
    public IRaCredentialStore CredentialStore(ProfileDescriptor profile) => new TokenFileStore(Path.Combine(DataRoot, "ra.token"));
    public RaGameReference? GameFor(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => null;
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(false, "Synthetic probe.");
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => throw new NotSupportedException();
}
