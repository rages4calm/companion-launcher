using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Companion.Launcher.Input;

namespace Companion.Launcher.Avalonia;

/// <summary>
/// Avalonia twin of the Windows diagram view: the same <see cref="ControllerDiagrams"/> geometry, scaled uniformly so
/// hit regions line up at any size or density. Arrow keys move between controls; Enter/Space activates.
/// </summary>
internal sealed class ControllerDiagramControl : Control
{
    readonly Color background, surface, text, muted, accent;
    PhysicalControl? hover;
    public ControllerSession Session { get; }
    public bool ShowActions { get; set; } = true;
    public event Action<PhysicalControl>? ControlActivated;

    public ControllerDiagramControl(ControllerSession session, IBrush background, IBrush surface, IBrush text, IBrush muted, IBrush accent)
    {
        Session = session;
        static Color Of(IBrush brush) => brush is ISolidColorBrush solid ? solid.Color : Colors.Gray;
        this.background = Of(background); this.surface = Of(surface); this.text = Of(text); this.muted = Of(muted); this.accent = Of(accent);
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(this, Tr("Controller diagram"));
    }

    (double Scale, double X, double Y) Frame() => ControllerDiagram.Fit(Bounds.Width, Bounds.Height);
    (double X, double Y) ToDiagram(Point point) { var (s, ox, oy) = Frame(); return ((point.X - ox) / s, (point.Y - oy) / s); }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width;
        return new Size(width, Math.Clamp(width * 0.62, 240, 720));
    }

    public string Describe(PhysicalControl control)
    {
        var actions = BindingEditor.ActionsOn(Session.Profile, Session.Actions, control);
        var bound = actions.Count == 0 ? Tr("not bound") : string.Join(", ", actions.Select(pair => pair.Action.Label + (pair.Binding.Modifier is { } m ? TrF($" (with {Session.Label(m)})") : "")));
        return $"{PromptSets.Spoken(Session.Label(control))} ({Session.PositionName(control)}): {bound}";
    }

    void Select(PhysicalControl control)
    {
        Session.Selected = control;
        AutomationProperties.SetHelpText(this, Describe(control));
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var caps = Session.Capabilities;
        var (dx, dy) = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => (0, 0) };
        if (dx != 0 || dy != 0)
        {
            var from = Session.Selected ?? Session.Diagram.VisibleControls(caps).FirstOrDefault()?.Control;
            if (from is { } start) Select(Session.Diagram.Neighbor(start, dx, dy, caps) ?? start);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.Space && Session.Selected is { } selected) { ControlActivated?.Invoke(selected); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var (x, y) = ToDiagram(e.GetPosition(this));
        var hit = Session.Diagram.HitTest(x, y, Session.Capabilities);
        if (hit != hover) { hover = hit; ToolTip.SetTip(this, hit is { } control ? Describe(control) : null); InvalidateVisual(); }
        base.OnPointerMoved(e);
    }

    protected override void OnPointerExited(PointerEventArgs e) { hover = null; InvalidateVisual(); base.OnPointerExited(e); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var (x, y) = ToDiagram(e.GetPosition(this));
        if (Session.Diagram.HitTest(x, y, Session.Capabilities) is { } control) { Select(control); ControlActivated?.Invoke(control); e.Handled = true; }
        base.OnPointerPressed(e);
    }

    /// <summary>Test hook: activates whatever sits at a point in this control's own coordinates.</summary>
    public PhysicalControl? ClickAt(Point point)
    {
        var (x, y) = ToDiagram(point);
        if (Session.Diagram.HitTest(x, y, Session.Capabilities) is not { } control) return null;
        Select(control);
        ControlActivated?.Invoke(control);
        return control;
    }

    /// <summary>Test hook: where a control's centre is drawn, in this control's own coordinates.</summary>
    public Point? CenterOf(PhysicalControl control)
    {
        if (Session.Diagram.VisibleControls(Session.Capabilities).FirstOrDefault(value => value.Control == control) is not { } item) return null;
        var (scale, ox, oy) = Frame();
        return new Point(ox + item.CenterX * scale, oy + item.CenterY * scale);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e) { Session.Selected ??= Session.Diagram.VisibleControls(Session.Capabilities).FirstOrDefault()?.Control; InvalidateVisual(); base.OnGotFocus(e); }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(new SolidColorBrush(surface), new Rect(Bounds.Size));
        var diagram = Session.Diagram;
        var caps = Session.Capabilities;
        var (scale, ox, oy) = Frame();
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(ox, oy)))
        {
            var line = Blend(text, surface, .55);
            if (diagram.HasInset)
            {
                context.DrawRectangle(new SolidColorBrush(Blend(background, surface, .7)), null, new Rect(40, 8, 920, 112), 18, 18);
                Centered(context, Tr("TOP & REAR"), 500, 113, 12, muted, false);
            }
            var bodyFill = new SolidColorBrush(Blend(background, surface, .45));
            var bodyPen = new Pen(new SolidColorBrush(line), 3);
            foreach (var data in diagram.BodyPaths) context.DrawGeometry(bodyFill, bodyPen, Path(data));
            var detailPen = new Pen(new SolidColorBrush(Blend(line, background, .3)), 2);
            foreach (var data in diagram.DetailPaths) context.DrawGeometry(null, detailPen, Path(data));
            var visibleSticks = diagram.Sticks.Where(stick => stick.Stick == AnalogStick.Left ? caps.LeftStick : caps.RightStick).ToArray();
            foreach (var stick in visibleSticks)
                context.DrawEllipse(new SolidColorBrush(Blend(background, Colors.Black, .25)), null, new Point(stick.X, stick.Y), stick.Radius + 10, stick.Radius + 10);

            var pressed = Session.Pressed;
            foreach (var control in diagram.VisibleControls(caps))
            {
                var isPressed = pressed.Contains(control.Control);
                var isSelected = Session.Selected == control.Control;
                var face = isPressed ? accent : hover == control.Control ? Blend(surface, text, .18) : Blend(surface, text, .06);
                if (control.Control is PhysicalControl.LeftStickPress or PhysicalControl.RightStickPress) face = isPressed ? accent : Blend(surface, Colors.Black, .2);
                var pen = new Pen(new SolidColorBrush(isSelected ? accent : line), isSelected ? 5 : 2);
                DrawShape(context, control, 0, new SolidColorBrush(face), pen);
                if (PhysicalControls.IsTrigger(control.Control) && Session.State is { } triggers)
                {
                    var amount = control.Control == PhysicalControl.LeftTrigger ? triggers.LeftTrigger : triggers.RightTrigger;
                    if (amount > 0.01) context.DrawRectangle(new SolidColorBrush(accent, .6), null, new Rect(control.X, control.Y, control.W * amount, control.H), control.Radius, control.Radius);
                }
                if (isSelected && IsFocused) DrawShape(context, control, 9, null, new Pen(new SolidColorBrush(text), 2, DashStyle.Dash));
                var labelColor = isPressed ? background : text;
                if (Session.Layout.Prompts == PromptStyle.Snes && control.Control is >= PhysicalControl.South and <= PhysicalControl.North && !isPressed)
                    labelColor = control.Control switch { PhysicalControl.North => Color.FromRgb(120, 160, 255), PhysicalControl.South => Color.FromRgb(240, 200, 80), PhysicalControl.West => Color.FromRgb(110, 200, 130), _ => Color.FromRgb(240, 110, 110) };
                var size = control.LabelSize;
                var label = Session.Label(control.Control);
                // Small round buttons (View, Create, Options…) carry their word in the caption slot rather than inside the button.
                var outside = control.LabelOutside(label);
                var hasCaption = control.Region == "front" && (control.CaptionDX != 0 || control.CaptionDY != 0);
                // Shoulders, triggers and paddles sit edge to edge in the inset, so their action goes inside the button, beside the label.
                var insetAction = ShowActions && control.Region != "front" && control.Shape == DiagramShapeKind.RoundRect
                    ? BindingEditor.ActionsOn(Session.Profile, Session.Actions, control.Control).Where(pair => pair.Binding.Modifier is null).Select(pair => pair.Action.Label).FirstOrDefault() : null;
                if (insetAction is not null)
                {
                    Centered(context, label, control.X + control.W * .2, control.CenterY, size, labelColor, true);
                    Centered(context, Trim(insetAction, 13), control.X + control.W * .62, control.CenterY, 12, isPressed ? background : muted, false);
                }
                else if (!outside) Centered(context, label, control.CenterX, control.CenterY, size, labelColor, true);
                else if (!hasCaption) Centered(context, label, control.CenterX, control.CenterY + (control.Shape == DiagramShapeKind.Circle ? control.Radius : control.H / 2) + 12, 12, text, true);
                var actions = ShowActions ? BindingEditor.ActionsOn(Session.Profile, Session.Actions, control.Control).Where(pair => pair.Binding.Modifier is null).Select(pair => pair.Action.Label).ToArray() : Array.Empty<string>();
                if (hasCaption)
                {
                    var caption = Trim(string.Join(" · ", actions), 16);
                    if (outside) Centered(context, caption.Length > 0 && caption != label ? label + ": " + caption : label, control.CenterX + control.CaptionDX, control.CenterY + control.CaptionDY, 13, text, false);
                    else if (caption.Length > 0) Centered(context, caption, control.CenterX + control.CaptionDX, control.CenterY + control.CaptionDY, 13, muted, false);
                }
            }
            if (Session.State is not null)
                foreach (var stick in visibleSticks)
                {
                    var (x, y) = Session.ProcessedStick(stick.Stick);
                    if (Math.Abs(x) + Math.Abs(y) <= 0.01) continue;   // at rest the dot would cover the L3/R3 label
                    context.DrawEllipse(new SolidColorBrush(accent), null, new Point(stick.X + x * stick.Radius, stick.Y + y * stick.Radius), 11, 11);
                }
        }
        if (Session.Layout.FallbackNote is { } note)
        {
            var formatted = Format(Tr(note), 11, muted, false);
            formatted.MaxTextWidth = Math.Max(40, Bounds.Width - 16);
            formatted.Trimming = TextTrimming.CharacterEllipsis;
            formatted.MaxLineCount = 1;
            context.DrawText(formatted, new Point(8, Bounds.Height - 20));
        }
    }

    static string Trim(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";

    static FormattedText Format(string value, double size, Color color, bool bold) =>
        new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal), size, new SolidColorBrush(color));

    static void Centered(DrawingContext context, string value, double x, double y, double size, Color color, bool bold)
    {
        var formatted = Format(value, size, color, bold);
        context.DrawText(formatted, new Point(x - formatted.Width / 2, y - formatted.Height / 2));
    }

    static void DrawShape(DrawingContext context, DiagramControl control, double grow, IBrush? fill, IPen pen)
    {
        if (control.Shape == DiagramShapeKind.Circle) context.DrawEllipse(fill, pen, new Point(control.X, control.Y), control.Radius + grow, control.Radius + grow);
        else context.DrawRectangle(fill, pen, new Rect(control.X - grow, control.Y - grow, control.W + grow * 2, control.H + grow * 2), control.Radius + grow, control.Radius + grow);
    }

    static StreamGeometry Path(string data)
    {
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        var open = false;
        foreach (var command in ControllerDiagram.ParsePath(data))
        {
            var p = command.Points;
            switch (command.Verb)
            {
                case 'M': if (open) context.EndFigure(false); context.BeginFigure(new Point(p[0], p[1]), true); open = true; break;
                case 'L': context.LineTo(new Point(p[0], p[1])); break;
                case 'C': context.CubicBezierTo(new Point(p[0], p[1]), new Point(p[2], p[3]), new Point(p[4], p[5])); break;
                case 'Z': context.EndFigure(true); open = false; break;
            }
        }
        if (open) context.EndFigure(false);
        return geometry;
    }

    static Color Blend(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
