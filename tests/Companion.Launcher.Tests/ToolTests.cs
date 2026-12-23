using Companion.Launcher.Core;
using System.Text.Json;

/// <summary>0.15.0: tools that report results, tools placed within a section, and section intros. Synthetic only.</summary>
static class ToolTests
{
    sealed class ToolSet(params LauncherTool[] tools) : IGameTools { public IReadOnlyList<LauncherTool> Tools { get; } = tools; }

    static Task<LauncherToolResult> Typed(LauncherToolContext context) => Task.FromResult(LauncherToolResult.Success("typed"));

    public static async Task<int> Run()
    {
        var checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; }
        var context = new LauncherToolContext(new ProfileDescriptor("p", "P", "p"), new Dictionary<string, JsonElement>(), null, null, CancellationToken.None);

        var typed = new LauncherTool("a", "A", "", Typed);
        var lambda = new LauncherTool("b", "B", "", async _ => { await Task.Yield(); return LauncherToolResult.Failure("Could not connect: wrong password"); });
        var plain = new LauncherTool("c", "C", "", async _ => await Task.Yield());
        Check((await typed.RunForResultAsync(context)) is { Succeeded: true, Message: "typed" }, "a method returning a result reports it");
        Check((await lambda.RunForResultAsync(context)) is { Succeeded: false, Message: "Could not connect: wrong password" }, "an async lambda returning a failure reports it");
        Check(await plain.RunForResultAsync(context) is null, "a plain tool reports no result (the shell says \"finished\")");
        var thrown = new LauncherTool("d", "D", "", _ => throw new InvalidOperationException("boom"));
        try { await thrown.RunForResultAsync(context); Check(false, "a throwing tool still throws"); }
        catch (InvalidOperationException error) { Check(error.Message == "boom", "a throwing tool still throws"); }

        var definition = new GameDefinition("g", "G", "", new[]
        {
            new OptionDefinition("mw.slot", "Multiworld", "Slot", OptionKind.Text, OptionValue.From(""), null),
            new OptionDefinition("mw.host", "Multiworld", "Server", OptionKind.Text, OptionValue.From(""), null),
            new OptionDefinition("music.on", "Music", "Music", OptionKind.Boolean, OptionValue.From(true), null),
        }) { SectionIntros = new Dictionary<string, string> { ["Multiworld"] = "  1. Install.\n2. Play.  ", ["Empty"] = " " } };
        Check(definition.SectionIntro("Multiworld") == "1. Install.\n2. Play." && definition.SectionIntro("Empty") is null && definition.SectionIntro("Music") is null,
            "intros are trimmed, keep line breaks, and blank or missing ones are null");
        Check(new GameDefinition("g", "G", "", Array.Empty<OptionDefinition>()).SectionIntro("x") is null, "a definition without intros has none");

        var set = new ToolSet(
            new LauncherTool("top", "", "", Typed, Section: "Multiworld"),
            new LauncherTool("after", "", "", Typed, Section: "Multiworld") { After = "mw.host" },
            new LauncherTool("after2", "", "", Typed, Section: "Multiworld") { After = "mw.host" },
            new LauncherTool("stray", "", "", Typed, Section: "Multiworld") { After = "music.on" },
            new LauncherTool("music", "", "", Typed, Section: "Music"),
            new LauncherTool("nowhere", "", "", Typed, Section: "Missing"),
            new LauncherTool("loose", "", "", Typed));
        Check(LauncherToolLayout.AtTop(definition, set, "Multiworld").Select(tool => tool.Id).SequenceEqual(new[] { "top", "stray" }),
            "the top of a section has its unanchored tools, and a tool anchored to an option on another page");
        Check(LauncherToolLayout.After(set, "Multiworld", "mw.host").Select(tool => tool.Id).SequenceEqual(new[] { "after", "after2" }), "tools after one option keep their order");
        Check(LauncherToolLayout.ForToolsPage(set, new[] { "Multiworld" }).Select(tool => tool.Id).SequenceEqual(new[] { "music", "nowhere", "loose" }),
            "the Tools page keeps tools whose section has no settings page (Music's own page, a missing section), so none is lost");
        // 0.16.0: what a plain joystick has that the game cannot read.
        Check(new Companion.Launcher.Input.RawJoystickCounts(15, 6, 0).UnreadNote() is null, "15 buttons and 6 axes: everything is read");
        Check(new Companion.Launcher.Input.RawJoystickCounts(20, 8, 2).UnreadNote() == "The game does not read buttons 15–19, axes 6–7, its 2 hats on a plain joystick.", "ranges and hats are named");
        Check(new Companion.Launcher.Input.RawJoystickCounts(16, 7, 1).UnreadNote() == "The game does not read button 15, axis 6, its hat (D-pad) on a plain joystick.", "a single extra is named in the singular");
        var plainJoystick = new Companion.Launcher.Input.ControllerDeviceInfo("1", "Xbox 360 Controller", 0x045e, 0x028e, "", Companion.Launcher.Input.Sdl3ControllerBackend.RawJoystickType);
        Check(Companion.Launcher.Input.ControllerIdentifier.Identify(plainJoystick).LayoutId == Companion.Launcher.Input.ControllerLayouts.RawJoystick,
            "a plain joystick is labelled by raw number even when its IDs are a known gamepad's (the game reads it raw)");
        Check(Companion.Launcher.Input.ControllerIdentifier.Identify(plainJoystick, "xbox").LayoutId == "xbox", "the player can still choose another layout for it");
        Check(Companion.Launcher.Input.ControllerLayouts.Menu.Any(item => item.Id == Companion.Launcher.Input.ControllerLayouts.RawJoystick), "the layout menu offers it");
        // 0.18.0: credits.
        var credits = new GameCredits("Made by them.", new[] { new CreditLink("Site", new Uri("https://example.invalid/")) },
            new[] { CreditGroup.Of("Maps", "A", "B"), CreditGroup.WithRoles("Thanks", ("C", "a tool")) with { Note = "note" } });
        Check(credits.Validated() == credits && credits.Groups[0].Entries[1] is { Name: "B", Role: null } && credits.Groups[1] is { Note: "note" } && credits.Groups[1].Entries[0].Role == "a tool",
            "credits keep names, order, roles and notes");
        foreach (var (wrong, label) in new[]
        {
            (credits with { Groups = Array.Empty<CreditGroup>() }, "no groups"), (credits with { Groups = new[] { CreditGroup.Of("Maps") } }, "an empty group"),
            (credits with { Groups = new[] { CreditGroup.Of("Maps", " ") } }, "a blank name"),
            (credits with { Links = new[] { new CreditLink("x", new Uri("file:///C:/Windows/notepad.exe")) } }, "a link that is not a web page"),
            (credits with { Links = new[] { new CreditLink("x", new Uri("relative", UriKind.Relative)) } }, "a relative link"),
        })
        {
            var refused = false;
            try { wrong.Validated(); } catch (ArgumentException) { refused = true; }
            Check(refused, "credits refuse " + label);
        }
        return checks;
    }
}
