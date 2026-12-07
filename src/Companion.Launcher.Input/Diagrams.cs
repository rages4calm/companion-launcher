using System.Globalization;

namespace Companion.Launcher.Input;

public enum DiagramShapeKind { Circle, RoundRect }

/// <summary>One interactive control on a diagram, in diagram units (the canvas is <see cref="ControllerDiagram.Width"/> × <see cref="ControllerDiagram.Height"/>).</summary>
public sealed record DiagramControl(PhysicalControl Control, DiagramShapeKind Shape, double X, double Y, double W, double H, double Radius, double CaptionDX, double CaptionDY, string Region = "front")
{
    public double CenterX => Shape == DiagramShapeKind.Circle ? X : X + W / 2;
    public double CenterY => Shape == DiagramShapeKind.Circle ? Y : Y + H / 2;
    public bool Contains(double px, double py, double slop = 6)
    {
        if (Shape == DiagramShapeKind.Circle) return (px - X) * (px - X) + (py - Y) * (py - Y) <= (Radius + slop) * (Radius + slop);
        return px >= X - slop && px <= X + W + slop && py >= Y - slop && py <= Y + H + slop;
    }

    /// <summary>Bold label size, in diagram units, used inside the control.</summary>
    public double LabelSize => Shape == DiagramShapeKind.Circle ? Math.Max(13, Radius * .72) : Math.Min(22, Math.Max(12, H * .48));

    /// <summary>
    /// True when <paramref name="label"/> would not fit inside the control (View, Create, Capture…). Both shells then
    /// draw the word in the caption slot instead, so it never overflows onto neighbouring parts.
    /// </summary>
    public bool LabelOutside(string label)
    {
        var inner = Shape == DiagramShapeKind.Circle ? Radius * 1.7 : W - 6;
        return label.Length > 1 && label.Length * LabelSize * 0.62 > inner;
    }
}

/// <summary>An analog stick well, drawn with a live position dot.</summary>
public sealed record DiagramStick(AnalogStick Stick, double X, double Y, double Radius);

/// <summary>A path command in absolute diagram units: M, L, C (6 numbers) or Z.</summary>
public readonly record struct PathCommand(char Verb, double[] Points);

/// <summary>
/// A controller drawing as data: body outline(s), decorations, a top/rear inset and interactive controls. Both shells
/// render the same geometry with a uniform scale, so hit regions stay aligned at every window size and DPI.
/// All artwork here is original, drawn for this kit.
/// </summary>
public sealed record ControllerDiagram(string Id, string Title, IReadOnlyList<string> BodyPaths, IReadOnlyList<string> DetailPaths,
    IReadOnlyList<DiagramControl> Controls, IReadOnlyList<DiagramStick> Sticks, bool HasInset)
{
    public const double Width = 1000, Height = 700, InsetBottom = 128;

    public IReadOnlyList<DiagramControl> VisibleControls(ControllerCapabilities capabilities) => Controls.Where(control => capabilities.Has(control.Control)).ToArray();

    /// <summary>Topmost control under a point, or null. Front controls win over the inset only where they overlap.</summary>
    public PhysicalControl? HitTest(double x, double y, ControllerCapabilities capabilities)
    {
        DiagramControl? best = null;
        var bestDistance = double.MaxValue;
        foreach (var control in VisibleControls(capabilities))
        {
            if (!control.Contains(x, y)) continue;
            var distance = (x - control.CenterX) * (x - control.CenterX) + (y - control.CenterY) * (y - control.CenterY);
            if (distance < bestDistance) { best = control; bestDistance = distance; }
        }
        return best?.Control;
    }

    /// <summary>Uniform fit of the diagram into a viewport; returns scale and offsets (letterboxed, centered).</summary>
    public static (double Scale, double OffsetX, double OffsetY) Fit(double viewWidth, double viewHeight)
    {
        var scale = Math.Max(0.05, Math.Min(viewWidth / Width, viewHeight / Height));
        return (scale, (viewWidth - Width * scale) / 2, (viewHeight - Height * scale) / 2);
    }

    /// <summary>Next control for keyboard navigation in a direction (dx, dy), chosen by angle-weighted distance.</summary>
    public PhysicalControl? Neighbor(PhysicalControl from, int dx, int dy, ControllerCapabilities capabilities)
    {
        var visible = VisibleControls(capabilities);
        var origin = visible.FirstOrDefault(control => control.Control == from);
        if (origin is null) return visible.FirstOrDefault()?.Control;
        DiagramControl? best = null;
        var bestScore = double.MaxValue;
        foreach (var candidate in visible.Where(control => control.Control != from))
        {
            var vx = candidate.CenterX - origin.CenterX;
            var vy = candidate.CenterY - origin.CenterY;
            var along = vx * dx + vy * dy;
            if (along <= 1) continue;
            var across = Math.Abs(vx * dy - vy * dx);
            var score = along + across * 2.5;
            if (score < bestScore) { bestScore = score; best = candidate; }
        }
        return best?.Control;
    }

    public static IReadOnlyList<PathCommand> ParsePath(string data)
    {
        var commands = new List<PathCommand>();
        var tokens = data.Replace(",", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var index = 0;
        while (index < tokens.Length)
        {
            var verb = tokens[index++][0];
            var count = verb switch { 'M' or 'L' => 2, 'C' => 6, 'Z' => 0, _ => throw new FormatException("Unsupported path verb: " + verb) };
            var numbers = new double[count];
            for (var n = 0; n < count; n++) numbers[n] = double.Parse(tokens[index++], CultureInfo.InvariantCulture);
            commands.Add(new(verb, numbers));
        }
        return commands;
    }
}

public static class ControllerDiagrams
{
    private static DiagramControl C(PhysicalControl control, double x, double y, double r, double cdx = 0, double cdy = 0) => new(control, DiagramShapeKind.Circle, x, y, 0, 0, r, cdx, cdy);
    private static DiagramControl R(PhysicalControl control, double x, double y, double w, double h, double r, double cdx = 0, double cdy = 0, string region = "front") => new(control, DiagramShapeKind.RoundRect, x, y, w, h, r, cdx, cdy, region);

    private static IEnumerable<DiagramControl> Dpad(double cx, double cy, double arm = 34, double width = 30) => new[]
    {
        R(PhysicalControl.DpadUp, cx - width / 2, cy - arm - width / 2, width, arm, 5, 0, -arm - 26),
        R(PhysicalControl.DpadDown, cx - width / 2, cy + width / 2, width, arm, 5, 0, arm + 26),
        R(PhysicalControl.DpadLeft, cx - arm - width / 2, cy - width / 2, arm, width, 5, -arm - 44, 0),
        R(PhysicalControl.DpadRight, cx + width / 2, cy - width / 2, arm, width, 5, arm + 44, 0),
    };

    private static IEnumerable<DiagramControl> Face(double cx, double cy, double spread, double r) => new[]
    {
        C(PhysicalControl.North, cx, cy - spread, r, 0, -r - 18),
        C(PhysicalControl.South, cx, cy + spread, r, 0, r + 18),
        C(PhysicalControl.West, cx - spread, cy, r, -r - 40, 0),
        C(PhysicalControl.East, cx + spread, cy, r, r + 40, 0),
    };

    private static IEnumerable<DiagramControl> Stick(AnalogStick stick, double cx, double cy, double r) => new[]
    {
        C(stick == AnalogStick.Left ? PhysicalControl.LeftStickPress : PhysicalControl.RightStickPress, cx, cy, r, 0, r + 20),
    };

    /// <summary>Top/rear inset: shoulders, triggers and rear paddles, drawn above the body.</summary>
    private static IEnumerable<DiagramControl> Inset(bool triggers = true, bool paddles = true) => new[]
    {
        triggers ? R(PhysicalControl.LeftTrigger, 70, 22, 210, 40, 14, 0, 0, "top") : null,
        R(PhysicalControl.LeftShoulder, 70, 72, 210, 36, 12, 0, 0, "top"),
        triggers ? R(PhysicalControl.RightTrigger, 720, 22, 210, 40, 14, 0, 0, "top") : null,
        R(PhysicalControl.RightShoulder, 720, 72, 210, 36, 12, 0, 0, "top"),
        paddles ? R(PhysicalControl.LeftPaddle1, 320, 26, 150, 34, 10, 0, 0, "rear") : null,
        paddles ? R(PhysicalControl.LeftPaddle2, 320, 72, 150, 34, 10, 0, 0, "rear") : null,
        paddles ? R(PhysicalControl.RightPaddle1, 530, 26, 150, 34, 10, 0, 0, "rear") : null,
        paddles ? R(PhysicalControl.RightPaddle2, 530, 72, 150, 34, 10, 0, 0, "rear") : null,
    }.OfType<DiagramControl>();

    public static readonly ControllerDiagram Xbox = new("xbox", "Xbox-style controller",
        new[] { "M 300 190 C 380 165 620 165 700 190 C 800 200 870 232 902 322 C 942 442 968 600 900 650 C 838 692 778 642 740 582 C 700 532 640 522 500 522 C 360 522 300 532 260 582 C 222 642 162 692 100 650 C 32 600 58 442 98 322 C 130 232 200 200 300 190 Z" },
        new[] { "M 470 218 C 480 210 520 210 530 218" },
        Inset().Concat(Dpad(390, 440)).Concat(Face(712, 322, 46, 25)).Concat(Stick(AnalogStick.Left, 290, 322, 50)).Concat(Stick(AnalogStick.Right, 612, 440, 50))
            .Append(C(PhysicalControl.Back, 444, 322, 15, -4, 32)).Append(C(PhysicalControl.Start, 556, 322, 15, 4, 32)).Append(C(PhysicalControl.Guide, 500, 252, 24, 0, -38))
            .Append(C(PhysicalControl.Misc1, 500, 362, 11, 0, 26)).ToArray(),
        new[] { new DiagramStick(AnalogStick.Left, 290, 322, 50), new DiagramStick(AnalogStick.Right, 612, 440, 50) }, true);

    public static readonly ControllerDiagram PlayStation = new("playstation", "PlayStation-style controller",
        new[] { "M 290 202 C 380 186 620 186 710 202 C 800 212 862 242 892 322 C 932 432 962 612 890 656 C 828 692 770 632 730 562 C 700 516 660 506 500 506 C 340 506 300 516 270 562 C 230 632 172 692 110 656 C 38 612 68 432 108 322 C 138 242 200 212 290 202 Z" },
        new[] { "M 398 214 L 602 214 L 602 318 L 398 318 Z" },
        Inset().Concat(Dpad(272, 330)).Concat(Face(728, 330, 48, 25)).Concat(Stick(AnalogStick.Left, 392, 446, 46)).Concat(Stick(AnalogStick.Right, 608, 446, 46))
            .Append(R(PhysicalControl.Touchpad, 404, 220, 192, 92, 14, 0, -8)).Append(R(PhysicalControl.Back, 352, 232, 22, 40, 8, -24, -38))
            .Append(R(PhysicalControl.Start, 626, 232, 22, 40, 8, 24, -38)).Append(C(PhysicalControl.Guide, 500, 412, 18, 0, -30)).Append(R(PhysicalControl.Misc1, 484, 440, 32, 12, 6, 0, 22)).ToArray(),
        new[] { new DiagramStick(AnalogStick.Left, 392, 446, 46), new DiagramStick(AnalogStick.Right, 608, 446, 46) }, true);

    public static readonly ControllerDiagram Switch = new("switch", "Nintendo Switch-style controller",
        new[] { "M 318 198 C 420 178 580 178 682 198 C 794 210 864 250 886 336 C 914 456 930 604 866 646 C 806 684 748 632 714 574 C 684 528 628 518 500 518 C 372 518 316 528 286 574 C 252 632 194 684 134 646 C 70 604 86 456 114 336 C 136 250 206 210 318 198 Z" },
        new[] { "M 330 214 C 420 198 580 198 670 214" },
        Inset(paddles: true).Concat(Dpad(392, 444)).Concat(Face(710, 330, 44, 24)).Concat(Stick(AnalogStick.Left, 292, 330, 48)).Concat(Stick(AnalogStick.Right, 608, 444, 48))
            .Append(R(PhysicalControl.Back, 420, 254, 26, 12, 5, 0, -24)).Append(R(PhysicalControl.Start, 554, 248, 26, 24, 6, 0, -28))
            .Append(C(PhysicalControl.Guide, 556, 330, 15, 0, 30)).Append(R(PhysicalControl.Misc1, 432, 318, 24, 24, 4, 0, -24)).ToArray(),
        new[] { new DiagramStick(AnalogStick.Left, 292, 330, 48), new DiagramStick(AnalogStick.Right, 608, 444, 48) }, true);

    public static readonly ControllerDiagram Snes = new("snes", "SNES-style controller",
        new[] { "M 262 232 C 362 232 402 262 500 262 C 598 262 638 232 738 232 C 858 232 930 322 930 412 C 930 512 850 592 738 592 C 638 592 598 562 500 562 C 402 562 362 592 262 592 C 150 592 70 512 70 412 C 70 322 142 232 262 232 Z" },
        new[] { "M 656 338 C 700 300 820 300 840 330 C 860 360 860 466 840 494 C 800 532 700 520 660 488 C 630 460 630 362 656 338 Z" },
        Inset(triggers: false, paddles: false).Concat(Dpad(252, 412, 40, 34)).Concat(Face(750, 412, 58, 30))
            .Append(R(PhysicalControl.Back, 420, 404, 62, 22, 11, 0, 34)).Append(R(PhysicalControl.Start, 518, 404, 62, 22, 11, 0, 34)).Append(C(PhysicalControl.Guide, 500, 330, 13, 0, -26)).ToArray(),
        Array.Empty<DiagramStick>(), true);

    public static readonly ControllerDiagram Sn30Pro = new("sn30pro", "8BitDo SN30 Pro-style controller",
        new[] { "M 252 216 C 352 216 402 246 500 246 C 598 246 648 216 748 216 C 868 216 940 300 940 400 C 940 520 902 640 822 650 C 762 656 722 622 682 602 C 622 576 582 572 500 572 C 418 572 378 576 318 602 C 278 622 238 656 178 650 C 98 640 60 520 60 400 C 60 300 132 216 252 216 Z" },
        new[] { "M 680 318 C 720 286 812 286 834 312 C 856 340 856 426 834 452 C 800 484 718 476 684 450 C 656 426 656 340 680 318 Z" },
        Inset(triggers: true, paddles: false).Concat(Dpad(242, 372, 36, 32)).Concat(Face(758, 372, 50, 27))
            .Concat(Stick(AnalogStick.Left, 400, 500, 42)).Concat(Stick(AnalogStick.Right, 600, 500, 42))
            .Append(R(PhysicalControl.Back, 420, 318, 54, 20, 10, 0, -26)).Append(R(PhysicalControl.Start, 526, 318, 54, 20, 10, 0, -26))
            .Append(C(PhysicalControl.Guide, 500, 392, 14, 0, 26)).Append(C(PhysicalControl.Misc1, 500, 300, 10, 0, -22)).ToArray(),
        new[] { new DiagramStick(AnalogStick.Left, 400, 500, 42), new DiagramStick(AnalogStick.Right, 600, 500, 42) }, true);

    public static readonly ControllerDiagram Generic = new("generic", "Generic controller",
        new[] { "M 182 222 L 818 222 C 898 222 940 282 940 362 L 940 520 C 940 600 880 642 800 642 L 200 642 C 120 642 60 600 60 520 L 60 362 C 60 282 102 222 182 222 Z" },
        Array.Empty<string>(),
        Inset().Concat(Dpad(232, 372)).Concat(Face(768, 372, 46, 25)).Concat(Stick(AnalogStick.Left, 392, 522, 46)).Concat(Stick(AnalogStick.Right, 608, 522, 46))
            .Append(R(PhysicalControl.Back, 418, 300, 50, 20, 10, 0, -26)).Append(R(PhysicalControl.Start, 532, 300, 50, 20, 10, 0, -26))
            .Append(C(PhysicalControl.Guide, 500, 378, 18, 0, 30)).Append(C(PhysicalControl.Misc1, 500, 440, 10, 0, 22)).Append(R(PhysicalControl.Touchpad, 440, 250, 120, 30, 8, 0, -22)).ToArray(),
        new[] { new DiagramStick(AnalogStick.Left, 392, 522, 46), new DiagramStick(AnalogStick.Right, 608, 522, 46) }, true);

    public static readonly ControllerDiagram Handheld = new("handheld", "Handheld PC",
        new[] { "M 120 222 L 880 222 C 950 222 986 272 986 342 L 986 560 C 986 630 942 662 880 662 L 120 662 C 58 662 14 630 14 560 L 14 342 C 14 272 50 222 120 222 Z" },
        new[] { "M 262 262 L 738 262 L 738 600 L 262 600 Z" },
        Inset().Concat(Dpad(140, 492, 30, 28)).Concat(Face(860, 492, 40, 21)).Concat(Stick(AnalogStick.Left, 140, 340, 40)).Concat(Stick(AnalogStick.Right, 860, 340, 40))
            .Append(C(PhysicalControl.Back, 228, 270, 13, 0, -24)).Append(C(PhysicalControl.Start, 772, 270, 13, 0, -24)).Append(C(PhysicalControl.Guide, 228, 620, 14, 0, 24)).Append(C(PhysicalControl.Misc1, 772, 620, 12, 0, 24)).ToArray(),
        new[] { new DiagramStick(AnalogStick.Left, 140, 340, 40), new DiagramStick(AnalogStick.Right, 860, 340, 40) }, true);

    public static readonly IReadOnlyList<ControllerDiagram> All = new[] { Xbox, PlayStation, Switch, Snes, Sn30Pro, Generic, Handheld };
    public static ControllerDiagram Get(string id) => All.FirstOrDefault(diagram => diagram.Id == id) ?? Generic;
}
