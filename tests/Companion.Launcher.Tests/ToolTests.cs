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
        return checks;
    }
}
