namespace Companion.Launcher.Core;

/// <summary>Host-provided game lifetime. Android hosts use activities, desktop hosts use processes.</summary>
public interface IGameLaunchService
{
    Task RunAsync(LaunchPlan plan, CancellationToken cancellationToken = default);
}

public sealed class DesktopLaunchService : IGameLaunchService
{
    public async Task RunAsync(LaunchPlan plan, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var game = ProcessGameRuntime.Start(plan);
        // Cancelling observation/closing a launcher must not terminate gameplay.
        await game.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (game.ExitCode != 0) throw new IOException(TrF($"The game exited with code {game.ExitCode}."));
    }
}

public static class CompanionDataPaths
{
    /// <summary>
    /// Where a game keeps its settings, saves and tokens on a desktop. Under RecompLauncher it is the folder RecompLauncher
    /// gave the game (<c>RECOMPLAUNCHER_DATA</c>, inside the install), which its rules require; otherwise
    /// <see cref="UserRoot"/>.
    /// </summary>
    public static string DesktopRoot() => RecompLauncherEnvironment.DataDirectory() ?? UserRoot();

    /// <summary>
    /// Under RecompLauncher, copies a game's folder from <see cref="UserRoot"/> into RecompLauncher's data folder the
    /// first time, so a player who set the game up before installing it through RecompLauncher keeps their settings and
    /// saves. Copies, never moves: the old folder stays as it was. Does nothing outside RecompLauncher or once copied.
    /// </summary>
    public static void AdoptUserData(string gameId, string dataRoot, string? userRoot = null, Func<string, string?>? environment = null)
    {
        if (RecompLauncherEnvironment.DataDirectory(environment) is not { } managed ||
            !string.Equals(Path.GetFullPath(dataRoot).TrimEnd(Path.DirectorySeparatorChar), managed.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return;
        var target = Path.Combine(managed, gameId);
        var source = Path.Combine(userRoot ?? UserRoot(), gameId);
        if (Directory.Exists(target) || !Directory.Exists(source)) return;
        var staging = target + ".adopting";
        try
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(staging, Path.GetRelativePath(source, directory)));
            Directory.CreateDirectory(staging);
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(staging, Path.GetRelativePath(source, file)));
            Directory.Move(staging, target);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (Exception) { }
        }
    }

    /// <summary>The per-user folder used outside RecompLauncher.</summary>
    public static string UserRoot()
    {
        if (OperatingSystem.IsMacOS()) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "CompanionGames");
        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (!string.IsNullOrEmpty(xdg) && Path.IsPathFullyQualified(xdg)) return Path.Combine(xdg, "CompanionGames");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "CompanionGames");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CompanionGames");
    }
}
