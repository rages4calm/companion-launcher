using System.Runtime.InteropServices;

namespace Companion.Launcher.Windows;

/// <summary>Keeps the old page on the screen while the next one is built, then shows the finished page in one go.</summary>
public sealed partial class LauncherForm
{
    private const int WmSetRedraw = 0x000B;
    private const uint RdwInvalidate = 0x1, RdwErase = 0x4, RdwAllChildren = 0x80, RdwUpdateNow = 0x100;
    private const int GwlExStyle = -20, WsExComposited = 0x02000000;
    // Held instead of the page itself: a scroll bar coming or going makes WinForms set the page's styles again, which ends a hold on the page.
    private readonly Panel pageHost = new() { Dock = DockStyle.Fill };
    private int pageHolds;

    [DllImport("user32.dll")] private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(nint window, nint area, nint region, uint flags);

    /// <summary>
    /// SuspendLayout only holds the layout: a control added to a visible page gets its window at once and Windows shows it,
    /// at its default place and size. With redraw off, nothing of the page is drawn until the outermost hold ends.
    /// </summary>
    private void HoldPage(Action change)
    {
        if (!pageHost.IsHandleCreated) { change(); return; }
        if (pageHolds++ == 0) SendMessage(pageHost.Handle, WmSetRedraw, 0, 0);
        try { change(); }
        finally
        {
            if (--pageHolds == 0 && pageHost.IsHandleCreated)
            {
                SendMessage(pageHost.Handle, WmSetRedraw, 1, 0);
                // Composited for this one draw: Windows puts the page and everything on it together before showing it.
                var style = GetWindowLong(pageHost.Handle, GwlExStyle);
                SetWindowLong(pageHost.Handle, GwlExStyle, style | WsExComposited);
                RedrawWindow(pageHost.Handle, 0, 0, RdwInvalidate | RdwErase | RdwAllChildren | RdwUpdateNow);
                SetWindowLong(pageHost.Handle, GwlExStyle, style);
            }
        }
    }
}
