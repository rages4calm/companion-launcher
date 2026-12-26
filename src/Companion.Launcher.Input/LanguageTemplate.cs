using Companion.Launcher.Core;

namespace Companion.Launcher.Input;

/// <summary>
/// Writes the file a translator fills in for a game (0.22.0): <c>--language-template pt-BR languages/pt-BR.json</c>. A file
/// that is there already keeps its translations and gains the texts it lacks.
/// </summary>
public static class LanguageTemplate
{
    public const string Flag = "--language-template";

    public static bool IsRequested(string[] args) => args.Contains(Flag);

    /// <summary>0 when the file was written; 2, with a word about why on <paramref name="output"/>, when not.</summary>
    public static int Run(IGameAdapter adapter, string[] args, TextWriter output)
    {
        var at = Array.IndexOf(args, Flag);
        if (at < 0 || at + 2 >= args.Length || args[at + 1].StartsWith("--", StringComparison.Ordinal))
        {
            output.WriteLine($"Use: {Flag} <language, e.g. pt-BR> <file.json>");
            return 2;
        }
        var (code, path) = (args[at + 1], Path.GetFullPath(args[at + 2]));
        try
        {
            var actions = (adapter as IControllerAwareGame)?.InputActions ?? Array.Empty<InputActionDefinition>();
            var text = UiLanguages.Template(adapter, code, File.Exists(path) ? UiLanguage.Read(path) : null,
                actions.SelectMany(action => new[] { action.Label, action.Group }));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text + "\n");
            output.WriteLine("Wrote " + path);
            return 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
        {
            output.WriteLine("Could not write the language file: " + error.Message);
            return 2;
        }
    }
}
