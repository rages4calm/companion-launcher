using System.Text;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Companion.Launcher.Core;

namespace Companion.Launcher.Avalonia;

/// <summary>
/// 0.10.0 branding: the Play page's stage (key art fading into the background behind a title lockup), the theme's display
/// face, title and rule colours, and the sidebar's page links. Same design as the Windows shell.
/// </summary>
public sealed partial class CompanionView
{
    /// <summary>Turns off entrance motion (tests, or hosts that honour a reduced-motion setting).</summary>
    public static bool ReduceMotion { get; set; }

    IBrush titleBrush = Brushes.White, ruleBrush = Brushes.White;
    FontFamily? displayFamily;
    Bitmap? heroArt, logoArt;
    bool brandingLoaded;

    void LoadBranding()
    {
        if (brandingLoaded) return;
        brandingLoaded = true;
        var theme = controller.Definition.Theme;
        titleBrush = theme.TitleColor is { } title ? Brush(title, theme.Text) : foreground;
        ruleBrush = theme.RuleColor is { } rule ? Brush(rule, theme.Accent) : accent;
        displayFamily = LoadFamily(theme.DisplayFont);
        heroArt = LoadBitmap(theme.HeroImage ?? theme.BackgroundImage);
        logoArt = LoadBitmap(theme.Logo);
    }

    static Bitmap? LoadBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try { using var stream = File.OpenRead(path); return new Bitmap(stream); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>A font file's family, addressed by its file URI and the family name read from the file's name table.</summary>
    internal static FontFamily? LoadFamily(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (FontFamilyName(bytes) is null) return null;
            lock (fontCollections)
            {
                // Avalonia resolves families through font collections; a game's font file becomes a one-file collection.
                var full = Path.GetFullPath(path);
                if (!fontCollections.TryGetValue(full, out var known))
                {
                    var key = new Uri("fonts:companion-display-" + fontCollections.Count, UriKind.Absolute);
                    var collection = new FileFontCollection(key);
                    if (collection.Add(bytes) is not { } family) return null;
                    FontManager.Current.AddFontCollection(collection);
                    known = fontCollections[full] = (key, family);
                }
                return new FontFamily(known.Key.AbsoluteUri + "#" + known.Name);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or UriFormatException or InvalidOperationException) { return null; }
    }

    static readonly Dictionary<string, (Uri Key, string Name)> fontCollections = new(StringComparer.OrdinalIgnoreCase);

    sealed class FileFontCollection(Uri key) : global::Avalonia.Media.Fonts.FontCollectionBase
    {
        public override Uri Key => key;
        /// <summary>Adds the face; returns the family name Avalonia files it under, or null when the file is not a usable font.</summary>
        public string? Add(byte[] font) => TryAddGlyphTypeface(new MemoryStream(font, writable: false), out var face) ? face.FamilyName : null;
    }

    /// <summary>The family name (name ID 16, else 1) from a TrueType/OpenType file, preferring the Windows English record.</summary>
    internal static string? FontFamilyName(byte[] font)
    {
        static int U16(byte[] b, int at) => at + 1 < b.Length ? b[at] << 8 | b[at + 1] : -1;
        static long U32(byte[] b, int at) => at + 3 < b.Length ? (long)b[at] << 24 | (long)b[at + 1] << 16 | (long)b[at + 2] << 8 | b[at + 3] : -1;
        var tables = U16(font, 4);
        for (var i = 0; i < tables; i++)
        {
            var record = 12 + i * 16;
            if (record + 16 > font.Length) return null;
            if (Encoding.ASCII.GetString(font, record, 4) != "name") continue;
            var table = (int)U32(font, record + 8);
            var count = U16(font, table + 2);
            var strings = table + U16(font, table + 4);
            string? best = null;
            var bestScore = -1;
            for (var n = 0; n < count; n++)
            {
                var entry = table + 6 + n * 12;
                int platform = U16(font, entry), language = U16(font, entry + 4), id = U16(font, entry + 6), length = U16(font, entry + 8), offset = U16(font, entry + 10);
                if ((id != 1 && id != 16) || strings + offset + length > font.Length || length <= 0) continue;
                var text = platform is 0 or 3 ? Encoding.BigEndianUnicode.GetString(font, strings + offset, length) : Encoding.Latin1.GetString(font, strings + offset, length);
                var score = (id == 16 ? 4 : 0) + (platform == 3 ? 2 : 0) + (language is 0x409 or 0 ? 1 : 0);
                if (score > bestScore) { best = text; bestScore = score; }
            }
            return string.IsNullOrWhiteSpace(best) ? null : best.Trim();
        }
        return null;
    }

    TextBlock Display(string value, double size, IBrush? color = null)
    {
        var block = Text(value, size, color ?? titleBrush);
        block.FontWeight = FontWeight.Bold;
        if (displayFamily is not null) block.FontFamily = displayFamily;
        return block;
    }

    /// <summary>The stage: art on the right fading into the background, the lockup on the left, the play actions at its foot.</summary>
    Control BuildStage(Readiness? readiness, StackPanel foot)
    {
        var theme = controller.Definition.Theme;
        var stage = new Grid { Name = "play.stage", MinHeight = 400, ClipToBounds = true, Margin = new Thickness(-20, -20, -20, 8) };
        var backgroundColour = ((ISolidColorBrush)background).Color;
        // Fade to the background colour made clear, not to Transparent (clear white), which would blend through grey.
        var clear = Color.FromArgb(0, backgroundColour.R, backgroundColour.G, backgroundColour.B);
        Control art;
        if (heroArt is not null)
        {
            var picture = new Image { Source = heroArt, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var holder = new Grid { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Right };
            holder.Children.Add(picture);
            holder.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(backgroundColour, 0), new GradientStop(Color.FromArgb(150, backgroundColour.R, backgroundColour.G, backgroundColour.B), .28), new GradientStop(clear, .62) }
                }
            });
            holder.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, .62, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(clear, 0), new GradientStop(backgroundColour, 1) }
                }
            });
            holder.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, .14, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.FromArgb(150, backgroundColour.R, backgroundColour.G, backgroundColour.B), 0), new GradientStop(clear, 1) }
                }
            });
            stage.SizeChanged += (_, args) => holder.Width = Math.Max(0, args.NewSize.Width * .7);
            art = holder;
        }
        else
        {
            var glow = ((ISolidColorBrush)accent).Color;
            art = new Border
            {
                Background = new RadialGradientBrush
                {
                    Center = new RelativePoint(.72, .5, RelativeUnit.Relative), GradientOrigin = new RelativePoint(.72, .5, RelativeUnit.Relative),
                    RadiusX = new RelativeScalar(.36, RelativeUnit.Relative), RadiusY = new RelativeScalar(.5, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.FromArgb(92, glow.R, glow.G, glow.B), 0), new GradientStop(Color.FromArgb(0, glow.R, glow.G, glow.B), 1) }
                }
            };
        }
        art.Name = "play.art";
        stage.Children.Add(art);

        var lockup = new StackPanel { Spacing = 10, Margin = new Thickness(40, 48, 40, 32), MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
        var kicker = Text(string.Join("\u2009", (string.IsNullOrWhiteSpace(theme.Kicker) ? "Companion" : GameText(theme.Kicker)).ToUpperInvariant().ToCharArray()), 12, ruleBrush);
        kicker.FontWeight = FontWeight.Bold;
        lockup.Children.Add(kicker);
        Image? logo = null;
        TextBlock? title = null;
        if (logoArt is not null) lockup.Children.Add(logo = new Image { Name = "play.logo", Source = logoArt, MaxHeight = 150, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform });
        else
        {
            title = Display(controller.Definition.Title, controller.Definition.Title.Length > 26 ? 34 : 42);
            title.Name = "play.title";
            lockup.Children.Add(title);
        }
        var rule = new Border { Width = 56, Height = 3, Background = ruleBrush, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 6) };
        lockup.Children.Add(rule);
        TextBlock? description = null;
        if (!string.IsNullOrWhiteSpace(controller.Definition.Description)) lockup.Children.Add(description = Text(controller.Definition.Description, 15, muted));
        lockup.Children.Add(foot);
        stage.Children.Add(lockup);

        // On a short screen the logo gives way until the status line and Play fit above the fold. The kicker, rule and
        // description go, and so does the profile's name, which the box above the stage shows anyway.
        var profileName = foot.Children.FirstOrDefault(child => child.Name == "play.profile");
        fitStage = () =>
        {
            var low = Short;
            kicker.IsVisible = rule.IsVisible = !low;
            if (description is not null) description.IsVisible = !low;
            if (profileName is not null) profileName.IsVisible = !low;
            lockup.Margin = low ? new Thickness(40, 12, 40, 8) : new Thickness(40, 48, 40, 32);
            lockup.VerticalAlignment = low ? VerticalAlignment.Center : VerticalAlignment.Stretch;
            foot.Margin = new Thickness(0, low ? 0 : 14, 0, 0);
            var room = pageScroll.Bounds.Height;
            stage.MinHeight = low ? Math.Min(400, room) : 400;
            if (title is not null) title.FontSize = low ? 26 : controller.Definition.Title.Length > 26 ? 34 : 42;
            if (logo is not null) logo.MaxHeight = low ? Math.Clamp(room - lockup.Margin.Top - lockup.Margin.Bottom - lockup.Spacing - foot.Bounds.Height, 32, 150) : 150;
        };
        foot.SizeChanged += (_, _) => { if (stage.IsAttachedToVisualTree()) fitStage?.Invoke(); };

        if (!ReduceMotion)
        {
            // One entrance: the art drifts in from the right and the lockup rises, then nothing moves.
            art.Opacity = 0; lockup.Opacity = 0;
            art.RenderTransform = new TranslateTransform(28, 0);
            lockup.RenderTransform = new TranslateTransform(0, 12);
            var ease = new CubicEaseOut();
            art.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(620), Easing = ease }, new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(620), Easing = ease } };
            lockup.Transitions = new Transitions { new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(480), Easing = ease }, new TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(480), Easing = ease } };
            stage.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                art.Opacity = 1; lockup.Opacity = 1;
                art.RenderTransform = new TranslateTransform(0, 0);
                lockup.RenderTransform = new TranslateTransform(0, 0);
            }, DispatcherPriority.Background);
        }
        return stage;
    }

    /// <summary>A sidebar page link: left-aligned, no box; the current page gets a lifted band and a bar in the rule colour.</summary>
    Button RailLink(string text, string name, Action click)
    {
        var button = Button(text, name, click);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0);
        button.MinHeight = 40;
        button.Padding = new Thickness(18, 8);
        button.CornerRadius = new CornerRadius(0);
        button.FontWeight = FontWeight.SemiBold;
        return button;
    }

    void MarkRail(string id)
    {
        foreach (var button in rail.Children.OfType<Button>().Where(button => button.Name?.StartsWith("nav:", StringComparison.Ordinal) == true))
        {
            var selected = button.Name == "nav:" + id;
            button.Background = selected ? surface : Brushes.Transparent;
            button.Foreground = selected ? titleBrush : muted;
            button.BorderBrush = selected ? ruleBrush : Brushes.Transparent;
            button.BorderThickness = new Thickness(3, 0, 0, 0);
        }
    }
}
