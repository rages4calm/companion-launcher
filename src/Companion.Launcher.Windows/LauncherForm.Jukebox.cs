using System.Drawing.Drawing2D;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.Music;

namespace Companion.Launcher.Windows;

/// <summary>
/// The Jukebox page (0.13.0): the game's own music, played live from the player's own game data by the game's
/// <c>--jukebox</c> mode (see <see cref="IJukeboxGame"/>), streamed through SDL3, never written to disk. Music keeps playing
/// while the player looks at other pages; Play (the game) and closing the launcher stop it.
/// </summary>
public sealed partial class LauncherForm
{
    private IPcmStreamOutput? musicOutput;
    private bool musicOutputGiven;
    private JukeboxPlayer? jukebox;
    private JukeboxDeck? jukeboxDeck;
    private readonly System.Windows.Forms.Timer jukeboxTimer = new() { Interval = 50 };

    /// <summary>Plays the jukebox through <paramref name="output"/> instead of SDL3 (tests; a host with its own audio).</summary>
    public void UseMusicOutput(IPcmStreamOutput output)
    {
        jukebox?.Dispose();
        jukebox = null;
        musicOutput = output;
        musicOutputGiven = true;
    }

    /// <summary>The jukebox, once the page has been opened (tests read its state).</summary>
    public JukeboxPlayer? Jukebox => jukebox;

    private IJukeboxGame? JukeboxGame => controller.Adapter is IJukeboxGame game && game.JukeboxTracks.Count > 0 ? game : null;

    private JukeboxPlayer? EnsureJukebox()
    {
        if (jukebox is not null || JukeboxGame is not { } game) return jukebox;
        if (musicOutput is null && !musicOutputGiven && Environment.GetEnvironmentVariable(SilentVariable) != "1")
        {
            var sdl = new Sdl3PcmStreamOutput(SdlSearchFolders());
            if (sdl.Available) musicOutput = sdl; else sdl.Dispose();
        }
        if (musicOutput is null) return null;
        jukebox = new JukeboxPlayer(game, controller.Profile, musicOutput)
        {
            Mode = Enum.TryParse<JukeboxMode>(preferences.JukeboxMode, out var mode) ? mode : JukeboxMode.InOrder,
            Volume = preferences.JukeboxVolume,
        };
        jukebox.Changed += () => { if (IsHandleCreated && !IsDisposed) BeginInvoke(JukeboxChanged); };
        jukeboxTimer.Tick -= JukeboxTick;
        jukeboxTimer.Tick += JukeboxTick;
        jukeboxTimer.Start();
        return jukebox;
    }

    private IEnumerable<string> SdlSearchFolders()
    {
        var folders = new List<string>();
        try
        {
            var plan = controller.BuildLaunchPlan(false);
            if (Path.GetDirectoryName(plan.Executable) is { Length: > 0 } folder) folders.Add(folder);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or ArgumentException) { }
        return folders;
    }

    private void JukeboxChanged()
    {
        if (currentPage == "jukebox") RefreshJukeboxPage();
        if (jukebox?.State == JukeboxState.Failed && jukebox.Problem is { } problem) Notify(problem, true);
    }

    private void JukeboxTick(object? sender, EventArgs e)
    {
        if (jukeboxDeck is { IsDisposed: false } deck && jukebox is { } player) deck.Feed(player);
        if (jukebox is null || jukebox.State is JukeboxState.Stopped or JukeboxState.Failed) { if (currentPage != "jukebox") jukeboxTimer.Stop(); }
    }

    private void StopJukebox()
    {
        if (jukebox is { State: not JukeboxState.Stopped }) jukebox.Stop();
    }

    private void SaveJukeboxChoices()
    {
        if (jukebox is null) return;
        preferences = preferences with { JukeboxMode = jukebox.Mode.ToString(), JukeboxVolume = jukebox.Volume };
        if (rememberPlacement) preferences.Save(PreferencesFolder);
    }

    private void BuildJukeboxPage()
    {
        var game = JukeboxGame!;
        Heading(Tr("Jukebox"), Tr("The game's own music, played live from your game files. Nothing is saved to disk."));
        var player = EnsureJukebox();
        if (game.JukeboxProcess(controller.Profile) is null)
        {
            page.Controls.Add(palette.Label(game.JukeboxUnavailableReason(controller.Profile) ?? Tr("The jukebox cannot play yet."), 11, palette.Muted));
            return;
        }
        if (player is null)
        {
            page.Controls.Add(palette.Label(Tr("Playing music here needs SDL3, which the game ships beside its executable. It was not found, or no sound device opened."), 11, palette.Muted));
            return;
        }
        jukeboxDeck = new JukeboxDeck(palette) { Name = "jukebox.deck", Height = Px(150), Margin = Pad(0, 0, 0, 12) };
        page.Controls.Add(jukeboxDeck);

        var actions = Actions();
        var play = palette.Button(Tr("Play", "music"), () => TogglePlay(game), primary: true, width: 130);
        play.Name = "jukebox.play";
        var previous = palette.Button(Tr("Previous"), () => Skip(game, -1), width: 120);
        previous.Name = "jukebox.previous";
        var next = palette.Button(Tr("Next"), () => Skip(game, 1), width: 110);
        next.Name = "jukebox.next";
        var mode = new ComboBox { Name = "jukebox.mode", Width = Px(150), Margin = Pad(6, 12, 12, 8), AccessibleName = Tr("Play order") };
        ConfigureChoice(mode);
        string[] labels = [Tr("Play one"), Tr("In order"), Tr("Repeat"), Tr("Shuffle")];
        foreach (var label in labels) mode.Items.Add(label);
        mode.SelectedIndex = (int)player.Mode;
        mode.SelectedIndexChanged += (_, _) => { player.Mode = (JukeboxMode)mode.SelectedIndex; SaveJukeboxChoices(); };
        var volume = new TrackBar { Name = "jukebox.volume", Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, Width = Px(170), Value = (int)Math.Round(player.Volume * 100), Margin = Pad(6, 10, 0, 0), AccessibleName = Tr("Music volume"), BackColor = palette.Background };
        volume.ValueChanged += (_, _) => { player.Volume = volume.Value / 100.0; SaveJukeboxChoices(); };
        actions.Controls.Add(play);
        actions.Controls.Add(previous);
        actions.Controls.Add(next);
        actions.Controls.Add(mode);
        var volumeLabel = palette.Label(Tr("Volume"), 10, palette.Muted);
        volumeLabel.Margin = Pad(6, 16, 0, 0);
        actions.Controls.Add(volumeLabel);
        actions.Controls.Add(volume);

        foreach (var track in game.JukeboxTracks)
        {
            var row = palette.Button("", () =>
            {
                if (player.Current?.Number == track.Number && player.State is JukeboxState.Playing or JukeboxState.Fading or JukeboxState.Starting) player.Stop();
                else player.Play(track);
            }, width: 400);
            row.Name = "jukebox.track:" + track.Number;
            row.Text = $"{track.Number,3}    {GameText(track.Title)}" + (track.Scene.Length > 0 ? "   ·   " + GameText(track.Scene) : "");
            row.TextAlign = ContentAlignment.MiddleLeft;
            row.Padding = Pad(18, 0, 12, 0);
            row.Height = Px(38);
            row.Margin = Pad(0, 0, 0, 4);
            row.AccessibleName = TrF($"Play {GameText(track.Title)}");
            page.Controls.Add(row);
        }
        RefreshJukeboxPage();
        jukeboxTimer.Start();
    }

    private void TogglePlay(IJukeboxGame game)
    {
        if (jukebox is not { } player) return;
        if (player.State is JukeboxState.Playing or JukeboxState.Fading or JukeboxState.Starting) player.Stop();
        else player.Play(player.Current ?? (player.Mode == JukeboxMode.Shuffle ? player.NextTrack(null)! : game.JukeboxTracks[0]));
    }

    private void Skip(IJukeboxGame game, int step)
    {
        if (jukebox is not { } player) return;
        var tracks = game.JukeboxTracks;
        var index = player.Current is { } current ? tracks.ToList().FindIndex(track => track.Number == current.Number) : -1;
        var target = player.Mode == JukeboxMode.Shuffle && step > 0 ? player.NextTrack(player.Current)! : tracks[((index < 0 ? 0 : index + step) % tracks.Count + tracks.Count) % tracks.Count];
        player.Play(target);
    }

    private void RefreshJukeboxPage()
    {
        if (jukebox is not { } player) return;
        var playing = player.State is JukeboxState.Playing or JukeboxState.Fading or JukeboxState.Starting;
        if (page.Controls.Find("jukebox.play", true).FirstOrDefault() is Button play) play.Text = playing ? Tr("Stop") : Tr("Play", "music");
        foreach (var row in page.Controls.OfType<Button>().Where(button => button.Name.StartsWith("jukebox.track:", StringComparison.Ordinal)))
        {
            var on = playing && player.Current is { } current && row.Name == "jukebox.track:" + current.Number;
            row.BackColor = on ? palette.Accent : palette.Surface;
            row.ForeColor = on ? palette.Rail : palette.Text;
            row.FlatAppearance.BorderColor = on ? palette.Accent : palette.Line;
        }
        jukeboxDeck?.Feed(player);
    }

    private void DisposeJukebox()
    {
        jukeboxTimer.Stop();
        jukeboxTimer.Dispose();
        jukebox?.Dispose();
        jukebox = null;
        if (!musicOutputGiven) musicOutput?.Dispose();
    }
}

/// <summary>
/// "Now playing": the track in the display face, its number and time, and a meter of the music's real loudness over the
/// last few seconds, scrolling right to left, drawn in the theme's rule colour.
/// </summary>
public sealed class JukeboxDeck : Control
{
    private readonly LauncherPalette palette;
    private readonly float[] history = new float[96];
    private int head;
    private string title = Tr("Nothing playing"), detail = Tr("Choose a track below, or press Play.");
    private bool live;

    internal JukeboxDeck(LauncherPalette palette)
    {
        this.palette = palette;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AccessibleRole = AccessibleRole.StaticText;
    }

    public string Title => title;
    public string Detail => detail;

    public void Feed(JukeboxPlayer player)
    {
        live = player.State is JukeboxState.Playing or JukeboxState.Fading;
        title = player.Current?.Title ?? Tr("Nothing playing");
        var time = player.Position;
        detail = player.State switch
        {
            JukeboxState.Starting => TrF($"Track {player.Current?.Number} · starting…"),
            JukeboxState.Playing or JukeboxState.Fading => TrF($"Track {player.Current?.Number} · {(int)time.TotalMinutes}:{time.Seconds:00}{(player.State == JukeboxState.Fading ? Tr(" · fading out") : "")}"),
            JukeboxState.Failed => player.Problem ?? Tr("The jukebox stopped."),
            _ => player.Current is null ? Tr("Choose a track below, or press Play.") : TrF($"Track {player.Current.Number} · stopped"),
        };
        history[head] = (float)player.Level;
        head = (head + 1) % history.Length;
        AccessibleName = title + ". " + detail;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? palette.Background);
        var card = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = LauncherPalette.Rounded(card, Px(8)))
        using (var fill = new SolidBrush(palette.Surface))
            g.FillPath(fill, path);
        var meterWidth = Width < Px(760) ? Width / 3 : Math.Min(Px(360), Width / 2);   // on a narrow window the title comes first
        var words = new Rectangle(Px(22), Px(18), Width - meterWidth - Px(56), Height - Px(36));
        TextRenderer.DrawText(g, live ? Tr("NOW PLAYING") : Tr("JUKEBOX"), LauncherPalette.Font(9, FontStyle.Bold), new Point(words.X, words.Y), palette.Rule, TextFormatFlags.NoPrefix);
        using (var display = palette.Display(22))
            TextRenderer.DrawText(g, title, display, new Rectangle(words.X, words.Y + Px(22), words.Width, Px(44)), palette.Title, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, detail, LauncherPalette.Font(11), new Rectangle(words.X, words.Y + Px(72), words.Width, Px(40)), palette.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);

        // The meter: one bar per 50 ms tick, newest on the right, mirrored about the middle like a waveform.
        var meter = new Rectangle(Width - meterWidth - Px(22), Px(22), meterWidth, Height - Px(44));
        var bars = history.Length;
        var step = meter.Width / (float)bars;
        var mid = meter.Top + meter.Height / 2f;
        using var bar = new SolidBrush(palette.Rule);
        using var faint = new SolidBrush(Color.FromArgb(60, palette.Muted));
        for (var i = 0; i < bars; i++)
        {
            var value = history[(head + i) % bars];
            var h = Math.Max(2f, (float)Math.Sqrt(value) * meter.Height * .92f);
            var x = meter.Left + i * step;
            var age = i / (float)bars;
            using var tint = new SolidBrush(Color.FromArgb((int)(70 + 185 * age), palette.Rule));
            g.FillRectangle(value > 0.001f ? tint : faint, x, mid - h / 2, Math.Max(1.5f, step - 1.5f), h);
        }
    }
}
