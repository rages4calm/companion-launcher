using System.Runtime.InteropServices;

namespace Companion.Launcher.Updates;

/// <summary>A second name for a file on the same disk (0.26.0): no copy and no extra space. The data stays until its last name is deleted.</summary>
internal static class HardLinks
{
    /// <summary>False when this disk cannot do it (exFAT, another volume, too many links); the caller then copies.</summary>
    public static bool TryCreate(string link, string existing)
    {
        try { return OperatingSystem.IsWindows() ? CreateHardLink(Extended(link), Extended(existing), 0) : Link(existing, link) == 0; }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    // Windows takes paths over 260 characters only in this form.
    private static string Extended(string path) => path.Length > 240 && path[1] == ':' ? @"\\?\" + path : path;

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, nint security);

    [DllImport("libc", EntryPoint = "link")]
    private static extern int Link([MarshalAs(UnmanagedType.LPUTF8Str)] string existing, [MarshalAs(UnmanagedType.LPUTF8Str)] string link);
}
