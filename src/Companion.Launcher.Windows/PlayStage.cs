using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Companion.Launcher.Core;

namespace Companion.Launcher.Windows;

/// <summary>
/// The Play page's stage (0.10.0): the game's key art at full strength on the right, fading into the background behind a
/// title lockup (kicker, title or logo, a short rule, the description). The play actions sit at its foot. Without key art it
/// draws a soft glow in the accent colour. It eases in once when the page opens, unless Windows has animations turned off.
/// </summary>
internal sealed class PlayStage : Panel
{
    private readonly LauncherPalette palette;
    private readonly string kicker;
    private readonly string title;
    private readonly string description;
    private readonly Image? hero;
    private readonly Image? logo;
    private readonly System.Windows.Forms.Timer clock = new() { Interval = 15 };
    private readonly DateTime opened = DateTime.UtcNow;
    private const double EntranceMilliseconds = 520;
    private float progress;
    private Bitmap? cached;
    private float cachedProgress = -1;

    /// <summary>Where the play buttons and readiness line go; laid out at the foot of the text column.</summary>
    public FlowLayoutPanel Foot { get; }

    public PlayStage(LauncherPalette palette, LauncherTheme theme, string title, string description, Image? hero)
    {
        this.palette = palette;
        this.title = title;
        this.description = description;
        this.hero = hero;
        kicker = string.IsNullOrWhiteSpace(theme.Kicker) ? "Companion" : GameText(theme.Kicker);
        logo = LoadImage(theme.Logo);
        Name = "play.stage";
        AccessibleName = title;
        AccessibleDescription = description;
        AccessibleRole = AccessibleRole.Grouping;
        BackColor = palette.Background;
        DoubleBuffered = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        Margin = Pad(0, 0, 0, 18);
        Foot = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.Transparent, Margin = Padding.Empty, Padding = Padding.Empty };
        Controls.Add(Foot);
        progress = SystemInformation.UIEffectsEnabled ? 0 : 1;
        if (progress < 1)
        {
            clock.Tick += (_, _) =>
            {
                var t = (float)Math.Clamp((DateTime.UtcNow - opened).TotalMilliseconds / EntranceMilliseconds, 0, 1);
                progress = 1 - MathF.Pow(1 - t, 3);   // ease-out cubic: quick start, soft landing
                if (t >= 1) clock.Stop();
                Invalidate();
            };
            clock.Start();
        }
    }

    /// <summary>The finished frame, for tests and screenshots that should not depend on timing.</summary>
    public void Settle() { clock.Stop(); progress = 1; Invalidate(); }

    private static Image? LoadImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            // Copy into memory so the file is not held open (the game's updater may replace it).
            using var stream = new MemoryStream(File.ReadAllBytes(path));
            using var source = Image.FromStream(stream);
            return new Bitmap(source);
        }
        catch (Exception error) when (error is OutOfMemoryException or IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The text column: the left 52% of the stage (all of it when narrow), inside a 40 px gutter.</summary>
    private Rectangle Column => new(Px(40), 0, Math.Max(Px(260), (int)(Width * (Width < Px(760) ? .86f : .52f)) - Px(40)), Height);

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        var column = Column;
        var room = FootWidth;
        Foot.MaximumSize = new Size(room, 0);
        foreach (Control child in Foot.Controls)
        {
            if (child is Label label) label.MaximumSize = new Size(column.Width, 0);
            else child.MaximumSize = new Size(room, 0);
        }
        var size = Foot.GetPreferredSize(new Size(room, 0));
        Foot.Bounds = new Rectangle(column.Left, Math.Max(TextBottom() + Px(18), Height - size.Height - Px(30)), Math.Min(room, size.Width), size.Height);
    }

    /// <summary>The buttons may run wider than the text column, over the art's faded edge.</summary>
    private int FootWidth => Math.Max(Px(260), Width - Px(80));

    /// <summary>The stage is as tall as the text needs, and never less than 56% of the visible page.</summary>
    public int PreferredHeight(int visibleHeight)
    {
        var foot = Foot.GetPreferredSize(new Size(FootWidth, 0)).Height;
        return Math.Max(Math.Max(Px(380), (int)(visibleHeight * .56f)), TextBottom() + Px(18) + foot + Px(30));
    }

    private int TextBottom()
    {
        using var graphics = CreateGraphics();
        return (int)Lockup(graphics, Column, measureOnly: true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 0 || Height <= 0) return;
        // Render once per animation step into a bitmap: children with transparent backgrounds repaint from it cheaply.
        if (cached is null || cached.Size != Size || cachedProgress != progress)
        {
            cached?.Dispose();
            cached = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(cached);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(palette.Background);
            if (hero is not null) PaintHero(g); else PaintGlow(g);
            Lockup(g, Column, measureOnly: false);
            cachedProgress = progress;
        }
        e.Graphics.DrawImageUnscaled(cached, 0, 0);
    }

    private void PaintHero(Graphics g)
    {
        // Cover the right 70% of the stage, anchored right; slide 28 px and fade in on entrance.
        var area = new RectangleF(Width * .30f, 0, Width * .70f, Height);
        var scale = Math.Max(area.Width / hero!.Width, area.Height / hero.Height);
        var size = new SizeF(hero.Width * scale, hero.Height * scale);
        var destination = new RectangleF(area.Right - size.Width + (1 - progress) * Px(28f), area.Top + (area.Height - size.Height) / 2, size.Width, size.Height);
        using (var attributes = new ImageAttributes())
        {
            attributes.SetColorMatrix(new ColorMatrix { Matrix33 = progress });
            g.SetClip(area);
            g.DrawImage(hero, Rectangle.Round(destination), 0, 0, hero.Width, hero.Height, GraphicsUnit.Pixel, attributes);
            g.ResetClip();
        }
        // The art melts into the background colour behind the title, and at the foot where the page continues.
        var fadeLeft = new RectangleF(area.Left - 2, 0, area.Width * .66f, Height);
        using (var brush = new LinearGradientBrush(new RectangleF(fadeLeft.X - 1, 0, fadeLeft.Width + 2, Height), palette.Background, Color.FromArgb(0, palette.Background), LinearGradientMode.Horizontal))
        {
            // Smooth-step from solid background to clear, so neither end of the fade shows a seam.
            brush.Blend = new Blend { Positions = new[] { 0f, .2f, .4f, .6f, .8f, 1f }, Factors = new[] { 0f, .1f, .32f, .66f, .9f, 1f } };
            brush.WrapMode = WrapMode.TileFlipX;
            g.FillRectangle(brush, fadeLeft);
        }
        var fadeFoot = new RectangleF(0, Height * .62f, Width, Height * .38f + 1);
        using (var brush = new LinearGradientBrush(fadeFoot, Color.FromArgb(0, palette.Background), palette.Background, LinearGradientMode.Vertical))
            g.FillRectangle(brush, fadeFoot);
        var fadeTop = new RectangleF(0, 0, Width, Height * .14f);
        using (var brush = new LinearGradientBrush(fadeTop, Color.FromArgb(150, palette.Background), Color.FromArgb(0, palette.Background), LinearGradientMode.Vertical))
            g.FillRectangle(brush, fadeTop);
    }

    private void PaintGlow(Graphics g)
    {
        // No key art: a soft pool of the accent colour, with a few thin orbit lines so the stage is never a flat box.
        var centre = new PointF(Width * .70f + (1 - progress) * Px(24f), Height * .5f);
        var radii = new SizeF(Width * .34f, Height * .5f);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(centre.X - radii.Width, centre.Y - radii.Height, radii.Width * 2, radii.Height * 2);
            // Opaque colours only: GDI+ darkens the centre of a path gradient that fades through transparency.
            using var brush = new PathGradientBrush(path)
            {
                CenterColor = Mix(palette.Background, palette.Accent, .34f * progress),
                SurroundColors = new[] { palette.Background },
                CenterPoint = centre
            };
            brush.SetSigmaBellShape(1f, 1f);
            g.FillPath(brush, path);
        }
        var radius = Math.Min(radii.Width, radii.Height * 1.6f);
        for (var ring = 1; ring <= 4; ring++)
        {
            var r = radius * (.18f + ring * .2f);
            using var pen = new Pen(Color.FromArgb((int)((44 - ring * 8) * progress), palette.Rule), Px(1.2f));
            g.DrawEllipse(pen, centre.X - r, centre.Y - r * .42f, r * 2, r * .84f);
        }
    }

    /// <summary>Kicker, title (or logo), rule and description down the text column. Returns the bottom of the description.</summary>
    private float Lockup(Graphics g, Rectangle column, bool measureOnly)
    {
        var lift = (1 - progress) * Px(12f);
        var alpha = (int)(255 * progress);
        var y = Px(54f) + lift;
        using (var kickerFont = LauncherPalette.Font(10, FontStyle.Bold))
        {
            var text = Spaced(kicker.ToUpperInvariant());
            if (!measureOnly) TextRendererDraw(g, text, kickerFont, new PointF(column.Left, y), Color.FromArgb(alpha, palette.Rule));
            y += kickerFont.GetHeight(g) + Px(10f);
        }
        if (logo is not null)
        {
            var scale = Math.Min(Factor, Math.Min(column.Width / (float)logo.Width, Px(150f) / logo.Height));
            var size = new SizeF(logo.Width * scale, logo.Height * scale);
            if (!measureOnly)
            {
                using var attributes = new ImageAttributes();
                attributes.SetColorMatrix(new ColorMatrix { Matrix33 = progress });
                g.DrawImage(logo, Rectangle.Round(new RectangleF(column.Left, y, size.Width, size.Height)), 0, 0, logo.Width, logo.Height, GraphicsUnit.Pixel, attributes);
            }
            y += size.Height + Px(18f);
        }
        else
        {
            var titleSize = column.Width < Px(420) ? 30f : title.Length > 26 ? 34f : 42f;
            using var titleFont = palette.Display(titleSize);
            var box = g.MeasureString(title, titleFont, column.Width, StringFormat.GenericTypographic);
            if (!measureOnly)
            {
                using var brush = new SolidBrush(Color.FromArgb(alpha, palette.Title));
                g.DrawString(title, titleFont, brush, new RectangleF(column.Left, y, column.Width, box.Height + Px(8f)), StringFormat.GenericTypographic);
            }
            y += box.Height + Px(18f);
        }
        if (!measureOnly)
        {
            using var rule = new SolidBrush(Color.FromArgb(alpha, palette.Rule));
            g.FillRectangle(rule, column.Left, y, Px(56f) * progress, Px(3f));
        }
        y += Px(21f);
        if (!string.IsNullOrWhiteSpace(description))
        {
            using var body = LauncherPalette.Font(11.5f);
            var box = g.MeasureString(description, body, Math.Min(column.Width, Px(560)));
            if (!measureOnly)
            {
                using var brush = new SolidBrush(Color.FromArgb(alpha, palette.Muted));
                g.DrawString(description, body, brush, new RectangleF(column.Left, y, Math.Min(column.Width, Px(560)), box.Height + Px(4f)));
            }
            y += box.Height;
        }
        return y - lift;
    }

    private static Color Mix(Color from, Color to, float amount) => Color.FromArgb(
        (int)(from.R + (to.R - from.R) * amount), (int)(from.G + (to.G - from.G) * amount), (int)(from.B + (to.B - from.B) * amount));

    private static void TextRendererDraw(Graphics g, string text, Font font, PointF at, Color color)
    {
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, at);
    }

    /// <summary>Letter-spaced small caps for the kicker (thin spaces between letters).</summary>
    private static string Spaced(string text) => string.Join("\u2009", text.ToCharArray());

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            clock.Dispose();
            cached?.Dispose();
            logo?.Dispose();
        }
        base.Dispose(disposing);
    }
}
