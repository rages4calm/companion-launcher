using Companion.Launcher.Core;

namespace Companion.Launcher.Windows;

/// <summary>The launcher's own language (0.22.0): which one it starts in, the picker in the sidebar, and changing it while open.</summary>
public sealed partial class LauncherForm
{
    /// <summary>Sets the words of the controls that stay when the page changes; run again for another language.</summary>
    private readonly List<Action> words = new();
    /// <summary>The release named on the Updates link, or null.</summary>
    private string? announced;

    internal string GameTitle => controller.Definition.Title;

    private void StartLanguage()
    {
        var definition = controller.Adapter.Definition;
        UiLanguages.Use(UiLanguages.Choose(LauncherPreferences.Load(PreferencesFolder).Language, definition), definition);
    }

    private void Live(Action set) { set(); words.Add(set); }

    private string UpdatesTitle() => announced is { } version ? TrF($"Updates · {version}") : Tr("Updates");

    private sealed record LanguageItem(string Code, string Name) { public override string ToString() => Name; }

    /// <summary>Every language by its own name, so it can be found from any other.</summary>
    private Control BuildLanguagePicker()
    {
        var picker = new ComboBox { Name = "rail.language", Width = Px(172), Margin = Pad(0, 8, 0, 0) };
        ConfigureChoice(picker);
        foreach (var (code, name) in UiLanguages.Available(controller.Adapter.Definition)) picker.Items.Add(new LanguageItem(code, name));
        picker.SelectedIndex = Math.Max(0, picker.Items.Cast<LanguageItem>().ToList().FindIndex(item => string.Equals(item.Code, UiText.Code, StringComparison.OrdinalIgnoreCase)));
        Live(() => picker.AccessibleName = Tr("Launcher language"));
        picker.SelectedIndexChanged += (_, _) =>
        {
            if (picker.SelectedItem is not LanguageItem item || string.Equals(item.Code, UiText.Code, StringComparison.OrdinalIgnoreCase)) return;
            preferences = preferences with { Language = item.Code };
            if (rememberPlacement) preferences.Save(PreferencesFolder);
            ShowLanguage(item.Code);
        };
        return picker;
    }

    /// <summary>Shows everything in this language, on the page that is open.</summary>
    internal void ShowLanguage(string code)
    {
        FlushPendingEdit();
        UiLanguages.Use(code, controller.Adapter.Definition);
        foreach (var set in words) set();
        ShowPage(currentPage);
        Notify(Tr("Changes save as soon as you make them."));
    }
}
