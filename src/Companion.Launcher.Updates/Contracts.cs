using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Companion.Launcher.Updates;

/// <summary>
/// Opt-in for self-update. Implement this on the same class as the game's <c>IGameAdapter</c>;
/// the shared shells then show an Updates page. Games that do not implement it see no change.
/// </summary>
public interface IUpdatableGame
{
    /// <summary>Where releases are published and which asset belongs to each platform.</summary>
    UpdateSource UpdateSource { get; }

    /// <summary>
    /// A folder under the launcher's user data root (never inside the install) for the update
    /// preferences file. Typically <c>Path.Combine(DataRoot, Definition.Id)</c>.
    /// </summary>
    string UpdateDataDirectory { get; }

    /// <summary>The running launcher's version. Defaults to the installed app's version on Android
    /// (<see cref="UpdateEnvironment.InstalledVersion"/>), else the entry assembly's informational version.</summary>
    string? CurrentVersion => UpdateEnvironment.EntryAssemblyVersion();

    /// <summary>The folder of the running install. Defaults to the application's base directory.</summary>
    string InstallDirectory => UpdateEnvironment.ApplicationDirectory;

    /// <summary>
    /// Called after the new version has been unpacked beside the current one and before anything
    /// switches to it. Copy install-local player files the game keeps (if any) with
    /// <see cref="UpdateMigrationContext.CarryFile"/>. Settings and saves in the user data root are
    /// shared by both versions and need nothing. Throwing rolls the whole update back.
    /// </summary>
    void MigrateInstall(UpdateMigrationContext context) { }

    /// <summary>
    /// Before <see cref="MigrateInstall"/>, carry every file and folder of the old install its package did not ship
    /// (<see cref="UpdateMigrationContext.CarryPlayerFiles"/>). On by default since 0.13.0; a game that keeps large
    /// throwaway files in its install folder can turn it off and carry by name instead.
    /// </summary>
    bool CarryPlayerFiles => true;

    /// <summary>
    /// Folders in the install whose carried files may be hard-linked instead of copied (0.26.0), for example
    /// <c>["hd-pictures"]</c>: tens of thousands of files then follow an update in seconds and take no extra space. Where
    /// the disk cannot link, they are copied. Both versions then share each file, so name only folders whose files the
    /// game never changes in place: it may delete them, or write a new file and move it over the old one.
    /// </summary>
    IReadOnlyList<string> LinkedFolders => Array.Empty<string>();
}

/// <summary>A GitHub repository whose releases carry one zip per platform.</summary>
public sealed class UpdateSource
{
    private static readonly Regex OwnerPattern = new("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$", RegexOptions.CultureInvariant);
    private static readonly Regex RepositoryPattern = new(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant);
    public const string VersionPlaceholder = "{version}";

    /// <param name="owner">GitHub owner, e.g. <c>rages4calm</c>.</param>
    /// <param name="repository">GitHub repository name.</param>
    /// <param name="assetPatterns">
    /// Platform ID (see <see cref="UpdatePlatform"/>, e.g. <c>windows-x64</c>) to zip asset name containing
    /// <c>{version}</c>, e.g. <c>my-game-{version}-windows-x64.zip</c>. Android names an .apk (0.28.0), e.g.
    /// <c>["android-arm64"] = "my-game-{version}-android-arm64.apk"</c>.
    /// </param>
    /// <param name="launcherPath">The launcher executable's path inside an unpacked release, e.g. <c>MyGame.Companion.exe</c>.</param>
    public UpdateSource(string owner, string repository, IReadOnlyDictionary<string, string> assetPatterns, string launcherPath)
    {
        if (!OwnerPattern.IsMatch(owner ?? "")) throw new ArgumentException("Owner must be a GitHub user or organisation name.", nameof(owner));
        if (!RepositoryPattern.IsMatch(repository ?? "") || repository is "." or "..") throw new ArgumentException("Repository must be a GitHub repository name.", nameof(repository));
        if (assetPatterns is null || assetPatterns.Count == 0) throw new ArgumentException("Declare at least one platform asset pattern.", nameof(assetPatterns));
        foreach (var (platform, pattern) in assetPatterns)
        {
            if (!UpdatePlatform.IsValid(platform)) throw new ArgumentException("Unknown platform ID: " + platform, nameof(assetPatterns));
            var extension = UpdatePlatform.IsAndroid(platform) ? ".apk" : ".zip";
            if (pattern is null || !pattern.Contains(VersionPlaceholder, StringComparison.Ordinal) || !pattern.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                || pattern.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0 || pattern.Length > 200)
                throw new ArgumentException($"Asset pattern for {platform} must be a {extension} file name containing {VersionPlaceholder}.", nameof(assetPatterns));
        }
        Owner = owner!;
        Repository = repository!;
        AssetPatterns = new Dictionary<string, string>(assetPatterns, StringComparer.Ordinal);
        LauncherPath = UpdatePaths.NormaliseRelative(launcherPath, nameof(launcherPath));
    }

    public string Owner { get; }
    public string Repository { get; }
    public IReadOnlyDictionary<string, string> AssetPatterns { get; }
    public string LauncherPath { get; }

    /// <summary>Also offer GitHub pre-releases and versions with a pre-release suffix. Off by default.</summary>
    public bool IncludePrereleases { get; init; }

    /// <summary>
    /// Test hook: a releases document (GitHub API shape) at another HTTPS URL, a loopback HTTP URL or a
    /// <c>file:</c> URL. While set, assets may also come from those locations. Never set this in a release build.
    /// </summary>
    public Uri? FeedOverride { get; init; }

    /// <summary>Largest accepted download and unpacked size. Default 2 GiB.</summary>
    public long MaxDownloadBytes { get; init; } = 2L << 30;

    /// <summary>Initial value of "check when the launcher starts" before the player chooses. Default on.</summary>
    public bool CheckOnStartByDefault { get; init; } = true;

    public Uri FeedUri => FeedOverride ?? new Uri($"https://api.github.com/repos/{Owner}/{Repository}/releases?per_page=50");

    /// <summary>The repository's release page, for the player's browser.</summary>
    public Uri ReleasesPage => new($"https://github.com/{Owner}/{Repository}/releases");

    /// <summary>The asset name for a platform and version, or null when the platform is not published.</summary>
    public string? AssetNameFor(string platform, SemanticVersion version) =>
        AssetPatterns.TryGetValue(platform, out var pattern) ? pattern.Replace(VersionPlaceholder, version.ToString(), StringComparison.Ordinal) : null;
}

/// <summary>Platform IDs used as keys in <see cref="UpdateSource.AssetPatterns"/>.</summary>
public static class UpdatePlatform
{
    public static readonly IReadOnlyList<string> Known = new[]
    {
        "windows-x64", "windows-arm64", "windows-x86", "linux-x64", "linux-arm64", "macos-x64", "macos-arm64",
        "android-arm64", "android-x64"
    };

    /// <summary>Android (0.28.0): the updater checks and announces, and the player's browser downloads the .apk.</summary>
    public static bool IsAndroid(string? platform) => platform?.StartsWith("android-", StringComparison.Ordinal) == true;

    public static bool IsValid(string? platform) => platform is not null && Known.Contains(platform, StringComparer.Ordinal);

    /// <summary>The running platform, or null on an unknown one.</summary>
    public static string? Current
    {
        get
        {
            var os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos"
                : OperatingSystem.IsAndroid() ? "android" : OperatingSystem.IsLinux() ? "linux" : null;
            // On Android the app's own kind counts: it is what the next .apk has to match.
            var arch = (os == "android" ? RuntimeInformation.ProcessArchitecture : RuntimeInformation.OSArchitecture) switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                Architecture.X86 => "x86",
                _ => null
            };
            return os is null || arch is null || !IsValid(os + "-" + arch) ? null : os + "-" + arch;
        }
    }
}

public static class UpdateEnvironment
{
    public static string ApplicationDirectory => Path.GetFullPath(AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// The version of the installed app, where the system knows it. <c>AndroidActivityLaunchService</c> sets it from the
    /// package's version name, because .NET has no entry assembly on Android. Null on desktop.
    /// </summary>
    public static string? InstalledVersion { get; set; }

    public static string? EntryAssemblyVersion() =>
        InstalledVersion ?? Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3);

    /// <summary>
    /// True when RecompLauncher installed and owns this folder (<c>RECOMPLAUNCHER=1</c> in the environment or a
    /// <c>recompdata</c> folder in the install). Such installs must be updated by RecompLauncher, never by the game.
    /// </summary>
    public static bool IsManagedByRecompLauncher(string installDirectory, Func<string, string?>? environment = null)
    {
        var flag = (environment ?? Environment.GetEnvironmentVariable)("RECOMPLAUNCHER");
        if (flag is "1" || string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase)) return true;
        try { return Directory.Exists(Path.Combine(Path.GetFullPath(installDirectory), "recompdata")); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}

/// <summary>An asset of a release. <see cref="Sha256"/> comes from GitHub's <c>digest</c> field when present.</summary>
public sealed record UpdateAsset(string Name, Uri Url, long Size, string? Sha256);

public sealed record UpdateRelease(
    SemanticVersion Version, string Tag, string Title, string Notes, UpdateAsset Package, UpdateAsset? ChecksumFile, Uri? Page, bool IsPrerelease)
{
    /// <summary>The side-by-side folder name for an install named <c>v&lt;old version&gt;</c>, e.g. <c>v1.4.0</c>.
    /// Installs use <see cref="UpdateInstaller.FolderNameFor"/>, which follows the current folder's own name.</summary>
    public string FolderName => "v" + Version;
}

public sealed record UpdateCheck(SemanticVersion? Current, UpdateRelease? Latest)
{
    /// <summary>How many releases the repository has published (any platform), or null when the check made no request.
    /// Zero means "no releases published yet": the shells say so instead of reporting an error.</summary>
    public int? PublishedReleases { get; init; }
    public bool IsNewer => Latest is not null && (Current is null || Latest.Version > Current);
}

public sealed record UpdateProgress(string Phase, long Done, long Total)
{
    public double? Fraction => Total > 0 ? Math.Clamp((double)Done / Total, 0, 1) : null;
}

public sealed record UpdateInstallResult(
    SemanticVersion Version, string PreviousDirectory, string NewDirectory, string Launcher,
    IReadOnlyList<string> Carried, IReadOnlyList<string> Shortcuts, IReadOnlyList<string> Warnings);

/// <summary>Reported by the new version's first start.</summary>
public sealed record UpdateFinish(string Version, string PreviousVersion, string PreviousDirectory, bool PreviousStillPresent);

/// <summary>A clear, player-facing failure; shells show the message as is.</summary>
public sealed class UpdateException : Exception
{
    public UpdateException(string message, Exception? inner = null) : base(message, inner) { }
    /// <summary>The server's HTTP status when it answered with an error, else null.</summary>
    public System.Net.HttpStatusCode? StatusCode { get; init; }
}

internal static class UpdatePaths
{
    public static string NormaliseRelative(string? path, string parameter)
    {
        var value = (path ?? "").Replace('\\', '/');
        var parts = value.Split('/');
        if (value.Length == 0 || value.Length > 400 || value.StartsWith('/') || value.Contains(':') || value.Contains('\0')
            || parts.Any(part => part.Length == 0 || part is "." or ".."))
            throw new ArgumentException("Use a relative path inside the install, without '..'.", parameter);
        return value;
    }

    public static string Combine(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative));
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new UpdateException(TrF($"Refused a path outside the install: {relative}"));
        return full;
    }

    public static bool IsInside(string path, string root)
    {
        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(full, prefix, comparison) || full.StartsWith(prefix + Path.DirectorySeparatorChar, comparison);
    }
}
