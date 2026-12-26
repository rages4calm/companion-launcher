using System.Runtime.InteropServices;

namespace Companion.Launcher.Core;

/// <summary>
/// Path handling that does not depend on the current directory. A launcher started from a shortcut, a file
/// manager, another launcher or a terminal in some other folder has an arbitrary current directory, so every
/// relative path the player types or a setting stores is resolved against an explicit base instead.
/// </summary>
public static class LauncherPaths
{
    /// <summary>
    /// Normalises a path the player typed or pasted: trims whitespace and surrounding quotes (Explorer's
    /// "Copy as path" adds them), expands environment variables and a leading <c>~</c>, and resolves a relative
    /// path against <paramref name="baseDirectory"/> (default: the launcher's own folder), never the current directory.
    /// </summary>
    public static string ResolveUserPath(string input, string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var path = input.Trim();
        while (path.Length >= 2 && (path[0] == '"' && path[^1] == '"' || path[0] == '\'' && path[^1] == '\''))
            path = path[1..^1].Trim();
        if (path.Length == 0) throw new ArgumentException("The path is empty.", nameof(input));
        if (path.IndexOf('\0') >= 0) throw new ArgumentException("The path contains a null character.", nameof(input));
        path = Environment.ExpandEnvironmentVariables(path);
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            path = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[1..].TrimStart('/', '\\'));
        if (Path.IsPathFullyQualified(path)) return Path.GetFullPath(path);
        var root = baseDirectory is null ? AppContext.BaseDirectory : ResolveUserPath(baseDirectory, AppContext.BaseDirectory);
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("The base directory must be fully qualified.", nameof(baseDirectory));
        // Path.GetFullPath(path, base) also handles drive-relative ("C:foo") and rooted ("\foo") Windows forms.
        return Path.GetFullPath(path, root);
    }

    /// <summary>
    /// Finds an executable the way a shell would, but only in fully-qualified directories: relative or empty
    /// PATH entries (which mean "the current directory") are skipped, quoted entries are unquoted, PATHEXT is
    /// honoured on Windows and the execute bit is required elsewhere. A <paramref name="name"/> that is already a
    /// path is resolved with <see cref="ResolveUserPath"/>. Returns null when nothing matches.
    /// </summary>
    public static string? FindExecutable(string name, IEnumerable<string>? extraDirectories = null, string? pathVariable = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim().Trim('"');
        var windows = OperatingSystem.IsWindows();
        var extensions = windows
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : Array.Empty<string>();
        if (name.IndexOfAny(new[] { '/', '\\' }) >= 0 || Path.IsPathRooted(name))
            return Candidates(ResolveUserPath(name), extensions).FirstOrDefault(IsExecutable);
        var directories = (extraDirectories ?? Array.Empty<string>())
            .Concat((pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (var raw in directories)
        {
            var directory = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
            if (directory.Length == 0 || !Path.IsPathFullyQualified(directory)) continue;
            foreach (var candidate in Candidates(Path.Join(directory, name), extensions))
                if (IsExecutable(candidate)) return Path.GetFullPath(candidate);
        }
        return null;
    }

    /// <summary>Like <see cref="FindExecutable"/>, but throws a message the player can act on.</summary>
    public static string RequireExecutable(string name, string installHint, IEnumerable<string>? extraDirectories = null)
    {
        return FindExecutable(name, extraDirectories)
            ?? throw new FileNotFoundException(TrF($"{name} was not found. {installHint}").TrimEnd(), name);
    }

    private static IEnumerable<string> Candidates(string path, string[] extensions)
    {
        if (extensions.Length == 0 || Path.HasExtension(path) && extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
        {
            yield return path;
            yield break;
        }
        foreach (var extension in extensions) yield return path + extension.ToLowerInvariant();
        yield return path;
    }

    private static bool IsExecutable(string path)
    {
        if (!File.Exists(path)) return false;
        if (OperatingSystem.IsWindows()) return true;
        var mode = File.GetUnixFileMode(path);
        return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
    }
}

/// <summary>Launch plans for helper scripts that behave the same no matter how or where the launcher was started.</summary>
public static class ScriptLaunch
{
    /// <summary>
    /// Runs a script with Windows PowerShell 5.1 by absolute path, without the user's profile, and with
    /// PSModulePath reset so modules from PowerShell 7 (which sets it for its children) cannot shadow 5.1's own.
    /// </summary>
    public static LaunchPlan PowerShell(string script, IReadOnlyList<string>? arguments = null, string? workingDirectory = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows PowerShell scripts run only on Windows.");
        var full = LauncherPaths.ResolveUserPath(script);
        if (!File.Exists(full)) throw new FileNotFoundException(Tr("The setup script was not found."), full);
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var home = Path.Join(system, "WindowsPowerShell", "v1.0");
        var executable = Path.Join(home, "powershell.exe");
        var args = new List<string> { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", full };
        if (arguments is not null) args.AddRange(arguments);
        return new(executable, workingDirectory ?? Path.GetDirectoryName(full)!, args,
            new Dictionary<string, string> { ["PSModulePath"] = Path.Join(home, "Modules") });
    }

    /// <summary>
    /// Runs a Python script in UTF-8 mode (so non-ASCII paths and output survive a non-UTF-8 console code page),
    /// with an interpreter found on an absolute PATH entry. Throws a message the player can act on when none is installed.
    /// </summary>
    public static LaunchPlan Python(string script, IReadOnlyList<string>? arguments = null, string? workingDirectory = null, string? interpreter = null)
    {
        var full = LauncherPaths.ResolveUserPath(script);
        if (!File.Exists(full)) throw new FileNotFoundException(Tr("The helper script was not found."), full);
        var python = interpreter is not null ? LauncherPaths.ResolveUserPath(interpreter)
            : LauncherPaths.FindExecutable(OperatingSystem.IsWindows() ? "python" : "python3")
              ?? LauncherPaths.FindExecutable(OperatingSystem.IsWindows() ? "py" : "python")
              ?? throw new FileNotFoundException(Tr("Python 3 was not found. Install it from python.org (tick \"Add python.exe to PATH\"), then try again."));
        var args = new List<string> { "-X", "utf8", full };
        if (arguments is not null) args.AddRange(arguments);
        return new(python, workingDirectory ?? Path.GetDirectoryName(full)!, args,
            new Dictionary<string, string> { ["PYTHONUTF8"] = "1", ["PYTHONIOENCODING"] = "utf-8" });
    }
}

/// <summary>
/// Wraps a progress sink so that reports arriving after <see cref="Close"/> are dropped. <see cref="Progress{T}"/>
/// posts asynchronously, so without this a status line queued just before an operation failed can land after
/// the error message and replace it.
/// </summary>
public sealed class ProgressGate<T> : IProgress<T>, IDisposable
{
    private readonly Action<T> handler;
    private volatile bool closed;
    public ProgressGate(Action<T> handler) => this.handler = handler ?? throw new ArgumentNullException(nameof(handler));
    public bool IsClosed => closed;
    public void Report(T value) { if (!closed) handler(value); }
    /// <summary>Ignores every later report, including ones already queued on the UI thread that check the gate.</summary>
    public void Close() => closed = true;
    public void Dispose() => Close();
}
