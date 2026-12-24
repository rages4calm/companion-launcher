using System.Text.Json;
using Companion.Launcher.Core;

/// <summary>0.21.0: a made-up game whose file takes long to check, held back until the test lets it go.</summary>
sealed class CheckAdapter(string root) : JsonGameAdapterBase(new("check-game", "Check Game", "Synthetic", new[]
    {
        OptionDefinition.FilePath("disc", "Game", "Your disc", "", PathPicker.File("Discs", "cue"), "Your own disc."),
        new OptionDefinition("sound", "Game", "Sound", OptionKind.Boolean, OptionValue.From(true)),
    }), new[] { new ProfileDescriptor("original", "Original", "original") }, root), IBackgroundCheck, IOptionAvailability
{
    private readonly HashSet<string> known = new();
    public readonly SemaphoreSlim Go = new(0);
    public int Runs;
    private static string Disc(IReadOnlyDictionary<string, JsonElement> values) => values["disc"].GetString() ?? "";
    private bool Known(string disc) { lock (known) return known.Contains(disc); }
    public string? PendingCheck(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) => Disc(values) is { Length: > 0 } disc && !Known(disc) ? disc : null;
    public async Task RunCheckAsync(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, IProgress<OperationProgress>? progress, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Runs);
        progress?.Report(new("Checking your disc…", 0.4));
        await Go.WaitAsync(cancellationToken);
        lock (known) known.Add(Disc(values));
    }
    public override Readiness CheckReady(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
        Disc(values).Length == 0 ? new(false, "Choose your disc.") { Choose = new[] { "disc" } } : Known(Disc(values)) ? new(true, "Your disc is right.") : new(false, "Your disc is not checked yet.");
    public OptionAvailability CheckOptions(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values) =>
        Known(Disc(values)) ? new OptionAvailability().Note("disc", "Checked: it is the right one.") : new();
    public override LaunchPlan BuildLaunchPlan(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, bool resume) => throw new NotSupportedException();
}
