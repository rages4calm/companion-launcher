namespace Companion.Launcher.Input;

/// <summary>
/// A Valve controller while Steam runs (0.20.6). For a program Steam did not start, Steam keeps applying its desktop layout (X opens
/// its on-screen keyboard) while the launcher and the game read the same controller, so presses count twice or get lost.
/// </summary>
public static class SteamOverlap
{
    public const string Note = /*tr*/ "Steam is also using this controller, so buttons may act twice. Close Steam, or add this launcher to Steam as a non-Steam game and start it there.";

    /// <summary>A real Valve controller, not the virtual one Steam makes for programs it started.</summary>
    public static bool IsValveHardware(ControllerDeviceInfo device) => device.Vendor == 0x28de && !device.IsSteamVirtual;

    /// <summary>Whether to show <see cref="Note"/>. <paramref name="steamRuns"/> is only asked when a Valve controller is connected.</summary>
    public static bool Applies(IEnumerable<ControllerDeviceInfo> devices, Func<bool> steamRuns, bool? startedBySteam = null) =>
        devices.Any(IsValveHardware) && !(startedBySteam ?? StartedBySteam) && steamRuns();

    /// <summary>Steam tells every program it starts which entry of the library it is.</summary>
    public static bool StartedBySteam => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SteamGameId"));

    public static bool SteamIsRunning()
    {
        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsBrowser()) return false;
        try
        {
            var found = System.Diagnostics.Process.GetProcessesByName(OperatingSystem.IsMacOS() ? "steam_osx" : "steam");
            foreach (var process in found) process.Dispose();
            return found.Length > 0;
        }
        catch (Exception error) when (error is InvalidOperationException or PlatformNotSupportedException or System.ComponentModel.Win32Exception) { return false; }
    }
}
