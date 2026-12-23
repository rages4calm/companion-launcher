using Companion.Launcher.Core;

/// <summary>0.19.0: options and choices a game rules out for the current settings. Synthetic only.</summary>
static class AvailabilityTests
{
    public static int Run(string root)
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        var adapter = new ConflictsAdapter(Path.Combine(root, "conflicts"));
        var controller = new LauncherController(adapter);
        OptionDefinition Option(string id) => adapter.Definition.Options.Single(option => option.Id == id);
        var values = controller.Snapshot.Values;

        var english = controller.CheckAvailability();
        Check(english.ReasonFor(Option("mod.font"), values["mod.font"]) is null && english.ReasonFor(Option("script"), "definitive") == "needs its .ips file"
            && english.ReasonFor(Option("script"), "original") is null, "only the choice without its file is ruled out");
        Check(english.LabelFor(Option("script"), Option("script").Choices![1]) == "Definitive script (needs its .ips file)", "a ruled-out choice says why in the list");
        controller.SetOption("language", OptionValue.From("de"));
        var draft = controller.CheckAvailability();
        Check(controller.HasOptionChanges && draft.ReasonFor(Option("mod.font"), values["mod.font"]) == ConflictsAdapter.FontReason, "unsaved values are what the game is asked about");
        controller.Commit("language", OptionValue.From("de"));
        controller.Commit("mod.font", OptionValue.From("off"));
        Check(new LauncherController(adapter).Snapshot.Values["mod.font"].GetString() == "off", "a ruled-out option still validates, saves and loads");
        controller.Commit("script", OptionValue.From("definitive"));
        Check(controller.CheckAvailability().NoteFor(Option("script"), controller.Snapshot.Values["script"]) == "Definitive script: needs its .ips file"
            && controller.CheckAvailability().ReasonFor(Option("script"), controller.Snapshot.Values["script"]) is null, "a ruled-out current choice is explained, and can be changed");

        var sided = new OptionAvailability().DisableChoice("mod.font", "on", "On is broken.");
        Check(sided.ReasonFor(Option("mod.font"), OptionValue.From("off")) == "On is broken." && sided.ReasonFor(Option("mod.font"), OptionValue.From("on")) is null,
            "a switch is ruled out only when the side it would go to is");
        Check(new OptionAvailability().Disable("x", " ").Options["x"].Length > 5, "a blank reason still says something");

        var noted = new OptionAvailability().Note("mod.file", "Partly used.").Note("mod.name", " ").Note("script", "Dash is on.").DisableChoice("script", "definitive", "no file");
        Check(noted.NoteFor(Option("mod.file"), OptionValue.From("")) == "Partly used." && noted.ReasonFor(Option("mod.file"), OptionValue.From("")) is null && noted.Notes.Count == 2, "a note shows without ruling the option out; a blank one is ignored");
        Check(noted.NoteFor(Option("script"), OptionValue.From("definitive")) == "Definitive script: no file\nDash is on." && noted.Disable("script", "Off.").NoteFor(Option("script"), OptionValue.From("definitive")) == "Off.",
            "a note joins a ruled-out current choice, and gives way to a reason");

        adapter.Fails = true;
        Check(controller.CheckAvailability().Options.Count == 0 && controller.AvailabilityError == "synthetic disk error", "a failing check rules nothing out and keeps its message");
        adapter.Fails = false;
        controller.CheckAvailability();
        Check(controller.AvailabilityError is null, "the message goes away with the failure");

        bool Odd(int index) => index % 2 == 1;
        Check(OptionAvailability.NextIndex(5, 1, 1, Odd) == 3 && OptionAvailability.NextIndex(5, 3, 1, Odd) == 3 && OptionAvailability.NextIndex(5, 3, 1, Odd, wrap: true) == 1
            && OptionAvailability.NextIndex(5, 1, -1, Odd) == 1 && OptionAvailability.NextIndex(3, 0, 1, _ => false, wrap: true) == 0, "stepping passes over what cannot be picked");
        return checks;
    }
}
