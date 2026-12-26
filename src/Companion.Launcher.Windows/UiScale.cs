global using static Companion.Launcher.Windows.UiScale;
using System.Runtime.InteropServices;

namespace Companion.Launcher.Windows;

/// <summary>
/// Windows' display scaling (0.20.6). Every size in this project is written in design pixels (100%) and goes through
/// <see cref="Px(int)"/> or <see cref="Pad"/>, because fonts in points grow with the display on their own: a box that does not
/// grow with them cuts its text. The launcher is system-DPI aware, so one factor holds for as long as it runs; on a second
/// monitor with another scale Windows resizes the whole window as a picture.
/// </summary>
internal static class UiScale
{
    private static float? simulated;

    /// <summary>1 at 100%, 1.75 at 175%.</summary>
    public static float Factor => simulated ?? SystemFactor;

    /// <summary>What fonts in points still need: nothing, except when a test simulates a scale this computer does not run at.</summary>
    public static float FontFactor => simulated is { } wanted ? wanted / SystemFactor : 1;

    /// <summary>False in tests, whose windows are hidden and must not depend on the size of the screen they run on.</summary>
    public static bool FitScreen { get; set; } = true;

    /// <summary>Test hook: lays out as on a display at this scale until disposed. Affects windows made afterwards.</summary>
    public static IDisposable Simulate(float factor) { simulated = factor; return new Reset(); }
    private sealed class Reset : IDisposable { public void Dispose() => simulated = null; }

    public static int Px(int design) => (int)Math.Round(design * Factor, MidpointRounding.AwayFromZero);
    public static float Px(float design) => design * Factor;
    public static Size Px(int width, int height) => new(Px(width), Px(height));
    public static Padding Pad(int left, int top, int right, int bottom) => new(Px(left), Px(top), Px(right), Px(bottom));

    private static float SystemFactor
    {
        get
        {
            try { return Math.Max(96, GetDpiForSystem()) / 96f; }
            catch (EntryPointNotFoundException) { return 1; }   // before Windows 10 1607
        }
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
}
