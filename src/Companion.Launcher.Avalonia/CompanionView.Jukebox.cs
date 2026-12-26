using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Launcher.Music;

namespace Companion.Launcher.Avalonia;

/// <summary>
/// The Jukebox page (0.13.0): the game's own music, played live from the player's own game data by the game's
/// <c>--jukebox</c> mode (see <see cref="IJukeboxGame"/>), streamed through SDL3, never written to disk. Music keeps playing
/// while the player looks at other pages; Play (the game) and closing the launcher stop it.
/// </summary>
public sealed partial class CompanionView
{
    IPcmStreamOutput? musicOutput;
    bool musicOutputGiven;
    JukeboxPlayer? jukebox;
    JukeboxMeter? jukeboxMeter;
    TextBlock? jukeboxTitle, jukeboxDetail;
    DispatcherTimer? jukeboxTimer;

    /// <summary>Plays the jukebox through <paramref name="output"/> instead of SDL3 (tests; a host with its own audio).</summary>
    public void UseMusicOutput(IPcmStreamOutput output)
    {
        jukebox?.Dispose();
        jukebox = null;
        musicOutput = output;
        musicOutputGiven = true;
    }

    /// <summary>The jukebox, once its page has been opened (tests read its state).</summary>
    public JukeboxPlayer? Jukebox => jukebox;

    IJukeboxGame? JukeboxGame => controller.Adapter is IJukeboxGame game && game.JukeboxTracks.Count > 0 ? game : null;

    JukeboxPlayer? EnsureJukebox()
    {
        if (jukebox is not null || JukeboxGame is not { } game) return jukebox;
        if (musicOutput is null && !musicOutputGiven && !silent && !OperatingSystem.IsAndroid())
        {
            var folders = new List<string>((controller.Adapter as IControllerAwareGame)?.Sdl3SearchDirectories ?? Array.Empty<string>());
            try { if (Path.GetDirectoryName(controller.BuildLaunchPlan(false).Executable) is { Length: > 0 } folder) folders.Add(folder); }
            catch (Exception error) when (error is InvalidOperationException or IOException or ArgumentException) { }
            var sdl = new Sdl3PcmStreamOutput(folders);
            if (sdl.Available) musicOutput = sdl; else sdl.Dispose();
        }
        if (musicOutput is null) return null;
        jukebox = new JukeboxPlayer(game, controller.Profile, musicOutput)
        {
            Mode = Enum.TryParse<JukeboxMode>(preferences.JukeboxMode, out var mode) ? mode : JukeboxMode.InOrder,
            Volume = preferences.JukeboxVolume,
        };
        jukebox.Changed += () => Dispatcher.UIThread.Post(JukeboxChanged);
        jukeboxTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => JukeboxTick());
        jukeboxTimer.Start();
        return jukebox;
    }

    void JukeboxChanged()
    {
        if (current == "jukebox") RefreshJukebox();
        if (jukebox?.State == JukeboxState.Failed && jukebox.Problem is { } problem) Notify(problem, true);
    }

    void JukeboxTick()
    {
        if (jukebox is not { } player) return;
        jukeboxMeter?.Push(player.Level);
        if (current == "jukebox") ShowNowPlaying(player);
        else if (player.State is JukeboxState.Stopped or JukeboxState.Failed) jukeboxTimer?.Stop();
    }

    void StopJukebox() { if (jukebox is { State: not JukeboxState.Stopped }) jukebox.Stop(); }

    void SaveJukeboxChoices()
    {
        if (jukebox is null) return;
        preferences = preferences with { JukeboxMode = jukebox.Mode.ToString(), JukeboxVolume = jukebox.Volume };
        if (!silent) preferences.Save(PreferencesFolder);
    }

    void BuildJukebox()
    {
        var game = JukeboxGame!;
        jukeboxMeter = null; jukeboxTitle = jukeboxDetail = null;
        page.Children.Add(Display(Tr("Jukebox"), 26));
        page.Children.Add(Text(Tr("The game's own music, played live from your game files. Nothing is saved to disk."), 14, muted));
        if (game.JukeboxProcess(controller.Profile) is null)
        {
            page.Children.Add(Text(game.JukeboxUnavailableReason(controller.Profile) ?? Tr("The jukebox cannot play yet."), 14, muted));
            return;
        }
        if (EnsureJukebox() is not { } player)
        {
            page.Children.Add(Text(Tr("Playing music here needs SDL3, which the game ships beside its executable. It was not found, or no sound device opened."), 14, muted));
            return;
        }
        // Now playing: words on the left, the live loudness meter on the right.
        var words = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = Tr("NOW PLAYING"), FontSize = 11, FontWeight = FontWeight.Bold, Foreground = ruleBrush, LetterSpacing = 1.5 });
        jukeboxTitle = Display(Tr("Nothing playing"), 24, titleBrush);
        jukeboxTitle.Name = "jukebox.title";
        jukeboxTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        jukeboxDetail = Text(Tr("Choose a track below, or press Play."), 14, muted);
        jukeboxDetail.Name = "jukebox.detail";
        words.Children.Add(jukeboxTitle);
        words.Children.Add(jukeboxDetail);
        jukeboxMeter = new JukeboxMeter(ruleBrush, muted) { Name = "jukebox.meter", Width = 320, Height = 96, Margin = new Thickness(16, 0, 0, 0) };
        var deck = new DockPanel();
        DockPanel.SetDock(jukeboxMeter, Dock.Right);
        deck.Children.Add(jukeboxMeter);
        deck.Children.Add(words);
        page.Children.Add(new Border { Name = "jukebox.deck", Background = surface, Padding = new Thickness(20), CornerRadius = new CornerRadius(8), Child = deck });

        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        var play = Primary(Tr("Play", "music"), "jukebox.play", () => TogglePlay(game));
        var previous = Button(Tr("Previous"), "jukebox.previous", () => Skip(game, -1));
        var next = Button(Tr("Next"), "jukebox.next", () => Skip(game, 1));
        string[] labels = [Tr("Play one"), Tr("In order"), Tr("Repeat"), Tr("Shuffle")];
        var mode = new ComboBox { Name = "jukebox.mode", ItemsSource = labels, SelectedIndex = (int)player.Mode, Width = 150, Margin = new Thickness(0, 0, 12, 8), VerticalAlignment = VerticalAlignment.Center };
        global::Avalonia.Automation.AutomationProperties.SetName(mode, Tr("Play order"));
        mode.SelectionChanged += (_, _) => { if (mode.SelectedIndex >= 0) { player.Mode = (JukeboxMode)mode.SelectedIndex; SaveJukeboxChoices(); } };
        var volume = new Slider { Name = "jukebox.volume", Minimum = 0, Maximum = 100, Value = Math.Round(player.Volume * 100), Width = 180, VerticalAlignment = VerticalAlignment.Center };
        global::Avalonia.Automation.AutomationProperties.SetName(volume, Tr("Music volume"));
        volume.ValueChanged += (_, _) => { player.Volume = volume.Value / 100.0; SaveJukeboxChoices(); };
        foreach (var button in new Control[] { play, previous, next }) { button.Margin = new Thickness(0, 0, 8, 8); row.Children.Add(button); }
        row.Children.Add(mode);
        row.Children.Add(new TextBlock { Text = Tr("Volume"), Foreground = muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 8) });
        row.Children.Add(volume);
        page.Children.Add(row);

        var list = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var track in game.JukeboxTracks)
        {
            var item = Button($"{track.Number,3}    {GameText(track.Title)}" + (track.Scene.Length > 0 ? "   ·   " + GameText(track.Scene) : ""), "jukebox.track:" + track.Number, () =>
            {
                if (player.Current?.Number == track.Number && player.State is JukeboxState.Playing or JukeboxState.Fading or JukeboxState.Starting) player.Stop();
                else player.Play(track);
            });
            item.HorizontalAlignment = HorizontalAlignment.Stretch;
            item.HorizontalContentAlignment = HorizontalAlignment.Left;
            global::Avalonia.Automation.AutomationProperties.SetName(item, TrF($"Play {GameText(track.Title)}"));
            list.Children.Add(item);
        }
        page.Children.Add(list);
        RefreshJukebox();
        jukeboxTimer?.Start();
    }

    void TogglePlay(IJukeboxGame game)
    {
        if (jukebox is not { } player) return;
        if (player.State is JukeboxState.Playing or JukeboxState.Fading or JukeboxState.Starting) player.Stop();
        else player.Play(player.Current ?? (player.Mode == JukeboxMode.Shuffle ? player.NextTrack(null)! : game.JukeboxTracks[0]));
    }

    void Skip(IJukeboxGame game, int step)
    {
        if (jukebox is not { } player) return;
        var tracks = game.JukeboxTracks;
        var index = player.Current is { } now ? tracks.ToList().FindIndex(track => track.Number == now.Number) : -1;
        var target = player.Mode == JukeboxMode.Shuffle && step > 0 ? player.NextTrack(player.Current)! : tracks[((index < 0 ? 0 : index + step) % tracks.Count + tracks.Count) % tracks.Count];
        player.Play(target);
    }

    void RefreshJukebox()
    {
        if (jukebox is not { } player) return;
        var playing = player.State is JukeboxState.Playing or JukeboxState.Fading or JukeboxState.Starting;
        foreach (var button in global::Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(page).OfType<global::Avalonia.Controls.Button>())
        {
            if (button.Name == "jukebox.play") button.Content = playing ? Tr("Stop") : Tr("Play", "music");
            else if (button.Name?.StartsWith("jukebox.track:", StringComparison.Ordinal) == true)
            {
                var on = playing && player.Current is { } now && button.Name == "jukebox.track:" + now.Number;
                if (on) { button.Background = accent; button.Foreground = background; }
                else { button.ClearValue(global::Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty); button.ClearValue(global::Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty); }
            }
        }
        ShowNowPlaying(player);
    }

    void ShowNowPlaying(JukeboxPlayer player)
    {
        if (jukeboxTitle is null || jukeboxDetail is null) return;
        var time = player.Position;
        jukeboxTitle.Text = player.Current?.Title ?? Tr("Nothing playing");
        jukeboxDetail.Text = player.State switch
        {
            JukeboxState.Starting => TrF($"Track {player.Current?.Number} · starting…"),
            JukeboxState.Playing or JukeboxState.Fading => TrF($"Track {player.Current?.Number} · {(int)time.TotalMinutes}:{time.Seconds:00}{(player.State == JukeboxState.Fading ? Tr(" · fading out") : "")}"),
            JukeboxState.Failed => player.Problem ?? Tr("The jukebox stopped."),
            _ => player.Current is null ? Tr("Choose a track below, or press Play.") : TrF($"Track {player.Current.Number} · stopped"),
        };
    }

    void DisposeJukebox()
    {
        jukeboxTimer?.Stop();
        jukebox?.Dispose();
        jukebox = null;
        if (!musicOutputGiven) musicOutput?.Dispose();
        musicOutput = musicOutputGiven ? musicOutput : null;
    }
}

/// <summary>The music's real loudness over the last few seconds, one bar per tick, newest on the right, mirrored about the middle.</summary>
public sealed class JukeboxMeter(IBrush bar, IBrush faint) : Control
{
    readonly float[] history = new float[96];
    int head;

    public void Push(double level)
    {
        history[head] = (float)level;
        head = (head + 1) % history.Length;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        var step = bounds.Width / history.Length;
        var mid = bounds.Height / 2;
        for (var i = 0; i < history.Length; i++)
        {
            var value = history[(head + i) % history.Length];
            var h = Math.Max(2, Math.Sqrt(value) * bounds.Height * .92);
            var brush = value > 0.001f ? bar : faint;
            using (context.PushOpacity(value > 0.001f ? 0.3 + 0.7 * i / history.Length : 0.25))
                context.FillRectangle(brush, new Rect(i * step, mid - h / 2, Math.Max(1.5, step - 1.5), h));
        }
    }
}
