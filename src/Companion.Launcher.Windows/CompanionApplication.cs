using System.Text.Json;
using Companion.Launcher.Core;

namespace Companion.Launcher.Windows;

/// <summary>Standard Windows entry point for a game adapter.</summary>
public static class CompanionApplication
{
    /// <summary>
    /// Runs the launcher, starts the game without a window (<c>--play</c>, or RecompLauncher's Big Picture mode, falling
    /// back to the window when something must be chosen first), renders every declared page with --smoke-test
    /// [fresh directory], or runs RecompLauncher's windowless setup step (<see cref="RecompLauncherPrepare.Flag"/>) for adapters that implement <see cref="IRecompLauncherGame"/>.
    /// <c>--language-template pt-BR file.json</c> writes the file to translate the game's own texts in.
    /// </summary>
    [STAThread]
    public static int Run(IGameAdapter adapter, string[]? args = null)
    {
        args ??= Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (RecompLauncherPrepare.IsRequested(args))
        {
            if (adapter is IRecompLauncherGame game) return RecompLauncherPrepare.Run(game, args);
            Console.Error.WriteLine("This launcher does not support RecompLauncher setup.");
            return RecompLauncherPrepare.Failed;
        }
        if (Companion.Launcher.Input.LanguageTemplate.IsRequested(args)) return Companion.Launcher.Input.LanguageTemplate.Run(adapter, args, Console.Error);
        try
        {
            // One scale for the whole run, the main display's: sizes and fonts then always agree (UiScale).
            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var controller = new LauncherController(adapter);
            // --play, or RecompLauncher's Big Picture mode: straight into the game, the window only if something is missing.
            if (DirectPlay.IsRequested(args) && DirectPlay.Run(controller, Console.Error) is { } exitCode) return exitCode;
            var smoke = Array.IndexOf(args, "--smoke-test");
            // A smoke render must not depend on (or touch) whatever controllers happen to be plugged in.
            using var form = new LauncherForm(controller, null, smoke >= 0 ? new Companion.Launcher.Input.SimulatedControllerBackend() : null);
            if (smoke >= 0)
            {
                var destination = smoke + 1 < args.Length && !args[smoke + 1].StartsWith("--", StringComparison.Ordinal)
                    ? args[smoke + 1]
                    : Path.Combine(Path.GetTempPath(), "CompanionLauncher-smoke-" + Guid.NewGuid().ToString("N"));
                var images = form.RenderSmokeTest(destination);
                Console.WriteLine(JsonSerializer.Serialize(new { passed = true, output = Path.GetFullPath(destination), pages = images.Count }));
            }
            else Application.Run(form);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            if (!args.Contains("--smoke-test")) MessageBox.Show(error.Message, Tr("Companion could not start"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
