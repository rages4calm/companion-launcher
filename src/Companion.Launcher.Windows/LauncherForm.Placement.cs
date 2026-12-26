using System.Text.Json;
using Companion.Launcher.Core;

namespace Companion.Launcher.Windows;

/// <summary>
/// The launcher window comes back where and how big the player left it, like any Windows program: the
/// normal (restored) bounds and whether it was maximized are saved as they change and put back on the next
/// start, moved onto a monitor that still exists. Stored in the adapter's data root (the player's settings
/// folder), never beside the exe, so replacing the exe in an update keeps it. The first start (or an unreadable file) keeps the
/// default size centred on the screen.
/// </summary>
public sealed partial class LauncherForm
{
    private sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized, int Dpi);

    /// <summary>Off for smoke renders, which must neither read nor write the player's files.</summary>
    private bool rememberPlacement = true;

    private string PlacementFile => Path.Combine(
        controller.Adapter is JsonGameAdapterBase json ? json.DataRoot : Path.Combine(CompanionDataPaths.DesktopRoot(), controller.Definition.Id),
        "launcher-window.json");

    /// <summary>The first start's size, and the smallest one; neither is larger than the screen, which at 150% and more is not much.</summary>
    private void SetFirstSize()
    {
        var area = FitScreen ? (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea.Size : new Size(int.MaxValue, int.MaxValue);
        Size Fit(Size wanted) => new(Math.Min(wanted.Width, area.Width), Math.Min(wanted.Height, area.Height));
        MinimumSize = Fit(Px(960, 720));
        ClientSize = Px(1120, 800);
        Size = Fit(Size);
    }

    private void InitializePlacement()
    {
        // Saved when the player finishes moving or sizing it, maximizes or restores it, and on close: a self-update
        // ends the process with Environment.Exit (no FormClosed), so waiting for the close alone would lose it.
        var lastState = FormWindowState.Normal;
        ResizeEnd += (_, _) => { if (rememberPlacement && IsHandleCreated) SavePlacement(); };
        Resize += (_, _) =>
        {
            if (WindowState == lastState || WindowState == FormWindowState.Minimized) return;
            lastState = WindowState;
            if (rememberPlacement && IsHandleCreated && Visible) SavePlacement();
        };
        FormClosed += (_, _) => { if (rememberPlacement) SavePlacement(); };
        WindowPlacement? saved = null;
        try { if (File.Exists(PlacementFile)) saved = JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(PlacementFile)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { saved = null; }
        if (saved is null || saved.Width <= 0 || saved.Height <= 0) return;
        StartPosition = FormStartPosition.Manual;
        // Applied once the handle exists, in this run's pixels. Saved at another display scale, it comes back at the same size to the eye.
        Load += (_, _) => { if (rememberPlacement) RestorePlacement(saved); };
    }

    private void RestorePlacement(WindowPlacement saved)
    {
        var bounds = new Rectangle(saved.X, saved.Y, Rescaled(saved.Width, saved.Dpi), Rescaled(saved.Height, saved.Dpi));
        // The monitor it was on, or (unplugged, resolution changed) the nearest one; never off-screen.
        var screen = Screen.AllScreens.FirstOrDefault(s => Overlap(s.WorkingArea, bounds) >= 0.25) ?? Screen.FromRectangle(bounds);
        var area = screen.WorkingArea;
        bounds.Width = Math.Clamp(bounds.Width, Math.Min(MinimumSize.Width, area.Width), area.Width);
        bounds.Height = Math.Clamp(bounds.Height, Math.Min(MinimumSize.Height, area.Height), area.Height);
        bounds.X = Math.Clamp(bounds.X, area.Left, area.Right - bounds.Width);
        bounds.Y = Math.Clamp(bounds.Y, area.Top, area.Bottom - bounds.Height);
        Bounds = bounds;
        if (saved.Maximized) WindowState = FormWindowState.Maximized;
    }

    private static int Rescaled(int pixels, int dpi) => dpi <= 0 ? pixels : (int)Math.Round(pixels * Factor * 96 / dpi);

    private static double Overlap(Rectangle area, Rectangle bounds)
    {
        var shared = Rectangle.Intersect(area, bounds);
        return bounds.Width * (double)bounds.Height <= 0 ? 0 : shared.Width * (double)shared.Height / (bounds.Width * (double)bounds.Height);
    }

    private void SavePlacement()
    {
        // RestoreBounds is the normal-state rectangle even while maximized or minimized.
        var normal = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (normal.Width <= 0 || normal.Height <= 0) return;
        var placement = new WindowPlacement(normal.X, normal.Y, normal.Width, normal.Height, WindowState == FormWindowState.Maximized, (int)Math.Round(Factor * 96));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PlacementFile)!);
            var temporary = PlacementFile + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(placement));
            File.Move(temporary, PlacementFile, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
