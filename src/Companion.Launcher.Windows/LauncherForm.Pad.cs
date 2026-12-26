using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Media;
using Companion.Launcher.Core;
using Companion.Launcher.Input;

namespace Companion.Launcher.Windows;

/// <summary>
/// 0.11.0: the launcher works from the couch. Any controller moves focus (D-pad or left stick, with repeat), South
/// selects, East backs out to the sidebar, the shoulders change page and Start plays. A prompt strip under the
/// status line shows those buttons as printed on the controller in hand, and the focused control wears a ring in the
/// rule colour. Interface sounds (the game's WAVs or built-in ones) play for moves, presses, pages and Play.
/// </summary>
public sealed partial class LauncherForm
{
    private readonly System.Windows.Forms.Timer padTimer = new() { Interval = 33 };
    private readonly Stopwatch padClock = Stopwatch.StartNew();
    private readonly PadNavigator navigator = new();
    private IControllerBackend? padBackend;
    private bool ownsPadBackend;
    private PromptStrip? promptStrip;
    private UiSoundPlayer sounds = new(null, null, 0, false);
    private LauncherPreferences preferences = new();
    private Control? ringed;
    private bool padActive;

    /// <summary>The interface sounds (tests swap the output with <see cref="UseSoundOutput"/>).</summary>
    public UiSoundPlayer Sounds => sounds;

    /// <summary>Test hook: plays interface sounds into <paramref name="output"/> instead of the speakers.</summary>
    public void UseSoundOutput(IUiSoundOutput output, bool enabled = true)
    {
        sounds.Dispose();
        sounds = new UiSoundPlayer(output, controller.Definition.Theme.Sounds, controller.Definition.Theme.SoundVolume, enabled);
    }

    /// <summary>Test hook: runs one controller poll at the given time, as the timer does.</summary>
    public IReadOnlyList<UiCommand> PollPad(TimeSpan now) { padTimer.Stop(); return PadTick(now, force: true); }

    /// <summary>The prompts the footer shows now (empty when no controller is connected).</summary>
    public IReadOnlyList<ControllerPrompt> ControllerPrompts => promptStrip is { Visible: true } strip ? strip.Prompts : Array.Empty<ControllerPrompt>();

    /// <summary>Set to 1 in the environment to keep the launcher silent (automated runs).</summary>
    public const string SilentVariable = "COMPANION_LAUNCHER_SILENT";

    private string PreferencesFolder => Path.GetDirectoryName(PlacementFile)!;

    private void InitializePad(IControllerBackend? given)
    {
        preferences = LauncherPreferences.Load(PreferencesFolder);
        IUiSoundOutput? output = null;
        // Automated runs (smoke renders, CI, the kit's own tests) stay silent.
        var silent = given is SimulatedControllerBackend || Environment.GetEnvironmentVariable(SilentVariable) == "1";
        try { if (!silent) output = new WindowsUiSoundOutput(); } catch (Exception error) when (error is PlatformNotSupportedException or InvalidOperationException) { }
        sounds = new UiSoundPlayer(output, controller.Definition.Theme.Sounds, controller.Definition.Theme.SoundVolume, preferences.Sounds);
        palette.Sound = sound => sounds.Play(sound);

        padBackend = controllerSession?.Backend ?? given;
        if (padBackend is null)
        {
            try { padBackend = new Sdl3ControllerBackend((controller.Adapter as IControllerAwareGame)?.Sdl3SearchDirectories); ownsPadBackend = true; }
            catch (Exception error) when (error is DllNotFoundException or BadImageFormatException) { padBackend = null; }
        }
        if (padBackend is not { Available: true } && padBackend is not SimulatedControllerBackend) return;
        padTimer.Tick += (_, _) => PadTick(padClock.Elapsed, force: false);
        Activated += (_, _) => navigator.Reset();   // the click or press that focused the window must not also act
        Shown += (_, _) => padTimer.Start();
    }

    private void DisposePad()
    {
        padTimer.Stop();
        padTimer.Dispose();
        if (ownsPadBackend) padBackend?.Dispose();
        sounds.Dispose();
    }

    private IReadOnlyList<UiCommand> PadTick(TimeSpan now, bool force)
    {
        if (padBackend is null || IsDisposed) return Array.Empty<UiCommand>();
        // A running game owns the controllers; so does any other window.
        if (!force && (runningGames.Count > 0 || ActiveForm != this)) { navigator.Reset(); return Array.Empty<UiCommand>(); }
        // The guided setup listens to every button of a controller whose buttons are not known yet.
        if (controllerSession?.Setup is not null)
        {
            navigator.Reset();
            padActive = false;
            if (promptStrip is not null) promptStrip.Visible = false;
            return Array.Empty<UiCommand>();
        }
        List<(ControllerDeviceInfo, ControllerState)> pads;
        try
        {
            pads = padBackend.Poll().Select(device => (device, padBackend.State(device.InstanceId))).Where(pad => pad.Item2 is not null)
                .Select(pad => (pad.device, pad.Item2!)).ToList();
        }
        catch (Exception) { padTimer.Stop(); return Array.Empty<UiCommand>(); }

        navigator.ButtonsInUse = currentPage == "controller";   // its buttons are being tested; only a long hold of East leaves
        var commands = navigator.Update(pads, now);
        foreach (var command in commands) Perform(command);
        UpdatePrompts(pads.Count > 0);
        return commands;
    }

    private void UpdatePrompts(bool connected)
    {
        if (promptStrip is null) return;
        if (connected != padActive)
        {
            padActive = connected;
            promptStrip.Visible = connected;
            foreach (var link in navigationButtons.Values.OfType<RailButton>()) { link.PadFocus = connected; link.Invalidate(); }
            if (!connected) Ring(null);
            // A controller just arrived: start on the page's main action, not on whatever the mouse last left focused.
            else if (ActiveControl is not { } focus || IsRail(focus) || !Focusable(focus)) FocusFirst();
            else Ring(focus);
        }
        if (!connected) return;
        var canPlay = playButton is { Enabled: true } || currentPage != "play";
        var prompts = Companion.Launcher.Input.ControllerPrompts.Footer(navigator.LastDevice, canPlay && runningGames.Count == 0,
            navigator.ButtonsInUse, onFirstPage: ActiveControl is { } f && IsRail(f) && currentPage == "play");
        promptStrip.Show(prompts, navigator.HoldProgress);
    }

    private void Perform(UiCommand command)
    {
        switch (command)
        {
            case UiCommand.Up or UiCommand.Down or UiCommand.Left or UiCommand.Right: MoveFocus(command); break;
            case UiCommand.Accept: Accept(); break;
            case UiCommand.Back: Back(); break;
            case UiCommand.PreviousPage or UiCommand.NextPage: TurnPage(command == UiCommand.NextPage ? 1 : -1); break;
            case UiCommand.Play:
                if (playButton is { Enabled: true } play) { play.PerformClick(); }
                else if (currentPage != "play") { ShowPage("play"); sounds.Play(UiSound.Page); FocusFirst(); }
                else sounds.Play(UiSound.Error);
                break;
        }
    }

    private void MoveFocus(UiCommand direction)
    {
        var focus = ActiveControl is { } active && Focusable(active) ? active : null;
        if (direction is UiCommand.Up or UiCommand.Down && ScrollCredits(direction == UiCommand.Down ? 1 : -1)) { sounds.Play(UiSound.Move); return; }
        if (focus is null) { FocusFirst(); sounds.Play(UiSound.Move); return; }
        // Values change in place, like a console menu's  < VALUE >  rows.
        if (direction is UiCommand.Left or UiCommand.Right)
        {
            var step = direction == UiCommand.Right ? 1 : -1;
            switch (focus)
            {
                case ComboBox { DropDownStyle: ComboBoxStyle.DropDownList, Items.Count: > 0 } choice:
                    var next = NextChoice(choice, step, wrap: false);
                    if (next != choice.SelectedIndex) { choice.SelectedIndex = next; sounds.Play(UiSound.Move); }
                    else if (!MoveSpatially(focus, direction)) sounds.Play(UiSound.Error);
                    return;
                case TrackBar track:
                    var value = Math.Clamp(track.Value + step * Math.Max(1, track.SmallChange), track.Minimum, track.Maximum);
                    if (value != track.Value) { track.Value = value; sounds.Play(UiSound.Move); }
                    return;
                case NumericUpDown number:
                    var changed = Math.Clamp(number.Value + step * number.Increment, number.Minimum, number.Maximum);
                    if (changed != number.Value) { number.Value = changed; sounds.Play(UiSound.Move); }
                    return;
            }
        }
        if (!MoveSpatially(focus, direction)) sounds.Play(UiSound.Error);
    }

    /// <summary>Focuses the nearest control in that direction, judged on screen, so cards, rows and the sidebar all work alike.</summary>
    private bool MoveSpatially(Control from, UiCommand direction)
    {
        var origin = from.RectangleToScreen(from.ClientRectangle);
        Control? best = null;
        var bestScore = double.MaxValue;
        foreach (var candidate in Focusables(this))
        {
            // Up and down stay in their column: Left goes to the sidebar, whose foot is level with the page's last lines.
            if (candidate == from || direction is UiCommand.Up or UiCommand.Down && IsRail(candidate) != IsRail(from)) continue;
            var box = candidate.RectangleToScreen(candidate.ClientRectangle);
            double along, across;
            switch (direction)
            {
                case UiCommand.Down: along = box.Top - origin.Bottom + 1; across = Gap(box.Left, box.Right, origin.Left, origin.Right); if (box.Top <= origin.Top) continue; break;
                case UiCommand.Up: along = origin.Top - box.Bottom + 1; across = Gap(box.Left, box.Right, origin.Left, origin.Right); if (box.Bottom >= origin.Bottom) continue; break;
                case UiCommand.Right: along = box.Left - origin.Right + 1; across = Gap(box.Top, box.Bottom, origin.Top, origin.Bottom); if (box.Left <= origin.Left) continue; break;
                default: along = origin.Left - box.Right + 1; across = Gap(box.Top, box.Bottom, origin.Top, origin.Bottom); if (box.Right >= origin.Right) continue; break;
            }
            var score = Math.Max(0, along) + across * 3;
            if (score < bestScore) { bestScore = score; best = candidate; }
        }
        // Left from the page content lands on the current page's sidebar link, whatever is level with it.
        if (direction == UiCommand.Left && !IsRail(from) && navigationButtons.TryGetValue(currentPage, out var link) && (best is null || IsRail(best))) best = link;
        if (best is null) return false;
        FocusControl(best);
        sounds.Play(UiSound.Move);
        return true;
    }

    private static double Gap(int start, int end, int otherStart, int otherEnd) =>
        end < otherStart ? otherStart - end : start > otherEnd ? start - otherEnd : 0;

    private void Accept()
    {
        switch (ActiveControl)
        {
            case RailButton rail: rail.PerformClick(); FocusFirst(); break;   // the link plays Page itself
            case KeyCaptureBox key when key.Enabled: if (key.Capturing) key.Cancel(); else key.Begin(); break;   // then the keyboard
            case CheckBox box when box.Enabled: box.Checked = !box.Checked; sounds.Play(UiSound.Accept); break;
            case Button { Enabled: true } button: button.PerformClick(); break;   // palette buttons play Accept themselves
            case ComboBox { DropDownStyle: ComboBoxStyle.DropDownList, Items.Count: > 0 } choice:
                choice.SelectedIndex = NextChoice(choice, 1, wrap: true); sounds.Play(UiSound.Accept); break;
            case { } other when Focusable(other): sounds.Play(UiSound.Error); break;
            default: FocusFirst(); sounds.Play(UiSound.Move); break;
        }
    }

    private void Back()
    {
        if (ActiveControl is KeyCaptureBox { Capturing: true } listening) { listening.Cancel(); return; }
        if (currentPage == "controller")
        {
            ShowPage("play");
            if (navigationButtons.TryGetValue("play", out var home)) FocusControl(home);
            sounds.Play(UiSound.Back);
            return;
        }
        if (ActiveControl is { } focus && IsRail(focus))
        {
            if (currentPage == "play") { sounds.Play(UiSound.Error); return; }
            ShowPage("play");
            if (navigationButtons.TryGetValue("play", out var play)) FocusControl(play);
        }
        else if (navigationButtons.TryGetValue(currentPage, out var link)) FocusControl(link);
        sounds.Play(UiSound.Back);
    }

    private void TurnPage(int step)
    {
        var keys = navigationButtons.Where(entry => entry.Value.Enabled).Select(entry => entry.Key).ToList();
        if (keys.Count == 0) return;
        var index = keys.IndexOf(currentPage);
        var next = keys[((index < 0 ? 0 : index) + step + keys.Count) % keys.Count];
        ShowPage(next);
        sounds.Play(UiSound.Page);
        FocusControl(navigationButtons[next]);
    }

    /// <summary>The Play page's main button, else the page's first control, else its sidebar link.</summary>
    private void FocusFirst()
    {
        var target = (Control?)(page.Controls.Find("play.primary-choose", true).FirstOrDefault() as Button is { Enabled: true } choose ? choose : null)
            ?? (playButton is { Enabled: true } ? playButton : null)
            ?? Focusables(page).FirstOrDefault()
            ?? (navigationButtons.TryGetValue(currentPage, out var link) ? link : null);
        if (target is not null) FocusControl(target);
    }

    private void FocusControl(Control target)
    {
        target.Focus();
        // The line under an option comes into view with it.
        if (target.Name.StartsWith("option:", StringComparison.Ordinal) && page.Controls.Find("option-note:" + target.Name["option:".Length..], true).FirstOrDefault() is { Visible: true, Parent: { } card })
            page.ScrollControlIntoView(card);
        if (page.Contains(target)) page.ScrollControlIntoView(target is AvailabilityNote { Parent: { } row } ? row : target);
        Ring(target);
    }

    private bool IsRail(Control control) => navigation.Contains(control) || control.Parent?.Name == "rail.footer";

    private static bool Focusable(Control control) =>
        control is ButtonBase or ComboBox or TrackBar or NumericUpDown or TextBoxBase or ListBox or KeyCaptureBox or AvailabilityNote && control.CanSelect && control.TabStop;

    private static IEnumerable<Control> Focusables(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (!child.Visible || !child.Enabled) continue;
            if (Focusable(child)) yield return child;
            else if (child.HasChildren) foreach (var inner in Focusables(child)) yield return inner;
        }
    }

    /// <summary>Draws a ring in the rule colour around the focused control (on its parent), only while a controller is in use.</summary>
    private void Ring(Control? target)
    {
        var previous = ringed;
        ringed = padActive && target is not RailButton ? target : null;   // sidebar links draw their own focus
        if (previous?.Parent is { } oldParent) oldParent.Invalidate(Inflate(previous.Bounds));
        if (ringed?.Parent is { } parent)
        {
            if (parent.Tag is not "ring") { parent.Tag ??= "ring"; parent.Paint += PaintRing; }
            parent.Invalidate(Inflate(ringed.Bounds));
        }
    }

    private static Rectangle Inflate(Rectangle bounds) { bounds.Inflate(Px(6), Px(6)); return bounds; }

    private void PaintRing(object? sender, PaintEventArgs e)
    {
        if (ringed is null || ringed.IsDisposed || ringed.Parent != sender || !ringed.Visible) return;
        var box = ringed.Bounds;
        box.Inflate(Px(3), Px(3));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(palette.Rule, Px(2.5f));
        using var path = LauncherPalette.Rounded(box, Px(6));
        e.Graphics.DrawPath(pen, path);
    }

    /// <summary>The "Interface sounds" switch at the foot of the sidebar (only when sound can play).</summary>
    private Control? BuildSoundSwitch()
    {
        if (!sounds.Available) return null;
        var row = new FlowLayoutPanel { Name = "rail.sounds", FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, BackColor = palette.Rail, Margin = Pad(0, 0, 0, 6) };
        var label = palette.Label("", 10, palette.Muted);
        label.Margin = Pad(0, 6, 10, 0);
        var toggle = new OnOffSwitch(palette) { Name = "rail.sounds-switch", Checked = preferences.Sounds };
        Live(() => { label.Text = Tr("Sounds"); toggle.AccessibleName = Tr("Interface sounds"); toggle.FitWords(); });
        toggle.CheckedChanged += (_, _) =>
        {
            preferences = preferences with { Sounds = toggle.Checked };
            sounds.Enabled = toggle.Checked;
            if (rememberPlacement) preferences.Save(PreferencesFolder);
            sounds.Play(UiSound.Accept);
        };
        row.Controls.Add(label);
        row.Controls.Add(toggle);
        return row;
    }
}

/// <summary>Plays interface sounds through Windows (one at a time, the newest replacing the last, as menus do).</summary>
internal sealed class WindowsUiSoundOutput : IUiSoundOutput
{
    private readonly Dictionary<UiSound, SoundPlayer> players = new();

    public void Play(UiSound sound, UiSoundClip clip)
    {
        if (!players.TryGetValue(sound, out var player))
        {
            player = new SoundPlayer(new MemoryStream(clip.ToWave()));
            player.Load();
            players[sound] = player;
        }
        player.Play();
    }

    public void Dispose()
    {
        foreach (var player in players.Values) { player.Stop(); player.Stream?.Dispose(); player.Dispose(); }
        players.Clear();
    }
}

/// <summary>
/// The controller prompt footer: each button drawn as a key (round for face buttons, wide for shoulders and Start)
/// with its printed label in the controller's own colour where it has one, then what it does.
/// </summary>
internal sealed class PromptStrip : Control
{
    private readonly LauncherPalette palette;
    private IReadOnlyList<ControllerPrompt> prompts = Array.Empty<ControllerPrompt>();
    private double hold;

    public PromptStrip(LauncherPalette palette)
    {
        this.palette = palette;
        Name = "controller.prompts";
        AccessibleRole = AccessibleRole.StaticText;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        Font = LauncherPalette.Font(9.5f, FontStyle.Bold);
    }

    public IReadOnlyList<ControllerPrompt> Prompts => prompts;

    public void Show(IReadOnlyList<ControllerPrompt> next, double holdProgress)
    {
        var same = next.Count == prompts.Count && next.Zip(prompts).All(pair => pair.First == pair.Second);
        if (same && Math.Abs(holdProgress - hold) < 0.01) return;
        prompts = next;
        hold = holdProgress;
        AccessibleName = TrF($"Controller: {string.Join(", ", prompts.Select(prompt => prompt.Glyph + " " + prompt.Action))}");
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var x = 0f;
        var key = Math.Min(Px(22f), Height - 4f);
        var top = (Height - key) / 2f;
        using var keyFill = new SolidBrush(palette.Surface);
        using var keyEdge = new Pen(palette.Line, 1f);
        using var actionBrush = new SolidBrush(palette.Muted);
        using var actionFont = LauncherPalette.Font(9.5f);
        // On a narrow window the row is drawn a little smaller rather than cut at the end.
        var total = prompts.Sum(prompt => (prompt.Round ? key + Px(4f) : prompt.Glyph.Split(' ', StringSplitOptions.RemoveEmptyEntries).Sum(label => Math.Max(key, g.MeasureString(label, Font).Width + Px(12f)) + Px(4f)))
            + Px(3f) + g.MeasureString(prompt.Action, actionFont).Width + Px(18f)) - Px(18f);
        if (total > Width && Width > 0)
        {
            var fit = Width / total;
            g.TranslateTransform(0, Height * (1 - fit) / 2);
            g.ScaleTransform(fit, fit);
        }
        foreach (var prompt in prompts)
        {
            // "LB RB" (Pages) is two keys side by side.
            foreach (var label in prompt.Round ? new[] { prompt.Glyph } : prompt.Glyph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var glyphSize = g.MeasureString(label, Font);
                var width = prompt.Round ? key : Math.Max(key, glyphSize.Width + Px(12f));
                var box = new RectangleF(x, top, width, key);
                using (var path = prompt.Round ? Ellipse(box) : LauncherPalette.Rounded(Rectangle.Round(box), Px(6)))
                {
                    g.FillPath(keyFill, path);
                    g.DrawPath(keyEdge, path);
                }
                if (hold > 0 && prompt.Control == PhysicalControl.East)
                {
                    using var arc = new Pen(palette.Rule, Px(2.5f));
                    g.DrawArc(arc, box.X - 2, box.Y - 2, box.Width + 4, box.Height + 4, -90, (float)(360 * hold));
                }
                using (var glyph = new SolidBrush(prompt.Colour is { } colour ? ColorTranslator.FromHtml(colour) : palette.Text))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(label, Font, glyph, new RectangleF(box.X, box.Y + 0.5f, box.Width, box.Height), format);
                x += width + Px(4f);
            }
            x += Px(3f);
            var actionSize = g.MeasureString(prompt.Action, actionFont);
            g.DrawString(prompt.Action, actionFont, actionBrush, x, (Height - actionSize.Height) / 2f);
            x += actionSize.Width + Px(18f);
        }
    }

    private static GraphicsPath Ellipse(RectangleF box) { var path = new GraphicsPath(); path.AddEllipse(box); return path; }
}
