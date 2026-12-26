using System.Globalization;
using System.Text;
using System.Text.Json;
using Companion.Launcher.Core;
using Companion.Launcher.Input;

/// <summary>0.22.0: the launcher's own language, and a game's translation of its own texts.</summary>
static class LanguageTests
{
    public static int Run()
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        var root = Path.Combine(Path.GetTempPath(), "companion-language-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var german = UiLanguage.Read(new MemoryStream(Encoding.UTF8.GetBytes("""{ "language": "de", "texts": { "Volume": "Lautstärke", "Empty": "", "Bad": 3 } }""")));
            Check(german is { Code: "de", Name: "de" } && german.Texts.Count == 1, "a language file without a name uses its code; empty texts stay English");
            File.WriteAllText(Path.Combine(root, "pt-BR.json"), """{ "language": "pt-BR", "name": "Português (Brasil)", "texts": { "Sync": "Sincronia", "Always": "Sempre", "Music": "Som" } }""");
            File.WriteAllText(Path.Combine(root, "broken.json"), "{");
            File.WriteAllText(Path.Combine(root, "other.json"), "{ \"name\": \"No texts\" }");
            var folder = UiLanguage.Folder(root);
            Check(folder.Count == 1 && folder[0].Code == "pt-BR", "files that are not languages are left out");
            Check(UiLanguage.Folder(Path.Combine(root, "missing")).Count == 0, "no folder, no languages");

            var options = new[]
            {
                new OptionDefinition("sync", "Music", "Sync", OptionKind.Choice, OptionValue.From("on"), "Help.", Choices: new[] { new ChoiceItem("on", "On"), new ChoiceItem("off", "Off") }),
                new OptionDefinition("when", "Music", "When", OptionKind.Choice, OptionValue.From("a"), Choices: new[] { new ChoiceItem("a", "Always"), new ChoiceItem("b", "Never") }),
            };
            var plain = new GameDefinition("words", "Words", "Synthetic", options);
            var translated = plain with { Languages = folder.Append(german).ToArray() };
            var codes = UiLanguages.Available(translated).Select(language => language.Code).ToArray();
            Check(codes[0] == "en" && codes.Contains("pt-BR") && codes.Contains("de") && codes.Distinct().Count() == codes.Length, "English, the kit's languages and the game's, each once");
            Check(UiLanguages.Choose(null, plain, new CultureInfo("pt-BR")) == "en", "without the game's translation the launcher starts in English");
            Check(UiLanguages.Choose(null, translated, new CultureInfo("pt-BR")) == "pt-BR", "with it, in the system's language");
            Check(UiLanguages.Choose(null, translated, new CultureInfo("de-AT")) == "de", "or the nearest one");
            Check(UiLanguages.Choose(null, translated, new CultureInfo("fr-FR")) == "en", "another system language gives English");
            Check(UiLanguages.Choose("pt-BR", plain, new CultureInfo("en-US")) == "pt-BR" && UiLanguages.Choose("en", translated, new CultureInfo("pt-BR")) == "en", "the player's choice comes first");
            Check(UiLanguages.Choose("xx", translated, new CultureInfo("en-US")) == "en", "a language that is gone falls back");

            var controller = new LauncherController(new WordsAdapter(translated, Path.Combine(root, "data")));
            UiLanguages.Use("pt-BR", translated);
            Check(UiText.Tr("Play") == "Jogar" && UiText.Tr("Play", "music") == "Tocar", "one English word can have two translations");
            Check(UiText.Tr("No such text") == "No such text" && UiText.Tr("Play", "nowhere") == "Play", "a missing translation shows the English");
            Check(UiText.TrF($"Player {2}") == "Jogador 2", "values go into the translated text");
            Check(UiText.GameText("Music") == "Som" && UiText.Tr("Music") == "Música", "the game's file comes first for the game's texts only");
            var sync = controller.Definition.Options[0];
            Check(sync.Label == "Sincronia" && sync.Section == "Music" && sync.Choices![0] is { Value: "on", Label: "Ligado" }, "options are shown translated; sections and values stay");
            Check(sync.IsOnOffChoice(out _, out _), "a translated On/Off choice is still a switch");
            Check(controller.Definition.Options[1].Choices!.Select(choice => choice.Label).SequenceEqual(new[] { "Sempre", "Never" }), "a choice without a translation stays English");
            Check(ReferenceEquals(controller.Definition, controller.Definition), "the translation is made once");
            controller.Commit("sync", OptionValue.From("off"));
            Check(controller.Snapshot.Values["sync"].GetString() == "off", "a translated option saves its own value");
            Check(KeyNames.Display("Left Shift") == "Shift esquerdo" && KeyNames.Normalize("Left Shift") == "Left Shift", "key names are translated where they are shown, not where they are stored");
            UiLanguages.Use("en", translated);
            Check(controller.Definition.Options[0].Label == "Sync" && UiText.Tr("Play") == "Play", "and back to English");

            // The file a translator fills in, then again after the game has gained a text.
            // 0.24.0: a list the game adds to while the launcher runs (packs, hacks) is not frozen by the translation.
            var packs = new List<ChoiceItem> { new("none", "Never") };
            var growing = new LauncherController(new WordsAdapter(translated with { Options = new[] { new OptionDefinition("pack", "Music", "Pack", OptionKind.Choice, OptionValue.From("none"), Choices: packs) } }, Path.Combine(root, "growing")));
            foreach (var code in new[] { "en", "pt-BR" })
            {
                UiLanguages.Use(code, growing.Definition);
                var shown = growing.Definition.Options[0].Choices!;
                packs.Add(new("pack-" + code, "Always"));
                Check(shown.Count == packs.Count && shown[^1].Value == "pack-" + code && shown.Last().Label == (code == "en" ? "Always" : "Sempre"), $"a choice added later is listed, translated ({code})");
                growing.SetOption("pack", OptionValue.From("pack-" + code));
                growing.Apply();
                Check(growing.Snapshot.Values["pack"].GetString() == "pack-" + code, $"and can be chosen and saved ({code})");
            }
            UiLanguages.Use("en", plain);
            var file = Path.Combine(root, "new", "pt-BR.json");
            var adapter = new WordsAdapter(translated, Path.Combine(root, "data"));
            Check(LanguageTemplate.Run(adapter, new[] { LanguageTemplate.Flag, "pt-BR", file }, TextWriter.Null) == 0, "the template is written");
            using (var made = JsonDocument.Parse(File.ReadAllText(file)))
            {
                var texts = made.RootElement.GetProperty("texts").EnumerateObject().Select(text => text.Name).ToArray();
                Check(made.RootElement.GetProperty("name").GetString() == "Português (Brasil)", "with the language's own name");
                Check(texts.Contains("Sync") && texts.Contains("Help.") && texts.Contains("Never") && texts.Contains("Choose your ROM.") && !texts.Contains("On") && !texts.Contains("Music"), "it lists the game's texts, not the ones the launcher translates");
            }
            File.WriteAllText(file, """{ "language": "pt-BR", "name": "Português (Brasil)", "texts": { "Sync": "Sincronia", "Ready.": "Pronto." } }""");
            Check(LanguageTemplate.Run(adapter, new[] { LanguageTemplate.Flag, "pt-BR", file }, TextWriter.Null) == 0, "it is completed");
            var completed = UiLanguage.Read(file);
            Check(completed.Texts["Sync"] == "Sincronia" && completed.Texts["Ready."] == "Pronto." && File.ReadAllText(file).Contains("\"Never\": \"\""), "and keeps what was translated or added by hand");
            Check(LanguageTemplate.Run(adapter, new[] { LanguageTemplate.Flag, "pt-BR" }, TextWriter.Null) == 2, "a missing file name is explained");
        }
        finally
        {
            UiLanguages.Use("en", new GameDefinition("none", "None", "", Array.Empty<OptionDefinition>()));
            Directory.Delete(root, true);
        }
        return checks;
    }

    sealed class WordsAdapter(GameDefinition definition, string root) : JsonGameAdapterBase(definition, new[] { new ProfileDescriptor("original", "Original", "original") }, root), IGameTexts
    {
        public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => new(true, "Ready.");
        public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => throw new NotSupportedException();
        public IEnumerable<string> MoreTexts => new[] { "Choose your ROM." };
    }
}
