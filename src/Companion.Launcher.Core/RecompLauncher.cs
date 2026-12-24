using System.Globalization;
using System.Text;

namespace Companion.Launcher.Core;

/// <summary>
/// A game that RecompLauncher can set up without a window: the <c>prepare</c> step of its
/// <c>recomplauncher.json</c> runs the launcher with <see cref="RecompLauncherPrepare.Flag"/>.
/// The input IDs are the manifest's <c>inputs[].id</c> values (usually just <c>game</c>, the ROM).
/// </summary>
public interface IRecompLauncherGame
{
    /// <summary>
    /// True when the game data is already built and current. RecompLauncher runs the prepare step again after
    /// every release, so this must be cheap and must not need the inputs.
    /// </summary>
    bool IsPrepared();

    /// <summary>
    /// Checks one input. Throw <see cref="InvalidDataException"/> (or <see cref="FileNotFoundException"/>) with a
    /// message for the player when it is the wrong file; RecompLauncher then asks for that input again.
    /// </summary>
    void ValidateInput(string inputId, string path);

    /// <summary>Builds the game data from the validated inputs. Leave existing data untouched on failure.</summary>
    Task PrepareAsync(IReadOnlyDictionary<string, string> inputs, IProgress<OperationProgress> progress, CancellationToken cancellationToken);
}

/// <summary>
/// RecompLauncher's headless setup protocol, shared so games stop re-implementing it:
/// <list type="bullet">
/// <item>Inputs arrive as <c>--rom=PATH</c> / <c>--rom PATH</c> (input <c>game</c>) or <c>--input=ID=PATH</c> / <c>--input ID=PATH</c>.</item>
/// <item>Progress is printed as UTF-8 lines <c>progress &lt;0-1&gt; &lt;text&gt;</c>.</item>
/// <item>A wrong input prints <c>wrong-input &lt;id&gt; &lt;reason&gt;</c> and exits 2.</item>
/// <item>An already-built game prints <c>progress 1 Already built</c> and exits 0 without needing inputs.</item>
/// <item>Any other failure prints the reason last and exits 1.</item>
/// </list>
/// </summary>
public static class RecompLauncherPrepare
{
    public const string Flag = "--recomplauncher-prepare";
    public const int Success = 0, Failed = 1, WrongInput = 2;

    public static bool IsRequested(IReadOnlyList<string> args) => args.Contains(Flag);

    /// <summary>Parses input arguments. Paths keep their spelling; <see cref="Run"/> resolves them.</summary>
    public static IReadOnlyDictionary<string, string> ParseInputs(IReadOnlyList<string> args)
    {
        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        void AddInput(string pair)
        {
            var split = pair.IndexOf('=');
            if (split <= 0) throw new ArgumentException("--input needs ID=PATH, for example --input game=rom.sfc.");
            inputs[pair[..split]] = pair[(split + 1)..];
        }
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--rom=", StringComparison.Ordinal)) inputs["game"] = arg[6..];
            else if (arg == "--rom" && i + 1 < args.Count) inputs["game"] = args[++i];
            else if (arg.StartsWith("--input=", StringComparison.Ordinal)) AddInput(arg[8..]);
            else if (arg == "--input" && i + 1 < args.Count) AddInput(args[++i]);
        }
        return inputs;
    }

    /// <summary>
    /// Runs the prepare step and returns the process exit code. Writes to <paramref name="output"/>, or to UTF-8
    /// standard output when null. <paramref name="requiredInputs"/> lists the inputs a first build needs.
    /// </summary>
    public static int Run(IRecompLauncherGame game, IReadOnlyList<string> args, IReadOnlyList<string>? requiredInputs = null,
        TextWriter? output = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        StreamWriter? owned = null;
        if (output is null)
        {
            owned = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            output = owned;
        }
        try { return RunCore(game, args, requiredInputs ?? new[] { "game" }, output, cancellationToken); }
        finally { owned?.Dispose(); }
    }

    private static int RunCore(IRecompLauncherGame game, IReadOnlyList<string> args, IReadOnlyList<string> required,
        TextWriter output, CancellationToken cancellationToken)
    {
        try
        {
            if (game.IsPrepared()) { Progress(output, 1, "Already built"); return Success; }
            IReadOnlyDictionary<string, string> raw;
            try { raw = ParseInputs(args); }
            catch (ArgumentException error) { output.WriteLine(OneLine(error.Message)); return Failed; }
            var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var id in required)
                if (!raw.TryGetValue(id, out var value) || string.IsNullOrWhiteSpace(value))
                {
                    WrongInputLine(output, id, "The game data has not been built yet and this file was not given.");
                    return WrongInput;
                }
            Progress(output, 0.02, "Checking your files");
            foreach (var (id, value) in raw)
            {
                string path;
                try
                {
                    path = LauncherPaths.ResolveUserPath(value);
                    if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("That file was not found.", path);
                    game.ValidateInput(id, path);
                }
                catch (Exception error) when (error is InvalidDataException or FileNotFoundException or DirectoryNotFoundException or ArgumentException)
                {
                    WrongInputLine(output, id, error.Message);
                    return WrongInput;
                }
                inputs[id] = path;
            }
            Progress(output, 0.05, "Building the game data");
            var sink = new LineProgress(output);
            game.PrepareAsync(inputs, sink, cancellationToken).GetAwaiter().GetResult();
            sink.Close();
            Progress(output, 1, "Game data ready");
            return Success;
        }
        catch (OperationCanceledException) { output.WriteLine("Setup was cancelled."); return Failed; }
        catch (Exception error)
        {
            output.WriteLine(error.ToString());
            output.WriteLine("Setup could not build the game data: " + OneLine(error.Message));
            return Failed;
        }
    }

    private static void WrongInputLine(TextWriter output, string id, string reason) => output.WriteLine("wrong-input " + id + " " + OneLine(reason));

    internal static void Progress(TextWriter output, double fraction, string text) =>
        output.WriteLine("progress " + Math.Clamp(fraction, 0, 1).ToString("0.###", CultureInfo.InvariantCulture) + " " + OneLine(text).TrimEnd('…', '.', ' '));

    private static string OneLine(string text) =>
        string.Join(' ', text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Maps the game's 0-1 progress into 0.05-0.99, keeps the last fraction for text-only reports, and stops writing once closed.</summary>
    private sealed class LineProgress(TextWriter output) : IProgress<OperationProgress>
    {
        private readonly object gate = new();
        private double fraction = 0.05;
        private bool closed;
        public void Report(OperationProgress value)
        {
            lock (gate)
            {
                if (closed || string.IsNullOrWhiteSpace(value.Detail)) return;
                if (value.Fraction is { } reported && double.IsFinite(reported))
                    fraction = Math.Max(fraction, 0.05 + Math.Clamp(reported, 0, 1) * 0.94);
                Progress(output, fraction, value.Detail);
            }
        }
        public void Close() { lock (gate) closed = true; }
    }
}

/// <summary>
/// What RecompLauncher tells a game it starts (its DEVELOPERS.md, "start"): every game gets <c>RECOMPLAUNCHER=1</c>,
/// <c>RECOMPLAUNCHER_MODE</c> (<c>bigpicture</c> or <c>desktop</c>) and <c>RECOMPLAUNCHER_PAD</c> (<c>xbox</c> or
/// <c>playstation</c>); games with a manifest also get <c>RECOMPLAUNCHER_DATA</c>, <c>{install}/recompdata</c>, which
/// must be the one place they write saves, settings, caches and logs.
/// </summary>
public static class RecompLauncherEnvironment
{
    public const string Flag = "RECOMPLAUNCHER", Data = "RECOMPLAUNCHER_DATA", Mode = "RECOMPLAUNCHER_MODE", Pad = "RECOMPLAUNCHER_PAD", Version = "RECOMPLAUNCHER_VERSION";

    private static string? Read(string name, Func<string, string?>? environment) =>
        (environment ?? Environment.GetEnvironmentVariable)(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    /// <summary>True when RecompLauncher started this process.</summary>
    public static bool IsActive(Func<string, string?>? environment = null) => Read(Flag, environment) == "1";

    /// <summary>The data folder RecompLauncher gave this game, or null when it gave none (or a relative path, which is ignored).</summary>
    public static string? DataDirectory(Func<string, string?>? environment = null) =>
        IsActive(environment) && Read(Data, environment) is { } data && Path.IsPathFullyQualified(data) ? Path.GetFullPath(data) : null;

    /// <summary>True in RecompLauncher's Big Picture (controller, full screen) mode: go straight to the game when it is ready.</summary>
    public static bool BigPicture(Func<string, string?>? environment = null) =>
        IsActive(environment) && string.Equals(Read(Mode, environment), "bigpicture", StringComparison.OrdinalIgnoreCase);

    /// <summary>The controller family RecompLauncher's player uses (<c>xbox</c> or <c>playstation</c>), for button prompts; null when unknown.</summary>
    public static string? PadFamily(Func<string, string?>? environment = null) =>
        IsActive(environment) && Read(Pad, environment)?.ToLowerInvariant() is "xbox" or "playstation" ? Read(Pad, environment)!.ToLowerInvariant() : null;
}

/// <summary>
/// Starts the game with the saved settings and no launcher window, then waits for it and returns its exit code:
/// for <c>--play</c> (desktop shortcuts, "Add to Steam") and RecompLauncher's Big Picture mode, whose guide asks games
/// to skip their own launcher window. When the game is not ready (nothing chosen yet), returns null so the host opens
/// the window instead, which offers whatever is missing on its Play page.
/// </summary>
public static class DirectPlay
{
    public const string Flag = "--play";

    /// <summary>True for <c>--play</c>, or when RecompLauncher's Big Picture mode started the launcher (and no smoke test was asked for).</summary>
    public static bool IsRequested(IReadOnlyList<string> args, Func<string, string?>? environment = null) =>
        !args.Contains("--smoke-test") && !args.Contains("--launcher") && (args.Contains(Flag) || RecompLauncherEnvironment.BigPicture(environment));

    /// <summary>The game's exit code, or null when it cannot start yet (the caller shows the window).</summary>
    public static int? Run(LauncherController controller, TextWriter? log = null)
    {
        ArgumentNullException.ThrowIfNull(controller);
        // A check the player's files still need (IBackgroundCheck) runs first; it is remembered for the next start.
        if (controller.Adapter is IBackgroundCheck check && check.PendingCheck(controller.Profile, controller.Snapshot.Values) is not null)
            try { check.RunCheckAsync(controller.Profile, controller.Snapshot.Values, null, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException) { log?.WriteLine(error.Message); }
        var readiness = controller.GetReadiness();
        if (!readiness.Ready) { log?.WriteLine("Not ready to play: " + readiness.Summary); return null; }
        var plan = controller.BuildLaunchPlan(false);
        BackUpSaves(controller, log);
        using var game = ProcessGameRuntime.Start(plan);
        game.WaitForExitAsync().GetAwaiter().GetResult();
        return game.ExitCode;
    }

    /// <summary>The same automatic backup Play makes in the window. A failed one is logged and does not stop the game.</summary>
    private static void BackUpSaves(LauncherController controller, TextWriter? log)
    {
        if (controller.Adapter is not IGameSaves saves || !saves.BackupBeforePlay) return;
        try { SaveBackups.Create(saves.SaveSources(controller.Profile), saves.BackupDirectory(controller.Profile), automatic: true, saves.KeepBackups); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { log?.WriteLine("The save backup failed: " + error.Message); }
    }
}
