using Avalonia;
using Companion.Launcher.Avalonia;
using Companion.Launcher.Core;
using Companion.Launcher.Input;
using Companion.Template;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        PortableDemoAdapter Game() => new(Environment.GetEnvironmentVariable("COMPANION_DEMO_DATA") ?? Path.Combine(CompanionDataPaths.DesktopRoot(), "template-demo"));
        if (LanguageTemplate.IsRequested(args)) { Environment.ExitCode = LanguageTemplate.Run(Game(), args, Console.Error); return; }
        CompanionApp.AdapterFactory = Game;
        AppBuilder.Configure<CompanionApp>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
    }
}
