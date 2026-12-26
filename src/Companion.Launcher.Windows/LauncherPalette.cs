using Companion.Launcher.Core;

namespace Companion.Launcher.Windows;

internal sealed class LauncherPalette
{
    public Color Background { get; }
    public Color Surface { get; }
    public Color Accent { get; }
    public Color Text { get; }
    public Color Muted { get; }
    public Color Rail { get; }
    public Color Line { get; }
    public Color Title { get; }
    public Color Rule { get; }
    /// <summary>The theme's display face (stage title, headings), or null for Segoe UI.</summary>
    public FontFamily? DisplayFamily { get; }
    public Color Error { get; } = Color.FromArgb(255, 166, 162);
    public Color Success { get; } = Color.FromArgb(158, 219, 179);

    public LauncherPalette(LauncherTheme theme)
    {
        Background = Parse(theme.Background, "#1A182A");
        Surface = Parse(theme.Surface, "#2A263E");
        Accent = Parse(theme.Accent, "#FAD870");
        Text = Parse(theme.Text, "#F7F3FF");
        Muted = Parse(theme.Muted, "#C2B6D8");
        Rail = Blend(Background, Color.Black, .3f);
        Line = Blend(Surface, Muted, .25f);
        Title = Parse(theme.TitleColor, ToHex(Text));
        Rule = Parse(theme.RuleColor, ToHex(Accent));
        DisplayFamily = LoadFamily(theme.DisplayFont);
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    // A private font collection must outlive every Font made from it, so loaded faces are kept for the process.
    private static readonly Dictionary<string, FontFamily?> loadedFamilies = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Drawing.Text.PrivateFontCollection fontFiles = new();

    private static FontFamily? LoadFamily(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        lock (loadedFamilies)
        {
            if (loadedFamilies.TryGetValue(path, out var known)) return known;
            FontFamily? family = null;
            try
            {
                var before = fontFiles.Families.Length;
                fontFiles.AddFontFile(path);
                family = fontFiles.Families.Length > before ? fontFiles.Families[^1] : fontFiles.Families.FirstOrDefault();
            }
            catch (Exception error) when (error is FileNotFoundException or ArgumentException or System.Runtime.InteropServices.ExternalException) { family = null; }
            loadedFamilies[path] = family;
            return family;
        }
    }

    /// <summary>The display face at a size, falling back to Segoe UI (bold) when the theme has none or lacks the style.</summary>
    public Font Display(float size, FontStyle style = FontStyle.Bold)
    {
        if (DisplayFamily is { } family)
        {
            foreach (var candidate in new[] { style, FontStyle.Regular, FontStyle.Bold })
                if (family.IsStyleAvailable(candidate)) return new Font(family, size * FontFactor, candidate);
        }
        return Font(size, style);
    }

    private static Color Parse(string? value, string fallback)
    {
        try { return ColorTranslator.FromHtml(string.IsNullOrWhiteSpace(value) ? fallback : value); }
        catch (ArgumentException) { return ColorTranslator.FromHtml(fallback); }
    }

    public static Font Font(float size = 11, FontStyle style = FontStyle.Regular) => new("Segoe UI", size * FontFactor, style);

    /// <summary>How tall a label is when it wraps at this width: its own answer, since a plain text measure can come out a line short.</summary>
    public static int HeightOf(Label label, int width) => label.GetPreferredSize(new Size(width, 0)).Height;

    public Label Label(string text, float size = 11, Color? color = null) => new()
    {
        Text = text,
        AutoSize = true,
        Font = Font(size),
        ForeColor = color ?? Text,
        Margin = Pad(0, 0, 0, 8),
        UseMnemonic = false
    };

    public Button Button(string text, Action action, bool primary = false, int width = 170)
    {
        var button = new CompanionButton
        {
            Text = text,
            Size = new Size(Px(width), Px(44)),
            Margin = Pad(0, 4, 12, 8),
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Surface,
            ForeColor = primary ? Rail : Text,
            Font = Font(11, FontStyle.Bold),
            Cursor = Cursors.Hand,
            UseMnemonic = false,
            DisabledText = Muted,
            DisabledBackground = Surface,
            DisabledBorder = Line
        };
        button.FlatAppearance.BorderColor = primary ? Accent : Line;
        button.FlatAppearance.MouseOverBackColor = Blend(button.BackColor, Text, .12f);
        button.Click += (_, _) => { Sound?.Invoke(UiSound.Accept); action(); };
        // A longer word (a translation, another game's names) widens the button instead of ending in "…".
        button.Width = Math.Max(button.Width, TextRenderer.MeasureText(text, button.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + Px(16));
        return button;
    }

    /// <summary>Gives a button new words (another language), as wide as they need and at least <paramref name="width"/>.</summary>
    public void Relabel(Button button, string text, int width)
    {
        button.Text = text;
        button.Width = Math.Max(Px(width), TextRenderer.MeasureText(text, button.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + Px(16));
    }

    /// <summary>Plays an interface sound (set by the form; buttons made here play Accept when pressed).</summary>
    public Action<UiSound>? Sound { get; set; }

    /// <summary>A rectangle with rounded corners, for keys, rings and cards.</summary>
    public static System.Drawing.Drawing2D.GraphicsPath Rounded(Rectangle box, int radius)
    {
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        var d = Math.Max(1, Math.Min(radius * 2, Math.Min(box.Width, box.Height)));
        path.AddArc(box.X, box.Y, d, d, 180, 90);
        path.AddArc(box.Right - d, box.Y, d, d, 270, 90);
        path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
        path.AddArc(box.X, box.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Color Blend(Color source, Color target, float amount) => Color.FromArgb(
        (int)(source.R + (target.R - source.R) * amount),
        (int)(source.G + (target.G - source.G) * amount),
        (int)(source.B + (target.B - source.B) * amount));
}

internal sealed class CompanionButton : Button
{
    public Color DisabledText { get; init; }
    public Color DisabledBackground { get; init; }
    public Color DisabledBorder { get; init; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var hover = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
        e.Graphics.Clear(!Enabled ? DisabledBackground : hover ? FlatAppearance.MouseOverBackColor : BackColor);
        using var pen = new Pen(Enabled ? FlatAppearance.BorderColor : DisabledBorder);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        var left = TextAlign is ContentAlignment.MiddleLeft or ContentAlignment.TopLeft or ContentAlignment.BottomLeft;
        var area = new Rectangle(Padding.Left, 0, Math.Max(0, Width - Padding.Horizontal), Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, left ? area : ClientRectangle,
            Enabled ? ForeColor : DisabledText,
            (left ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter) | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(Px(4), Px(4), Width - Px(8), Height - Px(8)), ForeColor, BackColor);
    }
}

/// <summary>
/// A sidebar page link (0.10.0): left-aligned, no box; the current page gets a lifted band and a bar in the rule colour.
/// </summary>
internal sealed class RailButton : Button
{
    private readonly LauncherPalette palette;
    /// <summary>The space beside the text, in design pixels.</summary>
    public const int TextLeft = 18, TextRight = 6;
    public static int WidthFor(Button link) => TextRenderer.MeasureText(link.Text, link.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + Px(TextLeft + TextRight);
    private bool selected;
    private bool hover;

    public RailButton(LauncherPalette palette, string text)
    {
        this.palette = palette;
        Text = text;
        AccessibleName = text;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        UseMnemonic = false;
        Font = LauncherPalette.Font(11, FontStyle.Bold);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
    }

    public bool Selected
    {
        get => selected;
        set { if (selected == value && AccessibleDescription == (value ? Tr("Current page") : null)) return; selected = value; AccessibleDescription = value ? Tr("Current page") : null; Invalidate(); }
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(palette.Rail);
        if (selected || hover)
        {
            using var band = new SolidBrush(Mix(palette.Rail, palette.Surface, selected ? .85f : .45f));
            g.FillRectangle(band, 0, 0, Width, Height);
        }
        if (selected)
        {
            using var bar = new SolidBrush(palette.Rule);
            g.FillRectangle(bar, 0, Px(8), Px(3), Height - Px(16));
        }
        var colour = !Enabled ? Mix(palette.Rail, palette.Muted, .5f) : selected ? palette.Title : hover ? palette.Text : palette.Muted;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(Px(TextLeft), 0, Width - Px(TextLeft + TextRight), Height), colour,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (PadFocus && Focused)
        {
            // Driven with a controller: a solid rule-coloured edge on the right says "you are here" from the couch.
            using var pen = new Pen(palette.Rule, 2f);
            g.DrawRectangle(pen, 1, 1, Width - 3, Height - 3);
        }
        else if (Focused && ShowFocusCues)
        {
            using var pen = new Pen(Color.FromArgb(160, palette.Rule)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
            g.DrawRectangle(pen, 1, 1, Width - 3, Height - 3);
        }
    }

    /// <summary>True while a controller drives the launcher: focus is drawn solid, not as a keyboard's dotted box.</summary>
    public bool PadFocus { get; set; }

    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    private static Color Mix(Color from, Color to, float amount) => Color.FromArgb(
        (int)(from.R + (to.R - from.R) * amount), (int)(from.G + (to.G - from.G) * amount), (int)(from.B + (to.B - from.B) * amount));
}