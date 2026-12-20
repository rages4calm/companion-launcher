using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Companion.Launcher.Core;

namespace Companion.Launcher.Avalonia;

public sealed class CompanionApp : Application
{
    public static Func<IGameAdapter>? AdapterFactory { get; set; }
    public static Func<IGameLaunchService>? LaunchServiceFactory { get; set; }
    /// <summary>Controllers for hosts without SDL3 (Android: <c>AndroidControllers.Backend</c>). Null: SDL3 on desktop.</summary>
    public static Func<Companion.Launcher.Input.IControllerBackend?>? ControllerBackendFactory { get; set; }
    /// <summary>Interface sounds for hosts without SDL3 (Android: <c>new AndroidUiSoundOutput()</c>). Null: SDL3 on desktop.</summary>
    public static Func<IUiSoundOutput?>? SoundOutputFactory { get; set; }
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        CompanionView CreateView() => new(new LauncherController((AdapterFactory ?? throw new InvalidOperationException("Set CompanionApp.AdapterFactory before starting the host."))()),
            LaunchServiceFactory?.Invoke() ?? new DesktopLaunchService(), null, ControllerBackendFactory?.Invoke(), SoundOutputFactory?.Invoke());
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var view = CreateView();
            var window = new Window { Title = view.Controller.Definition.Title + " Companion", Width = 1120, Height = 800, MinWidth = 360, MinHeight = 440, Content = view };
            window.Closing += (_, args) => { if (!view.CanClose) { args.Cancel = true; view.RequestClose(); } };
            window.Closed += (_, _) => view.Shutdown();
            desktop.MainWindow = window;
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime android) android.MainViewFactory = CreateView;
        else if (ApplicationLifetime is ISingleViewApplicationLifetime mobile) mobile.MainView = CreateView();
        base.OnFrameworkInitializationCompleted();
    }
}
