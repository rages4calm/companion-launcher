using System.Drawing.Drawing2D;
using Companion.Launcher.Input;

namespace Companion.Launcher.Windows;

/// <summary>
/// Interactive vector controller. Geometry comes from <see cref="ControllerDiagrams"/>; this control only scales and
/// paints it, so hit regions line up at any size or DPI. Arrow keys move between controls, Enter/Space activates.
/// </summary>
internal sealed class ControllerDiagramView : Control
{
    private readonly LauncherPalette palette;
    private readonly ToolTip tip = new() { InitialDelay = 250 };
    private PhysicalControl? hover;
    public ControllerSession Session { get; }
    public event Action<PhysicalControl>? ControlActivated;
    public bool ShowActions { get; set; } = true;

    public ControllerDiagramView(ControllerSession session, LauncherPalette palette)
    {
        Session = session;
        this.palette = palette;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = palette.Surface;
        AccessibleRole = AccessibleRole.Diagram;
        AccessibleName = Tr("Controller diagram");
        Cursor = Cursors.Hand;
    }

    private (double Scale, double X, double Y) Frame() => ControllerDiagram.Fit(ClientSize.Width, ClientSize.Height);
    private (double X, double Y) ToDiagram(Point point) { var (s, ox, oy) = Frame(); return ((point.X - ox) / s, (point.Y - oy) / s); }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var caps = Session.Capabilities;
        var (dx, dy) = e.KeyCode switch { Keys.Left => (-1, 0), Keys.Right => (1, 0), Keys.Up => (0, -1), Keys.Down => (0, 1), _ => (0, 0) };
        if (dx != 0 || dy != 0)
        {
            var from = Session.Selected ?? Session.Diagram.VisibleControls(caps).FirstOrDefault()?.Control;
            if (from is { } start) Select(Session.Diagram.Neighbor(start, dx, dy, caps) ?? start);
            e.Handled = true;
        }
        else if (e.KeyCode is Keys.Enter or Keys.Space && Session.Selected is { } selected) { ControlActivated?.Invoke(selected); e.Handled = true; }
        base.OnKeyDown(e);
    }

    private void Select(PhysicalControl control)
    {
        Session.Selected = control;
        AccessibleDescription = Describe(control);
        AccessibilityNotifyClients(AccessibleEvents.Focus, -1);
        Invalidate();
    }

    public string Describe(PhysicalControl control)
    {
        var actions = BindingEditor.ActionsOn(Session.Profile, Session.Actions, control);
        var label = Session.Label(control);
        var bound = actions.Count == 0 ? Tr("not bound") : string.Join(", ", actions.Select(pair => pair.Action.Label + (pair.Binding.Modifier is { } m ? TrF($" (with {Session.Label(m)})") : "")));
        return $"{PromptSets.Spoken(label)} ({Session.PositionName(control)}): {bound}";
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var (x, y) = ToDiagram(e.Location);
        var hit = Session.Diagram.HitTest(x, y, Session.Capabilities);
        if (hit != hover)
        {
            hover = hit;
            tip.SetToolTip(this, hit is { } control ? Describe(control) : "");
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e) { hover = null; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        Focus();
        var (x, y) = ToDiagram(e.Location);
        if (Session.Diagram.HitTest(x, y, Session.Capabilities) is { } control) { Select(control); ControlActivated?.Invoke(control); }
        base.OnMouseClick(e);
    }

    /// <summary>Test hook: what a click at this point (client coordinates) selects and activates.</summary>
    internal PhysicalControl? ClickAt(Point point)
    {
        var (x, y) = ToDiagram(point);
        if (Session.Diagram.HitTest(x, y, Session.Capabilities) is not { } control) return null;
        Select(control);
        ControlActivated?.Invoke(control);
        return control;
    }

    /// <summary>Client coordinates of a control's centre at the current size (for tests and accessibility tools).</summary>
    internal Point? CenterOf(PhysicalControl control)
    {
        if (Session.Diagram.VisibleControls(Session.Capabilities).FirstOrDefault(value => value.Control == control) is not { } item) return null;
        var (s, ox, oy) = Frame();
        return new Point((int)Math.Round(ox + item.CenterX * s), (int)Math.Round(oy + item.CenterY * s));
    }

    protected override void OnGotFocus(EventArgs e) { Session.Selected ??= Session.Diagram.VisibleControls(Session.Capabilities).FirstOrDefault()?.Control; Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(BackColor);
        var diagram = Session.Diagram;
        var caps = Session.Capabilities;
        var (scale, ox, oy) = Frame();
        var state = g.Save();
        g.TranslateTransform((float)ox, (float)oy);
        g.ScaleTransform((float)scale, (float)scale);
        var bodyFill = Blend(palette.Background, palette.Surface, .45f);
        var line = palette.Line;
        if (diagram.HasInset)
        {
            using var insetBrush = new SolidBrush(Blend(palette.Background, palette.Surface, .7f));
            using var insetPath = Round(40, 8, 920, 112, 18);
            g.FillPath(insetBrush, insetPath);
            Centered(g, Tr("TOP & REAR"), 500, 113, 12, palette.Muted, false);
        }
        using (var fill = new SolidBrush(bodyFill))
        using (var pen = new Pen(line, 3f))
            foreach (var data in diagram.BodyPaths) { using var path = Path(data); g.FillPath(fill, path); g.DrawPath(pen, path); }
        using (var detail = new Pen(Blend(line, palette.Background, .3f), 2f))
            foreach (var data in diagram.DetailPaths) { using var path = Path(data); g.DrawPath(detail, path); }

        var pressed = Session.Pressed;
        var layout = Session.Layout;
        foreach (var stick in diagram.Sticks.Where(stick => stick.Stick == AnalogStick.Left ? caps.LeftStick : caps.RightStick))
        {
            using var well = new SolidBrush(Blend(palette.Background, Color.Black, .25f));
            g.FillEllipse(well, (float)(stick.X - stick.Radius - 10), (float)(stick.Y - stick.Radius - 10), (float)(stick.Radius * 2 + 20), (float)(stick.Radius * 2 + 20));
        }
        foreach (var control in diagram.VisibleControls(caps))
        {
            var isPressed = pressed.Contains(control.Control);
            var isSelected = Session.Selected == control.Control;
            var isHover = hover == control.Control;
            var face = isPressed ? palette.Accent : isHover ? Blend(palette.Surface, palette.Text, .18f) : Blend(palette.Surface, palette.Text, .06f);
            if (control.Control is PhysicalControl.LeftStickPress or PhysicalControl.RightStickPress) face = isPressed ? palette.Accent : Blend(palette.Surface, Color.Black, .2f);
            using var path = Shape(control, 0);
            using (var brush = new SolidBrush(face)) g.FillPath(brush, path);
            if (PhysicalControls.IsTrigger(control.Control) && Session.State is { } triggerState)
            {
                var amount = control.Control == PhysicalControl.LeftTrigger ? triggerState.LeftTrigger : triggerState.RightTrigger;
                if (amount > 0.01)
                {
                    using var fillPath = Round(control.X, control.Y, control.W * amount, control.H, control.Radius);
                    using var fillBrush = new SolidBrush(Color.FromArgb(150, palette.Accent));
                    g.FillPath(fillBrush, fillPath);
                }
            }
            using (var pen = new Pen(isSelected ? palette.Accent : line, isSelected ? 5f : 2f)) g.DrawPath(pen, path);
            if (isSelected && Focused)
            {
                using var ring = Shape(control, 9);
                using var focus = new Pen(palette.Text, 2f) { DashStyle = DashStyle.Dash };
                g.DrawPath(focus, ring);
            }
            var label = Session.Label(control.Control);
            var labelColor = isPressed ? palette.Rail : palette.Text;
            var size = control.LabelSize;
            if (layout.Prompts == PromptStyle.Snes && control.Control is >= PhysicalControl.South and <= PhysicalControl.North && !isPressed)
                labelColor = control.Control switch { PhysicalControl.North => Color.FromArgb(120, 160, 255), PhysicalControl.South => Color.FromArgb(240, 200, 80), PhysicalControl.West => Color.FromArgb(110, 200, 130), _ => Color.FromArgb(240, 110, 110) };
            var outside = control.LabelOutside(label);
            // Shoulders, triggers and paddles sit edge to edge in the inset, so their action goes inside the button, beside the label.
            var insetAction = ShowActions && control.Region != "front" && control.Shape == DiagramShapeKind.RoundRect
                ? BindingEditor.ActionsOn(Session.Profile, Session.Actions, control.Control).Where(pair => pair.Binding.Modifier is null).Select(pair => pair.Action.Label).FirstOrDefault() : null;
            if (insetAction is not null)
            {
                Centered(g, label, control.X + control.W * .2, control.CenterY, size, labelColor, bold: true);
                Centered(g, Trim(insetAction, 13), control.X + control.W * .62, control.CenterY, 12, isPressed ? palette.Rail : palette.Muted, false);
            }
            else if (!outside) Centered(g, label, control.CenterX, control.CenterY, size, labelColor, bold: true);
            var hasCaption = control.Region == "front" && (control.CaptionDX != 0 || control.CaptionDY != 0);
            if (outside && !hasCaption) Centered(g, label, control.CenterX, control.CenterY + (control.Shape == DiagramShapeKind.Circle ? control.Radius : control.H / 2) + 12, 12, palette.Text, bold: true);
            if (hasCaption && (ShowActions || outside))
            {
                var actions = ShowActions ? BindingEditor.ActionsOn(Session.Profile, Session.Actions, control.Control).Where(pair => pair.Binding.Modifier is null).Select(pair => pair.Action.Label).ToArray() : Array.Empty<string>();
                var caption = Trim(string.Join(" · ", actions), 16);
                // A small button's own word shares the caption slot: "View: Select".
                if (outside) Centered(g, caption.Length > 0 && caption != label ? label + ": " + caption : label, control.CenterX + control.CaptionDX, control.CenterY + control.CaptionDY, 13, palette.Text, false);
                else if (caption.Length > 0) Centered(g, caption, control.CenterX + control.CaptionDX, control.CenterY + control.CaptionDY, 13, palette.Muted, false);
            }
        }
        foreach (var stick in diagram.Sticks.Where(stick => stick.Stick == AnalogStick.Left ? caps.LeftStick : caps.RightStick))
        {
            var (x, y) = Session.ProcessedStick(stick.Stick);
            // At rest the dot would sit on the L3/R3 label; the press highlight already shows the stick is live.
            if (Session.State is null || Math.Abs(x) + Math.Abs(y) <= 0.01) continue;
            var dot = 11;
            using var brush = new SolidBrush(palette.Accent);
            g.FillEllipse(brush, (float)(stick.X + x * stick.Radius - dot), (float)(stick.Y + y * stick.Radius - dot), dot * 2, dot * 2);
        }
        g.Restore(state);
        if (Session.Layout.FallbackNote is { } note)
            TextRenderer.DrawText(g, Tr(note), LauncherPalette.Font(9), new Rectangle(Px(8), ClientSize.Height - Px(24), ClientSize.Width - Px(16), Px(20)), palette.Muted, TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }

    private static string Trim(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    private void Centered(Graphics g, string text, double x, double y, double size, Color color, bool bold)
    {
        using var font = new Font("Segoe UI", (float)size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        var measured = g.MeasureString(text, font);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, (float)(x - measured.Width / 2), (float)(y - measured.Height / 2));
    }

    private static GraphicsPath Shape(DiagramControl control, double grow)
    {
        if (control.Shape == DiagramShapeKind.Circle)
        {
            var path = new GraphicsPath();
            path.AddEllipse((float)(control.X - control.Radius - grow), (float)(control.Y - control.Radius - grow), (float)((control.Radius + grow) * 2), (float)((control.Radius + grow) * 2));
            return path;
        }
        return Round(control.X - grow, control.Y - grow, control.W + grow * 2, control.H + grow * 2, control.Radius + grow);
    }

    private static GraphicsPath Round(double x, double y, double w, double h, double r)
    {
        var path = new GraphicsPath();
        var d = (float)Math.Max(1, Math.Min(r * 2, Math.Min(w, h)));
        if (w < 1 || h < 1) { path.AddRectangle(new RectangleF((float)x, (float)y, (float)Math.Max(w, 1), (float)Math.Max(h, 1))); return path; }
        path.AddArc((float)x, (float)y, d, d, 180, 90);
        path.AddArc((float)(x + w - d), (float)y, d, d, 270, 90);
        path.AddArc((float)(x + w - d), (float)(y + h - d), d, d, 0, 90);
        path.AddArc((float)x, (float)(y + h - d), d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath Path(string data)
    {
        var path = new GraphicsPath();
        PointF current = default, start = default;
        foreach (var command in ControllerDiagram.ParsePath(data))
        {
            var p = command.Points;
            switch (command.Verb)
            {
                case 'M': path.StartFigure(); current = start = new((float)p[0], (float)p[1]); break;
                case 'L': var next = new PointF((float)p[0], (float)p[1]); path.AddLine(current, next); current = next; break;
                case 'C': var end = new PointF((float)p[4], (float)p[5]); path.AddBezier(current, new PointF((float)p[0], (float)p[1]), new PointF((float)p[2], (float)p[3]), end); current = end; break;
                case 'Z': path.CloseFigure(); current = start; break;
            }
        }
        return path;
    }

    private static Color Blend(Color a, Color b, float t) => Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
}
