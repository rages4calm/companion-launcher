using System.Text.Json;

namespace Companion.Launcher.Core;

/// <summary>
/// Optional (0.21.0): a check that takes too long for the window, such as hashing a whole disc. The launcher runs it in
/// the background as soon as it is pending, shows its progress on the Play page, and asks <see cref="IGameAdapter.CheckReady"/>
/// again when it ends. Until then CheckReady should say that the check is still running, and must not do it itself.
/// </summary>
public interface IBackgroundCheck
{
    /// <summary>A name for the check these settings need (such as the file's path, size and time), or null when nothing is left to check.
    /// Asked often: it must be quick.</summary>
    string? PendingCheck(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values);

    /// <summary>Does the check and remembers its result, so that <see cref="PendingCheck"/> returns null after it. Runs outside the window's thread.</summary>
    Task RunCheckAsync(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values, IProgress<OperationProgress>? progress, CancellationToken cancellationToken);
}

/// <summary>
/// Runs an adapter's <see cref="IBackgroundCheck"/> for a shell: one at a time, started over when the settings change, and
/// not repeated when a check ends without settling anything. Call it from the window's thread; it reports there too.
/// </summary>
public sealed class BackgroundCheckRunner : IDisposable
{
    private readonly IBackgroundCheck game;
    private readonly Action<Action> post;
    private string? current, given;
    private CancellationTokenSource? operation;

    /// <param name="game">The adapter.</param>
    /// <param name="post">Runs an action on the window's thread, later.</param>
    public BackgroundCheckRunner(IBackgroundCheck game, Action<Action> post) { this.game = game; this.post = post; }

    /// <summary>The running check's progress; null when nothing runs.</summary>
    public OperationProgress? Progress { get; private set; }
    /// <summary>Why the last check failed, or null.</summary>
    public string? Error { get; private set; }
    /// <summary>The progress changed. On the window's thread.</summary>
    public event Action? Progressed;
    /// <summary>A check ended, well or not. On the window's thread.</summary>
    public event Action? Finished;

    /// <summary>"Checking your disc… 40%", or null when nothing runs.</summary>
    public string? Words => Progress is not { } progress ? null : progress.Fraction is { } fraction ? $"{UiText.GameText(progress.Detail)} {Math.Clamp((int)(fraction * 100), 0, 100)}%" : UiText.GameText(progress.Detail);

    /// <summary>Starts, restarts or stops the check so that it fits these settings.</summary>
    public void Update(ProfileDescriptor profile, IReadOnlyDictionary<string, JsonElement> values)
    {
        var wanted = game.PendingCheck(profile, values);
        if (wanted is null) { Stop(); given = null; return; }
        if (wanted == current || wanted == given) return;
        Stop();
        current = wanted;
        Error = null;
        var cancel = operation = new CancellationTokenSource();
        var copy = values.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
        Progress = new("Checking…");
        var shown = -1;
        var reports = new ProgressGate<OperationProgress>(value =>
        {
            var percent = value.Fraction is { } fraction ? (int)(fraction * 100) : -1;
            if (percent == shown && percent >= 0) return;   // one message for each percent is enough
            shown = percent;
            post(() => { if (operation != cancel) return; Progress = value; Progressed?.Invoke(); });
        });
        _ = Task.Run(async () =>
        {
            string? failure = null;
            try { await game.RunCheckAsync(profile, copy, reports, cancel.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (Exception error) { failure = error.Message; }
            finally { reports.Close(); }
            post(() =>
            {
                if (operation != cancel) return;
                (Error, Progress, given, current, operation) = (failure, null, wanted, null, null);
                cancel.Dispose();
                Finished?.Invoke();
            });
        });
    }

    private void Stop()
    {
        operation?.Cancel();
        (operation, Progress, current) = (null, null, null);
    }

    public void Dispose() => Stop();
}
