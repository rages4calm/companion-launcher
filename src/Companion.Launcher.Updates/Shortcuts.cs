using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Companion.Launcher.Updates;

/// <summary>Points the player's own Windows .lnk files (target, start-in folder, icon) from the old install to the new one.</summary>
internal static class Shortcuts
{
    public static IReadOnlyList<string> DefaultDirectories()
    {
        if (!OperatingSystem.IsWindows()) return Array.Empty<string>();
        // The player's desktop and Start menu, the shared ones (written only where Windows allows), and taskbar pins.
        var pins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned");
        return new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), pins,
        }.Where(directory => directory.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static IReadOnlyList<string> Retarget(string oldDir, string newDir, IEnumerable<string> directories)
    {
        var changed = new List<string>();
        if (!OperatingSystem.IsWindows()) return changed;
        foreach (var directory in directories.Where(Directory.Exists))
        {
            IEnumerable<string> links;
            try
            {
                links = Directory.EnumerateFiles(directory, "*.lnk", new EnumerationOptions
                { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint });
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (var link in links)
            {
                try { if (ShellLinks.Retarget(link, oldDir, newDir)) changed.Add(link); }
                catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or InvalidCastException) { }
            }
        }
        return changed;
    }

    /// <summary>The path moved into the new install, or null when it does not point inside the old one.</summary>
    public static string? Move(string? path, string oldDir, string newDir)
    {
        if (string.IsNullOrEmpty(path)) return null;
        var expanded = Environment.ExpandEnvironmentVariables(path);
        if (!Path.IsPathFullyQualified(expanded)) return null;
        var full = Path.GetFullPath(expanded).TrimEnd('\\');
        if (string.Equals(full, oldDir, StringComparison.OrdinalIgnoreCase)) return newDir;
        var prefix = oldDir.TrimEnd('\\') + '\\';
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? Path.Combine(newDir, full[prefix.Length..]) : null;
    }
}

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class ShellLinks
{
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr data, int flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int cmd);
        void SetShowCmd(int cmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr hwnd, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    private const int RawPath = 4, ReadMode = 0;

    public static void Create(string link, string target, string workingDirectory, string icon)
    {
        var shell = (IShellLinkW)new ShellLink();
        try
        {
            shell.SetPath(target); shell.SetWorkingDirectory(workingDirectory); shell.SetIconLocation(icon, 0);
            ((IPersistFile)shell).Save(link, true);
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    public static (string Target, string WorkingDirectory, string Icon) Read(string link)
    {
        var shell = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)shell).Load(link, ReadMode);
            var path = new StringBuilder(1024); var work = new StringBuilder(1024); var icon = new StringBuilder(1024);
            shell.GetPath(path, path.Capacity, IntPtr.Zero, RawPath); shell.GetWorkingDirectory(work, work.Capacity); shell.GetIconLocation(icon, icon.Capacity, out _);
            return (path.ToString(), work.ToString(), icon.ToString());
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    public static bool Retarget(string link, string oldDir, string newDir)
    {
        var shell = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)shell).Load(link, ReadMode);
            var path = new StringBuilder(1024); var work = new StringBuilder(1024); var icon = new StringBuilder(1024);
            shell.GetPath(path, path.Capacity, IntPtr.Zero, RawPath); shell.GetWorkingDirectory(work, work.Capacity); shell.GetIconLocation(icon, icon.Capacity, out var index);
            if (Shortcuts.Move(path.ToString(), oldDir, newDir) is not { } target) return false;
            shell.SetPath(target);
            if (Shortcuts.Move(work.ToString(), oldDir, newDir) is { } directory) shell.SetWorkingDirectory(directory);
            if (Shortcuts.Move(icon.ToString(), oldDir, newDir) is { } iconPath) shell.SetIconLocation(iconPath, index);
            ((IPersistFile)shell).Save(link, true);
            return true;
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }
}
