using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Companion.Launcher.Updates;

/// <summary>The player's update choices, stored as <c>updates.json</c> under <see cref="IUpdatableGame.UpdateDataDirectory"/>.</summary>
public sealed record UpdatePreferences(bool CheckOnStart, string? SkippedVersion)
{
    public const string FileName = "updates.json";

    public static UpdatePreferences Load(string directory, bool checkOnStartByDefault = true)
    {
        try
        {
            var path = Path.Combine(directory, FileName);
            if (!File.Exists(path)) return new(checkOnStartByDefault, null);
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var check = root.TryGetProperty("checkOnStart", out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : checkOnStartByDefault;
            var skipped = root.TryGetProperty("skippedVersion", out var skip) && skip.ValueKind == JsonValueKind.String && SemanticVersion.TryParse(skip.GetString(), out var version) ? version.ToString() : null;
            return new(check, skipped);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return new(checkOnStartByDefault, null); }
    }

    /// <summary>Atomic write (temporary file + replace) so a crash cannot leave a half-written file.</summary>
    public void Save(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileName);
        var temporary = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new { checkOnStart = CheckOnStart, skippedVersion = SkippedVersion }, new JsonSerializerOptions { WriteIndented = true }) + "\n", new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
    }
}

/// <summary>What came of the launcher's last own check: the release list's answer, or why there was none.</summary>
public sealed record AutomaticCheck(DateTimeOffset At, UpdateCheck? Check, string? Error);

/// <summary>
/// What a shell needs: check (manually or quietly at start), skip, opt out, download + verify + install, and the
/// new version's first-start report. Never installs without an explicit call from the player's action.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private readonly UpdateClient client;

    /// <summary>Uses the running platform (<see cref="UpdatePlatform.Current"/>).</summary>
    public UpdateService(IUpdatableGame game, HttpMessageHandler? handler = null) : this(game, handler, UpdatePlatform.Current) { }

    /// <param name="game">The opted-in game adapter.</param>
    /// <param name="handler">Optional HTTP transport (tests pass a fake).</param>
    /// <param name="platform">Platform ID to update, or null on an unknown platform.</param>
    public UpdateService(IUpdatableGame game, HttpMessageHandler? handler, string? platform)
    {
        Game = game ?? throw new ArgumentNullException(nameof(game));
        Source = game.UpdateSource ?? throw new ArgumentException("The game did not declare an update source.", nameof(game));
        UpdateInstaller.LinkedFolders(game);   // a bad name shows when the launcher is first started, not at a player's update
        Platform = platform;
        CurrentVersion = SemanticVersion.TryParse(game.CurrentVersion, out var version)
            || SemanticVersion.TryParse((game as Companion.Launcher.Core.IGameVersion)?.DisplayVersion, out version) ? version : null;
        client = new UpdateClient(Source, handler);
        Preferences = UpdatePreferences.Load(game.UpdateDataDirectory, Source.CheckOnStartByDefault);
    }

    public IUpdatableGame Game { get; }
    public UpdateSource Source { get; }
    public string? Platform { get; }
    public SemanticVersion? CurrentVersion { get; }
    public UpdatePreferences Preferences { get; private set; }
    /// <summary>Install options for integrations and tests (shortcut folders, failure injection).</summary>
    public UpdateInstallOptions InstallOptions { get; init; } = new();

    /// <summary>Environment lookup used for RecompLauncher detection (tests replace it).</summary>
    public Func<string, string?> EnvironmentVariable { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>
    /// True when RecompLauncher installed this copy and keeps it up to date. The start-up check then makes no
    /// request, and the shells show <see cref="RecompLauncherNote"/> instead of check and install controls.
    /// </summary>
    public bool ManagedByRecompLauncher => UpdateEnvironment.IsManagedByRecompLauncher(Game.InstallDirectory, EnvironmentVariable);

    public const string RecompLauncherNote =
        /*tr*/ "RecompLauncher keeps this copy up to date. New releases arrive through RecompLauncher, which keeps your saves and settings.";

    /// <summary>Whether this platform has a declared release asset. The start-up check runs only then; the Updates page and
    /// its Check button are always shown (0.9.0), answering "No releases published yet" before the first release.</summary>
    public bool PlatformPublished => Platform is not null && Source.AssetPatterns.ContainsKey(Platform);

    /// <summary>
    /// True on Android (0.28.0): the check and the notice work as elsewhere, but the player's browser downloads the .apk
    /// (<see cref="DownloadAddress"/>) and Android installs it over this app, so the app needs no permission to install.
    /// </summary>
    public bool OpensInBrowser => UpdatePlatform.IsAndroid(Platform);

    /// <summary>The package's address, for the browser. Refused unless it is on GitHub over HTTPS.</summary>
    public Uri DownloadAddress(UpdateRelease release) { client.RequireAllowed(release.Package.Url); return release.Package.Url; }

    /// <summary>The release's own page, or the list of releases.</summary>
    public Uri ReleasePage(UpdateRelease? release)
    {
        if (release?.Page is not { } page) return Source.ReleasesPage;
        client.RequireAllowed(page);
        return page;
    }

    /// <summary>Null when this install can update itself; otherwise the reason to show.</summary>
    public string? CannotInstallReason => ManagedByRecompLauncher
        ? "RecompLauncher manages this install. Update the game from RecompLauncher instead."
        : UpdateInstaller.CannotSelfUpdateReason(Game, Platform);

    public async Task<UpdateCheck> CheckAsync(CancellationToken cancel = default)
    {
        // Asked by the player even where this platform has no builds yet: the answer is then "nothing for this computer".
        if (Platform is null) return new(CurrentVersion, null);
        var (latest, published) = await client.FetchAsync(Platform, cancel).ConfigureAwait(false);
        failures = 0;
        nextQuietCheck = Now() + BetweenChecks;
        return new(CurrentVersion, latest) { PublishedReleases = published };
    }

    // ---------- the launcher's own check (0.31.0: tried again after a failure, and again while the launcher stays open) ----------

    private static readonly TimeSpan[] AfterFailure = { TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromHours(1) };
    private static readonly TimeSpan BetweenChecks = TimeSpan.FromHours(3);
    private int failures;
    private DateTimeOffset nextQuietCheck = DateTimeOffset.MinValue;

    /// <summary>The clock (tests replace it). Wall time, so a computer that slept checks soon after it wakes.</summary>
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

    /// <summary>The last check the launcher made by itself, or null before the first one ends.</summary>
    public AutomaticCheck? LastAutomaticCheck { get; private set; }

    /// <summary>Whether this copy checks by itself: the player's choice, a declared package, and a version to compare with.</summary>
    // An Android app that does not know its own version would announce the one it already is at every start.
    private bool ChecksItself => Preferences.CheckOnStart && PlatformPublished && !ManagedByRecompLauncher && !(OpensInBrowser && CurrentVersion is null);

    /// <summary>True when a shell should call <see cref="QuietCheckAsync"/>: at start, 20 seconds, 2 minutes, 10 minutes and
    /// then every hour after failures, and every 3 hours otherwise. Shells ask often, and not while a game runs.</summary>
    public bool QuietCheckDue => Now() >= nextQuietCheck && ChecksItself;

    /// <summary>One line for the Updates page about the launcher's own check, or null when there is nothing to say.</summary>
    public string? AutomaticCheckLine()
    {
        if (!Preferences.CheckOnStart || !PlatformPublished || ManagedByRecompLauncher) return null;
        if (!ChecksItself) return Tr("This app does not know its own version, so it does not check by itself.");
        if (LastAutomaticCheck is not { } last) return Tr("The launcher has not checked by itself yet.");
        var time = last.At.ToString(last.At.Date == Now().Date ? "t" : "g", System.Globalization.CultureInfo.CurrentCulture);
        return last.Error is { } error ? TrF($"The launcher's own check at {time} did not work: {error}")
            : last.Check is { IsNewer: true, Latest: { } latest } ? TrF($"The launcher checked by itself at {time} and found version {latest.Version}.")
            : TrF($"The launcher checked by itself at {time} and found nothing newer.");
    }

    /// <summary>
    /// The start-up check: returns a newer, not-skipped release, or null. Does nothing (no request at all) when the
    /// player opted out. An error does not reach the caller: it is kept in <see cref="LastAutomaticCheck"/>, and
    /// <see cref="QuietCheckDue"/> says when to try again.
    /// </summary>
    public async Task<UpdateCheck?> QuietCheckAsync(CancellationToken cancel = default)
    {
        if (!ChecksItself) return null;
        try
        {
            var check = await CheckAsync(cancel).ConfigureAwait(false);
            LastAutomaticCheck = new(Now(), check, null);
            return check.IsNewer && !IsSkipped(check.Latest!) ? check : null;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return null; }
        catch (Exception error)   // nobody waits for this check, so an error of any kind is kept for the Updates page
        {
            LastAutomaticCheck = new(Now(), null, error.Message);
            nextQuietCheck = Now() + AfterFailure[Math.Min(failures++, AfterFailure.Length - 1)];
            return null;
        }
    }

    public bool IsSkipped(UpdateRelease release) =>
        Preferences.SkippedVersion is { } skipped && SemanticVersion.TryParse(skipped, out var version) && release.Version <= version;

    /// <summary>Hide this version (and older) from the start-up notice. A later release is offered again.</summary>
    public void SkipVersion(SemanticVersion version) => Save(Preferences with { SkippedVersion = version.ToString() });

    public void SetCheckOnStart(bool enabled) => Save(Preferences with { CheckOnStart = enabled });

    private void Save(UpdatePreferences next)
    {
        next.Save(Game.UpdateDataDirectory);
        Preferences = next;
    }

    /// <summary>Downloads, verifies and installs beside the current version. Call only from the player's explicit action.</summary>
    public Task<UpdateInstallResult> DownloadAndInstallAsync(UpdateRelease release, IProgress<UpdateProgress>? progress = null, CancellationToken cancel = default)
    {
        if (CannotInstallReason is { } reason) throw new UpdateException(reason);
        if (CurrentVersion is not null && !(release.Version > CurrentVersion)) throw new UpdateException(Tr("That version is not newer than this one."));
        return UpdateInstaller.DownloadAndInstallAsync(Game, release, client, progress, InstallOptions, cancel);
    }

    /// <summary>The first-start report of a freshly installed version, or null.</summary>
    public UpdateFinish? FinishPending() => OpensInBrowser ? null : UpdateInstaller.FinishPending(Game.InstallDirectory);

    /// <summary>Starts the newly installed launcher. The caller then closes the current one.</summary>
    public static Process? StartInstalledLauncher(UpdateInstallResult result) =>
        Process.Start(new ProcessStartInfo(result.Launcher) { WorkingDirectory = result.NewDirectory, UseShellExecute = false });

    public void Dispose() => client.Dispose();
}
