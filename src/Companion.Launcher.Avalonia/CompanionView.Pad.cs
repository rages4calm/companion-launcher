using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Companion.Launcher.Core;
using Companion.Launcher.Input;

namespace Companion.Launcher.Avalonia;

/// <summary>
/// 0.11.0, as in the Windows shell: any controller drives the launcher (D-pad or left stick with repeat, South selects,
/// East backs out to the sidebar, shoulders turn pages, Start plays), a prompt bar under the status line shows those
/// buttons as printed on the controller in hand, and interface sounds play through SDL3 where it is available.
/// </summary>
public sealed partial class CompanionView
{
    readonly DispatcherTimer padTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Stopwatch padClock = Stopwatch.StartNew();
    readonly PadNavigator navigator = new();
    readonly WrapPanel promptBar = new() { Name = "controller.prompts", Orientation = Orientation.Horizontal, IsVisible = false };
    IControllerBackend? padBackend;
    bool ownsPadBackend;
    UiSoundPlayer sounds = new(null, null, 0, false);
    LauncherPreferences preferences = new();
    IReadOnlyList<ControllerPrompt> shownPrompts = Array.Empty<ControllerPrompt>();
    bool silent;

    /// <summary>Set to 1 in the environment to keep the launcher silent (automated runs).</summary>
    public const string SilentVariable = "COMPANION_LAUNCHER_SILENT";

    public UiSoundPlayer Sounds => sounds;
    /// <summary>The prompts the footer shows now (empty when no controller is connected).</summary>
    public IReadOnlyList<ControllerPrompt> ControllerPrompts => promptBar.IsVisible ? shownPrompts : Array.Empty<ControllerPrompt>();

    /// <summary>Test hook: plays interface sounds into <paramref name="output"/> instead of the speakers.</summary>
    public void UseSoundOutput(IUiSoundOutput output, bool enabled = true)
    {
        sounds.Dispose();
        sounds = new UiSoundPlayer(output, controller.Definition.Theme.Sounds, controller.Definition.Theme.SoundVolume, enabled);
    }

    /// <summary>Test hook: runs one controller poll at the given time, as the timer does.</summary>
    public IReadOnlyList<UiCommand> PollPad(TimeSpan now) { padTimer.Stop(); return PadTick(now, force: true); }

    string PreferencesFolder => controller.Adapter is JsonGameAdapterBase json ? json.DataRoot : Path.Combine(CompanionDataPaths.DesktopRoot(), controller.Definition.Id);

    void InitializePad(IControllerBackend? given, IUiSoundOutput? givenSound = null)
    {
        preferences = LauncherPreferences.Load(PreferencesFolder);
        silent = given is SimulatedControllerBackend || Environment.GetEnvironmentVariable(SilentVariable) == "1";
        IUiSoundOutput? output = silent ? null : givenSound;
        if (silent) givenSound?.Dispose();
        if (output is null && !silent && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS())
        {
            var sdl = new Sdl3UiSoundOutput((controller.Adapter as IControllerAwareGame)?.Sdl3SearchDirectories);
            if (sdl.Available) output = sdl; else sdl.Dispose();
        }
        sounds = new UiSoundPlayer(output, controller.Definition.Theme.Sounds, controller.Definition.Theme.SoundVolume, preferences.Sounds);

        padBackend = controllerSession?.Backend ?? given;
        if (padBackend is null && !OperatingSystem.IsAndroid() && !OperatingSystem.IsIOS())
        {
            try { padBackend = new Sdl3ControllerBackend((controller.Adapter as IControllerAwareGame)?.Sdl3SearchDirectories); ownsPadBackend = true; }
            catch (Exception error) when (error is DllNotFoundException or BadImageFormatException) { padBackend = null; }
        }
        if (padBackend is not { Available: true } && padBackend is not SimulatedControllerBackend) return;
        padTimer.Tick += (_, _) => PadTick(padClock.Elapsed, force: false);
        AttachedToVisualTree += (_, _) => { navigator.Reset(); padTimer.Start(); };
        DetachedFromVisualTree += (_, _) => padTimer.Stop();
    }

    void DisposePad()
    {
        padTimer.Stop();
        if (ownsPadBackend) padBackend?.Dispose();
        sounds.Dispose();
    }

    IReadOnlyList<UiCommand> PadTick(TimeSpan now, bool force)
    {
        if (padBackend is null) return Array.Empty<UiCommand>();
        if (!force && (busy || TopLevel.GetTopLevel(this) is Window { IsActive: false })) { navigator.Reset(); return Array.Empty<UiCommand>(); }
        // The guided setup listens to every button of a controller whose buttons are not known yet.
        if (controllerSession?.Setup is not null) { navigator.Reset(); promptBar.IsVisible = false; return Array.Empty<UiCommand>(); }
        List<(ControllerDeviceInfo, ControllerState)> pads;
        try
        {
            pads = padBackend.Poll().Select(device => (device, padBackend.State(device.InstanceId))).Where(pad => pad.Item2 is not null)
                .Select(pad => (pad.device, pad.Item2!)).ToList();
        }
        catch (Exception) { padTimer.Stop(); return Array.Empty<UiCommand>(); }
        navigator.ButtonsInUse = current == "controller";   // its buttons are being tested; only a long hold of East leaves
        var commands = navigator.Update(pads, now);
        foreach (var command in commands) Perform(command);
        ShowPrompts(pads.Count > 0);
        return commands;
    }

    void ShowPrompts(bool connected)
    {
        promptBar.IsVisible = connected;
        if (!connected) return;
        var prompts = Companion.Launcher.Input.ControllerPrompts.Footer(navigator.LastDevice, (play?.IsEnabled ?? false) || current != "play",
            navigator.ButtonsInUse, onFirstPage: Focused() is { } f && InRail(f) && current == "play");
        if (prompts.SequenceEqual(shownPrompts) && navigator.HoldProgress == 0) return;
        shownPrompts = prompts;
        promptBar.Children.Clear();
        foreach (var prompt in prompts)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Margin = new Thickness(0, 0, 18, 0) };
            // "LB RB" (Pages) is two keys side by side.
            foreach (var label in prompt.Round ? new[] { prompt.Glyph } : prompt.Glyph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                item.Children.Add(PromptKey(prompt, label));
            item.Children.Add(new TextBlock { Text = prompt.Action, FontSize = 13, Foreground = muted, VerticalAlignment = VerticalAlignment.Center });
            promptBar.Children.Add(item);
        }
        AutomationProperties.SetName(promptBar, TrF($"Controller: {string.Join(", ", prompts.Select(prompt => prompt.Glyph + " " + prompt.Action))}"));
    }

    Border PromptKey(ControllerPrompt prompt, string label)
    {
            var glyph = new TextBlock
            {
                Text = label, FontSize = 12, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = prompt.Colour is { } colour ? new SolidColorBrush(Color.Parse(colour)) : foreground,
            };
            var key = new Border
            {
                Background = surface, BorderBrush = prompt.Control == PhysicalControl.East && navigator.HoldProgress > 0 ? ruleBrush : new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                BorderThickness = new Thickness(prompt.Control == PhysicalControl.East && navigator.HoldProgress > 0 ? 2 : 1),
                CornerRadius = new CornerRadius(prompt.Round ? 12 : 6), MinWidth = 24, Height = 24, Padding = new Thickness(prompt.Round ? 0 : 7, 0), Child = glyph,
            };
            return key;
    }

    void Perform(UiCommand command)
    {
        switch (command)
        {
            case UiCommand.Up or UiCommand.Down or UiCommand.Left or UiCommand.Right: MoveFocus(command); break;
            case UiCommand.Accept: Accept(); break;
            case UiCommand.Back: Back(); break;
            case UiCommand.PreviousPage or UiCommand.NextPage: TurnPage(command == UiCommand.NextPage ? 1 : -1); break;
            case UiCommand.Play:
                if (play is { IsEnabled: true } button) Click(button);
                else if (current != "play") { sounds.Play(UiSound.Page); Navigate("play"); FocusFirst(); }
                else sounds.Play(UiSound.Error);
                break;
        }
    }

    Control? Focused() => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;

    void MoveFocus(UiCommand direction)
    {
        if (direction is UiCommand.Up or UiCommand.Down && ScrollCredits(direction == UiCommand.Down ? 1 : -1)) { sounds.Play(UiSound.Move); return; }
        if (Focused() is not { } focus || !PadFocusable(focus)) { FocusFirst(); sounds.Play(UiSound.Move); return; }
        if (direction is UiCommand.Left or UiCommand.Right)
        {
            var step = direction == UiCommand.Right ? 1 : -1;
            switch (focus)
            {
                case ComboBox { ItemCount: > 0 } choice:
                    var next = NextChoice(choice, step, wrap: false);
                    if (next != choice.SelectedIndex) { choice.SelectedIndex = next; sounds.Play(UiSound.Move); }
                    else if (!MoveSpatially(focus, direction)) sounds.Play(UiSound.Error);
                    return;
                case Slider slider:
                    var value = Math.Clamp(slider.Value + step * Math.Max(slider.SmallChange, (slider.Maximum - slider.Minimum) / 20), slider.Minimum, slider.Maximum);
                    if (value != slider.Value) { slider.Value = value; sounds.Play(UiSound.Move); }
                    return;
            }
        }
        if (!MoveSpatially(focus, direction)) sounds.Play(UiSound.Error);
    }

    bool MoveSpatially(Control from, UiCommand direction)
    {
        if (Box(from) is not { } origin) return false;
        Control? best = null;
        var bestScore = double.MaxValue;
        foreach (var candidate in Focusables())
        {
            if (direction is UiCommand.Up or UiCommand.Down && InRail(candidate) != InRail(from)) continue;   // up and down stay in their column
            if (candidate == from || Box(candidate) is not { } box) continue;
            double along, across;
            switch (direction)
            {
                case UiCommand.Down: if (box.Top <= origin.Top) continue; along = box.Top - origin.Bottom; across = Gap(box.Left, box.Right, origin.Left, origin.Right); break;
                case UiCommand.Up: if (box.Bottom >= origin.Bottom) continue; along = origin.Top - box.Bottom; across = Gap(box.Left, box.Right, origin.Left, origin.Right); break;
                case UiCommand.Right: if (box.Left <= origin.Left) continue; along = box.Left - origin.Right; across = Gap(box.Top, box.Bottom, origin.Top, origin.Bottom); break;
                default: if (box.Right >= origin.Right) continue; along = origin.Left - box.Right; across = Gap(box.Top, box.Bottom, origin.Top, origin.Bottom); break;
            }
            var score = Math.Max(0, along) + across * 3;
            if (score < bestScore) { bestScore = score; best = candidate; }
        }
        if (direction == UiCommand.Left && !InRail(from) && RailButton(current) is { } link && (best is null || InRail(best))) best = link;
        if (best is null) return false;
        FocusControl(best);
        sounds.Play(UiSound.Move);
        return true;
    }

    static double Gap(double start, double end, double otherStart, double otherEnd) =>
        end < otherStart ? otherStart - end : start > otherEnd ? start - otherEnd : 0;

    Rect? Box(Control control) => control.TranslatePoint(default, this) is { } point ? new Rect(point, control.Bounds.Size) : null;

    void Accept()
    {
        switch (Focused())
        {
            case Button { Name: { } name } link when name.StartsWith("nav:", StringComparison.Ordinal): Click(link); FocusFirst(); break;
            case KeyCaptureButton key when key.IsEffectivelyEnabled: if (key.Capturing) key.Cancel(); else key.Begin(); break;   // then the keyboard
            case ToggleButton toggle when toggle.IsEffectivelyEnabled: toggle.IsChecked = toggle.IsChecked != true; sounds.Play(UiSound.Accept); break;
            case Button { IsEffectivelyEnabled: true } button: Click(button); break;
            case ComboBox { ItemCount: > 0 } choice: choice.SelectedIndex = NextChoice(choice, 1, wrap: true); sounds.Play(UiSound.Accept); break;
            case { } other when PadFocusable(other): sounds.Play(UiSound.Error); break;
            default: FocusFirst(); sounds.Play(UiSound.Move); break;
        }
    }

    void Back()
    {
        if (Focused() is KeyCaptureButton { Capturing: true } listening) { listening.Cancel(); return; }
        // In the narrow layout (phones, small tablets) the sidebar is hidden and the page picker does its job.
        var narrow = railHost is { IsVisible: false };
        Control? PageLink(string id) => narrow ? navigation : RailButton(id);
        if (current == "controller")
        {
            Navigate("play");
            if (PageLink("play") is { } home) FocusControl(home);
            sounds.Play(UiSound.Back);
            return;
        }
        if (Focused() is { } focus && (narrow ? ReferenceEquals(focus, navigation) : InRail(focus)))
        {
            if (current == "play") { sounds.Play(UiSound.Error); return; }
            Navigate("play");
            if (PageLink("play") is { } home) FocusControl(home);
        }
        else if (PageLink(current) is { } link) FocusControl(link);
        sounds.Play(UiSound.Back);
    }

    void TurnPage(int step)
    {
        var keys = pages.Keys.ToList();
        var index = keys.IndexOf(current);
        var next = keys[((index < 0 ? 0 : index) + step + keys.Count) % keys.Count];
        Navigate(next);
        sounds.Play(UiSound.Page);
        if (RailButton(next) is { } link) FocusControl(link);
    }

    void FocusFirst()
    {
        var target = (Control?)page.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.Name == "play.primary-choose" && button.IsEffectivelyEnabled)
            ?? (play is { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } ? play : null)
            ?? Focusables().FirstOrDefault(control => page.IsVisualAncestorOf(control))
            ?? RailButton(current);
        if (target is not null) FocusControl(target);
    }

    void FocusControl(Control target)
    {
        target.Focus(NavigationMethod.Directional);
        // The line under an option comes into view with it.
        if (target.Name?.StartsWith("option:", StringComparison.Ordinal) == true)
            page.GetVisualDescendants().OfType<AvailabilityNote>().FirstOrDefault(note => note.IsVisible && note.Name == "option-note:" + target.Name["option:".Length..])?.BringIntoView();
        (target is AvailabilityNote ? target.FindAncestorOfType<Border>() ?? target : target).BringIntoView();
    }

    Button? RailButton(string id) => rail.Children.OfType<Button>().FirstOrDefault(button => button.Name == "nav:" + id && button.IsEffectivelyVisible)
        ?? null;

    bool InRail(Control control) => railHost is not null && railHost.IsVisualAncestorOf(control);

    static bool PadFocusable(Control control) =>
        control is global::Avalonia.Controls.Button or ComboBox or Slider or TextBox or NumericUpDown or AvailabilityNote && control.Focusable && control.IsEffectivelyVisible && control.IsEffectivelyEnabled;

    IEnumerable<Control> Focusables() => this.GetVisualDescendants().OfType<Control>().Where(control => PadFocusable(control) && control.Bounds.Width > 0 && control.Bounds.Height > 0
        && !control.GetVisualAncestors().OfType<Control>().Any(ancestor => ancestor is ComboBox or Slider or NumericUpDown));

    static void Click(global::Avalonia.Controls.Button button) => button.RaiseEvent(new RoutedEventArgs(global::Avalonia.Controls.Button.ClickEvent, button));

    readonly List<ToggleSwitch> soundSwitches = new();

    /// <summary>
    /// The "Sounds" switch (only when sound can play): in the sidebar foot, and in the footer of the narrow layout,
    /// where the sidebar is hidden. The two copies stay in step.
    /// </summary>
    Control? SoundSwitch(string block)
    {
        if (!sounds.Available) return null;
        var toggle = new ToggleSwitch { Name = block + ".sounds-switch", IsChecked = preferences.Sounds };
        Live(() => { toggle.OnContent = Tr("Sounds on"); toggle.OffContent = Tr("Sounds off"); AutomationProperties.SetName(toggle, Tr("Interface sounds")); });
        toggle.IsCheckedChanged += (_, _) =>
        {
            var on = toggle.IsChecked == true;
            if (on == preferences.Sounds) return;   // the other copy following along
            preferences = preferences with { Sounds = on };
            sounds.Enabled = on;
            if (!silent) preferences.Save(PreferencesFolder);
            foreach (var other in soundSwitches) if (!ReferenceEquals(other, toggle)) other.IsChecked = on;
            sounds.Play(UiSound.Accept);
        };
        soundSwitches.Add(toggle);
        return toggle;
    }
}
